namespace Wardrobe.Core.Engine;

/// <summary>One named startup step and the message logged if it fails.</summary>
public sealed record StartupStep(string FailureMessage, Func<Task> Run);

/// <summary>
/// Runs startup steps in order, each on its own: a step that throws is reported and the next one still runs, so one failing service
/// (for example the download watcher) never stops the others from loading.
/// </summary>
public static class StartupSteps
{
    /// <returns>How many steps failed.</returns>
    public static async Task<int> RunAsync(IEnumerable<StartupStep> steps, Action<Exception, string> onFailure)
    {
        var failed = 0;
        foreach (var step in steps)
        {
            try
            {
                await step.Run().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failed++;
                onFailure(ex, step.FailureMessage);
            }
        }

        return failed;
    }
}
