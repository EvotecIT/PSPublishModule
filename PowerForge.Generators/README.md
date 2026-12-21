# PowerForge.Generators

Build-time source generators for Evotec libraries: fluent methods on the models, PowerShell cmdlet parameters from the
same models, and the shared `ThemeMode`/`Tone`/`Icon` vocabulary. Reference it as a development dependency; it adds no
runtime assembly.

```xml
<PackageReference Include="PowerForge.Generators" Version="3.0.*" PrivateAssets="all" />
```

## Fluent methods

Mark a model, a base class or an interface with `[PowerForge.Fluent.Fluent]`. Every public concrete type deriving from it,
and every public settings type of the same assembly reachable from their properties or fluent mutator parameters, gets extension methods generated
from its public properties. They set the property and return the same instance, so chaining, object initializers and
property access all edit one object.

| Property | Generated |
| --- | --- |
| `T Title { get; set; }` | `Title(T value)` |
| `bool Visible` / `bool IsVisible` (also `bool?`) | `Visible(bool value = true)` (`Visible(bool? value = true)`; Prefixed naming and cmdlet parameters keep `IsVisible` for a `bool?`) |
| `Legend Legend` (a settings type) | `Legend(Action<Legend> configure)`, creating it when null |
| `ICollection<Series> Series` | `Series(item)`, `Series(Action<Series> configure)`, `Series(IEnumerable<Series> items)` |
| `Func<...> LabelFormatter` | `Configure(chart => chart.LabelFormatter = formatter)` |
| `Func<...> LabelFormatter` with `[Fluent("FormatLabels")]` | `FormatLabels(Func<...> value)` |
| `ChartBarMode Mode` with `[FluentPreset("Stacked", ChartBarMode.Stacked)]` | `Stacked()` |
| `[FluentMutator] internal void SetZones(string left, string center = "")` | `Zones(string left, string center = "")`, calling `SetZones` |

- `[Fluent("Name")]` renames a property's method, `[Child("Name")]` renames a collection's single-item methods and
  `[NoFluent]` leaves a property or type out.
- Writable callback properties without an explicit verb share one `Configure` method. Its action receives the same
  model instance, including its concrete type when called on a derived model.
- `[FluentForward("Content", typeof(ContentBuilder), "Replace")]` on a base type or interface generates `Content(...)`
  for each static `Replace(owner, value)` overload, for values that must go through a helper.
- `[FluentMutator]` on a public or internal instance method generates a fluent method that calls it, with the same
  parameters and defaults, named after the method without its `Set` prefix (or `[FluentMutator("Name")]`). Use it where a
  value is written through a method rather than a public setter (`SetResolved(bool)` behind a read-only `Resolved`) or
  takes several values at once (`SetZones(left, center, right)`). A single `bool` or `bool?` parameter without a default
  gets `= true`, so `Resolved()` reads like a switch, unless an instance method or another extension already answers
  `Resolved()`; then the first argument stays required (a lone `params` array becomes an array overload plus one taking at
  least one item). An `[Optional]` parameter without a default keeps `[Optional]`,
  so an omitted `object` is still `Type.Missing`. A type whose only fluent members are mutators still counts as a
  settings type, so it can be inlined and configured. A property's setter method with the same signature gives way to
  the mutator, including one an inlined property brings, whatever order they're declared in. Mutators of a base type
  come through to derived types like its properties do; an override with its own `[FluentMutator("Name")]` also gets
  that name. `[FluentInline]` brings the inlined type's mutators to the owner when this assembly can call them; the
  internal mutators of a referenced library aren't visible to it. A generic mutator such as
  `SetSection<T>(T section) where T : class` keeps its type parameters and constraints (`class`, `struct`, `new()`, a
  base type or interface, `notnull`, `unmanaged`) after the receiver's: `shape.Section(geometry)`. Each type parameter must
  appear in a parameter so the call can infer it. A static, private or by-reference method, a generic one whose type
  parameter no parameter uses or whose constraint isn't public,
  a pointer parameter, a parameter type that isn't public (the generated method is), an `[Optional]` COM interface
  parameter, or a default value that can't be repeated in code, is PFF013.
- A project using the convention also gets `[assembly: AssemblyMetadata("PowerForge.Generators.FluentNaming", "Convention")]`,
  so a project deriving from its types can tell that a `<Type>Fluent` method matching a mutator's signature calls that
  mutator. Prefixed output gets no such attribute.
- `[Fluent]` on a struct generates by-value extensions for its `[FluentMutator]` methods (and `[FluentForward]`s), each
  returning the same handle: `cell.Bold().Border("red")` for a cell handle that writes through to its sheet, with no
  wrapper object. A struct's properties get no methods, since setting one on the receiver would change a
  copy.
- A public nested class marked `[Fluent]` itself gets methods in a top-level `<Outer><Inner>Fluent` class
  (`Menu.Item` gets `MenuItemFluent`), and properties of its type get `X(o => ...)`. Unmarked nested types
  still get nothing. A marked nested type inside a generic or non-public type can't have extension methods (PFF014).
- A property whose type is an abstract `[Fluent]` class of the same assembly gets `X(o => ...)`, which configures the
  current value in place and throws when it isn't set, since an abstract type can't be created.
- A read-only property whose getter returns a new object on every read (`=> _options.Clone()`, `=> new Options()`, a
  collection built in the getter or by a method it calls, `ToList()`), and a collection of a read-only type
  (`ReadOnlyCollection<T>`, immutable and frozen collections), gets no in-place `X(o => ...)`, add-item or `[FluentInline]`
  methods: the changes would land on a throwaway object. Every return of the getter must build a new object. Each is reported as PFF015 (info). Getters that return a field, an
  auto-property or a cached value (`_x ??= new X()`, `_x ?? new X()`, a local stored in a field or dictionary before it
  is returned, a cache-or-create helper, a virtual getter or helper a derived type can override) are configured as before, and so are a conditional that builds a new object on
  only one branch and anything the generator can't read (a referenced library, an interface). When the new object does write through, such as a wrapper over the owner's
  state, `[Fluent]` on the property asks for the methods anyway. A settable property keeps `X(o => ...)`, since it assigns
  the configured object back.
- `[FluentInline]` on a settings-type property gives the owner every method of that settings type, applied to the
  property and returning the owner: with `[FluentInline] ChartOptions Options { get; }`, `chart.Legend(l => ...)` and
  `chart.Theme(...)` set `chart.Options.Legend` and `chart.Options.Theme`. `[FluentForward]` methods of the settings type
  come along too, applied to the property. `Options(o => ...)` is still generated. The property must be readable and not
  nullable; one level is inlined (an inlined type's own `[FluentInline]` properties keep only their configure method on
  it).
- `[FluentPreset("Stacked", ChartBarMode.Stacked)]` on a property generates `Stacked()`, which assigns that constant (an
  enum member, bool, number, string or null; an integer that fits also works for `byte`, `short`, `uint` and the other
  integral types, as `byte size = 1` does, and `0` works for an enum, as `Mode mode = 0` does). `[FluentPreset("PlainLine", typeof(LineVisualStyle), nameof(LineVisualStyle.Plain))]`
  assigns the static member instead: a parameterless static method is called, a static property or field is read. A
  `const` field converts like a constant, so `const int Small = 1` also works for a `byte` property.
  Repeat the attribute for several presets; `Summary` replaces the generated documentation. Presets also come through
  `[FluentInline]`.
- `[Fluent(Copy = "Clone")]` on a settings type names a parameterless instance method (public or internal, declared or
  inherited) that returns a copy of the type or of a base it can be cast to. A settable property of that type, or of a
  type deriving from it, then gets a copy-then-commit `X(o => ...)`: the callback edits a copy of the current value (or
  of a new one), and a further copy is assigned only once the callback returns. A throwing callback leaves the owner's
  settings object unchanged, and the instance the callback saw is never the one stored. This covers the top-level settings
  object only: nested reference state (a list, a child object) is shared between the copies unless the copy method clones
  it. Read-only properties are still configured in place.
- A settings type from a referenced library works too: a property of that type gets `X(o => ...)`, and a derived type
  can inline it, so blocks in one package inherit the options of a base class in another. Such a type is configured in
  place, even when it names a copy method, because that method is usually not visible outside its own library. A
  forward overload whose helper is internal to that library goes through the fluent method the library generated for
  that overload, while public overloads call the helper directly; when the library generated none for a name, the
  inlining owner keeps the property's own method instead.
- A method that collides with an existing one, with one a base type that
  can be derived from generates (including through `[FluentInline]`), or that a delegate-valued member would capture
  (PFF002), two members that map to one method (PFF003), a forward target without a usable
  overload (PFF004), a name that is not an identifier (PFF005), a preset whose value cannot be assigned or whose property
  has no public setter (PFF010), a copy method that is missing or has the wrong shape (PFF011) and `[FluentInline]` on a
  property that is not a readable, non-nullable settings type (PFF012) are build errors. A preset named like a bool
  method (`Visible()` beside `Visible(bool value = true)`) is PFF003.
- Methods for a type that can be derived from are generic over `TSelf`, so a chain keeps the derived type. They live in
  a `<Type>Fluent` partial class, where handwritten helpers can sit beside them; a class of that name you declare
  yourself must be `static partial`.
- Unmarked nested types and generic types that can be derived from get no methods; sealed generic types do, with their
  constraints.
- Generated code also compiles as C# 7.3 (the default for netstandard2.0 and .NET Framework projects); nullable
  annotations and `??=` are only emitted for C# 8 and later. It uses only APIs in the netstandard2.0 reference
  assembly, so a netstandard2.0 library gets the same methods as one targeting a newer runtime.

MSBuild settings:

| Property | Meaning |
| --- | --- |
| `PowerForgeFluentNullableBooleanPropertyDefaults=false` | Require an explicit `true`, `false`, or `null` for convention-generated `bool?` property setters. Ordinary `bool` property switches and annotated mutator methods keep their existing defaults. |
| `PowerForgeFluentNaming=Prefixed` | ConsoleMonster's earlier names (`AddX`, `AddXs`, one `Configure`, `X()` for a bool) in one `<Namespace>Fluent` class; an existing method silently wins. `[FluentInline]`, `[FluentPreset]`, `[FluentMutator]` and the PFF015 checks apply only to the convention. For ConsoleMonster until it adopts the convention. |
| `PowerForgeFluentFactory=Namespace.Type` | Static factory classes (separate several with `;` or `,`) whose parameterless methods are used in the generated documentation examples. |

### Scopes

`[FluentScope]` builds a nested, keyword-style API on top of the fluent methods without adding it to the models. A
model keeps its `Add...` methods and its generated verbs; its scope wraps one instance, forwards those verbs and adds
keywords that create and configure children through their own scopes.

```csharp
[Fluent, FluentScope]                                  // generates SectionScope
public sealed class Section {
    public string Title { get; set; } = "";

    [FluentScope]                                      // Paragraph(text, p => ...) on SectionScope
    public Paragraph AddParagraph(string text = "") { ... }

    [FluentScope("Header")]                            // Header(h => ...) for a child the section already owns
    public Header DefaultHeader { get; }

    [FluentScope(Builder = typeof(TableBuilder))]      // Table(t => t.Cell("A").Cell("B"))
    public Table AddTable(int columns) { ... }
}

// document is a DocumentScope; Section(...) is a keyword from [FluentScope] on Document.AddSection
document.Section("intro", section => section
    .Title("Intro")
    .Paragraph("Hello", p => p.Bold())
    .Header(h => h.Text("Top"))
    .Table(t => t.Cell("A").Cell("B")));
```

- `[FluentScope]` on a `[Fluent]` class or struct generates `public sealed partial class <Type>Scope` (or the name given
  to the attribute) in the same namespace, with an internal constructor taking the model and `public <Type> Model { get; }`
  for plain C# inside a lambda. A struct handle is kept by value. A ref struct can't have a scope (PFF026). The class is partial,
  so a hand-written member with the same signature replaces the generated one (type parameters compared by position,
  `ref`, `out` and `in` parameters apart from by-value ones; a hand-written member may name generated scopes), and a
  hand-written constructor taking the model replaces the generated constructor. A hand-written replacement for a keyword decides which forwarded method it takes over by its own parameters: with a required callback the forwarded method stays. That constructor must be internal or
  public, since other scopes create the scope through it (PFF026).
- A scope can only forward methods generated in its own assembly. If `Panel` derives from a `[Fluent]` type
  `Board` in another assembly, remove `[FluentScope]` from `Panel` (PFF026). To use the base scope from the
  consuming assembly, declare `[FluentScope]` on `Board` in the base assembly. The generated constructor is
  internal, so expose a public constructor or factory there. For example, add this factory in the same namespace as `Board`
  and call `BoardScope.Create(new Panel())` from the consuming assembly.

  ```csharp
  public sealed partial class BoardScope
  {
      public static BoardScope Create(Board model) => new BoardScope(model);
  }
  ```

- Every fluent method generated for the model in this assembly (property verbs, presets, mutators, forwards, inlined
  settings, add-item and `Configure` methods, base types included) is forwarded with the same name, type parameters,
  parameters, defaults, `[Optional]`, `params` and documentation, returning the scope. The generic receiver of an open
  type's methods is bound to the model's type. Settings lambdas still hand out the settings object. Extensions another
  assembly adds aren't forwarded.
- On an instance method returning a model (`Add...`, `Insert...`, or any method with parameters), `[FluentScope]`
  generates the keyword `X(args..., Action<ChildScope>? configure = null)` on the scope of the declaring type and of every
  scoped type deriving from it. `X` is the method's name without `Add`, or the attribute's name. It calls the method,
  hands the child's scope (the child type's own, or the nearest scoped base type's) to `configure` and returns the parent
  scope, so siblings chain. Every marked overload gets its own keyword. A method whose last parameter is already
  `Action<TChild>` keeps it and gets no second callback; a method ending in a `params` array gets `X(params ...)` and
  `X(array, Action<ChildScope> configure)`. When the call with only the required arguments would be ambiguous between a
  keyword and another overload of the same name, the keyword is split the same way into `X(args...)` and
  `X(args..., Action<ChildScope> configure)`; that callback overload takes every argument of the factory, defaults
  included. A `params` keyword and an overload that omits a default instead don't clash: C# gives that call to the
  normal form. Handwritten overloads count too. A factory that returns null, or may return null because it was compiled
  without nullable annotations, leaves the callback out in every form.
- On a readable property or a parameterless method that doesn't start with `Add` or `Insert`, it generates
  `X(Action<ChildScope> configure)`, which configures the existing child.
- `[FluentScope(Builder = typeof(B))]` on a factory method generates `X(Action<B> compose)`: it creates `B` with its
  parameterless constructor (public, or internal and visible to the scope's assembly), runs `compose`, then calls `B`'s internal instance method
  `Build(parent)` with the scope's model, cast to that method's parameter type so no other `Build` overload takes the
  call. `Build` must return the factory method's type. A builder with required members needs its constructor marked
  `[SetsRequiredMembers]`.
- When a keyword takes the calls a forwarded method takes, the keyword wins and the method isn't forwarded (PFF023,
  info): `Text(string)` from a `Text` property gives way to the keyword from `AddText(string)`, whose callback is
  optional. `Legend(Action<Legend>)` gives way to `Legend(Action<LegendScope>)`: a lambda written against the model's
  verbs compiles unchanged, since the scope forwards them, but an existing `Action<Legend>` variable or a lambda that
  sets properties needs `Model`: `scope.Legend(l => configure(l.Model))`. A method whose trailing delegate takes
  something else, or a keyword whose callback is required, keeps both. A keyword that requires an argument the method
  lets callers leave out (`AddItem(bool)` beside a `bool Item` property's `Item(bool value = true)`) can't keep both,
  since the method would take the keyword's own calls, so that is PFF022.
- A keyword whose child type has no scope (PFF020), `[FluentScope]` on a member of a type that neither has a scope nor
  is a base of one (PFF021), two members with one signature on a scope, or a member named `Model`, like the scope or
  like a `System.Object` method (PFF022), a builder without the parameterless constructor or the `Build(parent)` method
  (PFF024), a scope name that another type already uses, unless it is a non-static partial class (PFF025), and `[FluentScope]` on a
  type that isn't `[Fluent]`, a generic type, or a member of the wrong shape (PFF026) are build errors.

## Cmdlet parameters

A PowerShell module marks a partial cmdlet with the model it builds:

```csharp
[FluentCmdlet(typeof(TopologyChart), Exclude = new[] { "Theme" })]
[Cmdlet(VerbsCommon.New, "CfxTopology")]
public sealed partial class NewCfxTopologyCommand : PSCmdlet {
    protected override void ProcessRecord() {
        TopologyChart chart = new TopologyChart();
        ApplyParameters(chart);
        WriteObject(chart);
    }
}
```

Each public property becomes a parameter named like its fluent method, documented with the property's summary. That
summary is C# XML documentation: it reaches `Get-Help` when the module builds its help with PowerForge, which reads the
XML documentation file (`GenerateDocumentationFile`). Type mapping: a bool is a
switch, a settings object takes the object itself or a hashtable whose keys are its properties (a getter-only one takes
only the hashtable; nested hashtables for nested settings; an unknown key is an error that lists the valid ones), a collection takes an array, and anything else
takes the property's type. When a settings class has no parameterless constructor, the hashtable also holds the constructor's arguments by name:
`@{ Start = 'Starts'; End = 'Ends' }` calls `new Calendar(start)` and sets `End`. The constructor with the most required
arguments present is used, optional ones keep their defaults, and a missing one is an error that names it. `ApplyParameters(model)` copies only the parameters the caller bound, so unbound ones keep the model's defaults;
hashtable values are converted with PowerShell's own rules.

- `Include` and `Exclude` choose the properties; an unknown name is PFF009.
- A `[Parameter]` the cmdlet declares itself replaces the generated one and keeps its validation, completers and help.
  When its type fits the property, `ApplyParameters` still copies it, so an existing cmdlet adopts the attribute without
  losing anything.
- A declared parameter also takes the place of a generated one named like one of its `[Alias]` values. That is the way
  round a property or constructor argument named like a reserved word: declare `-Event` with `[Alias("Events")]`.
- A name PowerShell or the cmdlet base class already uses is PFF006; a cmdlet that is not partial, or a project without a
  PowerShell reference, is PFF007.
- The model can come from a referenced assembly, such as an engine package. The compiler gives referenced symbols no
  documentation, so the package's build targets pass each reference's XML documentation file (`Name.xml` beside
  `Name.dll`, framework references left out) to the generator as an additional file, and parameter help comes from it.
  A referenced model without one is PFF027, so a cmdlet never ships with empty help. Set
  `PowerForgeReferenceDocumentation` to `false` to stop passing the files.

### Constructors and factory methods

`Constructor = true` also turns the model's public constructor (the one with the most parameters) into parameters, and
`Method = "Name"` does the same for a public static method of the model's type (the overload with the most parameters):

```csharp
public abstract class ModelCommand<T> : PSCmdlet {
    protected abstract T NewModel();
    protected override void EndProcessing() => WriteObject(NewModel());
}

[FluentCmdlet(typeof(Card), Constructor = true)]
[Cmdlet(VerbsCommon.New, "Card")]
public sealed partial class NewCardCommand : ModelCommand<Card> { }

[FluentCmdlet(typeof(QrPayloads), Method = nameof(QrPayloads.Wifi))]
[Cmdlet(VerbsCommon.New, "QRCodeWiFi")]
public sealed partial class NewQRCodeWiFiCommand : ModelCommand<QrPayloadData> { }
```

- Factory parameters come first, in order, as positional parameters, documented with their `<param>` text. Required ones
  are mandatory and still take `''` and `@()`; optional ones keep their default when not bound. A `bool` is a switch,
  never mandatory: leaving it off passes its default, which is `false` unless the argument declares another. A nullable
  value type, `bool?` included, stays nullable, an argument that accepts null allows `$null`, and `IEnumerable<T>` takes
  an array.
- When the model also has a public parameterless constructor and every constructor argument has a settable property of
  the same name, the arguments are optional. When every argument without a default (bools included) is bound, the
  widest constructor is called, with the defaults of any unbound ones; otherwise the model comes from the parameterless
  constructor, which keeps its own property defaults, and the bound ones are set as properties.
- A constructor parameter replaces the property parameter with the same name. A static method builds its result from its
  parameters only, so the type's properties don't become parameters.
- The generator writes `NewModel()`, which calls the factory (and, for a constructor, applies the other bound
  parameters). When a base class declares an abstract or virtual `NewModel()`, the generated one overrides it, so the
  cmdlet itself can stay empty.
- Setting both, naming a method that doesn't exist or returns nothing, a model without a public constructor, a `ref` or
  `out` argument, a constructor that leaves required members unset (mark it `[SetsRequiredMembers]`), a base class that
  seals `NewModel()`, or a cmdlet that writes `NewModel()` itself is PFF028.

### What stays handwritten

These have no single right mapping, so the cmdlet declares them and the generator steps aside:

- parameter sets, `Mandatory`, `Position`, aliases, validation and argument completers (declare the parameter);
- children collected from `-Content {}` or the pipeline, and data projection such as `-XProperty`;
- delegate-valued properties, which would need script blocks;
- values the cmdlet computes from several inputs or from the host, such as `-NoLive` or a terminal profile.

## Shared vocabulary

```xml
<PowerForgeVocabulary>ThemeMode;Tone;Icon</PowerForgeVocabulary>
<PowerForgeVocabularyNamespace>ChartForgeX</PowerForgeVocabularyNamespace>
```

emits the listed types into the library's own namespace (the root namespace when none is set), from one definition, so
every engine spells them alike without a runtime dependency. `ThemeMode` is `Auto`, `Light` or `Dark`. `Tone` is a
built-in emphasis (`Neutral`, `Info`, `Success`, `Warning`, `Danger`, `Muted`) or `Tone.Named("brand")` for one the theme
defines. `Icon` is a catalog key such as `tabler:server`, never a URL or markup. `Tone` and `Icon` parse from strings, so
PowerShell accepts `-Tone warning`; an icon name in PascalCase reads as its key, so `-Icon FileText` is `file-text`. An unknown type name is PFF008. The generated code compiles as C# 7.3.
