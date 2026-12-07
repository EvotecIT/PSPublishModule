namespace PowerForge;

/// <summary>Describes the platform the current process runs on.</summary>
public static class RuntimePlatform
{
    /// <summary>Gets a value indicating whether the process runs on Windows. Always true on .NET Framework.</summary>
    public static bool IsWindows
    {
        get
        {
#if NET472
            return true;
#else
            return OperatingSystem.IsWindows();
#endif
        }
    }
}
