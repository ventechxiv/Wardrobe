using Wardrobe.Core.Engine;

namespace Wardrobe.Core.Tests;

public sealed class StartupStepsTests
{
    [Fact]
    public async Task A_failing_step_is_reported_with_its_own_message_and_the_later_steps_still_run()
    {
        var ran = new List<string>();
        var failures = new List<(string Message, string Error)>();

        var failed = await StartupSteps.RunAsync(
        [
            new("Could not start the download watcher.", () => throw new IOException("watcher broke")),
            new("Could not start the import queue.", async () => { await Task.Yield(); ran.Add("queue"); }),
            new("Could not load character profiles.", () => Task.FromException(new InvalidOperationException("profiles broke"))),
            new("Could not load outfit automation.", () => { ran.Add("automation"); return Task.CompletedTask; }),
        ], (ex, message) => failures.Add((message, ex.Message)));

        Assert.Equal(2, failed);
        Assert.Equal(["queue", "automation"], ran);
        Assert.Equal(
            [("Could not start the download watcher.", "watcher broke"), ("Could not load character profiles.", "profiles broke")],
            failures);
    }

    [Fact]
    public async Task Steps_run_in_order_one_after_another()
    {
        var order = new List<int>();
        var failed = await StartupSteps.RunAsync(
            Enumerable.Range(1, 4).Select(i => new StartupStep($"step {i}", async () => { await Task.Delay(4 - i); order.Add(i); })),
            (_, _) => { });

        Assert.Equal(0, failed);
        Assert.Equal([1, 2, 3, 4], order);
    }
}
