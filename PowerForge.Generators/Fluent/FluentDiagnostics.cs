using Microsoft.CodeAnalysis;

namespace PowerForge.Generators.Fluent {
    internal static class FluentDiagnostics {
        private const string Category = "PowerForge.Fluent";

        internal static readonly DiagnosticDescriptor Collision = new DiagnosticDescriptor(
            "PFF002", "Fluent method collides with an existing method",
            "The generated '{0}' for '{1}.{2}' has the same signature as an existing method; rename it with [Fluent(\"Name\")] or [Child(\"Name\")], or mark the property [NoFluent]",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor Duplicate = new DiagnosticDescriptor(
            "PFF003", "Two members map to one fluent method",
            "'{1}.{2}' maps to '{0}', which another member of '{1}' already generated; rename one with [Fluent(\"Name\")] or [Child(\"Name\")]",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor ForwardMethodMissing = new DiagnosticDescriptor(
            "PFF004", "Forward target has no matching method",
            "[FluentForward] on '{0}' names '{1}.{2}', which has no accessible, non-generic static overload taking a {3} and a value by value",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor InvalidName = new DiagnosticDescriptor(
            "PFF005", "Fluent name is not a valid identifier",
            "'{0}' on '{1}.{2}' is not a valid C# method name",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor ReservedParameter = new DiagnosticDescriptor(
            "PFF006", "Cmdlet parameter name is reserved",
            "'{0}.{1}' would become parameter -{2}, which PowerShell or the cmdlet base class already uses; rename it with [Fluent(\"Name\")], mark it [NoFluent], or declare the parameter under another name with [Alias(\"{2}\")]",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor InvalidCmdlet = new DiagnosticDescriptor(
            "PFF007", "[FluentCmdlet] needs a partial PowerShell cmdlet",
            "'{0}' must be a partial class deriving from System.Management.Automation.Cmdlet, in a project that references PowerShell",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor InvalidVocabulary = new DiagnosticDescriptor(
            "PFF008", "Unknown vocabulary setting",
            "'{0}' is not a valid value for {1}",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor UnknownCmdletProperty = new DiagnosticDescriptor(
            "PFF009", "[FluentCmdlet] names an unknown property",
            "'{0}' in {1} on '{2}' is not a property of '{3}'",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor InvalidPreset = new DiagnosticDescriptor(
            "PFF010", "Fluent preset cannot be assigned",
            "[FluentPreset(\"{0}\")] on '{1}.{2}' {3}",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor InvalidCopy = new DiagnosticDescriptor(
            "PFF011", "Fluent copy method is missing or has the wrong shape",
            "[Fluent(Copy = \"{0}\")] applies to '{1}', which has no accessible, non-generic, parameterless instance method '{0}' returning '{1}' or a base type it can be cast to",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor InvalidInline = new DiagnosticDescriptor(
            "PFF012", "[FluentInline] needs a settings-type property",
            "'{0}.{1}' is marked [FluentInline] but is not a readable, non-nullable property whose type is a fluent settings type of this assembly",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);


        internal static readonly DiagnosticDescriptor InvalidMutator = new DiagnosticDescriptor(
            "PFF013", "[FluentMutator] method has the wrong shape",
            "[FluentMutator] on '{0}.{1}' cannot be generated: {2}; change the method or remove the attribute",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor UnsupportedType = new DiagnosticDescriptor(
            "PFF014", "Fluent type cannot get methods",
            "'{0}' is marked [Fluent] but {1}, so no extension methods can be generated for it; move it to a namespace, make its containing types public and non-generic, or remove the attribute",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor FreshGetter = new DiagnosticDescriptor(
            "PFF015", "Property is not edited in place",
            "'{0}.{1}' gets no {2} because {3}; mark the property [Fluent] if changes to that object do reach '{0}'",
            Category, DiagnosticSeverity.Info, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor ScopeChildMissing = new DiagnosticDescriptor(
            "PFF020", "Scope keyword child has no scope",
            "'{0}.{1}' is marked [FluentScope] and returns '{2}', which has no scope; mark '{2}' or one of its base types [FluentScope]",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor ScopeOwnerMissing = new DiagnosticDescriptor(
            "PFF021", "Scope keyword on a type without a scope",
            "'{0}.{1}' is marked [FluentScope], but neither '{0}' nor a type deriving from it is marked [FluentScope], so no scope can carry the keyword",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor ScopeDuplicate = new DiagnosticDescriptor(
            "PFF022", "Duplicate signature on a scope",
            "'{0}' on '{1}' {2}; rename it with [FluentScope(\"Name\")] or [Fluent(\"Name\")]",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor ScopeReplacesVerb = new DiagnosticDescriptor(
            "PFF023", "Scope keyword replaces a forwarded method",
            "The keyword '{0}' from '{1}.{2}' replaces the forwarded method '{3}' on '{4}', since both would take the same call",
            Category, DiagnosticSeverity.Info, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor ScopeBuilderInvalid = new DiagnosticDescriptor(
            "PFF024", "Scope builder has the wrong shape",
            "[FluentScope(Builder = typeof({0}))] on '{1}.{2}' needs {3}",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor ScopeNameTaken = new DiagnosticDescriptor(
            "PFF025", "Scope type name is already used",
            "'{0}' would get the scope '{1}', but {2}; declare it as a partial class, or name the scope with [FluentScope(\"Name\")]",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor ScopeInvalid = new DiagnosticDescriptor(
            "PFF026", "[FluentScope] cannot be generated",
            "[FluentScope] on '{0}' cannot be generated: {1}",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor MissingDocumentation = new DiagnosticDescriptor(
            "PFF027", "Referenced model has no documentation",
            "'{0}' comes from '{1}', whose XML documentation file was not found, so its parameters would have no help; ship the documentation file next to the assembly (GenerateDocumentationFile) or reference a build that has it",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor InvalidFactory = new DiagnosticDescriptor(
            "PFF028", "[FluentCmdlet] factory cannot be used",
            "[FluentCmdlet] on '{0}': {1}",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);
    }
}
