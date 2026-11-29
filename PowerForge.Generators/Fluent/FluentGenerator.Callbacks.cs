using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static PowerForge.Generators.Fluent.FluentModel;

namespace PowerForge.Generators.Fluent {
    public sealed partial class FluentGenerator {
        private sealed partial class Emitter {
            private const string ConfigureName = "Configure";
            private readonly HashSet<INamedTypeSymbol> _callbackConfigurations = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

            private bool ConfiguresCallbacks(INamedTypeSymbol type) {
                if (SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, _compilation.Assembly)) {
                    return _callbackConfigurations.Contains(type);
                }
                // The callback receives TSelf itself. A named setter taking Action<Base> does not configure the receiver.
                INamedTypeSymbol? action = _compilation.GetTypeByMetadataName("System.Action`1");
                return FluentClasses(new[] { type }).Where(owner => SymbolEqualityComparer.Default.Equals(owner.ContainingAssembly, type.ContainingAssembly))
                    .SelectMany(owner => owner.GetMembers(ConfigureName)).OfType<IMethodSymbol>()
                    .Any(method => method.IsExtensionMethod && method.DeclaredAccessibility == Accessibility.Public
                        && method.Parameters.Length == 2 && method.TypeParameters.Length == 1
                        && method.Parameters[0].Type is ITypeParameterSymbol self
                        && SymbolEqualityComparer.Default.Equals(self, method.TypeParameters[0])
                        && SymbolEqualityComparer.Default.Equals(self, method.ReturnType)
                        && self.ConstraintTypes.Any(constraint => SymbolEqualityComparer.Default.Equals(constraint.OriginalDefinition, type))
                        && method.Parameters[1].Type is INamedTypeSymbol callback && SymbolEqualityComparer.Default.Equals(callback.OriginalDefinition, action)
                        && SymbolEqualityComparer.Default.Equals(callback.TypeArguments[0], self));
            }

            private sealed partial class Builder {
                // The action can configure the actual receiver, including callbacks added by derived models.
                private void AppendConfigure() {
                    if (_type.TypeKind != TypeKind.Class) {
                        return;
                    }
                    List<IPropertySymbol> delegates = Properties(_type).Where(UsesConfigure).ToList();
                    if (delegates.Count == 0) {
                        return;
                    }
                    List<INamedTypeSymbol> parents = BaseTypes(_type).Skip(1).ToList();
                    if (Prefixed) {
                        if (Taken(ConfigureName, Action(_type))
                            || parents.Any(parent => _types.Contains(parent, SymbolEqualityComparer.Default) && Properties(parent).Any(UsesConfigure))) {
                            return;
                        }
                    } else {
                        IPropertySymbol property = delegates[0];
                        // An action typed for any base is convertible to Action<TSelf>. A same-signature method or named setter
                        // on a base can capture that call even if a derived Configure would accept the action.
                        if (CapturedByDelegate(ConfigureName) || Taken(ConfigureName, Action(_type)) || HasApplicableConfigureInstanceMethod()
                            || _generated.Contains(SignatureKey(ConfigureName, new[] { Action(_type) }))
                            || parents.Any(parent => Taken(ConfigureName, Action(parent))
                                || !_emitter.ConfiguresCallbacks(parent.OriginalDefinition)
                                    && _emitter.GeneratedSignatures(parent.OriginalDefinition)?.Contains(
                                        SignatureKey(ConfigureName, new[] { Action(parent) })) == true)) {
                            Report(FluentDiagnostics.Collision, property, ConfigureName, _type.Name, property.Name);
                            return;
                        }
                        if (parents.Any(parent => CanInheritMutatorFrom(parent) && _emitter.ConfiguresCallbacks(parent.OriginalDefinition))
                            || !Claim(property, ConfigureName, Action(_type))) {
                            return;
                        }
                        _emitter._callbackConfigurations.Add(_type.OriginalDefinition);
                    }
                    StringBuilder doc = new StringBuilder(Doc("Assigns callbacks and related configuration without invoking delegate-valued properties.", "Assignments applied in order.", "configure"));
                    foreach (IPropertySymbol property in delegates) {
                        doc.Append(Example(property));
                    }
                    AppendMethod(doc.ToString(), ConfigureName, ", global::System.Action<" + _self + "> configure",
                        NullCheck("configure") + "            configure(" + _receiver + ");\n");
                }

                private bool UsesConfigure(IPropertySymbol property) => IsSettable(property) && property.Type.TypeKind == TypeKind.Delegate
                    && (Prefixed || NamedArgument(Attribute(property, FluentAttributes.Fluent)) == null);

                private bool HasApplicableConfigureInstanceMethod() =>
                    _existing.Any(method => method.Name == ConfigureName && !method.IsStatic && !method.IsGenericMethod
                        && (method.DeclaredAccessibility == Accessibility.Public
                            || SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, Compilation.Assembly))
                        && method.Parameters.Length > 0 && method.Parameters[0].RefKind == RefKind.None
                        && AcceptsReceiverAction(method.Parameters[0] is { IsParams: true, Type: IArrayTypeSymbol array }
                            ? array.ElementType : method.Parameters[0].Type)
                        && method.Parameters.Skip(1).All(parameter => parameter.IsOptional || parameter.IsParams));

                private bool AcceptsReceiverAction(ITypeSymbol parameterType) {
                    if (parameterType is not INamedTypeSymbol action
                        || !SymbolEqualityComparer.Default.Equals(action.OriginalDefinition, Action(_type).OriginalDefinition)
                        || Compilation is not CSharpCompilation csharp) {
                        return false;
                    }
                    // Action<T> is contravariant: a handler for a base or interface can configure the model too.
                    Conversion conversion = csharp.ClassifyConversion(_type, action.TypeArguments[0]);
                    return conversion.IsIdentity || (conversion.IsImplicit && conversion.IsReference);
                }
            }
        }
    }
}
