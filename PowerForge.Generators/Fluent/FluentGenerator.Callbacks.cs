using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
                        if (CapturedByDelegate(ConfigureName) || Taken(ConfigureName, Action(_type)) || HasApplicableConfigureInstanceMethod(delegates)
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

                private bool HasApplicableConfigureInstanceMethod(IEnumerable<IPropertySymbol> delegates) {
                    if (!_existing.Any(method => method.Name == ConfigureName && !method.IsStatic)) {
                        return false;
                    }

                    // Use the consumer compiler to bind the assignment forms, including delegate conversions, optional
                    // parameters, generic inference and constraints. The probe is never added to generated output.
                    string type = _type.ToDisplayString(TypeFormat);
                    string generic = _type.TypeParameters.Length == 0 ? string.Empty : "<" + string.Join(", ", _type.TypeParameters.Select(p => Escape(p.Name))) + ">";
                    StringBuilder source = new StringBuilder("namespace PowerForge.Fluent { internal static class CallbackBindingProbe")
                        .Append(generic).Append(Constraints(_type)).Append(" { static void Bind(").Append(type)
                        .Append(" receiver, global::System.Action<").Append(type).Append("> callback) { receiver.Configure(callback);\n");
                    foreach (IPropertySymbol property in delegates) {
                        string assignment = "target." + Escape(property.Name) + " = default(" + property.Type.ToDisplayString(TypeFormat) + ")";
                        source.Append("receiver.Configure(target => ").Append(assignment).Append(");\n")
                            .Append("receiver.Configure(target => { ").Append(assignment).Append("; });\n")
                            .Append("receiver.Configure((").Append(type).Append(" target) => { ").Append(assignment).Append("; });\n");
                    }
                    source.Append("} } }");
                    CSharpParseOptions? options = Compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions;
                    SyntaxTree tree = CSharpSyntaxTree.ParseText(source.ToString(), options);
                    SemanticModel model = Compilation.AddSyntaxTrees(tree).GetSemanticModel(tree);
                    return tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
                        .Any(call => model.GetSymbolInfo(call).Symbol is IMethodSymbol { MethodKind: MethodKind.Ordinary, IsStatic: false });
                }
            }
        }
    }
}
