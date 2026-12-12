using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public static partial class CoverageEvaluator
{
    /// <summary>
    /// 作業の判断規則（決定表）のルール行ごとに、確認シナリオ（システムシナリオ・ビジネスシナリオ）を集計する（ADR-64）。
    /// </summary>
    public static DecisionRuleCoverageReport EvaluateDecisionRuleCoverage(BizSpecModel model) =>
        EvaluateDecisionRuleCoverage(new ModelAnalysisContext(model));

    internal static DecisionRuleCoverageReport EvaluateDecisionRuleCoverage(ModelAnalysisContext context)
    {
        var model = context.Model;
        var confirmedByRule = new Dictionary<(string TaskId, string RuleId), UniqueScenarioList>();

        void Record(string taskId, string ruleId, string key, string name, string route)
        {
            var mapKey = (taskId, ruleId);
            if (!confirmedByRule.TryGetValue(mapKey, out var bucket))
            {
                bucket = new UniqueScenarioList();
                confirmedByRule[mapKey] = bucket;
            }
            bucket.Add(key, name, route);
        }

        // マニュアル作業の内部手順シナリオによる確認
        foreach (var task in model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            if (task.Kind != "manual" || task.Process is null || task.DecisionTable is null) continue;
            var rulesById = task.DecisionTable.Rules.ToFirstById(r => r.Id);
            foreach (var sc in task.Process.Scenarios)
            {
                if (sc.Rules.Count == 0) continue;
                var analysis = context.AnalyzeManualScenario(task, sc);
                if (analysis.Errors.Count > 0) continue;
                var scRoute = $"/business/tasks/{task.Id}";
                foreach (var ruleId in sc.Rules)
                {
                    if (!rulesById.TryGetValue(ruleId, out var rule)) continue;
                    if (!string.Equals(rule.Outcome, sc.Outcome, StringComparison.Ordinal)) continue;
                    Record(task.Id, ruleId, $"manual:{task.Id}/{sc.Id}", sc.Name, scRoute);
                }
            }
        }

        // システムシナリオによる確認
        foreach (var sys in model.Systems.OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            foreach (var suc in sys.SystemUseCases.OrderBy(u => u.Id, StringComparer.Ordinal))
            {
                if (!context.TasksById.TryGetValue(suc.Refines, out var task) || task.DecisionTable is null) continue;
                var rulesById = task.DecisionTable.Rules.ToFirstById(r => r.Id);
                var targetUi = context.ResolveUi(sys, suc);
                var scopeSet = targetUi is not null ? suc.Scope.ToHashSet(StringComparer.Ordinal) : null;
                foreach (var sc in suc.Scenarios)
                {
                    if (sc.Rules.Count == 0) continue;
                    var analysis = context.AnalyzeSystemScenario(sys, suc, sc, targetUi, scopeSet);
                    if (analysis.Errors.Count > 0) continue;
                    var scRoute = $"/systems/{sys.Id}/use-cases/{suc.Id}/scenarios/{sc.Id}";
                    foreach (var ruleId in sc.Rules)
                    {
                        if (!rulesById.TryGetValue(ruleId, out var rule)) continue;
                        if (!string.Equals(rule.Outcome, sc.Outcome, StringComparison.Ordinal)) continue;
                        Record(task.Id, ruleId, $"sys:{sys.Id}/{suc.Id}/{sc.Id}", sc.Name, scRoute);
                    }
                }
            }
        }

        // ビジネスシナリオによる確認
        foreach (var buc in model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal))
        {
            var graph = context.GetBusinessGraph(buc);
            foreach (var sc in buc.Scenarios)
            {
                if (sc.Rules.Count == 0) continue;
                var analysis = context.AnalyzeBusinessScenario(buc, sc);
                if (analysis.Errors.Count > 0) continue;
                var executedOutcomes = new HashSet<(string TaskId, string OutcomeId)>();
                foreach (var tid in analysis.ExecutedTransitions)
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
                var scRoute = $"/business/use-cases/{buc.Id}/scenarios/{sc.Id}";
                foreach (var ruleRef in sc.Rules)
                {
                    if (!context.TasksById.TryGetValue(ruleRef.Task, out var task) || task.DecisionTable is null) continue;
                    var rule = task.DecisionTable.Rules.FirstOrDefault(r => string.Equals(r.Id, ruleRef.Rule, StringComparison.Ordinal));
                    if (rule is null) continue;
                    if (!executedOutcomes.Contains((task.Id, rule.Outcome))) continue;
                    Record(task.Id, rule.Id, $"biz:{buc.Id}/{sc.Id}", sc.Name, scRoute);
                }
            }
        }

        var entries = new List<DecisionRuleEntry>();
        foreach (var task in model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            if (task.DecisionTable is null) continue;
            var outcomeNames = task.Outcomes.ToFirstById(o => o.Id);
            for (var i = 0; i < task.DecisionTable.Rules.Count; i++)
            {
                var rule = task.DecisionTable.Rules[i];
                var ocName = outcomeNames.TryGetValue(rule.Outcome, out var oc) ? oc.Name : rule.Outcome;
                IReadOnlyList<CoverageLinkRef> links = confirmedByRule.TryGetValue((task.Id, rule.Id), out var bucket)
                    ? bucket.Links
                    : [];
                entries.Add(new DecisionRuleEntry(task, task.DecisionTable, rule, i, ocName, links));
            }
        }
        return new DecisionRuleCoverageReport(entries);
    }
}
