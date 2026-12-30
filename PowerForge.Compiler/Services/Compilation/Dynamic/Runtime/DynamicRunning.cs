#nullable enable

namespace PowerForge.Generated.Dynamic;

/// <summary>
/// Keeps track of the scope whose code is running. Script methods, script properties and other blocks that no command
/// hands a scope to see the variables of the code that uses them, not those of the code that they were written in.
/// </summary>
internal static class Running
{
    /// <summary>Runs code of a scope. What it writes reaches the next command as part of the code around it.</summary>
    internal static void In(Scope scope, Out next, Action<Out> run)
    {
        var script = scope.Script;
        var outside = script.Active;
        script.Active = scope;
        // Collecting output runs no code.
        try { run(next is Collector ? next : new Leaving(script, outside, next)); }
        finally { script.Active = outside; }
    }

    /// <summary>The running scope as code of the given script or module sees it.</summary>
    internal static Scope For(Scope home) => Scope.Current(home.Home, home.Script.Active);

    private sealed class Leaving(Script script, Scope outside, Out next) : Out
    {
        internal override bool IsConsole => next.IsConsole;

        public override void Write(object? value)
        {
            var inside = script.Active;
            script.Active = outside;
            try { next.Write(value); }
            finally { script.Active = inside; }
        }
    }
}
