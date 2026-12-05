using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

/// <summary>シナリオの入力値1件を、入力する画面・画面項目・入力チェックへ解決した結果。</summary>
public sealed record ResolvedScenarioInput(
    int Step,
    int InputIndex,
    int ValueIndex,
    ScreenTransition Transition,
    string ScreenId,
    ScreenItem Item,
    ScenarioInputValue Value,
    ItemValidation? Violates);

/// <summary>シナリオが通る画面遷移1件と、その時点の画面・入力値・操作の画面項目。画面が決まっていなければ ScreenId は null。</summary>
public sealed record ScenarioScreenStep(
    int Step,
    ScreenTransition Transition,
    string? ScreenId,
    IReadOnlyList<ResolvedScenarioInput> Inputs,
    IReadOnlyList<ScreenItem> OperationItems)
{
    /// <summary>遷移先が全画面共通（"*"）か、その時点の画面と同じなら true。</summary>
    public bool StaysOnScreen => Transition.To == "*" || string.Equals(Transition.To, ScreenId, StringComparison.Ordinal);
}

public sealed record ScenarioInputAnalysis(IReadOnlyList<ResolvedScenarioInput> Inputs, IReadOnlyList<string> Errors);

/// <summary>
/// シナリオの入力値（ADR-45）を検証・表示で共有する形に解決する。
/// 入力する画面は、入力のあとに起こす画面遷移の時点でアクターがいる画面とする。
/// </summary>
public static class ScenarioInputAnalyzer
{
    public static ScenarioInputAnalysis Analyze(SystemScenario scenario, UserInterface ui)
    {
        var resolved = new List<ResolvedScenarioInput>();
        var errors = new List<string>();
        if (scenario.Inputs.Count == 0) return new(resolved, errors);

        var transitions = ui.Transitions.GroupBy(t => t.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var specs = ui.ScreenSpecs.GroupBy(s => s.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var screensAtStep = ScreensAtSteps(scenario, ui);
        if (screensAtStep is null)
        {
            errors.Add("path に定義されていない画面遷移があるため、入力値を解決できません。");
            return new(resolved, errors);
        }

        var seenSteps = new HashSet<int>();
        for (var i = 0; i < scenario.Inputs.Count; i++)
        {
            var input = scenario.Inputs[i];
            var positions = Enumerable.Range(0, scenario.Path.Count)
                .Where(p => string.Equals(scenario.Path[p], input.Transition, StringComparison.Ordinal))
                .ToList();
            if (positions.Count == 0)
            {
                errors.Add($"入力値の画面遷移 '{input.Transition}' が path にありません。");
                continue;
            }
            int position;
            if (input.Occurrence is { } occurrence)
            {
                if (occurrence > positions.Count)
                {
                    errors.Add($"画面遷移 '{input.Transition}' は path に {positions.Count} 回しかありません（occurrence: {occurrence}）。");
                    continue;
                }
                position = positions[occurrence - 1];
            }
            else if (positions.Count > 1)
            {
                errors.Add($"画面遷移 '{input.Transition}' は path に {positions.Count} 回あるため、occurrence で何回目かを指定してください。");
                continue;
            }
            else
            {
                position = positions[0];
            }
            if (!seenSteps.Add(position))
            {
                errors.Add($"画面遷移 '{input.Transition}' の同じ回に対する入力値が重複しています。");
                continue;
            }

            var screenId = screensAtStep[position];
            if (screenId is null)
            {
                errors.Add($"画面遷移 '{input.Transition}' を起こす時点の画面を特定できません。");
                continue;
            }
            if (!specs.TryGetValue(screenId, out var spec))
            {
                errors.Add($"入力値を書いた画面 '{screenId}' に画面仕様がありません。");
                continue;
            }
            var items = ModelValidator.FlattenItems(spec.Items)
                .GroupBy(x => x.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var seenItems = new HashSet<string>(StringComparer.Ordinal);
            for (var v = 0; v < input.Values.Count; v++)
            {
                var value = input.Values[v];
                if (!items.TryGetValue(value.Item, out var item) || item.Kind != "input")
                {
                    errors.Add($"画面 '{screenId}' の画面仕様に入力の画面項目 '{value.Item}' がありません。");
                    continue;
                }
                if (!seenItems.Add(value.Item))
                {
                    errors.Add($"画面遷移 '{input.Transition}' の前の入力値で、画面項目 '{value.Item}' が重複しています。");
                    continue;
                }
                ItemValidation? violates = null;
                if (!string.IsNullOrEmpty(value.Violates))
                {
                    violates = item.Validations.FirstOrDefault(x => string.Equals(x.Id, value.Violates, StringComparison.Ordinal));
                    if (violates is null)
                    {
                        errors.Add($"画面項目 '{value.Item}' に入力チェック '{value.Violates}' がありません。");
                        continue;
                    }
                }
                resolved.Add(new(position, i, v, transitions[input.Transition], screenId, item, value, violates));
            }
        }
        return new(resolved, errors);
    }

    /// <summary>
    /// path の画面遷移ごとに、その時点の画面・入力値・操作の画面項目をまとめる（ADR-46）。
    /// 文書の「画面と操作」の表とテストケースの書き出し（ADR-48）で共有する。
    /// path に未定義の画面遷移があれば null を返す。
    /// </summary>
    public static IReadOnlyList<ScenarioScreenStep>? ScreenSteps(SystemScenario scenario, UserInterface ui)
    {
        var screens = ScreensAtSteps(scenario, ui);
        if (screens is null) return null;
        var transitions = ui.Transitions.GroupBy(t => t.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var specs = ui.ScreenSpecs.GroupBy(s => s.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var inputsByStep = Analyze(scenario, ui).Inputs.ToLookup(x => x.Step);
        return scenario.Path.Select((id, step) =>
        {
            var screenId = screens[step];
            IReadOnlyList<ScreenItem> operations = screenId is not null && specs.TryGetValue(screenId, out var spec)
                ? ModelValidator.FlattenItems(spec.Items).Where(i => i.Transitions.Contains(id, StringComparer.Ordinal)).ToList()
                : [];
            return new ScenarioScreenStep(step, transitions[id], screenId, inputsByStep[step].ToList(), operations);
        }).ToList();
    }

    /// <summary>
    /// path の各位置で、その画面遷移を起こす時点にアクターがいる画面を返す。
    /// 遷移元が "*" で、それまでに画面が決まっていない位置は null とする。
    /// path に未定義の画面遷移があれば null を返す。
    /// </summary>
    public static IReadOnlyList<string?>? ScreensAtSteps(SystemScenario scenario, UserInterface ui)
    {
        var transitions = ui.Transitions.GroupBy(t => t.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var screens = new List<string?>();
        string? current = null;
        foreach (var id in scenario.Path)
        {
            if (!transitions.TryGetValue(id, out var t)) return null;
            screens.Add(t.From == "*" ? current : t.From);
            if (t.To != "*") current = t.To;
        }
        return screens;
    }
}
