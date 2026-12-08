namespace PowerForge.Generated.Runtime
{
    using System;
    using System.Collections.Concurrent;
    using System.Management.Automation;
    using System.Reflection;
    using System.Runtime.CompilerServices;
    using System.Threading;

    public sealed partial class PowerShellNativeFunctionContext
    {
        private static readonly ConditionalWeakTable<object, ConditionalWeakTable<ScriptBlock, NativeDefinitionPlans>> NativeDefinitionOwners = new();
        private static readonly ConditionalWeakTable<string, CommandRegionSourceIdentity> CommandRegionSources = new();
        private static long _nextCommandRegionSourceId;
        private NativeDefinitionPlans? _definitionPlans;

        private NativeDefinitionPlans GetNativeDefinitionPlans()
        {
            if (_definitionPlans is not null) return _definitionPlans;
            var script = (ScriptBlock)FunctionContext.GetType().GetField("_scriptBlock",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(FunctionContext)!;
            var definitions = NativeDefinitionOwners.GetValue(_executionContext,
                static _ => new ConditionalWeakTable<ScriptBlock, NativeDefinitionPlans>());
            return _definitionPlans = definitions.GetValue(script, static _ => new NativeDefinitionPlans());
        }

        private ConcurrentDictionary<CommandRegionKey, NativeAstOperation> GetCommandRegionPlans()
        {
            var owner = GetNativeDefinitionPlans();
            var tupleType = _contract.LocalsTuple.GetValue(FunctionContext)!.GetType();
            // Native compilation uses this function's binding metadata and local
            // tuple layout. Invocation values and output remain delegate arguments.
            return owner.Plans.GetOrAdd((tupleType, _session.LanguageMode), static _ => new());
        }

        private static long GetCommandRegionSourceId(string? source)
            => source is null ? 0 : CommandRegionSources.GetValue(source,
                static _ => new CommandRegionSourceIdentity()).Value;

        private sealed class CommandRegionSourceIdentity
        {
            // Identity keys avoid copying the entire source document into every
            // retained operation key. Transient source strings remain weak keys.
            internal long Value { get; } = Interlocked.Increment(ref _nextCommandRegionSourceId);
        }

        private readonly struct CommandRegionKey : IEquatable<CommandRegionKey>
        {
            private readonly ((string File, int Line, int Column, int Start, int End) Site,
                string Source, long Document, bool Capture, bool KeepPartial, string? GuardedSource, string GuardedOperands) _parts;

            internal CommandRegionKey(string file, int line, int column, int start, int end, string source,
                long document, bool capture, bool keepPartial, string? guardedSource, int[]? guardedOperands)
            {
                _parts = ((file, line, column, start, end), source, document, capture, keepPartial, guardedSource,
                    guardedOperands is { Length: > 0 } ? string.Join(",", guardedOperands) : string.Empty);
            }

            public bool Equals(CommandRegionKey other) => _parts.Equals(other._parts);
            public override bool Equals(object? obj) => obj is CommandRegionKey other && Equals(other);
            public override int GetHashCode() => _parts.GetHashCode();
        }

        private sealed partial class NativeDefinitionPlans
        {
            internal ConcurrentDictionary<(Type, PSLanguageMode), ConcurrentDictionary<CommandRegionKey, NativeAstOperation>> Plans { get; } = new();
        }
    }
}
