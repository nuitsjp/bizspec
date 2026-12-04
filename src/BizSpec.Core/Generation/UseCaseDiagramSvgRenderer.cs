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
        var actors = model.Actors.ToList();
        var bucs = model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal).ToList();
        var tasksById = model.Tasks.ToDictionary(t => t.Id, StringComparer.Ordinal);

        var entries = new List<UseCaseEntry>();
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
            frameName: model.Manifest.Name,
            ariaLabel: $"{model.Manifest.Name} ビジネスユースケース図",
            boundaryTitle: $"{model.Manifest.Name}（業務）",
            actors: actors,
            entries: entries);
    }

    public string RenderSystem(BizSpecModel model, SystemDefinition system)
    {
        var tasksById = model.Tasks.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var sucs = system.SystemUseCases.OrderBy(s => s.Id, StringComparer.Ordinal).ToList();

        var involvedActorIds = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<UseCaseEntry>();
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
            frameName: system.Name,
            ariaLabel: $"{system.Name} システムユースケース図",
            boundaryTitle: system.Name,
            actors: actors,
            entries: entries);
    }

    private static string RenderDiagram(
        string frameName,
        string ariaLabel,
        string boundaryTitle,
        List<Actor> actors,
        List<UseCaseEntry> entries)
    {
        // 各ユースケース楕円のサイズ算出
        var ovalSpecs = new List<(UseCaseEntry Entry, List<string> Lines, double Rx, double Ry)>();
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
        const double headerH = 26;
        const double topPad = framePad + headerH + 22;
        const double bottomPad = 32;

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
        var boundaryPadX = 36.0;
        var boundaryTopPad = 42.0;
        var boundaryBottomPad = 28.0;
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

        var actorCenters = new Dictionary<string, (double X, double Y)>(StringComparer.Ordinal);
        for (var i = 0; i < actors.Count; i++)
        {
            actorCenters[actors[i].Id] = (actorColCenterX, actorStartY + i * actorStepY);
        }

        var ovalCenterX = boundaryX + boundaryW / 2.0;
        var ovalStartY = boundaryY + boundaryTopPad + (boundaryH - boundaryTopPad - boundaryBottomPad - ovalsHeight) / 2.0;
        var ovalCenters = new List<(UseCaseEntry Entry, List<string> Lines, double Cx, double Cy, double Rx, double Ry)>();
        var curY = ovalStartY;
        foreach (var o in ovalSpecs)
        {
            var cy = curY + o.Ry;
            ovalCenters.Add((o.Entry, o.Lines, ovalCenterX, cy, o.Rx, o.Ry));
            curY += o.Ry * 2 + ovalGapY;
        }

        var sb = new StringBuilder();
        sb.Append($"<svg class=\"diagram-svg\" style=\"max-width:{SvgHelper.F(totalW)}px;margin:0 auto\" viewBox=\"0 0 {SvgHelper.F(totalW)} {SvgHelper.F(totalH)}\" xmlns=\"http://www.w3.org/2000/svg\" role=\"img\" aria-label=\"{SvgHelper.Esc(ariaLabel)}\">");

        // UML フレーム
        var frameTitle = $"uc {frameName}";
        var tabW = Math.Max(140, SvgHelper.EstimateTextWidth(frameTitle, 12) + 28);
        sb.Append($"<rect class=\"ffr\" x=\"{SvgHelper.F(framePad)}\" y=\"{SvgHelper.F(framePad)}\" width=\"{SvgHelper.F(totalW - framePad * 2)}\" height=\"{SvgHelper.F(totalH - framePad * 2)}\" rx=\"3\"/>");
        sb.Append($"<path class=\"fft\" d=\"M{SvgHelper.F(framePad)},{SvgHelper.F(framePad)} H{SvgHelper.F(framePad + tabW)} V{SvgHelper.F(framePad + headerH - 7)} L{SvgHelper.F(framePad + tabW - 9)},{SvgHelper.F(framePad + headerH)} H{SvgHelper.F(framePad)} Z\"/>");
        sb.Append($"<text class=\"ffn\" x=\"{SvgHelper.F(framePad + 10)}\" y=\"{SvgHelper.F(framePad + 17)}\">{SvgHelper.Esc(frameTitle)}</text>");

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
            var lineH = 17.5;
            var textStartY = oc.Cy - (oc.Lines.Count - 1) * lineH / 2.0 + 4.5;
            for (var i = 0; i < oc.Lines.Count; i++)
            {
                sb.Append($"<text class=\"fn\" x=\"{SvgHelper.F(oc.Cx)}\" y=\"{SvgHelper.F(textStartY + i * lineH)}\" text-anchor=\"middle\">{SvgHelper.Esc(oc.Lines[i])}</text>");
            }
            sb.Append("</g>");
        }

        sb.Append("</svg>");
        return sb.ToString();
    }
}
