namespace PowerForge.Generated.Runtime
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Dynamic;
    using System.Linq;
    using System.Linq.Expressions;
    using System.Management.Automation;
    using System.Management.Automation.Language;
    using System.Reflection;
    using System.Runtime.CompilerServices;

    public sealed partial class PowerShellNativeFunctionContext
    {
        private static readonly ConcurrentDictionary<InvocationSiteKey, Func<object?, object?[], object?>> InvocationSites = new();
        private static readonly ConcurrentDictionary<string, CallSite<Func<CallSite, object?, object?>>> NoArgumentInvocationSites =
            new(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, CallSite<Func<CallSite, object?, object?, object?>>> OneArgumentInvocationSites =
            new(StringComparer.Ordinal);
        private Dictionary<string, NativeAstOperation>? _localReferences;
        private Dictionary<(long Source, (string File, int Start, int End) Site), NativeAstOperation>? _authoredInvocations;
        private static readonly Lazy<MethodInfo> VariableReferenceOperation = new(() => typeof(PSObject).Assembly
            .GetType("System.Management.Automation.VariableOps", true)!
            .GetMethod("GetVariableAsRef", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new NotSupportedException("PowerShell's native variable-reference operation is unavailable."));

        /// <summary>Acquires the existing variable cell, preserving native lookup, constraints and missing-variable errors.</summary>
        public PSReference GetVariableReference(string name, bool directLocal = false)
        {
            EnsureActive();
            if (directLocal)
            {
                var references = _localReferences ??= new(StringComparer.OrdinalIgnoreCase);
                if (!references.TryGetValue(name, out var operation))
                {
                    // Compile only the reference operation against this invocation's real tuple.
                    // The native compiler supplies the slot's static type for overload resolution.
                    var extent = PowerShellSourceExtent.Create(string.Empty, 1, 1, 1, name.Length + 7, "[ref]$" + name);
                    var variable = new VariableExpressionAst(extent, name, splatted: false);
                    var reference = new ConvertExpressionAst(extent, new TypeConstraintAst(extent, typeof(PSReference)), variable);
                    var statement = new CommandExpressionAst(extent, reference, null);
                    var ast = new ScriptBlockAst(extent, null, new StatementBlockAst(extent, new[] { statement }, null), isFilter: false);
                    var native = new NativeAstCompiler(this, ast, assignmentVariables: true);
                    native.Expressions.Add(Expression.Convert((Expression)native.Invoke("VisitConvertExpression", reference)!, typeof(object)));
                    operation = native.Compile();
                    references.Add(name, operation);
                }
                return (PSReference)operation.Invoke(FunctionContext)!;
            }
            return (PSReference)PowerShellNativeFunctionHost.Invoke(VariableReferenceOperation.Value, null,
                new object[] { new VariablePath(name), _executionContext, null! })!;
        }

        /// <summary>Invokes an unconstrained parameterless instance method through PowerShell's member binder.</summary>
        public object? InvokeMember(object? receiver, string name)
        {
            EnsureActive();
            var site = NoArgumentInvocationSites.GetOrAdd(name, static member =>
                CallSite<Func<CallSite, object?, object?>>.Create(
                    CreateInvocationBinder(new InvocationSiteKey(member, false, null, Array.Empty<Type?>()))));
            return site.Target(site, receiver);
        }

        /// <summary>Invokes an unconstrained instance method with one argument through PowerShell's member binder.</summary>
        public object? InvokeMember(object? receiver, string name, object? argument)
        {
            EnsureActive();
            var site = OneArgumentInvocationSites.GetOrAdd(name, static member =>
                CallSite<Func<CallSite, object?, object?, object?>>.Create(
                    CreateInvocationBinder(new InvocationSiteKey(member, false, null, new Type?[] { null }))));
            return site.Target(site, receiver, argument);
        }

        /// <summary>Invokes a method or constructor on the already evaluated target using native overload resolution.</summary>
        public object? InvokeMember(object? receiver, string name, bool isStatic, object?[] arguments,
            Type? targetConstraint, Type?[] argumentConstraints)
        {
            EnsureActive();
            return InvocationSites.GetOrAdd(new InvocationSiteKey(name, isStatic, targetConstraint, argumentConstraints),
                CreateInvocationSite)(receiver, arguments);
        }

        /// <summary>Executes one authored invocation with the native compiler's argument and error semantics.</summary>
        public object? InvokeAuthoredMember(string file, string sourceDocument, int startOffset, int endOffset,
            Action<IScriptExtent> completedPosition)
        {
            EnsureActive();
            var site = (file, startOffset, endOffset);
            var key = (GetCommandRegionSourceId(sourceDocument), site);
            if (_authoredInvocations is not null && _authoredInvocations.TryGetValue(key, out var local))
                return local.Invoke(FunctionContext, completedPosition: completedPosition);

            var plans = GetStoragePlans().Invocations.GetValue(sourceDocument, static _ => new());
            if (!plans.TryGetValue(site, out var operation))
            {
                operation = CompileAuthoredMember(file, sourceDocument, startOffset, endOffset, out var reusable);
                if (reusable) plans.TryAdd(site, operation);
                else (_authoredInvocations ??= new()).Add(key, operation);
            }
            return operation.Invoke(FunctionContext, completedPosition: completedPosition);
        }

        private NativeAstOperation CompileAuthoredMember(string file, string sourceDocument, int startOffset, int endOffset,
            out bool reusable)
        {
            var document = ParseAssignmentDocument(sourceDocument, file, out var errors);
            var invocation = (InvokeMemberExpressionAst?)document.Find(node => node is InvokeMemberExpressionAst &&
                node.Extent.StartOffset == startOffset && node.Extent.EndOffset == endOffset, searchNestedScriptBlocks: true)
                ?? throw new ArgumentException("The native member call does not match its authored span.", nameof(sourceDocument));
            ValidateSelectedSyntax(errors, invocation.Extent.Text, nameof(sourceDocument));
            reusable = CanReuseNativeSyntaxPlan(invocation);
            var selected = (InvokeMemberExpressionAst)invocation.Copy();
            var statement = new CommandExpressionAst(selected.Extent, selected, null);
            var ast = new ScriptBlockAst(selected.Extent, null,
                new StatementBlockAst(selected.Extent, new[] { statement }, null), isFilter: false);
            var native = new NativeAstCompiler(this, ast, assignmentVariables: true, preserveSelectedSequencePoints: true);
            native.Expressions.Add(Expression.Convert((Expression)native.Invoke("VisitInvokeMemberExpression", selected)!, typeof(object)));
            return native.Compile(preferInterpretation: !reusable);
        }

        private static CallSiteBinder CreateInvocationBinder(InvocationSiteKey key)
        {
            var assembly = typeof(PSObject).Assembly;
            var constraintsType = assembly.GetType("System.Management.Automation.PSMethodInvocationConstraints", true)!;
            var constructor = constraintsType.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null, new[] { typeof(Type), typeof(Type[]) }, null)
                ?? throw new NotSupportedException("PowerShell's native invocation constraints are unavailable.");
            var constraints = key.TargetConstraint is null && key.ArgumentConstraints.Length == 0 ? null :
                constructor.Invoke(new object?[] { key.TargetConstraint, key.ArgumentConstraints });
            var create = key.IsStatic && key.Name.Equals("new", StringComparison.OrdinalIgnoreCase);
            var type = assembly.GetType("System.Management.Automation.Language." + (create ? "PSCreateInstanceBinder" : "PSInvokeMemberBinder"), true)!;
            var get = type.GetMethod("Get", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null,
                create ? new[] { typeof(CallInfo), constraintsType, typeof(bool) } :
                    new[] { typeof(string), typeof(CallInfo), typeof(bool), typeof(bool), constraintsType, typeof(Type) }, null)
                ?? throw new NotSupportedException("PowerShell's native invocation binder is unavailable.");
            var info = new CallInfo(key.ArgumentConstraints.Length);
            return (CallSiteBinder)PowerShellNativeFunctionHost.Invoke(get, null,
                create ? new object[] { info, constraints!, true } : new object[] { key.Name, info, key.IsStatic, false, constraints!, null! })!;
        }

        private static Func<object?, object?[], object?> CreateInvocationSite(InvocationSiteKey key)
        {
            var binder = CreateInvocationBinder(key);
            var receiver = Expression.Parameter(typeof(object), "receiver");
            var arguments = Expression.Parameter(typeof(object[]), "arguments");
            var operands = new Expression[] { receiver }.Concat(Enumerable.Range(0, key.ArgumentConstraints.Length)
                .Select(index => (Expression)Expression.ArrayIndex(arguments, Expression.Constant(index))));
            return Expression.Lambda<Func<object?, object?[], object?>>(
                Expression.Dynamic(binder, typeof(object), operands), receiver, arguments).Compile();
        }

        // The key captures only authored metadata; it never captures a target, argument value, or session.
        private sealed class InvocationSiteKey : IEquatable<InvocationSiteKey>
        {
            internal InvocationSiteKey(string name, bool isStatic, Type? targetConstraint, Type?[] argumentConstraints)
            {
                Name = name;
                IsStatic = isStatic;
                TargetConstraint = targetConstraint;
                ArgumentConstraints = (Type?[])argumentConstraints.Clone();
            }

            internal string Name { get; }
            internal bool IsStatic { get; }
            internal Type? TargetConstraint { get; }
            internal Type?[] ArgumentConstraints { get; }

            public bool Equals(InvocationSiteKey? other) => other is not null && Name == other.Name && IsStatic == other.IsStatic &&
                TargetConstraint == other.TargetConstraint && ArgumentConstraints.SequenceEqual(other.ArgumentConstraints);
            public override bool Equals(object? other) => Equals(other as InvocationSiteKey);
            public override int GetHashCode()
            {
                unchecked
                {
                    var hash = (StringComparer.Ordinal.GetHashCode(Name) * 397) ^ IsStatic.GetHashCode();
                    hash = (hash * 397) ^ (TargetConstraint?.GetHashCode() ?? 0);
                    foreach (var type in ArgumentConstraints) hash = (hash * 397) ^ (type?.GetHashCode() ?? 0);
                    return hash;
                }
            }
        }
    }
}
