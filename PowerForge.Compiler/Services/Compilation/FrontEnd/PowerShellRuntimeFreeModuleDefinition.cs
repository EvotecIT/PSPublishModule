using System.Management.Automation.Language;

namespace PowerForge;

/// <summary>Declares one managed module's persistent storage and authored initializer syntax.</summary>
/// <remarks>Initializer operations still pass through the ordinary binder, analysis, and lowering.</remarks>
internal sealed class PowerShellRuntimeFreeModuleDefinition
{
    private PowerShellRuntimeFreeModuleDefinition(ParsedSourceDocument document,
        PowerShellBoundLocal[] fields, FunctionDefinitionAst initializer)
    {
        Document = document;
        Fields = fields;
        Initializer = initializer;
    }

    internal ParsedSourceDocument Document { get; }
    internal PowerShellImmutableArray<PowerShellBoundLocal> Fields { get; }
    internal FunctionDefinitionAst Initializer { get; }

    internal static PowerShellRuntimeFreeModuleDefinition? Discover(
        IReadOnlyList<ParsedSourceDocument> documents, ICollection<PowerShellSemanticDiagnostic> diagnostics,
        PowerShellCommandSemanticResolver? commandResolver = null,
        PowerShellCompilationCapability capabilities = PowerShellCompilationCapabilities.TypedLibrary)
    {
        commandResolver ??= new PowerShellCommandSemanticResolver(PowerShellCommandSemanticRegistry.Default);
        var localFunctionNames = documents.SelectMany(static document => document.SyntaxRoot.FindAll(
                static syntax => syntax is FunctionDefinitionAst, false).Cast<FunctionDefinitionAst>())
            .Select(static function => function.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Analyzer-only wrappers are views of these same statements, not additional modules.
        var candidates = documents.Where(static document => document.Errors.Length == 0 &&
                !document.Path.EndsWith(".powerforge-analysis.ps1", StringComparison.OrdinalIgnoreCase))
            .Select(document => (Document: document, Statements: GetInitializerStatements(document.SyntaxRoot, commandResolver, localFunctionNames, capabilities)))
            .Where(static candidate => candidate.Statements.Length > 0).ToArray();
        if (candidates.Length == 0) return null;
        if (candidates.Length != 1)
        {
            foreach (var candidate in candidates)
                Report(candidate.Document, candidate.Document.SyntaxRoot,
                    "A managed module requires one explicit initialization unit; ordering multiple initialization files is not yet qualified.", diagnostics);
            return null;
        }
        var source = candidates[0].Document;
        var statements = candidates[0].Statements;
        var root = source.SyntaxRoot;
        foreach (var parameter in root.ParamBlock?.Parameters ?? Enumerable.Empty<ParameterAst>())
        {
            if (!IsSupportedFieldType(parameter.StaticType))
                Report(source, parameter,
                    "Managed module constructor parameters require explicitly typed immutable scalar values.", diagnostics);
        }
        if (root.BeginBlock is not null || root.ProcessBlock is not null || root.DynamicParamBlock is not null ||
            root.GetType().GetProperty("CleanBlock")?.GetValue(root) is not null || root.EndBlock?.Traps?.Count > 0)
        {
            Report(source, root, "Managed module initialization requires an ordinary statement body without lifecycle clauses or traps.", diagnostics);
            return null;
        }
        var fields = new List<PowerShellBoundLocal>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var statement in statements)
        {
            if (statement is not AssignmentStatementAst assignment) continue;
            var declaration = assignment.Left;
            var constraint = declaration as ConvertExpressionAst;
            var variable = (constraint?.Child ?? declaration) as VariableExpressionAst;
            var type = constraint?.StaticType ?? InferReadOnlyField(assignment, documents);
            if (assignment.Operator != TokenKind.Equals || variable is null || !variable.VariablePath.IsScript ||
                type is null || !IsSupportedFieldType(type))
            {
                Report(source, statement,
                    "Persistent module declarations require an explicitly typed scalar or a read-only string, numeric or Boolean literal.", diagnostics);
                continue;
            }
            var name = variable.VariablePath.UserPath.Substring(7);
            if (PowerShellAssignmentTargetPolicy.IsReadOnlyAutomaticVariable(name) || name.Equals("null", StringComparison.OrdinalIgnoreCase))
            {
                Report(source, declaration, "Automatic variables and the null discard target cannot define managed module fields.", diagnostics);
                continue;
            }
            if (!IsSimpleName(name) || !names.Add(name))
            {
                Report(source, declaration, "Managed module fields require unique simple names under PowerShell's case-insensitive rules.", diagnostics);
                continue;
            }
            var span = PowerShellSourceParser.GetSpan(source, declaration.Extent);
            fields.Add(new PowerShellBoundLocal(new PowerShellSymbolId(PowerShellSymbolKind.ModuleState,
                source.DocumentId, name, span), new PowerShellTypeFact(type,
                constraint is null ? PowerShellTypeFactProvenance.Inferred : PowerShellTypeFactProvenance.Explicit,
                constraint is null ? "Read-only module literal." : "An authored module declaration fixes this instance field's CLR representation.")));
        }
        foreach (var function in documents.SelectMany(static document => document.SyntaxRoot.FindAll(
                     static node => node is FunctionDefinitionAst, searchNestedScriptBlocks: false)).Cast<FunctionDefinitionAst>())
        {
            var mapped = PowerShellClrSymbolMapper.MapIdentifier(function.Name);
            if (IsReservedMemberName(mapped))
                Report(source, root, "The authored function collides with a reserved managed module lifetime member.", diagnostics);
        }
        PowerShellRuntimeFreeModuleScopePolicy.Validate(documents, fields, diagnostics);
        var initializerName = "__PowerForgeInitializeModule_" + source.DocumentId.Substring(0, 16);
        if (documents.Any(document => document.SyntaxRoot.Find(static node => node is FunctionDefinitionAst, false) is not null &&
            document.SyntaxRoot.FindAll(static node => node is FunctionDefinitionAst, false).Cast<FunctionDefinitionAst>()
                .Any(function => function.Name.Equals(initializerName, StringComparison.OrdinalIgnoreCase))))
        {
            Report(source, root, "The authored function name collides with the managed module initializer identity.", diagnostics);
            return null;
        }
        var body = new ScriptBlockAst(root.Extent, (ParamBlockAst?)root.ParamBlock?.Copy(),
            new StatementBlockAst(root.Extent, statements.Select(static statement => (StatementAst)statement.Copy()), null), false);
        var initializer = new FunctionDefinitionAst(root.Extent, false, false, initializerName, null, body);
        return new PowerShellRuntimeFreeModuleDefinition(source, fields.ToArray(), initializer);
    }

    // An untyped variable may change its representation on any later write.
    // Admit only direct reads from explicit script scope in a return statement.
    private static Type? InferReadOnlyField(AssignmentStatementAst assignment, IReadOnlyList<ParsedSourceDocument> documents)
    {
        if (assignment.Left is not VariableExpressionAst { VariablePath.IsScript: true } field ||
            assignment.Right is not CommandExpressionAst initializer)
            return null;
        var type = initializer.Expression switch
        {
            ConstantExpressionAst { Value: string or int or long or double or decimal } literal => literal.Value.GetType(),
            VariableExpressionAst flag when flag.VariablePath.UserPath.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                                            flag.VariablePath.UserPath.Equals("false", StringComparison.OrdinalIgnoreCase) => typeof(bool),
            _ => null
        };
        if (type is null) return null;
        var name = field.VariablePath.UserPath;
        var fieldName = name.Substring("script:".Length);
        foreach (var document in documents)
        {
            if (document.Path.EndsWith(".powerforge-analysis.ps1", StringComparison.OrdinalIgnoreCase)) continue;
            // In the module initializer, unqualified and local variables can
            // name the same storage. A function's locals have their own scope.
            if (document.SyntaxRoot.Find(node => node is VariableExpressionAst candidate &&
                !candidate.VariablePath.IsScript &&
                candidate.VariablePath.UserPath.Split(':').Last().Equals(fieldName, StringComparison.OrdinalIgnoreCase),
                searchNestedScriptBlocks: false) is not null) return null;
            foreach (var reference in document.SyntaxRoot.FindAll(static node => node is VariableExpressionAst, true)
                         .Cast<VariableExpressionAst>())
            {
                if (ReferenceEquals(reference, field) ||
                    !reference.VariablePath.UserPath.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                if (reference.Parent is not CommandExpressionAst { Parent: PipelineAst { Parent: ReturnStatementAst } })
                    return null;
            }
        }
        return type;
    }

    private static StatementAst[] GetInitializerStatements(ScriptBlockAst root,
        PowerShellCommandSemanticResolver resolver, ISet<string> localFunctions, PowerShellCompilationCapability capabilities)
        => (root.EndBlock?.Statements ?? Enumerable.Empty<StatementAst>())
            .Where(statement => statement is not FunctionDefinitionAst && !IsDeclarationDirective(statement, resolver, localFunctions, capabilities)).ToArray();

    private static bool IsDeclarationDirective(StatementAst statement, PowerShellCommandSemanticResolver resolver,
        ISet<string> localFunctions, PowerShellCompilationCapability capabilities)
        => statement is PipelineAst { PipelineElements.Count: 1 } pipeline &&
           pipeline.PipelineElements[0] is CommandAst command &&
           command.InvocationOperator == TokenKind.Unknown && command.Redirections.Count == 0 &&
           command.GetCommandName()?.Equals("Export-ModuleMember", StringComparison.OrdinalIgnoreCase) == true &&
           resolver.Resolve(command, localFunctions, capabilities).Origin == PowerShellCommandSemanticOrigin.Missing &&
           command.CommandElements.Skip(1).All(IsLiteralExportArgument);

    // Only static export metadata can be omitted from the initializer. Dynamic arguments and
    // dot sourcing are executable syntax and must remain visible to canonical binding.
    private static bool IsLiteralExportArgument(CommandElementAst element)
        => element switch
        {
            StringConstantExpressionAst => true,
            ArrayLiteralAst array => array.Elements.All(static value => value is StringConstantExpressionAst),
            CommandParameterAst parameter =>
                (parameter.ParameterName.Equals("Function", StringComparison.OrdinalIgnoreCase) ||
                 parameter.ParameterName.Equals("Alias", StringComparison.OrdinalIgnoreCase) ||
                 parameter.ParameterName.Equals("Variable", StringComparison.OrdinalIgnoreCase) ||
                 parameter.ParameterName.Equals("Cmdlet", StringComparison.OrdinalIgnoreCase)) &&
                (parameter.Argument is null || IsLiteralExportArgument(parameter.Argument)),
            _ => false
        };

    private static bool IsSimpleName(string name)
        => name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') &&
           name.Skip(1).All(static character => char.IsLetterOrDigit(character) || character == '_');

    internal static bool IsReservedMemberName(string name)
        => name is "Dispose" or "Reset" or "__ResetCore" or "__ThrowIfDisposed" or "__ThrowIfActive" or "__ModuleState" or
            "__moduleSync" or "__moduleState" or "__moduleDisposed" or "__moduleActiveCalls";

    private static bool IsSupportedFieldType(Type type)
        => type == typeof(string) || type == typeof(bool) || type == typeof(char) ||
           type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
           type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong) ||
           type == typeof(float) || type == typeof(double) || type == typeof(decimal) ||
           type == typeof(DateTime) || type == typeof(TimeSpan) || type == typeof(Guid);

    private static void Report(ParsedSourceDocument document, Ast syntax, string message,
        ICollection<PowerShellSemanticDiagnostic> diagnostics)
        => diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2950", message,
            PowerShellSourceParser.GetSpan(document, syntax.Extent)));
}
