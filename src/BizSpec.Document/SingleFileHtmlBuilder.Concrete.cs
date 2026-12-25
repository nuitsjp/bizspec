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

    // 画像と動画は、利用者が開くまで読み込まれないように template に入れる。
    private static string EmbedEvidence(HtmlRenderContext ctx, string path, string id)
    {
        var bytes = ctx.Analysis.Concrete!.Media[path];
        bool image = Path.GetExtension(path) == ".png";
        var type = image ? "image/png" : "video/webm";
        var source = ctx.SaveMedia?.Invoke(type, bytes) ?? $"data:{type};base64,{Convert.ToBase64String(bytes)}";
        var media = image ? $"<img alt=\"実行時の画面\" src=\"{source}\">" : $"<video controls preload=\"metadata\" src=\"{source}\"></video>";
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
            context.Concrete!.Runs.TryGetValue(definition.Id, out var run);
            if (context.Concrete.Report != null) RenderRun(sb, run);
            if (ctx.TestPage != null) sb.Append($"<p><a href=\"{ctx.TestPage}{Uri.EscapeDataString(definition.Id)}\">{Esc(definition.Id)} を実行する</a></p>");
            int number = 0;
            for (int i = 0; i < definition.Calls.Length; i++)
            {
                var call = definition.Calls[i];
                var result = run?.Calls.ElementAtOrDefault(i);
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
                if (result is { Handoff.Length: > 0 }) sb.Append($"<p>引き継いだ値　{string.Join("<br>", result.Handoff.Select(Lines))}</p>");
                if (result != null) RenderProcedures(sb, result.Before);
                else sb.Append($"<p>準備・前提　{Esc(string.Join(" ／ ", call.Preparations.Select(p => p.Expected == null ? p.Title : $"{p.Title} {p.Expected}")))}</p>");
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
                    var measured = result?.Steps[rows.Count];
                    var detail = measured is null ? "—" : Verdict(measured.Status) + "<br>" +
                        string.Join("<br>", measured.Observations.Select(Lines));
                    if (measured?.Before is { } before) detail += Evidence(before, "操作前の画面");
                    if (measured?.After is { } after) detail += Evidence(after, "画面");
                    if (measured?.Video is { } movie) detail += Evidence(movie, "動画", measured.Start);
                    rows.Add([(number + rows.Count + 1).ToString(), Esc(step.Title) + (step.Manual ? "<br>目視判定" : ""), Esc(step.Action), Esc(step.Expected),
                        string.Join("<br>", labels.Select(Esc)), detail]);
                }
                sb.Append(RenderTable(["手順", "操作", "内容", "期待値", "確認先・業務の事後条件", "実測・証跡"], rows));
                number += rows.Count;
                if (result?.Database is { } database) RenderDatabase(sb, database);
                if (result != null) RenderProcedures(sb, result.After);
                else sb.Append($"<p>事後条件・後処理　{Esc(string.Join(" ／ ", call.Cleanup.Prepend(call.Then)))}</p>");
            }
        }
    }

    private static string Lines(string text) => Esc(text).Replace("\n", "<br>");

    private static string Verdict(string status) => status == "不合格" ? $"<strong class=\"ng\">{status}</strong>" : Esc(status);

    private static void RenderRun(StringBuilder sb, MeasuredTest? run)
    {
        var details = new List<string>();
        if (run?.StartedAt is { } start)
            details.Add($"{start:yyyy-MM-dd HH:mm:ss}" + (run.FinishedAt is { } end ? $"～{end.ToOffset(start.Offset):HH:mm:ss}" : "") + $"（UTC{start:zzz}）");
        if (run?.Mode is { } mode) details.Add(mode == "guided" ? "伴走モード" : "自動モード");
        sb.Append($"<p>実行結果　{Esc(string.Join("　", details.Prepend(run?.Status ?? "未実行")))}</p>");
        if (run?.Failure is { } failure) sb.Append($"<p>停止した理由　<strong class=\"ng\">{Lines(failure)}</strong></p>");
    }

    private static void RenderProcedures(StringBuilder sb, MeasuredProcedure[] procedures) =>
        sb.Append(RenderTable(["区分", "内容", "結果", "実測値"], procedures.Select(p => new[]
        {
            p.Kind switch { "given" => "前提条件", "then" => "事後条件", "cleanup" => "後処理", _ => "準備" },
            Esc(p.Title), Verdict(p.Status), string.Join("<br>", p.Observations.Select(Lines))
        })));

    private static void RenderDatabase(StringBuilder sb, MeasuredDatabase database)
    {
        int differences = database.Tables.Sum(t => t.Differences);
        sb.Append($"<p>DB 照合　{Esc(database.Title)}（手順 {database.AfterStep} の後）　{Verdict(database.Status)}　差分 {differences} 件</p>");
        if (database.Judgment != null) sb.Append($"<p>{Esc(database.Judgment)}</p>");
        foreach (var table in database.Tables)
        {
            sb.Append($"<p>{Esc(table.Name)}</p>");
            sb.Append(RenderTable([table.KeyName, .. table.Columns.Values, "照合"], table.Rows.Select(row => (string[])
            [
                Esc(row.Key),
                .. table.Columns.Keys.Select(column => row.Changed.Contains(column)
                    ? $"期待 {Value(row.Expected, column)}<br><strong class=\"ng\">実際 {Value(row.Actual, column)}</strong>"
                    : Value(row.Expected ?? row.Actual, column)),
                row.Expected == null ? "<strong class=\"ng\">余分な行</strong>" : row.Actual == null ? "<strong class=\"ng\">不足行</strong>"
                    : row.Changed.Length > 0 ? "<strong class=\"ng\">不一致</strong>" : "一致"
            ])));
        }

        static string Value(Dictionary<string, string?>? row, string column) => Lines(row?.GetValueOrDefault(column) ?? "NULL");
    }
}
