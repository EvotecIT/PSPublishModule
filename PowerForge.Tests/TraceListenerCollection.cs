namespace PowerForge.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TraceListenerCollection
{
    // Trace listeners are shared by the whole process, so tests that add or replace them run alone.
    public const string Name = "Trace listeners";
}
