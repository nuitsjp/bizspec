using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed partial class ModelValidator
{
    private static void ValidateScreenLayout(BizSpecModel model, List<Diagnostic> diagnostics)
    {
        if (model.ScreenLayout is not { } layout) return;

        var targets = new Dictionary<(string System, string Ui, string Screen, string Item), bool>();
        foreach (var system in model.Systems)
        foreach (var ui in system.UserInterfaces)
        foreach (var screen in ui.ScreenSpecs)
        foreach (var item in FlattenItems(screen.Items))
            targets.TryAdd((system.Id, ui.Id, screen.Id, item.Id), !string.IsNullOrWhiteSpace(screen.Image));

        var seen = new HashSet<(string, string, string, string)>();
        for (var i = 0; i < layout.Items.Count; i++)
        {
            var position = layout.Items[i];
            var key = (position.System, position.Ui, position.Screen, position.Item);
            if (!targets.TryGetValue(key, out var hasImage))
                Report(i, $"画面項目 '{position.System}/{position.Ui}/{position.Screen}/{position.Item}' が見つかりません。");
            else if (!hasImage)
                Report(i, "項目の位置を指定するには、画面仕様で画像を指定してください。");

            if (!seen.Add(key))
                Report(i, "この画面項目の位置が重複しています。");
        }

        void Report(int index, string message) =>
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, "layouts/screens.yaml", $"items[{index}]", message));
    }
}
