using System.Text.Json;
using BizSpec.Cli;

namespace BizSpec.Tests;

public sealed class PathEvaluationTests
{
    [Fact]
    public void PrimePathsUseEachCycleEntryAndRespectExcludedAdjacentPair()
    {
        var root = CreateWorkspace();
        try
        {
            WriteBaseModel(root);
            Write(root, "business/tasks/step.yaml", """
                id: step
                name: Step
                kind: user
                actor: staff
                outcomes:
                  - { id: loop, name: Loop }
                  - { id: finish, name: Finish }
                """);
            Write(root, "business/tasks/step2.yaml", """
                id: step2
                name: Step2
                kind: user
                actor: staff
                outcomes:
                  - { id: back, name: Back }
                """);
            Write(root, "business/use-cases/cycle.yaml", """
                id: cycle
                name: Cycle
                nodes:
                  - { id: start, kind: start }
                  - { id: a, kind: task, task: step }
                  - { id: b, kind: task, task: step2 }
                  - { id: end, kind: end, name: End }
                transitions:
                  - { id: begin, from: start, to: a }
                  - { id: loop, from: a, outcome: loop, to: b }
                  - { id: back, from: b, outcome: back, to: a }
                  - { id: finish, from: a, outcome: finish, to: end }
                excluded_pairs:
                  - { first: loop, second: back, reason: no-loop }
                scenarios:
                  - { id: done, name: Done, path: [begin, finish] }
                """);

            using var result = RunValidate(root, "--prime-paths", "--suggest");
            var json = result.RootElement;
            Assert.True(json.GetProperty("valid").GetBoolean());

            var primePaths = json.GetProperty("paths").GetProperty("primePaths")
                .EnumerateArray()
                .Select(path => path.GetProperty("path").Deserialize<string[]>()!)
                .ToList();
            var starts = primePaths.Select(path => path[0]).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("begin", starts);
            Assert.Contains("back", starts);
            Assert.Contains(primePaths, path => path.SequenceEqual(["begin", "finish"]));
            Assert.DoesNotContain(primePaths, path => HasAdjacentPair(path, "loop", "back"));

            var excluded = json.GetProperty("coverage").GetProperty("excluded").EnumerateArray();
            Assert.Contains(excluded, pair => pair.GetProperty("id").GetString() == "loop/back");
            Assert.False(json.GetProperty("paths").GetProperty("limitReached").GetBoolean());

            var file = Path.Combine(root, "business/use-cases/cycle.yaml");
            var yaml = File.ReadAllText(file);
            File.WriteAllText(file, yaml.Remove(yaml.IndexOf("excluded_pairs:", StringComparison.Ordinal),
                yaml.IndexOf("scenarios:", StringComparison.Ordinal) - yaml.IndexOf("excluded_pairs:", StringComparison.Ordinal)));
            using var withCycles = RunValidate(root, "--prime-paths", "--suggest");
            var cycles = withCycles.RootElement.GetProperty("paths").GetProperty("primePaths").EnumerateArray()
                .Select(p => p.GetProperty("path").Deserialize<string[]>()!).ToArray();
            Assert.Contains(cycles, p => p.SequenceEqual(["loop", "back"]));
            Assert.Contains(cycles, p => p.SequenceEqual(["back", "loop"]));
        }
        finally
        {
            DeleteWorkspace(root);
        }
    }

    [Fact]
    public void UiSuggestionsHonorEntryAcrossInternalAndWildcardTransitions()
    {
        var root = CreateWorkspace();
        try
        {
            WriteBaseModel(root);
            Write(root, "business/tasks/enter.yaml", """
                id: enter
                name: Enter
                kind: user
                actor: staff
                outcomes:
                  - { id: ok, name: OK }
                """);
            Write(root, "systems/sys/system.yaml", """
                id: sys
                name: System
                """);
            Write(root, "systems/sys/ui/portal.yaml", """
                id: portal
                name: Portal
                initial_screen: list
                screens:
                  - { id: list, name: List }
                  - { id: form, name: Form }
                  - { id: done, name: Done }
                transitions:
                  - { id: open, from: list, to: form, event: Open }
                  - { id: internal, from: "*", to: "*", event: Refresh }
                  - { id: jump, from: "*", to: done, event: Finish }
                  - { id: save, from: done, to: list, event: Save }
                  - { id: out, from: "*", to: done, event: Out }
                """);
            Write(root, "systems/sys/use-cases/enter.yaml", """
                id: enter
                kind: user
                refines: enter
                ui: portal
                name: Enter UI
                scope: [open, internal, jump, save]
                entry: open
                scenarios:
                  - id: partial
                    name: Partial
                    outcome: ok
                    path: [open, internal, jump]
                """);

            using var result = RunValidate(root, "--prime-paths", "--suggest");
            var json = result.RootElement;
            Assert.True(json.GetProperty("valid").GetBoolean());

            var covered = json.GetProperty("coverage").GetProperty("product")
                .GetProperty("system").GetProperty("coveredTransitions").GetInt32();
            Assert.Equal(3, covered);
            var suggestions = json.GetProperty("paths").GetProperty("suggestions")
                .EnumerateArray()
                .Select(item => item.GetProperty("path").Deserialize<string[]>()!)
                .ToList();
            Assert.Contains(suggestions, path =>
                path[0] == "open" && path.Contains("jump") && path.Contains("save"));
            Assert.All(suggestions, path =>
            {
                Assert.Equal("open", path[0]);
                Assert.DoesNotContain("out", path);
            });

            var primePaths = json.GetProperty("paths").GetProperty("primePaths")
                .EnumerateArray()
                .Select(path => path.GetProperty("path").Deserialize<string[]>()!)
                .ToList();
            Assert.DoesNotContain(primePaths, path => path.Contains("internal") || path.Contains("jump"));
            Assert.False(json.GetProperty("paths").GetProperty("limitReached").GetBoolean());
        }
        finally
        {
            DeleteWorkspace(root);
        }
    }

    [Fact]
    public void InterruptedSearchNeverReturnsSuccessEvenWithoutStrict()
    {
        var root = CreateWorkspace();
        try
        {
            WriteBaseModel(root);
            Write(root, "systems/sys/system.yaml", "id: sys\nname: System\n");
            var ids = Enumerable.Range(0, 9).Select(i => $"s{i}").ToList();
            var screens = ids.Select(id => $"  - {{ id: {id}, name: {id} }}");
            var transitions = from a in ids
                              from b in ids
                              where a != b
                              select $"  - {{ id: {a}-{b}, from: {a}, to: {b}, event: Go }}";
            Write(root, "systems/sys/ui/portal.yaml",
                "id: portal\nname: Portal\ninitial_screen: s0\nscreens:\n" + string.Join("\n", screens) +
                "\ntransitions:\n" + string.Join("\n", transitions) + "\n");
            using var normal = RunValidate(root);
            Assert.True(normal.RootElement.GetProperty("valid").GetBoolean());
            using var errors = new StringWriter();
            Assert.Equal(1, CliApp.Run(["validate", root, "--prime-paths"], TextWriter.Null, errors));
            Assert.Contains("経路探索が上限", errors.ToString());
            var html = Path.Combine(root, "report.html");
            Assert.Equal(0, CliApp.Run(["export", root, "--prime-paths", "-o", html], TextWriter.Null, errors));
            var review = ViewerHtml.PageHtml(File.ReadAllText(html), "/review");
            Assert.Contains("探索上限に到達", review);
            Assert.DoesNotContain("対象の長い経路はすべて", review);
        }
        finally
        {
            DeleteWorkspace(root);
        }
    }

    private static JsonDocument RunValidate(string root, params string[] options)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = CliApp.Run(["validate", root, "--json", .. options], stdout, stderr);
        Assert.True(exit == 0, stdout.ToString() + Environment.NewLine + stderr.ToString());
        Assert.Empty(stderr.ToString());
        return JsonDocument.Parse(stdout.ToString());
    }

    private static void WriteBaseModel(string root)
    {
        Write(root, "bizspec.yaml", "schema_version: \"0.1\"\nname: Paths\n");
        Write(root, "business/actors.yaml", "actors: [{ id: staff, name: Staff }]\n");
        Write(root, "business/objects.yaml", "objects: []\n");
    }

    private static string CreateWorkspace()
    {
        var root = Path.Combine(Path.GetTempPath(), "bizspec-path-evaluation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Write(string root, string relativePath, string contents)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
    }

    private static void DeleteWorkspace(string root)
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    private static bool HasAdjacentPair(IReadOnlyList<string> path, string first, string second) =>
        path.Zip(path.Skip(1)).Any(pair => pair.First == first && pair.Second == second);
}
