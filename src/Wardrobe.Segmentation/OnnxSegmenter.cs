using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using Wardrobe.Core.Imaging;
using Wardrobe.Core.Outfits;

namespace Wardrobe.Segmentation;

/// <summary>
/// Runs the ISNet anime model with ONNX Runtime, locally. The model is loaded only when a picture is processed and released after
/// <see cref="IdleUnload"/> without use. DirectML (GPU) is tried first, the CPU is the fallback. The native libraries are loaded from
/// Wardrobe's own folder by full path (Windows ships an older DirectML.dll in System32 that must not be picked up), and ONNX Runtime's
/// telemetry is switched off. One picture at a time.
/// </summary>
public sealed class OnnxSegmenter : ISegmenter, IDisposable
{
    public static readonly TimeSpan IdleUnload = TimeSpan.FromSeconds(90);

    private static readonly object NativeLock = new();
    private static IntPtr onnxHandle;
    private static bool resolverSet;

    private readonly ModelDownloader model;
    private readonly string pluginDirectory;
    private readonly Action<string>? log;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Timer idle;
    private readonly CancellationTokenSource stop = new(); // unloading ends a running removal
    private InferenceSession? session;
    private bool disposed;

    public OnnxSegmenter(ModelDownloader model, string pluginDirectory, Action<string>? log = null)
    {
        this.model = model;
        this.pluginDirectory = pluginDirectory;
        this.log = log;
        idle = new Timer(_ => Unload(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool ModelReady => model.IsPresent;

    public string? Device { get; private set; }

    public async Task<AlphaMask> SegmentAsync(PixelImage image, CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, stop.Token);
        ct = linked.Token;
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            idle.Change(Timeout.Infinite, Timeout.Infinite);
            return await Task.Run(() =>
            {
                var s = session ??= Create();
                var (tensor, box) = IsnetModel.Prepare(image);
                ct.ThrowIfCancellationRequested();
                using var options = new RunOptions();
                using var cancel = ct.Register(() => options.Terminate = true);
                using var input = OrtValue.CreateTensorValueFromMemory(tensor, [1, 3, IsnetModel.Size, IsnetModel.Size]);
                IDisposableReadOnlyCollection<OrtValue> results;
                try
                {
                    results = s.Run(options, [IsnetModel.InputName], [input], s.OutputNames);
                }
                catch (OnnxRuntimeException) when (ct.IsCancellationRequested)
                {
                    // Terminate makes the run fail; report it as the cancellation it is, not as an error.
                    throw new OperationCanceledException(ct);
                }

                using var _ = results;
                ct.ThrowIfCancellationRequested();
                return IsnetModel.ToMask(results[0].GetTensorDataAsSpan<float>(), box, image.Width, image.Height);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            if (!disposed)
                idle.Change(IdleUnload, Timeout.InfiniteTimeSpan);
            gate.Release();
        }
    }

    private InferenceSession Create()
    {
        if (!model.IsPresent)
            throw new InvalidOperationException("The background removal model has not been downloaded yet.");
        LoadNatives();
        OrtEnv.Instance().DisableTelemetryEvents();

        try
        {
            // The session copies its options, so they are released right after (it is made again after every idle unload).
            using var dml = new SessionOptions { EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
            dml.AppendExecutionProvider_DML(0);
            var s = new InferenceSession(model.PathOf, dml);
            Device = "GPU (DirectML)";
            log?.Invoke("Background removal model loaded on the GPU (DirectML).");
            return s;
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or EntryPointNotFoundException or DllNotFoundException)
        {
            log?.Invoke($"DirectML is not available ({ex.Message}); using the CPU.");
        }

        using var cpu = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        var session2 = new InferenceSession(model.PathOf, cpu);
        Device = "CPU";
        log?.Invoke("Background removal model loaded on the CPU.");
        return session2;
    }

    private void LoadNatives()
    {
        lock (NativeLock)
        {
            if (onnxHandle != IntPtr.Zero)
                return;
            // DirectML first: onnxruntime.dll finds an already loaded DirectML.dll by name instead of System32's copy.
            if (Find("DirectML.dll") is { } dml)
                NativeLibrary.Load(dml);
            var ort = Find("onnxruntime.dll") ?? throw new DllNotFoundException("onnxruntime.dll is missing from Wardrobe's folder.");
            onnxHandle = NativeLibrary.Load(ort);
            if (!resolverSet)
            {
                try
                {
                    NativeLibrary.SetDllImportResolver(typeof(InferenceSession).Assembly, Resolve);
                }
                catch (InvalidOperationException)
                {
                    // Another resolver is already set for this assembly (a previous load of the plugin); the loaded handle is found by name.
                }

                resolverSet = true;
            }
        }
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path)
        => name.StartsWith("onnxruntime", StringComparison.OrdinalIgnoreCase) && onnxHandle != IntPtr.Zero ? onnxHandle : IntPtr.Zero;

    private string? Find(string file)
        => new[] { Path.Combine(pluginDirectory, file), Path.Combine(pluginDirectory, "runtimes", "win-x64", "native", file) }.FirstOrDefault(File.Exists);

    private void Unload()
    {
        if (!gate.Wait(0))
            return;
        try
        {
            session?.Dispose();
            session = null;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        idle.Dispose();
        stop.Cancel();
        if (!gate.Wait(TimeSpan.FromSeconds(10)))
            return; // still in use: better left to the process than taken away under a running model
        session?.Dispose();
        session = null;
    }
}
