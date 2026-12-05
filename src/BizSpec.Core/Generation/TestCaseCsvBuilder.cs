using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Core.Generation;

/// <summary>
/// システムシナリオを抽象テストケースとして CSV に書き出す（ADR-48）。
/// 1行が1手順で、手順はシナリオの path の遷移1件に当たる。テストケースの列は各行に繰り返す。
/// </summary>
public static class TestCaseCsvBuilder
{
    public static readonly string[] Headers =
    [
        "テストケースID", "システム", "システムユースケース", "シナリオ", "目的", "事前条件",
        "手順", "画面", "入力値", "操作の画面項目", "アクターの操作・イベント", "期待する応答",
        "期待結果", "終わり方",
    ];

    public static void ExportToFile(BizSpecModel model, string outputFile)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputFile));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(outputFile, Build(model), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public static string Build(BizSpecModel model)
    {
        var sb = new StringBuilder();
        AppendRow(sb, Headers);
        var tasksById = model.Tasks.GroupBy(t => t.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var sys in model.Systems)
        {
            foreach (var suc in sys.SystemUseCases.OrderBy(u => u.Id, StringComparer.Ordinal))
            {
                var outcomes = tasksById.TryGetValue(suc.Refines, out var task) ? task.Outcomes : [];
                var ui = suc.Kind == "user" ? sys.UserInterfaces.FirstOrDefault(u => string.Equals(u.Id, suc.Ui, StringComparison.Ordinal)) : null;
                foreach (var sc in suc.Scenarios)
                {
                    var outcomeName = outcomes.FirstOrDefault(o => string.Equals(o.Id, sc.Outcome, StringComparison.Ordinal))?.Name ?? sc.Outcome;
                    string[] caseColumns =
                    [
                        $"{sys.Id}/{suc.Id}/{sc.Id}", sys.Name, suc.Name, sc.Name, sc.Purpose, string.Join("\n", sc.Preconditions),
                    ];
                    var steps = ui is null ? ServiceSteps(suc, sc) : UserSteps(ui, sc);
                    foreach (var step in steps)
                    {
                        AppendRow(sb, [.. caseColumns, .. step, sc.Expected, $"作業結果「{outcomeName}」"]);
                    }
                }
            }
        }
        return sb.ToString();
    }

    // 画面、入力値、操作の画面項目、アクターの操作・イベント、期待する応答
    private static IEnumerable<string[]> UserSteps(UserInterface ui, SystemScenario sc)
    {
        var screensById = ui.Screens.GroupBy(s => s.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);
        var specsById = ui.ScreenSpecs.GroupBy(s => s.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        string ScreenName(string? id) => id is null ? "任意の画面" : screensById.GetValueOrDefault(id, id);

        foreach (var step in ScenarioInputAnalyzer.ScreenSteps(sc, ui) ?? [])
        {
            var inputs = step.Inputs.Select(x =>
            {
                var value = string.IsNullOrEmpty(x.Value.Value) ? "（未入力）" : x.Value.Value;
                return x.Violates is null ? $"{x.Item.Name}：{value}" : $"{x.Item.Name}：{value}（入力チェック違反：{x.Violates.Rule}）";
            });
            var responses = new List<string>();
            if (!string.IsNullOrWhiteSpace(step.Transition.Effect)) responses.Add(step.Transition.Effect);
            foreach (var x in step.Inputs)
            {
                if (x.Violates?.Message is { Length: > 0 } messageId
                    && specsById.TryGetValue(x.ScreenId, out var spec)
                    && spec.Messages.FirstOrDefault(m => string.Equals(m.Id, messageId, StringComparison.Ordinal)) is { } message)
                {
                    responses.Add($"メッセージ「{message.Text}」を表示する");
                }
            }
            responses.Add(step.StaysOnScreen ? "現在画面を維持" : $"遷移先：{ScreenName(step.Transition.To)}");
            yield return
            [
                (step.Step + 1).ToString(),
                ScreenName(step.ScreenId),
                string.Join("\n", inputs),
                string.Join("、", step.OperationItems.Select(i => i.Name)),
                step.Transition.Event,
                string.Join("\n", responses),
            ];
        }
    }

    private static IEnumerable<string[]> ServiceSteps(SystemUseCase suc, SystemScenario sc)
    {
        var nodes = suc.Nodes.GroupBy(n => n.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var transitions = suc.Transitions.GroupBy(t => t.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        string NodeName(string id) =>
            !nodes.TryGetValue(id, out var n) ? id
            : n.Kind == "start" ? "開始"
            : n.Kind == "end" ? "終了"
            : n.Name ?? n.Id;

        for (var i = 0; i < sc.Path.Count; i++)
        {
            if (!transitions.TryGetValue(sc.Path[i], out var t)) continue;
            var trigger = string.IsNullOrWhiteSpace(t.Guard) ? NodeName(t.From) : $"{NodeName(t.From)} [{t.Guard}]";
            yield return [(i + 1).ToString(), "", "", "", trigger, NodeName(t.To)];
        }
    }

    private static void AppendRow(StringBuilder sb, IEnumerable<string> fields)
    {
        sb.Append(string.Join(",", fields.Select(Escape)));
        sb.Append("\r\n");
    }

    private static string Escape(string field) =>
        field.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? $"\"{field.Replace("\"", "\"\"")}\"" : field;
}
