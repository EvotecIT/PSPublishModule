#nullable enable
using System.Collections;

namespace PowerForge.Generated.Dynamic;

/// <summary>The ForEach and Where methods, which PowerShell adds to every value.</summary>
internal static partial class Members
{
    private enum Selection { Default, First, Last, SkipUntil, Until, Split }

    /// <summary>Blocks run in the scope of the code that calls the method, so that they can set the variables there.</summary>
    internal static object? Each(Scope caller, object? target, string name, params object?[] arguments)
    {
        var each = name.Equals("ForEach", StringComparison.OrdinalIgnoreCase);
        if (arguments.Length == 0 || !each && !name.Equals("Where", StringComparison.OrdinalIgnoreCase)) return Call(target, name, arguments);
        // PowerShell allows this on null, as on an empty list.
        if (target is null or PsNothing) return System.Array.Empty<object?>();
        if (Com.Is(target) || target is PsCmdlet) return Call(target, name, arguments);
        if (target is not PSCustomObject && Group(target.GetType(), name, false).Length > 0)
        {
            // A generic list has a ForEach of its own, which gives nothing back.
            if (target is not IList || arguments[0] is not PsScriptBlock action) return Call(target, name, arguments);
            foreach (var item in Ps.Items(target)) action.Here(caller, item, Discard.Output);
            return PsNothing.Value;
        }
        if (!each) return Where(caller, target, arguments);
        var results = new Collector();
        foreach (var item in Ps.Items(target))
        {
            if (arguments[0] is PsScriptBlock block) block.Here(caller, item, results, arguments[1..]);
            else if (arguments[0] is Type type) results.Write(Ps.Convert(item, type));
            else if (Named(item, Ps.Str(arguments[0]), arguments[1..]) is var value && value is not PsNothing) results.Write(value);
        }
        return results.ToArray();
    }

    /// <summary>Reads or sets a property of one item, or calls its method.</summary>
    private static object? Named(object? item, string name, object?[] arguments)
    {
        if (item is null) return null;
        if (!Has(item, name) && (name.Equals("GetType", StringComparison.OrdinalIgnoreCase) || item is not PSCustomObject && Group(item.GetType(), name, false).Length > 0)) return Call(item, name, arguments);
        if (arguments.Length == 0) return Get(item, name);
        if (arguments.Length > 1) throw new RuntimeException($"The property '{name}' takes one value, not {arguments.Length}.");
        Set(item, name, arguments[0]);
        return PsNothing.Value;
    }

    private static object? Where(Scope caller, object target, object?[] arguments)
    {
        if (arguments[0] is not PsScriptBlock block)
            throw new RuntimeException($"Cannot convert the \"{Ps.Str(arguments[0])}\" value of type \"{(arguments[0] is { } given ? Ps.TypeName(given.GetType()) : "null")}\" to type \"System.Management.Automation.ScriptBlock\".");
        var mode = arguments.Length > 1 ? Mode(arguments[1]) : Selection.Default;
        var limit = arguments.Length > 2 ? (int)Ps.Convert(arguments[2], typeof(int)) : 0;
        if (limit < 0)
            throw new RuntimeException("The 'numberToReturn' value provided to the third argument of the Where() operator must be greater than zero. Please correct the argument's value and try running your script again. (Parameter 'numberToReturn')" + Environment.NewLine + $"Actual value was {limit}.");
        if (mode == Selection.First && limit == 0) limit = 1;
        var (chosen, others) = (new List<object?>(), new List<object?>());
        var found = false;
        foreach (var item in Ps.Items(target))
        {
            // The rest goes along without a look at the condition.
            if (mode == Selection.SkipUntil && found) chosen.Add(item);
            else if (mode == Selection.Split && limit > 0 && chosen.Count == limit) { others.Add(item); continue; }
            else
            {
                var answer = new Collector();
                block.Here(caller, item, answer);
                var fits = Ps.Truth(answer.ToArray());
                if (mode == Selection.Until) { if (fits) break; chosen.Add(item); }
                else if (fits) { found = true; chosen.Add(item); }
                else if (mode == Selection.Split) others.Add(item);
            }
            if (limit > 0 && chosen.Count == limit && mode is not (Selection.Last or Selection.Split)) break;
        }
        if (mode == Selection.Split) return new object?[] { chosen.ToArray(), others.ToArray() };
        return (mode == Selection.Last ? chosen.TakeLast(Math.Max(1, limit)) : chosen).ToArray();
    }

    private static Selection Mode(object? value)
    {
        if (Ps.IsNumber(value)) return (Selection)(int)Ps.Convert(value, typeof(int));
        var text = Ps.Str(value);
        return Enum.TryParse<Selection>(text, true, out var mode) ? mode
            : throw new RuntimeException($"Cannot convert value \"{text}\" to type \"System.Management.Automation.WhereOperatorSelectionMode\". Error: \"Unable to match the identifier name {text} to a valid enumerator name. Specify one of the following enumerator names and try again:{Environment.NewLine}{string.Join(", ", Enum.GetNames<Selection>())}\"");
    }
}
