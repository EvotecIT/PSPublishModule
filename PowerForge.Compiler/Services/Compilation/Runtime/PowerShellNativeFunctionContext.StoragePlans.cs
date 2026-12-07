namespace PowerForge.Generated.Runtime
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Management.Automation;
    using System.Management.Automation.Language;
    using System.Reflection;
    using System.Runtime.CompilerServices;

    public sealed partial class PowerShellNativeFunctionContext
    {

        private static readonly Lazy<PropertyInfo?> CachedNativeType = new(() => typeof(PSObject).Assembly
            .GetType("System.Management.Automation.Language.ISupportsTypeCaching")?.GetProperty("CachedType"));

        private static Dictionary<string, int> GetLocalNameMap(object tuple)
            => (Dictionary<string, int>)PowerShellNativeFunctionHost.NativeContract.Shared.LocalNames.GetValue(tuple)!;

        private NativeStoragePlans? _storagePlans;
        private object? _storageTuple;
        private PSLanguageMode _storageMode;

        private NativeStoragePlans GetStoragePlans()
        {
            var tuple = _contract.LocalsTuple.GetValue(FunctionContext)!;
            var mode = _session.LanguageMode;
            if (_storagePlans is not null && ReferenceEquals(tuple, _storageTuple) && mode == _storageMode)
                return _storagePlans;
            var names = GetLocalNameMap(tuple);
            var owner = GetNativeDefinitionPlans();
            // Two layouts can use the same tuple type and put a name at different
            // indexes. PowerShell shares the name map across tuples of one layout.
            var layouts = owner.Storage.GetValue(names,
                static _ => new ConcurrentDictionary<(Type, bool, PSLanguageMode), NativeStoragePlans>());
            _storageTuple = tuple;
            _storageMode = mode;
            return _storagePlans = layouts.GetOrAdd((tuple.GetType(), _optimized, mode), static _ => new NativeStoragePlans());
        }

        private NativeAstOperation GetAssignmentPlan(string target, string operation, string file, int line, int column,
            string? source, int start, int end, bool mutation)
        {
            var site = (file, line, column, start, end, operation, target, mutation);
            var key = (GetCommandRegionSourceId(source), site);
            if (_assignments is not null && _assignments.TryGetValue(key, out var local)) return local;

            var storage = GetStoragePlans();
            var plans = source is null ? storage.SynthesizedAssignments : storage.Assignments.GetValue(source, static _ => new());
            if (plans.TryGetValue(site, out var plan)) return plan;

            bool reusable;
            plan = mutation
                ? CreateAccessMutation(target, operation, file, line, column, source!, start, end, out reusable)
                : CreateAssignmentTarget(target, operation, file, line, column, source, start, end, out reusable);
            if (reusable) plans.TryAdd(site, plan);
            else (_assignments ??= new()).Add(key, plan);
            return plan;
        }

        private bool CanReuseNativeSyntaxPlan(ExpressionAst expression)
        {
            var usesInvocationTypeMetadata = _isModuleInitializer ||
                _moduleTypesOwner is not null || _functionTypes is { Classes.Length: > 0 };
            return expression.Find(node => node switch
            {
                TypeConstraintAst or AttributeAst or CommandAst or ScriptBlockExpressionAst => true,
                // Ast.Copy shares the native type-name objects with the retained
                // parse. Only reuse a plan after PowerShell has already cached the type
                // in that parse. Missing and lexical types use the current invocation.
                TypeExpressionAst type => usesInvocationTypeMetadata ||
                    CachedNativeType.Value?.GetValue(type.TypeName, null) is not Type,
                _ => false
            }, searchNestedScriptBlocks: true) is null;
        }

        private NativeVariableStorage GetVariableStorage(string name, int? automaticIndex = null)
        {
            var plans = GetStoragePlans().Variables;
            var key = (name, automaticIndex);
            if (plans.TryGetValue(key, out var plan)) return plan;
            return plans.GetOrAdd(key, new NativeVariableStorage(this, name, automaticIndex));
        }

        private sealed partial class NativeDefinitionPlans
        {
            internal ConditionalWeakTable<Dictionary<string, int>, ConcurrentDictionary<(Type, bool, PSLanguageMode), NativeStoragePlans>> Storage { get; } = new();
        }

        private sealed class NativeStoragePlans
        {
            private ConcurrentDictionary<CommandRegionKey, NativeAstOperation>? _localInputCommandRegions;
            internal ConcurrentDictionary<CommandRegionKey, NativeAstOperation> LocalInputCommandRegions
                => System.Threading.LazyInitializer.EnsureInitialized(ref _localInputCommandRegions)!;
            internal ConditionalWeakTable<string, ConcurrentDictionary<(string, int, int, int, int, string, string, bool), NativeAstOperation>> Assignments { get; } = new();
            internal ConcurrentDictionary<(string, int, int, int, int, string, string, bool), NativeAstOperation> SynthesizedAssignments { get; } = new();
            internal ConditionalWeakTable<string, ConcurrentDictionary<(string, int, int), NativeAstOperation>> Invocations { get; } = new();
            internal ConcurrentDictionary<(string, int?), NativeVariableStorage> Variables { get; } = new();
        }

        private Dictionary<(long, (string, int, int, int, int, string, string, bool)), NativeAstOperation>? _assignments;
    }
}
