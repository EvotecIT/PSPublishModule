using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using static PowerForge.Generators.Fluent.FluentModel;

namespace PowerForge.Generators.Fluent {
    public sealed partial class FluentGenerator {
        private sealed partial class Emitter {
            private readonly Dictionary<INamedTypeSymbol, Dictionary<string, (ISymbol Member, IPropertySymbol? InlineProperty)>> _conditionalDefaults =
                new Dictionary<INamedTypeSymbol, Dictionary<string, (ISymbol, IPropertySymbol?)>>(SymbolEqualityComparer.Default);

            private sealed partial class Builder {
                internal Dictionary<string, (ISymbol Member, IPropertySymbol? InlineProperty)> ConditionalDefaults { get; } =
                    new Dictionary<string, (ISymbol, IPropertySymbol?)>(StringComparer.Ordinal);

                private IEnumerable<string> InheritedDefaultParameterNames() => BaseTypes(_type).Skip(1)
                    .Where(parent => _emitter._conditionalDefaults.ContainsKey(parent.OriginalDefinition))
                    .SelectMany(parent => _emitter._conditionalDefaults[parent.OriginalDefinition].Values)
                    .Select(entry => entry.Member).OfType<IMethodSymbol>()
                    .SelectMany(method => method.Parameters).Select(parameter => parameter.Name);

                private ISymbol? InheritedConditionalDefault(string signature, ISymbol member) {
                    if (_emitter._conditionalDefaults.Count == 0) { return null; }
                    ISymbol origin = ConditionalDefaultOrigin(member);
                    foreach (INamedTypeSymbol owner in BaseTypes(_type).Skip(1)) {
                        if (_emitter._conditionalDefaults.TryGetValue(owner.OriginalDefinition, out var defaults)
                            && defaults.TryGetValue(signature, out var entry)
                            && SymbolEqualityComparer.Default.Equals(ConditionalDefaultOrigin(entry.Member), origin)
                            && SymbolEqualityComparer.Default.Equals(entry.InlineProperty?.OriginalDefinition, _via?.OriginalDefinition)) {
                            return entry.Member;
                        }
                    }
                    return null;
                }

                private static ISymbol ConditionalDefaultOrigin(ISymbol member) {
                    if (member is IPropertySymbol property) { return OriginalProperty(property).OriginalDefinition; }
                    if (member is IMethodSymbol method) {
                        while (method.OverriddenMethod != null) { method = method.OverriddenMethod; }
                        return method.OriginalDefinition;
                    }
                    return member.OriginalDefinition;
                }

                private void AppendSwitch(IPropertySymbol property, string propertyType, string name, string cref, string summary, bool inheritedDefault = false) {
                    DefaultConflict conflict = inheritedDefault ? DefaultConflict.None : DefaultsConflict(name);
                    ITypeSymbol[] parameterTypes = { property.Type };
                    // An optional value also claims name(), so presets cannot take that call.
                    if (!Claim((_via ?? property).Locations.FirstOrDefault(), Label(property), name, inheritedDefault, parameterTypes)
                        || (conflict != DefaultConflict.Receiver && !ClaimShortForm(property, name))) {
                        return;
                    }
                    string parameters = ", " + propertyType + " value";
                    string statements = Assign(property, "value");
                    if (!inheritedDefault && conflict != DefaultConflict.None) {
                        if (!_type.IsSealed) { ConditionalDefaults.Add(SignatureKey(name, parameterTypes), (property, _via)); }
                        AppendMethod(Doc("Sets " + cref + summary, "The value.", "value") + Example(property), name, parameters, statements);
                    }
                    if (conflict != DefaultConflict.Receiver) {
                        AppendMethod(Doc("Sets " + cref + summary, "The value; true when omitted.", "value") + Example(property), name,
                            parameters + " = true", statements, declaringReceiver: inheritedDefault || conflict == DefaultConflict.Subtype);
                    }
                }

                private void AppendInheritedSwitchDefault(IPropertySymbol property) {
                    if (!IsSettable(property) || !_emitter.IsPropertySwitch(property.Type)) { return; }
                    string name = MethodName(property);
                    ITypeSymbol[] parameters = { property.Type };
                    if (!Mutated(name, property.Type) && InheritedConditionalDefault(SignatureKey(name, parameters), property) != null
                        && CanAddInheritedDefault(name, parameters)) {
                        AppendSwitch(property, property.Type.ToDisplayString(TypeFormat), name, Cref(property), Summary(property), inheritedDefault: true);
                    }
                }

                // A local default should fill a gap left by the shared ancestor overloads. The receiver may have its own
                // extension or instance method that already handles the call.
                private bool CanAddInheritedDefault(string name, ITypeSymbol[] parameters) =>
                    !_generated.Contains(name + "()") && !_generated.Contains(SignatureKey(name, parameters))
                    && !Taken(name) && !Taken(name, parameters) && DefaultsConflict(name, inheritedDefault: true) != DefaultConflict.Receiver;

                private enum DefaultConflict { None, Receiver, Subtype }

                // A handwritten extension in this namespace can tie the generated method when both infer the same receiver
                // and need to fill in optional or params arguments. Ask Roslyn to check a generic receiver's constraints after
                // inference, including self-referential interface constraints and a public parameterless constructor.
                private DefaultConflict DefaultsConflict(string name, bool inheritedDefault = false) {
                    DefaultConflict conflict = DefaultConflict.None;
                    foreach (IMethodSymbol method in _emitter.Extensions[name].Where(m => m.Parameters.Length > 1
                        && SymbolEqualityComparer.Default.Equals(m.ContainingNamespace, _type.ContainingNamespace)
                        && m.Parameters.Skip(1).All(parameter => parameter.IsOptional || parameter.IsParams)
                        && Compilation.IsSymbolAccessibleWithin(m, Compilation.Assembly))) {
                        if (CanTieGeneratedReceiver(method, inheritedDefault)) { return DefaultConflict.Receiver; }
                        // A subtype may satisfy a constructor or interface constraint even when the declaring receiver cannot.
                        // An exact receiver overload keeps the generated short form separate from the handwritten generic one.
                        if (!_type.IsSealed && method.TypeParameters.Length == 1 && method.Parameters[0].Type is ITypeParameterSymbol self
                            && !self.HasValueTypeConstraint && self.ConstraintTypes.Where(type => type.TypeKind == TypeKind.Class)
                                .All(type => Derives(_type, type) || Derives(type, _type) || ContainsTypeParameter(type))) {
                            conflict = DefaultConflict.Subtype;
                        }
                    }
                    return conflict;
                }

                private bool CanTieGeneratedReceiver(IMethodSymbol method, bool inheritedDefault) {
                    ITypeSymbol receiver = method.Parameters[0].Type;
                    if (inheritedDefault) {
                        if (receiver is ITypeParameterSymbol) {
                            return method.TypeParameters.Length == 1 && method.ReduceExtensionMethod(_type) != null;
                        }
                        if (!method.IsGenericMethod && SymbolEqualityComparer.Default.Equals(receiver, _type)) { return true; }
                    }
                    if (!_type.IsSealed) {
                        return receiver is ITypeParameterSymbol && method.TypeParameters.Length == 1 && method.ReduceExtensionMethod(_type) != null;
                    }
                    if (!_type.IsGenericType) {
                        return !method.IsGenericMethod && SymbolEqualityComparer.Default.Equals(receiver, _type);
                    }
                    // A matching named receiver can tie for closed constructions even when the open type's parameters
                    // do not imply the handwritten method's constraints. Preserve the existing default on that extension.
                    return SymbolEqualityComparer.Default.Equals(receiver.OriginalDefinition, _type.OriginalDefinition)
                        && method.TypeParameters.All(type => Mentions(receiver, type));
                }
            }
        }
    }
}
