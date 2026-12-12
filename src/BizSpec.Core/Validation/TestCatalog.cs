using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

/// <summary>HTML、CSV、実テスト突合で使うテストケースとその掲載順。</summary>
internal sealed class TestCatalog
{
    public IReadOnlyList<TestSuite> Suites { get; }
    public IEnumerable<string> CaseIds => Suites.SelectMany(s => s.Cases).Select(c => c.Id);
    public IEnumerable<ExpectedTestCase> Cases =>
        Suites.SelectMany(s => s.Cases).Select(c => c.Metadata);

    public TestCatalog(ModelAnalysisContext context)
    {
        var model = context.Model;
        List<TestSuite> suites = [];
        foreach (var buc in model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal))
            suites.Add(new BusinessTests(buc, context));
        foreach (var task in model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
            if (task.Kind == "manual" && task.Process is not null)
                suites.Add(new ManualTests(task, context));
        foreach (var sys in model.Systems.OrderBy(s => s.Id, StringComparer.Ordinal))
            foreach (var suc in sys.SystemUseCases.OrderBy(u => u.Id, StringComparer.Ordinal))
                suites.Add(new SystemTests(sys, suc, context));
        Suites = suites;
    }

    public static void ValidateIds(TestCatalog tests, List<Diagnostic> diagnostics)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var suite in tests.Suites)
            foreach (var test in suite.Cases)
                if (!ids.Add(test.Id))
                    diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, suite.SourceFile,
                        $"scenario:{test.Scenario.Id}", $"テストケース ID '{test.Id}' が重複しています。"));
    }
}

internal sealed class TestCase(TestSuite suite, Scenario scenario, ModelAnalysisContext context)
{
    private readonly Lazy<DerivedTestCase> _definition = new(() => TestCaseDeriver.Derive(context, suite, scenario));
    public string Id { get; } = $"{suite.Prefix}/{scenario.Id}";
    public Scenario Scenario => scenario;
    public IReadOnlyList<string> Preconditions =>
        _preconditions ??= suite.CommonPreconditions.Union(Scenario.Preconditions, StringComparer.Ordinal).ToArray();
    private IReadOnlyList<string>? _preconditions;
    public DerivedTestCase Definition => _definition.Value;
    public ExpectedTestCase Metadata => new(Id, suite.Layer, suite.Target, suite.Name, Scenario.Name, Definition.Fingerprint);
}

internal abstract record TestSuite(string Prefix, string Layer, string Target, string Name,
    string SourceFile, string SpecRoute, string Heading, IReadOnlyList<Scenario> Scenarios, ModelAnalysisContext Context)
{
    public string Route => $"/tests/{Prefix}";
    public IReadOnlyList<TestCase> Cases => _cases ??= Scenarios.Select(sc => new TestCase(this, sc, Context)).ToArray();
    private IReadOnlyList<TestCase>? _cases;

    public abstract IEnumerable<string> CommonPreconditions { get; }
    public abstract UseCaseCoverageReport Coverage(ModelAnalysisContext context);
}

internal sealed record BusinessTests(BusinessUseCase UseCase, ModelAnalysisContext Analysis) : TestSuite(
    $"business/{UseCase.Id}", "ビジネス", "ビジネス", UseCase.Name, UseCase.SourceFile,
    $"/business/use-cases/{UseCase.Id}", "ビジネスユースケーステスト", UseCase.Scenarios, Analysis)
{
    public override IEnumerable<string> CommonPreconditions => UseCase.Preconditions;
    public override UseCaseCoverageReport Coverage(ModelAnalysisContext context) =>
        context.GetBusinessCoverage(UseCase).Report;
}

internal sealed record ManualTests(BusinessTask Task, ModelAnalysisContext Analysis) : TestSuite(
    $"business/tasks/{Task.Id}", "ビジネス（マニュアル作業）", "ビジネス", Task.Name, Task.SourceFile,
    $"/business/tasks/{Task.Id}", "マニュアル作業のテスト", Task.Process!.Scenarios, Analysis)
{
    public override IEnumerable<string> CommonPreconditions => Task.Preconditions;
    public override UseCaseCoverageReport Coverage(ModelAnalysisContext context) =>
        context.GetManualProcessCoverage(Task).Report;
}

internal sealed record SystemTests(SystemDefinition System, SystemUseCase UseCase, ModelAnalysisContext Analysis) : TestSuite(
    $"systems/{System.Id}/{UseCase.Id}", "システム", System.Name, UseCase.Name, UseCase.SourceFile,
    $"/systems/{System.Id}/use-cases/{UseCase.Id}", "システムユースケーステスト", UseCase.Scenarios, Analysis)
{
    public override IEnumerable<string> CommonPreconditions =>
        Analysis.TasksById[UseCase.Refines].Preconditions.Concat(UseCase.Preconditions);
    public override UseCaseCoverageReport Coverage(ModelAnalysisContext context) =>
        context.GetSystemCoverage(System, UseCase).Report;
}
