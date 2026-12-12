using BizSpec.Core.Models;
using BizSpec.Uml;

namespace BizSpec.Document;

/// <summary>
/// Connects the document business-object model to the independent UML renderer.
/// UML semantics, SVG drawing and layout are implemented by <see cref="UmlClassRenderer"/>.
/// </summary>
public sealed class ClassDiagramSvgRenderer
{
    public const string AllViewKey = "all";
    public const string DefaultGroupName = UmlMapper.DefaultPackageName;

    public static string GroupViewKey(string groupName) => $"group:{groupName}";

    public static string ResolveViewKey(string? groupFilter) =>
        string.IsNullOrWhiteSpace(groupFilter) ? AllViewKey : GroupViewKey(groupFilter);

    public static string GroupOf(BusinessObject obj) =>
        UmlMapper.GroupOf(obj);

    public static bool IsFocusNeighbor(BusinessObject focus, BusinessObject obj) =>
        obj == focus
        || obj.Id == focus.Extends
        || obj.Extends == focus.Id
        || focus.Relations.Any(relation => relation.To == obj.Id)
        || obj.Relations.Any(relation => relation.To == focus.Id);

    public static IReadOnlyList<string> GetOrderedGroups(BizSpecModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var groups = new List<string>();
        foreach (var obj in model.Objects)
        {
            var group = GroupOf(obj);
            if (seen.Add(group)) groups.Add(group);
        }
        return groups;
    }

    public string Render(
        BizSpecModel model,
        string? groupFilter = null,
        string? markerSuffix = null,
        bool includeLayoutHandles = false,
        string? focusObjectId = null) =>
        RenderCore(model, UmlMapper.ToClassDiagram(model), groupFilter, markerSuffix, includeLayoutHandles, focusObjectId, useSharedMarkers: false);

    internal string RenderCore(
        BizSpecModel model,
        UmlClassDiagram diagram,
        string? groupFilter = null,
        string? markerSuffix = null,
        bool includeLayoutHandles = false,
        string? focusObjectId = null,
        bool useSharedMarkers = false)
    {
        ArgumentNullException.ThrowIfNull(model);
        var focusClassId = focusObjectId is null ? null : UmlMapper.ClassId(focusObjectId);
        var viewLayout = focusObjectId is null
            ? model.ClassDiagramLayout?.Views.GetValueOrDefault(ResolveViewKey(groupFilter))
            : null;
        var options = new UmlClassRenderOptions
        {
            PackageFilter = groupFilter,
            FocusClassId = focusClassId,
            MarkerSuffix = markerSuffix,
            IncludeLayoutHandles = includeLayoutHandles,
            UseSharedMarkers = useSharedMarkers,
            DefaultPackageName = DefaultGroupName,
            ExternalPackageName = "参照グループの参照先",
            Layout = ConvertLayout(viewLayout),
            ElementIdResolver = UmlMapper.ObjectId,
            ClassLinkResolver = focusObjectId is null
                ? null
                : classId => classId == focusClassId ? null : $"#/business/objects/{UmlMapper.ObjectId(classId)}",
        };
        return new UmlClassRenderer().Render(diagram, options);
    }

    internal static UmlClassViewLayout? ConvertLayout(ClassDiagramViewLayout? source)
    {
        if (source is null) return null;
        var target = new UmlClassViewLayout();
        foreach (var (id, node) in source.Nodes)
            target.Nodes[UmlMapper.ClassId(id)] = new UmlClassNodeLayout(node.X, node.Y)
            {
                Width = node.W,
                Height = node.H,
            };
        foreach (var (id, inheritance) in source.Inheritances)
        {
            target.Inheritances[UmlMapper.ClassId(id)] = new UmlClassInheritanceLayout
            {
                Side = inheritance.Side,
                Anchor = inheritance.Anchor,
                Bus = inheritance.Bus,
                BusX = inheritance.BusX,
                ChildSide = inheritance.ChildSide,
                ChildSides = inheritance.ChildSides?.ToDictionary(pair => UmlMapper.ClassId(pair.Key), pair => pair.Value, StringComparer.Ordinal),
                ChildAnchors = inheritance.ChildAnchors?.ToDictionary(pair => UmlMapper.ClassId(pair.Key), pair => pair.Value, StringComparer.Ordinal),
                Label = inheritance.Label,
                LabelPosition = inheritance.LabelPos,
            };
        }
        foreach (var edge in source.Edges)
        {
            var converted = new UmlClassEdgeLayout
            {
                From = UmlMapper.ClassId(edge.From),
                To = UmlMapper.ClassId(edge.To),
                Label = edge.Label,
                FromSide = edge.FromSide,
                ToSide = edge.ToSide,
                FromPosition = edge.FromPos,
                ToPosition = edge.ToPos,
                LabelPosition = edge.LabelPos is { Count: 2 } ? new UmlPoint(edge.LabelPos[0], edge.LabelPos[1]) : null,
                Hide = edge.Hide,
            };
            foreach (var point in edge.Points)
                if (point.Count >= 2) converted.Points.Add(new UmlPoint(point[0], point[1]));
            target.Edges.Add(converted);
        }
        foreach (var (name, band) in source.Bands)
            target.Packages[name] = new UmlClassBandLayout(band.X, band.Y, band.W, band.H);
        return target;
    }
}
