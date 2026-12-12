using BizSpec.Core.Models;
using BizSpec.Uml;

namespace BizSpec.Document;

public static partial class UmlMapper
{
    // A scenario changes the highlighting, not the UML subject. Export each subject once.
    public static UmlDocument Export(BizSpecModel model)
    {
        var views = new List<UmlView> { UmlView.Create(ToUseCaseDiagram(model)) };
        if (model.Objects.Count > 0)
        {
            var classes = ToClassDiagram(model);
            var positions = model.ClassDiagramLayout?.Views.GetValueOrDefault(ClassDiagramSvgRenderer.AllViewKey);
            var layout = new UmlClassRenderer().Layout(classes, new()
            {
                Layout = ClassDiagramSvgRenderer.ConvertLayout(positions),
                DefaultPackageName = DefaultPackageName
            });
            views.Add(new(classes, layout));
        }
        foreach (var system in model.Systems.OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            views.Add(UmlView.Create(ToUseCaseDiagram(model, system)));
            foreach (var ui in system.UserInterfaces.OrderBy(u => u.Id, StringComparer.Ordinal))
                views.Add(UmlView.Create(ToStateMachine(ui) with { Id = $"systems/{system.Id}/ui/{ui.Id}" }));
            foreach (var useCase in system.SystemUseCases.Where(u => u.Kind == "service").OrderBy(u => u.Id, StringComparer.Ordinal))
                views.Add(UmlView.Create(ToActivity(model, useCase) with { Id = $"systems/{system.Id}/activities/{useCase.Id}" }));
        }
        return new(model.Manifest.Name, views);
    }
}
