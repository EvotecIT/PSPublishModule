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
    /// Run through WixQuietExec: no console window, and the command line and output go to the MSI log. The action fails
    /// if the executable runs longer than 60 seconds or leaves a child process holding its output open. Requires
    /// <see cref="PowerForgeInstallerExecutableAction.HideTarget"/> to be false, because the log shows the full command line.
    /// </summary>
    Quiet,

    /// <summary>
    /// Run through WixSilentExec: no console window and nothing logged. Has the same 60-second limit as
    /// <see cref="Quiet"/>.
    /// </summary>
    Silent
}
