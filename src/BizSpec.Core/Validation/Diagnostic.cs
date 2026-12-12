using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public enum DiagnosticSeverity
{
    Error,
    Warning,
    Info,
}

public sealed record Diagnostic(
    DiagnosticSeverity Severity,
    string FilePath,
    string Element,
    string Message,
    string? UiMessage = null,
    string? TargetRoute = null,
    string? TargetLabel = null,
    string? TargetAnchor = null) : IComparable<Diagnostic>
{
    public string DisplayMessage => string.IsNullOrWhiteSpace(UiMessage) ? Message : UiMessage;

    public int CompareTo(Diagnostic? other)
    {
        if (other is null) return 1;
        var cmp = Severity.CompareTo(other.Severity);
        if (cmp != 0) return cmp;
        cmp = StringComparer.Ordinal.Compare(FilePath, other.FilePath);
        if (cmp != 0) return cmp;
        cmp = StringComparer.Ordinal.Compare(Element, other.Element);
        if (cmp != 0) return cmp;
        return StringComparer.Ordinal.Compare(Message, other.Message);
    }

    public override string ToString()
    {
        var tag = Severity switch
        {
            DiagnosticSeverity.Error => "ERROR",
            DiagnosticSeverity.Warning => "WARN",
            _ => "INFO",
        };
        var loc = string.IsNullOrEmpty(Element) ? FilePath : $"{FilePath} ({Element})";
        return $"[{tag}] {loc}: {Message}";
    }
}

public sealed class ValidationResult
{
    public BizSpecModel? Model { get; }
    public IReadOnlyList<Diagnostic> Diagnostics { get; }
    public IReadOnlyList<Diagnostic> Errors { get; }
    public IReadOnlyList<Diagnostic> Warnings { get; }
    public IReadOnlyList<Diagnostic> Infos { get; }
    public bool IsValid => Errors.Count == 0 && Model is not null;

    internal ModelAnalysisContext? Analysis { get; }

    public ValidationResult(BizSpecModel? model, IEnumerable<Diagnostic> diagnostics)
        : this(model, diagnostics, analysis: null)
    {
    }

    internal ValidationResult(BizSpecModel? model, IEnumerable<Diagnostic> diagnostics, ModelAnalysisContext? analysis)
    {
        Model = model;
        Analysis = analysis;
        var sorted = diagnostics.Order().ToList();
        Diagnostics = sorted;
        if (analysis is not null) analysis.Diagnostics = sorted;

        var errors = new List<Diagnostic>();
        var warnings = new List<Diagnostic>();
        var infos = new List<Diagnostic>();
        foreach (var d in sorted)
        {
            switch (d.Severity)
            {
                case DiagnosticSeverity.Error: errors.Add(d); break;
                case DiagnosticSeverity.Warning: warnings.Add(d); break;
                default: infos.Add(d); break;
            }
        }
        Errors = errors;
        Warnings = warnings;
        Infos = infos;
    }

    internal ValidationResult WithModel(BizSpecModel model, IEnumerable<Diagnostic> diagnostics) =>
        new(model, diagnostics, new ModelAnalysisContext(model));
}
