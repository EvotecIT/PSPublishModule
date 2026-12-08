namespace PowerForge.Generated.Runtime
{
    using System;
    using System.Management.Automation;
    using System.Management.Automation.Language;
    using System.Runtime.CompilerServices;

    public sealed partial class PowerShellStatementErrorContext
    {
        // Position belongs to the escaping exception, including a selected native
        // AST operation that restores its function context before this owner runs.
        private static readonly ConditionalWeakTable<Exception, IScriptExtent> ExpressionErrorExtents = new();

        private void RememberExpressionFailure(Exception error, IScriptExtent extent)
            => RememberNativeExpressionFailure(error, extent);

        internal static void RememberNativeExpressionFailure(Exception error, IScriptExtent extent)
            => ExpressionErrorExtents.GetValue(error, _ => extent);
        private NativeExpressionPosition _nativeExpressionPosition;
        private bool _hasNativeSequencePoint;
        private Action<IScriptExtent>? _nativePositionSink;

        internal void SetNativeSequencePoint(string file, int line, int column, int endLine, int endColumn, string sourceText)
        {
            ThrowIfDisposed();
            _nativeExpressionPosition = new NativeExpressionPosition(file, line, column, endLine, endColumn, sourceText);
            _hasNativeSequencePoint = true;
        }

        /// <summary>Retains the active SDK position before a command region restores its invocation context.</summary>
        internal Action<IScriptExtent> NativePositionSink => _nativePositionSink ??= AdoptNativeSequencePoint;

        private void AdoptNativeSequencePoint(IScriptExtent extent)
        {
            ThrowIfDisposed();
            _nativeExpressionPosition = new NativeExpressionPosition(extent);
            _hasNativeSequencePoint = true;
        }

        /// <summary>Preserves the extra error-variable observation of an escaping single-expression if value.</summary>
        internal void AppendEscapingConditionalError(Exception error)
        {
            ThrowIfDisposed();
            if (_nativeFunction is null) throw new InvalidOperationException("Conditional-value error routing requires a native function.");
            // The routed RuntimeException may wrap the authored command error. Appending the
            // wrapper itself creates an extra entry with no error ID on both supported hosts.
            NativeContract.Invoke(_contract.AppendErrorToVariables, _runtime,
                error is RuntimeException { ErrorRecord: { } record } ? record : error);
        }

        /// <summary>Tracks native expression sequence points without handling or reclassifying an error.</summary>
        internal T EvaluateNativeExpression<T>(Func<T> expression, string file, int line, int column,
            int endLine, int endColumn, string sourceText, bool postTestCondition = false)
        {
            ThrowIfDisposed();
            if (!postTestCondition || _contract.AdvancesPostTestConditionSequencePoint || !_hasNativeSequencePoint)
                SetNativeSequencePoint(file, line, column, endLine, endColumn, sourceText);
            try { return expression(); }
            catch (Exception error)
            {
                var position = _nativeExpressionPosition;
                RememberExpressionFailure(error, position.ToExtent());
                throw;
            }
        }

        /// <summary>Separates operand failures from invocation errors while retaining authored argument sequence points.</summary>
        internal TResult EvaluateNativeInvocation<TOperands, TResult>(Func<TOperands> operands, Func<TOperands, TResult> invocation)
        {
            ThrowIfDisposed();
            var evaluated = operands();
            // Actual variable-cell acquisition does not advance native position.
            // Authored argument statements do, and their latest point owns call failures.
            var position = _nativeExpressionPosition;
            var hasSequencePoint = _hasNativeSequencePoint;
            try { return invocation(evaluated); }
            catch (Exception error)
            {
                if (hasSequencePoint) RememberExpressionFailure(error, position.ToExtent());
                throw;
            }
        }

        // A successful nested assignment also advances the native sequence point.
        // Keep the latest coordinates for later condition checks; allocate
        // PowerShell source objects only when an exception actually escapes.
        private readonly struct NativeExpressionPosition
        {
            private readonly string _file, _sourceText;
            private readonly int _line, _column, _endLine, _endColumn;
            private readonly IScriptExtent? _authoredExtent;

            internal NativeExpressionPosition(string file, int line, int column, int endLine, int endColumn, string sourceText)
            {
                _file = file; _line = line; _column = column;
                _endLine = endLine; _endColumn = endColumn; _sourceText = sourceText;
                _authoredExtent = null;
            }

            internal NativeExpressionPosition(IScriptExtent extent)
            {
                // Keep the SDK extent itself. Reading Text can allocate a substring
                // even when this successful position is never reported as an error.
                this = default;
                _file = _sourceText = string.Empty;
                _authoredExtent = extent;
            }

            internal IScriptExtent ToExtent() => _authoredExtent ?? CreateExtent(_file, _line, _column, _endLine, _endColumn, _sourceText);
        }

        /// <summary>Uses the clause's captured frame and the native runtime's error routing for compiled statements.</summary>
        internal PowerShellStatementErrorContext(object functionContext, object executionContext, ICommandRuntime2 runtime,
            object outputPipe, string sourceName)
        {
            _contract = NativeContract.Shared;
            _nativeFunction = functionContext;
            _sourceName = sourceName ?? throw new ArgumentNullException(nameof(sourceName));
            _context = executionContext;
            _runtime = runtime;
            _outputPipe = outputPipe;
            var routing = _contract.ReadErrorRouting(_runtime);
            _errorPipe = routing.Pipe ?? throw new NotSupportedException("PowerShell's native ErrorOutputPipe is unavailable.");
            _mergeErrorToOutput = routing.Merge;
            _redirectError = routing.Redirect;
            _ownsVariableLists = true;
        }

        private void HandleNativeFunction(Exception error, NativeExpressionPosition fallback)
        {
            if (ExpressionErrorExtents.TryGetValue(error, out var extent))
                ExpressionErrorExtents.Remove(error);
            else
                extent = (_hasNativeSequencePoint ? _nativeExpressionPosition : fallback).ToExtent();
            var previousPoints = _contract.FunctionSequencePoints.GetValue(_nativeFunction);
            var previousIndex = _contract.FunctionCurrentSequencePointIndex.GetValue(_nativeFunction);
            var previousPropagation = _contract.GetRequired(_contract.PropagateExceptions, _context);
            try
            {
                _contract.FunctionSequencePoints.SetValue(_nativeFunction, new IScriptExtent[] { extent });
                _contract.FunctionCurrentSequencePointIndex.SetValue(_nativeFunction, 0);
                if (_handlerDepth != 0) _contract.PropagateExceptions.SetValue(_context, true, null);
                _contract.CheckActionPreference(_nativeFunction!, error);
            }
            finally
            {
                _contract.PropagateExceptions.SetValue(_context, previousPropagation, null);
                _contract.FunctionCurrentSequencePointIndex.SetValue(_nativeFunction, previousIndex);
                _contract.FunctionSequencePoints.SetValue(_nativeFunction, previousPoints);
            }
        }
    }
}
