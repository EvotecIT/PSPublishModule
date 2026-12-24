using System.Collections.Generic;
using System.Runtime.Serialization;

namespace PowerForge;

/// <summary>
/// Help/documentation data extracted from PowerShell for markdown generation.
/// </summary>
[DataContract]
internal sealed class DocumentationExtractionPayload
{
    /// <summary>Module name discovered during extraction.</summary>
    [DataMember(Name = "moduleName")]
    public string ModuleName { get; set; } = string.Empty;

    /// <summary>Module version from the manifest, when available.</summary>
    [DataMember(Name = "moduleVersion")]
    public string? ModuleVersion { get; set; }

    /// <summary>Module GUID from the manifest, when available.</summary>
    [DataMember(Name = "moduleGuid")]
    public string? ModuleGuid { get; set; }

    /// <summary>Module description from the manifest, when available.</summary>
    [DataMember(Name = "moduleDescription")]
    public string? ModuleDescription { get; set; }

    /// <summary>HelpInfo URI from the manifest (for updatable help), when available.</summary>
    [DataMember(Name = "helpInfoUri")]
    public string? HelpInfoUri { get; set; }

    /// <summary>Project URI (PrivateData.PSData.ProjectUri), when available.</summary>
    [DataMember(Name = "projectUri")]
    public string? ProjectUri { get; set; }

    /// <summary>Extracted command help entries.</summary>
    [DataMember(Name = "commands")]
    public List<DocumentationCommandHelp> Commands { get; set; } = new();       

    /// <summary>Warnings raised while collecting help metadata.</summary>
    [DataMember(Name = "warnings")]
    public List<string> Warnings { get; set; } = new();
}

/// <summary>
/// Extracted help information for a single command.
/// </summary>
[DataContract]
internal sealed class DocumentationCommandHelp
{
    /// <summary>Command name (Verb-Noun).</summary>
    [DataMember(Name = "name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Command type (Cmdlet/Function).</summary>
    [DataMember(Name = "commandType")]
    public string CommandType { get; set; } = string.Empty;

    /// <summary>Whether PowerShell supplies the standard WhatIf and Confirm parameters.</summary>
    [DataMember(Name = "supportsShouldProcess", EmitDefaultValue = false)]
    public bool SupportsShouldProcess { get; set; }

    /// <summary>Online help URI declared in the command's metadata, when available.</summary>
    [DataMember(Name = "helpUri")]
    public string? HelpUri { get; set; }

    /// <summary>
    /// Full name of the implementing .NET type for cmdlets (from <c>Get-Command</c>), when available.
    /// Empty for script functions.
    /// </summary>
    [DataMember(Name = "implementingType")]
    public string? ImplementingType { get; set; }

    /// <summary>
    /// Assembly path for cmdlets (from <c>Get-Command</c>), when available.
    /// Empty for script functions.
    /// </summary>
    [DataMember(Name = "assemblyPath")]
    public string? AssemblyPath { get; set; }

    /// <summary>Default parameter set name, when available.</summary>
    [DataMember(Name = "defaultParameterSet")]
    public string? DefaultParameterSet { get; set; }

    /// <summary>Synopsis text (short description).</summary>
    [DataMember(Name = "synopsis")]
    public string Synopsis { get; set; } = string.Empty;

    /// <summary>Full description text.</summary>
    [DataMember(Name = "description")]
    public string Description { get; set; } = string.Empty;

    /// <summary>Syntax blocks (per parameter set).</summary>
    [DataMember(Name = "syntax")]
    public List<DocumentationSyntaxHelp> Syntax { get; set; } = new();

    /// <summary>Prevents writers from synthesizing syntax after every collected set was removed as unreachable.</summary>
    internal bool SuppressSyntheticSyntax { get; set; }

    /// <summary>Parameter documentation entries.</summary>
    [DataMember(Name = "parameters")]
    public List<DocumentationParameterHelp> Parameters { get; set; } = new();

    /// <summary>Examples.</summary>
    [DataMember(Name = "examples")]
    public List<DocumentationExampleHelp> Examples { get; set; } = new();       

    /// <summary>Input types (from Get-Help).</summary>
    [DataMember(Name = "inputs")]
    public List<DocumentationTypeHelp> Inputs { get; set; } = new();

    /// <summary>Runtime pipeline input metadata captured from CommandInfo before reconciliation.</summary>
    [DataMember(Name = "runtimeInputs")]
    public List<DocumentationTypeHelp> RuntimeInputs { get; set; } = new();

    /// <summary>Return/output types (from Get-Help).</summary>
    [DataMember(Name = "outputs")]
    public List<DocumentationTypeHelp> Outputs { get; set; } = new();

    /// <summary>Authored output metadata captured from Get-Help before reconciliation.</summary>
    [DataMember(Name = "authoredOutputs")]
    public List<DocumentationTypeHelp> AuthoredOutputs { get; set; } = new();

    /// <summary>Runtime output metadata captured from CommandInfo before reconciliation.</summary>
    [DataMember(Name = "runtimeOutputs")]
    public List<DocumentationTypeHelp> RuntimeOutputs { get; set; } = new();

    /// <summary>Related links (from Get-Help).</summary>
    [DataMember(Name = "relatedLinks")]
    public List<DocumentationLinkHelp> RelatedLinks { get; set; } = new();

    /// <summary>Optional notes / alerts for the command.</summary>
    [DataMember(Name = "notes")]
    public List<DocumentationNoteHelp> Notes { get; set; } = new();
}

/// <summary>
/// Extracted input/output type help entry.
/// </summary>
[DataContract]
internal sealed class DocumentationTypeHelp
{
    /// <summary>Tracks one-time lossless rendering of XML-bound identity text.</summary>
    public bool IdentityTextNormalized { get; set; }

    /// <summary>Raw type name retained for XML documentation lookup before display encoding.</summary>
    public string LookupName { get; set; } = string.Empty;

    /// <summary>Raw CLR type name retained for XML documentation lookup before display encoding.</summary>
    public string LookupClrTypeName { get; set; } = string.Empty;

    /// <summary>Type name.</summary>
    [DataMember(Name = "name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Lossless UTF-16 transport for the type name.</summary>
    [DataMember(Name = "nameCodeUnits")]
    public string? NameCodeUnits { get; set; }

    /// <summary>
    /// CLR full type name when known. This is used for binary-module XML doc enrichment.
    /// </summary>
    [DataMember(Name = "clrTypeName")]
    public string ClrTypeName { get; set; } = string.Empty;

    /// <summary>Lossless UTF-16 transport for the CLR type name.</summary>
    [DataMember(Name = "clrTypeNameCodeUnits")]
    public string? ClrTypeNameCodeUnits { get; set; }

    /// <summary>Canonical CLR type identity observed inside the target PowerShell host.</summary>
    [DataMember(Name = "canonicalTypeName")]
    public string CanonicalTypeName { get; set; } = string.Empty;

    /// <summary>Lossless UTF-16 transport for the canonical CLR identity.</summary>
    [DataMember(Name = "canonicalTypeNameCodeUnits")]
    public string? CanonicalTypeNameCodeUnits { get; set; }

    /// <summary>Assembly-qualified runtime type identity used to disambiguate colliding display names.</summary>
    [DataMember(Name = "assemblyQualifiedName", EmitDefaultValue = false)]
    public string? AssemblyQualifiedName { get; set; }

    /// <summary>Lossless UTF-16 transport for the assembly-qualified runtime type identity.</summary>
    [DataMember(Name = "assemblyQualifiedNameCodeUnits", EmitDefaultValue = false)]
    public string? AssemblyQualifiedNameCodeUnits { get; set; }

    /// <summary>Process-local structural identity used to retain distinct runtime Type instances.</summary>
    [DataMember(Name = "runtimeIdentity")]
    public string RuntimeIdentity { get; set; } = string.Empty;

    /// <summary>Type description.</summary>
    [DataMember(Name = "description")]
    public string Description { get; set; } = string.Empty;
}

/// <summary>
/// Extracted related link (text + uri).
/// </summary>
[DataContract]
internal sealed class DocumentationLinkHelp
{
    /// <summary>Link text.</summary>
    [DataMember(Name = "text")]
    public string Text { get; set; } = string.Empty;

    /// <summary>Link URI.</summary>
    [DataMember(Name = "uri")]
    public string Uri { get; set; } = string.Empty;
}

/// <summary>
/// Extracted note / alert entry for a command.
/// </summary>
[DataContract]
internal sealed class DocumentationNoteHelp
{
    /// <summary>Optional note title.</summary>
    [DataMember(Name = "title")]
    public string Title { get; set; } = string.Empty;

    /// <summary>Note body text.</summary>
    [DataMember(Name = "text")]
    public string Text { get; set; } = string.Empty;
}

/// <summary>
/// Syntax block for a command parameter set.
/// </summary>
[DataContract]
internal sealed class DocumentationSyntaxHelp
{
    /// <summary>Parameter set name.</summary>
    [DataMember(Name = "name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>True when this is the default parameter set.</summary>
    [DataMember(Name = "isDefault")]
    public bool IsDefault { get; set; }

    /// <summary>Rendered syntax line.</summary>
    [DataMember(Name = "text")]
    public string Text { get; set; } = string.Empty;

    /// <summary>Runtime parameters observed in this particular syntax context.</summary>
    [DataMember(Name = "parameterNames")]
    public List<string>? ParameterNames { get; set; }
}

/// <summary>
/// Documentation for a single parameter.
/// </summary>
[DataContract]
internal sealed class DocumentationParameterHelp
{
    /// <summary>Parameter name.</summary>
    [DataMember(Name = "name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Parameter type name.</summary>
    [DataMember(Name = "type")]
    public string Type { get; set; } = string.Empty;

    /// <summary>Full CLR identity captured from the target runtime before display normalization.</summary>
    [DataMember(Name = "runtimeTypeName")]
    public string RuntimeTypeName { get; set; } = string.Empty;

    /// <summary>Runtime <see cref="Type.FullName"/> captured for exact Get-Help identity matching.</summary>
    [DataMember(Name = "runtimeClrTypeName")]
    public string RuntimeClrTypeName { get; set; } = string.Empty;

    /// <summary>Underlying nullable type name captured from the target runtime.</summary>
    [DataMember(Name = "nullableUnderlyingTypeName")]
    public string? NullableUnderlyingTypeName { get; set; }

    /// <summary>Outer-to-inner CLR array ranks surrounding the nullable element type.</summary>
    [DataMember(Name = "nullableArrayRanks")]
    public List<int> NullableArrayRanks { get; set; } = new();

    /// <summary>Full name of the .NET type definition that declares the cmdlet property, for XML documentation lookup.</summary>
    [DataMember(Name = "declaringType")]
    public string? DeclaringType { get; set; }

    /// <summary>Assembly path of the .NET type that declares the cmdlet property.</summary>
    [DataMember(Name = "declaringAssemblyPath")]
    public string? DeclaringAssemblyPath { get; set; }

    /// <summary>True when PowerShell marks the parameter as hidden from help.</summary>
    [DataMember(Name = "dontShow")]
    public bool DontShow { get; set; }

    /// <summary>Parameter description.</summary>
    [DataMember(Name = "description")]
    public string Description { get; set; } = string.Empty;

    /// <summary>Parameter sets where this parameter is used.</summary>
    [DataMember(Name = "parameterSets")]
    public List<string> ParameterSets { get; set; } = new();

    /// <summary>Parameter aliases.</summary>
    [DataMember(Name = "aliases")]
    public List<string> Aliases { get; set; } = new();

    /// <summary>Allowed values from ValidateSet or enum parameter types.</summary>
    [DataMember(Name = "possibleValues")]
    public List<string> PossibleValues { get; set; } = new();

    /// <summary>Case-sensitive enum member names captured from the target PowerShell host.</summary>
    [DataMember(Name = "enumPossibleValues")]
    public List<string> EnumPossibleValues { get; set; } = new();

    internal HashSet<string>? AcceptedEnumNames { get; set; }

    /// <summary>True when possible values came from an explicit ValidateSet attribute.</summary>
    [DataMember(Name = "hasValidateSet")]
    public bool HasValidateSet { get; set; }

    /// <summary>True when explicit ValidateSet alternatives use ordinal case-sensitive binding.</summary>
    [DataMember(Name = "validateSetCaseSensitive")]
    public bool ValidateSetCaseSensitive { get; set; }

    /// <summary>Tracks whether provenance-sensitive possible-value normalization already ran.</summary>
    internal bool PossibleValuesNormalized { get; set; }

    /// <summary>True when the parameter is required.</summary>
    [DataMember(Name = "required")]
    public bool Required { get; set; }

    /// <summary>Required flag by parameter set name for syntax rendering.</summary>
    [DataMember(Name = "parameterSetRequired")]
    public Dictionary<string, bool> ParameterSetRequired { get; set; } = new();

    /// <summary>Named or numeric position by parameter set name for syntax rendering.</summary>
    [DataMember(Name = "parameterSetPositions")]
    public Dictionary<string, string> ParameterSetPositions { get; set; } = new();

    /// <summary>Pipeline input text by parameter set name for syntax rendering.</summary>
    [DataMember(Name = "parameterSetPipelineInput")]
    public Dictionary<string, string> ParameterSetPipelineInput { get; set; } = new();

    /// <summary>Position information (Named/0/1/...).</summary>
    [DataMember(Name = "position")]
    public string Position { get; set; } = string.Empty;

    /// <summary>Default value (stringified).</summary>
    [DataMember(Name = "defaultValue")]
    public string DefaultValue { get; set; } = string.Empty;

    /// <summary>True when PSDefaultValueAttribute explicitly supplied metadata.</summary>
    [DataMember(Name = "hasMetadataDefault")]
    public bool HasMetadataDefault { get; set; }

    /// <summary>Optional authored display text from PSDefaultValueAttribute.Help.</summary>
    [DataMember(Name = "metadataDefaultHelp")]
    public string? MetadataDefaultHelp { get; set; }

    /// <summary>Authored display text transported as UTF-16 code units to preserve invalid surrogate values.</summary>
    [DataMember(Name = "metadataDefaultHelpCodeUnits")]
    public string? MetadataDefaultHelpCodeUnits { get; set; }

    /// <summary>Tagged PSDefaultValueAttribute.Value captured in the target PowerShell host.</summary>
    [DataMember(Name = "metadataDefaultValue")]
    public DocumentationRuntimeValue? MetadataDefaultValue { get; set; }

    /// <summary>Pipeline input accepted by at least one parameter set (True/False/ByValue/ByPropertyName).</summary>
    [DataMember(Name = "pipelineInput")]
    public string PipelineInput { get; set; } = string.Empty;

    /// <summary>True when wildcard characters are accepted.</summary>
    [DataMember(Name = "acceptWildcardCharacters")]
    public bool AcceptWildcardCharacters { get; set; }
}

/// <summary>
/// Extracted example for a command.
/// </summary>
[DataContract]
internal sealed class DocumentationExampleHelp
{
    /// <summary>Example title.</summary>
    [DataMember(Name = "title")]
    public string Title { get; set; } = string.Empty;

    /// <summary>Optional introduction / prefix rendered before the code block.</summary>
    [DataMember(Name = "introduction")]
    public string Introduction { get; set; } = string.Empty;

    /// <summary>Example code.</summary>
    [DataMember(Name = "code")]
    public string Code { get; set; } = string.Empty;

    /// <summary>Example remarks.</summary>
    [DataMember(Name = "remarks")]
    public string Remarks { get; set; } = string.Empty;
}
