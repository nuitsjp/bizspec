namespace BizSpec.Uml;

public static partial class UmlValidator
{
    /// <summary>Validates UML 2.5.1 activity nodes, edges, pins, and partitions.</summary>
    public static IReadOnlyList<UmlDiagnostic> Validate(UmlActivity diagram)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        var diagnostics = new List<UmlDiagnostic>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var nodes = new Dictionary<string, UmlActivityNode>(StringComparer.Ordinal);
        var partitions = new Dictionary<string, UmlActivityPartition>(StringComparer.Ordinal);
        var regions = new Dictionary<string, UmlInterruptibleActivityRegion>(StringComparer.Ordinal);
        var pins = new Dictionary<string, (string NodeId, bool IsInput)>(StringComparer.Ordinal);
        var edgesByNode = new Dictionary<string, List<UmlActivityEdge>>(StringComparer.Ordinal);
        var edgesById = new Dictionary<string, UmlActivityEdge>(StringComparer.Ordinal);
        var edgeIds = new HashSet<string>(StringComparer.Ordinal);

        void CheckId(string id, string elementId, string code = "ACT_ID")
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                diagnostics.Add(new(code, elementId, "ID は空にできません。"));
            }
            else if (!ids.Add(id))
            {
                diagnostics.Add(new("ACT_ID_DUPLICATE", id, "ID が図中で重複しています。"));
            }
        }

        if (string.IsNullOrWhiteSpace(diagram.Id)) diagnostics.Add(new("ACT_ID", diagram.Id, "アクティビティの ID は空にできません。"));
        else ids.Add(diagram.Id);
        if (string.IsNullOrWhiteSpace(diagram.Name)) diagnostics.Add(new("ACT_NAME", diagram.Id, "アクティビティ名を指定してください。"));
        foreach (var constraint in diagram.Constraints)
        {
            CheckId(constraint.Id, diagram.Id, "ACT_CONSTRAINT_ID");
            if (string.IsNullOrWhiteSpace(constraint.Expression))
                diagnostics.Add(new("ACT_CONSTRAINT", constraint.Id, "制約式を指定してください。"));
        }

        foreach (var node in diagram.Nodes.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            CheckId(node.Id, node.Id, "ACT_NODE_ID");
            if (!nodes.TryAdd(node.Id, node)) continue;
            foreach (var constraint in node.Constraints)
            {
                CheckId(constraint.Id, node.Id, "ACT_CONSTRAINT_ID");
                if (string.IsNullOrWhiteSpace(constraint.Expression))
                    diagnostics.Add(new("ACT_CONSTRAINT", constraint.Id, "制約式を指定してください。"));
            }
            if (node is not UmlActionNode action) continue;
            foreach (var pin in action.Inputs)
            {
                CheckId(pin.Id, pin.Id, "ACT_PIN_ID");
                if (!pins.TryAdd(pin.Id, (node.Id, true))) diagnostics.Add(new("ACT_PIN_DUPLICATE", pin.Id, "ピン ID が重複しています。"));
            }
            foreach (var pin in action.Outputs)
            {
                CheckId(pin.Id, pin.Id, "ACT_PIN_ID");
                if (!pins.TryAdd(pin.Id, (node.Id, false))) diagnostics.Add(new("ACT_PIN_DUPLICATE", pin.Id, "ピン ID が重複しています。"));
            }
        }

        foreach (var partition in diagram.Partitions.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            CheckId(partition.Id, partition.Id, "ACT_PARTITION_ID");
            if (!partitions.TryAdd(partition.Id, partition)) continue;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var nodeId in partition.NodeIds)
            {
                if (!seen.Add(nodeId)) diagnostics.Add(new("ACT_PARTITION_NODE_DUPLICATE", partition.Id, $"パーティション内のノード '{nodeId}' が重複しています。"));
                else if (!nodes.ContainsKey(nodeId)) diagnostics.Add(new("ACT_PARTITION_NODE", partition.Id, $"ノード '{nodeId}' が見つかりません。"));
            }
        }

        foreach (var region in diagram.InterruptibleRegions.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            CheckId(region.Id, region.Id, "ACT_REGION_ID");
            if (!regions.TryAdd(region.Id, region)) continue;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var nodeId in region.NodeIds)
            {
                if (!seen.Add(nodeId)) diagnostics.Add(new("ACT_REGION_NODE_DUPLICATE", region.Id, $"リージョン内のノード '{nodeId}' が重複しています。"));
                else if (!nodes.ContainsKey(nodeId)) diagnostics.Add(new("ACT_REGION_NODE", region.Id, $"ノード '{nodeId}' が見つかりません。"));
            }
        }

        foreach (var node in nodes.Values)
        {
            if (node.PartitionId is not null && !partitions.ContainsKey(node.PartitionId))
                diagnostics.Add(new("ACT_PARTITION_REF", node.Id, $"パーティション '{node.PartitionId}' が見つかりません。"));
        }

        var incoming = nodes.Keys.ToDictionary(id => id, _ => 0, StringComparer.Ordinal);
        var outgoing = nodes.Keys.ToDictionary(id => id, _ => 0, StringComparer.Ordinal);
        foreach (var edge in diagram.Edges.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            CheckId(edge.Id, edge.Id, "ACT_EDGE_ID");
            edgeIds.Add(edge.Id);
            edgesById.TryAdd(edge.Id, edge);
            var source = ResolveEndpoint(edge.SourcePinId ?? edge.Source, nodes, pins);
            var target = ResolveEndpoint(edge.TargetPinId ?? edge.Target, nodes, pins);
            if (source is null) diagnostics.Add(new("ACT_EDGE_SOURCE", edge.Id, $"始点 '{edge.Source}' が見つかりません。"));
            if (target is null) diagnostics.Add(new("ACT_EDGE_TARGET", edge.Id, $"終点 '{edge.Target}' が見つかりません。"));
            if (source is not null) outgoing[source]++;
            if (target is not null) incoming[target]++;
            if (source is not null)
            {
                if (!edgesByNode.TryGetValue(source, out var sourceEdges)) edgesByNode[source] = sourceEdges = [];
                sourceEdges.Add(edge);
            }
            if (target is not null)
            {
                if (!edgesByNode.TryGetValue(target, out var targetEdges)) edgesByNode[target] = targetEdges = [];
                targetEdges.Add(edge);
            }

            if (edge.SourcePinId is not null && (!pins.TryGetValue(edge.SourcePinId, out var sourcePin) || sourcePin.IsInput))
                diagnostics.Add(new("ACT_EDGE_SOURCE_PIN", edge.Id, "始点ピンは出力ピンでなければなりません。"));
            if (edge.TargetPinId is not null && (!pins.TryGetValue(edge.TargetPinId, out var targetPin) || !targetPin.IsInput))
                diagnostics.Add(new("ACT_EDGE_TARGET_PIN", edge.Id, "終点ピンは入力ピンでなければなりません。"));
            if (edge.SourcePinId is not null && pins.TryGetValue(edge.SourcePinId, out var declaredSourcePin))
            {
                var declaredSource = ResolveEndpoint(edge.Source, nodes, pins);
                if (declaredSource is null || declaredSource != declaredSourcePin.NodeId)
                    diagnostics.Add(new("ACT_EDGE_SOURCE_PIN_OWNER", edge.Id, $"SourcePin '{edge.SourcePinId}' belongs to action '{declaredSourcePin.NodeId}', not '{declaredSource}'."));
            }
            if (edge.TargetPinId is not null && pins.TryGetValue(edge.TargetPinId, out var declaredTargetPin))
            {
                var declaredTarget = ResolveEndpoint(edge.Target, nodes, pins);
                if (declaredTarget is null || declaredTarget != declaredTargetPin.NodeId)
                    diagnostics.Add(new("ACT_EDGE_TARGET_PIN_OWNER", edge.Id, $"TargetPin '{edge.TargetPinId}' belongs to action '{declaredTargetPin.NodeId}', not '{declaredTarget}'."));
            }
            foreach (var constraint in edge.Constraints)
            {
                CheckId(constraint.Id, edge.Id, "ACT_CONSTRAINT_ID");
                if (string.IsNullOrWhiteSpace(constraint.Expression))
                    diagnostics.Add(new("ACT_CONSTRAINT", constraint.Id, "制約式を指定してください。"));
            }

            if (source is not null && target is not null && edge is UmlControlFlow
                && (nodes[source].Kind is UmlActivityNodeKind.CentralBuffer or UmlActivityNodeKind.DataStore
                    || nodes[target].Kind is UmlActivityNodeKind.CentralBuffer or UmlActivityNodeKind.DataStore))
            {
                diagnostics.Add(new("ACT_CONTROL_OBJECT", edge.Id, "オブジェクトノードを結ぶエッジは ObjectFlow を使用してください。"));
            }
            var sourceUsesPin = pins.ContainsKey(edge.SourcePinId ?? edge.Source);
            var targetUsesPin = pins.ContainsKey(edge.TargetPinId ?? edge.Target);
            if (edge is UmlControlFlow && (sourceUsesPin || targetUsesPin))
                diagnostics.Add(new("ACT_CONTROL_PIN", edge.Id, "ControlFlow の端にピンは指定できません。"));
            if (edge is UmlObjectFlow
                && ((source is not null && nodes[source].Kind == UmlActivityNodeKind.Action && !sourceUsesPin)
                    || (target is not null && nodes[target].Kind == UmlActivityNodeKind.Action && !targetUsesPin)))
            {
                diagnostics.Add(new("ACT_OBJECT_EXECUTABLE", edge.Id, "ObjectFlow は ExecutableNode へ直接接続できません。入力または出力ピンを指定してください。"));
            }
        }

        foreach (var partition in partitions.Values)
            if (!string.IsNullOrWhiteSpace(partition.Represents) && !ids.Contains(partition.Represents))
                diagnostics.Add(new("ACT_PARTITION_REPRESENTS", partition.Id, $"Partition Represents '{partition.Represents}' is undefined."));

        foreach (var region in regions.Values)
        {
            var members = region.NodeIds.ToHashSet(StringComparer.Ordinal);
            foreach (var edgeId in region.InterruptingEdgeIds)
            {
                if (!edgesById.TryGetValue(edgeId, out var interruptingEdge)) continue;
                var source = ResolveEndpoint(interruptingEdge.SourcePinId ?? interruptingEdge.Source, nodes, pins);
                var target = ResolveEndpoint(interruptingEdge.TargetPinId ?? interruptingEdge.Target, nodes, pins);
                if (source is not null && !members.Contains(source))
                    diagnostics.Add(new("ACT_REGION_INTERRUPT_SOURCE", region.Id, $"Interrupting edge '{edgeId}' starts outside the region."));
                if (target is not null && members.Contains(target))
                    diagnostics.Add(new("ACT_REGION_INTERRUPT_TARGET", region.Id, $"Interrupting edge '{edgeId}' targets a node inside the region."));
            }
        }

        foreach (var region in diagram.InterruptibleRegions)
            foreach (var edgeId in region.InterruptingEdgeIds)
                if (!edgeIds.Contains(edgeId))
                    diagnostics.Add(new("ACT_REGION_EDGE", region.Id, $"割込みエッジ '{edgeId}' が見つかりません。"));

        foreach (var node in nodes.Values)
        {
            var inCount = incoming[node.Id];
            var outCount = outgoing[node.Id];
            switch (node.Kind)
            {
                case UmlActivityNodeKind.Initial when inCount > 0:
                    diagnostics.Add(new("ACT_INITIAL_INCOMING", node.Id, "InitialNode に入力エッジは指定できません。"));
                    break;
                case UmlActivityNodeKind.ActivityFinal or UmlActivityNodeKind.FlowFinal when outCount > 0:
                    diagnostics.Add(new("ACT_FINAL_OUTGOING", node.Id, "終了ノードから出力することはできません。"));
                    break;
                case UmlActivityNodeKind.Decision:
                    if (inCount is < 1 or > 2)
                        diagnostics.Add(new("ACT_DECISION_INCOMING", node.Id, "DecisionNode の入力は 1 本または 2 本です。"));
                    if (outCount == 0)
                        diagnostics.Add(new("ACT_DECISION_OUTGOING", node.Id, "DecisionNode には出力エッジが必要です。"));
                    break;
                case UmlActivityNodeKind.Fork when inCount != 1:
                    diagnostics.Add(new("ACT_FORK_INCOMING", node.Id, "ForkNode の入力は 1 本です。"));
                    break;
                case UmlActivityNodeKind.Merge or UmlActivityNodeKind.Join when outCount != 1:
                    diagnostics.Add(new("ACT_NODE_OUTGOING", node.Id, "MergeNode と JoinNode の出力は 1 本です。"));
                    break;
            }

            if (!edgesByNode.TryGetValue(node.Id, out var incident)) continue;
            var incomingKinds = incident.Where(edge => ResolveEndpoint(edge.TargetPinId ?? edge.Target, nodes, pins) == node.Id)
                .Select(edge => edge.Kind).Distinct().ToHashSet();
            var outgoingKinds = incident.Where(edge => ResolveEndpoint(edge.SourcePinId ?? edge.Source, nodes, pins) == node.Id)
                .Select(edge => edge.Kind).Distinct().ToHashSet();
            if (node.Kind == UmlActivityNodeKind.Initial && outgoingKinds.Contains(UmlActivityEdgeKind.ObjectFlow))
                diagnostics.Add(new("ACT_INITIAL_FLOW_KIND", node.Id, "InitialNode の出力は ControlFlow でなければなりません。"));
            if (node.Kind is UmlActivityNodeKind.Fork or UmlActivityNodeKind.Merge or UmlActivityNodeKind.Join
                && incomingKinds.Concat(outgoingKinds).Distinct().Count() > 1)
                diagnostics.Add(new("ACT_NODE_FLOW_KIND", node.Id, "ForkNode、MergeNode、JoinNode は同種のフローだけを接続します。"));
            if (node.Kind == UmlActivityNodeKind.Decision)
            {
                if (outgoingKinds.Count > 1)
                    diagnostics.Add(new("ACT_DECISION_FLOW_KIND", node.Id, "DecisionNode の出力は同種のフローだけを接続します。"));
                else if (incomingKinds.Count > 0 && outgoingKinds.Count > 0
                    && !incomingKinds.SetEquals(outgoingKinds)
                    && !(incomingKinds.SetEquals([UmlActivityEdgeKind.ObjectFlow]) && outgoingKinds.SetEquals([UmlActivityEdgeKind.ControlFlow])))
                    diagnostics.Add(new("ACT_DECISION_FLOW_KIND", node.Id, "DecisionNode は同種の入力・出力フローを接続します。"));
            }
        }

        return diagnostics;
    }

    private static string? ResolveEndpoint(
        string endpoint,
        IReadOnlyDictionary<string, UmlActivityNode> nodes,
        IReadOnlyDictionary<string, (string NodeId, bool IsInput)> pins) =>
        nodes.ContainsKey(endpoint) ? endpoint : pins.TryGetValue(endpoint, out var pin) ? pin.NodeId : null;
}
