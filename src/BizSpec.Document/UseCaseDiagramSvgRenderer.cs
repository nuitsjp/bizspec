using BizSpec.Core.Models;
using BizSpec.Uml;

namespace BizSpec.Document;

public sealed class UseCaseDiagramSvgRenderer
{
    private readonly UmlUseCaseRenderer _renderer = new();

    public string Render(BizSpecModel model) =>
        _renderer.Render(UmlMapper.ToUseCaseDiagram(model), id => $"#/business/use-cases/{id}");

    public string RenderSystem(BizSpecModel model, SystemDefinition system) =>
        _renderer.Render(UmlMapper.ToUseCaseDiagram(model, system), id => $"#/systems/{system.Id}/use-cases/{id}");
}
