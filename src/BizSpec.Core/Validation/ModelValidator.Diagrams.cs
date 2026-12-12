using BizSpec.Bpmn;
using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed partial class ModelValidator
{
    private static void ValidateBpmn(
        ModelAnalysisContext context,
        Dictionary<string, BusinessTask> tasks, List<Diagnostic> diagnostics)
    {
        const string file = "layouts/bpmn.yaml";
        var model = context.Model;
        var diagrams = new Dictionary<string, BpmnDiagram>(StringComparer.Ordinal);
        foreach (var definitions in model.BpmnModels)
        {
            var source = $"business/bpmn/{definitions.Id}.yaml";
            var issues = BpmnValidator.Validate(definitions);
            if (issues.Count == 0)
            {
                BpmnDocument document;
                try
                {
                    document = context.GetBpmnDocument(definitions);
                }
                catch (InvalidDataException ex)
                {
                    diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, source, definitions.Id, ex.Message,
                        TargetRoute: $"/business/bpmn/{definitions.Id}", TargetLabel: definitions.Name));
                    continue;
                }
                issues = BpmnValidator.Validate(document);
                foreach (var diagram in document.Diagrams)
                    diagrams[$"diagrams/{definitions.Id}/{diagram.Root}"] = diagram;
                foreach (var issue in issues)
                {
                    var diagram = document.Diagrams.FirstOrDefault(d =>
                    {
                        var pins = model.BpmnLayout?.Views.GetValueOrDefault($"diagrams/{definitions.Id}/{d.Root}");
                        return pins is not null && (pins.Nodes.ContainsKey(issue.Element) || pins.Edges.ContainsKey(issue.Element));
                    });
                    var path = diagram is null ? source : file;
                    var key = diagram is null ? issue.Element : $"views.diagrams/{definitions.Id}/{diagram.Root}.{issue.Element}";
                    diagnostics.Add(new Diagnostic(diagram is null ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                        path, key, issue.Message, TargetRoute: $"/business/bpmn/{definitions.Id}", TargetLabel: definitions.Name));
                }
                continue;
            }
            foreach (var issue in issues)
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, source, issue.Element, issue.Message,
                    TargetRoute: $"/business/bpmn/{definitions.Id}", TargetLabel: definitions.Name));
        }
        if (model.BpmnLayout is not { } layout) return;
        var byId = model.BusinessUseCases.ToFirstById(b => b.Id);
        foreach (var (key, view) in layout.Views)
        {
            var id = key[(key.IndexOf('/') + 1)..];
            if (diagrams.TryGetValue(key, out var diagram))
            {
                Check(diagram.Name, "nodes", view.Nodes.Keys, diagram.Shapes.Select(s => s.Element), "図形");
                Check(diagram.Name, "edges", view.Edges.Keys, diagram.Edges.Select(e => e.Element), "線");
                Check(diagram.Name, "nodes", view.Nodes.Where(x => x.Value.Expanded.HasValue && diagram.Shapes.Any(s => s.Element == x.Key))
                    .Select(x => x.Key), diagram.Shapes.Where(s => s.Expanded.HasValue).Select(s => s.Element), "展開できるサブプロセス");
            }
            else if (key.StartsWith("use-cases/", StringComparison.Ordinal) && byId.TryGetValue(id, out var buc))
            {
                Check(buc.Name, "nodes", view.Nodes.Keys, buc.Nodes.Select(n => n.Id), "節点");
                Check(buc.Name, "edges", view.Edges.Keys, buc.Transitions.Select(t => t.Id), "遷移");
                Check(buc.Name, "gateways", view.Gateways.Keys, buc.Nodes
                    .Where(n => n.Task is not null && tasks.TryGetValue(n.Task, out var task) && task.Outcomes.Count > 1
                        || n.Kind == "fork" && buc.Transitions.Count(t => t.To == n.Id) > 1)
                    .Select(n => n.Id), "作業結果または並行分岐の前に補う排他ゲートウェイ");
            }
            else if (key.StartsWith("tasks/", StringComparison.Ordinal) &&
                     tasks.TryGetValue(id, out var task) && task.Process is { } process)
            {
                Check(task.Name, "nodes", view.Nodes.Keys, process.Nodes.Select(n => n.Id), "節点");
                Check(task.Name, "edges", view.Edges.Keys, process.Transitions.Select(t => t.Id), "遷移");
                Check(task.Name, "gateways", view.Gateways.Keys, [], "作業結果の排他ゲートウェイ");
            }
            else
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Warning, file, $"views.{key}",
                    $"配置を指定した BPMN 図 '{key}' がありません。",
                    UiMessage: "配置を指定した BPMN 図がありません。",
                    TargetRoute: "/business", TargetLabel: "業務"));
            }

            void Check(string name, string group, IEnumerable<string> keys, IEnumerable<string> valid, string kind)
            {
                foreach (var missing in keys.Except(valid, StringComparer.Ordinal))
                    diagnostics.Add(new Diagnostic(DiagnosticSeverity.Warning, file, $"views.{key}.{group}.{missing}",
                        $"「{name}」に配置を指定した{kind} '{missing}' がありません。",
                        UiMessage: $"「{name}」に配置を指定した{kind}がありません。",
                        TargetRoute: diagram is null ? $"/business/{key}" : $"/business/bpmn/{id.Split('/')[0]}", TargetLabel: name));
            }
        }
    }

    private static void ValidateClassDiagramLayout(
        ClassDiagramLayout layout,
        IReadOnlyList<BusinessObject> allObjects,
        Dictionary<string, BusinessObject> objectsById,
        List<Diagnostic> diagnostics)
    {
        const string file = "layouts/class-diagram.yaml";
        const string layoutRoute = "/business/objects";
        const string layoutLabel = "ビジネスオブジェクト（クラス図）";
        static string ViewDisplayLabel(string key) =>
            string.Equals(key, "all", StringComparison.Ordinal) ? "全体"
            : key.StartsWith("group:", StringComparison.Ordinal) ? $"グループ「{key["group:".Length..].Trim()}」"
            : key;

        var validGroups = new HashSet<string>(StringComparer.Ordinal);
        foreach (var obj in allObjects)
        {
            if (!string.IsNullOrWhiteSpace(obj.Group)) validGroups.Add(obj.Group.Trim());
        }

        foreach (var (viewKey, view) in layout.Views)
        {
            var viewLabel = ViewDisplayLabel(viewKey);
            if (viewKey.StartsWith("group:", StringComparison.Ordinal))
            {
                var groupName = viewKey["group:".Length..].Trim();
                if (!validGroups.Contains(groupName))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        file,
                        $"views.{viewKey}",
                        $"レイアウトビュー '{viewKey}' のグループ '{groupName}' に属するビジネスオブジェクトがありません。",
                        UiMessage: $"クラス図の配置定義にあるグループ「{groupName}」に属するビジネスオブジェクトがありません。",
                        TargetRoute: layoutRoute,
                        TargetLabel: layoutLabel));
                }
            }

            foreach (var nodeId in view.Nodes.Keys)
            {
                if (!objectsById.ContainsKey(nodeId))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        file,
                        $"views.{viewKey}.nodes.{nodeId}",
                        $"レイアウトに未定義のビジネスオブジェクト '{nodeId}' が含まれています。",
                        UiMessage: $"クラス図（{viewLabel}）の配置定義に、モデルに存在しないビジネスオブジェクト（{nodeId}）が含まれています。",
                        TargetRoute: layoutRoute,
                        TargetLabel: layoutLabel));
                }
            }

            foreach (var parentId in view.Inheritances.Keys)
            {
                if (!objectsById.ContainsKey(parentId))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        file,
                        $"views.{viewKey}.inheritances.{parentId}",
                        $"レイアウトの継承設定に未定義のビジネスオブジェクト '{parentId}' が含まれています。",
                        UiMessage: $"クラス図（{viewLabel}）の継承配線定義に、モデルに存在しないビジネスオブジェクト（{parentId}）が含まれています。",
                        TargetRoute: layoutRoute,
                        TargetLabel: layoutLabel));
                }
            }

            for (var i = 0; i < view.Edges.Count; i++)
            {
                var edge = view.Edges[i];
                if (!objectsById.ContainsKey(edge.From))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        file,
                        $"views.{viewKey}.edges[{i}]",
                        $"レイアウトの関係線に未定義のビジネスオブジェクト '{edge.From}' が含まれています。",
                        UiMessage: $"クラス図（{viewLabel}）の関係線定義に、モデルに存在しないビジネスオブジェクト（{edge.From}）が含まれています。",
                        TargetRoute: layoutRoute,
                        TargetLabel: layoutLabel));
                }
                if (!objectsById.ContainsKey(edge.To))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        file,
                        $"views.{viewKey}.edges[{i}]",
                        $"レイアウトの関係線に未定義のビジネスオブジェクト '{edge.To}' が含まれています。",
                        UiMessage: $"クラス図（{viewLabel}）の関係線定義に、モデルに存在しないビジネスオブジェクト（{edge.To}）が含まれています。",
                        TargetRoute: layoutRoute,
                        TargetLabel: layoutLabel));
                }
            }
        }
    }
}
