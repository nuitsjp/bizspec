using BizSpec.Core.Models;
using BizSpec.Uml;

namespace BizSpec.Document;

public static partial class UmlMapper
{
    public static UmlUseCaseDiagram ToUseCaseDiagram(BizSpecModel model)
    {
        var tasks = model.Tasks.ToFirstById(t => t.Id);
        var cases = model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal);
        var links = cases.SelectMany(b => b.Nodes.Where(n => n.Kind == "task" && n.Task is not null)
            .Select(n => tasks.GetValueOrDefault(n.Task!)?.Actor)
            .OfType<string>().Where(id => id.Length != 0).Distinct(StringComparer.Ordinal)
            .Select(id => Association(id, b.Id))).ToList();
        return new("business", $"{model.Manifest.Name} ビジネスユースケース図",
            model.Actors.Select(ToActor).ToList(),
            cases.Select(b => new UmlUseCase(b.Id, b.Name) { Description = b.Summary }).ToList(), links)
        {
            Subject = new("subject:business", $"{model.Manifest.Name}（業務）")
        };
    }

    public static UmlUseCaseDiagram ToUseCaseDiagram(BizSpecModel model, SystemDefinition system)
    {
        var tasks = model.Tasks.ToFirstById(t => t.Id);
        var cases = system.SystemUseCases.OrderBy(s => s.Id, StringComparer.Ordinal);
        var links = cases.Where(s => tasks.TryGetValue(s.Refines, out var task) && !string.IsNullOrWhiteSpace(task.Actor))
            .Select(s => Association(tasks[s.Refines].Actor, s.Id)).ToList();
        var actors = links.Select(l => l.Source).ToHashSet(StringComparer.Ordinal);
        return new($"systems/{system.Id}/use-cases", $"{system.Name} システムユースケース図",
            model.Actors.Select(ToActor).Where(a => actors.Contains(a.Id)).ToList(),
            cases.Select(s => new UmlUseCase(s.Id, s.Name) { Description = s.Summary }).ToList(), links)
        {
            Subject = new("subject:" + system.Id, system.Name)
        };
    }

    // Actor and use-case IDs occupy separate namespaces in the source model.
    private static UmlActor ToActor(Actor actor) => new("actor:" + actor.Id, actor.Name) { Description = actor.Role };

    private static UmlUseCaseLink Association(string actor, string useCase) =>
        new($"association:{actor}:{useCase}", "actor:" + actor, useCase, UmlUseCaseLinkKind.Association);
}
