using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed record ExampleInput(string Transition, int Occurrence, string Item, string Value, string? Violation, string? Message);
public sealed record Work(string Transition, int Occurrence, string Task, string Outcome,
    int[] Predecessors, Postcondition[]? ManualConditions = null)
{
    public string? ManualFeature => ManualConditions is null ? null : $"{Task}-{Outcome}";
}
public sealed record TestTemplate(string Id, string Fingerprint, string Name, string Expected, string[] Path,
    string? Task, string? Outcome, ExampleInput[] Inputs, Postcondition[] Conditions, Work[] Calls,
    ConditionEvidence[] Evidence, string[] Ends)
{
    public string[] Rules { get; init; } = [];

    internal static IEnumerable<TestTemplate> From(ModelAnalysisContext context)
    {
        foreach (var suite in context.Tests.Suites)
        foreach (var test in suite.Cases)
        {
            var sc = test.Scenario;
            TestTemplate template = new(test.Id, test.Definition.Fingerprint, sc.Name, sc.Expected,
                [.. sc.Path], null, null, [], [], [], [], []);
            if (suite is BusinessTests business)
            {
                var graph = context.GetBusinessGraph(business.UseCase);
                var scenario = (BusinessScenario)sc;
                var analysis = context.AnalyzeBusinessScenario(business.UseCase, scenario);
                var causes = analysis.Causes.ToLookup(c => c.To, c => c.From);
                var outputs = new int[sc.Path.Count][];
                var calls = new List<Work>();
                var counts = new Dictionary<string, int>();
                for (int i = 0; i < sc.Path.Count; i++)
                {
                    var id = sc.Path[i];
                    var edge = graph.Transitions[id];
                    // Gateways pass the preceding calls through. A join combines all incoming branches.
                    int[] previous = [.. causes[i].SelectMany(n => outputs[n]).Distinct().Order()];
                    if (graph.Nodes[edge.From].Task is not { } task)
                    {
                        outputs[i] = previous;
                        continue;
                    }
                    outputs[i] = [calls.Count + 1];
                    counts[id] = counts.GetValueOrDefault(id) + 1;
                    var activity = context.TasksById[task];
                    // A manual task without its own process is tested within the business scenario.
                    Postcondition[]? manualChecks = activity is { Kind: "manual", Process: null }
                        ? [.. activity.Outcomes.Single(o => o.Id == edge.Outcome).Postconditions] : null;
                    calls.Add(new(id, counts[id], task, edge.Outcome!, previous, manualChecks));
                }
                yield return template with
                {
                    Calls = [.. calls], Evidence = [.. scenario.Evidence],
                    Rules = [.. scenario.Rules.Select(r => $"{r.Task}/{r.Rule}")],
                    Ends = [.. EndConditions(graph, analysis)]
                };
                continue;
            }

            var feature = (SystemScenario)sc;
            var system = suite as SystemTests;
            var parent = suite is ManualTests manual ? manual.Task : context.TasksById[system!.UseCase.Refines];
            var ui = system is null ? null : context.ResolveUi(system.System, system.UseCase);
            var inputs = new List<ExampleInput>();
            if (ui is not null)
            {
                var counts = new Dictionary<string, int>();
                foreach (var step in context.GetScreenSteps(feature, ui) ?? [])
                {
                    var id = step.Transition.Id;
                    counts[id] = counts.GetValueOrDefault(id) + 1;
                    foreach (var input in step.Inputs)
                        inputs.Add(new(id, counts[id], input.Item.Id, input.Value.Value, input.Violates?.Id, input.ViolatedMessage?.Text));
                }
            }
            yield return template with
            {
                Task = parent.Id, Outcome = feature.Outcome, Inputs = [.. inputs],
                Rules = [.. feature.Rules.Select(r => $"{parent.Id}/{r}")],
                Conditions = [.. parent.Outcomes.Single(o => o.Id == feature.Outcome).Postconditions]
            };
        }
    }

    internal static IEnumerable<string> EndConditions(BusinessFlowGraph graph, ScenarioFlowAnalysis analysis)
    {
        var ends = analysis.EndNodes;
        foreach (var id in ends.Count > 1 ? ends.Distinct() : ends)
            foreach (var condition in graph.Nodes[id].Postconditions)
                yield return $"{id}/{condition.Id}";
    }
}

public sealed record ConcreteAssertion(string Name, string Expected, string[] Checks, string? Expression = null);

public sealed record ConcreteStep(string Title, string Action, string Expected, ConcreteAssertion[] Assertions,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? ManualChecks = null)
{
    [JsonIgnore] public bool Manual => ManualChecks != null;
    [JsonIgnore] public IEnumerable<string> Checks => ManualChecks ?? Assertions.SelectMany(a => a.Checks);
}

public sealed record ConcreteSource(int Call, string Feature, string? Member = null);
public sealed record ConcretePreparation(string Kind, string Title, string? Expected = null, string? Person = null);
public sealed record ConcreteDatabase(string Title, int AfterStep, JsonElement Comparison);
public sealed record ConcreteCall(string Feature, string CaseId, string Fingerprint, string? Input,
    ConcretePreparation[] Preparations, ConcreteStep[] Steps, string[] Cleanup, bool VerifyDatabase,
    bool Initialize, bool SwitchAccount, bool Clean, ConcreteSource[] Sources, string Then,
    ConcreteDatabase? DatabaseExpectation = null, string[]? BoundValues = null, JsonElement? InputValues = null);
public sealed record ConcreteTest(string Id, string CaseId, string Fingerprint, ConcreteCall[] Calls)
{
    public string Digest() => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));
}

internal sealed record ConcreteCase(string Id, ConcreteTest[] Tests, string[] Missing)
{
    public string Status => Tests.Length == 0 ? "未作成" : Missing.Length > 0 ? "確認漏れ" : "具体化済み";
}

internal sealed class ConcreteReview
{
    public Dictionary<string, ConcreteCase> Cases { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, MeasuredTest> Runs { get; } = new(StringComparer.Ordinal);
    public bool HasDefinitions { get; }
    public TestVerificationReport? Report { get; set; }
    public HashSet<string> ResultFiles { get; } = [];
    public Dictionary<string, byte[]> Media { get; } = [];
    public int Covered => Cases.Values.Count(c => c.Missing.Length == 0);
    public bool Complete => Covered == Cases.Count;

    public ConcreteReview(ModelAnalysisContext context, string? file)
    {
        HasDefinitions = file != null;
        ConcreteTest[] definitions = file is null ? [] :
            JsonSerializer.Deserialize<ConcreteTest[]>(File.ReadAllBytes(file), new JsonSerializerOptions { AllowDuplicateProperties = false })
                ?? throw new InvalidDataException("具体テストの一覧が必要です。");
        // 定義がなければ、照合用の手順、入力例、指紋は不要。終点の事後条件に確認先があるかは調べる。
        if (definitions.Length == 0)
        {
            foreach (var suite in context.Tests.Suites)
            foreach (var test in suite.Cases)
            {
                List<string> missing = ["具体的なテスト仕様"];
                if (suite is BusinessTests business && test.Scenario is BusinessScenario scenario)
                {
                    var graph = context.GetBusinessGraph(business.UseCase);
                    var analysis = context.AnalyzeBusinessScenario(business.UseCase, scenario);
                    CheckEnds(TestTemplate.EndConditions(graph, analysis), scenario.Evidence, missing);
                }
                Cases.Add(test.Id, new(test.Id, [], [.. missing]));
            }
            return;
        }

        var templates = TestTemplate.From(context).ToDictionary(t => t.Id);
        var features = new Dictionary<string, ConcreteTest>();
        foreach (var test in definitions)
        {
            if (test is null || string.IsNullOrWhiteSpace(test.Id) || string.IsNullOrWhiteSpace(test.CaseId)
                || !features.TryAdd(test.Id, test) || test.Calls is null)
                throw new InvalidDataException($"具体テスト ID の欠落または重複です。{test?.Id}");
            if (!templates.TryGetValue(test.CaseId, out var template) || template.Fingerprint != test.Fingerprint)
                throw new InvalidDataException($"{test.Id}: 参照先または指紋が一致しません。{test.CaseId}");
            foreach (var call in test.Calls)
            {
                if (call?.Steps == null || call.Preparations == null || call.Cleanup == null ||
                    call.Preparations.Length == 0 || call.Preparations.Any(p => p == null || string.IsNullOrWhiteSpace(p.Title) ||
                        p.Kind is not ("prepare" or "initialize" or "account" or "given") ||
                        p.Kind == "initialize" && !call.Initialize || p.Kind == "account" && !call.SwitchAccount) ||
                    call.Preparations[^1].Kind != "given" || call.Preparations.Count(p => p.Kind == "given") != 1 ||
                    call.Cleanup.Any(string.IsNullOrWhiteSpace) || call.InputValues is { ValueKind: not JsonValueKind.Object })
                    throw new InvalidDataException($"{test.Id}: 手順と準備・後処理の定義を確認してください。");
                foreach (var step in call.Steps)
                    if (step is null || string.IsNullOrWhiteSpace(step.Action) || string.IsNullOrWhiteSpace(step.Expected)
                        || string.IsNullOrWhiteSpace(step.Title) || step.Assertions == null
                        || (step.Assertions.Length == 0) != step.Manual
                        || step.Assertions.Any(a => a == null || string.IsNullOrWhiteSpace(a.Name) || a.Expected == null || a.Checks == null)
                        || step.Checks.Any(string.IsNullOrWhiteSpace))
                        throw new InvalidDataException($"{test.Id}: 操作、期待値と確認方法が必要です。");
            }
        }
        var groups = definitions.ToLookup(t => t.CaseId);
        foreach (var template in templates.Values)
        {
            ConcreteTest[] tests = [.. groups[template.Id]];
            List<string> missing = [];
            if (tests.Length == 0) missing.Add("具体的なテスト仕様");
            CheckEnds(template.Ends, template.Evidence, missing);
            foreach (var test in tests)
            {
                var business = template.Task is null;
                if (test.Calls.Length != (business ? template.Calls.Length : 1) || test.Calls.Length == 0)
                    throw new InvalidDataException($"{test.Id}: 呼び出し数が経路と一致しません。");
                HashSet<string> checkedRules = [];
                for (int i = 0; i < test.Calls.Length; i++)
                {
                    var call = test.Calls[i];
                    var work = business ? template.Calls[i] : null;
                    if (string.IsNullOrWhiteSpace(call.CaseId) || string.IsNullOrWhiteSpace(call.Feature)
                        || !templates.TryGetValue(call.CaseId, out var target)
                        || target.Fingerprint != call.Fingerprint || business && call.VerifyDatabase
                        || string.IsNullOrWhiteSpace(call.Then)
                        || call.Sources == null || (call.Sources.Length == 0) != string.IsNullOrWhiteSpace(call.Input)
                        || call.Sources.Any(s => s == null || s.Member != null && string.IsNullOrWhiteSpace(s.Member) || s.Call < 1 || s.Call > i || test.Calls[s.Call - 1].Feature != s.Feature)
                        || !call.Sources.Select(s => s.Call).Order().SequenceEqual(work?.Predecessors ?? []))
                        throw new InvalidDataException($"{test.Id}: 呼び出し {i + 1} の参照先、指紋または設定が不正です。");
                    if (business && ((i > 0 && call.Initialize) || (i < test.Calls.Length - 1 && call.Clean)))
                        throw new InvalidDataException($"{test.Id}: 業務の途中でデータを初期化または削除できません。");
                    if (call.VerifyDatabase != (call.DatabaseExpectation != null) ||
                        call.DatabaseExpectation is { } db && (string.IsNullOrWhiteSpace(db.Title) ||
                            db.AfterStep < 1 || db.AfterStep > call.Steps.Length ||
                            db.Comparison.ValueKind != JsonValueKind.Object ||
                            !db.Comparison.TryGetProperty("differences", out var differences) ||
                            differences.ValueKind != JsonValueKind.Number || !differences.TryGetInt32(out int count) || count != 0 ||
                            !db.Comparison.TryGetProperty("tables", out var tables) || tables.ValueKind != JsonValueKind.Array ||
                            tables.GetArrayLength() == 0))
                        throw new InvalidDataException($"{test.Id}: DB の照合設定と期待値が一致しません。");
                    HashSet<string> required;
                    if (work?.ManualConditions is { } manual)
                    {
                        if (target != template || call.Feature != work.ManualFeature)
                            throw new InvalidDataException($"{test.Id}: 呼び出し {i + 1} の手作業または結果が一致しません。");
                        required = manual.Select(p => "post/" + p.Id).ToHashSet();
                        var rules = context.TasksById[work.Task].DecisionTable?.Rules ?? [];
                        foreach (var rule in rules.Where(r => r.Outcome == work.Outcome))
                        {
                            var key = $"{work.Task}/{rule.Id}";
                            if (!template.Rules.Contains(key)) continue;
                            required.Add("rule/" + key);
                            checkedRules.Add(key);
                        }
                    }
                    else
                    {
                        if (work is null ? call.CaseId != test.CaseId || call.Feature != test.Id
                            : work.Task != target.Task || work.Outcome != target.Outcome)
                            throw new InvalidDataException($"{test.Id}: 呼び出し {i + 1} の作業または結果が一致しません。");
                        if (business)
                        {
                            if (!features.TryGetValue(call.Feature, out var feature) || feature.CaseId != target.Id)
                                missing.Add($"{test.Id} / {call.Feature} の機能定義");
                            else if (feature.Calls is [{ Steps: { } steps }] && !SameSteps(steps, call.Steps))
                                missing.Add($"{test.Id} / {call.Feature} の手順構成または確認先");
                        }
                        required = Requirements(target);
                        checkedRules.UnionWith(target.Rules);
                    }
                    var links = template.Evidence.Where(e => work != null && e.Transition == work.Transition && e.Occurrence == work.Occurrence).ToArray();
                    required.UnionWith(links.Select(e => e.Key));
                    var found = new HashSet<string>();
                    var responses = new List<string>();
                    if (call.Steps.Length == 0) missing.Add($"{call.Feature} の手順");
                    foreach (var step in call.Steps)
                    {
                        foreach (var key in step.Checks)
                        {
                            if (key == null || !required.Contains(key)) throw new InvalidDataException($"{call.Feature}: 不明な確認先 {key}");
                            if (key.StartsWith("response/", StringComparison.Ordinal) && responses.LastOrDefault() != key)
                                responses.Add(key);
                            if (key.StartsWith("validation/", StringComparison.Ordinal))
                            {
                                var parts = key.Split('/');
                                if (!step.Checks.Contains($"response/{parts[1]}/{parts[2]}"))
                                    missing.Add($"{test.Id} / {call.Feature} ({i + 1}) {key} と対応する応答が別の手順です。");
                            }
                            if (!found.Add(key) && key.StartsWith("end/", StringComparison.Ordinal))
                                throw new InvalidDataException($"{test.Id}: 呼び出し {i + 1} で終了時の確認先 {key} が重複しています。");
                        }
                    }
                    if (target.Task != null)
                    {
                        var ordered = Responses(target).Where(found.Contains);
                        if (!ordered.SequenceEqual(responses)) missing.Add($"{test.Id} / {call.Feature} の遷移順");
                    }
                    foreach (var key in required.Except(found))
                        missing.Add($"{test.Id} / {call.Feature} ({i + 1}) {key}");
                    foreach (var link in links)
                        if (!found.Contains(link.Key)) missing.Add($"{test.Id} / {link.End}/{link.Condition}");
                }
                foreach (var rule in template.Rules.Except(checkedRules))
                    missing.Add($"{test.Id} / 判断規則 {rule} の呼び出し");
                foreach (var rule in checkedRules.Except(template.Rules))
                    missing.Add($"{test.Id} / 業務シナリオにない判断規則 {rule}");
            }
            Cases.Add(template.Id, new(template.Id, tests, [.. missing.Distinct()]));
        }
    }

    private static void CheckEnds(IEnumerable<string> ends, IReadOnlyList<ConditionEvidence> evidence, List<string> missing)
    {
        foreach (var end in ends)
            if (!evidence.Any(e => $"{e.End}/{e.Condition}" == end)) missing.Add($"{end} の確認先");
    }

    private static bool SameSteps(ConcreteStep[] standalone, ConcreteStep[] called)
    {
        // Business termination checks are additional to the shared feature steps.
        var shared = called.Where(s => !s.Checks.Any() || s.Checks.Any(k => !EndCheck(k))).ToArray();
        return standalone.Length == shared.Length && standalone.Zip(shared).All(p =>
            p.First.Title == p.Second.Title && p.First.Manual == p.Second.Manual &&
            p.First.Checks.Order().SequenceEqual(p.Second.Checks.Where(k => !EndCheck(k)).Order()) &&
            p.First.Assertions.Length == p.Second.Assertions.Length &&
            p.First.Assertions.Zip(p.Second.Assertions).All(a => a.First.Name == a.Second.Name &&
                a.First.Checks.SequenceEqual(a.Second.Checks.Where(k => !EndCheck(k)))));

        static bool EndCheck(string key) => key.StartsWith("end/", StringComparison.Ordinal);
    }

    private static IEnumerable<string> Responses(TestTemplate template)
    {
        var counts = new Dictionary<string, int>();
        foreach (var transition in template.Path)
        {
            counts[transition] = counts.GetValueOrDefault(transition) + 1;
            yield return $"response/{transition}/{counts[transition]}";
        }
    }

    private static HashSet<string> Requirements(TestTemplate template)
    {
        var result = template.Conditions.Select(p => "post/" + p.Id).ToHashSet();
        result.UnionWith(template.Rules.Select(r => "rule/" + r));
        result.UnionWith(Responses(template));
        foreach (var input in template.Inputs.Where(i => i.Violation != null))
            result.Add($"validation/{input.Transition}/{input.Occurrence}/{input.Item}/{input.Violation}");
        return result;
    }
}
