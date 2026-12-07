namespace PowerForge.Generated.Runtime
{
    using System;
    using System.Linq.Expressions;
    using System.Management.Automation;
    using System.Management.Automation.Language;
    using System.Reflection;

    public sealed partial class PowerShellNativeFunctionContext
    {
        private static readonly Lazy<Func<object, IScriptExtent, object?, object?, string>> BinaryJoin =
            new(() => CreateJoinOperator(unary: false));
        private static readonly Lazy<Func<object, IScriptExtent, object?, object?, string>> UnaryJoin =
            new(() => CreateJoinOperator(unary: true));

        /// <summary>Joins already evaluated operands with the active invocation's native conversion and enumeration rules.</summary>
        public string Join(object? values, object? separator, bool unary, string file,
            int line, int column, int endLine, int endColumn, string sourceText)
        {
            EnsureActive();
            var extent = PowerShellSourceExtent.Create(file, line, column, endLine, endColumn, sourceText);
            return (unary ? UnaryJoin.Value : BinaryJoin.Value)(_executionContext, extent, values, separator);
        }

        private static Func<object, IScriptExtent, object?, object?, string> CreateJoinOperator(bool unary)
        {
            var operations = typeof(PSObject).Assembly.GetType("System.Management.Automation.ParserOps", true)!;
            var method = operations.GetMethod(unary ? "UnaryJoinOperator" : "JoinOperator",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                ?? throw new NotSupportedException("PowerShell's native join operator is unavailable.");
            var context = Expression.Parameter(typeof(object), "context");
            var nativeContext = Expression.Convert(context,
                PowerShellNativeFunctionHost.NativeContract.Shared.ExecutionContext.FieldType);
            var extent = Expression.Parameter(typeof(IScriptExtent), "extent");
            var values = Expression.Parameter(typeof(object), "values");
            var separator = Expression.Parameter(typeof(object), "separator");
            var call = unary
                ? Expression.Call(method, nativeContext, extent, values)
                : Expression.Call(method, nativeContext, extent, values, separator);
            return Expression.Lambda<Func<object, IScriptExtent, object?, object?, string>>(
                Expression.Convert(call, typeof(string)), context, extent, values, separator).Compile();
        }
    }
}
