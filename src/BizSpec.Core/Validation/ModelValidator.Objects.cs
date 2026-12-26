using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed partial class ModelValidator
{
    private static (HashSet<string> Ids, ILookup<string, string> Children) ValidateObjects(
        ModelAnalysisContext context, List<Diagnostic> diagnostics)
    {
        var model = context.Model;
        var objects = new HashSet<string>(model.Objects.Count, StringComparer.Ordinal);
        var objectsById = context.ObjectsById;
        foreach (var obj in model.Objects)
        {
            if (string.IsNullOrWhiteSpace(obj.Id))
            {
                Error(diagnostics, obj.SourceFile, "objects", "ビジネスオブジェクト ID が空です。");
                continue;
            }
            if (string.IsNullOrWhiteSpace(obj.Name))
            {
                Error(diagnostics, obj.SourceFile, $"object:{obj.Id}", "ビジネスオブジェクト名（name）が空です。");
            }
            if (!objects.Add(obj.Id))
            {
                Error(diagnostics, obj.SourceFile, $"object:{obj.Id}", $"ビジネスオブジェクト ID '{obj.Id}' が重複しています。");
                continue;
            }
        }

        var children = objectsById.Values.Where(obj => !string.IsNullOrEmpty(obj.Extends))
            .ToLookup(obj => obj.Extends!, obj => obj.Id, StringComparer.Ordinal);
        var cyclic = FindCyclicInheritance(objectsById, children);
        foreach (var obj in model.Objects)
        {
            var attrNames = obj.Attributes.Count > 1 ? new HashSet<string>(obj.Attributes.Count, StringComparer.Ordinal) : null;
            foreach (var attr in obj.Attributes)
            {
                if (string.IsNullOrWhiteSpace(attr.Name))
                {
                    Error(diagnostics, obj.SourceFile, $"object:{obj.Id}.attributes", "属性名が空です。");
                }
                else if (attrNames is not null && !attrNames.Add(attr.Name))
                {
                    Error(diagnostics, obj.SourceFile, $"object:{obj.Id}.attributes", $"属性名 '{attr.Name}' が重複しています。");
                }
            }

            if (!string.IsNullOrWhiteSpace(obj.Extends))
            {
                if (string.Equals(obj.Extends, obj.Id, StringComparison.Ordinal))
                {
                    Error(diagnostics, obj.SourceFile, $"object:{obj.Id}.extends", $"ビジネスオブジェクト '{obj.Id}' が自分自身を継承しています。");
                }
                else if (!objectsById.ContainsKey(obj.Extends))
                {
                    Error(diagnostics, obj.SourceFile, $"object:{obj.Id}.extends", $"未定義の親ビジネスオブジェクト '{obj.Extends}' を継承しています。");
                }
                else if (cyclic.Contains(obj.Id))
                {
                    Error(diagnostics, obj.SourceFile, $"object:{obj.Id}.extends", $"ビジネスオブジェクト '{obj.Id}' の継承関係が循環しています。");
                }
            }

            foreach (var rel in obj.Relations)
            {
                var kind = string.IsNullOrWhiteSpace(rel.Kind) ? "association" : rel.Kind;
                if (!ValidRelationKinds.Contains(kind))
                {
                    Error(diagnostics, obj.SourceFile, $"object:{obj.Id}.relations", $"関係種別 '{kind}' は無効です（association / composition / aggregation / dependency）。");
                }
                if (string.IsNullOrWhiteSpace(rel.To) || !objectsById.ContainsKey(rel.To))
                {
                    Error(diagnostics, obj.SourceFile, $"object:{obj.Id}.relations", $"未定義のビジネスオブジェクト '{rel.To}' への関係を指定しています。");
                }
            }
        }
        return (objects, children);
    }

    // 親をたどって循環に入るのは、根から子へたどれないオブジェクトだけ。未定義の親は別に診断する。
    private static HashSet<string> FindCyclicInheritance(
        Dictionary<string, BusinessObject> objectsById, ILookup<string, string> children)
    {
        var remaining = new HashSet<string>(StringComparer.Ordinal);
        var roots = new Queue<string>();
        foreach (var obj in objectsById.Values)
        {
            if (string.IsNullOrWhiteSpace(obj.Extends) || !objectsById.ContainsKey(obj.Extends))
                roots.Enqueue(obj.Id);
            else
                remaining.Add(obj.Id);
        }
        while (roots.TryDequeue(out var id))
        {
            foreach (var child in children[id])
                if (remaining.Remove(child)) roots.Enqueue(child);
        }
        return remaining;
    }

    private static void ReportUnusedBusinessObjects(
        ModelAnalysisContext context,
        ILookup<string, string> children,
        List<Diagnostic> diagnostics)
    {
        var model = context.Model;
        var objectsById = context.ObjectsById;
        var used = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        void MarkUsed(string? id)
        {
            if (!string.IsNullOrEmpty(id) && objectsById.ContainsKey(id) && used.Add(id))
            {
                queue.Enqueue(id);
            }
        }

        foreach (var task in model.Tasks)
        {
            foreach (var objRef in task.Objects) MarkUsed(objRef.Object);
        }
        foreach (var suc in model.SystemUseCases)
        {
            foreach (var objRef in suc.Objects) MarkUsed(objRef.Object);
        }
        foreach (var ui in model.UserInterfaces)
        {
            foreach (var spec in context.GetUiGraph(ui).SpecIndexByScreenId.Values)
            {
                foreach (var item in spec.ItemsById.Values)
                {
                    MarkUsed(item.Object);
                }
            }
        }

        // 参照されているビジネスオブジェクトから composition（所有）と extends（継承）でつながる対象も使用中とみなす
        while (queue.TryDequeue(out var cur))
        {
            var obj = objectsById[cur];
            MarkUsed(obj.Extends);
            foreach (var rel in obj.Relations)
            {
                if (string.Equals(rel.Kind, "composition", StringComparison.Ordinal))
                {
                    MarkUsed(rel.To);
                }
            }
            foreach (var childId in children[cur]) MarkUsed(childId);
        }

        foreach (var obj in model.Objects)
        {
            if (string.IsNullOrWhiteSpace(obj.Id)) continue;
            if (string.Equals(obj.Stereotype, "abstract", StringComparison.OrdinalIgnoreCase)) continue;
            if (used.Contains(obj.Id)) continue;

            diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Info,
                obj.SourceFile,
                $"object:{obj.Id}",
                $"ビジネスオブジェクト '{obj.Id}' はどの作業・システムユースケース・画面項目からも参照されていません。",
                UiMessage: $"ビジネスオブジェクト「{obj.Name}」はどの作業・システムユースケース・画面項目からも参照されていません。",
                TargetRoute: $"/business/objects/{obj.Id}",
                TargetLabel: $"ビジネスオブジェクト「{obj.Name}」"));
        }
    }

    private static HashSet<string> GetAttributeNames(
        BusinessObject obj,
        Dictionary<string, BusinessObject> objectsById,
        Dictionary<string, HashSet<string>> cache)
    {
        if (cache.TryGetValue(obj.Id, out var cached)) return cached;
        var names = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (var cur = obj; cur is not null && visited.Add(cur.Id);
             cur = !string.IsNullOrEmpty(cur.Extends) && objectsById.TryGetValue(cur.Extends, out var parent) ? parent : null)
        {
            foreach (var attr in cur.Attributes)
            {
                names.Add(attr.Name);
            }
        }
        cache[obj.Id] = names;
        return names;
    }
}
