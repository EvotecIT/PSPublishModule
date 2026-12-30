#nullable enable
namespace PowerForge.Generated.Dynamic;

/// <summary>A script module compiled into the executable. It has its own $script: variables and private functions.</summary>
internal sealed class PsModule(string name, Action<Scope> define, Body? setup, string[] exports, string[] omitted, Func<PsModule[]> requires)
{
    private Scope? _scope;

    /// <summary>Runs the module's own code once, or again with -Force, and gives its functions to the caller's session.</summary>
    internal void Import(Scope into, bool force)
    {
        var root = into.Script.Root;
        foreach (var module in requires()) module.Import(root, false);
        if (_scope is null || force)
        {
            var scope = new Scope(root, into.Script, name);
            define(scope);
            // PowerShell discards what a module writes to the output while it loads.
            Running.In(scope, new Collector(), output => setup?.Invoke(scope, output));
            _scope = scope;
        }
        foreach (var export in exports) into.Home.Define(export, _scope.Function(export));
        foreach (var export in omitted) into.Script.Omitted.Add(export);
    }
}

/// <summary>Import-Module.</summary>
internal sealed class ImportStage(Scope scope, bool force, Func<PsModule[]> modules) : Stage
{
    public override void Write(object? value) { }
    protected override void End() { foreach (var module in modules()) module.Import(scope, force); }
}
