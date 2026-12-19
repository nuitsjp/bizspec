using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed partial class ModelValidator
{
    private static readonly HashSet<string> ValidTaskKinds = ["user", "service", "manual"];
    private static readonly HashSet<string> ValidAccessKinds = ["create", "read", "update"];
    private static readonly HashSet<string> ValidRelationKinds = ["association", "composition", "aggregation", "dependency"];
    private static readonly HashSet<string> ValidBucNodeKinds = ["start", "end", "fork", "join", "task"];
    private static readonly HashSet<string> ValidServiceNodeKinds = ["start", "end", "action", "decision", "merge"];
    private static readonly HashSet<string> ValidSucKinds = ["service", "user"];

    public ValidationResult Validate(BizSpecModel? model, IEnumerable<Diagnostic>? loadDiagnostics = null)
    {
        var diagnostics = loadDiagnostics?.ToList() ?? [];
        if (model is null) return new ValidationResult(null, diagnostics);

        return ValidateModel(model, diagnostics);
    }

    private static ValidationResult ValidateModel(BizSpecModel model, List<Diagnostic> diagnostics)
    {
        var context = new ModelAnalysisContext(model);
        ValidateManifest(model, diagnostics);
        var actors = ValidateActors(model, diagnostics);
        var (objects, children) = ValidateObjects(context, diagnostics);
        var tasks = ValidateTasks(context, actors, objects, diagnostics);
        ValidateBusinessUseCases(context, tasks, diagnostics);
        var interfaces = ValidateUserInterfaces(context, diagnostics);
        ValidateSystemUseCases(context, tasks, interfaces, objects, diagnostics);

        ValidateScreenLayout(model, diagnostics);
        if (model.ClassDiagramLayout is not null)
            ValidateClassDiagramLayout(model.ClassDiagramLayout, model.Objects, context.ObjectsById, diagnostics);
        ValidateBpmn(context, tasks.ById, diagnostics);
        ValidateUiExclusions(context, interfaces, diagnostics);
        TestCatalog.ValidateIds(context.Tests, diagnostics);
        if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)) return new ValidationResult(null, diagnostics);

        ReportUnusedTransitions(context, diagnostics);
        ReportRedundantInputExclusions(model, interfaces, diagnostics);
        ReportRedundantRuleExclusions(context, tasks, diagnostics);
        ReportUnusedBusinessObjects(model, context.ObjectsById, children, diagnostics);
        return new ValidationResult(model, diagnostics, context);
    }

    private static void ValidateManifest(BizSpecModel model, List<Diagnostic> diagnostics)
    {
        var manifestFile = string.IsNullOrWhiteSpace(model.Manifest.SourceFile) ? "bizspec.yaml" : model.Manifest.SourceFile;
        if (string.IsNullOrWhiteSpace(model.Manifest.SchemaVersion))
        {
            Error(diagnostics, manifestFile, "schema_version", "schema_version が空です。");
        }
        else if (!string.Equals(model.Manifest.SchemaVersion, "0.1", StringComparison.Ordinal))
        {
            Error(diagnostics, manifestFile, "schema_version", $"schema_version '{model.Manifest.SchemaVersion}' は未対応です。対応するバージョンは 0.1 です。");
        }

        if (string.IsNullOrWhiteSpace(model.Manifest.Name))
        {
            Error(diagnostics, manifestFile, "name", "プロダクト名（name）が空です。");
        }
    }

    private static Dictionary<string, Actor> ValidateActors(BizSpecModel model, List<Diagnostic> diagnostics)
    {
        var actors = new Dictionary<string, Actor>(model.Actors.Count, StringComparer.Ordinal);
        foreach (var actor in model.Actors)
        {
            if (string.IsNullOrWhiteSpace(actor.Id))
            {
                Error(diagnostics, actor.SourceFile, "actors", "アクター ID が空です。");
                continue;
            }
            if (string.IsNullOrWhiteSpace(actor.Name))
            {
                Error(diagnostics, actor.SourceFile, $"actor:{actor.Id}", "アクター名（name）が空です。");
            }
            if (!actors.TryAdd(actor.Id, actor))
            {
                Error(diagnostics, actor.SourceFile, $"actor:{actor.Id}", $"アクター ID '{actor.Id}' が重複しています。");
            }
        }
        return actors;
    }

    private static void ValidatePostconditions(List<Postcondition> conditions, string file, string element,
        List<Diagnostic> diagnostics)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var condition in conditions)
            if (string.IsNullOrWhiteSpace(condition.Id) || !ids.Add(condition.Id))
                Error(diagnostics, file, element, $"事後条件 ID '{condition.Id}' が空または重複しています。");
    }

    private static void Error(List<Diagnostic> diagnostics, string file, string element, string message) =>
        diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, file, element, message));
}
