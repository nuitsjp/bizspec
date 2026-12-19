using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;
using static BizSpec.Drawing.SvgHelper;

namespace BizSpec.Document;

public sealed partial class SingleFileHtmlBuilder
{
    private static string TestLink(string id)
    {
        int sep = id.LastIndexOf('/');
        return $"#/tests/{Esc(id[..sep])}?case={Esc(id[(sep + 1)..])}";
    }

    private static string EmbedEvidence(string path, string id, byte[] bytes)
    {
        var data = Convert.ToBase64String(bytes);
        var media = Path.GetExtension(path) == ".png"
            ? $"<img alt=\"実行時の画面\" src=\"data:image/png;base64,{data}\">"
            : $"<video controls preload=\"metadata\" src=\"data:video/webm;base64,{data}\"></video>";
        return $"<template id=\"{id}\">{media}</template>";
    }

    private static void RenderConcrete(StringBuilder sb, HtmlRenderContext ctx, TestCase test, ConcreteCase item)
    {
        var context = ctx.Analysis;
        string Evidence(string path, string label, double? start = null)
        {
            if (!ctx.Evidence.TryGetValue(path, out var id))
                ctx.Evidence.Add(path, id = $"evidence-{ctx.Evidence.Count}");
            var time = start.HasValue ? FormattableString.Invariant($" data-start=\"{start.Value}\"") : "";
            return $" <button type=\"button\" data-evidence=\"{id}\"{time}>{label}</button>";
        }

        sb.Append($"<h3>具体的なテスト仕様 · {item.Status}</h3>");
        foreach (var issue in item.Missing) sb.Append($"<p>{Esc(issue)}</p>");
        var business = test.Scenario as BusinessScenario;
        var buc = business is null ? null : context.Model.BusinessUseCases.Single(b => b.Scenarios.Contains(business));
        var work = buc is null ? [] : business!.Path.Select(id => buc.Transitions.Single(t => t.Id == id))
            .Where(t => t.Outcome != null).ToArray();
        foreach (var definition in item.Tests)
        {
            int number = 0;
            context.Concrete!.Runs.TryGetValue(definition.Id, out var run);
            if (context.Concrete.Report != null) sb.Append($"<p>実行結果　{Esc(run?.Status ?? "未実行")}</p>");
            for (int i = 0; i < definition.Calls.Length; i++)
            {
                var call = definition.Calls[i];
                var edge = buc is null ? null : work[i];
                var heading = edge == null ? Esc(definition.Id) : $"{Esc(definition.Id)} · 作業{i + 1}";
                if (edge != null && call.CaseId == definition.CaseId)
                {
                    var task = context.TasksById[buc!.Nodes.Single(n => n.Id == edge.From).Task!];
                    var outcome = task.Outcomes.Single(o => o.Id == edge.Outcome);
                    sb.Append($"<h4>{heading} · 手作業　{Esc(task.Name)}（{Esc(outcome.Name)}）</h4>");
                }
                else
                    sb.Append($"<h4>{heading} · <a href=\"{TestLink(call.CaseId)}\">{Esc(call.Feature)}</a></h4>");
                if (call.Input != null)
                {
                    var sources = string.Join("、", call.Sources.Select(s => $"作業{s.Call}（{s.Feature}）"));
                    sb.Append($"<p>入力元　{Esc(sources)}　{Esc(call.Input)}</p>");
                }
                sb.Append($"<p>準備・前提　{Esc(string.Join(" ／ ", call.Preparations.Select(p => p.Expected == null ? p.Title : $"{p.Title} {p.Expected}")))}</p>");
                var rows = new List<string[]>();
                int occurrence = work.Take(i + 1).Count(t => t.Id == edge?.Id);
                foreach (var step in call.Steps)
                {
                    List<string> labels = [];
                    foreach (var key in step.Checks)
                    {
                        labels.Add(key);
                        if (edge is null) continue;
                        foreach (var link in business!.Evidence.Where(e => e.Transition == edge.Id &&
                            e.Occurrence == occurrence && key == e.Key))
                            labels.Add(buc!.Nodes.Single(n => n.Id == link.End).Postconditions.Single(p => p.Id == link.Condition).Text);
                    }
                    var measured = run?.Steps.ElementAtOrDefault(number);
                    var detail = measured is null ? "—" : Esc(measured.Status) + "<br>" +
                        string.Join("<br>", measured.Observations.Select(Esc));
                    if (measured?.Before is { } before) detail += Evidence(before, "操作前の画面");
                    if (measured?.After is { } after) detail += Evidence(after, "画面");
                    if (measured?.Video is { } movie) detail += Evidence(movie, "動画", measured.Start);
                    rows.Add([(++number).ToString(), Esc(step.Title) + (step.Manual ? "<br>目視判定" : ""), Esc(step.Action), Esc(step.Expected),
                        string.Join("<br>", labels.Select(Esc)), detail]);
                }
                sb.Append(RenderTable(["手順", "操作", "内容", "期待値", "確認先・業務の事後条件", "実測・証跡"], rows));
                sb.Append($"<p>事後条件・後処理　{Esc(string.Join(" ／ ", call.Cleanup.Prepend(call.Then)))}</p>");
            }
        }
    }
}
