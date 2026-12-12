using System.Text;
using BizSpec.Core.Models;

namespace BizSpec.Core.Generation;

/// <summary>
/// ビジネスレイヤーおよびシステムレイヤーのアクターとユースケースの関係を UML ユースケース図（SVG）として決定論的に描画する。
/// </summary>
public sealed class UseCaseDiagramSvgRenderer
{
    private sealed record UseCaseEntry(
        string Id,
        string Name,
        string Href,
        HashSet<string> ActorIds);

    public string Render(BizSpecModel model)
    {
        var actors = model.Actors;
        var bucs = model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal).ToList();
        var tasksById = model.Tasks.ToFirstById(t => t.Id);

        var entries = new List<UseCaseEntry>(bucs.Count);
        foreach (var buc in bucs)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in buc.Nodes)
            {
                if (node.Kind == "task" && node.Task is not null && tasksById.TryGetValue(node.Task, out var task))
                {
                    set.Add(task.Actor);
                }
            }
            entries.Add(new UseCaseEntry(buc.Id, buc.Name, $"#/business/use-cases/{buc.Id}", set));
        }

        return RenderDiagram(
            ariaLabel: $"{model.Manifest.Name} ビジネスユースケース図",
            boundaryTitle: $"{model.Manifest.Name}（業務）",
            actors: actors,
            entries: entries);
    }

    public string RenderSystem(BizSpecModel model, SystemDefinition system)
    {
        var tasksById = model.Tasks.ToFirstById(t => t.Id);
        var sucs = system.SystemUseCases.OrderBy(s => s.Id, StringComparer.Ordinal).ToList();

        var involvedActorIds = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<UseCaseEntry>(sucs.Count);
        foreach (var suc in sucs)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (tasksById.TryGetValue(suc.Refines, out var task) && !string.IsNullOrWhiteSpace(task.Actor))
            {
                set.Add(task.Actor);
                involvedActorIds.Add(task.Actor);
            }
            entries.Add(new UseCaseEntry(suc.Id, suc.Name, $"#/systems/{system.Id}/use-cases/{suc.Id}", set));
        }

        var actors = model.Actors.Where(a => involvedActorIds.Contains(a.Id)).ToList();

        return RenderDiagram(
            ariaLabel: $"{system.Name} システムユースケース図",
            boundaryTitle: system.Name,
            actors: actors,
            entries: entries);
    }

    private static string RenderDiagram(
        string ariaLabel,
        string boundaryTitle,
        IReadOnlyList<Actor> actors,
        List<UseCaseEntry> entries)
    {
        // 各ユースケース楕円のサイズ算出
        (actors, entries) = OrderForCrossings(actors, entries);

        var ovalSpecs = new List<(UseCaseEntry Entry, List<string> Lines, double Rx, double Ry)>(entries.Count);
        double maxRx = 120;
        foreach (var entry in entries)
        {
            var lines = SvgHelper.WrapText(entry.Name, 14);
            var maxLineW = lines.Max(l => SvgHelper.EstimateTextWidth(l, 12.5));
            var rx = Math.Max(120, maxLineW / 2.0 + 44);
            var ry = lines.Count == 1 ? 30 : 20 + lines.Count * 11.5;
            if (rx > maxRx) maxRx = rx;
            ovalSpecs.Add((entry, lines, rx, ry));
        }

        const double framePad = 14;
        const double topPad = 16;
        const double bottomPad = 20;

        // 左列：アクター配置
        double maxActorNameW = actors.Count > 0
            ? actors.Max(a => SvgHelper.EstimateTextWidth(a.Name, 12.5))
            : 80;
        var actorColCenterX = framePad + Math.Max(56, maxActorNameW / 2.0 + 22);
        const double actorStepY = 112;
        var actorsTotalH = actors.Count > 0 ? (actors.Count - 1) * actorStepY + 76 : 80;

        // 右側：境界ボックス＋ユースケース楕円
        var boundaryX = actors.Count > 0
            ? actorColCenterX + Math.Max(68, maxActorNameW / 2.0 + 24) + 74
            : framePad + 36;
        const double boundaryPadX = 36.0;
        const double boundaryTopPad = 42.0;
        const double boundaryBottomPad = 28.0;
        const double ovalGapY = 26.0;

        var ovalsHeight = ovalSpecs.Count > 0
            ? ovalSpecs.Sum(o => o.Ry * 2) + (ovalSpecs.Count - 1) * ovalGapY
            : 60;
        var boundaryW = Math.Max(maxRx * 2 + boundaryPadX * 2, SvgHelper.EstimateTextWidth(boundaryTitle, 13) + 60);
        var boundaryH = Math.Max(ovalsHeight + boundaryTopPad + boundaryBottomPad, actorsTotalH + 20);

        var contentH = Math.Max(actorsTotalH, boundaryH);
        var totalW = boundaryX + boundaryW + framePad + 24;
        var totalH = topPad + contentH + bottomPad;

        // 垂直センタリング
        var boundaryY = topPad + (contentH - boundaryH) / 2.0;
        var actorStartY = topPad + (contentH - actorsTotalH) / 2.0 + 24;

        var actorCenters = new Dictionary<string, (double X, double Y)>(actors.Count, StringComparer.Ordinal);
        for (var i = 0; i < actors.Count; i++)
        {
            actorCenters[actors[i].Id] = (actorColCenterX, actorStartY + i * actorStepY);
        }

        var ovalCenterX = boundaryX + boundaryW / 2.0;
        var ovalStartY = boundaryY + boundaryTopPad + (boundaryH - boundaryTopPad - boundaryBottomPad - ovalsHeight) / 2.0;
        var ovalCenters = new List<(UseCaseEntry Entry, List<string> Lines, double Cx, double Cy, double Rx, double Ry)>(ovalSpecs.Count);
        var curY = ovalStartY;
        foreach (var o in ovalSpecs)
        {
            var cy = curY + o.Ry;
            ovalCenters.Add((o.Entry, o.Lines, ovalCenterX, cy, o.Rx, o.Ry));
            curY += o.Ry * 2 + ovalGapY;
        }

        var sb = new StringBuilder();
        sb.Append($"<svg class=\"diagram-svg\" style=\"max-width:{SvgHelper.F(totalW)}px;margin:0 auto\" viewBox=\"0 0 {SvgHelper.F(totalW)} {SvgHelper.F(totalH)}\" role=\"img\" aria-label=\"{SvgHelper.Esc(ariaLabel)}\">");

        // 境界ボックス
        sb.Append($"<rect class=\"uc-boundary\" x=\"{SvgHelper.F(boundaryX)}\" y=\"{SvgHelper.F(boundaryY)}\" width=\"{SvgHelper.F(boundaryW)}\" height=\"{SvgHelper.F(boundaryH)}\" rx=\"6\"/>");
        sb.Append($"<text class=\"uc-boundary-title\" x=\"{SvgHelper.F(ovalCenterX)}\" y=\"{SvgHelper.F(boundaryY + 24)}\" text-anchor=\"middle\">{SvgHelper.Esc(boundaryTitle)}</text>");

        // 関連線（アクター ⇔ ユースケース楕円境界）
        foreach (var oc in ovalCenters)
        {
            foreach (var actor in actors)
            {
                if (!oc.Entry.ActorIds.Contains(actor.Id)) continue;
                var (ax, ay) = actorCenters[actor.Id];
                var startX = ax + 24;
                var startY = ay + 6;
                var dx = startX - oc.Cx;
                var dy = startY - oc.Cy;
                var denom = Math.Sqrt((dx * dx) / (oc.Rx * oc.Rx) + (dy * dy) / (oc.Ry * oc.Ry));
                var endX = denom > 0.0001 ? oc.Cx + dx / denom : oc.Cx - oc.Rx;
                var endY = denom > 0.0001 ? oc.Cy + dy / denom : oc.Cy;
                sb.Append($"<line class=\"uc-assoc\" x1=\"{SvgHelper.F(startX)}\" y1=\"{SvgHelper.F(startY)}\" x2=\"{SvgHelper.F(endX)}\" y2=\"{SvgHelper.F(endY)}\"/>");
            }
        }

        // アクター（UML スティックフィギュア）
        foreach (var actor in actors)
        {
            var (ax, ay) = actorCenters[actor.Id];
            sb.Append("<g class=\"uc-actor\">");
            sb.Append($"<circle class=\"uc-actor-line\" cx=\"{SvgHelper.F(ax)}\" cy=\"{SvgHelper.F(ay - 12)}\" r=\"9\"/>");
            sb.Append($"<line class=\"uc-actor-line\" x1=\"{SvgHelper.F(ax)}\" y1=\"{SvgHelper.F(ay - 3)}\" x2=\"{SvgHelper.F(ax)}\" y2=\"{SvgHelper.F(ay + 20)}\"/>");
            sb.Append($"<line class=\"uc-actor-line\" x1=\"{SvgHelper.F(ax - 15)}\" y1=\"{SvgHelper.F(ay + 5)}\" x2=\"{SvgHelper.F(ax + 15)}\" y2=\"{SvgHelper.F(ay + 5)}\"/>");
            sb.Append($"<line class=\"uc-actor-line\" x1=\"{SvgHelper.F(ax)}\" y1=\"{SvgHelper.F(ay + 20)}\" x2=\"{SvgHelper.F(ax - 12)}\" y2=\"{SvgHelper.F(ay + 36)}\"/>");
            sb.Append($"<line class=\"uc-actor-line\" x1=\"{SvgHelper.F(ax)}\" y1=\"{SvgHelper.F(ay + 20)}\" x2=\"{SvgHelper.F(ax + 12)}\" y2=\"{SvgHelper.F(ay + 36)}\"/>");
            sb.Append($"<text class=\"fn\" x=\"{SvgHelper.F(ax)}\" y=\"{SvgHelper.F(ay + 54)}\" text-anchor=\"middle\">{SvgHelper.Esc(actor.Name)}</text>");
            sb.Append("</g>");
        }

        // ユースケース楕円（クリックで仕様書へ遷移）
        foreach (var oc in ovalCenters)
        {
            sb.Append($"<g class=\"uc-link\" data-nav=\"{SvgHelper.Esc(oc.Entry.Href)}\" role=\"link\" tabindex=\"0\" aria-label=\"{SvgHelper.Esc(oc.Entry.Name)} を開く\">");
            sb.Append($"<ellipse class=\"uc-oval\" cx=\"{SvgHelper.F(oc.Cx)}\" cy=\"{SvgHelper.F(oc.Cy)}\" rx=\"{SvgHelper.F(oc.Rx)}\" ry=\"{SvgHelper.F(oc.Ry)}\"/>");
            const double lineH = 17.5;
            var textStartY = oc.Cy - (oc.Lines.Count - 1) * lineH / 2.0 + 4.5;
            SvgHelper.AppendCenteredTextLines(sb, oc.Cx, textStartY, lineH, oc.Lines, "fn");
            sb.Append("</g>");
        }

        sb.Append("</svg>");
        return sb.ToString();
    }

    private static (IReadOnlyList<Actor> Actors, List<UseCaseEntry> Entries) OrderForCrossings(
        IReadOnlyList<Actor> actors,
        IReadOnlyList<UseCaseEntry> entries)
    {
        var orderedActors = actors.OrderBy(a => a.Id, StringComparer.Ordinal).ToList();
        var orderedEntries = entries.OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
        var links = entries.SelectMany(e => e.ActorIds.Select(actor => (Actor: actor, Entry: e.Id)))
            .ToLookup(link => link.Actor, link => link.Entry, StringComparer.Ordinal);

        // 隣接する2項目の交換で交差数が変わるのは、その2項目を結ぶ線の組だけ。
        // 同数なら順序を変えず、両側のどちらからも交差を減らせなくなったら終える。
        for (var pass = 0; pass < Math.Max(orderedActors.Count, orderedEntries.Count); pass++)
        {
            var changed = Sweep(orderedActors, a => links[a.Id], orderedEntries.Select(e => e.Id));
            changed |= Sweep(orderedEntries, e => e.ActorIds, orderedActors.Select(a => a.Id));
            if (!changed) break;
        }
        return (orderedActors, orderedEntries);
    }

    private static bool Sweep<T>(List<T> items, Func<T, IEnumerable<string>> links, IEnumerable<string> opposite)
    {
        var rank = opposite.Index().ToDictionary(p => p.Item, p => p.Index, StringComparer.Ordinal);
        var changed = false;
        for (var i = 1; i < items.Count; i++)
        {
            var reduction = 0;
            foreach (var first in links(items[i - 1]))
                foreach (var second in links(items[i]))
                    if (rank.TryGetValue(first, out var a) && rank.TryGetValue(second, out var b))
                        reduction += a.CompareTo(b);
            if (reduction <= 0) continue;
            (items[i - 1], items[i]) = (items[i], items[i - 1]);
            changed = true;
        }
        return changed;
    }
}
