namespace BizSpec.Bpmn.Tests;

public sealed partial class BpmnXmlTests
{
    [Fact]
    public void ImportsMiWGDataPortsWithoutDereferencingExternalDmnAndKeepsThemAfterLayoutRoundTrip()
    {
        var document = ReadWithBpmnFile("""
            <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL"
                         xmlns:types="urn:example:types"
                         id="definitions" targetNamespace="urn:example:process">
              <import namespace="https://www.omg.org/spec/DMN/20191111/MODEL/"
                      location="https://external.invalid/rules.dmn"
                      importType="https://www.omg.org/spec/DMN/20191111/MODEL"/>
              <itemDefinition id="ItemDefinition_String" structureRef="types:string"/>
              <process id="process" name="Evaluate order">
                <ioSpecification id="ProcessIo">
                  <dataInput id="ProcessInput" name="Order input" itemSubjectRef="ItemDefinition_String"/>
                  <dataOutput id="ProcessOutput" name="Decision output" itemSubjectRef="ItemDefinition_String"/>
                  <inputSet id="InputSet"><dataInputRefs>ProcessInput</dataInputRefs></inputSet>
                  <outputSet id="OutputSet"><dataOutputRefs>ProcessOutput</dataOutputRefs></outputSet>
                </ioSpecification>
                <startEvent id="start"/>
                <businessRuleTask id="rules" name="Evaluate rules">
                  <property id="taskInput" name="Task input"/>
                  <property id="taskOutput" name="Task output"/>
                  <dataInputAssociation id="inputAssociation">
                    <sourceRef>ProcessInput</sourceRef><targetRef>taskInput</targetRef>
                  </dataInputAssociation>
                  <dataOutputAssociation id="outputAssociation">
                    <sourceRef>taskOutput</sourceRef><targetRef>ProcessOutput</targetRef>
                  </dataOutputAssociation>
                </businessRuleTask>
                <endEvent id="end"/>
                <sequenceFlow id="startToRules" sourceRef="start" targetRef="rules"/>
                <sequenceFlow id="rulesToEnd" sourceRef="rules" targetRef="end"/>
              </process>
            </definitions>
            """);

        var laidOut = BpmnAutoLayout.CreateAll(document.Model);
        RoundTrip(laidOut, out var xml);

        var import = Assert.Single(xml.Root!.Elements(Model + "import"));
        Assert.Equal("https://www.omg.org/spec/DMN/20191111/MODEL/", (string?)import.Attribute("namespace"));
        Assert.Equal("https://external.invalid/rules.dmn", (string?)import.Attribute("location"));
        Assert.Equal("https://www.omg.org/spec/DMN/20191111/MODEL", (string?)import.Attribute("importType"));

        var item = Assert.Single(xml.Root.Elements(Model + "itemDefinition"));
        Assert.Equal("ItemDefinition_String", (string?)item.Attribute("id"));
        var structureRef = item.Attribute("structureRef")!.Value;
        var separator = structureRef.IndexOf(':');
        Assert.True(separator > 0);
        Assert.Equal("string", structureRef[(separator + 1)..]);
        Assert.Equal("urn:example:types", item.GetNamespaceOfPrefix(structureRef[..separator])?.NamespaceName);

        var process = Assert.Single(xml.Root.Elements(Model + "process"));
        var processIo = Assert.Single(process.Elements(Model + "ioSpecification"));
        var input = Assert.Single(processIo.Elements(Model + "dataInput"));
        var output = Assert.Single(processIo.Elements(Model + "dataOutput"));
        Assert.Equal(("ProcessInput", "Order input", "ItemDefinition_String"),
            ((string?)input.Attribute("id"), (string?)input.Attribute("name"), (string?)input.Attribute("itemSubjectRef")));
        Assert.Equal(("ProcessOutput", "Decision output", "ItemDefinition_String"),
            ((string?)output.Attribute("id"), (string?)output.Attribute("name"), (string?)output.Attribute("itemSubjectRef")));
        var inputSet = Assert.Single(processIo.Elements(Model + "inputSet"));
        var outputSet = Assert.Single(processIo.Elements(Model + "outputSet"));
        Assert.Equal("ProcessInput", inputSet.Element(Model + "dataInputRefs")!.Value);
        Assert.Equal("ProcessOutput", outputSet.Element(Model + "dataOutputRefs")!.Value);

        var task = Assert.Single(process.Elements(Model + "businessRuleTask"));
        Assert.Equal("rules", (string?)task.Attribute("id"));
        Assert.Equal("Evaluate rules", (string?)task.Attribute("name"));
        var inputAssociation = Assert.Single(task.Elements(Model + "dataInputAssociation"));
        var outputAssociation = Assert.Single(task.Elements(Model + "dataOutputAssociation"));
        Assert.Equal("ProcessInput", inputAssociation.Element(Model + "sourceRef")!.Value);
        Assert.Equal("ProcessOutput", outputAssociation.Element(Model + "targetRef")!.Value);

        Assert.NotEmpty(xml.Descendants(Diagram + "BPMNShape"));
        Assert.NotEmpty(xml.Descendants(Diagram + "BPMNEdge"));
    }
}
