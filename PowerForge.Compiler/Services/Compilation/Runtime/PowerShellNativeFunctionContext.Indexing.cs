namespace PowerForge.Generated.Runtime
{
    using System;
    using System.Collections.Concurrent;
    using System.Linq;
    using System.Linq.Expressions;
    using System.Management.Automation;
    using System.Reflection;
    using System.Runtime.CompilerServices;

    public sealed partial class PowerShellNativeFunctionContext
    {
        private static readonly ConcurrentDictionary<(int Count, Type? Target, Type? Index), Func<object?, object?[], object?>> IndexReadSites = new();
        private static readonly ConcurrentDictionary<(Type? Target, Type? Index), CallSite<Func<CallSite, object?, object?, object?>>> SingleIndexReadSites = new();

        /// <summary>Indexes an evaluated target with one operand, including a native slice operand.</summary>
        public object? ReadSingleIndex(object? receiver, object? index, Type? targetConstraint, Type? indexConstraint)
        {
            EnsureActive();
            var site = SingleIndexReadSites.GetOrAdd((targetConstraint, indexConstraint), static key =>
                CallSite<Func<CallSite, object?, object?, object?>>.Create(CreateIndexBinder(1, key.Target, key.Index)));
            return site.Target(site, receiver, index);
        }

        /// <summary>Indexes an evaluated target and arguments using native slicing and overload rules.</summary>
        public object? ReadIndex(object? receiver, object?[] arguments, Type? targetConstraint, Type? indexConstraint)
        {
            EnsureActive();
            return IndexReadSites.GetOrAdd((arguments.Length, targetConstraint, indexConstraint), CreateIndexReadSite)(receiver, arguments);
        }

        private static Func<object?, object?[], object?> CreateIndexReadSite((int Count, Type? Target, Type? Index) key)
        {
            var binder = CreateIndexBinder(key.Count, key.Target, key.Index);
            var receiver = Expression.Parameter(typeof(object), "receiver");
            var arguments = Expression.Parameter(typeof(object[]), "arguments");
            var operands = new Expression[] { receiver }.Concat(Enumerable.Range(0, key.Count)
                .Select(index => (Expression)Expression.ArrayIndex(arguments, Expression.Constant(index))));
            return Expression.Lambda<Func<object?, object?[], object?>>(
                Expression.Dynamic(binder, typeof(object), operands), receiver, arguments).Compile();
        }

        private static CallSiteBinder CreateIndexBinder(int count, Type? targetConstraint, Type? indexConstraint)
        {
            var assembly = typeof(PSObject).Assembly;
            var constraintsType = assembly.GetType("System.Management.Automation.PSMethodInvocationConstraints", true)!;
            object? constraints = null;
            if (targetConstraint is not null || indexConstraint is not null)
            {
                var constructor = constraintsType.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null, new[] { typeof(Type), typeof(Type[]) }, null)
                    ?? throw new NotSupportedException("PowerShell's native indexing constraints are unavailable.");
                constraints = constructor.Invoke(new object?[] { targetConstraint, new Type?[] { indexConstraint } });
            }
            var type = assembly.GetType("System.Management.Automation.Language.PSGetIndexBinder", true)!;
            var get = type.GetMethod("Get", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null,
                new[] { typeof(int), constraintsType, typeof(bool) }, null)
                ?? throw new NotSupportedException("PowerShell's native index-read binder is unavailable.");
            return (CallSiteBinder)PowerShellNativeFunctionHost.Invoke(get, null, new object[] { count, constraints!, true })!;
        }
    }
}
