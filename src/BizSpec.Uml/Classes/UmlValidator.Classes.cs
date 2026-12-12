namespace BizSpec.Uml;

public static partial class UmlValidator
{
    /// <summary>Validates the semantic boundaries required by a UML 2.5.1 class diagram.</summary>
    public static IReadOnlyList<UmlDiagnostic> Validate(UmlClassDiagram diagram)
    {
        ArgumentNullException.ThrowIfNull(diagram);

        var diagnostics = new List<UmlDiagnostic>();
        var allIds = new Dictionary<string, string>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(diagram.Id))
            Add("missing_id", diagram.Id, "クラス図のIDは必須です。");
        if (string.IsNullOrWhiteSpace(diagram.Name))
            Add("empty_name", diagram.Id, "クラス図の名前は必須です。");

        foreach (var package in diagram.Packages)
        {
            CheckId(package.Id, package.Id, "パッケージ");
            if (string.IsNullOrWhiteSpace(package.Name))
                Add("empty_name", package.Id, "パッケージの名前は必須です。");
            if (package.ParentId is not null && !diagram.Packages.Any(p => p.Id == package.ParentId))
                Add("missing_package_parent", package.Id, $"パッケージの親 '{package.ParentId}' が存在しません。");
        }

        var classesById = new Dictionary<string, UmlClass>(StringComparer.Ordinal);
        foreach (var classifier in diagram.Classes)
        {
            CheckId(classifier.Id, classifier.Id, "クラス");
            if (string.IsNullOrWhiteSpace(classifier.Name))
                Add("empty_name", classifier.Id, "クラスの名前は必須です。");
            if (!classesById.TryAdd(classifier.Id, classifier))
                Add("duplicate_id", classifier.Id, "クラスのIDは図中で一意でなければなりません。");
            if (classifier.PackageId is not null && !diagram.Packages.Any(p => p.Id == classifier.PackageId))
                Add("missing_package", classifier.Id, $"パッケージ '{classifier.PackageId}' が存在しません。");

            var memberIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var attribute in classifier.Attributes)
            {
                CheckMember(attribute.Id, attribute.Name, classifier.Id, memberIds, "属性");
                if (attribute.Type is { Length: 0 })
                    Add("empty_type", attribute.Id, "属性の型は空にできません。");
                CheckMultiplicity(attribute.Multiplicity, attribute.Id, "属性");
            }

            foreach (var operation in classifier.Operations)
            {
                CheckMember(operation.Id, operation.Name, classifier.Id, memberIds, "操作");
                CheckMultiplicity(operation.ReturnMultiplicity, operation.Id, "操作の戻り値");
                var returnParameters = operation.Parameters
                    .Where(parameter => parameter.Direction == UmlParameterDirection.Return)
                    .ToArray();
                if (returnParameters.Length > 1)
                    Add("multiple_return_values", operation.Id, "操作の戻り値は1つだけ指定できます。");
                if (returnParameters.Length > 0
                    && (operation.ReturnType is not null || operation.ReturnMultiplicity is not null))
                    Add("duplicate_return_value", operation.Id, "操作の戻り値をプロパティと戻り値引数の両方で指定できません。");

                var parameterIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var parameter in operation.Parameters)
                {
                    CheckMember(parameter.Id, parameter.Name, operation.Id, parameterIds, "引数");
                    CheckMultiplicity(parameter.Multiplicity, parameter.Id, "引数");
                }
            }
        }

        foreach (var relationship in diagram.Relationships)
        {
            CheckId(relationship.Id, relationship.Id, "関係");
            if (!classesById.ContainsKey(relationship.SourceId))
                Add("missing_source", relationship.Id, $"関係の始点 '{relationship.SourceId}' が存在しません。");
            if (!classesById.ContainsKey(relationship.TargetId))
                Add("missing_target", relationship.Id, $"関係の終点 '{relationship.TargetId}' が存在しません。");
            if (relationship.SourceId == relationship.TargetId
                && relationship.Kind is UmlRelationshipKind.Generalization or UmlRelationshipKind.Realization)
                Add("self_relationship", relationship.Id, "汎化または実現の関係は自分自身を終点にできません。");

            if (relationship.Kind == UmlRelationshipKind.Association)
            {
                if (relationship.Ends.Count is not (0 or 2))
                    Add("association_end_count", relationship.Id, "関連には関連端が2つ必要です。");
                // The two ends are interpreted by TypeId, not by their list
                // position, so XMI with the ends in reverse order is valid.
                if (relationship.Ends.Count == 2
                    && (relationship.SourceEnd!.TypeId != relationship.SourceId
                        || relationship.TargetEnd!.TypeId != relationship.TargetId))
                    Add("association_endpoint_mismatch", relationship.Id, "関連端は関係の始点と終点のクラスを参照しなければなりません。");
                if (relationship.Ends.Count(e => e.Aggregation != UmlAggregationKind.None) > 1)
                    Add("aggregate_ends", relationship.Id, "集約または合成は関連の片側にだけ指定できます。");
                foreach (var end in relationship.Ends)
                {
                    CheckId(end.Id, relationship.Id, "関連端");
                    if (!classesById.ContainsKey(end.TypeId))
                        Add("missing_end_type", end.Id, $"関連端の型 '{end.TypeId}' が存在しません。");
                    if (end.Aggregation is not (UmlAggregationKind.None or UmlAggregationKind.Shared or UmlAggregationKind.Composite))
                        Add("invalid_aggregation", end.Id, "関連端の集約種別が不正です。");
                    CheckMultiplicity(end.Multiplicity, end.Id, "関連端");
                }
            }
            else if (relationship.Ends.Count > 0)
            {
                Add("relationship_ends_not_allowed", relationship.Id, "関連端を定義できる関係は関連だけです。");
            }

            if (relationship.Kind == UmlRelationshipKind.Realization
                && classesById.TryGetValue(relationship.TargetId, out var realized)
                && !realized.IsInterface)
                Add("realization_target_not_interface", relationship.Id, "実現の終点はインターフェイスでなければなりません。");
        }

        CheckPackageCycles();
        CheckGeneralizationCycles();
        return diagnostics;

        void CheckId(string id, string elementId, string elementKind)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                Add("missing_id", elementId, $"UML{elementKind}のIDは必須です。");
                return;
            }

            if (!allIds.TryAdd(id, elementKind))
                Add("duplicate_id", id, "UML要素のIDは図中で一意でなければなりません。");
        }

        void CheckMember(string id, string name, string ownerId, HashSet<string> memberIds, string kind)
        {
            // UML member identifiers are scoped by their owning classifier or
            // operation.  XMI exporters may derive globally unique IDs later;
            // the semantic model only requires uniqueness in that owner scope.
            if (string.IsNullOrWhiteSpace(id))
                Add("missing_id", ownerId, $"UML{kind}のIDは必須です。");
            if (string.IsNullOrWhiteSpace(name))
                Add("empty_name", id, $"UML{kind}の名前は必須です。");
            if (!memberIds.Add(id))
                Add("duplicate_member_id", id, $"{kind}のIDがクラス '{ownerId}' 内で重複しています。");
        }

        void CheckPackageCycles()
        {
            var packages = diagram.Packages
                .GroupBy(p => p.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var visiting = new HashSet<string>(StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            foreach (var package in diagram.Packages)
                VisitPackage(package.Id);

            void VisitPackage(string id)
            {
                if (visited.Contains(id)) return;
                if (!visiting.Add(id))
                {
                    Add("package_cycle", id, "パッケージの包含は循環できません。");
                    return;
                }
                if (packages[id].ParentId is { } parent && packages.ContainsKey(parent)) VisitPackage(parent);
                visiting.Remove(id);
                visited.Add(id);
            }
        }

        void CheckGeneralizationCycles()
        {
            var next = diagram.Relationships
                .Where(r => r.Kind == UmlRelationshipKind.Generalization)
                .GroupBy(r => r.SourceId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(r => r.TargetId).ToArray(), StringComparer.Ordinal);
            var visiting = new HashSet<string>(StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            foreach (var source in next.Keys) VisitGeneralization(source);

            void VisitGeneralization(string source)
            {
                if (visited.Contains(source)) return;
                if (!visiting.Add(source))
                {
                    Add("generalization_cycle", source, "汎化は循環できません。");
                    return;
                }
                if (next.TryGetValue(source, out var targets))
                    foreach (var target in targets) VisitGeneralization(target);
                visiting.Remove(source);
                visited.Add(source);
            }
        }

        void CheckMultiplicity(string? value, string elementId, string elementKind)
        {
            if (value is not null && !UmlMultiplicity.TryParse(value, out _, out _))
                Add("invalid_multiplicity", elementId, $"{elementKind}の多重度 '{value}' が不正です。");
        }

        void Add(string code, string elementId, string message) => diagnostics.Add(new UmlDiagnostic(code, elementId, message));
    }
}
