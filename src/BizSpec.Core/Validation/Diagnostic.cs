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
    string Message) : IComparable<Diagnostic>
{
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

    public ValidationResult(BizSpecModel? model, IEnumerable<Diagnostic> diagnostics)
    {
        Model = model;
        var sorted = diagnostics.Order().ToList();
        Diagnostics = sorted;
        Errors = sorted.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Warnings = sorted.Where(d => d.Severity == DiagnosticSeverity.Warning).ToList();
        Infos = sorted.Where(d => d.Severity == DiagnosticSeverity.Info).ToList();
    }
}
