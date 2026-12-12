using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using PowerForge.Generators.Fluent;
using static PowerForge.Generators.Fluent.FluentModel;

namespace PowerForge.Generators.Cmdlets {
    /// <summary>
    /// Generates PowerShell parameters from a model for a cmdlet marked <c>[FluentCmdlet(typeof(Model))]</c>: one parameter
    /// per public property, named like its fluent method, with the property's documentation. Bools become switches,
    /// settings objects take a hashtable whose keys are their properties (unknown keys are rejected), and collections take
    /// arrays. <c>ApplyParameters(model)</c> copies only the parameters the caller bound, converting hashtable values with
    /// PowerShell's own rules. A member the cmdlet declares itself replaces the generated parameter.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed class FluentCmdletGenerator : IIncrementalGenerator {
        private const string Automation = "global::System.Management.Automation.";
        private const string Dictionary = "global::System.Collections.IDictionary";

        // PowerShell's common and risk-mitigation parameters, with their aliases.
        private static readonly HashSet<string> CommonParameters = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Verbose", "Debug", "ErrorAction", "WarningAction", "InformationAction", "ProgressAction", "ErrorVariable", "WarningVariable",
            "InformationVariable", "OutVariable", "OutBuffer", "PipelineVariable", "WhatIf", "Confirm",
            "vb", "db", "ea", "wa", "infa", "proga", "ev", "wv", "iv", "ov", "ob", "pv", "wi", "cf"
        };

        /// <inheritdoc />
        public void Initialize(IncrementalGeneratorInitializationContext context) {
            IncrementalValuesProvider<INamedTypeSymbol> cmdlets = context.SyntaxProvider.ForAttributeWithMetadataName(
                FluentAttributes.Cmdlet, (node, _) => node is ClassDeclarationSyntax, (attributed, _) => (INamedTypeSymbol)attributed.TargetSymbol);
            // The XML documentation of referenced assemblies, which the package's build targets pass as additional files: the
            // compiler gives referenced symbols no documentation of their own.
            IncrementalValueProvider<ImmutableArray<AdditionalText>> documentation = context.AdditionalTextsProvider
                .Where(text => text.Path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).Collect();
            context.RegisterSourceOutput(cmdlets.Combine(context.CompilationProvider).Combine(documentation),
                (output, input) => Generate(output, input.Left.Left, input.Left.Right, new ReferenceDocumentation(input.Right)));
        }

        private static void Generate(SourceProductionContext output, INamedTypeSymbol cmdlet, Compilation compilation, ReferenceDocumentation documentation) {
            AttributeData? attribute = Attribute(cmdlet, FluentAttributes.Cmdlet);
            Location location = cmdlet.Locations.FirstOrDefault() ?? Location.None;
            INamedTypeSymbol? cmdletBase = compilation.GetTypeByMetadataName("System.Management.Automation.Cmdlet");
            bool partial = cmdlet.DeclaringSyntaxReferences.All(reference => reference.GetSyntax() is ClassDeclarationSyntax declaration
                && declaration.Modifiers.Any(modifier => modifier.IsKind(SyntaxKind.PartialKeyword)));
            if (cmdletBase == null || !partial || !BaseTypes(cmdlet).Any(type => SymbolEqualityComparer.Default.Equals(type, cmdletBase)) || cmdlet.ContainingType != null) {
                output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.InvalidCmdlet, location, cmdlet.Name));
                return;
            }
            if (attribute?.ConstructorArguments.FirstOrDefault().Value is not INamedTypeSymbol model) {
                return;
            }
            new Writer(output, cmdlet, model, compilation, attribute!, documentation).Write();
        }

        private sealed class Writer {
            private static readonly SymbolDisplayFormat Format = SymbolDisplayFormat.FullyQualifiedFormat;

            private readonly SourceProductionContext _output;
            private readonly INamedTypeSymbol _cmdlet;
            private readonly INamedTypeSymbol _model;
            private readonly Compilation _compilation;
            private readonly StringBuilder _parameters = new StringBuilder();
            private readonly StringBuilder _apply = new StringBuilder();
            private readonly StringBuilder _helpers = new StringBuilder();
            private readonly Dictionary<INamedTypeSymbol, string> _helpersByType = new Dictionary<INamedTypeSymbol, string>(SymbolEqualityComparer.Default);
            private readonly Dictionary<INamedTypeSymbol, string> _constructorsByType = new Dictionary<INamedTypeSymbol, string>(SymbolEqualityComparer.Default);
            private string? _typed;
            private readonly HashSet<string> _helperNames = new HashSet<string>(StringComparer.Ordinal);
            private readonly HashSet<string> _parameterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly AttributeData _attribute;
            private readonly StringBuilder _factory = new StringBuilder();

            private readonly ReferenceDocumentation _documentation;

            internal Writer(SourceProductionContext output, INamedTypeSymbol cmdlet, INamedTypeSymbol model, Compilation compilation, AttributeData attribute, ReferenceDocumentation documentation) {
                _documentation = documentation;
                _output = output;
                _cmdlet = cmdlet;
                _model = model;
                _compilation = compilation;
                _attribute = attribute;
            }

            internal void Write() {
                if (!Factory(out IMethodSymbol? factory)) {
                    return;
                }
                if (!Documented(factory)) {
                    _output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.MissingDocumentation, _attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? Location.None,
                        _model.ToDisplayString(), _model.ContainingAssembly?.Name ?? "?"));
                    return;
                }
                HashSet<string> factoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (factory != null) {
                    AppendFactory(factory, factoryNames);
                }
                // A static method builds its result from its parameters alone, so the model's properties don't apply.
                bool method = factory != null && factory.MethodKind != MethodKind.Constructor;
                List<IPropertySymbol> properties = method ? new List<IPropertySymbol>() : Properties(_model).ToList();
                HashSet<string>? include = Names("Include", properties);
                HashSet<string>? exclude = Names("Exclude", properties);
                foreach (IPropertySymbol property in properties) {
                    bool listed(HashSet<string> names) => names.Contains(property.Name) || names.Contains(MethodName(property, nullableBool: false));
                    if (include != null && !listed(include) || exclude != null && listed(exclude) || listed(factoryNames)) {
                        continue;
                    }
                    AppendParameter(property);
                }
                string modelType = _model.ToDisplayString(Format);
                StringBuilder source = new StringBuilder();
                source.Append("// <auto-generated>\n// Generated by PowerForge.Generators from the public properties of ").Append(_model.ToDisplayString())
                    .Append(".\n// Do not edit: change the properties, or declare the parameter in the cmdlet to replace it.\n// </auto-generated>\n\n");
                bool global = _cmdlet.ContainingNamespace.IsGlobalNamespace;
                if (!global) { source.Append("namespace ").Append(_cmdlet.ContainingNamespace.ToDisplayString()).Append(" {\n"); }
                source.Append("    partial class ").Append(_cmdlet.Name).Append(" {\n")
                    .Append(_parameters);
                if (!method) {
                    source.Append("        /// <summary>Copies the parameters the caller bound onto <paramref name=\"model\"/>.</summary>\n")
                    .Append("        /// <param name=\"model\">The model to configure.</param>\n")
                    .Append("        internal void ApplyParameters(").Append(modelType).Append(" model) {\n")
                    .Append("            ApplyParameters(model, MyInvocation.BoundParameters);\n")
                    .Append("        }\n\n")
                    .Append("        /// <summary>Copies the parameters named in <paramref name=\"bound\"/> onto <paramref name=\"model\"/>.</summary>\n")
                    .Append("        /// <param name=\"model\">The model to configure.</param>\n")
                    .Append("        /// <param name=\"bound\">The bound parameters, by name.</param>\n")
                    .Append("        internal void ApplyParameters(").Append(modelType).Append(" model, global::System.Collections.Generic.IDictionary<string, object> bound) {\n")
                    .Append("            if (model == null) { throw new global::System.ArgumentNullException(nameof(model)); }\n")
                    .Append("            if (bound == null) { throw new global::System.ArgumentNullException(nameof(bound)); }\n")
                    .Append(_apply)
                    .Append("        }\n");
                }
                source.Append(_factory);
                if (_helpers.Length > 0) { source.Append('\n').Append(_helpers.ToString().TrimEnd('\n')).Append('\n'); }
                source.Append("    }\n");
                if (!global) { source.Append("}\n"); }
                _output.AddSource(_cmdlet.ToDisplayString().Replace('<', '_').Replace('>', '_') + ".FluentCmdlet.g.cs", source.ToString());
            }

            private void AppendParameter(IPropertySymbol property) {
                if (property.Type.TypeKind == TypeKind.Delegate) {
                    return;
                }
                string name = MethodName(property, nullableBool: false);
                ITypeSymbol? item = IsReadable(property) ? CollectionItem(property.Type) : null;
                INamedTypeSymbol? settings = item == null && IsReadable(property) && property.Type is INamedTypeSymbol named && IsSettings(named) ? named : null;
                if (item == null && settings == null && !IsSettable(property)) {
                    return;
                }
                // A parameter the cmdlet declares itself keeps its validation, completers and help; when its type fits the
                // property, ApplyParameters still copies it. Any other member with the name leaves the property alone.
                IPropertySymbol? declared = DeclaredParameter(name);
                if (declared != null) {
                    string? reused = Reuse(declared, property, item, settings, name);
                    if (reused != null) {
                        _apply.Append("            if (bound.ContainsKey(\"").Append(declared.Name).Append("\")) {\n").Append(reused).Append("            }\n");
                    }
                    return;
                }
                if (Declared(name)) {
                    return;
                }
                if (Reserved(name)) {
                    _output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.ReservedParameter, property.Locations.FirstOrDefault() ?? _cmdlet.Locations.FirstOrDefault() ?? Location.None,
                        _model.Name, property.Name, name, AliasAdvice(name)));
                    return;
                }
                if (!_parameterNames.Add(name)) {
                    _output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.Duplicate, property.Locations.FirstOrDefault() ?? Location.None, name, _model.Name, property.Name));
                    return;
                }
                string member = "model." + Escape(property.Name);
                string parameterName = Escape(name);
                string parameterType;
                string apply;
                if (item != null) {
                    string itemType = item.ToDisplayString(Format);
                    parameterType = itemType + "[]";
                    apply = Ensure(property, member, itemType)
                        + "                foreach (" + itemType + " item in " + parameterName + ") { ((global::System.Collections.Generic.ICollection<" + itemType + ">)" + member + ").Add(item); }\n";
                } else if (settings != null) {
                    parameterType = "object";
                    apply = SettingsValue(property, settings, member, parameterName, "\"" + name + "\"", "                ");
                } else if (IsBool(property.Type)) {
                    parameterType = Automation + "SwitchParameter";
                    apply = "                " + member + " = " + parameterName + ".IsPresent;\n";
                } else {
                    parameterType = Underlying(property.Type).ToDisplayString(Format);
                    apply = "                " + member + " = " + parameterName + ";\n";
                }
                string help = Sentence(property);
                if (settings != null) {
                    // A getter-only settings property can only be configured, so it takes a hashtable alone.
                    help += IsSettable(property) ? " Takes a " + settings.Name + " or a hashtable of its properties." : " Takes a hashtable of " + settings.Name + " properties.";
                }
                _parameters.Append("        /// <summary>").Append(help).Append("</summary>\n")
                    .Append("        [").Append(Automation).Append("Parameter]\n")
                    .Append("        public ").Append(parameterType).Append(' ').Append(parameterName).Append(" { get; set; }\n\n");
                _apply.Append("            if (bound.ContainsKey(\"").Append(name).Append("\")) {\n").Append(apply).Append("            }\n");
            }

            // How ApplyParameters copies a parameter the cmdlet declares, or null when its type does not fit the property.
            private string? Reuse(IPropertySymbol declared, IPropertySymbol property, ITypeSymbol? item, INamedTypeSymbol? settings, string name) {
                string member = "model." + Escape(property.Name);
                string value = Escape(declared.Name);
                if (item != null) {
                    if (declared.Type is IArrayTypeSymbol array && _compilation.ClassifyConversion(array.ElementType, item).IsImplicit) {
                        string itemType = item.ToDisplayString(Format);
                        return Ensure(property, member, itemType)
                            + "                foreach (" + itemType + " item in " + value + ") { ((global::System.Collections.Generic.ICollection<" + itemType + ">)" + member + ").Add(item); }\n";
                    }
                    return null;
                }
                INamedTypeSymbol? dictionary = _compilation.GetTypeByMetadataName("System.Collections.IDictionary");
                if (settings != null && dictionary != null && _compilation.ClassifyConversion(declared.Type, dictionary).IsImplicit) {
                    return IsSettable(property)
                        ? "                " + member + " = " + Apply(settings, member, value, "\"" + name + "\"") + ";\n"
                        : "                " + Configure(settings) + "(" + member + " ?? throw new global::System.InvalidOperationException(\"" + property.Name + " is not set.\"), " + value + ", \"" + name + "\");\n";
                }
                if (!IsSettable(property)) {
                    return null;
                }
                if (declared.Type.ToDisplayString() == "System.Management.Automation.SwitchParameter") {
                    return IsBool(property.Type) ? "                " + member + " = " + value + ".IsPresent;\n" : null;
                }
                return _compilation.ClassifyConversion(declared.Type, property.Type).IsImplicit ? "                " + member + " = " + value + ";\n" : null;
            }

            // The names listed in [FluentCmdlet(Include/Exclude = ...)], or null when the list is not set; unknown names are errors.
            private HashSet<string>? Names(string argument, List<IPropertySymbol> properties) {
                TypedConstant list = _attribute.NamedArguments.FirstOrDefault(pair => pair.Key == argument).Value;
                if (list.Kind != TypedConstantKind.Array || list.IsNull) {
                    return null;
                }
                HashSet<string> names = new HashSet<string>(list.Values.Select(value => value.Value as string).Where(value => value != null).Select(value => value!), StringComparer.OrdinalIgnoreCase);
                foreach (string name in names.Where(name => !properties.Any(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(MethodName(property, nullableBool: false), name, StringComparison.OrdinalIgnoreCase)))) {
                    _output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.UnknownCmdletProperty, _attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? Location.None,
                        name, argument, _cmdlet.Name, _model.Name));
                }
                return names;
            }

            // A [Parameter] property the cmdlet itself declares with this name, or with it as an [Alias] (for a name PowerShell
            // reserves, such as Events, which the cmdlet declares as -Event with the alias Events).
            private IPropertySymbol? DeclaredParameter(string name) => BaseTypes(_cmdlet).Where(type => !InPowerShell(type))
                .SelectMany(type => type.GetMembers().OfType<IPropertySymbol>())
                .Where(property => property.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == "System.Management.Automation.ParameterAttribute"))
                .OrderBy(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .FirstOrDefault(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) || Aliases(property).Contains(name, StringComparer.OrdinalIgnoreCase));

            private static IEnumerable<string> Aliases(IPropertySymbol property) => property.GetAttributes()
                .Where(attribute => attribute.AttributeClass?.ToDisplayString() == "System.Management.Automation.AliasAttribute")
                .SelectMany(attribute => attribute.ConstructorArguments.SelectMany(argument => argument.Kind == TypedConstantKind.Array ? argument.Values : ImmutableArray.Create(argument)))
                .Select(value => value.Value as string).Where(value => value != null).Select(value => value!);

            // Generates (once per type) the method that applies a hashtable to a settings object, and returns its name.
            private string Configure(INamedTypeSymbol settings) {
                settings = (INamedTypeSymbol)settings.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
                if (_helpersByType.TryGetValue(settings, out string? existing)) {
                    return existing;
                }
                string baseName = "Configure" + string.Concat(settings.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", string.Empty).Split('.', '<', '>', ',', ' ', '?').Select(part => part.Length == 0 ? part : char.ToUpperInvariant(part[0]) + part.Substring(1)));
                string method = HelperName(baseName);
                _helpersByType[settings] = method;
                string type = settings.ToDisplayString(Format);
                StringBuilder cases = new StringBuilder();
                List<string> keys = new List<string>();
                HashSet<string> labels = new HashSet<string>(StringComparer.Ordinal);
                foreach (IPropertySymbol property in Properties(settings).Where(p => p.Type.TypeKind != TypeKind.Delegate)) {
                    string key = MethodName(property, nullableBool: false);
                    string member = "target." + Escape(property.Name);
                    ITypeSymbol? item = IsReadable(property) ? CollectionItem(property.Type) : null;
                    INamedTypeSymbol? nested = item == null && IsReadable(property) && property.Type is INamedTypeSymbol named && IsSettings(named) ? named : null;
                    string statement;
                    if (item != null) {
                        string itemType = item.ToDisplayString(Format);
                        statement = Ensure(property, member, itemType).Replace("                ", "                        ")
                            + "                        foreach (" + itemType + " item in " + Items(item, "entry.Value", "path + \"." + key + "\"") + ") { ((global::System.Collections.Generic.ICollection<" + itemType + ">)" + member + ").Add(item); }\n";
                    } else if (nested != null) {
                        statement = SettingsValue(property, nested, member, "entry.Value", "path + \"." + key + "\"", "                        ");
                    } else if (IsSettable(property)) {
                        statement = "                        " + member + " = " + Value(property.Type, "entry.Value", "path + \"." + key + "\"") + ";\n";
                    } else {
                        continue;
                    }
                    // The key is the parameter-style name (Visible); the property name (IsVisible) is accepted too.
                    if (!labels.Add(key.ToLowerInvariant())) {
                        _output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.Duplicate, property.Locations.FirstOrDefault() ?? Location.None, key, settings.Name, property.Name));
                        continue;
                    }
                    List<string> accepted = new[] { key.ToLowerInvariant() }.Concat(new[] { property.Name.ToLowerInvariant() }.Where(labels.Add)).ToList();
                    keys.Add(key);
                    foreach (string label in accepted) {
                        cases.Append("                    case \"").Append(label).Append("\":\n");
                    }
                    cases.Append(statement).Append("                        break;\n");
                }
                _helpers.Append("        // Applies a hashtable to a ").Append(settings.Name).Append("; keys are its property names, in any case.\n")
                    .Append("        private static ").Append(type).Append(' ').Append(method).Append('(').Append(type).Append(" target, global::System.Collections.IDictionary values, string path) {\n")
                    .Append("            foreach (global::System.Collections.DictionaryEntry entry in values) {\n")
                    .Append("                string key = global::System.Convert.ToString(entry.Key, global::System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;\n")
                    .Append("                switch (key.ToLowerInvariant()) {\n")
                    .Append(cases)
                    .Append("                    default:\n")
                    .Append("                        throw new global::System.ArgumentException(\"-\" + path + \" has no key '\" + key + \"'. Valid keys: ")
                    .Append(string.Join(", ", keys)).Append(".\");\n")
                    .Append("                }\n            }\n            return target;\n        }\n\n");
                return method;
            }

            // Applies a settings value: the settings object itself, or a hashtable of its properties applied to the current one.
            private string SettingsValue(IPropertySymbol property, INamedTypeSymbol settings, string member, string value, string path, string indent) {
                string type = settings.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(Format);
                string configure = IsSettable(property)
                    ? member + " = " + Apply(settings, member, "map", path) + ";"
                    : Configure(settings) + "(" + member + " ?? throw new global::System.InvalidOperationException(\"" + property.Name + " is not set.\"), map, " + path + ");";
                string assign = IsSettable(property)
                    ? member + " = typed;"
                    : "throw new global::System.ArgumentException(\"-\" + " + path + " + \" takes a hashtable of " + settings.Name + " properties.\");";
                return indent + "{\n"
                    + indent + "    object setting = " + value + " is " + Automation + "PSObject wrapped ? wrapped.BaseObject : " + value + ";\n"
                    + indent + "    if (setting is " + type + " typed) { " + assign + " }\n"
                    + indent + "    else if (setting is global::System.Collections.IDictionary map) { " + configure + " }\n"
                    + indent + "    else { throw new global::System.ArgumentException(\"-\" + " + path + " + \" takes " + (IsSettable(property) ? "a " + settings.Name + " or a hashtable of its properties" : "a hashtable of " + settings.Name + " properties") + ".\"); }\n"
                    + indent + "}\n";
            }

            // Applies the hashtable to the current settings object, or to a new one when the property is unset.
            private string Apply(INamedTypeSymbol settings, string member, string map, string path) {
                string type = settings.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(Format);
                if (Creatable(settings) || Constructors(settings).Count == 0) {
                    string unset = Creatable(settings) ? "new " + type + "()" : "throw new global::System.InvalidOperationException(\"-\" + " + path + " + \" is not set.\")";
                    return Configure(settings) + "(" + member + " ?? " + unset + ", " + map + ", " + path + ")";
                }
                return member + " is " + type + " current ? " + Configure(settings) + "(current, " + map + ", " + path + ") : " + Construct(settings) + "(" + map + ", " + path + ")";
            }

            // A hashtable value converted with PowerShell's own rules, or built from nested hashtables when its type or its items' type is one of the model's. A collection of the right type is kept as it is.
            private string Value(ITypeSymbol type, string value, string path) {
                if (Buildable(type) == null && (Sequence(type) ?? Copied(type)) is ITypeSymbol item && Buildable(item) != null) {
                    string items = Items(item, value, path), name = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(Format);
                    return "(" + value + " == null ? null : " + Typed(name) + "(" + value + ") ?? " + (Sequence(type) != null ? "(" + name + ")" + items : "new " + name + "(" + items + ")") + ")";
                }
                string converted = Automation + "LanguagePrimitives.ConvertTo<" + type.ToDisplayString(Format) + ">(" + value + ")";
                return Buildable(type) is INamedTypeSymbol built
                    ? "(" + Typed(Dictionary) + "(" + value + ") != null ? " + Construct(built) + "(" + Typed(Dictionary) + "(" + value + "), " + path + ") : " + converted + ")"
                    : converted;
            }

            // The item type of a concrete collection, such as List<T>, that a public constructor fills from an array.
            private ITypeSymbol? Copied(ITypeSymbol type) =>
                type is INamedTypeSymbol { IsAbstract: false, IsReferenceType: true, TypeArguments.Length: 1 } named && named.InstanceConstructors.Any(c => c.DeclaredAccessibility == Accessibility.Public
                    && c.Parameters.Length == 1 && _compilation.ClassifyConversion(_compilation.CreateArrayTypeSymbol(named.TypeArguments[0]), c.Parameters[0].Type).IsImplicit)
                    ? named.TypeArguments[0] : null;

            // A name for a generated method that no cmdlet member, parameter or other generated method has.
            private string HelperName(string baseName) {
                string name = baseName;
                for (int suffix = 2; Declared(name) || _parameterNames.Contains(name)
                    || Properties(_model).Any(property => string.Equals(MethodName(property, nullableBool: false), name, StringComparison.OrdinalIgnoreCase)) || !_helperNames.Add(name); suffix++) {
                    name = baseName + suffix;
                }
                return name;
            }

            // Generates (once) the method that returns a value as the given type, or null when it is something else.
            private string Typed(string type) {
                if (_typed == null) {
                    _typed = HelperName("SettingsValue");
                    _helpers.Append("        private static T ").Append(_typed).Append("<T>(object value) where T : class => (value is " + Automation + "PSObject wrapped ? wrapped.BaseObject : value) as T;\n\n");
                }
                return _typed + "<" + type + ">";
            }

            // An array of hashtable values, each converted like a single one.
            private string Items(ITypeSymbol item, string value, string path) {
                string type = item.ToDisplayString(Format);
                return Buildable(item) == null
                    ? Automation + "LanguagePrimitives.ConvertTo<" + type + "[]>(" + value + ")"
                    : "global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Select(" + Automation + "LanguagePrimitives.ConvertTo<object[]>(" + value + ") ?? new object[0], (element, index) => "
                        + Value(item, "element", path + " + \"[\" + index + \"]\"") + "))";
            }

            // A public class of the model's assembly that a hashtable can create.
            private INamedTypeSymbol? Buildable(ITypeSymbol type) =>
                type is INamedTypeSymbol { TypeKind: TypeKind.Class, SpecialType: SpecialType.None, IsAbstract: false, DeclaredAccessibility: Accessibility.Public } named
                    && SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, _model.ContainingAssembly)
                    && (Creatable(named) ? IsSettings(named) : Constructors(named).Count > 0)
                    ? (INamedTypeSymbol)named.WithNullableAnnotation(NullableAnnotation.NotAnnotated) : null;

            // The public constructors whose arguments a hashtable can hold, widest first.
            private List<IMethodSymbol> Constructors(INamedTypeSymbol type) =>
                type.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public && !type.IsAbstract && c.Parameters.Any(Required) && SetsRequiredMembers(c, type)
                    && c.Parameters.All(p => p.RefKind == RefKind.None && p.Type.TypeKind != TypeKind.Delegate && p.Type.TypeKind != TypeKind.Pointer && !p.Type.IsRefLikeType)
                    && !(c.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, type)))
                    .OrderByDescending(c => c.Parameters.Count(Required)).ThenByDescending(c => c.Parameters.Length).ToList();

            private static bool Required(IParameterSymbol parameter) => !parameter.HasExplicitDefaultValue && !parameter.IsParams;

            // Generates (once per type) the method that creates an object from a hashtable, and returns its name. Keys named like
            // the arguments of a constructor go to it, and the rest are set as properties.
            private string Construct(INamedTypeSymbol settings) {
                settings = (INamedTypeSymbol)settings.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
                if (_constructorsByType.TryGetValue(settings, out string? existing)) {
                    return existing;
                }
                string configure = Configure(settings);
                // A type that holds its own type, such as a node with children, was generated while its properties were.
                if (_constructorsByType.TryGetValue(settings, out existing)) {
                    return existing;
                }
                string method = "Create" + configure.Substring("Configure".Length);
                _constructorsByType[settings] = method;
                string type = settings.ToDisplayString(Format);
                StringBuilder body = new StringBuilder();
                if (Creatable(settings)) {
                    body.Append("            return ").Append(configure).Append("(new ").Append(type).Append("(), values, path);\n");
                } else {
                    body.Append("            global::System.Collections.Generic.Dictionary<string, object> keys = new global::System.Collections.Generic.Dictionary<string, object>(global::System.StringComparer.OrdinalIgnoreCase);\n")
                        .Append("            foreach (global::System.Collections.DictionaryEntry entry in values) {\n")
                        .Append("                keys[global::System.Convert.ToString(entry.Key, global::System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty] = entry.Value;\n            }\n");
                    List<string> needs = new List<string>();
                    foreach (IMethodSymbol constructor in Constructors(settings)) {
                        needs.Insert(0, string.Join(" and ", constructor.Parameters.Where(Required).Select(Key)));
                        List<string> arguments = constructor.Parameters.Select(parameter => {
                            string value = "keys[\"" + parameter.Name + "\"]";
                            string path = "path + \"." + Key(parameter) + "\"";
                            string typed = "(" + parameter.Type.ToDisplayString(Format) + ")" + (Sequence(parameter.Type) is ITypeSymbol item && Buildable(item) == null ? Items(item, value, path) : Value(parameter.Type, value, path));
                            return Required(parameter) ? typed : "keys.ContainsKey(\"" + parameter.Name + "\") ? " + typed + " : " + Default(parameter);
                        }).ToList();
                        body.Append("            if (").Append(string.Join(" && ", constructor.Parameters.Where(Required).Select(p => "keys.ContainsKey(\"" + p.Name + "\")"))).Append(") {\n")
                            .Append("                ").Append(type).Append(" created = new ").Append(type).Append('(').Append(string.Join(", ", arguments)).Append(");\n");
                        foreach (IParameterSymbol parameter in constructor.Parameters) {
                            body.Append("                keys.Remove(\"").Append(parameter.Name).Append("\");\n");
                        }
                        body.Append("                return ").Append(configure).Append("(created, keys, path);\n            }\n");
                    }
                    body.Append("            throw new global::System.ArgumentException(\"-\" + path + \" needs ").Append(string.Join(", or ", needs.Distinct())).Append(".\");\n");
                }
                _helpers.Append("        // Creates a ").Append(settings.Name).Append(" from a hashtable of its constructor arguments and properties, in any case.\n")
                    .Append("        private static ").Append(type).Append(' ').Append(method).Append("(global::System.Collections.IDictionary values, string path) {\n")
                    .Append(body).Append("        }\n\n");
                return method;
            }

            private static string Key(IParameterSymbol parameter) => char.ToUpperInvariant(parameter.Name[0]) + parameter.Name.Substring(1);

            // The constructor (Constructor = true) or static method (Method = "Name") whose parameters the cmdlet takes; false after an error.
            private bool Factory(out IMethodSymbol? factory) {
                factory = null;
                bool constructor = _attribute.NamedArguments.FirstOrDefault(pair => pair.Key == "Constructor").Value.Value as bool? == true;
                string? method = _attribute.NamedArguments.FirstOrDefault(pair => pair.Key == "Method").Value.Value as string;
                if (!constructor && method == null) {
                    return true;
                }
                string? problem = null;
                if (constructor && method != null) {
                    problem = "set Constructor or Method, not both";
                } else if (constructor) {
                    factory = _model.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public && !_model.IsAbstract)
                        .OrderByDescending(c => c.Parameters.Length).FirstOrDefault();
                    problem = factory == null ? "'" + _model.Name + "' has no public constructor" : null;
                } else {
                    factory = _model.GetMembers(method!).OfType<IMethodSymbol>()
                        .Where(m => m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && !m.IsGenericMethod && !m.ReturnsVoid)
                        .OrderByDescending(m => m.Parameters.Length).FirstOrDefault();
                    problem = factory == null ? "'" + _model.Name + "' has no public, non-generic static method '" + method + "' that returns a value" : null;
                }
                if (problem == null && factory!.Parameters.FirstOrDefault(p => p.RefKind == RefKind.Ref || p.RefKind == RefKind.Out) is IParameterSymbol byReference) {
                    problem = "its " + byReference.Name + " argument is passed by reference";
                }
                if (problem == null && factory!.MethodKind == MethodKind.Constructor && !SetsRequiredMembers(factory)) {
                    problem = "'" + _model.Name + "' has required members that the constructor doesn't set; mark it [SetsRequiredMembers]";
                }
                if (problem == null && BaseNewModel() is IMethodSymbol { IsSealed: true }) {
                    problem = "a base class seals NewModel";
                }
                if (problem == null && BaseTypes(_cmdlet).First().GetMembers("NewModel").Any()) {
                    problem = "'" + _cmdlet.Name + "' declares NewModel itself; the generator writes it";
                }
                if (problem != null) {
                    _output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.InvalidFactory, _attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? Location.None, _cmdlet.Name, problem));
                    return false;
                }
                return true;
            }

            // The nearest NewModel() a base class declares; the generated one overrides it when it is abstract or virtual.
            private IMethodSymbol? BaseNewModel() =>
                BaseTypes(_cmdlet).Skip(1).Select(type => type.GetMembers("NewModel").OfType<IMethodSymbol>().FirstOrDefault(method => method.Parameters.Length == 0 && !method.IsGenericMethod))
                    .FirstOrDefault(method => method != null);

            private bool SetsRequiredMembers(IMethodSymbol constructor) => SetsRequiredMembers(constructor, _model);

            private static bool SetsRequiredMembers(IMethodSymbol constructor, INamedTypeSymbol type) =>
                constructor.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute")
                || !BaseTypes(type).SelectMany(t => t.GetMembers()).Any(member => member is IPropertySymbol { IsRequired: true } || member is IFieldSymbol { IsRequired: true });

            // A model from a referenced assembly must come with its XML documentation, or every parameter loses its help.
            private bool Documented(IMethodSymbol? factory) {
                if (_model.Locations.Any(location => location.IsInSource)) {
                    return true;
                }
                IEnumerable<ISymbol> symbols = new ISymbol[] { _model }.Concat(Properties(_model)).Concat(_model.GetMembers().OfType<IMethodSymbol>());
                if (factory != null) {
                    symbols = symbols.Append(factory);
                }
                return symbols.Any(symbol => !string.IsNullOrWhiteSpace(symbol.GetDocumentationCommentXml()) || _documentation.For(symbol) != null);
            }

            // Factory parameters become positional parameters; NewModel() calls the factory with them.
            private void AppendFactory(IMethodSymbol factory, HashSet<string> names) {
                List<string> arguments = new List<string>();
                // A model that also has a public parameterless constructor, and keeps each constructor argument in a settable
                // property of the same name, can be made without them: the arguments are optional, and when a required one
                // isn't bound the model comes from the parameterless constructor with the bound ones set as properties.
                Dictionary<IParameterSymbol, IPropertySymbol>? fallback = Fallback(factory);
                List<string> required = new List<string>();
                List<string> assignments = new List<string>();
                bool failed = false;
                for (int index = 0; index < factory.Parameters.Length; index++) {
                    IParameterSymbol parameter = factory.Parameters[index];
                    string name = parameter.Name.Length == 0 ? parameter.Name : char.ToUpperInvariant(parameter.Name[0]) + parameter.Name.Substring(1);
                    names.Add(name);
                    bool optional = parameter.HasExplicitDefaultValue || parameter.IsParams || fallback != null;
                    string value;
                    string bound;
                    IPropertySymbol? declared = DeclaredParameter(name);
                    if (declared != null) {
                        bound = declared.Name;
                        value = declared.Type.ToDisplayString() == "System.Management.Automation.SwitchParameter" && IsBool(parameter.Type)
                            ? Escape(declared.Name) + ".IsPresent"
                            : Escape(declared.Name);
                        if (!value.EndsWith(".IsPresent", StringComparison.Ordinal) && !_compilation.ClassifyConversion(declared.Type, parameter.Type).IsImplicit) {
                            _output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.InvalidFactory, declared.Locations.FirstOrDefault() ?? Location.None, _cmdlet.Name,
                                "the declared parameter -" + declared.Name + " does not convert to " + parameter.Type.ToDisplayString()));
                            failed = true;
                            continue;
                        }
                    } else if (Reserved(name)) {
                        _output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.ReservedParameter, _cmdlet.Locations.FirstOrDefault() ?? Location.None, _model.Name, parameter.Name, name, AliasAdvice(name)));
                        failed = true;
                        continue;
                    } else if (Declared(name)) {
                        _output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.InvalidFactory, _cmdlet.Locations.FirstOrDefault() ?? Location.None, _cmdlet.Name,
                            "it has a member named " + name + " that is not a parameter, so the " + parameter.Name + " argument has nowhere to come from"));
                        failed = true;
                        continue;
                    } else {
                        bound = name;
                        _parameterNames.Add(name);
                        string parameterType;
                        ITypeSymbol? item = parameter.IsParams && parameter.Type is IArrayTypeSymbol paramsArray ? paramsArray.ElementType : Sequence(parameter.Type);
                        // A bool is a switch; a bool? keeps its three states, so it stays a nullable parameter.
                        if (parameter.Type.SpecialType == SpecialType.System_Boolean) {
                            parameterType = Automation + "SwitchParameter";
                            value = Escape(name) + ".IsPresent";
                            optional = true;
                        } else if (item != null) {
                            parameterType = _compilation.CreateArrayTypeSymbol(item).ToDisplayString(Format);
                            value = Escape(name);
                        } else {
                            // A nullable value type stays nullable, so -Width $null reaches the factory as null.
                            parameterType = (IsNullableValue(parameter.Type) ? parameter.Type : Underlying(parameter.Type)).ToDisplayString(Format);
                            value = Escape(name);
                        }
                        string help = DocText(factory, "param", parameter.Name, _documentation.For) ?? "The " + parameter.Name + " argument of " + (factory.MethodKind == MethodKind.Constructor ? "the constructor" : factory.Name) + ".";
                        _parameters.Append("        /// <summary>").Append(help).Append("</summary>\n")
                            .Append("        [").Append(Automation).Append("Parameter(Position = ").Append(index).Append(optional ? string.Empty : ", Mandatory = true").Append(")]\n")
                            // PowerShell refuses $null for a mandatory parameter unless it allows it.
                            .Append(AcceptsNull(parameter) ? "        [" + Automation + "AllowNull]\n" : string.Empty)
                            // Mandatory alone would also refuse '' and @(), which the factory accepts.
                            .Append(!optional && parameter.Type.SpecialType == SpecialType.System_String ? "        [" + Automation + "AllowEmptyString]\n" : string.Empty)
                            .Append(!optional && item != null ? "        [" + Automation + "AllowEmptyCollection]\n" : string.Empty)
                            .Append("        public ").Append(parameterType).Append(' ').Append(Escape(name)).Append(" { get; set; }\n\n");
                    }
                    // Each argument is cast to the factory's own parameter type, so the call reaches the chosen overload and a
                    // property set from it converts the way the constructor argument would.
                    string type = parameter.Type.ToDisplayString(Format);
                    string typed = "(" + type + ")(" + value + ")";
                    bool defaulted = parameter.HasExplicitDefaultValue || parameter.IsParams;
                    if (fallback != null && !defaulted) {
                        required.Add("bound.ContainsKey(\"" + bound + "\")");
                    }
                    if (fallback != null) {
                        assignments.Add("                if (bound.ContainsKey(\"" + bound + "\")) { model." + Escape(fallback[parameter].Name) + " = " + typed + "; }\n");
                    }
                    arguments.Add(optional && (defaulted || IsBool(parameter.Type)) ? "bound.ContainsKey(\"" + bound + "\") ? " + typed + " : " + Default(parameter) : typed);
                }
                if (failed) {
                    return;
                }
                IMethodSymbol? overridden = BaseNewModel() is IMethodSymbol nearest && (nearest.IsAbstract || nearest.IsVirtual || nearest.IsOverride) ? nearest : null;
                ITypeSymbol result = factory.MethodKind == MethodKind.Constructor ? _model : factory.ReturnType;
                string returnType = (overridden?.ReturnType ?? result).ToDisplayString(Format);
                if (overridden != null && !_compilation.ClassifyConversion(result, overridden.ReturnType).IsImplicit) {
                    _output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.InvalidFactory, _cmdlet.Locations.FirstOrDefault() ?? Location.None, _cmdlet.Name,
                        "NewModel returns " + overridden.ReturnType.ToDisplayString() + ", which " + result.ToDisplayString() + " does not convert to"));
                    return;
                }
                string modifiers = overridden == null ? "internal" : Modifier(overridden) + " override";
                string call = factory.MethodKind == MethodKind.Constructor
                    ? "new " + _model.ToDisplayString(Format) + "(" + string.Join(", ", arguments) + ")"
                    : _model.ToDisplayString(Format) + "." + Escape(factory.Name) + "(" + string.Join(", ", arguments) + ")";
                _factory.Append("\n        /// <summary>Creates the model from the bound parameters").Append(factory.MethodKind == MethodKind.Constructor ? " and applies the rest" : string.Empty).Append(".</summary>\n")
                    .Append("        ").Append(modifiers).Append(' ').Append(returnType).Append(" NewModel() {\n")
                    .Append("            global::System.Collections.Generic.Dictionary<string, object> bound = MyInvocation.BoundParameters;\n");
                if (fallback != null && required.Count > 0) {
                    string type = _model.ToDisplayString(Format);
                    _factory.Append("            ").Append(type).Append(" model;\n")
                        .Append("            if (").Append(string.Join(" && ", required)).Append(") {\n")
                        .Append("                model = ").Append(call).Append(";\n")
                        .Append("            } else {\n")
                        .Append("                model = new ").Append(type).Append("();\n");
                    foreach (string assignment in assignments) {
                        _factory.Append(assignment);
                    }
                    _factory.Append("            }\n")
                        .Append("            ApplyParameters(model, bound);\n")
                        .Append("            return model;\n");
                } else if (factory.MethodKind == MethodKind.Constructor) {
                    _factory.Append("            ").Append(_model.ToDisplayString(Format)).Append(" model = ").Append(call).Append(";\n")
                        .Append("            ApplyParameters(model, bound);\n")
                        .Append("            return model;\n");
                } else {
                    _factory.Append("            return ").Append(call).Append(";\n");
                }
                _factory.Append("        }\n");
            }

            // The settable property that keeps each argument of a constructor whose model also has a public parameterless
            // constructor; null when there is no such constructor or an argument has no property of its name and type.
            private Dictionary<IParameterSymbol, IPropertySymbol>? Fallback(IMethodSymbol factory) {
                if (factory.MethodKind != MethodKind.Constructor || factory.Parameters.Length == 0
                    || !_model.InstanceConstructors.Any(c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length == 0 && SetsRequiredMembers(c))) {
                    return null;
                }
                Dictionary<IParameterSymbol, IPropertySymbol> properties = new Dictionary<IParameterSymbol, IPropertySymbol>(SymbolEqualityComparer.Default);
                foreach (IParameterSymbol parameter in factory.Parameters) {
                    IPropertySymbol? property = Properties(_model).FirstOrDefault(p => string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase)
                        && IsSettable(p) && _compilation.ClassifyConversion(parameter.Type, p.Type).IsImplicit);
                    if (property == null) {
                        return null;
                    }
                    properties[parameter] = property;
                }
                return properties;
            }

            private string Modifier(IMethodSymbol method) {
                switch (method.DeclaredAccessibility) {
                    case Microsoft.CodeAnalysis.Accessibility.Public: return "public";
                    case Microsoft.CodeAnalysis.Accessibility.Internal: return "internal";
                    case Microsoft.CodeAnalysis.Accessibility.ProtectedOrInternal:
                        return SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, _cmdlet.ContainingAssembly) ? "protected internal" : "protected";
                    case Microsoft.CodeAnalysis.Accessibility.ProtectedAndInternal: return "private protected";
                    default: return "protected";
                }
            }

            // The element type of an array or IEnumerable<T> parameter (not a string), which takes an array.
            private ITypeSymbol? Sequence(ITypeSymbol type) {
                if (type.SpecialType == SpecialType.System_String) {
                    return null;
                }
                if (type is IArrayTypeSymbol array) {
                    return array.IsSZArray ? array.ElementType : null;
                }
                INamedTypeSymbol? enumerable = (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T ? named : null)
                    ?? type.AllInterfaces.FirstOrDefault(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
                if (enumerable == null || type.AllInterfaces.Any(i => i.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IDictionary<TKey, TValue>")) {
                    return null;
                }
                ITypeSymbol element = enumerable.TypeArguments[0];
                return _compilation.ClassifyConversion(_compilation.CreateArrayTypeSymbol(element), type).IsImplicit ? element : null;
            }

            // The parameter's default value as a C# expression, for an argument the caller did not bind.
            private string Default(IParameterSymbol parameter) {
                string type = parameter.Type.ToDisplayString(Format);
                if (parameter.IsParams && parameter.Type is IArrayTypeSymbol array) {
                    return EmptyArray(array.ElementType);
                }
                // A params collection, such as params IEnumerable<T> or params List<T>, gets an empty one, as a call without
                // arguments does.
                if (parameter.IsParams) {
                    if (Sequence(parameter.Type) is ITypeSymbol element) {
                        return EmptyArray(element);
                    }
                    if (parameter.Type is INamedTypeSymbol { IsAbstract: false } collection && collection.InstanceConstructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public)) {
                        return "new " + type + "()";
                    }
                }
                if (!parameter.HasExplicitDefaultValue || parameter.ExplicitDefaultValue == null) {
                    return "default(" + type + ")";
                }
                return "(" + type + ")(" + SymbolDisplay.FormatPrimitive(parameter.ExplicitDefaultValue, quoteStrings: true, useHexadecimalNumbers: false) + ")";
            }

            // A settings object: a public class of the model's assembly with something to set or add.
            private bool IsSettings(INamedTypeSymbol type) =>
                type.TypeKind == TypeKind.Class && type.SpecialType == SpecialType.None && !type.IsAbstract && type.DeclaredAccessibility == Accessibility.Public
                && SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, _model.ContainingAssembly)
                && Properties(type).Any(p => p.Type.TypeKind != TypeKind.Delegate && (IsSettable(p) || IsReadable(p) && CollectionItem(p.Type) != null));

            private static string Ensure(IPropertySymbol property, string member, string itemType) {
                string definition = property.Type.OriginalDefinition.ToDisplayString();
                bool fits = definition == "System.Collections.Generic.IList<T>" || definition == "System.Collections.Generic.ICollection<T>" || definition == "System.Collections.Generic.List<T>";
                return IsSettable(property) && fits
                    ? "                if (" + member + " == null) { " + member + " = new global::System.Collections.Generic.List<" + itemType + ">(); }\n"
                    : string.Empty;
            }

            // Whether the cmdlet declares this member itself (outside PowerShell's own base classes).
            private bool Declared(string name) => BaseTypes(_cmdlet).Where(type => !InPowerShell(type))
                .Any(type => type.GetMembers().Any(member => string.Equals(member.Name, name, StringComparison.OrdinalIgnoreCase)));

            // A common parameter's name can't be an alias either, so the advice to declare it under another name with
            // [Alias] fits only a base-class member such as Events.
            private static string AliasAdvice(string name) => CommonParameters.Contains(name) ? string.Empty : " with [Alias(\"" + name + "\")]";

            private bool Reserved(string name) => CommonParameters.Contains(name)
                || BaseTypes(_cmdlet).Where(InPowerShell).Any(type => type.GetMembers().Any(member => string.Equals(member.Name, name, StringComparison.OrdinalIgnoreCase)));

            private static bool InPowerShell(INamedTypeSymbol type) => type.ContainingNamespace.ToDisplayString() == "System.Management.Automation" || type.SpecialType == SpecialType.System_Object;

            private static bool AcceptsNull(IParameterSymbol parameter) =>
                IsNullableValue(parameter.Type) || parameter.Type.IsReferenceType && parameter.NullableAnnotation == NullableAnnotation.Annotated;

            // An empty array of the element type, keeping a jagged element's ranks after the new one: new string[0][].
            private static string EmptyArray(ITypeSymbol element) {
                string ranks = string.Empty;
                while (element is IArrayTypeSymbol inner) {
                    ranks += "[" + new string(',', inner.Rank - 1) + "]";
                    element = inner.ElementType;
                }
                return "new " + element.ToDisplayString(Format) + "[0]" + ranks;
            }

            private static bool IsNullableValue(ITypeSymbol type) => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };

            private static bool IsBool(ITypeSymbol type) => Underlying(type).SpecialType == SpecialType.System_Boolean;

            private static ITypeSymbol Underlying(ITypeSymbol type) =>
                type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type.WithNullableAnnotation(NullableAnnotation.None);

            // The property's summary as parameter help, or a plain sentence when it has none.
            private string Sentence(IPropertySymbol property) {
                string summary = Summary(property, _documentation.For);
                return summary == "." ? "Sets " + property.Name + "." : summary.Substring(2);
            }
        }
    
        // Member documentation by documentation id, read from the XML files of referenced assemblies (Name.xml beside Name.dll).
        private sealed class ReferenceDocumentation {
            private readonly Dictionary<string, AdditionalText> _files = new Dictionary<string, AdditionalText>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, Dictionary<string, string>?> _members = new Dictionary<string, Dictionary<string, string>?>(StringComparer.OrdinalIgnoreCase);

            internal ReferenceDocumentation(ImmutableArray<AdditionalText> files) {
                foreach (AdditionalText file in files) {
                    _files[System.IO.Path.GetFileNameWithoutExtension(file.Path)] = file;
                }
            }

            internal string? For(ISymbol symbol) {
                string? assembly = symbol.ContainingAssembly?.Name;
                string? id = symbol.OriginalDefinition.GetDocumentationCommentId();
                if (assembly == null || id == null) {
                    return null;
                }
                if (!_members.TryGetValue(assembly, out Dictionary<string, string>? members)) {
                    members = Read(assembly);
                    _members[assembly] = members;
                }
                return members != null && members.TryGetValue(id, out string? xml) ? xml : null;
            }

            private Dictionary<string, string>? Read(string assembly) {
                if (!_files.TryGetValue(assembly, out AdditionalText? file) || file.GetText() is not { } text) {
                    return null;
                }
                try {
                    System.Xml.Linq.XDocument document = System.Xml.Linq.XDocument.Parse(text.ToString());
                    if (document.Root?.Name.LocalName != "doc") {
                        return null;
                    }
                    Dictionary<string, string> members = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (System.Xml.Linq.XElement member in document.Root.Descendants("member")) {
                        string? name = (string?)member.Attribute("name");
                        if (name != null) {
                            members[name] = member.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
                        }
                    }
                    return members;
                } catch (System.Xml.XmlException) {
                    return null;
                }
            }
        }
}
}
