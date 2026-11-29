using System.Linq;
using Microsoft.CodeAnalysis;
using static PowerForge.Generators.Fluent.FluentModel;

namespace PowerForge.Generators.Fluent {
    public sealed partial class FluentGenerator {
        private sealed partial class Emitter {
            private sealed partial class Builder {
                private void AppendSwitch(IPropertySymbol property, string propertyType, string name, string cref, string summary) {
                    DefaultConflict conflict = DefaultsConflict(name);
                    // An optional value also claims name(), so presets cannot take that call.
                    if (!Claim(property, name, property.Type) || (conflict != DefaultConflict.Receiver && !ClaimShortForm(property, name))) {
                        return;
                    }
                    string parameters = ", " + propertyType + " value";
                    string statements = Assign(property, "value");
                    if (conflict != DefaultConflict.None) {
                        AppendMethod(Doc("Sets " + cref + summary, "The value.", "value") + Example(property), name, parameters, statements);
                    }
                    if (conflict != DefaultConflict.Receiver) {
                        AppendMethod(Doc("Sets " + cref + summary, "The value; true when omitted.", "value") + Example(property), name,
                            parameters + " = true", statements, declaringReceiver: conflict == DefaultConflict.Subtype);
                    }
                }

                private enum DefaultConflict { None, Receiver, Subtype }

                // A handwritten extension in this namespace can tie the generated method when both infer the same receiver
                // and need to fill in optional or params arguments. Ask Roslyn to check a generic receiver's constraints after
                // inference, including self-referential interface constraints and a public parameterless constructor.
                private DefaultConflict DefaultsConflict(string name) {
                    DefaultConflict conflict = DefaultConflict.None;
                    foreach (IMethodSymbol method in _emitter.Extensions[name].Where(m => m.Parameters.Length > 1
                        && SymbolEqualityComparer.Default.Equals(m.ContainingNamespace, _type.ContainingNamespace)
                        && m.Parameters.Skip(1).All(parameter => parameter.IsOptional || parameter.IsParams)
                        && Compilation.IsSymbolAccessibleWithin(m, Compilation.Assembly))) {
                        if (CanTieGeneratedReceiver(method)) { return DefaultConflict.Receiver; }
                        // An extension constrained to this very type previously owned the argless call for the whole
                        // hierarchy. If extra constraints rule out this receiver, give it a default overload without
                        // displacing the handwritten extension on subtypes that can already call it.
                        if (!_type.IsSealed && method.TypeParameters.Length == 1 && method.Parameters[0].Type is ITypeParameterSymbol self
                            && self.ConstraintTypes.Any(type => SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, _type.OriginalDefinition))) {
                            conflict = DefaultConflict.Subtype;
                        }
                    }
                    return conflict;
                }

                private bool CanTieGeneratedReceiver(IMethodSymbol method) {
                    ITypeSymbol receiver = method.Parameters[0].Type;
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
