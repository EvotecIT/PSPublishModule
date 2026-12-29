namespace PowerForge.Tests;

/// <summary>Runs tests that add or replace process-wide trace listeners on their own.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TraceListenerCollection
{
    /// <summary>Name of the collection.</summary>
    public const string Name = "Trace listeners";
}
