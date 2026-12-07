namespace PowerForge.Generated.Runtime
{
    using System;
    using System.Collections.Concurrent;
    using System.Management.Automation;
    using System.Management.Automation.Language;
    using System.Runtime.CompilerServices;

    /// <summary>Provides compiled clauses with the active native invocation's variable and output owners.</summary>
    public sealed partial class PowerShellNativeFunctionContext : IDisposable
    {
        private static readonly ConditionalWeakTable<string,
            ConcurrentDictionary<(string, bool, string, int, int, int, int), VariableExpressionAst>> VariableReadSyntax = new();
        private readonly SessionState _session;
        private readonly object _executionContext;
        private readonly PowerShellNativeFunctionHost.NativeContract _contract;
        private readonly PowerShellNativeFunctionHost.FunctionTypeScope? _functionTypes;
        private NamedBlockAst? _moduleTypesOwner;
        private bool _isModuleInitializer;
        private readonly object _pipe;
        private readonly ICommandRuntime2 _runtime;
        private bool _disposed;
        private readonly bool _optimized;
        internal object FunctionContext { get; }
        internal SessionState SessionState => _session;

        /// <summary>Identifies the callback selected by the generated native lifecycle dispatcher.</summary>
        public int LifecycleClause { get; set; }

        internal PowerShellNativeFunctionContext(object functionContext, bool optimized)
        {
            FunctionContext = functionContext;
            _optimized = optimized;
            _contract = PowerShellNativeFunctionHost.NativeContract.Shared;
            var frame = _contract.ReadFrame(functionContext);
            _executionContext = frame.ExecutionContext;
            _session = frame.Session ?? throw new NotSupportedException("PowerShell's native session is unavailable.");
            _pipe = frame.Pipe ?? throw new NotSupportedException("PowerShell's function output pipe is unavailable.");
            _runtime = frame.Runtime ?? throw new NotSupportedException("PowerShell's native command runtime is unavailable.");
            _functionTypes = PowerShellNativeFunctionHost.InitializeFunctionTypes(frame.Script, _executionContext);
            if (_session.Module is not null)
                _moduleTypesOwner = PowerShellNativeFunctionHost.FindModuleTypeOwner(frame.Script);
        }

        // Both owners observe the same native clause entry. Keep the frame, command runtime and
        // output pipe already captured above instead of reading them again through reflection.
        internal PowerShellStatementErrorContext CreateStatementErrorContext(string sourceName)
            => new(FunctionContext, _executionContext, _runtime, _pipe, sourceName);

        /// <summary>Reads the actual variable value, including changes made by binding callbacks.</summary>
        public object? GetVariable(string name)
            => GetVariable(name, false, string.Empty, 1, 1, 1, name.Length + 2, "$" + name);

        /// <summary>Reads with native strict-mode rules and the authored variable's source and interpolation context.</summary>
        public object? GetVariable(string name, bool inExpandableString, string file, int line, int column,
            int endLine, int endColumn, string sourceText)
            => GetVariable(name, inExpandableString, file, line, column, endLine, endColumn, sourceText, false);

        /// <summary>Reads a native local slot directly only where native flow analysis selects optimized storage.</summary>
        public object? GetVariable(string name, bool inExpandableString, string file, int line, int column,
            int endLine, int endColumn, string sourceText, bool directLocal)
        {
            EnsureActive();
            if (directLocal && TryReadLocalValue(name, out var localValue)) return localValue;
            // Only source metadata is reusable. PowerShell still reads the current
            // variable, scope, debugger state, and strict mode on every invocation.
            sourceText ??= string.Empty;
            var sites = VariableReadSyntax.GetValue(sourceText, static _ => new());
            var site = (name, inExpandableString, file, line, column, endLine, endColumn);
            if (!sites.TryGetValue(site, out var variable))
                variable = sites.GetOrAdd(site, CreateVariableReadSyntax(site, sourceText));
            return _contract.GetVariableValue(variable.VariablePath, _executionContext, variable);
        }

        private static VariableExpressionAst CreateVariableReadSyntax(
            (string Name, bool InExpandableString, string File, int Line, int Column, int EndLine, int EndColumn) site,
            string sourceText)
        {
            var extent = PowerShellSourceExtent.Create(site.File, site.Line, site.Column, site.EndLine, site.EndColumn, sourceText);
            var variable = new VariableExpressionAst(extent, site.Name, splatted: false);
            if (site.InExpandableString)
                // This metadata-only parent preserves StrictMode 1's interpolation exception. It is never evaluated.
                PowerShellNativeFunctionHost.NativeContract.Shared.InterpolationContext.Invoke(new object[] { extent, "$value", "{0}", StringConstantType.DoubleQuoted,
                    new ExpressionAst[] { variable } });
            return variable;
        }

        private bool TryReadLocalValue(string name, out object? value)
        {
            value = null;
            if (!_optimized) return false;
            var localName = name.StartsWith("local:", StringComparison.OrdinalIgnoreCase) ? name.Substring(6) : name;
            // The active tuple, including AllScope exceptions, takes precedence over build-host annotations.
            return _contract.TryReadLocalVariable(FunctionContext, localName, out value);
        }

        /// <summary>Writes through the native variable owner and its current constraints.</summary>
        public void SetVariable(string name, object? value)
        {
            EnsureActive();
            _session.PSVariable.Set(name, value);
        }

        /// <summary>Uses the importing module's native invocation metadata during its compiled initializer.</summary>
        public void SetModuleInvocation(InvocationInfo invocation, object boundParameters, string sourceDocument)
        {
            _isModuleInitializer = true;
            SetVariable("MyInvocation", invocation);
            SetVariable("PSBoundParameters", boundParameters);
            if (invocation.MyCommand is ExternalScriptInfo script)
                _moduleTypesOwner = PowerShellNativeFunctionHost.FindModuleTypeOwner(script.ScriptBlock.Ast);
            // Parse before any authored startup statements load types or register aliases.
            GetModuleDocument(sourceDocument, ModuleOperationFile(string.Empty));
        }

        /// <summary>Completes a compiled statement's explicit native execution-status transition.</summary>
        public void SetExecutionStatus(bool succeeded)
        {
            EnsureActive();
            _contract.WriteExecutionStatus(_executionContext, succeeded);
        }

        /// <summary>Writes one value to the active native output pipe without adding enumeration.</summary>
        public void WriteValue(object? value)
        {
            EnsureActive();
            PowerShellNativeOutput.Shared.Value.AddRecord(_pipe, value);
        }

        /// <summary>Writes a verbose record through the invocation's native command runtime.</summary>
        public void WriteVerbose(string message) { EnsureActive(); _runtime.WriteVerbose(message); }

        /// <summary>Writes a debug record through the invocation's native command runtime.</summary>
        public void WriteDebug(string message) { EnsureActive(); _runtime.WriteDebug(message); }

        /// <summary>Writes a warning record through the invocation's native command runtime.</summary>
        public void WriteWarning(string message) { EnsureActive(); _runtime.WriteWarning(message); }

        /// <summary>Writes an information record through the invocation's native command runtime.</summary>
        public void WriteInformation(string message)
        {
            EnsureActive();
            _runtime.WriteInformation(new InformationRecord(message, "PowerForge.Compiled"));
        }

        /// <summary>Writes a tagged host-information record through the native information stream.</summary>
        public void WriteHost(string message)
        {
            EnsureActive();
            var record = new InformationRecord(new HostInformationMessage { Message = message, NoNewLine = false }, "Write-Host");
            record.Tags.Add("PSHOST");
            _runtime.WriteInformation(record);
        }

        /// <summary>Writes an error record using the compiled stream operation's identity.</summary>
        public void WriteError(string message)
        {
            EnsureActive();
            _runtime.WriteError(new ErrorRecord(new InvalidOperationException(message),
                "PowerForge.CompiledCommandError", ErrorCategory.NotSpecified, null));
        }

        /// <summary>Uses native stringification while callbacks observe the active function's variables.</summary>
        public string Stringify(object? value)
        {
            EnsureActive();
            return _contract.Stringify.Value(_executionContext, value);
        }

        /// <summary>Formats an interpolated value using the host binder and this invocation's variables.</summary>
        public string InterpolateValue(object? value)
        {
            EnsureActive();
            return PowerShellNativeLanguageOperations.InterpolateValue(value, _executionContext);
        }

        /// <summary>Prevents a captured context from accessing a later invocation.</summary>
        public void Dispose() => _disposed = true;

        private void EnsureActive()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(PowerShellNativeFunctionContext));
        }
    }
}
