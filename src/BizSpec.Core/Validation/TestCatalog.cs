using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

/// <summary>HTML、CSV、実テスト突合で使うテストケースとその掲載順。</summary>
internal sealed class TestCatalog
{
    public IReadOnlyList<TestSuite> Suites { get; }
    public Dictionary<string, SystemTests> SystemByTaskId { get; } = new(StringComparer.Ordinal);
    private ILookup<(SystemDefinition, string), SystemTests>? _userTests;

    public IEnumerable<SystemTests> ForUi(SystemDefinition system, UserInterface ui)
    {
        _userTests ??= Suites.OfType<SystemTests>().Where(s => s.UseCase.Kind == "user" && s.UseCase.Ui != null)
            .ToLookup(s => (s.System, s.UseCase.Ui!));
        return _userTests[(system, ui.Id)];
    }

    public Dictionary<string, TestCase> CasesById =>
        _casesById ??= Suites.SelectMany(s => s.Cases).ToDictionary(c => c.Id, StringComparer.Ordinal);
    private Dictionary<string, TestCase>? _casesById;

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
            {
                var suite = new SystemTests(sys, suc, context);
                suites.Add(suite);
                SystemByTaskId.TryAdd(suc.Refines, suite);
            }
        Suites = suites;
    }

    public void ValidateIds(List<Diagnostic> diagnostics)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var suite in Suites)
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
    /// <summary>シナリオの仕様と具体的なテストを載せるページ。</summary>
    public string Route { get; } = $"{suite.SpecRoute}/scenarios/{scenario.Id}";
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
    public IReadOnlyList<TestCase> Cases => _cases ??= Scenarios.Select(sc => new TestCase(this, sc, Context)).ToArray();
    private IReadOnlyList<TestCase>? _cases;

    public abstract IEnumerable<string> CommonPreconditions { get; }
    public abstract UseCaseCoverageReport Coverage { get; }
}

internal sealed record BusinessTests(BusinessUseCase UseCase, ModelAnalysisContext Context) : TestSuite(
    $"business/{UseCase.Id}", "ビジネス", "ビジネス", UseCase.Name, UseCase.SourceFile,
    $"/business/use-cases/{UseCase.Id}", "ビジネスユースケーステスト", UseCase.Scenarios, Context)
{
    public override IEnumerable<string> CommonPreconditions => UseCase.Preconditions;
    public override UseCaseCoverageReport Coverage =>
        Context.GetBusinessCoverage(UseCase).Report;
}

internal sealed record ManualTests(BusinessTask Task, ModelAnalysisContext Context) : TestSuite(
    $"business/tasks/{Task.Id}", "ビジネス（マニュアル作業）", "ビジネス", Task.Name, Task.SourceFile,
    $"/business/tasks/{Task.Id}", "マニュアル作業のテスト", Task.Process!.Scenarios, Context)
{
    public override IEnumerable<string> CommonPreconditions => Task.Preconditions;
    public override UseCaseCoverageReport Coverage =>
        Context.GetManualProcessCoverage(Task).Report;
}

internal sealed record SystemTests(SystemDefinition System, SystemUseCase UseCase, ModelAnalysisContext Context) : TestSuite(
    $"systems/{System.Id}/{UseCase.Id}", "システム", System.Name, UseCase.Name, UseCase.SourceFile,
    $"/systems/{System.Id}/use-cases/{UseCase.Id}", "システムユースケーステスト", UseCase.Scenarios, Context)
{
    public override IEnumerable<string> CommonPreconditions =>
        Context.TasksById[UseCase.Refines].Preconditions.Concat(UseCase.Preconditions);
    public override UseCaseCoverageReport Coverage =>
        Context.GetSystemCoverage(System, UseCase).Report;
}
