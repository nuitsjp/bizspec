using System.Xml;
using System.Xml.Linq;

namespace BizSpec.Uml;

/// <summary>OMG UML 2.5.1 and UMLDI, serialized with XMI 2.5.1.</summary>
public static class UmlXmi
{
    public static readonly XNamespace Xmi = "http://www.omg.org/spec/XMI/20131001";
    public static readonly XNamespace Uml = "http://www.omg.org/spec/UML/20161101";
    public static readonly XNamespace UmlDi = "http://www.omg.org/spec/UML/20161101/UMLDI";
    public static readonly XNamespace Dc = "http://www.omg.org/spec/DD/20131001/DC";

    public static string Write(UmlDocument document)
    {
        if (document.Diagrams.Count == 0) throw new InvalidDataException("少なくとも1つの図を指定してください。");
        var model = new XElement(Uml + "Model", new XAttribute(Xmi + "id", "model"), new XAttribute("name", document.Name));
        var root = new XElement(Xmi + "XMI",
            new XAttribute(XNamespace.Xmlns + "xmi", Xmi),
            new XAttribute(XNamespace.Xmlns + "uml", Uml),
            new XAttribute(XNamespace.Xmlns + "umldi", UmlDi),
            new XAttribute(XNamespace.Xmlns + "dc", Dc),
            // XMI 2.5.1 §7.5.3: Documentation is a root element, documentation is nested.
            new XElement(Xmi + "documentation", new XAttribute("exporter", "BizSpec.Uml"),
                new XAttribute("shortDescription", "UML " + UmlVersion.Number)), model);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var view in document.Diagrams)
        {
            if (string.IsNullOrWhiteSpace(view.Diagram.Id) || !ids.Add(view.Diagram.Id))
                throw new InvalidDataException($"図のIDが空か重複しています。'{view.Diagram.Id}'");
            UmlValidator.RequireValid(view.Diagram);
            var writer = new XmiWriter(view, ids.Count);
            writer.Append(model, root);
        }
        return root.ToString().ReplaceLineEndings("\n") + "\n";
    }

    public static UmlDocument Read(string xml)
    {
        using var text = new StringReader(xml);
        using var reader = XmlReader.Create(text, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 64 * 1024 * 1024
        });
        var xmlDocument = XDocument.Load(reader, LoadOptions.SetLineInfo);
        return new XmiReader(xmlDocument.Root!).Read();
    }

    internal static string Literal<T>(T value) where T : struct, Enum
    {
        var name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    internal static string[] References(string? attribute) =>
        attribute?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];

    internal static string TypeOf(XElement element)
    {
        var type = (string?)element.Attribute(Xmi + "type");
        if (type is null)
            return element.Name.Namespace == Uml || element.Name.Namespace == UmlDi ? element.Name.LocalName : "";
        var colon = type.IndexOf(':');
        if (colon <= 0) throw Error(element, $"xmi:type に名前空間がありません。'{type}'");
        var ns = element.GetNamespaceOfPrefix(type[..colon]);
        if (ns != Uml && ns != UmlDi && ns != Dc)
            throw Error(element, $"UML {UmlVersion.Number} の型を指定してください。'{type}'");
        return type[(colon + 1)..];
    }

    internal static string Required(XElement element, XName name) =>
        (string?)element.Attribute(name) is { Length: > 0 } value
            ? value : throw Error(element, $"属性 '{name.LocalName}' がありません。");

    internal static InvalidDataException Error(XElement element, string message) =>
        new($"XMI {((IXmlLineInfo)element).LineNumber}行目 ({element.Name.LocalName}) {message}");
}
