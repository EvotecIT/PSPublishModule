namespace PowerForge.Generated.Runtime
{
    using System;
    using System.Collections;
    using System.Linq.Expressions;
    using System.Management.Automation;
    using System.Management.Automation.Language;
    using System.Reflection;
    using System.Runtime.CompilerServices;

    public sealed partial class PowerShellNativeFunctionContext
    {
        private NativeVariableStorage? _foreachStorage;

        /// <summary>Saves the invocation's foreach variable before the compiled collection expression runs.</summary>
        public NativeForEachScope EnterForEach()
        {
            EnsureActive();
            return new NativeForEachScope(this);
        }

        /// <summary>Owns foreach iterator visibility and restoration without disposing the authored enumerator.</summary>
        public sealed class NativeForEachScope : IDisposable
        {
            private readonly PowerShellNativeFunctionContext _owner;
            private readonly NativeVariableStorage _storage;
            private readonly object? _previous;
            private bool _disposed;

            internal NativeForEachScope(PowerShellNativeFunctionContext owner)
            {
                _owner = owner;
                _storage = owner._foreachStorage ??= owner.GetVariableStorage("foreach");
                _previous = _storage.Read(owner.FunctionContext);
            }

            /// <summary>Exposes the iterator used by the generated loop, independently of later variable assignments.</summary>
            public IEnumerator? Cursor { get; private set; }

            /// <summary>Applies native enumeration and scalar fallback, then exposes the current iterator.</summary>
            public void Initialize(object? value)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(NativeForEachScope));
                _owner.EnsureActive();
                Cursor = NativeEnumerationContract.Shared.Value.GetEnumerator(value);
                if (Cursor is null && value is not null) Cursor = new object?[] { value }.GetEnumerator();
                _storage.Write(_owner.FunctionContext, Cursor);
            }

            /// <summary>Restores the enclosing iterator value once, including after failed collection evaluation.</summary>
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _storage.Write(_owner.FunctionContext, _previous);
            }
        }

        private sealed class NativeEnumerationContract
        {
            internal static readonly Lazy<NativeEnumerationContract> Shared = new(() => new NativeEnumerationContract());
            internal readonly Func<object?, IEnumerator?> GetEnumerator;

            private NativeEnumerationContract()
            {
                var binder = PowerShellNativeLanguageOperations.GetSingletonBinder("PSEnumerableBinder");
                var value = Expression.Parameter(typeof(object), "value");
                GetEnumerator = Expression.Lambda<Func<object?, IEnumerator?>>(
                    Expression.Dynamic(binder, typeof(IEnumerator), value), value).Compile();
            }
        }

        /// <summary>Uses the invocation's tuple or dynamic storage exactly as native iterator statements do.</summary>
        private sealed class NativeVariableStorage
        {
            internal readonly Func<object, object?> Read;
            internal readonly Action<object, object?> Write;

            internal NativeVariableStorage(PowerShellNativeFunctionContext owner, string name, int? automaticIndex)
            {
                var tuple = owner._contract.LocalsTuple.GetValue(owner.FunctionContext)!;
                var index = automaticIndex;
                if (!index.HasValue && owner._optimized && GetLocalNameMap(tuple).TryGetValue(name, out var optimizedIndex))
                    index = optimizedIndex;
                if (index.HasValue)
                {
                    (Read, Write) = CreateTupleAccess(owner._contract, tuple.GetType(), index.Value);
                    return;
                }
                var read = CompileDynamicAccess(owner, name, write: false);
                Read = context => read.Invoke(context);
                Write = CompileDynamicAccess(owner, name, write: true).WriteValue;
            }

            private static (Func<object, object?> Read, Action<object, object?> Write) CreateTupleAccess(
                PowerShellNativeFunctionHost.NativeContract contract, Type tupleType, int index)
            {
                const BindingFlags statics = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                var getAccessPath = contract.LocalsTuple.FieldType.GetMethod("GetAccessPath", statics,
                    null, new[] { typeof(Type), typeof(int) }, null)
                    ?? throw new NotSupportedException("PowerShell's native tuple access path is unavailable.");
                var properties = (System.Collections.Generic.IEnumerable<PropertyInfo>)
                    PowerShellNativeFunctionHost.Invoke(getAccessPath, null, new object[] { tupleType, index })!;
                var context = Expression.Parameter(typeof(object), "context");
                var value = Expression.Parameter(typeof(object), "value");
                Expression slot = Expression.Convert(
                    Expression.Field(Expression.Convert(context, contract.FunctionContextType), contract.LocalsTuple), tupleType);
                foreach (var property in properties)
                    slot = Expression.Property(slot, property);
                // These synthesized accesses are the same CLR properties used by native GetLocal.
                // They invoke no binder, debugger hook, or user code and carry no sequence point.
                var read = Expression.Lambda<Func<object, object?>>(Expression.Convert(slot, typeof(object)), context).Compile();
                var assign = Expression.Assign(slot, Expression.Convert(value, slot.Type));
                var write = Expression.Lambda<Action<object, object?>>(assign, context, value).Compile();
                return (read, write);
            }

            private static NativeAstOperation CompileDynamicAccess(PowerShellNativeFunctionContext owner, string name, bool write)
            {
                const BindingFlags statics = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                var extent = PowerShellSourceExtent.Create(string.Empty, 1, 1, 1, 2, "0");
                var placeholder = new CommandExpressionAst(extent, new ConstantExpressionAst(extent, 0), null);
                var ast = new ScriptBlockAst(extent, null, new StatementBlockAst(extent, new[] { placeholder }, null), isFilter: false);
                var native = new NativeAstCompiler(owner, ast);
                // Foreach and switch already own the value before touching its native slot.
                var value = Expression.Parameter(typeof(object), "value");
                var path = Expression.Constant(new VariablePath(name));
                var method = native.CompilerType.GetMethod(write ? "CallSetVariable" : "CallGetVariable", statics)!;
                var operation = (Expression)PowerShellNativeFunctionHost.Invoke(method, null,
                    write ? new object[] { path, value, null! } : new object[] { path, null! })!;
                native.Expressions.Add(Expression.Convert(operation, typeof(object)));
                return native.Compile(value);
            }
        }
    }
}
