using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static PowerForge.Generators.Fluent.FluentModel;

namespace PowerForge.Generators.Fluent {
    // [FluentMutator]: fluent methods that write through an instance method (a handle mutator, a setter that is not public,
    // or several values at once) instead of a property setter.
    public sealed partial class FluentGenerator {
        private sealed partial class Emitter {
            private readonly Dictionary<INamedTypeSymbol, List<(IMethodSymbol Method, string Name)>> _mutators = new Dictionary<INamedTypeSymbol, List<(IMethodSymbol, string)>>(SymbolEqualityComparer.Default);
            private readonly HashSet<IMethodSymbol> _reportedMutators = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            private readonly Dictionary<INamedTypeSymbol, Dictionary<string, (IMethodSymbol Method, IPropertySymbol? InlineProperty)>> _emittedMutators =
                new Dictionary<INamedTypeSymbol, Dictionary<string, (IMethodSymbol, IPropertySymbol?)>>(SymbolEqualityComparer.Default);

            private bool MutatorGenerated(INamedTypeSymbol owner, string signature, IMethodSymbol method, IPropertySymbol? inlineProperty = null) {
                if (!SymbolEqualityComparer.Default.Equals(owner.ContainingAssembly, _compilation.Assembly)) {
                    // A method in an older reference can share a signature with an inherited inline mutator.
                    // Only that property's declaring owner supplies the convention lookup used by older output.
                    return (inlineProperty == null || SymbolEqualityComparer.Default.Equals(owner.OriginalDefinition, inlineProperty.ContainingType.OriginalDefinition))
                        && ConventionGenerated(owner, signature);
                }
                return _emittedMutators.TryGetValue(owner.OriginalDefinition, out var emitted)
                    && emitted.TryGetValue(signature, out var mutator)
                    && SymbolEqualityComparer.Default.Equals(mutator.Method.OriginalDefinition, method.OriginalDefinition)
                    && SymbolEqualityComparer.Default.Equals(mutator.InlineProperty?.OriginalDefinition, inlineProperty?.OriginalDefinition);
            }

            private bool GeneratedInlineMutators(INamedTypeSymbol owner, IPropertySymbol property) =>
                _emittedMutators.TryGetValue(owner.OriginalDefinition, out var emitted) && emitted.Values.Any(mutator =>
                    SymbolEqualityComparer.Default.Equals(mutator.InlineProperty?.OriginalDefinition, property.OriginalDefinition));

            // The [FluentMutator] methods of a type, declared or inherited (the most derived override of each), with their
            // fluent names. A method with the wrong shape is reported once, where it is declared, and left out; a method of a
            // referenced library this assembly cannot call is left out silently.
            internal List<(IMethodSymbol Method, string Name)> Mutators(INamedTypeSymbol type) {
                type = (INamedTypeSymbol)type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
                if (_mutators.TryGetValue(type, out List<(IMethodSymbol, string)>? cached)) {
                    return cached;
                }
                List<(IMethodSymbol, string)> result = new List<(IMethodSymbol, string)>();
                HashSet<IMethodSymbol> overridden = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
                foreach (IMethodSymbol method in BaseTypes(type).SelectMany(t => t.GetMembers()).OfType<IMethodSymbol>()) {
                    if (overridden.Contains(method.OriginalDefinition)) { continue; }
                    for (IMethodSymbol? origin = method.OverriddenMethod; origin != null; origin = origin.OverriddenMethod) {
                        overridden.Add(origin.OriginalDefinition);
                    }
                    // The attribute may sit on the method or on the base declaration it overrides.
                    AttributeData? attribute = null;
                    for (IMethodSymbol? declared = method; declared != null && attribute == null; declared = declared.OverriddenMethod) {
                        attribute = Attribute(declared, FluentAttributes.Mutator);
                    }
                    if (attribute == null) { continue; }
                    bool local = SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, _compilation.Assembly);
                    if (!local && !_compilation.IsSymbolAccessibleWithin(method, _compilation.Assembly)) { continue; }
                    string name = NamedArgument(attribute) ?? StripSet(method.Name);
                    string? problem = MutatorProblem(method, name);
                    if (problem != null) {
                        if (local && _reportedMutators.Add(method.OriginalDefinition)) {
                            Location location = attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? method.Locations.FirstOrDefault() ?? Location.None;
                            _output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.InvalidMutator, location, method.ContainingType.Name, method.Name, problem));
                        }
                        continue;
                    }
                    result.Add((method, name));
                }
                _mutators[type] = result;
                return result;
            }

            private static string StripSet(string name) =>
                name.Length > 3 && name.StartsWith("Set", StringComparison.Ordinal) && char.IsUpper(name[3]) ? name.Substring(3) : name;

            private static string? MutatorProblem(IMethodSymbol method, string name) {
                if (method.MethodKind != MethodKind.Ordinary || method.IsStatic) {
                    return "it must be an ordinary instance method";
                }
                if (method.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal)) {
                    return "it must be public or internal";
                }
                if (method.Parameters.Any(p => p.RefKind != RefKind.None)) {
                    return "its parameters must be passed by value (no ref, out or in)";
                }
                if (!SyntaxFacts.IsValidIdentifier(name)) {
                    return "'" + name + "' is not a valid C# method name";
                }
                // The generated method repeats the type parameters and their constraints, and callers write the call without type
                // arguments (the receiver's own type parameter comes first), so each must be inferred from a value parameter.
                foreach (ITypeParameterSymbol typeParameter in method.TypeParameters) {
                    if (!method.Parameters.Any(parameter => Mentions(parameter.Type, typeParameter))) {
                        return "type parameter '" + typeParameter.Name + "' isn't used by any parameter, so a call can't infer it; take a value of that type";
                    }
                    if (typeParameter.ConstraintTypes.FirstOrDefault(constraint => !IsPublicType(constraint)) is ITypeSymbol hidden) {
                        return "type parameter '" + typeParameter.Name + "' is constrained to '" + hidden.ToDisplayString() + "', which the public fluent method can't expose; make that type public";
                    }
                }
                foreach (IParameterSymbol parameter in method.Parameters) {
                    if (parameter.Type is IPointerTypeSymbol or IFunctionPointerTypeSymbol) {
                        return "'" + parameter.Name + "' is a pointer, which needs an unsafe context the generated method doesn't have";
                    }
                    if (!IsPublicType(parameter.Type)) {
                        return "'" + parameter.Name + "' is a '" + parameter.Type.ToDisplayString() + "', which the public fluent method can't expose; make that type public";
                    }
                    if (parameter.HasExplicitDefaultValue && DefaultLiteral(parameter) == null) {
                        return "the default value of '" + parameter.Name + "' cannot be repeated in generated code";
                    }
                    // An omitted [Optional] COM interface parameter binds a wrapper object the generated method can't repeat.
                    if (BareOptional(parameter) && parameter.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Runtime.InteropServices.MarshalAsAttribute"
                        && a.ConstructorArguments.Length == 1 && Convert.ToInt32(a.ConstructorArguments[0].Value, CultureInfo.InvariantCulture) is 25 or 26 or 28)) {
                        return "'" + parameter.Name + "' is an [Optional] COM interface parameter, whose omitted value can't be repeated in generated code";
                    }
                }
                return null;
            }

            internal static bool Mentions(ITypeSymbol type, ITypeParameterSymbol parameter) => type switch {
                ITypeParameterSymbol candidate => SymbolEqualityComparer.Default.Equals(candidate, parameter),
                IArrayTypeSymbol array => Mentions(array.ElementType, parameter),
                // Outer<T>.Inner names T through its containing type.
                INamedTypeSymbol named => named.TypeArguments.Any(argument => Mentions(argument, parameter))
                    || named.ContainingType != null && Mentions(named.ContainingType, parameter),
                _ => false
            };

            // Whether a type can appear in a public signature: public all the way out, with public type arguments.
            private static bool IsPublicType(ITypeSymbol type) {
                switch (type) {
                    case ITypeParameterSymbol:
                        return true;
                    case IArrayTypeSymbol array:
                        return IsPublicType(array.ElementType);
                    case INamedTypeSymbol named:
                        // Outer<Hidden, T>.Inner exposes Hidden through its containing type's arguments.
                        for (INamedTypeSymbol? current = named; current != null; current = current.ContainingType) {
                            if (current.DeclaredAccessibility != Accessibility.Public || !current.TypeArguments.All(IsPublicType)) { return false; }
                        }
                        return true;
                    default:
                        return true;
                }
            }

            // [Optional] without a default value: an omitted argument is Type.Missing for object and default otherwise, which only
            // the same attribute on the generated parameter reproduces.
            private static bool BareOptional(IParameterSymbol parameter) => parameter.IsOptional && !parameter.HasExplicitDefaultValue && !parameter.IsParams;

            // A parameter's default as C#: null, default, an enum member or a literal of the parameter's type.
            internal static string? DefaultLiteral(IParameterSymbol parameter) {
                if (!parameter.HasExplicitDefaultValue) {
                    return null;
                }
                object? value = parameter.ExplicitDefaultValue;
                ITypeSymbol type = parameter.Type;
                if (value == null) {
                    return type.IsReferenceType || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ? "null" : "default";
                }
                ITypeSymbol underlying = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;
                if (underlying is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType) {
                    string qualified = enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    IFieldSymbol? member = enumType.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(f => f.HasConstantValue && Equals(f.ConstantValue, value));
                    string? number = Builder.LiteralOf(value);
                    return member != null ? qualified + "." + Escape(member.Name) : number == null ? null : "((" + qualified + ")(" + number + "))";
                }
                return value is decimal amount ? amount.ToString(CultureInfo.InvariantCulture) + "M" : Builder.LiteralOf(value);
            }

            // A parameter as generated code repeats it: its default (true for a switch, none when required), [Optional] without a
            // default, caller-info attributes and params, with the leading ", ".
            internal string ParameterText(IParameterSymbol parameter, bool switchLike, bool required, bool splitParams) {
                string? fallback = required ? null : switchLike ? "true" : DefaultLiteral(parameter);
                // string label = null! keeps its non-nullable type, so the call to the method doesn't warn.
                if (fallback is "null" or "default" && Nullable && parameter.Type.IsReferenceType && parameter.Type.NullableAnnotation == NullableAnnotation.NotAnnotated) {
                    fallback = "null!";
                }
                string optional = (!required && BareOptional(parameter) ? "[global::System.Runtime.InteropServices.Optional] " : string.Empty)
                    + (required ? string.Empty : CallerInfo(parameter));
                return ", " + optional + (parameter.IsParams && !splitParams ? "params " : string.Empty)
                    + ParameterType(parameter, fallback) + " " + Escape(parameter.Name)
                    + (fallback == null || parameter.IsParams ? string.Empty : " = " + fallback);
            }

            // [CallerMemberName] and the other caller-info attributes, so the compiler fills them in for the wrapper's caller as it
            // would for a direct call.
            private static string CallerInfo(IParameterSymbol parameter) => string.Concat(parameter.GetAttributes()
                .Where(a => a.AttributeClass is { ContainingNamespace: { } ns } type && ns.ToDisplayString() == "System.Runtime.CompilerServices"
                    && type.Name is "CallerMemberNameAttribute" or "CallerFilePathAttribute" or "CallerLineNumberAttribute" or "CallerArgumentExpressionAttribute")
                .Select(a => "[" + a.AttributeClass!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                    + (a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is string target ? "(" + Builder.LiteralOf(target) + ")" : string.Empty) + "] "));

            // A reference type defaulting to null is annotated nullable where the generated file enables nullable context, so
            // a project with nullable warnings off (or a method declared with a plain `string s = null`) still compiles cleanly.
            private string ParameterType(IParameterSymbol parameter, string? fallback) {
                ITypeSymbol type = parameter.Type;
                bool nullDefault = fallback == "null" || fallback == "default" && (type.IsReferenceType || type is ITypeParameterSymbol { HasReferenceTypeConstraint: true });
                if (Nullable && nullDefault && type.IsReferenceType) {
                    type = type.WithNullableAnnotation(NullableAnnotation.Annotated);
                }
                return type.ToDisplayString(Format);
            }

            // The where clauses as declared: a sealed generic model's own, repeated on its methods, or a generic method's.
            internal string Constraints(IEnumerable<ITypeParameterSymbol> typeParameters) {
                System.Text.StringBuilder text = new System.Text.StringBuilder();
                foreach (ITypeParameterSymbol parameter in typeParameters) {
                    List<string> parts = new List<string>();
                    if (parameter.HasReferenceTypeConstraint) { parts.Add(Nullable && parameter.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated ? "class?" : "class"); }
                    if (parameter.HasUnmanagedTypeConstraint) { parts.Add("unmanaged"); } else if (parameter.HasValueTypeConstraint) { parts.Add("struct"); }
                    if (parameter.HasNotNullConstraint) { parts.Add("notnull"); }
                    parts.AddRange(parameter.ConstraintTypes.Select(constraint => constraint.ToDisplayString(Format)));
                    if (parameter.HasConstructorConstraint) { parts.Add("new()"); }
                    if (parts.Count > 0) { text.Append(" where ").Append(Escape(parameter.Name)).Append(" : ").Append(string.Join(", ", parts)); }
                }
                return text.ToString();
            }

            private sealed partial class Builder {
                // Value-parameter signatures [FluentMutator] methods generated; a property method with the same one gives way.
                private readonly HashSet<string> _mutated = new HashSet<string>(StringComparer.Ordinal);
                // name(first) for each mutator whose other parameters are optional, with the full signatures that answer it.
                private readonly Dictionary<string, HashSet<string>> _shortCalls = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                // The same for a generic mutator whose first parameter is its only type parameter: name(T) answers name(int) too.
                private readonly List<(string Name, ITypeParameterSymbol Parameter, string Signature)> _genericShortCalls =
                    new List<(string, ITypeParameterSymbol, string)>();
                internal Dictionary<string, (IMethodSymbol Method, IPropertySymbol? InlineProperty)> EmittedMutators { get; } =
                    new Dictionary<string, (IMethodSymbol, IPropertySymbol?)>(StringComparer.Ordinal);

                internal static string? LiteralOf(object? value) => Literal(value);

                private void AppendMutators() {
                    foreach ((IMethodSymbol method, string name) in _emitter.Mutators(_type)) {
                        if (CoveredByBase(method, name, out IMethodSymbol emitted, out INamedTypeSymbol? owner)) {
                            // The base's method is the write path here too, so this type's own setter must not take it. Its call
                            // shapes are those of the base declaration it generated, not of an override that adds defaults. The
                            // one-argument call only when the base's method is in this namespace: a caller importing just this
                            // type's namespace would otherwise lose name(value).
                            MarkMutated(name, emitted, shortCall: owner != null && SameNamespace(owner));
                            AppendInheritedMutatorDefault(method, name);
                            continue;
                        }
                        AppendMutator(method, name);
                    }
                }

                // The method, or a base declaration it overrides, is a mutator of a generated base that can be derived from, under
                // the same name: the base's generic method covers this type too, and its call still dispatches to the override. An
                // override that asks for another name gets its own method.
                // Any generated base counts, not only the declaring type: an unmarked abstract Model declaring SetDepth is covered for
                // Button by the Depth method its marked base Control generated.
                // A sealed type reusing an abstract base's method only because both share a namespace keeps its own method when
                // the override declares other defaults, so name(width) still passes the override's unit and not the base's.
                private bool CoveredByBase(IMethodSymbol method, string name, out IMethodSymbol emitted) => CoveredByBase(method, name, out emitted, out _);

                private bool CoveredByBase(IMethodSymbol method, string name, out IMethodSymbol emitted, out INamedTypeSymbol? emittedBy) {
                    HashSet<IMethodSymbol> chain = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
                    for (IMethodSymbol? declared = method; declared != null; declared = declared.OverriddenMethod) {
                        chain.Add(declared.OriginalDefinition);
                    }
                    foreach (INamedTypeSymbol owner in BaseTypes(_type).Skip(1)) {
                        if (!IsGeneratingMutatorBase(owner) || !CanInheritMutatorFrom(owner)) { continue; }
                        foreach ((IMethodSymbol candidate, string candidateName) in _emitter.Mutators(owner)) {
                            if (candidateName == name && chain.Contains(candidate.OriginalDefinition)
                                && _emitter.MutatorGenerated(owner, SignatureKey(name, candidate.Parameters.Select(p => p.Type)), candidate)
                                && (!ReusedOnlyInNamespace(owner) || SameDefaults(method, candidate))) {
                                emitted = candidate;
                                emittedBy = owner;
                                return true;
                            }
                        }
                    }
                    emitted = method;
                    emittedBy = null;
                    return false;
                }

                private static bool SameDefaults(IMethodSymbol method, IMethodSymbol other) =>
                    method.Parameters.Length == other.Parameters.Length && method.Parameters.Zip(other.Parameters, (a, b) =>
                        a.IsOptional == b.IsOptional && a.HasExplicitDefaultValue == b.HasExplicitDefaultValue
                        && (!a.HasExplicitDefaultValue || Equals(a.ExplicitDefaultValue, b.ExplicitDefaultValue))
                        && CallerInfo(a) == CallerInfo(b)).All(same => same);

                // A sealed type can expose its own non-generic overload when the inherited generic method is elsewhere.
                private bool CanInheritMutatorFrom(INamedTypeSymbol owner) =>
                    !_type.IsSealed || SymbolEqualityComparer.Default.Equals(owner.ContainingNamespace, _type.ContainingNamespace);

                private bool IsGeneratingMutatorBase(INamedTypeSymbol owner) =>
                    !owner.IsSealed && owner.TypeKind == TypeKind.Class
                    && (_types.Contains(owner.OriginalDefinition, SymbolEqualityComparer.Default) || _emitter.GeneratedSignatures(owner.OriginalDefinition) != null)
                    && (!ReusedOnlyInNamespace(owner) || SameNamespace(owner));

                private void AppendInheritedMutatorDefault(IMethodSymbol method, string name) {
                    ITypeSymbol[] parameters = method.Parameters.Select(p => p.Type).ToArray();
                    if (InheritedConditionalDefault(SignatureKey(name, parameters), method) is IMethodSymbol original
                        && CanAddInheritedDefault(name, parameters)) {
                        AppendMutator(original, name, inheritedDefault: true);
                    }
                }

                private void AppendMutator(IMethodSymbol method, string name, bool inheritedDefault = false) {
                    Location? location = _via?.Locations.FirstOrDefault() ?? method.Locations.FirstOrDefault();
                    string member = _via == null ? method.Name : _via.Name + "." + method.Name;
                    // A sealed generic type's methods declare its type parameters, which a value parameter can't share a name with.
                    if (_type.IsSealed && method.Parameters.FirstOrDefault(p => _type.TypeParameters.Any(t => t.Name == p.Name)) is IParameterSymbol clash) {
                        if (_emitter._reportedMutators.Add(method.OriginalDefinition)) {
                            _emitter._output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.InvalidMutator, location ?? Location.None, method.ContainingType.Name, method.Name,
                                "'" + clash.Name + "' is also a type parameter of '" + _type.Name + "', which the generated method declares; rename the parameter"));
                        }
                        return;
                    }
                    if (method.TypeParameters.FirstOrDefault(t => _type.IsSealed && _type.TypeParameters.Any(own => own.Name == t.Name)) is ITypeParameterSymbol shadow) {
                        if (_emitter._reportedMutators.Add(method.OriginalDefinition)) {
                            _emitter._output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.InvalidMutator, location ?? Location.None, method.ContainingType.Name, method.Name,
                                "type parameter '" + shadow.Name + "' is also a type parameter of '" + _type.Name + "', which the generated method declares; rename it"));
                        }
                        return;
                    }
                    if (name == _fluentClass) {
                        if (_emitter._reportedMutators.Add(method.OriginalDefinition)) {
                            _emitter._output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.InvalidMutator, location ?? Location.None, method.ContainingType.Name, method.Name,
                                "'" + name + "' is the name of the generated class, which a method in it can't have; choose another name"));
                        }
                        return;
                    }
                    ITypeSymbol[] parameterTypes = method.Parameters.Select(p => p.Type).ToArray();
                    if (!Claim(location, member, name, inheritedDefault, parameterTypes)) { return; }
                    string signature = SignatureKey(name, parameterTypes);
                    // A single bool without a default reads as a switch: Resolved() sets it. Not when an existing method already
                    // answers Resolved(): an instance method or an exact Resolved() takes that call first. An extension answering it
                    // through defaults would make it ambiguous, so the first parameter is then required too.
                    DefaultConflict conflict = inheritedDefault ? DefaultConflict.None : DefaultsConflict(name);
                    bool ambiguous = conflict == DefaultConflict.Receiver;
                    bool argless = !ambiguous && !Taken(name);
                    // Value(true) among Value(string) and Value(long) sets a value, so a bare Value() would read as setting it to true.
                    // Beside an enum overload such as Underline(style) the bool is still an on/off switch, and Underline() stays.
                    // Enabled(bool enabled, string reason = null) is a switch too when it is the only Enabled: it replaces the
                    // property's Enabled(), so the bool defaults to true.
                    bool boolSwitch = method.Parameters.Length > 0 && IsBool(method.Parameters[0].Type) && !method.Parameters[0].IsOptional
                        && method.Parameters.Skip(1).All(p => p.IsOptional || p.IsParams)
                        && !_emitter.Mutators(_type).Any(m => m.Name == name && !SymbolEqualityComparer.Default.Equals(m.Method, method)
                            && (method.Parameters.Length > 1 || m.Method.Parameters.Any(p => !IsBool(p.Type) && !IsEnum(p.Type))));
                    // A generic method can't infer its type arguments from name(), so it never answers it.
                    bool hasShortForm = !method.IsGenericMethod && method.Parameters.Length > 0 && (boolSwitch || method.Parameters.All(p => p.IsOptional || p.IsParams));
                    bool switchLike = argless && boolSwitch;
                    bool shortForm = argless && hasShortForm;
                    if (shortForm && !_generated.Add(name + "()")) {
                        _emitter._output.ReportDiagnostic(Diagnostic.Create(FluentDiagnostics.Duplicate, location ?? Location.None, name, _type.Name, member));
                        return;
                    }
                    bool declaringDefault = shortForm && conflict == DefaultConflict.Subtype;
                    bool requireValue = ambiguous || declaringDefault;
                    System.Text.StringBuilder doc = new System.Text.StringBuilder();
                    string summary = DocText(method, "summary", null) ?? "Sets " + new XText(name) + ".";
                    doc.Append("        /// <summary>").Append(summary).Append("</summary>\n")
                        .Append("        /// <param name=\"").Append(_receiver.TrimStart('@')).Append("\">The instance.</param>\n");
                    // A params array that must not answer name() is an array here, plus an overload taking at least one item below.
                    bool splitParams = requireValue && method.Parameters.Length == 1 && method.Parameters[0].IsParams;
                    foreach (IParameterSymbol parameter in method.Parameters) {
                        string text = DocText(method, "param", parameter.Name) ?? "The value.";
                        doc.Append("        /// <param name=\"").Append(parameter.Name).Append("\">").Append(text).Append(switchLike && parameter.Ordinal == 0 ? " True when omitted." : string.Empty).Append("</param>\n");
                    }
                    // Once one type parameter has a tag, documentation builds want all of them, the receiver's first.
                    if (method.IsGenericMethod && _generic.Length > 0) {
                        foreach (string receiverParameter in _generic.Substring(1, _generic.Length - 2).Split(new[] { ", " }, StringSplitOptions.None)) {
                            doc.Append("        /// <typeparam name=\"").Append(receiverParameter).Append("\">")
                                .Append(_type.IsSealed ? DocText(_type, "typeparam", receiverParameter) ?? "A type argument of the instance." : "The type of the instance.").Append("</typeparam>\n");
                        }
                    }
                    foreach (ITypeParameterSymbol typeParameter in method.TypeParameters) {
                        doc.Append("        /// <typeparam name=\"").Append(typeParameter.Name).Append("\">")
                            .Append(DocText(method, "typeparam", typeParameter.Name) ?? "The type of the value.").Append("</typeparam>\n");
                    }
                    doc.Append("        /// <returns>The same instance.</returns>\n");
                    string target = _via == null ? _receiver : InlineTarget(_via);
                    // Through the declaring type, so a method of the same name a derived type declares with new can't take the call.
                    ITypeSymbol receiverType = _via == null ? _type : _via.Type;
                    if (!SymbolEqualityComparer.Default.Equals(method.ContainingType.OriginalDefinition, receiverType.OriginalDefinition)) {
                        target = "((" + method.ContainingType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(TypeFormat) + ")" + target + ")";
                    }
                    // A dynamic argument would bind at run time, possibly to another overload; as object it binds to this method.
                    string arguments = string.Join(", ", method.Parameters.Select(p => (p.Type.TypeKind != TypeKind.Dynamic ? string.Empty
                        : _emitter.Nullable && p.Type.NullableAnnotation != NullableAnnotation.NotAnnotated ? "(object?)" : "(object)") + Escape(p.Name)));
                    // The type arguments are passed on explicitly, so the call binds to this method and not to an overload they'd also fit.
                    string typeArguments = TypeParameterList(method);
                    string constraints = Constraints(method.TypeParameters);
                    string call = target + "." + Escape(method.Name) + typeArguments;
                    string statements = "            " + call + "(" + arguments + ");\n";
                    string documentation = doc.ToString();
                    AppendMethod(documentation, name, string.Concat(method.Parameters.Select(p =>
                        MutatorParameter(p, switchLike && p.Ordinal == 0, requireValue && p.Ordinal == 0, splitParams))), statements, declaringReceiver: inheritedDefault,
                        typeParameters: typeArguments, constraints: constraints);
                    if (inheritedDefault) { return; }
                    if (declaringDefault) {
                        AppendMethod(documentation, name, string.Concat(method.Parameters.Select(p =>
                            MutatorParameter(p, switchLike && p.Ordinal == 0, required: false, splitParams: false))), statements, declaringReceiver: true,
                            typeParameters: typeArguments, constraints: constraints);
                    }
                    if (!_type.IsSealed && conflict != DefaultConflict.None && hasShortForm) { ConditionalDefaults.Add(signature, (method, _via)); }
                    EmittedMutators.Add(signature, (method, _via));
                    MarkMutated(name, method);
                    if (splitParams && method.Parameters[0].Type is IArrayTypeSymbol array && Claim(location, member, name, array.ElementType, array)) {
                        string element = array.ElementType.ToDisplayString(TypeFormat);
                        // The array type as Roslyn writes it: element + "[]" would turn int[][,] into int[,][].
                        string arrayType = array.ToDisplayString(TypeFormat);
                        // new int[n][] for jagged items: the length goes before the element type's own ranks.
                        string ranks = string.Empty;
                        ITypeSymbol innermost = array.ElementType;
                        while (innermost is IArrayTypeSymbol nested) {
                            ranks += "[" + new string(',', nested.Rank - 1) + "]";
                            innermost = nested.ElementType;
                        }
                        string items = "            " + arrayType + " value = new " + innermost.ToDisplayString(TypeFormat) + "[(items == null ? 0 : items.Length) + 1]" + ranks + ";\n"
                            + "            value[0] = item;\n"
                            + "            if (items != null) { global::System.Array.Copy(items, 0, value, 1, items.Length); }\n";
                        string itemsDoc = "        /// <summary>" + summary + "</summary>\n"
                            + "        /// <param name=\"" + _receiver.TrimStart('@') + "\">The instance.</param>\n"
                            + "        /// <param name=\"item\">The first item.</param>\n"
                            + "        /// <param name=\"items\">The other items.</param>\n"
                            + "        /// <returns>The same instance.</returns>\n";
                        AppendMethod(itemsDoc, name, ", " + element + " item, params " + arrayType + " items",
                            items + "            " + call + "(value);\n", typeParameters: typeArguments, constraints: constraints);
                    } else if (splitParams && CollectionElement(method.Parameters[0].Type) is ITypeSymbol item
                        && Claim(location, member, name, item, Compilation.CreateArrayTypeSymbol(item))) {
                        // A params collection (List<T>, IEnumerable<T>, a span) gets the same at-least-one-item overload, built with
                        // a collection expression, which any params collection type accepts.
                        string element = item.ToDisplayString(TypeFormat);
                        string itemsDoc = "        /// <summary>" + summary + "</summary>\n"
                            + "        /// <param name=\"" + _receiver.TrimStart('@') + "\">The instance.</param>\n"
                            + "        /// <param name=\"item\">The first item.</param>\n"
                            + "        /// <param name=\"items\">The other items.</param>\n"
                            + "        /// <returns>The same instance.</returns>\n";
                        AppendMethod(itemsDoc, name, ", " + element + " item, params " + element + "[] items",
                            // Typed first, so overload resolution picks the marked method, not another overload the expression converts to.
                            "            " + method.Parameters[0].Type.ToDisplayString(TypeFormat) + " value = [item, .. (items ?? global::System.Array.Empty<" + element + ">())];\n"
                            + "            " + call + "(value);\n", typeParameters: typeArguments, constraints: constraints);
                    }
                }

                private static string TypeParameterList(IMethodSymbol method) =>
                    method.TypeParameters.Length == 0 ? string.Empty : "<" + string.Join(", ", method.TypeParameters.Select(t => Escape(t.Name))) + ">";

                private string MutatorParameter(IParameterSymbol parameter, bool switchLike, bool required, bool splitParams) =>
                    _emitter.ParameterText(parameter, switchLike, required, splitParams);


                // The item type of a params collection: the type argument of a span, or of the IEnumerable<T> it implements.
                private static ITypeSymbol? CollectionElement(ITypeSymbol type) {
                    if (type is INamedTypeSymbol { TypeArguments.Length: 1 } span && span.ContainingNamespace?.ToDisplayString() == "System"
                        && span.Name is "Span" or "ReadOnlySpan") {
                        return span.TypeArguments[0];
                    }
                    return new[] { type }.Concat(type.AllInterfaces).OfType<INamedTypeSymbol>()
                        .FirstOrDefault(t => t.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)?.TypeArguments[0];
                }

                // Records the call shapes a mutator answers: name(all its parameters) and, when every parameter after the first is
                // optional, name(first). A property method name(first) would take that one-argument call from the mutator, since
                // overload resolution prefers a method without omitted defaults, and skip what the mutator does to the others.
                // A generic mutator answers name(first) only when that argument alone gives all its type arguments; one whose first
                // parameter is its type parameter answers it for every type the parameter accepts.
                private void MarkMutated(string name, IMethodSymbol method, bool shortCall = true) {
                    string signature = SignatureKey(name, method.Parameters.Select(p => p.Type));
                    _mutated.Add(signature);
                    if (!shortCall || method.Parameters.Length < 2 || !method.Parameters.Skip(1).All(p => p.IsOptional || p.IsParams)) { return; }
                    if (method.TypeParameters.Length == 1 && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, method.TypeParameters[0])) {
                        _genericShortCalls.Add((name, method.TypeParameters[0], signature));
                    } else if (method.TypeParameters.All(t => Mentions(method.Parameters[0].Type, t))) {
                        string shortSignature = SignatureKey(name, new[] { method.Parameters[0].Type });
                        if (!_shortCalls.TryGetValue(shortSignature, out HashSet<string>? answering)) {
                            _shortCalls.Add(shortSignature, answering = new HashSet<string>(StringComparer.Ordinal));
                        }
                        answering.Add(signature);
                    }
                }

                private static bool Mentions(ITypeSymbol type, ITypeParameterSymbol parameter) => type switch {
                    ITypeParameterSymbol own => SymbolEqualityComparer.Default.Equals(own, parameter),
                    IArrayTypeSymbol array => Mentions(array.ElementType, parameter),
                    INamedTypeSymbol named => named.TypeArguments.Any(argument => Mentions(argument, parameter)),
                    _ => false
                };

                private static bool IsEnum(ITypeSymbol type) =>
                    (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type).TypeKind == TypeKind.Enum;

                // Whether a [FluentMutator] already generated name(type), so the property's own setter method steps aside. Two
                // mutators that both answer name(type) through their defaults would make that call ambiguous, so it stays then.
                private bool Mutated(string name, ITypeSymbol type) {
                    string signature = SignatureKey(name, new[] { type });
                    if (_mutated.Contains(signature)) { return true; }
                    HashSet<string> answering = _shortCalls.TryGetValue(signature, out HashSet<string>? exact) ? new HashSet<string>(exact, StringComparer.Ordinal)
                        : new HashSet<string>(StringComparer.Ordinal);
                    foreach ((string shortName, ITypeParameterSymbol parameter, string shortSignature) in _genericShortCalls) {
                        if (shortName == name && Satisfies(type, parameter)) { answering.Add(shortSignature); }
                    }
                    return answering.Count == 1;
                }

                // Whether the compiler would infer the type parameter as this type and accept it.
                private bool Satisfies(ITypeSymbol type, ITypeParameterSymbol parameter) {
                    bool nullableValue = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
                    if (parameter.HasReferenceTypeConstraint && !type.IsReferenceType
                        || parameter.HasValueTypeConstraint && (!type.IsValueType || nullableValue)
                        || parameter.HasUnmanagedTypeConstraint && (!type.IsUnmanagedType || nullableValue)
                        || parameter.HasConstructorConstraint && !type.IsValueType
                            && (type is not INamedTypeSymbol { IsAbstract: false } named || !named.InstanceConstructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public))) {
                        return false;
                    }
                    return parameter.ConstraintTypes.All(constraint => !constraint.Accept(new TypeParameterFinder())
                        && Compilation.ClassifyConversion(type, constraint) is { IsImplicit: true } conversion
                        && (conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing));
                }

                // A constraint naming a type parameter (T : IComparable<T>) needs the inferred type substituted; such a mutator keeps
                // the property method.
                private sealed class TypeParameterFinder : SymbolVisitor<bool> {
                    public override bool DefaultVisit(ISymbol symbol) => false;
                    public override bool VisitTypeParameter(ITypeParameterSymbol symbol) => true;
                    public override bool VisitArrayType(IArrayTypeSymbol symbol) => symbol.ElementType.Accept(this);
                    public override bool VisitNamedType(INamedTypeSymbol symbol) => symbol.TypeArguments.Any(argument => argument.Accept(this));
                }
            }
        }
    }
}
