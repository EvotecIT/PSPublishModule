namespace PowerForge.Web;

/// <summary>Shared regular expression settings for building sites.</summary>
internal static class WebRegex
{
    /// <summary>
    /// Stops a runaway pattern. The limit is wall-clock time and pages render on every processor, so it has to be
    /// long enough for a thread that waits its turn on a busy machine.
    /// </summary>
    internal static readonly TimeSpan BuildTimeout = TimeSpan.FromSeconds(30);
}
