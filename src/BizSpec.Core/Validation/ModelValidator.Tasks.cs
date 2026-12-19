using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed partial class ModelValidator
{
    private sealed record TaskChecks(
        Dictionary<string, BusinessTask> ById,
        Dictionary<string, HashSet<string>> OutcomeIds,
        Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)> ConfirmedRules);

    private static TaskChecks ValidateTasks(ModelAnalysisContext context, Dictionary<string, Actor> actors,
        HashSet<string> objects, List<Diagnostic> diagnostics)
    {
        var model = context.Model;
        var tasks = new Dictionary<string, BusinessTask>(model.Tasks.Count, StringComparer.Ordinal);
        var taskOutcomeIds = new Dictionary<string, HashSet<string>>(model.Tasks.Count, StringComparer.Ordinal);
        var confirmedDecisionRules = new Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)>();
        foreach (var task in model.Tasks)
        {
            if (string.IsNullOrWhiteSpace(task.Id))
            {
                Error(diagnostics, task.SourceFile, "id", "作業 ID が空です。");
                continue;
            }
            if (string.IsNullOrWhiteSpace(task.Name))
            {
                Error(diagnostics, task.SourceFile, "name", "作業名（name）が空です。");
            }
            if (!tasks.TryAdd(task.Id, task))
            {
                Error(diagnostics, task.SourceFile, $"task:{task.Id}", $"作業 ID '{task.Id}' が重複しています。");
                continue;
            }
            if (!ValidTaskKinds.Contains(task.Kind))
            {
                Error(diagnostics, task.SourceFile, "kind", $"作業種別 '{task.Kind}' は無効です（user / service / manual のいずれかを指定してください）。");
            }
            if (!actors.ContainsKey(task.Actor))
            {
                Error(diagnostics, task.SourceFile, "actor", $"未定義のアクター '{task.Actor}' を参照しています。");
            }
            var seenTaskObjects = new HashSet<string>(StringComparer.Ordinal);
            foreach (var objRef in task.Objects)
            {
                if (!seenTaskObjects.Add(objRef.Object))
                {
                    Error(diagnostics, task.SourceFile, $"objects:{objRef.Object}", $"ビジネスオブジェクト '{objRef.Object}' が objects 内で重複しています。");
                }
                if (!objects.Contains(objRef.Object))
                {
                    Error(diagnostics, task.SourceFile, $"objects:{objRef.Object}", $"未定義のビジネスオブジェクト '{objRef.Object}' を参照しています。");
                    continue;
                }
                if (objRef.Access.Count == 0)
                {
                    Error(diagnostics, task.SourceFile, $"objects:{objRef.Object}", "access には 1 件以上のアクセス種別が必要です。");
                }
                foreach (var acc in objRef.Access)
                {
                    if (!ValidAccessKinds.Contains(acc))
                    {
                        Error(diagnostics, task.SourceFile, $"objects:{objRef.Object}", $"アクセス種別 '{acc}' は無効です（create / read / update）。");
                    }
                }
            }
            if (task.Outcomes.Count == 0)
            {
                Error(diagnostics, task.SourceFile, "outcomes", "作業結果は 1 件以上必要です。");
            }
            var outcomeIds = new HashSet<string>(task.Outcomes.Count, StringComparer.Ordinal);
            foreach (var oc in task.Outcomes)
            {
                ValidatePostconditions(oc.Postconditions, task.SourceFile, $"outcomes:{oc.Id}", diagnostics);
                if (string.IsNullOrWhiteSpace(oc.Id) || !outcomeIds.Add(oc.Id))
                {
                    Error(diagnostics, task.SourceFile, $"outcomes:{oc.Id}", $"作業結果 ID '{oc.Id}' が空または重複しています。");
                }
                if (string.IsNullOrWhiteSpace(oc.Name))
                {
                    Error(diagnostics, task.SourceFile, $"outcomes:{oc.Id}", "作業結果名（name）が空です。");
                }
            }
            if (task.DecisionTable is { } table)
            {
                ValidateDecisionTable(task, table, outcomeIds, diagnostics);
            }
            if (task.Process is { } manualProcess)
            {
                ValidateManualProcess(task, manualProcess, outcomeIds, confirmedDecisionRules, context, diagnostics);
            }
            taskOutcomeIds[task.Id] = outcomeIds;
        }
        return new(tasks, taskOutcomeIds, confirmedDecisionRules);
    }

    // 条件値を連結すると、区切り文字を含む値まで同じ行に見える。列ごとに比較する。
    private static readonly IEqualityComparer<List<string>> ConditionValues = EqualityComparer<List<string>>.Create(
        (x, y) => x == y || x is not null && y is not null && x.SequenceEqual(y, StringComparer.Ordinal),
        values =>
        {
            var hash = new HashCode();
            foreach (var value in values) hash.Add(value, StringComparer.Ordinal);
            return hash.ToHashCode();
        });

    private static void ValidateDecisionTable(
        BusinessTask task,
        DecisionTable table,
        HashSet<string> outcomeIds,
        List<Diagnostic> diagnostics)
    {
        var conditionNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var condition in table.Conditions)
        {
            if (!conditionNames.Add(condition))
            {
                Error(diagnostics, task.SourceFile, "decision_table.conditions", $"判断規則の条件列 '{condition}' が重複しています。");
            }
        }
        if (table.Conditions.Count == 0)
        {
            Error(diagnostics, task.SourceFile, "decision_table.conditions", "判断規則の条件列（conditions）には 1 件以上必要です。");
        }
        if (table.Rules.Count == 0)
        {
            Error(diagnostics, task.SourceFile, "decision_table.rules", "判断規則のルール（rules）には 1 件以上必要です。");
        }
        var ruleIds = new HashSet<string>(table.Rules.Count, StringComparer.Ordinal);
        var byCondition = new Dictionary<List<string>, DecisionRule>(ConditionValues);
        foreach (var rule in table.Rules)
        {
            var loc = $"decision_table.rules:{rule.Id}";
            if (string.IsNullOrWhiteSpace(rule.Id) || !ruleIds.Add(rule.Id))
            {
                Error(diagnostics, task.SourceFile, loc, $"判断規則のルール ID '{rule.Id}' が空または重複しています。");
            }
            if (table.Conditions.Count > 0 && rule.When.Count != table.Conditions.Count)
            {
                Error(diagnostics, task.SourceFile, loc, $"判断規則 '{rule.Id}' の条件値（when）の件数（{rule.When.Count}）が条件列の件数（{table.Conditions.Count}）と一致しません。");
            }
            if (string.IsNullOrWhiteSpace(rule.Outcome) || !outcomeIds.Contains(rule.Outcome))
            {
                Error(diagnostics, task.SourceFile, loc, $"判断規則 '{rule.Id}' が作業 '{task.Id}' に存在しない作業結果 '{rule.Outcome}' を指定しています。");
            }

            if (rule.When.Count != table.Conditions.Count || byCondition.TryAdd(rule.When, rule)) continue;
            var first = byCondition[rule.When];
            Error(diagnostics, task.SourceFile, loc, rule.Outcome == first.Outcome
                ? $"判断規則 '{rule.Id}' と '{first.Id}' は条件が完全一致する重複ルールです。"
                : $"判断規則 '{rule.Id}' と '{first.Id}' は条件が完全一致するため outcome が矛盾しています。");
        }
    }

    private static void ValidateSystemScenarioRules(
        string sourceFile,
        SystemScenario sc,
        BusinessTask task,
        bool isPathValid,
        Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)> confirmedDecisionRules,
        List<Diagnostic> diagnostics)
    {
        if (sc.Rules.Count == 0) return;
        if (task.DecisionTable is null)
        {
            Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"詳細化先作業 '{task.Id}' に判断規則（decision_table）が定義されていないため rules を指定できません。");
            return;
        }
        var rulesById = task.DecisionTable.Rules.ToFirstById(r => r.Id);
        var seen = new HashSet<string>(sc.Rules.Count, StringComparer.Ordinal);
        foreach (var ruleId in sc.Rules)
        {
            if (!seen.Add(ruleId))
            {
                Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"判断規則 '{ruleId}' が rules 内で重複しています。");
                continue;
            }
            if (!rulesById.TryGetValue(ruleId, out var rule))
            {
                Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"作業 '{task.Id}' の判断規則に存在しないルール '{ruleId}' を指定しています。");
                continue;
            }
            if (!string.Equals(rule.Outcome, sc.Outcome, StringComparison.Ordinal))
            {
                Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"判断規則 '{ruleId}' の作業結果 '{rule.Outcome}' とシナリオの終わり方 '{sc.Outcome}' が一致しません。");
                continue;
            }
            if (isPathValid)
            {
                confirmedDecisionRules.TryAdd((task.Id, ruleId), (sc.Id, sc.Name));
            }
        }
    }

    private static void ValidateBusinessScenarioRules(
        string sourceFile,
        BusinessScenario sc,
        BusinessFlowGraph graph,
        ScenarioFlowAnalysis sim,
        Dictionary<string, BusinessTask> tasks,
        Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)> confirmedDecisionRules,
        List<Diagnostic> diagnostics)
    {
        if (sc.Rules.Count == 0) return;
        var executedOutcomes = new HashSet<(string TaskId, string OutcomeId)>();
        if (sim.Errors.Count == 0)
        {
            foreach (var tid in sim.ExecutedTransitions)
            {
                if (!graph.Transitions.TryGetValue(tid, out var tr)) continue;
                if (!string.IsNullOrEmpty(tr.Outcome)
                    && graph.Nodes.TryGetValue(tr.From, out var fromNode)
                    && fromNode.Kind == "task"
                    && !string.IsNullOrEmpty(fromNode.Task))
                {
                    executedOutcomes.Add((fromNode.Task, tr.Outcome));
                }
            }
        }

        var seen = new HashSet<(string TaskId, string RuleId)>();
        foreach (var ruleRef in sc.Rules)
        {
            if (!seen.Add((ruleRef.Task, ruleRef.Rule)))
            {
                Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"判断規則 '{ruleRef.Task}/{ruleRef.Rule}' が rules 内で重複しています。");
                continue;
            }
            if (!tasks.TryGetValue(ruleRef.Task, out var task))
            {
                Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"判断規則で未定義の作業 '{ruleRef.Task}' を指定しています。");
                continue;
            }
            if (task.DecisionTable is null)
            {
                Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"作業 '{task.Id}' に判断規則（decision_table）が定義されていません。");
                continue;
            }
            var rule = task.DecisionTable.Rules.FirstOrDefault(r => string.Equals(r.Id, ruleRef.Rule, StringComparison.Ordinal));
            if (rule is null)
            {
                Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"作業 '{task.Id}' の判断規則に存在しないルール '{ruleRef.Rule}' を指定しています。");
                continue;
            }
            if (sim.Errors.Count == 0)
            {
                if (!executedOutcomes.Contains((task.Id, rule.Outcome)))
                {
                    Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"判断規則 '{task.Id}/{rule.Id}' の作業結果 '{rule.Outcome}' をシナリオの path が通っていません。");
                    continue;
                }
                confirmedDecisionRules.TryAdd((task.Id, rule.Id), (sc.Id, sc.Name));
            }
        }
    }

    private static void ReportRedundantRuleExclusions(ModelAnalysisContext context, TaskChecks checks, List<Diagnostic> diagnostics)
    {
        var model = context.Model;
        foreach (var task in model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            if (task.DecisionTable is null) continue;
            var sucRoute = context.SystemUseCaseByTaskId.TryGetValue(task.Id, out var refinedSuc)
                ? $"/systems/{refinedSuc.SystemId}/use-cases/{refinedSuc.Id}"
                : "/";
            var sucLabel = refinedSuc is not null
                ? $"システムユースケース「{refinedSuc.Name}」"
                : $"作業「{task.Name}」";
            foreach (var rule in task.DecisionTable.Rules)
            {
                if (!string.IsNullOrWhiteSpace(rule.Excluded)
                    && checks.ConfirmedRules.TryGetValue((task.Id, rule.Id), out var firstScenario))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        task.SourceFile,
                        $"decision_table.rules:{rule.Id}",
                        $"対象外とした判断規則 '{rule.Id}' はシナリオ '{firstScenario.ScenarioId}' で確かめているため、excluded を削除できます。",
                        UiMessage: $"作業「{task.Name}」の判断規則（{string.Join(" / ", rule.When)}）はシナリオ「{firstScenario.ScenarioName}」で確認済みのため、対象外の理由は不要です。",
                        TargetRoute: sucRoute,
                        TargetLabel: sucLabel,
                        TargetAnchor: "sec-decision-table"));
                }
            }
        }
    }
}
