using System.Xml.Linq;
using static BizSpec.Uml.UmlXmi;

namespace BizSpec.Uml;

internal sealed partial class XmiWriter
{
    private void UseCases(UmlUseCaseDiagram diagram)
    {
        var elements = new Dictionary<string, XElement>(StringComparer.Ordinal);
        if (diagram.Subject is { } subject) PackageElement("Class", subject.Id, subject.Name);
        foreach (var actor in diagram.Actors)
        {
            var e = PackageElement("Actor", actor.Id, actor.Name);
            Comment(e, actor.Description);
            if (actor.IsAbstract) e.SetAttributeValue("isAbstract", true);
            elements.Add(actor.Id, e);
        }
        foreach (var c in diagram.UseCases)
        {
            var e = PackageElement("UseCase", c.Id, c.Name);
            Comment(e, c.Description);
            if (diagram.Subject is not null) e.SetAttributeValue("subject", Id(diagram.Subject.Id));
            if (c.IsAbstract) e.SetAttributeValue("isAbstract", true);
            foreach (var p in c.ExtensionPoints)
                e.Add(Element("extensionPoint", "ExtensionPoint", p.Id, p.Name));
            elements.Add(c.Id, e);
        }
        foreach (var link in diagram.Relationships.OrderBy(r => r.Kind).ThenBy(r => r.Id, StringComparer.Ordinal))
        {
            var owner = elements[link.Source];
            switch (link.Kind)
            {
                case UmlUseCaseLinkKind.Include:
                    var include = Element("include", "Include", link.Id, link.Name);
                    include.SetAttributeValue("addition", Id(link.Target));
                    owner.Add(include);
                    break;
                case UmlUseCaseLinkKind.Extend:
                    var extend = Element("extend", "Extend", link.Id, link.Name);
                    extend.SetAttributeValue("extendedCase", Id(link.Target));
                    extend.SetAttributeValue("extensionLocation", string.Join(" ", link.ExtensionLocations.Select(Id)));
                    if (link.Condition is not null) extend.Add(Constraint("condition", link.Condition));
                    owner.Add(extend);
                    break;
                case UmlUseCaseLinkKind.Generalization:
                    Generalization(owner, link.Id, link.Target);
                    break;
                case UmlUseCaseLinkKind.Association:
                    var association = PackageElement("Association", link.Id, link.Name);
                    var from = AssociationEnd(link.Id, link.Source);
                    var to = AssociationEnd(link.Id, link.Target);
                    association.SetAttributeValue("memberEnd", $"{Required(from, Xmi + "id")} {Required(to, Xmi + "id")}");
                    association.Add(from, to);
                    break;
            }
        }
    }

    private XElement AssociationEnd(string associationId, string classifierId, string? id = null, string? name = null)
    {
        var end = Element("ownedEnd", "Property", id, name);
        end.SetAttributeValue("type", Id(classifierId));
        end.SetAttributeValue("association", Id(associationId));
        return end;
    }
}

internal sealed partial class XmiReader
{
    private UmlUseCaseDiagram UseCases(XElement scope, string id, string name)
    {
        var actors = new List<UmlActor>();
        var cases = new List<UmlUseCase>();
        var links = new List<UmlUseCaseLink>();
        var subjects = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in scope.Descendants().Where(e => e.Name == "packagedElement" || e.Name == "ownedUseCase"))
        {
            var type = e.Name == "ownedUseCase" ? "UseCase" : TypeOf(e);
            if (type is "UseCase" or "Actor")
            {
                var owner = Local(e);
                if (type == "Actor") actors.Add(new(owner, Name(e), Flag(e, "isAbstract")) { Description = Description(e) });
                else
                {
                    if (e.Name == "ownedUseCase") subjects.Add(Required(e.Parent!, Xmi + "id"));
                    subjects.UnionWith(References((string?)e.Attribute("subject")));
                    cases.Add(new(owner, Name(e), Flag(e, "isAbstract"))
                    {
                        Description = Description(e),
                        ExtensionPoints = e.Elements("extensionPoint").Select(p => new UmlExtensionPoint(Local(p), Name(p))).ToArray()
                    });
                    foreach (var link in e.Elements("include"))
                        links.Add(new(Local(link), owner, Ref(link, "addition"), UmlUseCaseLinkKind.Include)
                            { Name = (string?)link.Attribute("name") });
                    foreach (var link in e.Elements("extend"))
                        links.Add(new(Local(link), owner, Ref(link, "extendedCase"), UmlUseCaseLinkKind.Extend)
                        {
                            Name = (string?)link.Attribute("name"),
                            ExtensionLocations = References(Required(link, "extensionLocation")).Select(point => Local(Reference(link, point))).ToList(),
                            Condition = Body(link.Element("condition")?.Element("specification"))
                        });
                }
                foreach (var g in e.Elements("generalization"))
                    links.Add(new(Local(g), owner, Ref(g, "general"), UmlUseCaseLinkKind.Generalization));
            }
            else if (type == "Association")
            {
                var ends = Ends(e);
                if (!IsUseCaseAssociation(ends)) continue;
                links.Add(new(Local(e), Ref(ends[0], "type"), Ref(ends[1], "type"), UmlUseCaseLinkKind.Association)
                    { Name = (string?)e.Attribute("name") });
            }
        }
        if (subjects.Count > 1) throw Error(scope, "ユースケース図1枚に複数の対象境界を指定できません。");
        if (subjects.Count == 0 && _ownIds && cases.Count == 0)
        {
            var subject = scope.Elements("packagedElement").FirstOrDefault(e => TypeOf(e) == "Class");
            if (subject is not null) subjects.Add(Required(subject, Xmi + "id"));
        }
        var boundary = subjects.Count == 0 ? null : Reference(scope, subjects.Single());
        return new(id, name, actors, cases, links)
        {
            Subject = boundary is null ? null : new(Local(boundary), Name(boundary))
        };
    }

    private bool IsUseCaseAssociation(XElement[] ends) => ends.Any(end =>
    {
        var classifier = Reference(end, Required(end, "type"));
        return classifier.Name == "ownedUseCase" || TypeOf(classifier) is "Actor" or "UseCase";
    });

    private XElement[] Ends(XElement e)
    {
        var ends = e.Attribute("memberEnd") is { } ids ?
            References(ids.Value).Select(id => Reference(e, id)).ToArray() : e.Elements("ownedEnd").ToArray();
        if (ends.Length != 2 || ends[0] == ends[1]) throw Error(e, "関連には異なる2つの関連端を指定してください。");
        foreach (var end in ends)
        {
            if (end.Name != "ownedEnd" && end.Name != "ownedAttribute")
                throw Error(end, "関連端にはプロパティを指定してください。");
            if (end.Name == "ownedEnd" && end.Parent != e ||
                end.Attribute("association") is { } back && Reference(end, back.Value) != e)
                throw Error(end, "関連端が別の関連に属しています。");
        }
        return ends;
    }
}
