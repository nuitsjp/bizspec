using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

/// <summary>HTML、CSV、実テスト突合で使うテストケースとその掲載順。</summary>
internal sealed class TestCatalog
{
    public IReadOnlyList<TestSuite> Suites { get; }
    public IEnumerable<ExpectedTestCase> Cases =>
        Suites.SelectMany(s => s.Cases).Select(c => c.Metadata);

    public TestCatalog(BizSpecModel model)
    {
        List<TestSuite> suites = [];
        foreach (var buc in model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal))
            suites.Add(new BusinessTests(buc));
        foreach (var task in model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
            if (task.Kind == "manual" && task.Process is not null)
                suites.Add(new ManualTests(task));
        foreach (var sys in model.Systems.OrderBy(s => s.Id, StringComparer.Ordinal))
            foreach (var suc in sys.SystemUseCases.OrderBy(u => u.Id, StringComparer.Ordinal))
                suites.Add(new SystemTests(sys, suc));
        Suites = suites;
    }

    public static void ValidateIds(TestCatalog tests, List<Diagnostic> diagnostics)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var suite in tests.Suites)
            foreach (var test in suite.Cases)
                if (!ids.Add(test.Metadata.Id))
                    diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, suite.SourceFile,
                        $"scenario:{test.Scenario.Id}", $"テストケース ID '{test.Metadata.Id}' が重複しています。"));
    }
}

internal sealed record TestCase(ExpectedTestCase Metadata, Scenario Scenario);

internal abstract record TestSuite(string Prefix, string Layer, string Target, string Name,
    string SourceFile, string SpecRoute, string Heading, IReadOnlyList<Scenario> Scenarios)
{
    public string Route => $"/tests/{Prefix}";
    public IReadOnlyList<TestCase> Cases { get; } = Scenarios.Select(sc =>
        new TestCase(new ExpectedTestCase($"{Prefix}/{sc.Id}", Layer, Target, Name, sc.Name), sc)).ToArray();

    public abstract UseCaseCoverageReport Coverage(ModelAnalysisContext context);
}

internal sealed record BusinessTests(BusinessUseCase UseCase) : TestSuite(
    $"business/{UseCase.Id}", "ビジネス", "ビジネス", UseCase.Name, UseCase.SourceFile,
    $"/business/use-cases/{UseCase.Id}", "ビジネスユースケーステスト", UseCase.Scenarios)
{
    public override UseCaseCoverageReport Coverage(ModelAnalysisContext context) =>
        context.GetBusinessCoverage(UseCase).Report;
}

internal sealed record ManualTests(BusinessTask Task) : TestSuite(
    $"business/tasks/{Task.Id}", "ビジネス（マニュアル作業）", "ビジネス", Task.Name, Task.SourceFile,
    $"/business/tasks/{Task.Id}", "マニュアル作業のテスト", Task.Process!.Scenarios)
{
    public override UseCaseCoverageReport Coverage(ModelAnalysisContext context) =>
        context.GetManualProcessCoverage(Task).Report;
}

internal sealed record SystemTests(SystemDefinition System, SystemUseCase UseCase) : TestSuite(
    $"systems/{System.Id}/{UseCase.Id}", "システム", System.Name, UseCase.Name, UseCase.SourceFile,
    $"/systems/{System.Id}/use-cases/{UseCase.Id}", "システムユースケーステスト", UseCase.Scenarios)
{
    public override UseCaseCoverageReport Coverage(ModelAnalysisContext context) =>
        context.GetSystemCoverage(System, UseCase).Report;
}
