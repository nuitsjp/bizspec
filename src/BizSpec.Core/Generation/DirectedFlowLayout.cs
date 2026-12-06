namespace BizSpec.Core.Generation;

/// <summary>
/// ActivitySvgRenderer と BpmnSvgRenderer で共通する有向フローグラフ配置アルゴリズム
/// （決定論的 DFS サイクル除去・Kahn 法トポロジカルソート・最長パス列算出・列 X 座標計算）。
/// </summary>
internal static class DirectedFlowLayout
{
    public sealed record FlowDagResult<TEdge>(
        List<string> TopologicalOrder,
        Dictionary<string, List<TEdge>> DagAdjacency,
        Dictionary<string, int> Columns);

    public static FlowDagResult<TEdge> ComputeColumns<TEdge>(
        IReadOnlyCollection<string> nodeIds,
        Func<string, bool> isStartNode,
        Func<string, bool> isEndNode,
        IReadOnlyList<TEdge> edges,
        Func<TEdge, string> getFrom,
        Func<TEdge, string> getTo,
        Func<TEdge, string> getSortKey)
    {
        // 1. Identify cycle back-edges via deterministic DFS from start node(s) so loops never invert flow order
        var rawAdj = new Dictionary<string, List<(TEdge Edge, int Index)>>(nodeIds.Count, StringComparer.Ordinal);
        for (var i = 0; i < edges.Count; i++)
        {
            var e = edges[i];
            var from = getFrom(e);
            if (!rawAdj.TryGetValue(from, out var list))
            {
                list = [];
                rawAdj[from] = list;
            }
            list.Add((e, i));
        }
        foreach (var list in rawAdj.Values)
        {
            list.Sort((a, b) =>
            {
                var endCmp = (isEndNode(getTo(a.Edge)) ? 1 : 0).CompareTo(isEndNode(getTo(b.Edge)) ? 1 : 0);
                if (endCmp != 0) return endCmp;
                return StringComparer.Ordinal.Compare(getSortKey(a.Edge), getSortKey(b.Edge));
            });
        }

        var backEdges = new HashSet<int>();
        var dfsVisited = new HashSet<string>(nodeIds.Count, StringComparer.Ordinal);
        var onStack = new HashSet<string>(StringComparer.Ordinal);

        void Dfs(string u)
        {
            dfsVisited.Add(u);
            onStack.Add(u);
            if (rawAdj.TryGetValue(u, out var outs))
            {
                foreach (var (edge, idx) in outs)
                {
                    var to = getTo(edge);
                    if (onStack.Contains(to))
                    {
                        backEdges.Add(idx);
                    }
                    else if (!dfsVisited.Contains(to))
                    {
                        Dfs(to);
                    }
                }
            }
            onStack.Remove(u);
        }

        var sortedIds = nodeIds.OrderBy(id => id, StringComparer.Ordinal).ToList();
        foreach (var id in sortedIds)
        {
            if (isStartNode(id) && !dfsVisited.Contains(id)) Dfs(id);
        }
        foreach (var id in sortedIds)
        {
            if (!dfsVisited.Contains(id)) Dfs(id);
        }

        // 2. Kahn's topological sort + longest-path column assignment on the resulting DAG
        var dagAdj = new Dictionary<string, List<TEdge>>(nodeIds.Count, StringComparer.Ordinal);
        var inDeg = new Dictionary<string, int>(nodeIds.Count, StringComparer.Ordinal);
        foreach (var id in nodeIds) inDeg[id] = 0;

        for (var i = 0; i < edges.Count; i++)
        {
            if (backEdges.Contains(i)) continue;
            var e = edges[i];
            var from = getFrom(e);
            if (!dagAdj.TryGetValue(from, out var list))
            {
                list = [];
                dagAdj[from] = list;
            }
            list.Add(e);
            inDeg[getTo(e)]++;
        }

        var topo = new List<string>(nodeIds.Count);
        var inTopo = new HashSet<string>(nodeIds.Count, StringComparer.Ordinal);
        var q = new Queue<string>();
        foreach (var id in sortedIds.OrderBy(id => isStartNode(id) ? 0 : 1).ThenBy(id => id, StringComparer.Ordinal))
        {
            if (inDeg[id] == 0) q.Enqueue(id);
        }
        while (q.Count > 0)
        {
            var u = q.Dequeue();
            topo.Add(u);
            inTopo.Add(u);
            if (!dagAdj.TryGetValue(u, out var outs)) continue;
            foreach (var e in outs)
            {
                var to = getTo(e);
                if (--inDeg[to] == 0) q.Enqueue(to);
            }
        }
        foreach (var id in nodeIds)
        {
            if (inTopo.Add(id)) topo.Add(id);
        }

        var cols = new Dictionary<string, int>(nodeIds.Count, StringComparer.Ordinal);
        foreach (var id in nodeIds) cols[id] = 0;
        foreach (var u in topo)
        {
            if (!dagAdj.TryGetValue(u, out var outs)) continue;
            var curCol = cols[u];
            foreach (var e in outs)
            {
                var to = getTo(e);
                if (cols[to] < curCol + 1) cols[to] = curCol + 1;
            }
        }

        return new FlowDagResult<TEdge>(topo, dagAdj, cols);
    }

    public static (double[] ColCenterX, double CurX) ComputeColumnCenters(
        double startX,
        double[] colWidths,
        double[] colGaps)
    {
        var count = colWidths.Length;
        var colCenterX = new double[count];
        var curX = startX;
        for (var c = 0; c < count; c++)
        {
            colCenterX[c] = curX + colWidths[c] / 2.0;
            curX += colWidths[c] + (c < count - 1 ? colGaps[c] : 0);
        }
        return (colCenterX, curX);
    }
}
