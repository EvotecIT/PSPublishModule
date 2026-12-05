using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static PowerForge.Generators.Fluent.FluentModel;

namespace PowerForge.Generators.Fluent {
    // [FluentScope]: sealed scope classes that wrap one model, forward the fluent methods generated for it and carry the
    // keywords that add and configure its children through their own scopes.
    public sealed partial class FluentGenerator {
        private sealed partial class Emitter {
            private sealed class ScopeEmitter {
                private readonly Emitter _emitter;
                private readonly HashSet<string> _fluentTypes;
                private readonly IReadOnlyList<string> _sources;
                private readonly HashSet<string> _reported = new HashSet<string>(StringComparer.Ordinal);
                private readonly Dictionary<INamedTypeSymbol, Scope> _scopes = new Dictionary<INamedTypeSymbol, Scope>(SymbolEqualityComparer.Default);
                private readonly List<(IMethodSymbol Method, MethodDeclarationSyntax Syntax)> _verbs = new List<(IMethodSymbol, MethodDeclarationSyntax)>();

                // The consumer's compilation with the generated fluent classes added, so the forwarded methods are exactly the
                // ones generated, read back as symbols.
                private Compilation _compilation;

                internal ScopeEmitter(Emitter emitter, IEnumerable<INamedTypeSymbol> fluentTypes, IReadOnlyList<string> sources) {
                    _emitter = emitter;
                    _compilation = emitter._compilation;
                    _fluentTypes = new HashSet<string>(fluentTypes.Select(Id), StringComparer.Ordinal);
                    _sources = sources;
                }

                private sealed class Scope {
                    internal Scope(INamedTypeSymbol model, string name, Location location, INamedTypeSymbol? existing) {
                        Model = model;
                        Name = name;
                        Location = location;
                        Existing = existing;
                    }

                    internal INamedTypeSymbol Model { get; }

                    internal string Name { get; }

                    internal Location Location { get; }

                    internal INamedTypeSymbol? Existing { get; }

                    internal string Qualified => Model.ContainingNamespace.IsGlobalNamespace ? "global::" + Name : "global::" + Model.ContainingNamespace.ToDisplayString() + "." + Name;
                }

                // One generated member of a scope. Stripped is the signature without the trailing callback, which decides whether a
                // keyword takes the call of a forwarded method.
                private sealed class Member {
                    internal Member(string name, string key, string stripped, string code, Location location, ISymbol? source) {
                        Name = name;
                        Key = key;
                        Stripped = stripped;
                        Code = code;
                        Location = location;
                        Source = source;
                    }

                    internal string Name { get; }

                    internal string Key { get; }

                    internal string Stripped { get; }

                    internal string Code { get; }

                    internal Location Location { get; }

                    internal ISymbol? Source { get; }
                }

                private static string Id(ISymbol symbol) => symbol.GetDocumentationCommentId() ?? symbol.ToDisplayString();

                private static bool Marked(ISymbol symbol) => Attribute(symbol, FluentAttributes.Scope) != null;

                internal void Run() {
                    List<INamedTypeSymbol> declared = AllTypes(_compilation.Assembly.GlobalNamespace).SelectMany(WithNested).ToList();
                    if (!declared.Any(type => Marked(type) || type.GetMembers().Any(member => member is IMethodSymbol or IPropertySymbol && Marked(member)))) {
                        return;
                    }
                    CSharpParseOptions? options = _compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions;
                    List<SyntaxTree> trees = _sources.Select(source => CSharpSyntaxTree.ParseText(source, options)).ToList();
                    _compilation = _compilation.AddSyntaxTrees(trees);
                    foreach (SyntaxTree tree in trees) {
                        SemanticModel model = _compilation.GetSemanticModel(tree);
                        foreach (MethodDeclarationSyntax syntax in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()) {
                            if (model.GetDeclaredSymbol(syntax) is IMethodSymbol { IsExtensionMethod: true } method) {
                                _verbs.Add((method, syntax));
                            }
                        }
                    }
                    List<INamedTypeSymbol> types = AllTypes(_compilation.Assembly.GlobalNamespace).SelectMany(WithNested).ToList();
                    List<INamedTypeSymbol> marked = types.Where(Marked).OrderBy(type => type.ToDisplayString(), StringComparer.Ordinal).ToList();
                    DeclareScopes(types, marked);
                    foreach (ISymbol member in types.SelectMany(type => type.GetMembers()).Where(member => member is IMethodSymbol or IPropertySymbol && Marked(member))) {
                        if (!marked.Any(type => BaseTypes(type).Contains(member.ContainingType, SymbolEqualityComparer.Default))) {
                            Report(FluentDiagnostics.ScopeOwnerMissing, AttributeLocation(member), member.ContainingType.Name, member.Name);
                        }
                    }
                    foreach (Scope scope in _scopes.Values) {
                        string source = Generate(scope);
                        string hint = scope.Qualified.Substring("global::".Length);
                        _emitter._output.AddSource(hint + ".Scope.g.cs", source);
                    }
                }

                private void DeclareScopes(List<INamedTypeSymbol> types, List<INamedTypeSymbol> marked) {
                    HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (INamedTypeSymbol type in marked) {
                        AttributeData attribute = Attribute(type, FluentAttributes.Scope)!;
                        Location location = AttributeLocation(type);
                        string? problem = type.TypeKind is not (TypeKind.Class or TypeKind.Struct) ? "only a class or struct gets a scope"
                            : type.IsGenericType ? "a generic type can't have a scope"
                            : BuilderArgument(attribute) != null ? "Builder applies to a factory method, not to a type"
                            : !_fluentTypes.Contains(Id(type)) ? "it isn't a [Fluent] type, so it has no fluent methods to forward; mark it [Fluent]"
                            : null;
                        string name = NamedArgument(attribute) ?? FluentStem(type) + "Scope";
                        if (problem == null && !SyntaxFacts.IsValidIdentifier(name)) {
                            problem = "'" + name + "' is not a valid type name";
                        }
                        if (problem != null) {
                            Report(FluentDiagnostics.ScopeInvalid, location, type.ToDisplayString(), problem);
                            continue;
                        }
                        INamespaceSymbol ns = type.ContainingNamespace;
                        string full = ns.IsGlobalNamespace ? name : ns.ToDisplayString() + "." + name;
                        INamedTypeSymbol? existing = types.FirstOrDefault(other => other.ContainingType == null && other.Arity == 0 && other.Name == name
                            && SymbolEqualityComparer.Default.Equals(other.ContainingNamespace, ns));
                        string? taken = !names.Add(full) ? "another scope already uses that name"
                            : existing != null && !(existing.TypeKind == TypeKind.Class && existing.DeclaringSyntaxReferences.All(reference =>
                                reference.GetSyntax() is ClassDeclarationSyntax declaration && declaration.Modifiers.Any(SyntaxKind.PartialKeyword)))
                                ? "'" + full + "' already exists and isn't a partial class"
                            : existing == null && _compilation.GetTypeByMetadataName(full) is INamedTypeSymbol referenced
                                && !SymbolEqualityComparer.Default.Equals(referenced.ContainingAssembly, _compilation.Assembly)
                                ? "the referenced assembly '" + referenced.ContainingAssembly.Name + "' already declares '" + full + "'"
                            : null;
                        if (taken != null) {
                            Report(FluentDiagnostics.ScopeNameTaken, location, type.ToDisplayString(), name, taken);
                            continue;
                        }
                        _scopes[type] = new Scope(type, name, location, existing);
                    }
                }

                // The scope that wraps a child: the child type's own, otherwise the nearest base type's.
                private Scope? ScopeOf(ITypeSymbol type) =>
                    type is INamedTypeSymbol named ? BaseTypes(named).Select(candidate => _scopes.TryGetValue(candidate, out Scope? scope) ? scope : null).FirstOrDefault(scope => scope != null) : null;

                private string Generate(Scope scope) {
                    SymbolDisplayFormat format = _emitter.Format;
                    INamedTypeSymbol model = scope.Model;
                    string modelType = model.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(format);
                    HashSet<string> handwritten = new HashSet<string>(StringComparer.Ordinal);
                    HashSet<string> handwrittenNames = new HashSet<string>(StringComparer.Ordinal);
                    foreach (ISymbol member in scope.Existing?.GetMembers() ?? ImmutableArrayEmpty) {
                        if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary } method) {
                            handwritten.Add(Key(method.Name, method.Arity, method.Parameters.Select(parameter => TypeKey(parameter.Type))));
                        } else if (!member.IsImplicitlyDeclared && member is not IMethodSymbol) {
                            handwrittenNames.Add(member.Name);
                        }
                    }
                    HashSet<string> reserved = new HashSet<string>(_compilation.GetSpecialType(SpecialType.System_Object).GetMembers().OfType<IMethodSymbol>()
                        .Where(method => method.MethodKind == MethodKind.Ordinary).Select(method => Key(method.Name, method.Arity, method.Parameters.Select(parameter => TypeKey(parameter.Type)))), StringComparer.Ordinal);

                    List<Member> keywords = new List<Member>();
                    HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
                    foreach ((ISymbol member, AttributeData attribute) in KeywordMembers(model)) {
                        foreach (Member keyword in Keywords(scope, member, attribute)) {
                            if (handwritten.Contains(keyword.Key) || handwrittenNames.Contains(keyword.Name)) { continue; }
                            string? clash = keyword.Name == "Model" ? "would hide the Model property"
                                : keyword.Name == scope.Name ? "can't share the name of its class"
                                : reserved.Contains(keyword.Key) ? "would hide the System.Object method of that name"
                                : !keys.Add(keyword.Key) ? "has the same signature as another keyword" : null;
                            if (clash != null) {
                                Report(FluentDiagnostics.ScopeDuplicate, keyword.Location, keyword.Name, scope.Name, clash);
                                continue;
                            }
                            keywords.Add(keyword);
                        }
                    }

                    List<Member> verbs = new List<Member>();
                    foreach (Member verb in Verbs(scope, modelType)) {
                        if (handwritten.Contains(verb.Key) || handwrittenNames.Contains(verb.Name)) { continue; }
                        IMethodSymbol method = (IMethodSymbol)verb.Source!;
                        List<ITypeSymbol> parameters = method.Parameters.Skip(1).Select(parameter => parameter.Type).ToList();
                        string withoutLast = parameters.Count > 0 && parameters[parameters.Count - 1].TypeKind == TypeKind.Delegate
                            ? Key(verb.Name, Arity(method), parameters.Take(parameters.Count - 1).Select(TypeKey)) : string.Empty;
                        Member? keyword = keywords.FirstOrDefault(k => k.Stripped == verb.Key || k.Stripped == withoutLast);
                        if (keyword != null) {
                            ISymbol source = keyword.Source!;
                            Report(FluentDiagnostics.ScopeReplacesVerb, keyword.Location, keyword.Name, source.ContainingType.Name, source.Name,
                                verb.Name + "(" + string.Join(", ", parameters.Select(type => type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat))) + ")", scope.Name);
                            continue;
                        }
                        string? clash = verb.Name == "Model" ? "would hide the Model property"
                            : verb.Name == scope.Name ? "can't share the name of its class"
                            : reserved.Contains(verb.Key) ? "would hide the System.Object method of that name"
                            : !keys.Add(verb.Key) ? "has the same signature as a keyword" : null;
                        if (clash != null) {
                            Report(FluentDiagnostics.ScopeDuplicate, scope.Location, verb.Name, scope.Name, "(forwarded from " + method.ContainingType.Name + ") " + clash);
                            continue;
                        }
                        verbs.Add(verb);
                    }

                    string docId = model.GetDocumentationCommentId() ?? model.Name;
                    bool global = model.ContainingNamespace.IsGlobalNamespace;
                    StringBuilder text = new StringBuilder();
                    text.Append("// <auto-generated>\n// Generated by PowerForge.Generators from the fluent methods of ").Append(model.ToDisplayString())
                        .Append(" and its [FluentScope] members.\n// Do not edit: change the model instead.\n// </auto-generated>\n")
                        .Append(_emitter.Nullable ? "#nullable enable\n\n" : "\n");
                    if (!global) {
                        text.Append("namespace ").Append(model.ContainingNamespace.ToDisplayString()).Append(" {\n");
                    }
                    text.Append("    /// <summary>Edits one <see cref=\"").Append(docId).Append("\"/>: its fluent methods and keywords, each returning this scope.</summary>\n")
                        .Append("    public sealed partial class ").Append(scope.Name).Append(" {\n")
                        .Append("        /// <summary>Creates a scope over <paramref name=\"model\"/>.</summary>\n")
                        .Append("        /// <param name=\"model\">The model the scope edits.</param>\n")
                        .Append("        internal ").Append(scope.Name).Append('(').Append(modelType).Append(" model) {\n");
                    if (!model.IsValueType) {
                        text.Append("            if (model == null) { throw new global::System.ArgumentNullException(nameof(model)); }\n");
                    }
                    text.Append("            Model = model;\n        }\n\n")
                        .Append("        /// <summary>The <see cref=\"").Append(docId).Append("\"/> this scope edits, for plain C# inside a lambda.</summary>\n")
                        .Append("        public ").Append(modelType).Append(" Model { get; }\n");
                    foreach (Member member in verbs.Concat(keywords)) {
                        text.Append('\n').Append(member.Code);
                    }
                    text.Append("    }\n");
                    if (!global) {
                        text.Append("}\n");
                    }
                    return text.ToString();
                }

                private static readonly System.Collections.Immutable.ImmutableArray<ISymbol> ImmutableArrayEmpty = System.Collections.Immutable.ImmutableArray<ISymbol>.Empty;

                private static string Key(string name, int arity, IEnumerable<string> parameterKeys) =>
                    name + (arity > 0 ? "`" + arity.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty) + "(" + string.Join(", ", parameterKeys) + ")";

                // A generated extension's type parameters without the receiver's own TSelf.
                private static int Arity(IMethodSymbol method) => method.TypeParameters.Count(parameter => !IsReceiverParameter(method, parameter));

                private static bool IsReceiverParameter(IMethodSymbol method, ITypeParameterSymbol parameter) =>
                    method.Parameters.Length > 0 && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, parameter);

                // The generated methods that apply to the model, one per signature: where a sealed type's own method and a base's
                // generic one both apply, the one closest to the model wins, as it does for a direct call.
                private IEnumerable<Member> Verbs(Scope scope, string modelType) {
                    INamedTypeSymbol model = scope.Model;
                    List<INamedTypeSymbol> chain = BaseTypes(model).ToList();
                    int Rank(IMethodSymbol method) {
                        ITypeSymbol receiver = method.Parameters[0].Type;
                        IEnumerable<ITypeSymbol> targets = receiver is ITypeParameterSymbol parameter ? parameter.ConstraintTypes : new[] { receiver };
                        int best = chain.Count;
                        foreach (ITypeSymbol target in targets) {
                            int index = chain.FindIndex(candidate => SymbolEqualityComparer.Default.Equals(candidate, target));
                            if (index >= 0 && index < best) { best = index; }
                        }
                        return best * 2 + (receiver is ITypeParameterSymbol ? 1 : 0);
                    }
                    Dictionary<string, (IMethodSymbol Method, MethodDeclarationSyntax Syntax, int Rank, int Order)> chosen =
                        new Dictionary<string, (IMethodSymbol, MethodDeclarationSyntax, int, int)>(StringComparer.Ordinal);
                    int order = 0;
                    foreach ((IMethodSymbol method, MethodDeclarationSyntax syntax) in _verbs) {
                        order++;
                        if (method.Parameters.Length == 0 || !Receives(method.Parameters[0].Type, model)) { continue; }
                        string key = Key(method.Name, Arity(method), method.Parameters.Skip(1).Select(parameter => TypeKey(parameter.Type)));
                        int rank = Rank(method);
                        if (!chosen.TryGetValue(key, out var current) || rank < current.Rank) {
                            chosen[key] = (method, syntax, rank, current.Order == 0 ? order : current.Order);
                        }
                    }
                    foreach (KeyValuePair<string, (IMethodSymbol Method, MethodDeclarationSyntax Syntax, int Rank, int Order)> pair in chosen.OrderBy(pair => pair.Value.Order)) {
                        yield return Forwarder(scope, modelType, pair.Key, pair.Value.Method, pair.Value.Syntax);
                    }
                }

                private Member Forwarder(Scope scope, string modelType, string key, IMethodSymbol method, MethodDeclarationSyntax syntax) {
                    ITypeParameterSymbol? receiver = method.TypeParameters.FirstOrDefault(parameter => IsReceiverParameter(method, parameter));
                    string name = syntax.Identifier.Text;
                    List<string> typeParameters = (syntax.TypeParameterList?.Parameters ?? default)
                        .Where(parameter => receiver == null || parameter.Identifier.ValueText != receiver.Name).Select(parameter => parameter.ToString()).ToList();
                    string constraints = string.Concat(syntax.ConstraintClauses
                        .Where(clause => receiver == null || clause.Name.Identifier.ValueText != receiver.Name).Select(clause => " " + clause.ToString()));
                    List<ParameterSyntax> parameters = syntax.ParameterList.Parameters.Skip(1).ToList();
                    string arguments = string.Concat(parameters.Select((parameter, index) => ", " + (method.Parameters[index + 1].Type.TypeKind != TypeKind.Dynamic ? string.Empty
                        : _emitter.Nullable ? "(object?)" : "(object)") + parameter.Identifier.Text));
                    // A static call with explicit type arguments binds to exactly this method, never to an instance method of the
                    // model with the same name.
                    string typeArguments = method.IsGenericMethod
                        ? "<" + string.Join(", ", method.TypeParameters.Select(parameter => receiver != null && SymbolEqualityComparer.Default.Equals(parameter, receiver) ? modelType : Escape(parameter.Name))) + ">"
                        : string.Empty;
                    StringBuilder code = new StringBuilder(VerbDocumentation(syntax, method.Parameters[0].Name, receiver?.Name));
                    code.Append("        public ").Append(scope.Name).Append(' ').Append(name)
                        .Append(typeParameters.Count == 0 ? string.Empty : "<" + string.Join(", ", typeParameters) + ">")
                        .Append('(').Append(string.Join(", ", parameters.Select(parameter => parameter.ToString()))).Append(')').Append(constraints).Append(" {\n")
                        .Append("            ").Append(method.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Append('.').Append(name).Append(typeArguments)
                        .Append("(this.Model").Append(arguments).Append(");\n")
                        .Append("            return this;\n        }\n");
                    return new Member(method.Name, key, key, code.ToString(), scope.Location, method);
                }

                // The generated method's documentation without its receiver and examples, returning the scope.
                private static string VerbDocumentation(MethodDeclarationSyntax syntax, string receiver, string? receiverType) {
                    StringBuilder doc = new StringBuilder();
                    bool example = false;
                    bool returns = false;
                    foreach (string raw in syntax.GetLeadingTrivia().ToFullString().Split('\n')) {
                        string line = raw.Trim();
                        if (!line.StartsWith("///", StringComparison.Ordinal)) { continue; }
                        string content = line.Substring(3).TrimStart();
                        if (content.StartsWith("<example>", StringComparison.Ordinal)) { example = true; }
                        if (example) {
                            if (content.Contains("</example>")) { example = false; }
                            continue;
                        }
                        if (content.StartsWith("<param name=\"" + receiver + "\">", StringComparison.Ordinal)
                            || receiverType != null && content.StartsWith("<typeparam name=\"" + receiverType + "\">", StringComparison.Ordinal)) {
                            continue;
                        }
                        if (content.StartsWith("<returns>", StringComparison.Ordinal)) {
                            content = "<returns>The same scope.</returns>";
                            returns = true;
                        }
                        doc.Append("        /// ").Append(content).Append('\n');
                    }
                    if (!returns) {
                        doc.Append("        /// <returns>The same scope.</returns>\n");
                    }
                    return doc.ToString();
                }

                // The [FluentScope] members of the model and its base types, the most derived override of each.
                private static IEnumerable<(ISymbol Member, AttributeData Attribute)> KeywordMembers(INamedTypeSymbol model) {
                    HashSet<ISymbol> overridden = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
                    foreach (ISymbol member in BaseTypes(model).SelectMany(type => type.GetMembers())) {
                        if (member is not (IMethodSymbol { MethodKind: MethodKind.Ordinary } or IPropertySymbol) || overridden.Contains(member.OriginalDefinition)) { continue; }
                        AttributeData? attribute = null;
                        for (ISymbol? declared = member; declared != null; declared = Overridden(declared)) {
                            if (!SymbolEqualityComparer.Default.Equals(declared, member)) { overridden.Add(declared.OriginalDefinition); }
                            attribute ??= Attribute(declared, FluentAttributes.Scope);
                        }
                        if (attribute != null) {
                            yield return (member, attribute);
                        }
                    }
                }

                private static ISymbol? Overridden(ISymbol member) => member switch {
                    IMethodSymbol method => method.OverriddenMethod,
                    IPropertySymbol property => property.OverriddenProperty,
                    _ => null
                };

                private static INamedTypeSymbol? BuilderArgument(AttributeData attribute) =>
                    attribute.NamedArguments.FirstOrDefault(argument => argument.Key == "Builder").Value.Value as INamedTypeSymbol;

                private static bool IsCreator(string name) =>
                    StartsWithWord(name, "Add") || StartsWithWord(name, "Insert");

                private static bool StartsWithWord(string name, string prefix) =>
                    name.StartsWith(prefix, StringComparison.Ordinal) && (name.Length == prefix.Length || char.IsUpper(name[prefix.Length]));

                private static string KeywordName(IMethodSymbol method) =>
                    method.Name.Length > 3 && StartsWithWord(method.Name, "Add") ? method.Name.Substring(3) : method.Name;

                private IEnumerable<Member> Keywords(Scope scope, ISymbol member, AttributeData attribute) {
                    Location location = attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? member.Locations.FirstOrDefault() ?? Location.None;
                    string owner = member.ContainingType.Name;
                    string? named = NamedArgument(attribute);
                    INamedTypeSymbol? builder = BuilderArgument(attribute);
                    if (member is IPropertySymbol property) {
                        if (builder != null) {
                            return Invalid(location, owner, property.Name, "Builder applies to a factory method, not to a property");
                        }
                        if (property.IsStatic || property.IsIndexer || property.GetMethod == null
                            || property.GetMethod.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal)) {
                            return Invalid(location, owner, property.Name, "it must be a readable instance property, public or internal");
                        }
                        return Accessor(scope, property, property.Type, named ?? property.Name, location, "." + Escape(property.Name));
                    }
                    IMethodSymbol method = (IMethodSymbol)member;
                    if (method.IsStatic || method.ReturnsVoid || method.ReturnsByRef || method.ReturnsByRefReadonly) {
                        return Invalid(location, owner, method.Name, "it must be an instance method returning the model it adds or configures");
                    }
                    string name = named ?? KeywordName(method);
                    if (!SyntaxFacts.IsValidIdentifier(name)) {
                        Report(FluentDiagnostics.InvalidName, location, name, owner, method.Name);
                        return Enumerable.Empty<Member>();
                    }
                    if (builder != null) {
                        return BuilderKeyword(scope, method, builder, name, location);
                    }
                    if (MutatorProblem(method, name) is string problem) {
                        return Invalid(location, owner, method.Name, problem);
                    }
                    if (method.Parameters.Length == 0 && !IsCreator(method.Name)) {
                        return Accessor(scope, method, method.ReturnType, named ?? method.Name, location, "." + Escape(method.Name) + "()");
                    }
                    return Creator(scope, method, name, location);
                }

                private IEnumerable<Member> Invalid(Location location, string owner, string member, string problem) {
                    Report(FluentDiagnostics.ScopeInvalid, location, owner + "." + member, problem);
                    return Enumerable.Empty<Member>();
                }

                // The model expression a member is called on: through its declaring type, so a member a derived type hides with
                // new can't take the call.
                private string Target(Scope scope, ISymbol member) =>
                    scope.Model.IsValueType || SymbolEqualityComparer.Default.Equals(member.ContainingType, scope.Model)
                        ? "this.Model"
                        : "((" + member.ContainingType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(_emitter.Format) + ")this.Model)";

                private static string ActionOf(string type) => "global::System.Action<" + type + ">";

                private static string Unique(string name, IEnumerable<string> taken) {
                    HashSet<string> used = new HashSet<string>(taken, StringComparer.Ordinal);
                    string candidate = name;
                    for (int attempt = 1; used.Contains(candidate); attempt++) {
                        candidate = name + attempt.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }
                    return candidate;
                }

                private static string NullCheck(string parameter) => "            if (" + parameter + " == null) { throw new global::System.ArgumentNullException(nameof(" + parameter + ")); }\n";

                // Name(Action<ChildScope> configure) for a child the model already owns.
                private IEnumerable<Member> Accessor(Scope scope, ISymbol member, ITypeSymbol childType, string name, Location location, string access) {
                    if (!SyntaxFacts.IsValidIdentifier(name)) {
                        Report(FluentDiagnostics.InvalidName, location, name, member.ContainingType.Name, member.Name);
                        yield break;
                    }
                    Scope? child = ScopeOf(childType);
                    if (child == null) {
                        Report(FluentDiagnostics.ScopeChildMissing, location, member.ContainingType.Name, member.Name, childType.ToDisplayString());
                        yield break;
                    }
                    string expression = Target(scope, member) + access;
                    if (childType.IsReferenceType && childType.NullableAnnotation == NullableAnnotation.Annotated) {
                        expression = "(" + expression + " ?? throw new global::System.InvalidOperationException(\"" + member.Name + " is not set.\"))";
                    }
                    StringBuilder code = new StringBuilder();
                    code.Append("        /// <summary>").Append(DocText(member, "summary", null) ?? "Configures " + new XText(member.Name) + ".").Append("</summary>\n")
                        .Append("        /// <param name=\"configure\">Configures it through its scope.</param>\n")
                        .Append("        /// <returns>The same scope.</returns>\n")
                        .Append("        public ").Append(scope.Name).Append(' ').Append(Escape(name)).Append('(').Append(ActionOf(child.Qualified)).Append(" configure) {\n")
                        .Append(NullCheck("configure"))
                        .Append("            configure(new ").Append(child.Qualified).Append('(').Append(expression).Append("));\n")
                        .Append("            return this;\n        }\n");
                    yield return new Member(name, Key(name, 0, new[] { ActionOf(child.Qualified) }), Key(name, 0, Array.Empty<string>()),
                        code.ToString(), location, member);
                }

                // Name(args..., Action<ChildScope>? configure = null) for a method that adds a child; a method already taking an
                // Action<TChild> last keeps it instead.
                private IEnumerable<Member> Creator(Scope scope, IMethodSymbol method, string name, Location location) {
                    string typeParameters = method.TypeParameters.Length == 0 ? string.Empty : "<" + string.Join(", ", method.TypeParameters.Select(parameter => Escape(parameter.Name))) + ">";
                    string constraints = _emitter.Constraints(method.TypeParameters);
                    string call = Target(scope, method) + "." + Escape(method.Name) + typeParameters + "(" + string.Join(", ", method.Parameters.Select(parameter =>
                        (parameter.Type.TypeKind != TypeKind.Dynamic ? string.Empty : _emitter.Nullable ? "(object?)" : "(object)") + Escape(parameter.Name))) + ")";
                    List<string> keys = method.Parameters.Select(parameter => TypeKey(parameter.Type)).ToList();
                    int arity = method.Arity;
                    IParameterSymbol? last = method.Parameters.LastOrDefault();
                    bool keepsCallback = last != null && last.Type is INamedTypeSymbol { TypeArguments.Length: 1 } action
                        && action.OriginalDefinition.ToDisplayString() == "System.Action<T>" && SymbolEqualityComparer.Default.Equals(action.TypeArguments[0], method.ReturnType);
                    if (keepsCallback) {
                        string doc = KeywordDocumentation(method, null, null);
                        string code = doc + Signature(scope, name, typeParameters, ParametersText(method, required: false, keepParams: true), constraints)
                            + "            " + call + ";\n            return this;\n        }\n";
                        yield return new Member(name, Key(name, arity, keys), Key(name, arity, keys.Take(keys.Count - 1)), code, location, method);
                        yield break;
                    }
                    Scope? child = ScopeOf(method.ReturnType);
                    if (child == null) {
                        Report(FluentDiagnostics.ScopeChildMissing, location, method.ContainingType.Name, method.Name, method.ReturnType.ToDisplayString());
                        yield break;
                    }
                    List<string> names = method.Parameters.Select(parameter => parameter.Name).ToList();
                    string configure = Unique("configure", names);
                    string local = Unique("child", names.Concat(new[] { configure }));
                    string childType = method.ReturnType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(_emitter.Format);
                    bool nullable = method.ReturnType.IsReferenceType && method.ReturnType.NullableAnnotation == NullableAnnotation.Annotated;
                    string scopeKey = ActionOf(child.Qualified);
                    string callbackDoc = "Configures the new item through its scope.";
                    if (last != null && last.IsParams) {
                        // A params array must come last, so the callback gets its own overload taking the array.
                        string plain = KeywordDocumentation(method, null, null);
                        yield return new Member(name, Key(name, arity, keys), Key(name, arity, keys),
                            plain + Signature(scope, name, typeParameters, ParametersText(method, required: false, keepParams: true), constraints)
                                + "            " + call + ";\n            return this;\n        }\n", location, method);
                        string withCallback = KeywordDocumentation(method, configure, callbackDoc);
                        yield return new Member(name, Key(name, arity, keys.Concat(new[] { scopeKey })), Key(name, arity, keys),
                            withCallback + Signature(scope, name, typeParameters, ParametersText(method, required: true, keepParams: false) + ", " + ActionOf(child.Qualified) + " " + configure, constraints)
                                + NullCheck(configure)
                                + "            " + childType + " " + local + " = " + call + (nullable ? " ?? throw new global::System.InvalidOperationException(\"" + method.Name + " returned null.\")" : string.Empty) + ";\n"
                                + "            " + configure + "(new " + child.Qualified + "(" + local + "));\n"
                                + "            return this;\n        }\n", location, method);
                        yield break;
                    }
                    string optionalCallback = ActionOf(child.Qualified) + (_emitter.Nullable ? "?" : string.Empty) + " " + configure + " = null";
                    string text = ParametersText(method, required: false, keepParams: true);
                    yield return new Member(name, Key(name, arity, keys.Concat(new[] { scopeKey })), Key(name, arity, keys),
                        KeywordDocumentation(method, configure, callbackDoc)
                            + Signature(scope, name, typeParameters, (text.Length == 0 ? string.Empty : text + ", ") + optionalCallback, constraints)
                            + "            " + childType + (nullable ? "?" : string.Empty) + " " + local + " = " + call + ";\n"
                            + "            if (" + configure + " != null" + (nullable ? " && " + local + " != null" : string.Empty) + ") { " + configure + "(new " + child.Qualified + "(" + local + ")); }\n"
                            + "            return this;\n        }\n", location, method);
                }

                // Name(Action<Builder> compose): composes a new builder and has it build the child from the scope's model.
                private IEnumerable<Member> BuilderKeyword(Scope scope, IMethodSymbol method, INamedTypeSymbol builder, string name, Location location) {
                    string? problem = null;
                    if (builder.TypeKind != TypeKind.Class || builder.IsAbstract || builder.IsStatic || builder.IsGenericType || !IsPublic(builder)) {
                        problem = "a public, non-abstract, non-generic class";
                    } else if (!builder.InstanceConstructors.Any(constructor => constructor.Parameters.Length == 0
                        && constructor.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal)) {
                        problem = "a parameterless constructor, public or internal";
                    } else if (!BaseTypes(builder).SelectMany(type => type.GetMembers("Build")).OfType<IMethodSymbol>().Any(build => !build.IsStatic && !build.IsGenericMethod
                        && build.Parameters.Length == 1 && build.Parameters[0].RefKind == RefKind.None && Derives(scope.Model, build.Parameters[0].Type)
                        && SymbolEqualityComparer.Default.Equals(build.ReturnType, method.ReturnType)
                        && build.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal or Accessibility.Public
                        && _compilation.IsSymbolAccessibleWithin(build, _compilation.Assembly))) {
                        problem = "an internal instance method 'Build(" + scope.Model.Name + ")' returning '" + method.ReturnType.ToDisplayString() + "'";
                    }
                    if (problem != null) {
                        Report(FluentDiagnostics.ScopeBuilderInvalid, location, builder.ToDisplayString(), method.ContainingType.Name, method.Name, problem);
                        yield break;
                    }
                    string builderType = builder.ToDisplayString(_emitter.Format);
                    StringBuilder code = new StringBuilder();
                    code.Append("        /// <summary>").Append(DocText(method, "summary", null) ?? "Adds " + new XText(method.ReturnType.Name) + " composed with a builder.").Append("</summary>\n")
                        .Append("        /// <param name=\"compose\">Composes the builder, which then builds the item.</param>\n")
                        .Append("        /// <returns>The same scope.</returns>\n")
                        .Append("        public ").Append(scope.Name).Append(' ').Append(Escape(name)).Append('(').Append(ActionOf(builderType)).Append(" compose) {\n")
                        .Append(NullCheck("compose"))
                        .Append("            ").Append(builderType).Append(" builder = new ").Append(builderType).Append("();\n")
                        .Append("            compose(builder);\n")
                        .Append("            builder.Build(this.Model);\n")
                        .Append("            return this;\n        }\n");
                    INamedTypeSymbol action = _compilation.GetTypeByMetadataName("System.Action`1")!.Construct(builder);
                    yield return new Member(name, Key(name, 0, new[] { TypeKey(action) }), Key(name, 0, Array.Empty<string>()), code.ToString(), location, method);
                }

                private static bool IsPublic(INamedTypeSymbol type) {
                    for (INamedTypeSymbol? current = type; current != null; current = current.ContainingType) {
                        if (current.DeclaredAccessibility != Accessibility.Public) { return false; }
                    }
                    return true;
                }

                private string Signature(Scope scope, string name, string typeParameters, string parameters, string constraints) =>
                    "        public " + scope.Name + " " + Escape(name) + typeParameters + "(" + parameters + ")" + constraints + " {\n";

                // The method's own documentation, returning the scope, plus the callback the keyword adds.
                private static string KeywordDocumentation(IMethodSymbol method, string? callback, string? callbackDoc) {
                    StringBuilder doc = new StringBuilder();
                    doc.Append("        /// <summary>").Append(DocText(method, "summary", null) ?? "Adds " + new XText(method.ReturnType.Name) + ".").Append("</summary>\n");
                    foreach (IParameterSymbol parameter in method.Parameters) {
                        doc.Append("        /// <param name=\"").Append(parameter.Name).Append("\">").Append(DocText(method, "param", parameter.Name) ?? "The value.").Append("</param>\n");
                    }
                    if (callback != null) {
                        doc.Append("        /// <param name=\"").Append(callback).Append("\">").Append(callbackDoc).Append("</param>\n");
                    }
                    foreach (ITypeParameterSymbol typeParameter in method.TypeParameters) {
                        doc.Append("        /// <typeparam name=\"").Append(typeParameter.Name).Append("\">")
                            .Append(DocText(method, "typeparam", typeParameter.Name) ?? "The type of the value.").Append("</typeparam>\n");
                    }
                    doc.Append("        /// <returns>The same scope.</returns>\n");
                    return doc.ToString();
                }

                // A method's parameters as the keyword repeats them, without the leading ", ".
                private string ParametersText(IMethodSymbol method, bool required, bool keepParams) {
                    string text = string.Concat(method.Parameters.Select(parameter => _emitter.ParameterText(parameter, switchLike: false, required, splitParams: !keepParams)));
                    return text.Length == 0 ? text : text.Substring(2);
                }

                private void Report(DiagnosticDescriptor descriptor, Location location, params object[] arguments) {
                    string key = descriptor.Id + "|" + location + "|" + string.Join("|", arguments);
                    if (_reported.Add(key)) {
                        _emitter._output.ReportDiagnostic(Diagnostic.Create(descriptor, location, arguments));
                    }
                }

                private static Location AttributeLocation(ISymbol symbol) =>
                    Attribute(symbol, FluentAttributes.Scope)?.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? symbol.Locations.FirstOrDefault() ?? Location.None;
            }
        }
    }
}
