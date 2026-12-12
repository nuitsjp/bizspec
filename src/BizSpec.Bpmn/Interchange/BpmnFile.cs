using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace BizSpec.Bpmn;

/// <summary>File boundary for BPMN 2.0.2 XML. Validates the schema and the supported modeling rules in both directions.</summary>
public static class BpmnFile
{
    public static BpmnDocument Load(string path)
    {
        using var input = File.OpenRead(path);
        return Read(input);
    }

    public static BpmnDocument Read(Stream input)
    {
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        });
        var xml = XDocument.Load(reader, LoadOptions.SetLineInfo);
        ValidateSchema(xml);
        var document = BpmnXml.Read(xml);
        ValidateModel(document);
        return document;
    }

    public static void Save(BpmnDocument document, string path)
    {
        ValidateModel(document);
        var xml = BpmnXml.Write(document);
        ValidateSchema(xml);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var writer = XmlWriter.Create(path, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true });
        xml.Save(writer);
    }

    private static void ValidateModel(BpmnDocument document)
    {
        var issues = BpmnValidator.Validate(document);
        if (issues.Count > 0)
            throw new InvalidDataException(string.Join(Environment.NewLine, issues.Select(i => $"{i.Element}  {i.Message}")));
    }

    private static void ValidateSchema(XDocument xml)
    {
        var errors = BpmnSchema.Validate(xml);
        if (errors.Count > 0)
            throw new InvalidDataException("BPMN 2.0 XSD" + Environment.NewLine + string.Join(Environment.NewLine, errors));
    }
}
