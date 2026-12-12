using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static PowerForge.Generators.Fluent.FluentModel;

namespace PowerForge.Generators.Cmdlets {
    public sealed partial class FluentCmdletGenerator {
        // Builds settings objects and collections from the hashtables a caller passes.
        private sealed partial class Writer {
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

            // A name for a generated method that the cmdlet, its members and parameters, and the other generated methods do not have.
            private string HelperName(string baseName) {
                string name = baseName;
                for (int suffix = 2; name == _cmdlet.Name || Declared(name) || _parameterNames.Contains(name)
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
                type.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public && !type.IsAbstract && c.Parameters.Length > 0 && SetsRequiredMembers(c, type)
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
                string method = HelperName("Create" + configure.Substring("Configure".Length));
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
                    List<IMethodSymbol> constructors = Constructors(settings);
                    foreach (IMethodSymbol constructor in constructors) {
                        needs.Insert(0, string.Join(" and ", constructor.Parameters.Where(Required).Select(Key)));
                        List<string> arguments = constructor.Parameters.Select(parameter => {
                            string value = "keys[\"" + parameter.Name + "\"]";
                            string path = "path + \"." + Key(parameter) + "\"";
                            string typed = "(" + parameter.Type.ToDisplayString(Format) + ")" + (Sequence(parameter.Type) is ITypeSymbol item && Buildable(item) == null ? Items(item, value, path) : Value(parameter.Type, value, path));
                            return Required(parameter) ? typed : "keys.ContainsKey(\"" + parameter.Name + "\") ? " + typed + " : " + Default(parameter);
                        }).ToList();
                        // A constructor that needs nothing takes every hashtable the wider ones left.
                        bool optional = !constructor.Parameters.Any(Required);
                        body.Append(optional ? "            {\n" : "            if (" + string.Join(" && ", constructor.Parameters.Where(Required).Select(p => "keys.ContainsKey(\"" + p.Name + "\")")) + ") {\n")
                            .Append("                ").Append(type).Append(" created = new ").Append(type).Append('(').Append(string.Join(", ", arguments)).Append(");\n");
                        foreach (IParameterSymbol parameter in constructor.Parameters) {
                            body.Append("                keys.Remove(\"").Append(parameter.Name).Append("\");\n");
                        }
                        body.Append("                return ").Append(configure).Append("(created, keys, path);\n            }\n");
                        if (optional) {
                            break;
                        }
                    }
                    if (constructors.All(constructor => constructor.Parameters.Any(Required))) {
                        body.Append("            throw new global::System.ArgumentException(\"-\" + path + \" needs ").Append(string.Join(", or ", needs.Distinct())).Append(".\");\n");
                    }
                }
                _helpers.Append("        // Creates a ").Append(settings.Name).Append(" from a hashtable of its constructor arguments and properties, in any case.\n")
                    .Append("        private static ").Append(type).Append(' ').Append(method).Append("(global::System.Collections.IDictionary values, string path) {\n")
                    .Append(body).Append("        }\n\n");
                return method;
            }

            private static string Key(IParameterSymbol parameter) => char.ToUpperInvariant(parameter.Name[0]) + parameter.Name.Substring(1);
        }
    }
}
