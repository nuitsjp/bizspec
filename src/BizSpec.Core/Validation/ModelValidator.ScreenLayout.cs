using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed partial class ModelValidator
{
    private static void ValidateScreenLayout(ModelAnalysisContext context, List<Diagnostic> diagnostics)
    {
        if (context.Model.ScreenLayout is not { } layout) return;

        var seen = new HashSet<(string, string, string, string)>();
        for (var i = 0; i < layout.Items.Count; i++)
        {
            var position = layout.Items[i];
            var key = (position.System, position.Ui, position.Screen, position.Item);
            if (!context.UserInterfacesById.TryGetValue(position.Ui, out var entry) || entry.System.Id != position.System
                || !context.GetUiGraph(entry.Ui).SpecIndexByScreenId.TryGetValue(position.Screen, out var screen)
                || !screen.ItemsById.ContainsKey(position.Item))
                Report(i, $"画面項目 '{position.System}/{position.Ui}/{position.Screen}/{position.Item}' が見つかりません。");
            else if (string.IsNullOrWhiteSpace(screen.Spec.Image))
                Report(i, "項目の位置を指定するには、画面仕様で画像を指定してください。");

            if (!seen.Add(key))
                Report(i, "この画面項目の位置が重複しています。");
        }

        void Report(int index, string message) =>
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, "layouts/screens.yaml", $"items[{index}]", message));
    }
}
