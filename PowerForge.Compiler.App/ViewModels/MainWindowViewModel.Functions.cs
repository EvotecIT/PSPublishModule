using PowerForge.Compiler.App.Engine;

namespace PowerForge.Compiler.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private CompilationInsights? _reviewedInsights;
    private string _unitFilter = string.Empty;

    private CompilationInsights Insights => _reviewedInsights ?? SelectedMode?.Check.Insights ?? CompilationInsights.Empty;

    /// <summary>Shows a separate successful check without changing the user's selection.</summary>
    public bool CanUseWholeFolder => _wholeFolderProof is { } proof && SameRules(proof, CurrentFileRules);

    private FileRules? _wholeFolderProof;

    private void FileRulesChanged()
    {
        InvalidateReview();
        OnPropertyChanged(nameof(CanUseWholeFolder));
    }

    /// <summary>Search term for the file, function or execution route.</summary>
    public string UnitFilter
    {
        get => _unitFilter;
        set
        {
            if (Set(ref _unitFilter, value ?? string.Empty)) RefreshUnits();
        }
    }

    /// <summary>Compiler decisions matching the search.</summary>
    public IReadOnlyList<UnitDecision> MatchingUnits { get; private set; } = Array.Empty<UnitDecision>();

    /// <summary>The search result count and scope of analysis.</summary>
    public string UnitSummary => Insights.Units.Count == 0 ? "No function or script decisions available."
        : $"{AnalysisScope} · {MatchingUnits.Count} of {Insights.Units.Count} functions and script bodies";

    private string AnalysisScope => _reviewedInsights is null ? "Mode preview" : HasReview ? "Reviewed target" : "Blocked target";

    /// <summary>Performance guidance supplied by the compiler.</summary>
    public string Advice => Insights.Advice;

    private void RefreshUnits()
    {
        var query = UnitFilter.Trim();
        MatchingUnits = query.Length == 0 ? Insights.Units : Insights.Units.Where(unit =>
            unit.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            unit.Location.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            unit.Route.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        OnPropertyChanged(nameof(MatchingUnits));
        OnPropertyChanged(nameof(UnitSummary));
        OnPropertyChanged(nameof(Advice));
    }

    private void SetDiagnostics(IEnumerable<CompileDiagnostic> diagnostics)
    {
        Diagnostics.Clear();
        foreach (var group in DiagnosticItemViewModel.Group(diagnostics)) Diagnostics.Add(group);
    }
}
