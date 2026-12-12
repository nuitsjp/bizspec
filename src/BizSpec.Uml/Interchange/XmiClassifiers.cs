using System.Xml.Linq;
using static BizSpec.Uml.UmlXmi;

namespace BizSpec.Uml;

internal sealed partial class XmiWriter
{
    private readonly Dictionary<string, string> _types = new(StringComparer.Ordinal);

    // Features are named within their classifier or operation. Qualify their XMI ids
    // so that two classes can both declare a property with the local id "number".
    private XElement Member(string property, string type, string id, string name)
    {
        var item = Element(property, type, name: name);
        item.SetAttributeValue(Xmi + "id", $"m{ordinal}_{_serial}_{System.Xml.XmlConvert.EncodeLocalName(id)}");
        return item;
    }

    private void Classes(UmlClassDiagram diagram)
    {
        var packages = diagram.Packages.ToDictionary(p => p.Id, p => Element("packagedElement", "Package", p.Id, p.Name));
        foreach (var p in diagram.Packages)
            (p.ParentId is null ? _package : packages[p.ParentId]).Add(packages[p.Id]);

        var classifiers = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var c in diagram.Classes)
        {
            var cls = PackageElement(c.IsInterface ? "Interface" : "Class", c.Id, c.Name,
                c.PackageId is null ? _package : packages[c.PackageId]);
            classifiers.Add(c.Id, cls);
        }
        foreach (var group in diagram.Classes.GroupBy(c => c.Name).Where(g => g.Count() == 1))
            _types.Add(group.Key, Id(group.Single().Id));

        // Reading groups classifiers by owning package. Allocate auxiliary IDs
        // independently of that traversal, preserving display order within each package.
        foreach (var c in diagram.Classes.OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            var cls = classifiers[c.Id];
            if (c.IsAbstract) cls.SetAttributeValue("isAbstract", true);
            if (c.Stereotype is { Length: > 0 } keyword) Comment(cls, $"«{keyword}»");
            Comment(cls, c.Description);
            foreach (var a in c.Attributes)
            {
                var property = Member("ownedAttribute", "Property", a.Id, a.Name);
                Comment(property, a.Description);
                Feature(property, a.Visibility, a.IsStatic);
                if (a.IsReadOnly) property.SetAttributeValue("isReadOnly", true);
                Typed(property, a.Type, a.Multiplicity, a.DefaultValue);
                cls.Add(property);
            }
            foreach (var op in c.Operations)
            {
                var method = Member("ownedOperation", "Operation", op.Id, op.Name);
                Feature(method, op.Visibility, op.IsStatic);
                if (op.IsAbstract) method.SetAttributeValue("isAbstract", true);
                foreach (var p in op.Parameters)
                {
                    var param = Member("ownedParameter", "Parameter", p.Id, p.Name);
                    Feature(param, p.Visibility, false);
                    param.SetAttributeValue("direction", p.Direction == UmlParameterDirection.InOut ? "inout" : Literal(p.Direction));
                    Typed(param, p.Type, p.Multiplicity, p.DefaultValue);
                    method.Add(param);
                }
                if (op.ReturnType is not null || op.ReturnMultiplicity is not null)
                {
                    var result = Element("ownedParameter", "Parameter");
                    result.SetAttributeValue("direction", "return");
                    Typed(result, op.ReturnType, op.ReturnMultiplicity);
                    method.Add(result);
                }
                cls.Add(method);
            }
        }

        foreach (var rel in diagram.Relationships)
        {
            var source = classifiers[rel.SourceId];
            switch (rel.Kind)
            {
                case UmlRelationshipKind.Generalization:
                    Generalization(source, rel.Id, rel.TargetId);
                    break;
                case UmlRelationshipKind.Association:
                    WriteAssociation(rel);
                    break;
                case UmlRelationshipKind.Realization:
                    var realization = Element("interfaceRealization", "InterfaceRealization", rel.Id, rel.Name);
                    realization.SetAttributeValue("contract", Id(rel.TargetId));
                    realization.SetAttributeValue("client", Id(rel.SourceId));
                    realization.SetAttributeValue("supplier", Id(rel.TargetId));
                    source.Add(realization);
                    break;
                case UmlRelationshipKind.Dependency:
                    var dependency = PackageElement("Dependency", rel.Id, rel.Name);
                    dependency.SetAttributeValue("client", Id(rel.SourceId));
                    dependency.SetAttributeValue("supplier", Id(rel.TargetId));
                    break;
            }
        }
    }

    private void WriteAssociation(UmlClassRelationship rel)
    {
        var association = PackageElement("Association", rel.Id, rel.Name);
        var navigable = new List<string>();
        if (rel.Ends.Count == 0)
            association.Add(AssociationEnd(rel.Id, rel.SourceId), AssociationEnd(rel.Id, rel.TargetId));
        var ordered = rel.Reversed ? rel.Ends.Reverse() : rel.Ends;
        foreach (var end in ordered)
        {
            var e = AssociationEnd(rel.Id, end.TypeId, end.Id, end.Name);
            Feature(e, end.Visibility, false);
            if (end.Aggregation != UmlAggregationKind.None) e.SetAttributeValue("aggregation", Literal(end.Aggregation));
            if (end.IsNavigable) navigable.Add(Id(end.Id));
            Multiplicity(e, end.Multiplicity);
            association.Add(e);
        }
        association.SetAttributeValue("memberEnd", string.Join(" ", association.Elements("ownedEnd").Select(e => Required(e, Xmi + "id"))));
        if (navigable.Count > 0) association.SetAttributeValue("navigableOwnedEnd", string.Join(" ", navigable));
    }

    private static void Feature(XElement e, UmlVisibility visibility, bool isStatic)
    {
        if (visibility != UmlVisibility.Unspecified) e.SetAttributeValue("visibility", Literal(visibility));
        if (isStatic) e.SetAttributeValue("isStatic", true);
    }

    private void Typed(XElement e, string? type, string? multiplicity, string? defaultValue = null)
    {
        if (!string.IsNullOrEmpty(type))
        {
            if (!_types.TryGetValue(type, out var reference))
            {
                var data = PackageElement("DataType", null, type);
                reference = Required(data, Xmi + "id");
                _types.Add(type, reference);
            }
            e.SetAttributeValue("type", reference);
        }
        Multiplicity(e, multiplicity);
        if (defaultValue is not null)
        {
            var value = Element("defaultValue", "LiteralString");
            value.SetAttributeValue("value", defaultValue);
            e.Add(value);
        }
    }

    private void Multiplicity(XElement e, string? multiplicity)
    {
        if (multiplicity is null) return;
        if (!UmlMultiplicity.TryParse(multiplicity, out var lower, out var upper))
            throw new InvalidDataException($"多重度 '{multiplicity}' の範囲が不正です。");
        var minimum = Element("lowerValue", "LiteralInteger");
        minimum.SetAttributeValue("value", lower);
        var maximum = Element("upperValue", "LiteralUnlimitedNatural");
        maximum.SetAttributeValue("value", upper);
        e.Add(minimum, maximum);
    }
}

internal sealed partial class XmiReader
{
    private UmlClassDiagram Classes(XElement scope, string id, string name)
    {
        var classes = new List<UmlClass>();
        var packages = new List<UmlPackage>();
        var relationships = new List<UmlClassRelationship>();
        foreach (var e in scope.Descendants("packagedElement"))
        {
            var parent = e.Parent == scope ? null : Local(e.Parent!);
            switch (TypeOf(e))
            {
                case "Package":
                    packages.Add(new(Local(e), Name(e)) { ParentId = parent });
                    break;
                case "Class" or "Interface":
                    var keyword = Body(e.Element("ownedComment"));
                    var stereotype = keyword is { Length: > 2 } && keyword[0] == '«' && keyword[^1] == '»' ? keyword[1..^1] : null;
                    classes.Add(new(Local(e), Name(e))
                    {
                        PackageId = parent, IsAbstract = Flag(e, "isAbstract"), IsInterface = TypeOf(e) == "Interface",
                        Stereotype = stereotype, Description = Description(e, skip: stereotype is null ? 0 : 1),
                        Attributes = e.Elements("ownedAttribute").Where(a => a.Attribute("association") is null)
                            .Select(a => new UmlAttribute(Local(a), Name(a))
                            {
                                Description = Description(a),
                                Visibility = Visibility(a), Type = TypeName(a), IsStatic = Flag(a, "isStatic"),
                                IsReadOnly = Flag(a, "isReadOnly"), Multiplicity = Multiplicity(a), DefaultValue = Body(a.Element("defaultValue"))
                            }).ToList(),
                        Operations = e.Elements("ownedOperation").Select(Operation).ToList()
                    });
                    foreach (var g in e.Elements("generalization"))
                        relationships.Add(new(Local(g), UmlRelationshipKind.Generalization, Local(e), Ref(g, "general")));
                    foreach (var r in e.Elements("interfaceRealization"))
                        relationships.Add(new(Local(r), UmlRelationshipKind.Realization, Local(e), Ref(r, "contract"))
                            { Name = (string?)r.Attribute("name") });
                    break;
                case "Association":
                    var members = Ends(e);
                    if (IsUseCaseAssociation(members)) break;
                    var navigable = References((string?)e.Attribute("navigableOwnedEnd"));
                    foreach (var key in navigable)
                        if (!members.Contains(Reference(e, key))) throw Error(e, $"関連に '{key}' という関連端がありません。");
                    var ends = members.Select(end => new UmlAssociationEnd(Local(end), Ref(end, "type"))
                    {
                        Name = (string?)end.Attribute("name"), Multiplicity = Multiplicity(end), Visibility = Visibility(end),
                        IsNavigable = end.Name == "ownedAttribute" || navigable.Contains(Required(end, Xmi + "id")),
                        Aggregation = EnumValue(end, "aggregation", UmlAggregationKind.None)
                    }).ToArray();
                    var implicitEnds = _ownIds && members.All(end => Required(end, Xmi + "id").StartsWith('a'));
                    relationships.Add(new(Local(e), UmlRelationshipKind.Association, ends[0].TypeId, ends[1].TypeId)
                        { Name = (string?)e.Attribute("name"), Ends = implicitEnds ? [] : ends });
                    break;
                case "Realization" or "Dependency":
                    var kind = TypeOf(e) == "Realization" ? UmlRelationshipKind.Realization : UmlRelationshipKind.Dependency;
                    relationships.Add(new(Local(e), kind, Ref(e, "client"), Ref(e, "supplier")) { Name = (string?)e.Attribute("name") });
                    break;
            }
        }
        return new(id, name, classes, packages, relationships);
    }

    private UmlOperation Operation(XElement o)
    {
        var parameters = o.Elements("ownedParameter").ToList();
        var outputs = parameters.Where(p => (string?)p.Attribute("direction") == "return").ToList();
        if (outputs.Count > 1) throw Error(o, "操作の戻り値は1つだけ指定してください。");
        var output = outputs.SingleOrDefault();
        if (output is not null && Name(output).Length > 0)
            output = null; // Preserve a named result as a return parameter, including its local id.
        return new(Local(o), Name(o))
        {
            Visibility = Visibility(o), IsAbstract = Flag(o, "isAbstract"), IsStatic = Flag(o, "isStatic"),
            ReturnType = output is null ? null : TypeName(output),
            ReturnMultiplicity = output is null ? null : Multiplicity(output),
            Parameters = parameters.Where(p => p != output).Select(p => new UmlParameter(Local(p), Name(p))
            {
                Direction = (string?)p.Attribute("direction") == "inout" ? UmlParameterDirection.InOut :
                    EnumValue(p, "direction", UmlParameterDirection.In),
                Visibility = Visibility(p), Type = TypeName(p), Multiplicity = Multiplicity(p), DefaultValue = Body(p.Element("defaultValue"))
            }).ToList()
        };
    }

    private string? TypeName(XElement e)
    {
        if (e.Attribute("type") is { } type) return Name(Reference(e, type.Value));
        if (e.Element("type")?.Attribute("href") is not { } href) return null;
        var parts = href.Value.Split('#');
        if (parts.Length == 2 && parts[0] == "http://www.omg.org/spec/UML/20161101/PrimitiveTypes.xmi") return parts[1];
        throw Error(e, $"外部の型を解決できません。'{href.Value}'");
    }

    private static UmlVisibility Visibility(XElement e) => EnumValue(e, "visibility", UmlVisibility.Unspecified);

    private static string? Multiplicity(XElement e)
    {
        var low = e.Element("lowerValue");
        var high = e.Element("upperValue");
        if (low is null && high is null) return null;
        var lower = low is null ? "1" : (string?)low.Attribute("value") ?? "0";
        var upper = high is null ? "1" : (string?)high.Attribute("value") ?? "0";
        return lower == upper ? lower : $"{lower}..{upper}";
    }
}
