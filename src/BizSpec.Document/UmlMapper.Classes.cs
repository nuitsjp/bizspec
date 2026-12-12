using BizSpec.Core.Models;
using BizSpec.Uml;

namespace BizSpec.Document;

/// <summary>Converts the logical business-object model into independent UML elements.</summary>
public static partial class UmlMapper
{
    public const string DefaultPackageName = "ビジネスオブジェクト";

    public static UmlClassDiagram ToClassDiagram(BizSpecModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var packages = model.Objects.Select(GroupOf).Distinct(StringComparer.Ordinal)
            .Select(name => new UmlPackage(PackageId(name), name)).ToArray();
        var classes = model.Objects.Select(MapClass).ToArray();

        var relationOrdinals = new Dictionary<(string Source, string Target, UmlRelationshipKind Kind), int>();
        var relationships = new List<UmlClassRelationship>();
        foreach (var obj in model.Objects)
        {
            var sourceId = ClassId(obj.Id);
            if (!string.IsNullOrWhiteSpace(obj.Extends))
            {
                var targetId = ClassId(obj.Extends);
                var id = NextRelationId(sourceId, targetId, UmlRelationshipKind.Generalization);
                relationships.Add(new(id, UmlRelationshipKind.Generalization, sourceId, targetId));
            }
            foreach (var relation in obj.Relations)
            {
                var relationKind = string.IsNullOrWhiteSpace(relation.Kind) ? "association" : relation.Kind;
                var (kind, aggregation) = relationKind switch
                {
                    "association" => (UmlRelationshipKind.Association, UmlAggregationKind.None),
                    "composition" => (UmlRelationshipKind.Association, UmlAggregationKind.Composite),
                    "aggregation" => (UmlRelationshipKind.Association, UmlAggregationKind.Shared),
                    "dependency" => (UmlRelationshipKind.Dependency, UmlAggregationKind.None),
                    _ => throw new InvalidDataException($"オブジェクト '{obj.Id}' の関係 '{relation.Kind}' を変換できません。")
                };
                var targetId = ClassId(relation.To);
                var relId = NextRelationId(sourceId, targetId, kind);
                var ends = kind == UmlRelationshipKind.Association
                    ? new[]
                    {
                        new UmlAssociationEnd($"{relId}:source", sourceId) { IsNavigable = false },
                        // UML stores aggregation on the part's property, opposite the diamond.
                        new UmlAssociationEnd($"{relId}:target", targetId)
                        {
                            Aggregation = aggregation,
                            Multiplicity = NullIfWhiteSpace(relation.Multiplicity),
                        },
                    }
                    : Array.Empty<UmlAssociationEnd>();
                relationships.Add(new UmlClassRelationship(relId, kind, sourceId, targetId)
                {
                    Name = RelationshipName(kind, relation.Label, relation.Multiplicity),
                    Ends = ends,
                });
            }
        }

        return new UmlClassDiagram("classes", $"{model.Manifest.Name} クラス図", classes, packages, relationships);

        string NextRelationId(string sourceId, string targetId, UmlRelationshipKind kind)
        {
            var key = (sourceId, targetId, kind);
            var ordinal = relationOrdinals.GetValueOrDefault(key);
            relationOrdinals[key] = ordinal + 1;
            return $"relation:{sourceId}:{kind.ToString().ToLowerInvariant()}:{targetId}:{ordinal}";
        }
    }

    private static UmlClass MapClass(BusinessObject obj)
    {
        var classId = ClassId(obj.Id);
        var stereotype = NullIfWhiteSpace(obj.Stereotype);
        var attributes = new List<UmlAttribute>(obj.Attributes.Count);
        var attributeOrdinals = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var attribute in obj.Attributes)
        {
            var name = attribute.Name ?? "";
            var ordinal = attributeOrdinals.GetValueOrDefault(name);
            attributeOrdinals[name] = ordinal + 1;
            var attrId = $"{classId}:attribute:{name}:{ordinal}";
            attributes.Add(new UmlAttribute(attrId, name)
            {
                Description = attribute.Description ?? "",
                Type = NullIfWhiteSpace(attribute.Type),
            });
        }

        return new UmlClass(classId, obj.Name)
        {
            Description = obj.Description,
            PackageId = PackageId(GroupOf(obj)),
            Stereotype = stereotype,
            IsAbstract = string.Equals(stereotype, "abstract", StringComparison.OrdinalIgnoreCase),
            IsInterface = string.Equals(stereotype, "interface", StringComparison.OrdinalIgnoreCase),
            Attributes = attributes,
        };
    }

    internal static string GroupOf(BusinessObject obj) =>
        string.IsNullOrWhiteSpace(obj.Group) ? DefaultPackageName : obj.Group.Trim();

    private const string ClassPrefix = "class:";
    internal static string ClassId(string objectId) => ClassPrefix + objectId;
    internal static string ObjectId(string classId) => classId[ClassPrefix.Length..];

    private static string PackageId(string packageName) => $"package:{packageName}";

    private static string? RelationshipName(UmlRelationshipKind kind, string? label, string? multiplicity)
    {
        var name = NullIfWhiteSpace(label);
        if (kind != UmlRelationshipKind.Dependency)
            return name;

        var cardinality = NullIfWhiteSpace(multiplicity);
        if (name is null) return cardinality;
        return cardinality is null ? name : $"{name} ({cardinality})";
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
