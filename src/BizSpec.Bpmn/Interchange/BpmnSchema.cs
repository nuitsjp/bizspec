using System.Xml.Linq;
using System.Xml.Resolvers;
using System.Xml.Schema;

namespace BizSpec.Bpmn;

/// <summary>Validates complete BPMN documents using only the embedded model and DI schemas.</summary>
public static class BpmnSchema
{
    private static readonly Lazy<XmlSchemaSet> Schemas = new(CreateSchemaSet);
    private static readonly Lock ValidationGate = new();

    public static IReadOnlyList<string> Validate(XDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        // An unrecognized root namespace otherwise skips schema validation entirely.
        if (document.Root?.Name != BpmnXml.Definitions)
            return ["Expected a BPMN 2.0 definitions document."];

        var errors = new List<string>();
        lock (ValidationGate)
            document.Validate(Schemas.Value, (_, args) => errors.Add(args.Message));
        return errors;
    }

    private static XmlSchemaSet CreateSchemaSet()
    {
        var root = new Uri("bpmn://schemas/");
        var resolver = new XmlPreloadedResolver(XmlKnownDtds.None);
        var assembly = typeof(BpmnSchema).Assembly;
        foreach (var file in new[] { "BPMN20.xsd", "BPMNDI.xsd", "DC.xsd", "DI.xsd", "Semantic.xsd" })
        {
            using var stream = assembly.GetManifestResourceStream("BizSpec.Bpmn.Schemas." + file)
                ?? throw new InvalidOperationException($"Missing bundled BPMN schema: {file}");
            resolver.Add(new Uri(root, file), stream);
        }

        // The root imports the DI schemas and includes Semantic.xsd.
        var schemas = new XmlSchemaSet { XmlResolver = resolver };
        schemas.Add(null, new Uri(root, "BPMN20.xsd").AbsoluteUri);
        schemas.Compile();
        schemas.XmlResolver = null;
        return schemas;
    }
}
