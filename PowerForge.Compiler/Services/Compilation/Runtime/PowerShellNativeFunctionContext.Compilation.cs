namespace PowerForge.Generated.Runtime
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Linq.Expressions;
    using System.Management.Automation;
    using System.Management.Automation.Language;
    using System.Reflection;

    public sealed partial class PowerShellNativeFunctionContext
    {
        private static void ValidateSelectedSyntax(ParseError[] documentErrors, string fragment, string parameterName)
        {
            if (documentErrors.Length == 0) return;
            // A source document can contain another command's newer syntax. Only a matched,
            // independently valid fragment reaches compilation; unrelated recovered ASTs do not.
            Parser.ParseInput(fragment, out _, out var fragmentErrors);
            if (fragmentErrors.Length != 0)
                throw new ArgumentException(fragmentErrors[0].Message, parameterName);
        }

        // Builds narrowly selected native AST operations against the invocation's existing
        // execution context and local tuple. It never creates another scope or runs a body.
        private sealed class NativeAstCompiler
        {
            private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            internal Type CompilerType { get; }
            internal object Compiler { get; }
            internal ParameterExpression Context { get; }
            internal ParameterExpression RightHandSide { get; } = Expression.Parameter(typeof(Func<object?>), "rightHandSide");
            internal List<Expression> Expressions { get; }
            internal List<ParameterExpression> Temporaries { get; }
            private readonly IScriptExtent _fallbackExtent;
            private readonly bool _preserveSelectedSequencePoints;

            internal NativeAstCompiler(PowerShellNativeFunctionContext owner, ScriptBlockAst ast, bool assignmentVariables = false,
                bool preserveSelectedSequencePoints = false, VariableExpressionAst? directLocalRead = null)
            {
                _preserveSelectedSequencePoints = preserveSelectedSequencePoints;
                _fallbackExtent = ast.EndBlock.Statements[0].Extent;
                var assembly = typeof(PSObject).Assembly;
                CompilerType = assembly.GetType("System.Management.Automation.Language.Compiler", true)!;
                var analysisType = assembly.GetType("System.Management.Automation.Language.VariableAnalysis", true)!;
                var functionScript = (ScriptBlock)owner.FunctionContext.GetType().GetField("_scriptBlock", Instance)!
                    .GetValue(owner.FunctionContext)!;
                var usesCmdletBinding = (bool)typeof(ScriptBlock).GetProperty("UsesCmdletBinding", Instance)!
                    .GetValue(functionScript, null)!;
                var analyze = analysisType.GetMethods(Static).Single(method => method.Name == "Analyze" && method.GetParameters().Length == 3);
                PowerShellNativeFunctionHost.Invoke(analyze, null, new object[] { ast, true, usesCmdletBinding });
                Compiler = Activator.CreateInstance(CompilerType, nonPublic: true)!;
                CompilerType.GetProperty("Optimize", Instance)!.SetValue(Compiler, assignmentVariables && owner._optimized, null);
                CompilerType.GetField("_compilingScriptCmdlet", Instance)!.SetValue(Compiler, usesCmdletBinding);
                CompilerType.GetField("_switchTupleIndex", Instance)!.SetValue(Compiler, -2);
                CompilerType.GetField("_foreachTupleIndex", Instance)!.SetValue(Compiler, -2);

                // Analysis keeps ordinary variables dynamic. Automatic slots are emitted against
                // this invocation's actual tuple, rather than allocating a region-local scope.
                var tupleType = owner._contract.LocalsTuple.GetValue(owner.FunctionContext)!.GetType();
                if (owner._optimized && (assignmentVariables || directLocalRead is not null))
                {
                    var tuple = owner._contract.LocalsTuple.GetValue(owner.FunctionContext)!;
                    var names = GetLocalNameMap(tuple);
                    var tupleIndex = typeof(VariableExpressionAst).GetProperty("TupleIndex", Instance)!;
                    // Assignment regions supply their own native storage policy. A hosted
                    // pipeline can restore only the exact read marked by enclosing flow analysis.
                    var variables = assignmentVariables
                        ? ast.FindAll(node => node is VariableExpressionAst, searchNestedScriptBlocks: false).Cast<VariableExpressionAst>()
                        : new[] { directLocalRead! };
                    foreach (var variable in variables)
                    {
                        var path = variable.VariablePath;
                        var name = path.IsLocal ? path.UserPath.Substring(6) : path.UserPath;
                        if ((path.IsUnqualified || path.IsLocal) && names.TryGetValue(name, out var index))
                            tupleIndex.SetValue(variable, index, null);
                    }
                }
                var locals = Expression.Variable(tupleType, "locals");
                CompilerType.GetProperty("LocalVariablesTupleType", Instance)!.SetValue(Compiler, tupleType, null);
                CompilerType.GetProperty("LocalVariablesParameter", Instance)!.SetValue(Compiler, locals, null);
                Context = (ParameterExpression)(CompilerType.GetField("s_functionContext", Static) ??
                    CompilerType.GetField("_functionContext", Static) ??
                    throw new NotSupportedException("PowerShell's native compiler context parameter is unavailable.")).GetValue(null)!;
                var execution = (ParameterExpression)(CompilerType.GetField("s_executionContextParameter", Static) ??
                    CompilerType.GetField("_executionContextParameter", Static) ??
                    throw new NotSupportedException("PowerShell's native compiler execution parameter is unavailable.")).GetValue(null)!;
                Expressions = new List<Expression>
                {
                    Expression.Assign(execution, Expression.Field(Context, owner._contract.ExecutionContext)),
                    Expression.Assign(locals, Expression.Convert(Expression.Field(Context, owner._contract.LocalsTuple), tupleType))
                };
                Temporaries = new List<ParameterExpression> { execution, locals };
            }

            internal object? Invoke(string method, params object[] arguments)
                => PowerShellNativeFunctionHost.Invoke(CompilerType.GetMethod(method, Instance)!, Compiler, arguments);

            internal NativeAstOperation Compile(bool preferInterpretation = false)
                => Compile(RightHandSide, preferInterpretation);

            internal NativeAstOperation Compile(ParameterExpression operand, bool preferInterpretation = false)
            {
                var lambda = Expression.Lambda(Expression.Block(typeof(object), Temporaries, Expressions), Context, operand);
                var context = Expression.Parameter(typeof(object), "context");
                var input = Expression.Parameter(typeof(object), "input");
                var body = Expression.Lambda<Func<object, object?, object?>>(
                    Expression.Invoke(lambda, Expression.Convert(context, Context.Type), Expression.Convert(input, operand.Type)), context, input)
                    .Compile(preferInterpretation);
                var points = ((IEnumerable<IScriptExtent>)CompilerType.GetField("_sequencePoints", Instance)!.GetValue(Compiler)!).ToArray();
                var hasCompiledSequencePoints = _preserveSelectedSequencePoints && points.Length != 0;
                if (points.Length == 0) points = new[] { _fallbackExtent };
                return new NativeAstOperation(body, points, hasCompiledSequencePoints);
            }
        }

        private sealed class NativeAstOperation
        {
            private static readonly Lazy<NativeSequenceAccess> SequenceAccess = new(() => new NativeSequenceAccess());
            private readonly Func<object, object?, object?> _body;
            private readonly IScriptExtent[] _points;
            private readonly bool _hasCompiledSequencePoints;

            internal NativeAstOperation(Func<object, object?, object?> body, IScriptExtent[] points,
                bool hasCompiledSequencePoints)
            {
                _body = body;
                _points = points;
                _hasCompiledSequencePoints = hasCompiledSequencePoints;
            }

            internal object? Invoke(object context, Func<object?>? rightHandSide = null, bool rightHandSideFirst = false,
                Action<IScriptExtent>? completedPosition = null)
                => InvokeCore(context, rightHandSide, rightHandSideFirst, completedPosition);

            internal void WriteValue(object context, object? value) => InvokeCore(context, value, false, null);

            private object? InvokeCore(object context, object? input, bool rightHandSideFirst, Action<IScriptExtent>? completedPosition)
            {
                var sequence = SequenceAccess.Value;
                var previous = sequence.Read(context);
                AssignmentRightHandSide? assignment = null;
                if (_hasCompiledSequencePoints && rightHandSideFirst && input is Func<object?> evaluateRightHandSide)
                {
                    assignment = new AssignmentRightHandSide(evaluateRightHandSide);
                    input = (Func<object?>)assignment.Evaluate;
                }
                try
                {
                    sequence.Write(context, _points, 0);
                    var result = _body(context, input);
                    // The caller retains the actual authored position before
                    // finally restores the surrounding SDK context and index.
                    if (completedPosition is not null && _hasCompiledSequencePoints)
                    {
                        var completedIndex = sequence.Read(context).Index;
                        if (completedIndex >= 0 && completedIndex < _points.Length)
                            completedPosition(_points[completedIndex]);
                    }
                    return result;
                }
                catch (Exception error) when (PowerShellStatementErrorContext.IsOperationFailure(error))
                {
                    var index = sequence.Read(context).Index;
                    // A simple assignment's RHS precedes the target. Compound assignment
                    // has already visited its key, so its point remains active on RHS failure.
                    if (_hasCompiledSequencePoints && assignment is not { Failed: true } && index >= 0 && index < _points.Length)
                        PowerShellStatementErrorContext.RememberNativeExpressionFailure(error, _points[index]);
                    throw;
                }
                finally
                {
                    sequence.Write(context, previous.Points, previous.Index);
                }
            }

            // Capturing this flag in InvokeCore would allocate a closure even for operations
            // that do not evaluate an assignment RHS.
            private sealed class AssignmentRightHandSide
            {
                private readonly Func<object?> _evaluate;

                internal AssignmentRightHandSide(Func<object?> evaluate) => _evaluate = evaluate;

                internal bool Failed { get; private set; }

                internal object? Evaluate()
                {
                    try { return _evaluate(); }
                    catch { Failed = true; throw; }
                }
            }
        }

        private sealed class NativeSequenceAccess
        {
            internal readonly Func<object, (IScriptExtent[]? Points, int Index)> Read;
            internal readonly Action<object, IScriptExtent[]?, int> Write;

            internal NativeSequenceAccess()
            {
                var contract = PowerShellNativeFunctionHost.NativeContract.Shared;
                var context = Expression.Parameter(typeof(object), "context");
                var nativeContext = Expression.Convert(context, contract.FunctionContextType);
                var pointsField = Expression.Field(nativeContext, contract.SequencePoints);
                var indexField = Expression.Field(nativeContext, contract.SequenceIndex);
                var sequenceType = typeof(ValueTuple<IScriptExtent[], int>);
                var snapshot = sequenceType.GetConstructor(new[] { typeof(IScriptExtent[]), typeof(int) })!;
                Read = Expression.Lambda<Func<object, (IScriptExtent[]? Points, int Index)>>(
                    Expression.New(snapshot, pointsField, indexField), context).Compile();

                var points = Expression.Parameter(typeof(IScriptExtent[]), "points");
                var index = Expression.Parameter(typeof(int), "index");
                var update = Expression.Block(Expression.Assign(pointsField, points),
                    Expression.Assign(indexField, index), Expression.Empty());
                Write = Expression.Lambda<Action<object, IScriptExtent[]?, int>>(update, context, points, index).Compile();
            }
        }
    }
}
