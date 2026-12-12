using System.Xml.Linq;

namespace BizSpec.Bpmn;

public static partial class BpmnXml
{
    private static ILookup<string, BpmnFlow> DataFlowsByOwner(BpmnProcess process, HashSet<string> data)
    {
        var nodes = process.Nodes.ToDictionary(node => node.Id);
        return process.Flows.Where(f => f.Kind == BpmnFlowKind.DataAssociation).ToLookup(flow =>
        {
            if (data.Contains(flow.From) && nodes.TryGetValue(flow.To, out var to) &&
                (to.IsActivity || to.Kind is BpmnKind.Throw or BpmnKind.End))
                return to.Id;
            if (data.Contains(flow.To) && nodes.TryGetValue(flow.From, out var from) &&
                (from.IsActivity || from.Kind is BpmnKind.Catch or BpmnKind.Start or BpmnKind.Boundary))
                return from.Id;
            throw new InvalidDataException($"Invalid data association '{flow.Id}' from '{flow.From}' to '{flow.To}'.");
        });
    }

    private static void WriteDataFlows(XElement element, BpmnNode node, IEnumerable<BpmnFlow> flows, IdPool ids)
    {
        // BPMN 2.0.2 Table 2.1 note a. Both endpoints must be ItemAwareElements.
        var inputs = new List<XElement>();
        var outputs = new List<XElement>();
        var inputSet = new XElement(Bpmn + "inputSet");
        var outputSet = new XElement(Bpmn + "outputSet");
        var inputAssociations = new List<XElement>();
        var outputAssociations = new List<XElement>();
        foreach (var flow in flows)
        {
            var input = flow.To == node.Id;
            var id = ids.Create(flow.Id + (input ? "_input" : "_output"));
            var association = Element(input ? "dataInputAssociation" : "dataOutputAssociation", flow);
            association.Add(new XElement(Bpmn + "sourceRef", input ? flow.From : id));
            association.Add(new XElement(Bpmn + "targetRef", input ? id : flow.To));
            if (input)
            {
                inputs.Add(new XElement(Bpmn + "dataInput", new XAttribute("id", id)));
                inputSet.Add(new XElement(Bpmn + "dataInputRefs", id));
                inputAssociations.Add(association);
            }
            else
            {
                outputs.Add(new XElement(Bpmn + "dataOutput", new XAttribute("id", id)));
                outputSet.Add(new XElement(Bpmn + "dataOutputRefs", id));
                outputAssociations.Add(association);
            }
        }
        if (node.IsActivity)
        {
            element.Add(new XElement(Bpmn + "ioSpecification", inputs, outputs, inputSet, outputSet),
                inputAssociations, outputAssociations);
        }
        else if (inputs.Count > 0)
            element.Add(inputs, inputAssociations, inputSet);
        else
            element.Add(outputs, outputAssociations, outputSet);
    }

    private static void ReadDataFlows(XElement element, BpmnNode owner, List<BpmnFlow> flows, IdPool ids)
    {
        var io = element.Element(Bpmn + "ioSpecification") ?? element;
        foreach (var association in element.Elements().Where(e =>
            e.Name == Bpmn + "dataInputAssociation" || e.Name == Bpmn + "dataOutputAssociation"))
        {
            var input = association.Name == Bpmn + "dataInputAssociation";
            var flow = ReadElement<BpmnFlow>(association, ids);
            var sources = association.Elements(Bpmn + "sourceRef").ToList();
            if (sources.Count > 1 || (input && sources.Count == 0))
                throw new InvalidDataException($"Data association '{flow.Id}' must have one source.");
            var source = sources.FirstOrDefault()?.Value.Trim();
            var target = RequiredChild(association, Bpmn + "targetRef").Value.Trim();
            // Some editors reference a property of the owner or omit an output's optional sourceRef.
            var port = input ? target : source;
            if (port is not null && !io.Elements(Bpmn + (input ? "dataInput" : "dataOutput"))
                    .Concat(element.Elements(Bpmn + "property")).Any(e => (string?)e.Attribute("id") == port))
                throw new InvalidDataException($"Data association '{flow.Id}' references unknown input/output '{port}' on '{owner.Id}'.");
            flow.Kind = BpmnFlowKind.DataAssociation;
            flow.From = input ? source! : owner.Id;
            flow.To = input ? owner.Id : target;
            flows.Add(flow);
        }
    }
}
