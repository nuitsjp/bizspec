using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

/// <summary>シナリオの入力値1件を、入力する画面・画面項目・入力チェックへ解決した結果。</summary>
public sealed record ResolvedScenarioInput(
    int Step,
    int InputIndex,
    int ValueIndex,
    string ScreenId,
    ScreenItem Item,
    ScenarioInputValue Value,
    ItemValidation? Violates,
    ScreenMessage? ViolatedMessage = null);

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
    public IReadOnlyList<ScreenItem> MissingRequiredInputs { get; init; } = [];
}

public sealed record ScenarioInputAnalysis(IReadOnlyList<ResolvedScenarioInput> Inputs, IReadOnlyList<string> Errors);

/// <summary>
/// シナリオの入力値（ADR-45）を検証・表示で共有する形に解決する。
/// 入力する画面は、入力のあとに起こす画面遷移の時点でアクターがいる画面とする。
/// </summary>
public static class ScenarioInputAnalyzer
{
    public static ScenarioInputAnalysis Analyze(SystemScenario scenario, UserInterface ui) =>
        Analyze(scenario, UiFlowGraph.Build(ui));

    internal static ScenarioInputAnalysis Analyze(
        SystemScenario scenario,
        UiFlowGraph uiGraph,
        IReadOnlyList<string?>? screensAtStep = null)
    {
        var resolved = new List<ResolvedScenarioInput>();
        var errors = new List<string>();
        if (scenario.Inputs.Count == 0) return new(resolved, errors);

        screensAtStep ??= ScreensAtSteps(scenario, uiGraph);
        if (screensAtStep is null)
        {
            errors.Add("path に定義されていない画面遷移があるため、入力値を解決できません。");
            return new(resolved, errors);
        }

        // path を 1 パスで索引化して O(Inputs * |Path|) を回避する
        var positionsByTransition = new Dictionary<string, List<int>>(scenario.Path.Count, StringComparer.Ordinal);
        for (var p = 0; p < scenario.Path.Count; p++)
        {
            var tid = scenario.Path[p];
            if (!positionsByTransition.TryGetValue(tid, out var posList))
            {
                posList = [];
                positionsByTransition[tid] = posList;
            }
            posList.Add(p);
        }

        var seenSteps = new HashSet<int>();
        for (var i = 0; i < scenario.Inputs.Count; i++)
        {
            var input = scenario.Inputs[i];
            if (!positionsByTransition.TryGetValue(input.Transition, out var positions) || positions.Count == 0)
            {
                errors.Add($"入力値の画面遷移 '{input.Transition}' が path にありません。");
                continue;
            }
            int position;
            if (input.Occurrence is { } occurrence)
            {
                if (occurrence < 1 || occurrence > positions.Count)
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
            if (!uiGraph.SpecIndexByScreenId.TryGetValue(screenId, out var specIndex))
            {
                errors.Add($"入力値を書いた画面 '{screenId}' に画面仕様がありません。");
                continue;
            }
            var seenItems = new HashSet<string>(StringComparer.Ordinal);
            for (var v = 0; v < input.Values.Count; v++)
            {
                var value = input.Values[v];
                if (!specIndex.ItemsById.TryGetValue(value.Item, out var item) || item.Kind != "input")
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
                ScreenMessage? violatedMessage = null;
                if (!string.IsNullOrEmpty(value.Violates))
                {
                    foreach (var cand in item.Validations)
                    {
                        if (string.Equals(cand.Id, value.Violates, StringComparison.Ordinal))
                        {
                            violates = cand;
                            break;
                        }
                    }
                    if (violates is null)
                    {
                        errors.Add($"画面項目 '{value.Item}' に入力チェック '{value.Violates}' がありません。");
                        continue;
                    }
                    if (!string.IsNullOrEmpty(violates.Message))
                    {
                        specIndex.MessagesById.TryGetValue(violates.Message, out violatedMessage);
                    }
                }
                resolved.Add(new(position, i, v, screenId, item, value, violates, violatedMessage));
            }
        }
        return new(resolved, errors);
    }

    /// <summary>
    /// path の画面遷移ごとに、その時点の画面・入力値・操作の画面項目をまとめる（ADR-46）。
    /// 文書の「画面と操作」の表とテストケースの書き出し（ADR-48）で共有する。
    /// path に未定義の画面遷移があれば null を返す。
    /// </summary>
    public static IReadOnlyList<ScenarioScreenStep>? ScreenSteps(SystemScenario scenario, UserInterface ui) =>
        ScreenSteps(scenario, UiFlowGraph.Build(ui));

    internal static IReadOnlyList<ScenarioScreenStep>? ScreenSteps(
        SystemScenario scenario,
        UiFlowGraph uiGraph,
        ScenarioInputAnalysis? precomputedInputAnalysis = null)
    {
        var screens = ScreensAtSteps(scenario, uiGraph);
        if (screens is null) return null;

        var analysis = precomputedInputAnalysis ?? Analyze(scenario, uiGraph, screens);
        Dictionary<int, List<ResolvedScenarioInput>>? inputsByStep = null;
        if (analysis.Inputs.Count > 0)
        {
            inputsByStep = new Dictionary<int, List<ResolvedScenarioInput>>();
            foreach (var inp in analysis.Inputs)
            {
                if (!inputsByStep.TryGetValue(inp.Step, out var list))
                {
                    list = [];
                    inputsByStep[inp.Step] = list;
                }
                list.Add(inp);
            }
        }

        var steps = new ScenarioScreenStep[scenario.Path.Count];
        for (var step = 0; step < scenario.Path.Count; step++)
        {
            var id = scenario.Path[step];
            var screenId = screens[step];
            var spec = screenId is null ? null : uiGraph.SpecIndexByScreenId.GetValueOrDefault(screenId);
            var operations = spec?.OperationsByTransitionId.GetValueOrDefault(id) ?? [];
            IReadOnlyList<ResolvedScenarioInput> stepInputs = inputsByStep is not null
                && inputsByStep.TryGetValue(step, out var inps)
                ? inps
                : [];
            // 送信の指定がなければ、入力例のある操作で照合する。意図した空欄も入力例に含む。
            var submits = operations.Any(item => item.Submits == true)
                || stepInputs.Count > 0 && !operations.Any(item => item.Submits == false);
            var missing = submits && spec is not null
                ? spec.ItemsById.Values.Where(item => item.Required == true)
                    .ExceptBy(stepInputs.Select(input => input.Item.Id), item => item.Id)
                    .OrderBy(item => item.Id, StringComparer.Ordinal).ToArray()
                : [];
            steps[step] = new ScenarioScreenStep(step, uiGraph.TransitionsById[id], screenId, stepInputs, operations)
            {
                MissingRequiredInputs = missing,
            };
        }
        return steps;
    }

    /// <summary>
    /// path の各位置で、その画面遷移を起こす時点にアクターがいる画面を返す。
    /// 遷移元が "*" で、それまでに画面が決まっていない位置は null とする。
    /// path に未定義の画面遷移があれば null を返す。
    /// </summary>
    public static IReadOnlyList<string?>? ScreensAtSteps(SystemScenario scenario, UserInterface ui) =>
        ScreensAtSteps(scenario, UiFlowGraph.Build(ui));

    internal static IReadOnlyList<string?>? ScreensAtSteps(SystemScenario scenario, UiFlowGraph uiGraph)
    {
        var screens = new string?[scenario.Path.Count];
        string? current = null;
        for (var i = 0; i < scenario.Path.Count; i++)
        {
            if (!uiGraph.TransitionsById.TryGetValue(scenario.Path[i], out var t)) return null;
            screens[i] = t.From == "*" ? current : t.From;
            if (t.To != "*") current = t.To;
        }
        return screens;
    }
}
