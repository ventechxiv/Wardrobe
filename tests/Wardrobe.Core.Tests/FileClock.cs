namespace Wardrobe.Core.Tests;

/// <summary>
/// File timestamps can run a few milliseconds behind the system clock (Linux stamps files with a coarser clock), so a file written right
/// after a moment can look older than it. Tests that need a file to be newer than a moment wait here first.
/// </summary>
internal static class FileClock
{
    /// <summary>Waits until a file written now gets a timestamp at or after <paramref name="moment"/>.</summary>
    public static async Task WaitUntilPastAsync(DateTimeOffset moment, CancellationToken ct)
    {
        var probe = Path.GetTempFileName();
        try
        {
            for (var i = 0; i < 500; i++)
            {
                await File.WriteAllTextAsync(probe, "x", ct);
                if (File.GetLastWriteTimeUtc(probe) >= moment.UtcDateTime)
                    return;
                await Task.Delay(2, ct);
            }

            Assert.Fail($"File timestamps stayed behind {moment:O}.");
        }
        finally
        {
            File.Delete(probe);
        }
    }
}
