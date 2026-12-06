using System.Globalization;
using System.Text;
using BizSpec.Core.Loading;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Core.Editing;

public sealed record ClassDiagramLayoutUpdateRequest(
    string View,
    Dictionary<string, NodeLayoutUpdate>? Nodes,
    bool Reset = false,
    string? ExpectedVersion = null);

public sealed record NodeLayoutUpdate(double X, double Y, double? W = null, double? H = null);

public sealed record LayoutWriteResult(bool Success, string? ErrorMessage = null, bool IsConflict = false, string? NewVersion = null);

/// <summary>
/// layouts/class-diagram.yaml に対して、既存の edges / inheritances / 他ビュー・コメントを保ったまま
/// 指定ビューのノード座標を更新（またはビューをリセット）して書き出す。
/// </summary>
public sealed class ClassDiagramLayoutPatcher
{
    public LayoutWriteResult ApplyUpdate(string modelRootDir, ClassDiagramLayoutUpdateRequest req) =>
        ApplyUpdateWithLayout(modelRootDir, req).Result;

    internal (LayoutWriteResult Result, ClassDiagramLayout? ParsedLayout) ApplyUpdateWithLayout(
        string modelRootDir,
        ClassDiagramLayoutUpdateRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.View))
        {
            return (new LayoutWriteResult(false, "ビュー名が空です。"), null);
        }
        var nodesInput = req.Nodes;
        if (!req.Reset && nodesInput is null)
        {
            return (new LayoutWriteResult(false, "ノード配置情報が指定されていません。"), null);
        }
        nodesInput ??= [];

        var fullRoot = Path.GetFullPath(modelRootDir);
        var layoutPath = Path.Combine(fullRoot, "layouts", "class-diagram.yaml");
        if (!FileRevision.TryReadText(layoutPath, out var original, out var readError))
        {
            return (new LayoutWriteResult(false, readError), null);
        }
        var version = original is null ? FileRevision.Missing : FileRevision.Hash(original);
        if (req.ExpectedVersion is null || req.ExpectedVersion != version)
            return (new LayoutWriteResult(false, "ほかの場所でクラス図の配置が変更されています。最新の内容に更新するので、確かめてから配置し直してください。", IsConflict: true), null);

        ClassDiagramLayout? existingLayout = null;
        if (original is not null)
        {
            var (parsed, existingDiags) = ModelLoader.ParseClassDiagramLayout(original, DiagnosticSeverity.Error);
            var existingErrors = existingDiags.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            if (existingErrors.Count > 0)
                return (new LayoutWriteResult(false, string.Join("\n", existingErrors.Select(d => d.Message))), null);
            existingLayout = parsed ?? new ClassDiagramLayout();
        }

        if (nodesInput.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value is null ||
            !double.IsFinite(p.Value.X) || !double.IsFinite(p.Value.Y) ||
            (p.Value.W.HasValue && (!double.IsFinite(p.Value.W.Value) || p.Value.W.Value <= 0)) ||
            (p.Value.H.HasValue && (!double.IsFinite(p.Value.H.Value) || p.Value.H.Value <= 0))))
            return (new LayoutWriteResult(false, "座標は有限の数値、幅と高さは正の数値で指定してください。"), null);

        // レイアウトファイル未存在時のリセットまたは空ノード更新では空ファイルを作成しない
        if (original is null && (req.Reset || nodesInput.Count == 0))
        {
            return (new LayoutWriteResult(true, NewVersion: FileRevision.Missing), null);
        }

        var serialized = original ?? "views: {}\n";
        ClassDiagramLayout? verified;
        try
        {
            if (req.Reset)
            {
                serialized = YamlMappingPatcher.Set(serialized, ["views", req.View], null);
            }
            else
            {
                var layout = existingLayout ?? new ClassDiagramLayout();
                layout.Views.TryGetValue(req.View, out var existingView);
                var existingViewNodes = existingView is not null
                    ? existingView.Nodes.ToDictionary(
                        p => p.Key,
                        p => new NodeLayout { X = p.Value.X, Y = p.Value.Y, W = p.Value.W, H = p.Value.H },
                        StringComparer.Ordinal)
                    : new Dictionary<string, NodeLayout>(StringComparer.Ordinal);

                var updatedNodes = new Dictionary<string, NodeLayout>(existingViewNodes, StringComparer.Ordinal);
                var movedDeltas = new Dictionary<string, (double Dx, double Dy)>(StringComparer.Ordinal);
                var batch = new List<YamlMappingPatcher.BatchEdit>();

                foreach (var (id, pos) in nodesInput)
                {
                    var nx = NormalizeCoord(pos.X);
                    var ny = NormalizeCoord(pos.Y);
                    var existingNode = existingViewNodes.GetValueOrDefault(id);
                    var nw = pos.W.HasValue ? NormalizeSize(pos.W.Value) : existingNode?.W;
                    var nh = pos.H.HasValue ? NormalizeSize(pos.H.Value) : existingNode?.H;
                    var node = new NodeLayout { X = nx, Y = ny, W = nw, H = nh };
                    updatedNodes[id] = node;

                    if (existingNode is not null)
                    {
                        var prevX = NormalizeCoord(existingNode.X);
                        var prevY = NormalizeCoord(existingNode.Y);
                        var dx = nx - prevX;
                        var dy = ny - prevY;
                        if (dx != 0 || dy != 0)
                        {
                            movedDeltas[id] = (dx, dy);
                        }
                        // Patch only changed scalar fields individually so comments and untouched decimal coords survive.
                        if (prevX != nx)
                            batch.Add(new(["views", req.View, "nodes", id, "x"], FormatNum(nx)));
                        if (prevY != ny)
                            batch.Add(new(["views", req.View, "nodes", id, "y"], FormatNum(ny)));
                        if (nw.HasValue && (!existingNode.W.HasValue || NormalizeSize(existingNode.W.Value) != nw.Value))
                            batch.Add(new(["views", req.View, "nodes", id, "w"], FormatNum(nw.Value)));
                        if (nh.HasValue && (!existingNode.H.HasValue || NormalizeSize(existingNode.H.Value) != nh.Value))
                            batch.Add(new(["views", req.View, "nodes", id, "h"], FormatNum(nh.Value)));
                    }
                    else
                    {
                        batch.Add(new(["views", req.View, "nodes", id], FormatNodeFlow(node)));
                    }
                }

                if (existingView is not null && movedDeltas.Count > 0)
                {
                    CollectBandEdits(batch, req.View, existingView, existingViewNodes, updatedNodes, movedDeltas);
                    CollectEdgeEdits(batch, req.View, existingView, movedDeltas);
                    CollectInheritanceEdits(batch, req.View, existingView, movedDeltas);
                }

                serialized = YamlMappingPatcher.ApplyBatch(serialized, batch);
            }

            var (parsedVerified, diags) = ModelLoader.ParseClassDiagramLayout(serialized, DiagnosticSeverity.Error);
            var errors = diags.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            if (errors.Count > 0)
                return (new LayoutWriteResult(false, string.Join("\n", errors.Select(d => d.Message))), null);
            verified = parsedVerified;
            if (verified is null)
            {
                return (new LayoutWriteResult(false, "書き出し前検証に失敗しました: レイアウトが空として解析されました。"), null);
            }
        }
        catch (Exception ex)
        {
            return (new LayoutWriteResult(false, $"書き出し前検証に失敗しました: {ex.Message}"), null);
        }

        if (original is not null && string.Equals(serialized, original, StringComparison.Ordinal))
        {
            return (new LayoutWriteResult(true, NewVersion: version), verified);
        }

        var (saveError, isConflict, newVersion) = FileRevision.Commit(layoutPath, req.ExpectedVersion, serialized);
        return (new LayoutWriteResult(saveError is null, saveError, isConflict, newVersion), saveError is null ? verified : null);
    }

    private static string FormatNodeFlow(NodeLayout node)
    {
        var sb = new StringBuilder();
        sb.Append("{ x: ").Append(FormatNum(node.X)).Append(", y: ").Append(FormatNum(node.Y));
        if (node.W.HasValue) sb.Append(", w: ").Append(FormatNum(node.W.Value));
        if (node.H.HasValue) sb.Append(", h: ").Append(FormatNum(node.H.Value));
        sb.Append(" }");
        return sb.ToString();
    }

    private static void CollectBandEdits(
        List<YamlMappingPatcher.BatchEdit> batch,
        string viewKey,
        ClassDiagramViewLayout existingView,
        Dictionary<string, NodeLayout> oldNodes,
        Dictionary<string, NodeLayout> newNodes,
        Dictionary<string, (double Dx, double Dy)> movedDeltas)
    {
        foreach (var (bandName, band) in existingView.Bands)
        {
            var members = new List<string>();
            var anyMoved = false;
            foreach (var (nodeId, oldNode) in oldNodes)
            {
                var ow = oldNode.W ?? 180.0;
                var oh = oldNode.H ?? 64.0;
                var cx = oldNode.X + ow / 2.0;
                var cy = oldNode.Y + oh / 2.0;
                if (cx >= band.X && cx <= band.X + band.W && cy >= band.Y && cy <= band.Y + band.H)
                {
                    members.Add(nodeId);
                    if (movedDeltas.ContainsKey(nodeId)) anyMoved = true;
                }
            }
            if (!anyMoved || members.Count == 0) continue;

            double oldMinX = double.PositiveInfinity, oldMinY = double.PositiveInfinity;
            double oldMaxX = double.NegativeInfinity, oldMaxY = double.NegativeInfinity;
            double newMinX = double.PositiveInfinity, newMinY = double.PositiveInfinity;
            double newMaxX = double.NegativeInfinity, newMaxY = double.NegativeInfinity;

            foreach (var id in members)
            {
                var o = oldNodes[id];
                var n = newNodes.TryGetValue(id, out var updated) ? updated : o;
                var ow = o.W ?? 180.0;
                var oh = o.H ?? 64.0;
                var nw = n.W ?? ow;
                var nh = n.H ?? oh;

                oldMinX = Math.Min(oldMinX, o.X);
                oldMinY = Math.Min(oldMinY, o.Y);
                oldMaxX = Math.Max(oldMaxX, o.X + ow);
                oldMaxY = Math.Max(oldMaxY, o.Y + oh);

                newMinX = Math.Min(newMinX, n.X);
                newMinY = Math.Min(newMinY, n.Y);
                newMaxX = Math.Max(newMaxX, n.X + nw);
                newMaxY = Math.Max(newMaxY, n.Y + nh);
            }

            var padL = Math.Max(16.0, oldMinX - band.X);
            var padT = Math.Max(34.0, oldMinY - band.Y);
            var padR = Math.Max(16.0, (band.X + band.W) - oldMaxX);
            var padB = Math.Max(16.0, (band.Y + band.H) - oldMaxY);

            var nextX = NormalizeCoord(newMinX - padL);
            var nextY = NormalizeCoord(newMinY - padT);
            var nextW = NormalizeSize((newMaxX + padR) - nextX);
            var nextH = NormalizeSize((newMaxY + padB) - nextY);

            if (NormalizeCoord(band.X) != nextX)
                batch.Add(new(["views", viewKey, "bands", bandName, "x"], FormatNum(nextX)));
            if (NormalizeCoord(band.Y) != nextY)
                batch.Add(new(["views", viewKey, "bands", bandName, "y"], FormatNum(nextY)));
            if (NormalizeSize(band.W) != nextW)
                batch.Add(new(["views", viewKey, "bands", bandName, "w"], FormatNum(nextW)));
            if (NormalizeSize(band.H) != nextH)
                batch.Add(new(["views", viewKey, "bands", bandName, "h"], FormatNum(nextH)));
        }
    }

    private static void CollectEdgeEdits(
        List<YamlMappingPatcher.BatchEdit> batch,
        string viewKey,
        ClassDiagramViewLayout existingView,
        Dictionary<string, (double Dx, double Dy)> movedDeltas)
    {
        for (var i = 0; i < existingView.Edges.Count; i++)
        {
            var edge = existingView.Edges[i];
            var hasFrom = movedDeltas.TryGetValue(edge.From, out var fd);
            var hasTo = movedDeltas.TryGetValue(edge.To, out var td);
            if (!hasFrom && !hasTo) continue;

            var idxStr = i.ToString(CultureInfo.InvariantCulture);
            var fromSide = edge.FromSide?.ToLowerInvariant();
            var toSide = edge.ToSide?.ToLowerInvariant();

            if (hasFrom && edge.FromPos is double fp && fp > 1.0 && !string.IsNullOrEmpty(fromSide))
            {
                var delta = fromSide is "top" or "bottom" ? fd.Dx : fd.Dy;
                if (delta != 0)
                {
                    batch.Add(new(["views", viewKey, "edges", idxStr, "from_pos"], FormatNum(NormalizeCoord(fp + delta))));
                }
            }

            if (hasTo && edge.ToPos is double tp && tp > 1.0 && !string.IsNullOrEmpty(toSide))
            {
                var delta = toSide is "top" or "bottom" ? td.Dx : td.Dy;
                if (delta != 0)
                {
                    batch.Add(new(["views", viewKey, "edges", idxStr, "to_pos"], FormatNum(NormalizeCoord(tp + delta))));
                }
            }

            if (edge.Points.Count > 0 && edge.Points.All(p => p.Count >= 2))
            {
                var newPts = ShiftEdgePoints(edge.Points, fromSide, toSide, fd, td);
                batch.Add(new(["views", viewKey, "edges", idxStr, "points"], FormatPoints(newPts)));
            }

            if (edge.LabelPos is { Count: 2 })
            {
                var ldx = (fd.Dx + td.Dx) / 2.0;
                var ldy = (fd.Dy + td.Dy) / 2.0;
                if (ldx != 0 || ldy != 0)
                {
                    var nx = NormalizeCoord(edge.LabelPos[0] + ldx);
                    var ny = NormalizeCoord(edge.LabelPos[1] + ldy);
                    batch.Add(new(["views", viewKey, "edges", idxStr, "label_pos"], FormatPoint(nx, ny)));
                }
            }
        }
    }

    private static List<(double X, double Y)> ShiftEdgePoints(
        List<List<double>> points,
        string? fromSide,
        string? toSide,
        (double Dx, double Dy) fd,
        (double Dx, double Dy) td)
    {
        var result = points.Select(p => (X: p[0], Y: p[1])).ToList();
        if (fd == td)
        {
            for (var i = 0; i < result.Count; i++)
                result[i] = (NormalizeCoord(result[i].X + fd.Dx), NormalizeCoord(result[i].Y + fd.Dy));
            return result;
        }

        var avgDx = (fd.Dx + td.Dx) / 2.0;
        var avgDy = (fd.Dy + td.Dy) / 2.0;
        var fromVert = fromSide is "top" or "bottom";
        var fromHoriz = fromSide is "left" or "right";
        var toVert = toSide is "top" or "bottom";
        var toHoriz = toSide is "left" or "right";

        if (result.Count == 2 && fromVert && toVert && Math.Abs(result[0].Y - result[1].Y) < 0.5)
        {
            var y = NormalizeCoord(result[0].Y + avgDy);
            result[0] = (NormalizeCoord(result[0].X + fd.Dx), y);
            result[1] = (NormalizeCoord(result[1].X + td.Dx), y);
            return result;
        }

        if (result.Count == 2 && fromHoriz && toHoriz && Math.Abs(result[0].X - result[1].X) < 0.5)
        {
            var x = NormalizeCoord(result[0].X + avgDx);
            result[0] = (x, NormalizeCoord(result[0].Y + fd.Dy));
            result[1] = (x, NormalizeCoord(result[1].Y + td.Dy));
            return result;
        }

        if (result.Count == 1)
        {
            var nx = fromVert && !toVert ? result[0].X + fd.Dx
                : toVert && !fromVert ? result[0].X + td.Dx
                : result[0].X + avgDx;
            var ny = fromHoriz && !toHoriz ? result[0].Y + fd.Dy
                : toHoriz && !fromHoriz ? result[0].Y + td.Dy
                : result[0].Y + avgDy;
            result[0] = (NormalizeCoord(nx), NormalizeCoord(ny));
            return result;
        }

        for (var i = 0; i < result.Count; i++)
        {
            var dx = i == 0 && fromVert ? fd.Dx
                : i == result.Count - 1 && toVert ? td.Dx
                : avgDx;
            var dy = i == 0 && fromHoriz ? fd.Dy
                : i == result.Count - 1 && toHoriz ? td.Dy
                : avgDy;
            result[i] = (NormalizeCoord(result[i].X + dx), NormalizeCoord(result[i].Y + dy));
        }
        return result;
    }

    private static void CollectInheritanceEdits(
        List<YamlMappingPatcher.BatchEdit> batch,
        string viewKey,
        ClassDiagramViewLayout existingView,
        Dictionary<string, (double Dx, double Dy)> movedDeltas)
    {
        foreach (var (parentId, inh) in existingView.Inheritances)
        {
            var side = inh.Side?.ToLowerInvariant() ?? "bottom";
            if (movedDeltas.TryGetValue(parentId, out var pd))
            {
                if (inh.Anchor is double anchor && anchor > 1.0)
                {
                    var delta = side is "top" or "bottom" ? pd.Dx : pd.Dy;
                    if (delta != 0)
                    {
                        batch.Add(new(["views", viewKey, "inheritances", parentId, "anchor"], FormatNum(NormalizeCoord(anchor + delta))));
                    }
                }
                if (inh.Bus is double bus)
                {
                    var delta = side is "left" or "right" ? pd.Dx : pd.Dy;
                    if (delta != 0)
                    {
                        batch.Add(new(["views", viewKey, "inheritances", parentId, "bus"], FormatNum(NormalizeCoord(bus + delta))));
                    }
                }
                if (inh.BusX is double busX && pd.Dx != 0)
                {
                    batch.Add(new(["views", viewKey, "inheritances", parentId, "bus_x"], FormatNum(NormalizeCoord(busX + pd.Dx))));
                }
                if (inh.LabelPos is { Count: 2 })
                {
                    var nx = NormalizeCoord(inh.LabelPos[0] + pd.Dx);
                    var ny = NormalizeCoord(inh.LabelPos[1] + pd.Dy);
                    batch.Add(new(["views", viewKey, "inheritances", parentId, "label_pos"], FormatPoint(nx, ny)));
                }
            }

            if (inh.ChildAnchors is not null)
            {
                foreach (var (childId, anchorVal) in inh.ChildAnchors)
                {
                    if (anchorVal <= 1.0 || !movedDeltas.TryGetValue(childId, out var cd)) continue;
                    string? explicitSide = null;
                    if (inh.ChildSides is not null && inh.ChildSides.TryGetValue(childId, out var cs))
                        explicitSide = cs.ToLowerInvariant();
                    else if (!string.IsNullOrWhiteSpace(inh.ChildSide))
                        explicitSide = inh.ChildSide.ToLowerInvariant();

                    var isVertEdge = explicitSide is not null
                        ? explicitSide is "top" or "bottom"
                        : !inh.BusX.HasValue && side is "top" or "bottom";
                    var delta = isVertEdge ? cd.Dx : cd.Dy;
                    if (delta != 0)
                    {
                        batch.Add(new(["views", viewKey, "inheritances", parentId, "child_anchors", childId], FormatNum(NormalizeCoord(anchorVal + delta))));
                    }
                }
            }
        }
    }

    private static string FormatNum(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static string FormatPoint(double x, double y) => $"[{FormatNum(x)}, {FormatNum(y)}]";

    private static string FormatPoints(IEnumerable<(double X, double Y)> pts) =>
        "[" + string.Join(", ", pts.Select(p => FormatPoint(p.X, p.Y))) + "]";

    private static double NormalizeCoord(double value)
    {
        var rounded = Math.Round(value);
        return rounded == 0 ? 0.0 : rounded;
    }

    private static double NormalizeSize(double value) => Math.Max(1.0, Math.Round(value));
}
