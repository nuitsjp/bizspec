using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using static BizSpec.Uml.UmlXmi;

namespace BizSpec.Uml;

internal sealed partial class XmiReader
{
    private readonly XElement _root;
    private readonly bool _ownIds;
    private readonly Dictionary<string, XElement> _index = new(StringComparer.Ordinal);

    public XmiReader(XElement root)
    {
        _root = root;
        _ownIds = (string?)root.Element(Xmi + "documentation")?.Attribute("exporter") == "BizSpec.Uml";
        foreach (var e in root.DescendantsAndSelf())
        {
            if (e.Attribute(Xmi + "type") is { } type) CheckType(e, type.Value);
            if (e.Attribute(Xmi + "id") is { } attribute)
            {
                var id = XmlConvert.VerifyNCName(attribute.Value);
                if (!_index.TryAdd(id, e)) throw Error(e, $"xmi:id '{id}' が重複しています。");
            }
        }
    }

    public UmlDocument Read()
    {
        var roots = _root.Name == Xmi + "XMI" ? _root.Elements().ToList() : [_root];
        var models = roots.Where(e => e.Name == UmlXmi.Uml + "Model" || e.Name == UmlXmi.Uml + "Package").ToList();
        if (models.Count != 1)
            throw Error(_root, $"UML {UmlVersion.Number} の Model または Package を1つ指定してください。");
        var model = models.Single();
        var views = new List<UmlView>();
        var graphics = roots.Where(e => e.Name.Namespace == UmlDi).ToList();
        var viewIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var graphic in graphics)
        {
            var kind = graphic.Name.LocalName;
            var diagramId = Required(graphic, Xmi + "id");
            var scope = model;
            if (_ownIds && diagramId.StartsWith("d_", StringComparison.Ordinal))
            {
                scope = Reference(graphic, "p_" + diagramId[2..]);
                diagramId = XmlConvert.DecodeName(diagramId[2..]);
            }
            else if (kind is "UMLClassDiagram" or "UMLUseCaseDiagram") scope = SubjectPackage(graphic, model);
            if (!viewIds.Add(diagramId)) throw Error(graphic, $"図のID '{diagramId}' が重複しています。");
            var name = (string?)graphic.Attribute("name") ?? Name(scope);
            IUmlDiagram diagram = kind switch
            {
                "UMLUseCaseDiagram" => UseCases(scope, diagramId, name),
                "UMLClassDiagram" => Classes(scope, diagramId, name),
                "UMLActivityDiagram" => Activity(Behavior(graphic, "Activity"), diagramId, name, graphic),
                "UMLStateMachineDiagram" => StateMachine(Behavior(graphic, "StateMachine"), diagramId, name),
                _ => throw Error(graphic, $"この種類の図は描画できません。'{kind}'")
            };
            UmlValidator.RequireValid(diagram);
            views.Add(ReadView(graphic, diagram));
        }

        if (graphics.Count == 0)
        {
            // Semantic XMI without DI has no coordinates. Compute a view for each subject.
            var members = model.Descendants("packagedElement").ToList();
            foreach (var behavior in members.Concat(model.Descendants("ownedBehavior")))
            {
                if (TypeOf(behavior) == "Activity")
                    views.Add(UmlView.Create(Activity(behavior, Local(behavior), Name(behavior), null)));
                if (TypeOf(behavior) == "StateMachine")
                    views.Add(UmlView.Create(StateMachine(behavior, Local(behavior), Name(behavior))));
            }
            var packages = _ownIds ? model.Elements("packagedElement") : [model];
            foreach (var package in packages)
            {
                var items = package.Descendants("packagedElement").ToArray();
                var useCases = items.Any(m => TypeOf(m) is "Actor" or "UseCase") || package.Descendants("ownedUseCase").Any();
                var subjects = items.Where(e => TypeOf(e) == "UseCase")
                    .SelectMany(e => References((string?)e.Attribute("subject"))).ToHashSet(StringComparer.Ordinal);
                var classes = items.Any(m => TypeOf(m) is "Class" or "Interface" &&
                    !subjects.Contains(Required(m, Xmi + "id")) && !m.Elements("ownedUseCase").Any());
                var id = Local(package);
                if (useCases)
                    views.Add(UmlView.Create(UseCases(package, classes ? id + "/use-cases" : id, Name(package))));
                if (classes)
                    views.Add(UmlView.Create(Classes(package, useCases ? id + "/classes" : id, Name(package))));
            }
        }
        if (views.Count == 0) throw Error(model, "描画できるUMLの要素がありません。");
        return new(Name(model), views);
    }

    // A diagram can refer to a package without having been written by this library.
    private XElement SubjectPackage(XElement graphic, XElement model)
    {
        var referenced = graphic.Descendants("ownedElement").Select(e => Reference(e, Required(e, "modelElement"))).ToList();
        if (referenced.Count == 0) return model;
        return referenced[0].Ancestors().FirstOrDefault(p => TypeOf(p) == "Package" &&
            referenced.All(e => e.Ancestors().Contains(p))) ?? model;
    }

    // 全要素の名前空間を先に検証し、図を組み立てるときは型名だけを取り出す。
    private static string TypeOf(XElement item)
    {
        if (item.Attribute(Xmi + "type") is { Value: var name }) return name[(name.IndexOf(':') + 1)..];
        return item.Name.Namespace == UmlXmi.Uml || item.Name.Namespace == UmlDi ? item.Name.LocalName : "";
    }

    private static void CheckType(XElement item, string qname)
    {
        var colon = qname.IndexOf(':');
        if (colon <= 0) throw Error(item, $"xmi:type に名前空間がありません。'{qname}'");
        var ns = item.GetNamespaceOfPrefix(qname[..colon]);
        if (ns != UmlXmi.Uml && ns != UmlDi && ns != Dc)
            throw Error(item, $"UML {UmlVersion.Number} の型を指定してください。'{qname}'");
        var type = qname[(colon + 1)..];
        XNamespace expected = item.Name.LocalName switch
        {
            "ownedElement" => UmlDi,
            "bounds" or "waypoint" => Dc,
            _ => UmlXmi.Uml
        };
        if (ns != expected)
            throw Error(item, $"'{type}' の名前空間が一致しません。");
        var valid = item.Name.LocalName switch
        {
            "bounds" => type == "Bounds",
            "waypoint" => type == "Point",
            "ownedEnd" or "ownedAttribute" => type == "Property",
            "ownedComment" => type == "Comment",
            "ownedOperation" => type == "Operation",
            "ownedParameter" => type == "Parameter",
            "interfaceRealization" => type == "InterfaceRealization",
            "include" => type == "Include",
            "extend" => type == "Extend",
            "ownedUseCase" => type == "UseCase",
            "extensionPoint" => type == "ExtensionPoint",
            "generalization" => type == "Generalization",
            "region" => type == "Region",
            "connectionPoint" => type == "Pseudostate",
            "transition" => type == "Transition",
            "trigger" => type == "Trigger",
            "when" => type == "TimeExpression",
            "guard" when item.Parent?.Name == "transition" => type == "Constraint",
            "inputValue" => type == "InputPin",
            "outputValue" => type == "OutputPin",
            "condition" or "ownedRule" => type == "Constraint",
            _ => true
        };
        if (!valid) throw Error(item, $"'{type}' はこの要素に指定できません。");
    }

    private XElement Behavior(XElement graphic, string kind)
    {
        var behavior = Reference(graphic, Required(graphic, "modelElement"));
        if (TypeOf(behavior) != kind) throw Error(graphic, $"図が {kind} を参照していません。");
        return behavior;
    }

    private string Local(XElement e) => Local(Required(e, Xmi + "id"));

    private string Local(string id)
    {
        var separator = id.IndexOf('_');
        if (_ownIds && id[0] == 'm' && separator > 1 && int.TryParse(id.AsSpan(1, separator - 1), out _) &&
            id.IndexOf('_', separator + 1) is var index && index > separator)
            return XmlConvert.DecodeName(id[(index + 1)..]);
        return _ownIds && separator > 1 && id[0] == 'e' && int.TryParse(id.AsSpan(1, separator - 1), out _)
            ? XmlConvert.DecodeName(id[(separator + 1)..]) : id;
    }

    private XElement Reference(XElement e, string id)
    {
        if (!_index.TryGetValue(id, out var target)) throw Error(e, $"参照先 '{id}' がありません。");
        // This exporter scopes local IDs to one package per diagram. Check the full
        // reference before decoding it so that e1_start and e2_start stay distinct.
        if (_ownIds && PackageId(e) != PackageId(target))
            throw Error(e, $"参照先 '{id}' は別の図の要素です。");
        return target;
    }

    private static string? PackageId(XElement element)
    {
        foreach (var item in element.AncestorsAndSelf())
        {
            if (item.Name == "packagedElement" && item.Parent?.Name == UmlXmi.Uml + "Model")
                return Required(item, Xmi + "id");
            if (item.Name.Namespace == UmlDi && (string?)item.Attribute(Xmi + "id") is { } id && id.StartsWith("d_", StringComparison.Ordinal))
                return "p_" + id[2..];
        }
        return null;
    }

    private string Ref(XElement e, string attribute) => Local(Reference(e, Required(e, attribute)));

    private static string Name(XElement e) => (string?)e.Attribute("name") ?? "";

    private static string Description(XElement e, int skip = 0) =>
        string.Join("\n", e.Elements("ownedComment").Skip(skip).Select(Body).Where(text => !string.IsNullOrWhiteSpace(text)));

    private static bool Flag(XElement e, string name) => (string?)e.Attribute(name) switch
    {
        "true" or "1" => true,
        "false" or "0" or null => false,
        _ => throw Error(e, $"属性 '{name}' に真偽値を指定してください。")
    };

    private static string? Body(XElement? e) => (string?)e?.Element("body") ?? (string?)e?.Attribute("value");

    private static T EnumValue<T>(XElement element, string attribute, T defaultValue) where T : struct, Enum
    {
        if (element.Attribute(attribute) is not { } value) return defaultValue;
        foreach (var item in Enum.GetValues<T>())
            if (Literal(item) == value.Value) return item;
        throw Error(element, $"属性 '{attribute}' の値 '{value.Value}' は使えません。");
    }

    private UmlView ReadView(XElement diagram, IUmlDiagram subject)
    {
        var layout = new UmlLayout();
        var endpoints = new Dictionary<string, (string Source, string Target)>(StringComparer.Ordinal);
        foreach (var item in diagram.Descendants("ownedElement"))
        {
            var kind = TypeOf(item);
            var id = Ref(item, "modelElement");
            switch (kind)
            {
                case "UMLShape" or "UMLClassifierShape" or "UMLStateShape" or "UMLCompartmentableShape":
                    if (!layout.Shapes.TryAdd(id, Bounds(item))) throw Error(item, $"図形 '{id}' が重複しています。");
                    break;
                case "UMLEdge":
                    string End(string endpoint)
                    {
                        var shape = Reference(item, Required(item, endpoint));
                        if (!shape.Ancestors().Contains(diagram) || !TypeOf(shape).EndsWith("Shape", StringComparison.Ordinal))
                            throw Error(item, $"線の{endpoint}が同じ図の図形を参照していません。");
                        return Ref(shape, "modelElement");
                    }
                    endpoints[id] = (End("source"), End("target"));
                    var points = item.Elements("waypoint").Select(p => new UmlPoint(Number(p, "x"), Number(p, "y"))).ToArray();
                    if (!layout.Edges.TryAdd(id, points)) throw Error(item, $"線 '{id}' が重複しています。");
                    break;
                case "UMLLabel" or "UMLNameLabel":
                    if (item.Parent?.Name == "ownedElement" && Ref(item.Parent, "modelElement") != id)
                        throw Error(item, $"ラベル '{id}' が親の要素を参照していません。");
                    if (!layout.Labels.TryAdd(id, Bounds(item))) throw Error(item, $"ラベル '{id}' が重複しています。");
                    break;
                default: throw Error(item, $"未対応の図形です。'{kind}'");
            }
        }
        var view = new UmlView(subject, layout);
        foreach (var (id, ends) in UmlGeometry.Check(view))
            if (endpoints[id] != ends)
                throw Error(diagram, $"線 '{id}' の両端がUMLの関係と一致しません。");
        return view;
    }

    private static double Number(XElement element, string name)
    {
        if (!double.TryParse(Required(element, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var result)
            || !double.IsFinite(result)) throw Error(element, $"'{name}' に有限の数値を指定してください。");
        return result;
    }

    private static UmlBounds Bounds(XElement shape)
    {
        var bounds = shape.Element("bounds") ?? throw Error(shape, "図形の bounds がありません。");
        var result = new UmlBounds(Number(bounds, "x"), Number(bounds, "y"), Number(bounds, "width"), Number(bounds, "height"));
        if (result.Width <= 0 || result.Height <= 0) throw Error(shape, "図形の幅と高さは正の数で指定してください。");
        return result;
    }
}
