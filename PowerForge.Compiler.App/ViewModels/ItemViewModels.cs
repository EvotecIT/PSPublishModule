using PowerForge.Compiler.App.Engine;

namespace PowerForge.Compiler.App.ViewModels;

/// <summary>One stop on the mode track: what Package, Hybrid or Strict would produce.</summary>
public sealed class ModeCardViewModel : ObservableObject
{
    private bool _isSelected;
    private readonly PowerShellCompilationArtifactKind _kind;

    /// <summary>Creates a stop.</summary>
    public ModeCardViewModel(ModeCheck check, bool isRecommended, PowerShellCompilationArtifactKind kind)
    {
        _kind = kind;
        Check = check;
        IsRecommended = isRecommended;
    }

    /// <summary>The engine's result for this mode.</summary>
    public ModeCheck Check { get; }

    /// <summary>The mode.</summary>
    public PowerShellCompilationMode Mode => Check.Mode;

    /// <summary>Mode name.</summary>
    public string Title => Mode.ToString();

    /// <summary>Short result under the mode name.</summary>
    public string OutcomeText => Check.Outcome switch
    {
        CompileOutcome.Native => "All compiled to .NET",
        // A generated method that calls PowerShell contributes to both compiler counters.
        CompileOutcome.Mixed when Check.Insights.Units.Count > 0 =>
            $"{Check.TypedUnits} of {Check.Insights.Units.Count} compiled to .NET",
        CompileOutcome.Mixed => $"{Check.TypedUnits} compiled to .NET",
        CompileOutcome.Packaged when _kind == PowerShellCompilationArtifactKind.Library => "No emitted methods",
        CompileOutcome.Packaged => "Runs on PowerShell",
        _ => ErrorCount == 1 ? "1 error" : $"{ErrorCount} errors"
    };

    /// <summary>One sentence describing what this mode would build.</summary>
    public string Verdict => Check.Outcome switch
    {
        CompileOutcome.Native when _kind == PowerShellCompilationArtifactKind.BinaryModule =>
            "Strict compiles the cmdlets to .NET. PowerShell hosts the binary module.",
        CompileOutcome.Native when _kind == PowerShellCompilationArtifactKind.Library =>
            "Strict produces a .NET library of compiled methods.",
        CompileOutcome.Native => "The Strict executable runs without PowerShell.",
        CompileOutcome.Mixed when _kind == PowerShellCompilationArtifactKind.BinaryModule =>
            "Hybrid compiles eligible functions to .NET. The importing PowerShell session hosts the module.",
        CompileOutcome.Mixed when _kind == PowerShellCompilationArtifactKind.Library =>
            "Hybrid produces a .NET library containing eligible methods. Check Functions for omissions.",
        CompileOutcome.Mixed => "Hybrid compiles eligible code to .NET. The executable includes PowerShell for hosted operations.",
        CompileOutcome.Packaged when _kind == PowerShellCompilationArtifactKind.BinaryModule =>
            "This module runs in the importing PowerShell session. No complete function compiles to .NET.",
        CompileOutcome.Packaged when _kind == PowerShellCompilationArtifactKind.Library =>
            "No complete method was selected for .NET emission. Check Functions for details.",
        CompileOutcome.Packaged => "The executable includes the script and the PowerShell runtime.",
        _ => $"{Title} can’t build this input yet. See Problems for details."
    };

    /// <summary>What the mode does, in plain words.</summary>
    public string Description => Mode switch
    {
        PowerShellCompilationMode.Strict => "Everything as .NET code",
        PowerShellCompilationMode.Hybrid => ".NET where it can, PowerShell for the rest",
        _ => "The script as it is, with PowerShell"
    };

    /// <summary>True for the engine's suggested mode.</summary>
    public bool IsRecommended { get; }

    /// <summary>True when this stop is the chosen mode.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    /// <summary>True when the mode cannot build this input.</summary>
    public bool IsBlocked => Check.Outcome == CompileOutcome.Blocked;

    /// <summary>True when everything compiles to typed code.</summary>
    public bool IsNative => Check.Outcome == CompileOutcome.Native;

    /// <summary>True when part of the input compiles to typed code.</summary>
    public bool IsMixed => Check.Outcome == CompileOutcome.Mixed;

    /// <summary>True when the input runs on the PowerShell runtime.</summary>
    public bool IsPackaged => Check.Outcome == CompileOutcome.Packaged;

    private int ErrorCount => Check.Diagnostics.Count(static diagnostic => diagnostic.Severity == CompileSeverity.Error);
}

/// <summary>A finding shown in the problems list.</summary>
public sealed class DiagnosticItemViewModel
{
    /// <summary>Creates an item.</summary>
    public DiagnosticItemViewModel(CompileDiagnostic diagnostic) => Diagnostic = diagnostic;

    /// <summary>The finding.</summary>
    public CompileDiagnostic Diagnostic { get; }

    /// <summary>Message text.</summary>
    public string Message => CompilerMessages.Describe(Diagnostic.Message);

    /// <summary>Original compiler messages, with every affected location retained.</summary>
    public string Details { get; private init; } = string.Empty;

    /// <summary>Whether the group has additional evidence.</summary>
    public bool HasDetails => Details.Length > 0;

    /// <summary>Label for the original compiler evidence.</summary>
    public string DetailsLabel { get; private init; } = "Compiler details";

    internal static IEnumerable<DiagnosticItemViewModel> Group(IEnumerable<CompileDiagnostic> diagnostics)
    {
        // Only combine identical causes. A second finding on the same line may be independent.
        foreach (var group in diagnostics.GroupBy(static d => (d.Severity, d.Code, d.FeatureId, d.Message, d.Fix))
                     .OrderByDescending(static group => group.Key.Severity)
                     .ThenBy(static group => group.Key.FeatureId == "semantic.lowering.missing")
                     .ThenByDescending(static group => group.Count()))
        {
            var first = group.First();
            var items = group.ToArray();
            if (items.Length == 1 && CompilerMessages.Describe(first.Message) == first.Message)
            {
                yield return new DiagnosticItemViewModel(first);
                continue;
            }

            var locations = items.Select(static item => $"{item.FilePath} ({item.Line},{item.Column})").Distinct();
            yield return new DiagnosticItemViewModel(first)
            {
                Details = string.Join(Environment.NewLine, locations.Prepend(first.Message)),
                DetailsLabel = items.Length == 1 ? "Compiler details" : $"Compiler details · {items.Length} occurrences"
            };
        }
    }

    /// <summary>Suggested correction, when the compiler provides one.</summary>
    public string Fix => Diagnostic.Fix;

    /// <summary>Whether the finding has a suggested correction.</summary>
    public bool HasFix => !string.IsNullOrEmpty(Fix);

    /// <summary>File and line.</summary>
    public string Location => Diagnostic.Location;

    /// <summary>True when the finding has a location.</summary>
    public bool HasLocation => !string.IsNullOrEmpty(Diagnostic.Location);

    /// <summary>Compiler code, for searching docs.</summary>
    public string Code => string.IsNullOrEmpty(Diagnostic.FeatureId) ? Diagnostic.Code : Diagnostic.FeatureId;

    /// <summary>Severity label.</summary>
    public string SeverityText => Diagnostic.Severity switch
    {
        CompileSeverity.Error => "Error",
        CompileSeverity.Warning => "Warning",
        _ => "Note"
    };

    /// <summary>True for errors.</summary>
    public bool IsError => Diagnostic.Severity == CompileSeverity.Error;

    /// <summary>True for warnings.</summary>
    public bool IsWarning => Diagnostic.Severity == CompileSeverity.Warning;

    /// <summary>True for notes.</summary>
    public bool IsNote => Diagnostic.Severity == CompileSeverity.Info;
}

/// <summary>One build output line.</summary>
public sealed class LogLineViewModel
{
    /// <summary>Creates a line.</summary>
    public LogLineViewModel(string text, CompileSeverity severity)
    {
        Text = text;
        Severity = severity;
    }

    /// <summary>Line text.</summary>
    public string Text { get; }

    /// <summary>Line severity.</summary>
    public CompileSeverity Severity { get; }

    /// <summary>True for error lines.</summary>
    public bool IsError => Severity == CompileSeverity.Error;

    /// <summary>True for warning lines.</summary>
    public bool IsWarning => Severity == CompileSeverity.Warning;
}
