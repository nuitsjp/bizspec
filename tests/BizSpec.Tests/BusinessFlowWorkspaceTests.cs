using BizSpec.Yaml.Loading;
using System.Text.Json;
using System.Xml.Linq;
using BizSpec.Document;
using BizSpec.Core.Validation;

namespace BizSpec.Tests;

public sealed class BusinessFlowWorkspaceTests
{
    private static string FindModel()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var model = Path.Combine(directory.FullName, "examples", "order-management");
            if (File.Exists(Path.Combine(model, "bizspec.yaml"))) return model;
        }
        throw new DirectoryNotFoundException("examples/order-management");
    }

    [Fact]
    public void BpmnBridgeExposesAllOriginalTransitionKeys()
    {
        var model = YamlModelValidator.LoadAndValidate(FindModel(), loadImages: false).Model!;
        var useCase = model.BusinessUseCases.Single(buc => buc.Id == "order-fulfillment");
        var diagram = XElement.Parse(new BpmnSvgRenderer().Render(model, useCase));
        var bridges = diagram.Descendants("g").Where(group => (string?)group.Attribute("data-bpmn-id") is { } id &&
            id.Contains("_bridge_", StringComparison.Ordinal));
        var forkBridge = Assert.Single(bridges, group =>
            ((string)group.Attribute("data-bpmn-id")!).EndsWith("_bridge_fork-prepare", StringComparison.Ordinal));
        var keys = JsonSerializer.Deserialize<string[]>(forkBridge.Attribute("data-flow-keys")!.Value);
        Assert.Equal(new[] { "t-credit-approved", "t-approval-approved" }, keys);
        Assert.Null(forkBridge.Element("path")!.Attribute("data-tid"));
    }
}
