using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed partial class ModelValidator
{
    private static void ValidateScreenSpecs(
        UserInterface ui,
        HashSet<string> screenIds,
        Dictionary<string, Screen> screensById,
        Dictionary<string, ScreenTransition> transitions,
        Dictionary<string, List<ScreenTransition>> transitionsByFrom,
        Dictionary<string, BusinessObject> objectsById,
        Dictionary<string, HashSet<string>> attrNamesCache,
        List<Diagnostic> diagnostics)
    {
        var specIds = new HashSet<string>(ui.ScreenSpecs.Count, StringComparer.Ordinal);
        var operatedCommon = new HashSet<string>(StringComparer.Ordinal);
        foreach (var spec in ui.ScreenSpecs)
        {
            var file = spec.SourceFile;
            if (!specIds.Add(spec.Id))
            {
                Error(diagnostics, file, "id", $"画面 '{spec.Id}' の画面仕様が重複しています。");
                continue;
            }
            if (!screenIds.Contains(spec.Id))
            {
                Error(diagnostics, file, "id", $"画面仕様 '{spec.Id}' に対応する画面がユーザーインターフェース '{ui.Id}' にありません。");
            }

            var screenName = screensById.TryGetValue(spec.Id, out var screenObj) ? screenObj.Name : spec.Id;
            var screenRoute = $"/systems/{ui.SystemId}/ui/{ui.Id}/screens/{spec.Id}";
            var screenLabel = $"画面仕様「{screenName}」";

            var messageIds = new HashSet<string>(spec.Messages.Count, StringComparer.Ordinal);
            foreach (var message in spec.Messages)
            {
                if (!messageIds.Add(message.Id))
                {
                    Error(diagnostics, file, $"message:{message.Id}", $"メッセージ ID '{message.Id}' が重複しています。");
                }
            }

            var itemIds = new HashSet<string>(StringComparer.Ordinal);
            var operated = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in FlattenItems(spec.Items))
            {
                var element = $"item:{item.Id}";
                if (!itemIds.Add(item.Id))
                {
                    Error(diagnostics, file, element, $"画面項目 ID '{item.Id}' が重複しています。");
                }
                if (!string.IsNullOrEmpty(item.Object))
                {
                    if (!objectsById.TryGetValue(item.Object, out var obj))
                    {
                        Error(diagnostics, file, element, $"未定義のビジネスオブジェクト '{item.Object}' を参照しています。");
                    }
                    else if (!string.IsNullOrEmpty(item.Attribute) && !GetAttributeNames(obj, objectsById, attrNamesCache).Contains(item.Attribute))
                    {
                        Error(diagnostics, file, element, $"ビジネスオブジェクト '{item.Object}' に属性 '{item.Attribute}' がありません。");
                    }
                }
                var validationIds = new HashSet<string>(item.Validations.Count, StringComparer.Ordinal);
                foreach (var validation in item.Validations)
                {
                    if (!validationIds.Add(validation.Id))
                    {
                        Error(diagnostics, file, element, $"入力チェック ID '{validation.Id}' が重複しています。");
                    }
                    if (!string.IsNullOrEmpty(validation.Message) && !messageIds.Contains(validation.Message))
                    {
                        Error(diagnostics, file, element, $"未定義のメッセージ '{validation.Message}' を参照しています。");
                    }
                }
                foreach (var trId in item.Transitions)
                {
                    operated.Add(trId);
                    if (!transitions.TryGetValue(trId, out var tr))
                    {
                        Error(diagnostics, file, element, $"ユーザーインターフェース '{ui.Id}' に未定義の画面遷移 '{trId}' を参照しています。");
                    }
                    else if (tr.From != "*" && !string.Equals(tr.From, spec.Id, StringComparison.Ordinal))
                    {
                        Error(diagnostics, file, element, $"画面遷移 '{trId}' の遷移元は画面 '{spec.Id}' ではありません。");
                    }
                    else if (tr.From == "*")
                    {
                        operatedCommon.Add(trId);
                    }
                }
                if (item.Kind == "action")
                {
                    if (item.Transitions.Count == 0 && string.IsNullOrWhiteSpace(item.NoTransition))
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticSeverity.Warning,
                            file,
                            element,
                            $"操作の画面項目 '{item.Id}' が画面遷移を指していません。画面遷移を指定するか、no_transition に理由を記述してください。",
                            UiMessage: $"操作項目「{item.Name}」に画面遷移が設定されていません。画面遷移を紐付けるか、画面遷移を起こさない理由を記述してください。",
                            TargetRoute: screenRoute,
                            TargetLabel: screenLabel,
                            TargetAnchor: $"item-{item.Id}"));
                    }
                    else if (item.Transitions.Count > 0 && !string.IsNullOrWhiteSpace(item.NoTransition))
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticSeverity.Warning,
                            file,
                            element,
                            $"操作の画面項目 '{item.Id}' は画面遷移を指しているため、no_transition を削除できます。",
                            UiMessage: $"操作項目「{item.Name}」には画面遷移が設定されているため、画面遷移を起こさない理由の記述は不要です。",
                            TargetRoute: screenRoute,
                            TargetLabel: screenLabel,
                            TargetAnchor: $"item-{item.Id}"));
                    }
                }
            }

            // 画面から出る画面遷移ごとに、操作の画面項目との対応または対象外理由（no_operation_item）を決定論的に検査する（ADR-60）
            if (transitionsByFrom.TryGetValue(spec.Id, out var outgoing))
            {
                foreach (var tr in outgoing)
                {
                    var hasOp = operated.Contains(tr.Id);
                    var hasReason = !string.IsNullOrWhiteSpace(tr.NoOperationItem);
                    if (!hasOp && !hasReason)
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticSeverity.Warning,
                            file,
                            $"transition:{tr.Id}",
                            $"画面 '{spec.Id}' から出る画面遷移 '{tr.Id}' を起こす操作の画面項目がありません。操作の画面項目を紐付けるか、画面遷移に no_operation_item で理由を記述してください。",
                            UiMessage: $"画面遷移「{tr.Event}」に対応する操作の画面項目が未設定です。操作の画面項目を紐付けるか、画面項目を持たない理由を記述してください。",
                            TargetRoute: screenRoute,
                            TargetLabel: screenLabel,
                            TargetAnchor: $"op-{tr.Id}"));
                    }
                    else if (hasOp && hasReason)
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticSeverity.Warning,
                            ui.SourceFile,
                            $"transition:{tr.Id}",
                            $"画面遷移 '{tr.Id}' には操作の画面項目があるため、no_operation_item を削除できます。",
                            UiMessage: $"画面遷移「{tr.Event}」には操作の画面項目が設定されているため、画面項目を持たない理由の記述は不要です。",
                            TargetRoute: screenRoute,
                            TargetLabel: screenLabel,
                            TargetAnchor: $"op-{tr.Id}"));
                    }
                }
            }
        }

        if (transitionsByFrom.TryGetValue("*", out var commonTransitions))
        {
            foreach (var tr in commonTransitions)
            {
                if (operatedCommon.Contains(tr.Id) && !string.IsNullOrWhiteSpace(tr.NoOperationItem))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        ui.SourceFile,
                        $"transition:{tr.Id}",
                        $"画面遷移 '{tr.Id}' には操作の画面項目があるため、no_operation_item を削除できます。",
                        UiMessage: $"全画面共通の画面遷移「{tr.Event}」には操作の画面項目が設定されているため、画面項目を持たない理由の記述は不要です。",
                        TargetRoute: $"/systems/{ui.SystemId}/ui/{ui.Id}",
                        TargetLabel: $"画面遷移「{ui.Name}」"));
                }
            }
        }
    }

    public static IEnumerable<ScreenItem> FlattenItems(IEnumerable<ScreenItem> items)
    {
        var list = new List<ScreenItem>();
        CollectItems(items, list);
        return list;
    }

    private static void CollectItems(IEnumerable<ScreenItem> items, List<ScreenItem> output)
    {
        foreach (var item in items)
        {
            output.Add(item);
            if (item.Items.Count > 0)
            {
                CollectItems(item.Items, output);
            }
        }
    }
}
