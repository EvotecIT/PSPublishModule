namespace PowerForge.Tests;

/// <summary>
/// Windows Installer runs one installation at a time and fails a second one with 1618 instead of queueing it, so
/// tests that call msiexec share this collection and run one after another.
/// </summary>
[CollectionDefinition(Name)]
public sealed class WindowsInstallerCollection
{
    public const string Name = "Windows Installer";
}
