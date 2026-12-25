using BizSpec.Bpmn;
using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

/// <summary>
/// 論理モデルに対するフローグラフ・シナリオ解析・入力解析・網羅率評価の結果を 1 回だけ計算して共有するコンテキスト。
/// ModelValidator・CoverageEvaluator・CliApp・SingleFileHtmlBuilder・TestCaseCsvBuilder で再利用する。
/// </summary>
internal sealed class ModelAnalysisContext
{
    public ConcreteReview? Concrete { get; set; }
    public BizSpecModel Model { get; }
    private readonly Dictionary<BpmnModel, BpmnDocument> _bpmnDocuments = new();

    public BpmnDocument GetBpmnDocument(BpmnModel definitions)
    {
        if (!_bpmnDocuments.TryGetValue(definitions, out var document))
        {
            document = BpmnAutoLayout.CreateAll(definitions,
                root => Model.BpmnLayout?.Views.GetValueOrDefault($"diagrams/{definitions.Id}/{root}"));
            _bpmnDocuments.Add(definitions, document);
        }
        return document;
    }
    public TestCatalog Tests { get; }
    public IReadOnlyList<Diagnostic> Diagnostics { get; internal set; } = [];
    public Dictionary<string, Actor> ActorsById { get; }
    public Dictionary<string, BusinessObject> ObjectsById { get; }
    public Dictionary<string, BusinessTask> TasksById { get; }
    public Dictionary<string, SystemDefinition> SystemsById { get; }
    public Dictionary<string, SystemUseCase> SystemUseCaseByTaskId { get; }

    private readonly Dictionary<BusinessUseCase, BusinessFlowGraph> _businessGraphs = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BusinessTask, ServiceFlowGraph> _manualProcessGraphs = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SystemUseCase, ServiceFlowGraph> _serviceGraphs = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<UserInterface, UiFlowGraph> _uiGraphs = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SystemScenario, IReadOnlyList<ScenarioScreenStep>?> _screenSteps = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, UserInterface> _uisById;
    private readonly Dictionary<BusinessScenario, ScenarioFlowAnalysis> _businessAnalyses = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SystemScenario, ScenarioFlowAnalysis> _systemAnalyses = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SystemScenario, ScenarioInputAnalysis> _inputAnalyses = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<BusinessUseCase, (UseCaseCoverageReport Report, HashSet<string> CoveredTransitions)> _bucCoverage = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BusinessTask, (UseCaseCoverageReport Report, HashSet<string> CoveredTransitions)> _manualProcessCoverage = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SystemUseCase, (UseCaseCoverageReport Report, HashSet<string> CoveredTransitions)> _sucCoverage = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<UserInterface, (UiCoverageReport Report, HashSet<string> CoveredTransitions)> _uiCoverage = new(ReferenceEqualityComparer.Instance);
    private CoverageReview? _coverageReview;
    private ProductCoverageSummary? _productCoverage;
    private InputValidationCoverageReport? _inputValidationCoverage;
    private DecisionRuleCoverageReport? _decisionRuleCoverage;

    public ModelAnalysisContext(BizSpecModel model)
    {
        Model = model;
        Tests = new TestCatalog(this);
        ActorsById = model.Actors.ToFirstById(a => a.Id);
        ObjectsById = model.Objects.ToFirstById(o => o.Id);
        TasksById = model.Tasks.ToFirstById(t => t.Id);
        SystemsById = model.Systems.ToFirstById(s => s.Id);
        SystemUseCaseByTaskId = model.SystemUseCases.ToFirstById(s => s.Refines);
        _uisById = model.UserInterfaces.ToFirstById(u => u.Id);
    }

    public BusinessFlowGraph GetBusinessGraph(BusinessUseCase buc)
    {
        if (!_businessGraphs.TryGetValue(buc, out var graph))
        {
            graph = BusinessFlowGraph.Build(buc);
            _businessGraphs[buc] = graph;
        }
        return graph;
    }

    internal void RegisterBusinessGraph(BusinessUseCase buc, BusinessFlowGraph graph) =>
        _businessGraphs[buc] = graph;

    public ServiceFlowGraph GetManualProcessGraph(BusinessTask task)
    {
        if (!_manualProcessGraphs.TryGetValue(task, out var graph))
        {
            var proc = task.Process;
            graph = proc is not null
                ? ServiceFlowGraph.Build(proc.Nodes, proc.Transitions)
                : new ServiceFlowGraph([], [], false);
            _manualProcessGraphs[task] = graph;
        }
        return graph;
    }

    internal void RegisterManualProcessGraph(BusinessTask task, ServiceFlowGraph graph) =>
        _manualProcessGraphs[task] = graph;

    public ScenarioFlowAnalysis AnalyzeManualScenario(
        BusinessTask task,
        SystemScenario sc,
        bool suppressDuplicateGraphError = false)
    {
        if (!suppressDuplicateGraphError && _systemAnalyses.TryGetValue(sc, out var cached))
            return cached;
        var analysis = ScenarioFlowAnalyzer.AnalyzeService(GetManualProcessGraph(task), sc, suppressDuplicateGraphError);
        if (!suppressDuplicateGraphError)
            _systemAnalyses[sc] = analysis;
        return analysis;
    }

    public (UseCaseCoverageReport Report, HashSet<string> CoveredTransitions) GetManualProcessCoverage(BusinessTask task)
    {
        if (!_manualProcessCoverage.TryGetValue(task, out var result))
        {
            result = CoverageEvaluator.EvaluateManualProcessCore(this, task);
            _manualProcessCoverage[task] = result;
        }
        return result;
    }

    public ServiceFlowGraph GetServiceGraph(SystemUseCase suc)
    {
        if (!_serviceGraphs.TryGetValue(suc, out var graph))
        {
            graph = ServiceFlowGraph.Build(suc);
            _serviceGraphs[suc] = graph;
        }
        return graph;
    }

    internal void RegisterServiceGraph(SystemUseCase suc, ServiceFlowGraph graph) =>
        _serviceGraphs[suc] = graph;

    public UiFlowGraph GetUiGraph(UserInterface ui)
    {
        if (!_uiGraphs.TryGetValue(ui, out var graph))
        {
            graph = UiFlowGraph.Build(ui);
            _uiGraphs[ui] = graph;
        }
        return graph;
    }

    public UserInterface? ResolveUi(SystemDefinition sys, SystemUseCase suc)
    {
        if (suc.Kind != "user" || string.IsNullOrEmpty(suc.Ui)) return null;
        if (_uisById.TryGetValue(suc.Ui, out var ui) && string.Equals(ui.SystemId, sys.Id, StringComparison.Ordinal))
            return ui;
        foreach (var cand in sys.UserInterfaces)
        {
            if (string.Equals(cand.Id, suc.Ui, StringComparison.Ordinal)) return cand;
        }
        return null;
    }

    public ScenarioFlowAnalysis AnalyzeBusinessScenario(
        BusinessUseCase buc,
        BusinessScenario sc,
        bool suppressDuplicateGraphError = false)
    {
        if (!suppressDuplicateGraphError && _businessAnalyses.TryGetValue(sc, out var cached))
        {
            return cached;
        }
        var graph = GetBusinessGraph(buc);
        var analysis = ScenarioFlowAnalyzer.AnalyzeBusiness(graph, sc, suppressDuplicateGraphError);
        if (!suppressDuplicateGraphError)
        {
            _businessAnalyses[sc] = analysis;
        }
        return analysis;
    }

    internal void CacheBusinessScenarioAnalysis(BusinessScenario sc, ScenarioFlowAnalysis analysis) =>
        _businessAnalyses[sc] = analysis;

    public ScenarioFlowAnalysis AnalyzeSystemScenario(
        SystemDefinition sys,
        SystemUseCase suc,
        SystemScenario sc,
        UserInterface? ui = null,
        HashSet<string>? scopeSet = null,
        bool suppressDuplicateGraphError = false)
    {
        if (!suppressDuplicateGraphError && _systemAnalyses.TryGetValue(sc, out var cached))
            return cached;

        ScenarioFlowAnalysis analysis;
        if (suc.Kind == "service")
        {
            analysis = ScenarioFlowAnalyzer.AnalyzeService(GetServiceGraph(suc), sc, suppressDuplicateGraphError);
        }
        else
        {
            ui ??= ResolveUi(sys, suc);
            if (ui is null)
            {
                analysis = new([], [], [], null, [$"未定義のユーザーインターフェース '{suc.Ui}' を参照しています。"]);
            }
            else
            {
                scopeSet ??= suc.Scope.ToHashSet(StringComparer.Ordinal);
                analysis = ScenarioFlowAnalyzer.AnalyzeUser(suc, GetUiGraph(ui), scopeSet, sc, suppressDuplicateGraphError);
            }
        }
        if (!suppressDuplicateGraphError)
        {
            _systemAnalyses[sc] = analysis;
        }
        return analysis;
    }

    internal void CacheSystemScenarioAnalysis(SystemScenario sc, ScenarioFlowAnalysis analysis) =>
        _systemAnalyses[sc] = analysis;

    public ScenarioInputAnalysis AnalyzeScenarioInputs(SystemScenario sc, UserInterface ui)
    {
        if (_inputAnalyses.TryGetValue(sc, out var cached))
            return cached;
        var analysis = ScenarioInputAnalyzer.Analyze(sc, GetUiGraph(ui));
        _inputAnalyses[sc] = analysis;
        return analysis;
    }

    public (UseCaseCoverageReport Report, HashSet<string> CoveredTransitions) GetBusinessCoverage(BusinessUseCase buc)
    {
        if (!_bucCoverage.TryGetValue(buc, out var result))
        {
            result = CoverageEvaluator.EvaluateBusinessUseCaseCore(this, buc);
            _bucCoverage[buc] = result;
        }
        return result;
    }

    public (UseCaseCoverageReport Report, HashSet<string> CoveredTransitions) GetSystemCoverage(SystemDefinition sys, SystemUseCase suc)
    {
        if (!_sucCoverage.TryGetValue(suc, out var result))
        {
            result = CoverageEvaluator.EvaluateSystemUseCaseCore(this, sys, suc);
            _sucCoverage[suc] = result;
        }
        return result;
    }

    public (UiCoverageReport Report, HashSet<string> CoveredTransitions) GetUiCoverage(SystemDefinition sys, UserInterface ui)
    {
        if (!_uiCoverage.TryGetValue(ui, out var result))
        {
            result = CoverageEvaluator.EvaluateUserInterfaceCore(this, sys, ui);
            _uiCoverage[ui] = result;
        }
        return result;
    }

    public IReadOnlyList<ScenarioScreenStep>? GetScreenSteps(SystemScenario scenario, UserInterface ui)
    {
        if (!_screenSteps.TryGetValue(scenario, out var steps))
        {
            steps = ScenarioInputAnalyzer.ScreenSteps(scenario, GetUiGraph(ui), AnalyzeScenarioInputs(scenario, ui));
            _screenSteps.Add(scenario, steps);
        }
        return steps;
    }

    public CoverageReview GetCoverageReview() => _coverageReview ??= new CoverageReview(this);

    public ProductCoverageSummary GetProductCoverage() =>
        _productCoverage ??= CoverageEvaluator.EvaluateProductCoverage(this);

    public InputValidationCoverageReport GetInputValidationCoverage() =>
        _inputValidationCoverage ??= CoverageEvaluator.EvaluateInputValidationCoverage(this);

    public DecisionRuleCoverageReport GetDecisionRuleCoverage() =>
        _decisionRuleCoverage ??= CoverageEvaluator.EvaluateDecisionRuleCoverage(this);
}
