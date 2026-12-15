using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerForge;

/// <summary>Classifies parameter types by the generated surface that can preserve them.</summary>
internal static class PowerShellCompilationParameterTypePolicy
{
    internal static TypeConstraintAst? FindUnresolvedAuthoredType(ParameterAst parameter)
        => parameter.Attributes.OfType<TypeConstraintAst>()
            .FirstOrDefault(static constraint => constraint.TypeName.GetReflectionType() is null);

    internal static bool IsHostProvidedParameterType(string name)
        // Microsoft.PowerShell.Commands.Utility supplies this public type on both
        // supported PowerShell hosts even when the compiler process has not loaded it.
        => name.Equals("Microsoft.PowerShell.Commands.WebRequestSession", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("Microsoft.PowerShell.Commands.GroupInfo", StringComparison.OrdinalIgnoreCase);

    /// <summary>Qualifies construction of host-provided data without adding a generated assembly reference.</summary>
    internal static bool IsHostProvidedConstructorReceiver(TypeExpressionAst expression,
        PowerShellCompilationCapability capabilities)
        => capabilities.HasFlag(PowerShellCompilationCapability.PowerShellHostTypes) &&
           IsHostProvidedParameterType(expression.TypeName.FullName) &&
           expression.Parent is InvokeMemberExpressionAst { Static: true, Member: StringConstantExpressionAst member } invocation &&
           ReferenceEquals(invocation.Expression, expression) &&
           member.Value.Equals("new", StringComparison.OrdinalIgnoreCase);

    private static readonly HashSet<string> PowerShellHostTypeNames = new(StringComparer.Ordinal)
    {
        typeof(PSCredential).FullName!,
        typeof(PSObject).FullName!,
        typeof(PSCustomObject).FullName!,
        typeof(ScriptBlock).FullName!,
        typeof(SwitchParameter).FullName!
    };

    // These SDK data contracts exist on both supported hosts. They require the
    // artifact's PowerShell reference, not a runtime-free CLR target. Match the
    // actual SDK Type identities rather than admitting arbitrary same-name types.
    private static readonly HashSet<Type> PowerShellHostDataTypes = new()
    {
        typeof(PSSerializer),
        typeof(ErrorRecord),
        typeof(ActionPreference),
        typeof(ActionPreferenceStopException),
        typeof(ErrorCategory),
        typeof(PSMemberTypes),
        typeof(CommandInfo),
        // Invocation metadata is borrowed from the caller's active PowerShell frame.
        typeof(InvocationInfo),
        // Command descriptions and proxy source generation retain active-host SDK semantics.
        typeof(CommandMetadata),
        typeof(ProxyCommand),
        // Active-host command metadata and borrowed CIM sessions keep SDK identity.
        typeof(Cmdlet),
        typeof(Microsoft.Management.Infrastructure.CimSession),
        typeof(Microsoft.Management.Infrastructure.CimClass),
        // Caller-owned variable cells require the native invocation and host binding.
        typeof(PSReference),
        // Execution objects remain caller-owned and use the active native binder.
        typeof(PowerShell),
        typeof(System.Management.Automation.Runspaces.Runspace),
        typeof(System.Management.Automation.Runspaces.RunspacePool),
        typeof(System.Management.Automation.Runspaces.RunspaceFactory),
        // Sessions preserve the caller-owned remote runspace through native parameter binding.
        typeof(System.Management.Automation.Runspaces.PSSession),
        // Mutable coordinate values retain SDK binding and value-copy semantics.
        typeof(System.Management.Automation.Host.Coordinates),
        // Borrowed event records keep the Windows host's binding and caller-owned handles.
        typeof(System.Diagnostics.Eventing.Reader.EventLogRecord),
        // Borrowed AD access rules retain native pipeline binding and the active Windows host's identity.
        typeof(System.DirectoryServices.ActiveDirectoryAccessRule),
        typeof(Parser),
        typeof(HashtableAst),
        // Borrowed syntax nodes and completion values retain active-host SDK identity.
        typeof(Ast),
        typeof(FunctionDefinitionAst),
        typeof(CompletionResultType),
        // Invocation objects retain the active host's identity and native storage.
        typeof(SessionState),
        typeof(PSCmdlet),
        typeof(PSVariable),
        typeof(RuntimeDefinedParameter),
        typeof(RuntimeDefinedParameterDictionary),
        typeof(CommandTypes),
        typeof(WildcardPattern),
        typeof(System.Management.Automation.Runspaces.InitialSessionState),
        typeof(CommandAst),
        typeof(IScriptPosition),
        typeof(ParameterAttribute),
        typeof(AliasAttribute),
        typeof(System.Collections.ObjectModel.Collection<Attribute>),
        typeof(LanguagePrimitives),
        typeof(TokenKind),
        typeof(CodeGeneration)
    };

    // These objects use the active SDK or Windows directory assembly. The
    // native binder owns their identity and the caller keeps their lifetime.
    private static readonly HashSet<Type> NativeInteropTypes = new()
    {
        typeof(PSModuleInfo),
        typeof(PSLanguageMode),
        typeof(Token),
        typeof(CommandCompletion),
        typeof(PagingParameters),
        typeof(System.Management.Automation.Internal.CommonParameters),
        typeof(System.Management.Automation.Internal.ShouldProcessParameters),
        typeof(System.Management.Automation.Internal.TransactionParameters),
        typeof(System.Diagnostics.EventLogEntryType),
        typeof(System.Diagnostics.EventLog),
        typeof(System.DirectoryServices.ActiveDirectory.Domain),
        typeof(System.DirectoryServices.DirectoryEntry),
        typeof(System.DirectoryServices.DirectorySearcher),
        typeof(System.DirectoryServices.SearchScope),
        typeof(System.DirectoryServices.AuthenticationTypes)
    };

    internal static bool IsQualifiedHostDataType(Type type, string? targetFramework = null)
        => type.IsArray && type.GetArrayRank() == 1
            ? IsQualifiedHostDataType(type.GetElementType()!, targetFramework)
            : IsHostDataType(type) ||
              type.IsConstructedGenericType && Classify(type, targetFramework)
                  .HasFlag(PowerShellCompilationParameterTypeCapability.PowerShellHost);

    internal static PowerShellCompilationParameterTypeCapability Classify(Type type, string? targetFramework)
    {
        if (IsHostDataType(type))
            return PowerShellCompilationParameterTypeCapability.ClrMethod |
                   PowerShellCompilationParameterTypeCapability.PowerShellHost;
        if (type.IsArray)
        {
            if (type.GetArrayRank() != 1 || !PowerShellGeneratedElementTypePolicy.IsRepresentable(type.GetElementType()!, targetFramework))
                return PowerShellCompilationParameterTypeCapability.None;
            var element = Classify(type.GetElementType()!, targetFramework);
            if (!element.HasFlag(PowerShellCompilationParameterTypeCapability.ClrMethod))
                return PowerShellCompilationParameterTypeCapability.None;
            return PowerShellTypedExecutableParameterPolicy.IsSupported(type)
                ? element
                : element & ~PowerShellCompilationParameterTypeCapability.ProcessArgument;
        }

        if (type.IsGenericType)
        {
            if (type.ContainsGenericParameters ||
                !PowerShellGeneratedTypePolicy.IsSupportedContainerDefinition(type.GetGenericTypeDefinition(), targetFramework) ||
                !type.GetGenericArguments().All(argument => PowerShellGeneratedElementTypePolicy.IsRepresentable(argument, targetFramework)))
                return PowerShellCompilationParameterTypeCapability.None;
            var arguments = type.GetGenericArguments().Select(argument => Classify(argument, targetFramework)).ToArray();
            if (arguments.Any(argument => !argument.HasFlag(PowerShellCompilationParameterTypeCapability.ClrMethod)))
                return PowerShellCompilationParameterTypeCapability.None;
            var container = PowerShellCompilationParameterTypeCapability.ClrMethod;
            if (arguments.Any(argument => argument.HasFlag(PowerShellCompilationParameterTypeCapability.PowerShellHost)))
                container |= PowerShellCompilationParameterTypeCapability.PowerShellHost;
            if (PowerShellTypedExecutableParameterPolicy.IsSupported(type))
                container |= PowerShellCompilationParameterTypeCapability.ProcessArgument;
            return container;
        }

        var result = PowerShellCompilationParameterTypeCapability.None;
        if (PowerShellGeneratedTypePolicy.IsSupported(type, targetFramework))
            result |= PowerShellCompilationParameterTypeCapability.ClrMethod;
        else if (PowerShellHostDataTypes.Contains(type) ||
                 type.FullName is { } fullName && PowerShellHostTypeNames.Contains(fullName))
            result |= PowerShellCompilationParameterTypeCapability.ClrMethod |
                      PowerShellCompilationParameterTypeCapability.PowerShellHost;

        if (PowerShellTypedExecutableParameterPolicy.IsSupported(type))
            result |= PowerShellCompilationParameterTypeCapability.ProcessArgument;
        return result;
    }

    internal static PowerShellCompilationParameterTypeCapability ClassifyUntyped(
        PowerShellCompilationCapability capabilities)
        // Local calls in a standalone executable can preserve the original CLR
        // value. This does not grant process argument binding or dynamic dispatch.
        => capabilities == PowerShellCompilationCapabilities.TypedExecutable
            ? PowerShellCompilationParameterTypeCapability.ClrMethod
            : CanUseUntypedObject(capabilities)
            ? PowerShellCompilationParameterTypeCapability.ClrMethod |
              PowerShellCompilationParameterTypeCapability.PowerShellHost
            : PowerShellCompilationParameterTypeCapability.None;

    internal static bool CanUseUntypedObject(PowerShellCompilationCapability capabilities)
        => capabilities == PowerShellCompilationCapabilities.TypedExecutable ||
           capabilities.HasFlag(PowerShellCompilationCapability.UntypedObjectParameters);

    internal static bool CanUseInMethod(
        Type type,
        string? targetFramework,
        PowerShellCompilationCapability capabilities)
    {
        var classified = Classify(type, targetFramework);
        if (!classified.HasFlag(PowerShellCompilationParameterTypeCapability.ClrMethod))
            return false;
        if (RequiresNativeFunctionBinding(type) &&
            !capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding))
            return false;
        return !classified.HasFlag(PowerShellCompilationParameterTypeCapability.PowerShellHost) ||
               capabilities.HasFlag(PowerShellCompilationCapability.PowerShellHostTypes);
    }

    // Qualified SDK identity and value-copy rules require native binding, including containers.
    private static bool IsHostDataType(Type type)
        => PowerShellHostDataTypes.Contains(type) || NativeInteropTypes.Contains(type) ||
           IsHostUtilityDataType(type) ||
           type.IsVisible && type.Assembly == typeof(Ast).Assembly && typeof(Ast).IsAssignableFrom(type);

    private static bool IsHostUtilityDataType(Type type)
        => type.FullName == "Microsoft.PowerShell.Commands.GroupInfo" &&
           type.Assembly.GetName().Name == "Microsoft.PowerShell.Commands.Utility";

    private static bool RequiresNativeFunctionBinding(Type type)
        => NativeInteropTypes.Contains(type) || type == typeof(PSReference) || type == typeof(PowerShell) ||
           IsHostUtilityDataType(type) ||
           type == typeof(Ast) || type == typeof(FunctionDefinitionAst) || type == typeof(CompletionResultType) ||
           type == typeof(SessionState) || type == typeof(PSCmdlet) || type == typeof(PSVariable) ||
           type == typeof(RuntimeDefinedParameter) || type == typeof(RuntimeDefinedParameterDictionary) ||
           type == typeof(CommandTypes) || type == typeof(WildcardPattern) ||
           type == typeof(System.Management.Automation.Runspaces.InitialSessionState) ||
           type == typeof(CommandAst) || type == typeof(IScriptPosition) ||
           type == typeof(ParameterAttribute) || type == typeof(AliasAttribute) ||
           type == typeof(System.Collections.ObjectModel.Collection<Attribute>) ||
           type == typeof(LanguagePrimitives) || type == typeof(TokenKind) || type == typeof(CodeGeneration) ||
           type.IsVisible && type.Assembly == typeof(Ast).Assembly && typeof(Ast).IsAssignableFrom(type) ||
           type == typeof(CommandMetadata) || type == typeof(ProxyCommand) ||
           type == typeof(InvocationInfo) ||
           type == typeof(Cmdlet) ||
           type == typeof(Microsoft.Management.Infrastructure.CimSession) ||
           type == typeof(Microsoft.Management.Infrastructure.CimClass) ||
           type == typeof(System.Management.Automation.Runspaces.Runspace) ||
           type == typeof(System.Management.Automation.Runspaces.RunspacePool) ||
           type == typeof(System.Management.Automation.Runspaces.RunspaceFactory) ||
           type == typeof(System.Management.Automation.Runspaces.PSSession) ||
           type == typeof(System.Management.Automation.Host.Coordinates) ||
           type == typeof(System.Diagnostics.Eventing.Reader.EventLogRecord) ||
           type == typeof(System.DirectoryServices.ActiveDirectoryAccessRule) ||
           type.IsArray && RequiresNativeFunctionBinding(type.GetElementType()!) ||
           type.IsConstructedGenericType && type.GetGenericArguments().Any(RequiresNativeFunctionBinding);
}
