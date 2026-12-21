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
                private readonly HashSet<string> _stubs = new HashSet<string>(StringComparer.Ordinal);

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

                // One generated member of a scope. Parameters are the signature keys (method type parameters by position, a
                // by-reference parameter marked), and Required how many of them a call must pass. Short is the call the member
                // also takes without its callback, and Bare its signature without the callback whatever the callback's default;
                // they decide whether a keyword takes over a forwarded method. A keyword that can also be emitted as a plain
                // overload plus one taking the callback carries that pair in Split, for when its short call would be ambiguous.
                private sealed class Member {
                    internal Member(string name, int arity, IReadOnlyList<string> parameters, int required, string? shortKey, string? bare,
                        string code, Location location, ISymbol? source, ITypeSymbol? child = null, bool expands = false) {
                        Name = name;
                        Arity = arity;
                        Parameters = parameters;
                        Required = required;
                        Key = ScopeEmitter.Key(name, arity, parameters);
                        Short = shortKey ?? Key;
                        Bare = bare;
                        Code = code;
                        Location = location;
                        Source = source;
                        Child = child;
                        Expands = expands;
                    }

                    internal string Name { get; }

                    internal int Arity { get; }

                    internal IReadOnlyList<string> Parameters { get; }

                    internal int Required { get; }

                    internal string Key { get; }

                    internal string Short { get; }

                    internal string? Bare { get; }

                    internal string Code { get; }

                    internal Location Location { get; }

                    internal ISymbol? Source { get; }

                    internal ITypeSymbol? Child { get; }

                    internal bool IsKeyword => Child != null;

                    // Ends in a params array, so a call leaving arguments out takes it only in its expanded form.
                    internal bool Expands { get; }

                    internal IReadOnlyList<Member>? Split { get; set; }
                }

                // Two overloads of one name are ambiguous for the shortest call either takes when, up to the arguments that
                // call passes, their parameters are the same and both still need a default for the rest. Where only one of them
                // ends in a params array, the other takes that call in its normal form and wins it.
                private static bool Ambiguous(Member first, Member second) {
                    if (first.Name != second.Name || first.Arity != second.Arity || first.Expands != second.Expands) { return false; }
                    int common = 0;
                    while (common < first.Parameters.Count && common < second.Parameters.Count && first.Parameters[common] == second.Parameters[common]) { common++; }
                    int passed = Math.Max(first.Required, second.Required);
                    return passed <= common && passed < first.Parameters.Count && passed < second.Parameters.Count;
                }

                private static int RequiredCount(IEnumerable<IParameterSymbol> parameters) =>
                    parameters.Count(parameter => !parameter.IsOptional && !parameter.HasExplicitDefaultValue && !parameter.IsParams);

                // Signature keys for parameters: a method type parameter by its position among the ones the emitted member
                // declares (or as given in the map), and ref, out and in alike, since overloads can't differ by those alone.
                private static List<string> ParameterKeys(IEnumerable<IParameterSymbol> parameters, IReadOnlyDictionary<ITypeParameterSymbol, string> map) =>
                    parameters.Select(parameter => (parameter.RefKind == RefKind.None ? string.Empty : "ref ") + TypeKeyOf(parameter.Type, map)).ToList();

                private static string TypeKeyOf(ITypeSymbol type, IReadOnlyDictionary<ITypeParameterSymbol, string> map) {
                    switch (type) {
                        case ITypeParameterSymbol parameter when map.TryGetValue(parameter, out string? key):
                            return key;
                        case IArrayTypeSymbol array:
                            return TypeKeyOf(array.ElementType, map) + "[" + new string(',', array.Rank - 1) + "]";
                        case INamedTypeSymbol { IsTupleType: true } tuple:
                            return "(" + string.Join(", ", tuple.TupleElements.Select(element => TypeKeyOf(element.Type, map))) + ")";
                        case INamedTypeSymbol named when named.TypeArguments.Length > 0 || named.ContainingType != null:
                            string qualified = named.ContainingType != null ? TypeKeyOf(named.ContainingType, map) + "." + Escape(named.Name) : named.ToDisplayString(QualifiedName);
                            return named.TypeArguments.Length == 0 ? qualified : qualified + "<" + string.Join(", ", named.TypeArguments.Select(argument => TypeKeyOf(argument, map))) + ">";
                        default:
                            return TypeKey(type);
                    }
                }

                // Method type parameters keyed by position; the receiver's own TSelf, which the scope binds, by the model's key.
                private static Dictionary<ITypeParameterSymbol, string> TypeParameterMap(IMethodSymbol method, ITypeParameterSymbol? receiver, string? receiverKey) {
                    Dictionary<ITypeParameterSymbol, string> map = new Dictionary<ITypeParameterSymbol, string>(SymbolEqualityComparer.Default);
                    int index = 0;
                    foreach (ITypeParameterSymbol parameter in method.TypeParameters) {
                        map[parameter] = receiver != null && SymbolEqualityComparer.Default.Equals(parameter, receiver)
                            ? receiverKey!
                            : "!!" + (index++).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }
                    return map;
                }

                private static Dictionary<ITypeParameterSymbol, string> TypeParameterMap(IMethodSymbol method) => TypeParameterMap(method, null, null);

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
                    // An empty part for each scope nobody has declared yet, so a handwritten part that names a generated scope
                    // binds to it, and its members are matched by the same keys the generated ones get.
                    StringBuilder stubs = new StringBuilder();
                    foreach (INamedTypeSymbol type in declared.Where(Marked)) {
                        string name = ScopeName(type);
                        INamespaceSymbol ns = type.ContainingNamespace;
                        string full = ns.IsGlobalNamespace ? name : ns.ToDisplayString() + "." + name;
                        if (SyntaxFacts.IsValidIdentifier(name) && _compilation.GetTypeByMetadataName(full) == null && _stubs.Add(full)) {
                            stubs.Append(ns.IsGlobalNamespace ? "partial class " + name + " { }\n" : "namespace " + ns.ToDisplayString() + " { partial class " + name + " { } }\n");
                        }
                    }
                    if (stubs.Length > 0) {
                        _compilation = _compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(stubs.ToString(), options));
                    }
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
                            : type.IsRefLikeType ? "a ref struct can't be kept by a scope class"
                            : type.IsGenericType ? "a generic type can't have a scope"
                            : HasBuilder(attribute) ? "Builder applies to a factory method, not to a type"
                            : !_fluentTypes.Contains(Id(type)) ? "it isn't a [Fluent] type, so it has no fluent methods to forward; mark it [Fluent]"
                            : ReferencedFluentBase(type) is INamedTypeSymbol referencedBase
                                ? "its base type '" + referencedBase.ToDisplayString() + "' gets its fluent methods in the assembly '" + referencedBase.ContainingAssembly.Name
                                    + "'. A scope can only forward methods generated in its own assembly. Remove [FluentScope] from this type. To use the base scope here, declare it in the base assembly and expose a public constructor or factory there because the generated constructor is internal"
                            : null;
                        string name = ScopeName(type);
                        if (problem == null && !SyntaxFacts.IsValidIdentifier(name)) {
                            problem = "'" + name + "' is not a valid type name";
                        }
                        if (problem != null) {
                            Report(FluentDiagnostics.ScopeInvalid, location, type.ToDisplayString(), problem);
                            continue;
                        }
                        INamespaceSymbol ns = type.ContainingNamespace;
                        string full = ns.IsGlobalNamespace ? name : ns.ToDisplayString() + "." + name;
                        INamedTypeSymbol? existing = _stubs.Contains(full) ? null : types.FirstOrDefault(other => other.ContainingType == null && other.Arity == 0 && other.Name == name
                            && SymbolEqualityComparer.Default.Equals(other.ContainingNamespace, ns));
                        string? taken = !names.Add(full) ? "another scope already uses that name"
                            : existing != null && existing.IsStatic ? "'" + full + "' already exists and is static"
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

                // A [Fluent] base type from another assembly: its methods are generated there, so a scope here would miss them.
                private INamedTypeSymbol? ReferencedFluentBase(INamedTypeSymbol type) =>
                    BaseTypes(type).Skip(1).FirstOrDefault(candidate => !SymbolEqualityComparer.Default.Equals(candidate.ContainingAssembly, _compilation.Assembly)
                        && Attribute(candidate, FluentAttributes.Fluent) != null);

                private static string ScopeName(INamedTypeSymbol type) => NamedArgument(Attribute(type, FluentAttributes.Scope)) ?? FluentStem(type) + "Scope";

                // The scope that wraps a child: the child type's own, otherwise the nearest base type's.
                private Scope? ScopeOf(ITypeSymbol type) =>
                    type is INamedTypeSymbol named ? BaseTypes(named).Select(candidate => _scopes.TryGetValue(candidate, out Scope? scope) ? scope : null).FirstOrDefault(scope => scope != null) : null;

                private string Generate(Scope scope) {
                    SymbolDisplayFormat format = _emitter.Format;
                    INamedTypeSymbol model = scope.Model;
                    string modelType = model.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(format);
                    HashSet<string> handwritten = new HashSet<string>(StringComparer.Ordinal);
                    HashSet<string> handwrittenNames = new HashSet<string>(StringComparer.Ordinal);
                    List<Member> handwrittenMethods = new List<Member>();
                    bool handwrittenConstructor = false;
                    foreach (ISymbol member in scope.Existing?.GetMembers() ?? ImmutableArrayEmpty) {
                        if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary } method) {
                            Member written = new Member(method.Name, method.Arity, ParameterKeys(method.Parameters, TypeParameterMap(method)), RequiredCount(method.Parameters),
                                null, null, string.Empty, scope.Location, method, expands: method.Parameters.LastOrDefault()?.IsParams == true);
                            handwritten.Add(written.Key);
                            handwrittenMethods.Add(written);
                        } else if (member is IMethodSymbol { MethodKind: MethodKind.Constructor, IsStatic: false, IsImplicitlyDeclared: false } constructor
                            && constructor.Parameters.Length == 1 && constructor.Parameters[0].RefKind == RefKind.None
                            && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, model)) {
                            // It replaces the generated one, and other scopes create this one through it, so they must be able to call it.
                            handwrittenConstructor = true;
                            if (constructor.DeclaredAccessibility is not (Accessibility.Internal or Accessibility.Public or Accessibility.ProtectedOrInternal)) {
                                Report(FluentDiagnostics.ScopeInvalid, constructor.Locations.FirstOrDefault() ?? scope.Location, scope.Name + "(" + model.Name + ")",
                                    "other scopes create this scope through it, so it must be internal or public");
                            }
                        } else if (!member.IsImplicitlyDeclared && member is not IMethodSymbol) {
                            handwrittenNames.Add(member.Name);
                        }
                    }
                    Dictionary<ITypeParameterSymbol, string> none = new Dictionary<ITypeParameterSymbol, string>(SymbolEqualityComparer.Default);
                    HashSet<string> reserved = new HashSet<string>(_compilation.GetSpecialType(SpecialType.System_Object).GetMembers().OfType<IMethodSymbol>()
                        .Where(method => method.MethodKind == MethodKind.Ordinary).Select(method => Key(method.Name, method.Arity, ParameterKeys(method.Parameters, none))), StringComparer.Ordinal);

                    List<Member> placed = new List<Member>();
                    // Keywords a handwritten member replaced: they still take over the forwarded methods they would have.
                    List<Member> replacedKeywords = new List<Member>();
                    bool Handwritten(Member member) => handwritten.Contains(member.Key) || handwrittenNames.Contains(member.Name);
                    string? Clash(Member member) => member.Name == "Model" ? "would hide the Model property"
                        : member.Name == scope.Name ? "can't share the name of its class"
                        : reserved.Contains(member.Key) ? "would hide the System.Object method of that name"
                        : null;
                    void Drop(Member member, string problem) {
                        if (member.IsKeyword) {
                            Report(FluentDiagnostics.ScopeDuplicate, member.Location, member.Name, scope.Name, problem);
                        } else {
                            Report(FluentDiagnostics.ScopeDuplicate, scope.Location, member.Name, scope.Name, "(forwarded from " + member.Source!.ContainingType.Name + ") " + problem);
                        }
                    }
                    // Adds a member unless it repeats a signature. Where a keyword's short call would be ambiguous with another
                    // overload, the keyword becomes a plain overload plus one taking the callback; if that doesn't settle it,
                    // the later member is reported. Forwarded methods are only checked against keywords: among themselves they
                    // are the model's own overloads. A keyword is also checked against the handwritten overloads, which stay.
                    void Place(Member member) {
                        if (Handwritten(member)) {
                            // The handwritten method that replaced a keyword takes over verbs by its own requirements: a required
                            // callback keeps the verb, an optional one replaces it.
                            if (member.IsKeyword && handwrittenMethods.FirstOrDefault(written => written.Key == member.Key) is Member written) {
                                IMethodSymbol method = (IMethodSymbol)written.Source!;
                                IParameterSymbol? last = method.Parameters.LastOrDefault();
                                bool optionalCallback = member.Bare != null && last != null && (last.IsOptional || last.HasExplicitDefaultValue);
                                replacedKeywords.Add(new Member(written.Name, written.Arity, written.Parameters, written.Required,
                                    optionalCallback ? member.Bare : null, member.Bare, string.Empty, member.Location, member.Source, member.Child));
                            }
                            return;
                        }
                        if (Clash(member) is string clash) {
                            Drop(member, clash);
                            return;
                        }
                        if (placed.FirstOrDefault(other => other.Key == member.Key) is Member same) {
                            Drop(member, same.IsKeyword ? "has the same signature as another keyword" : "has the same signature as a forwarded method");
                            return;
                        }
                        Member? ambiguous = placed.FirstOrDefault(other => (other.IsKeyword || member.IsKeyword) && Ambiguous(other, member))
                            ?? (member.IsKeyword ? handwrittenMethods.FirstOrDefault(other => Ambiguous(other, member)) : null);
                        if (ambiguous == null) {
                            placed.Add(member);
                        } else if (member.Split != null) {
                            foreach (Member part in member.Split) { Place(part); }
                        } else if (ambiguous.Split != null) {
                            placed.Remove(ambiguous);
                            foreach (Member part in ambiguous.Split) { Place(part); }
                            Place(member);
                        } else {
                            Drop(member, "makes a call with only its required arguments ambiguous with another overload");
                        }
                    }

                    foreach ((ISymbol member, AttributeData attribute) in KeywordMembers(model)) {
                        foreach (Member keyword in Keywords(scope, member, attribute)) {
                            Place(keyword);
                        }
                    }

                    foreach (Member verb in Verbs(scope, modelType)) {
                        if (Handwritten(verb)) { continue; }
                        IMethodSymbol method = (IMethodSymbol)verb.Source!;
                        List<IParameterSymbol> parameters = method.Parameters.Skip(1).ToList();
                        // A trailing Action<T> the keyword's own child scope can stand in for: the keyword hands out the child,
                        // and its Model, where the verb handed out a T.
                        ITypeSymbol? lastAction = parameters.Count > 0 && parameters[parameters.Count - 1] is { RefKind: RefKind.None, Type: INamedTypeSymbol { TypeArguments.Length: 1 } action }
                            && action.OriginalDefinition.ToDisplayString() == "System.Action<T>" ? action.TypeArguments[0] : null;
                        string? withoutLast = lastAction == null ? null : Key(verb.Name, verb.Arity, verb.Parameters.Take(verb.Parameters.Count - 1));
                        Member? keyword = placed.Concat(replacedKeywords).FirstOrDefault(k => k.IsKeyword && k.Name == verb.Name && (k.Key == verb.Key || k.Short == verb.Key
                            || withoutLast != null && k.Bare == withoutLast && Derives(k.Child!, lastAction!)));
                        if (keyword != null && keyword.Required > verb.Required) {
                            // The keyword takes the verb's arguments but not its shorter calls, and keeping both would hand the
                            // keyword's own calls to the verb.
                            Drop(verb, "can't stay beside the keyword with the same arguments, which requires some that this method lets callers leave out");
                            continue;
                        }
                        if (keyword != null) {
                            ISymbol source = keyword.Source!;
                            Report(FluentDiagnostics.ScopeReplacesVerb, keyword.Location, keyword.Name, source.ContainingType.Name, source.Name,
                                verb.Name + "(" + string.Join(", ", parameters.Select(parameter => parameter.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat))) + ")", scope.Name);
                            continue;
                        }
                        Place(verb);
                    }
                    List<Member> verbs = placed.Where(member => !member.IsKeyword).ToList();
                    List<Member> keywords = placed.Where(member => member.IsKeyword).ToList();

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
                        .Append("    public sealed partial class ").Append(scope.Name).Append(" {\n");
                    if (!handwrittenConstructor) {
                        text.Append("        /// <summary>Creates a scope over <paramref name=\"model\"/>.</summary>\n")
                            .Append("        /// <param name=\"model\">The model the scope edits.</param>\n")
                            .Append("        internal ").Append(scope.Name).Append('(').Append(modelType).Append(" model) {\n");
                        if (!model.IsValueType) {
                            text.Append("            if (model == null) { throw new global::System.ArgumentNullException(nameof(model)); }\n");
                        }
                        text.Append("            Model = model;\n        }\n\n");
                    }
                    text.Append("        /// <summary>The <see cref=\"").Append(docId).Append("\"/> this scope edits, for plain C# inside a lambda.</summary>\n")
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
                        string key = Key(method.Name, Arity(method), ParameterKeys(method.Parameters.Skip(1), VerbMap(method, model)));
                        int rank = Rank(method);
                        if (!chosen.TryGetValue(key, out var current) || rank < current.Rank) {
                            chosen[key] = (method, syntax, rank, current.Order == 0 ? order : current.Order);
                        }
                    }
                    foreach (KeyValuePair<string, (IMethodSymbol Method, MethodDeclarationSyntax Syntax, int Rank, int Order)> pair in chosen.OrderBy(pair => pair.Value.Order)) {
                        yield return Forwarder(scope, modelType, pair.Value.Method, pair.Value.Syntax);
                    }
                }

                private static Dictionary<ITypeParameterSymbol, string> VerbMap(IMethodSymbol method, INamedTypeSymbol model) =>
                    TypeParameterMap(method, method.TypeParameters.FirstOrDefault(parameter => IsReceiverParameter(method, parameter)), TypeKey(model));

                // Replaces the receiver's type parameter with the model type wherever the forwarded signature uses it.
                private sealed class ReceiverRewriter : CSharpSyntaxRewriter {
                    private readonly string _name;
                    private readonly TypeSyntax _model;

                    internal ReceiverRewriter(string name, string model) {
                        _name = name;
                        _model = SyntaxFactory.ParseTypeName(model);
                    }

                    // A type parameter is never the right-hand side of a qualified name or member access, so Other.TSelf stays.
                    public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node) =>
                        node.Identifier.ValueText == _name && !IsQualified(node) ? _model.WithTriviaFrom(node) : base.VisitIdentifierName(node);

                    private static bool IsQualified(IdentifierNameSyntax node) => node.Parent switch {
                        QualifiedNameSyntax qualified => qualified.Right == node,
                        AliasQualifiedNameSyntax alias => alias.Name == node,
                        MemberAccessExpressionSyntax access => access.Name == node,
                        _ => false
                    };
                }

                private Member Forwarder(Scope scope, string modelType, IMethodSymbol method, MethodDeclarationSyntax syntax) {
                    ITypeParameterSymbol? receiver = method.TypeParameters.FirstOrDefault(parameter => IsReceiverParameter(method, parameter));
                    string name = syntax.Identifier.Text;
                    ReceiverRewriter? rewriter = receiver == null ? null : new ReceiverRewriter(receiver.Name, modelType);
                    string Bound(SyntaxNode node) => rewriter == null ? node.ToString() : rewriter.Visit(node).ToString();
                    List<string> typeParameters = (syntax.TypeParameterList?.Parameters ?? default)
                        .Where(parameter => receiver == null || parameter.Identifier.ValueText != receiver.Name).Select(parameter => parameter.ToString()).ToList();
                    string constraints = string.Concat(syntax.ConstraintClauses
                        .Where(clause => receiver == null || clause.Name.Identifier.ValueText != receiver.Name).Select(clause => " " + Bound(clause)));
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
                        .Append('(').Append(string.Join(", ", parameters.Select(Bound))).Append(')').Append(constraints).Append(" {\n")
                        .Append("            ").Append(method.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Append('.').Append(name).Append(typeArguments)
                        .Append("(this.Model").Append(arguments).Append(");\n")
                        .Append("            return this;\n        }\n");
                    List<IParameterSymbol> symbols = method.Parameters.Skip(1).ToList();
                    return new Member(method.Name, Arity(method), ParameterKeys(symbols, VerbMap(method, scope.Model)), RequiredCount(symbols), null, null,
                        code.ToString(), scope.Location, method, expands: symbols.LastOrDefault()?.IsParams == true);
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

                private static bool HasBuilder(AttributeData attribute) => attribute.NamedArguments.Any(argument => argument.Key == "Builder" && !argument.Value.IsNull);

                // Any type given as Builder, so one of the wrong kind (an array, a pointer) is reported rather than ignored.
                private static ITypeSymbol? BuilderArgument(AttributeData attribute) =>
                    attribute.NamedArguments.FirstOrDefault(argument => argument.Key == "Builder").Value.Value as ITypeSymbol;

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
                    ITypeSymbol? builder = BuilderArgument(attribute);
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
                    yield return new Member(name, 0, new[] { ActionOf(child.Qualified) }, 1, null, Key(name, 0, Array.Empty<string>()),
                        code.ToString(), location, member, childType);
                }

                // Name(args..., Action<ChildScope>? configure = null) for a method that adds a child; a method already taking an
                // Action<TChild> last keeps it instead.
                private IEnumerable<Member> Creator(Scope scope, IMethodSymbol method, string name, Location location) {
                    string typeParameters = method.TypeParameters.Length == 0 ? string.Empty : "<" + string.Join(", ", method.TypeParameters.Select(parameter => Escape(parameter.Name))) + ">";
                    string constraints = _emitter.Constraints(method.TypeParameters);
                    string call = Target(scope, method) + "." + Escape(method.Name) + typeParameters + "(" + string.Join(", ", method.Parameters.Select(parameter =>
                        (parameter.Type.TypeKind != TypeKind.Dynamic ? string.Empty : _emitter.Nullable ? "(object?)" : "(object)") + Escape(parameter.Name))) + ")";
                    List<string> keys = ParameterKeys(method.Parameters, TypeParameterMap(method));
                    int arity = method.Arity;
                    int required = RequiredCount(method.Parameters);
                    IParameterSymbol? last = method.Parameters.LastOrDefault();
                    bool keepsCallback = last != null && last.RefKind == RefKind.None && last.Type is INamedTypeSymbol { TypeArguments.Length: 1 } action
                        && action.OriginalDefinition.ToDisplayString() == "System.Action<T>" && SymbolEqualityComparer.Default.Equals(action.TypeArguments[0], method.ReturnType);
                    if (keepsCallback) {
                        // The kept callback only lets a call leave it out when it has a default.
                        string bare = Key(name, arity, keys.Take(keys.Count - 1));
                        string doc = KeywordDocumentation(method, null, null);
                        string code = doc + Signature(scope, name, typeParameters, ParametersText(method, required: false, keepParams: true), constraints)
                            + "            " + call + ";\n            return this;\n        }\n";
                        yield return new Member(name, arity, keys, required, last!.HasExplicitDefaultValue || last.IsOptional ? bare : null, bare, code, location, method, method.ReturnType);
                        yield break;
                    }
                    Scope? child = ScopeOf(method.ReturnType);
                    if (child == null) {
                        Report(FluentDiagnostics.ScopeChildMissing, location, method.ContainingType.Name, method.Name, method.ReturnType.ToDisplayString());
                        yield break;
                    }
                    List<string> names = method.Parameters.Select(parameter => parameter.Name).Concat(method.TypeParameters.Select(parameter => parameter.Name)).ToList();
                    string configure = Unique("configure", names);
                    string local = Unique("child", names.Concat(new[] { configure }));
                    string childType = method.ReturnType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(_emitter.Format);
                    // Oblivious results too: a factory compiled without nullable annotations may still return null.
                    bool nullable = method.ReturnType.IsReferenceType && method.ReturnType.NullableAnnotation != NullableAnnotation.NotAnnotated;
                    string scopeKey = ActionOf(child.Qualified);
                    string plainKey = Key(name, arity, keys);
                    List<string> withCallbackKeys = keys.Concat(new[] { scopeKey }).ToList();
                    // A factory that may return null leaves the callback out, as every form of the keyword does.
                    string body = "            " + childType + (nullable && _emitter.Nullable ? "?" : string.Empty) + " " + local + " = " + call + ";\n";
                    string invoke = nullable ? "            if (" + local + " != null) { " + configure + "(new " + child.Qualified + "(" + local + ")); }\n"
                        : "            " + configure + "(new " + child.Qualified + "(" + local + "));\n";
                    // The plain overload and the one requiring the callback; a params array must come last, so a params method
                    // always gets these two.
                    Member plain = new Member(name, arity, keys, required, null, plainKey,
                        KeywordDocumentation(method, null, null) + Signature(scope, name, typeParameters, ParametersText(method, required: false, keepParams: true), constraints)
                            + "            " + call + ";\n            return this;\n        }\n", location, method, method.ReturnType, expands: last != null && last.IsParams);
                    Member withCallback = new Member(name, arity, withCallbackKeys, withCallbackKeys.Count, null, plainKey,
                        KeywordDocumentation(method, configure, "Configures the new item through its scope.")
                            + Signature(scope, name, typeParameters, (method.Parameters.Length == 0 ? string.Empty : ParametersText(method, required: true, keepParams: false) + ", ")
                                + ActionOf(child.Qualified) + " " + configure, constraints)
                            + NullCheck(configure) + body + invoke + "            return this;\n        }\n", location, method, method.ReturnType);
                    if (last != null && last.IsParams) {
                        yield return plain;
                        yield return withCallback;
                        yield break;
                    }
                    string optionalCallback = ActionOf(child.Qualified) + (_emitter.Nullable ? "?" : string.Empty) + " " + configure + " = null";
                    string text = ParametersText(method, required: false, keepParams: true);
                    yield return new Member(name, arity, withCallbackKeys, required, plainKey, plainKey,
                        KeywordDocumentation(method, configure, "Configures the new item through its scope.")
                            + Signature(scope, name, typeParameters, (text.Length == 0 ? string.Empty : text + ", ") + optionalCallback, constraints)
                            + body
                            + "            if (" + configure + " != null" + (nullable ? " && " + local + " != null" : string.Empty) + ") { " + configure + "(new " + child.Qualified + "(" + local + ")); }\n"
                            + "            return this;\n        }\n", location, method, method.ReturnType) { Split = new[] { plain, withCallback } };
                }

                // Name(Action<Builder> compose): composes a new builder and has it build the child from the scope's model.
                private IEnumerable<Member> BuilderKeyword(Scope scope, IMethodSymbol method, ITypeSymbol type, string name, Location location) {
                    string? problem = null;
                    IMethodSymbol? build = null;
                    INamedTypeSymbol? builder = type as INamedTypeSymbol;
                    IMethodSymbol? constructor = builder?.InstanceConstructors.FirstOrDefault(candidate => candidate.Parameters.Length == 0
                        && candidate.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal
                        && _compilation.IsSymbolAccessibleWithin(candidate, _compilation.Assembly));
                    if (builder == null || builder.TypeKind != TypeKind.Class || builder.IsAbstract || builder.IsStatic || builder.IsGenericType || !IsPublic(builder)) {
                        problem = "a public, non-abstract, non-generic class";
                    } else if (constructor == null) {
                        problem = "a parameterless constructor this assembly can call";
                    } else if (BaseTypes(builder).SelectMany(candidate => candidate.GetMembers()).Any(member => member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
                        && !constructor.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute")) {
                        problem = "no required members, or a parameterless constructor marked [SetsRequiredMembers]";
                    } else {
                        // The Build closest to the model, called with its own parameter type so no other overload takes the call.
                        List<ITypeSymbol> order = BaseTypes(scope.Model).Cast<ITypeSymbol>().Concat(scope.Model.AllInterfaces).ToList();
                        build = BaseTypes(builder).SelectMany(candidate => candidate.GetMembers("Build")).OfType<IMethodSymbol>().Where(candidate => !candidate.IsStatic && !candidate.IsGenericMethod
                            && candidate.Parameters.Length == 1 && candidate.Parameters[0].RefKind == RefKind.None && Derives(scope.Model, candidate.Parameters[0].Type)
                            && SymbolEqualityComparer.Default.Equals(candidate.ReturnType, method.ReturnType)
                            && candidate.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal or Accessibility.Public
                            && _compilation.IsSymbolAccessibleWithin(candidate, _compilation.Assembly))
                            .OrderBy(candidate => order.FindIndex(target => SymbolEqualityComparer.Default.Equals(target, candidate.Parameters[0].Type)) is int index && index >= 0 ? index : int.MaxValue)
                            .FirstOrDefault();
                        if (build == null) {
                            problem = "an internal instance method 'Build(" + scope.Model.Name + ")' returning '" + method.ReturnType.ToDisplayString() + "'";
                        }
                    }
                    if (problem != null) {
                        Report(FluentDiagnostics.ScopeBuilderInvalid, location, type.ToDisplayString(), method.ContainingType.Name, method.Name, problem);
                        yield break;
                    }
                    string builderType = builder!.ToDisplayString(_emitter.Format);
                    string parentType = build!.Parameters[0].Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(_emitter.Format);
                    StringBuilder code = new StringBuilder();
                    code.Append("        /// <summary>").Append(DocText(method, "summary", null) ?? "Adds " + new XText(method.ReturnType.Name) + " composed with a builder.").Append("</summary>\n")
                        .Append("        /// <param name=\"compose\">Composes the builder, which then builds the item.</param>\n")
                        .Append("        /// <returns>The same scope.</returns>\n")
                        .Append("        public ").Append(scope.Name).Append(' ').Append(Escape(name)).Append('(').Append(ActionOf(builderType)).Append(" compose) {\n")
                        .Append(NullCheck("compose"))
                        .Append("            ").Append(builderType).Append(" builder = new ").Append(builderType).Append("();\n")
                        .Append("            compose(builder);\n")
                        .Append("            ").Append(SymbolEqualityComparer.Default.Equals(build!.ContainingType, builder) ? "builder" : "((" + build!.ContainingType.ToDisplayString(_emitter.Format) + ")builder)").Append(".Build((").Append(parentType).Append(")this.Model);\n")
                        .Append("            return this;\n        }\n");
                    INamedTypeSymbol action = _compilation.GetTypeByMetadataName("System.Action`1")!.Construct(builder);
                    yield return new Member(name, 0, new[] { TypeKey(action) }, 1, null, Key(name, 0, Array.Empty<string>()), code.ToString(), location, method, method.ReturnType);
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
