namespace PowerForge;

public sealed partial class PowerForgeInstallerExecutableAction
{
    /// <summary>
    /// How Windows Installer starts the executable. <see cref="PowerForgeInstallerExecutableActionHost.Direct"/> keeps
    /// the plain executable custom action; the other hosts run it through the WiX Util extension without a console window.
    /// </summary>
    public PowerForgeInstallerExecutableActionHost Host { get; set; } = PowerForgeInstallerExecutableActionHost.Direct;
}

/// <summary>Ways to start an installer executable action.</summary>
public enum PowerForgeInstallerExecutableActionHost
{
    /// <summary>
    /// Start the executable directly. There is no time limit and the output is not logged. Elevated actions run in the
    /// installer service session, so no window reaches the user; impersonated console programs can show one.
    /// </summary>
    Direct,

    /// <summary>
    /// Run through WixQuietExec: no console window, and the command line and output go to the MSI log. WiX reads the
    /// output until it closes and then waits up to 60 seconds for the executable to exit; the action fails if it is
    /// still running then. A child process that keeps the output open makes the install wait for it. Requires
    /// <see cref="PowerForgeInstallerExecutableAction.HideTarget"/> to be false, because the log shows the full command line.
    /// </summary>
    Quiet,

    /// <summary>
    /// Run through WixSilentExec: no console window and nothing logged. Waits for the output and the exit the same way
    /// as <see cref="Quiet"/>.
    /// </summary>
    Silent
}
