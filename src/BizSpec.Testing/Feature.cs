namespace BizSpec.Testing;

/// <summary>入力を持たない機能の入力型。</summary>
public sealed record None
{
    public static readonly None Value = new();
}

/// <summary>
/// 前提条件。仕様書に表示する文と、実行時の自動確認。
/// Confirm を指定すると、自動確認の代わりに人が確かめる。Check の後で判定を待ち、受け取った判定から実測値を作る。
/// </summary>
public sealed record Condition<TSystem, TInput>(string Text, Func<TSystem, TInput, Observation[]> Check,
    Func<TSystem, Judgment, Observation[]>? Confirm = null);

/// <summary>事後条件。満たしたときだけ出力を確定する。Confirm は前提条件と同じ。</summary>
public sealed record Outcome<TSystem, TInput, TOutput>(
    string Text, Func<TSystem, TInput, Observation[]> Check, Func<TSystem, TInput, TOutput> Output,
    Func<TSystem, Judgment, Observation[]>? Confirm = null);

/// <summary>
/// 機能のシナリオ。事前処理、前提条件、手順、事後条件と出力、事後処理を持つ。単独でも業務からの呼び出しでも実行できる。
/// 定義を読むときは各メソッドで文言と処理を集めるだけで、処理は実行時にだけ呼ぶ。
/// </summary>
public abstract class Feature<TSystem, TInput, TOutput> : IScenario<TSystem>
{
    public abstract string Id { get; }
    public abstract string Title { get; }
    public abstract string Goal { get; }

    /// <summary>業務の実行設定で表に出す短い名前。null なら Title を使う。</summary>
    public virtual string? Short => null;

    /// <summary>実行中の呼び出しの入力。手順の処理から参照する。</summary>
    protected TInput Input { get; private set; } = default!;

    /// <summary>単独実行の入力。入力を持つ機能は、事前処理で用意するデータに合わせて返す。</summary>
    protected virtual TInput StandaloneInput => typeof(TInput) == typeof(None)
        ? (TInput)(object)None.Value
        : throw new NotSupportedException($"{Id} は単独実行の入力を定義していません。");

    protected abstract void Prepare(Preparations<TSystem> p);
    protected abstract Condition<TSystem, TInput> Given();
    protected abstract void Steps(Steps<TSystem> s);
    protected abstract Outcome<TSystem, TInput, TOutput> Then();
    protected virtual void Cleanup(Preparations<TSystem> p) { }

    public FeaturePlan<TSystem> Plan()
    {
        var preparations = new Preparations<TSystem>();
        Prepare(preparations);
        var steps = new Steps<TSystem>();
        Steps(steps);
        var cleanups = new Preparations<TSystem>();
        Cleanup(cleanups);
        var given = Given();
        var then = Then();
        return new FeaturePlan<TSystem>(
            Id, Title, preparations.Items, new(given.Text, s => given.Check(s, Input), given.Confirm),
            steps.Items, new(then.Text, s => then.Check(s, Input), then.Confirm), s => then.Output(s, Input), cleanups.Items,
            input => Input = (TInput)input!, Short);
    }

    /// <summary>単独実行の定義。事前処理と事後処理をすべて行い、DB 照合も行う。</summary>
    public ScenarioPlan<TSystem> Describe() => new(Id, Title, Goal, null, null,
        [new CallPlan<TSystem>(Plan(), CallSettings.All, VerifyDatabase: true, null, () => StandaloneInput, [], new())]);
}

/// <summary>
/// 業務のシナリオ。機能の呼び出しと、呼び出しの間に入れる準備（DB 登録など）を順に並べる。自分では画面を操作しない。
/// </summary>
public abstract class Business<TSystem> : IScenario<TSystem>
{
    public abstract string Id { get; }
    public abstract string Title { get; }
    public abstract string Goal { get; }

    /// <summary>仕様書に表示する前提条件と事後条件。確認は呼び出した機能がそれぞれ行う。</summary>
    public abstract string Given { get; }
    public abstract string Then { get; }

    protected abstract void Flow(Flow<TSystem> f);

    public ScenarioPlan<TSystem> Describe()
    {
        var flow = new Flow<TSystem>();
        Flow(flow);
        return new(Id, Title, Goal, Given, Then, flow.Calls);
    }
}

public interface IScenario<TSystem>
{
    string Id { get; }
    ScenarioPlan<TSystem> Describe();
}

/// <summary>呼び出しごとの事前処理の既定値。All は DB 初期化とアカウント切り替え、AccountOnly はアカウント切り替えだけを行う。</summary>
public enum Prepare { All, AccountOnly, None }

/// <summary>
/// 呼び出しの実行設定。Initialize は DB 初期化など、Account はアカウント切り替え、Cleanup は事後処理を行うか。
/// 既定値は C# の定義で決め、アプリで変えた値は bizspec.testing.json に保存する。
/// </summary>
public sealed record CallSettings(bool Initialize, bool Account, bool Cleanup)
{
    public static readonly CallSettings All = new(true, true, true);

    public static CallSettings From(Prepare prepare, bool cleanup) =>
        new(prepare == Prepare.All, prepare != Prepare.None, cleanup);
}

public sealed class Flow<TSystem>
{
    private List<Setup<TSystem>> setups = [];
    internal List<CallPlan<TSystem>> Calls { get; } = [];

    /// <summary>入力を持たない機能を呼び出す。</summary>
    public Call<TOutput> Call<TOutput>(Feature<TSystem, None, TOutput> feature, Prepare prepare, bool cleanup) =>
        Add<TOutput>(feature.Plan(), prepare, cleanup, null, () => None.Value);

    /// <summary>
    /// 機能を呼び出す。input は仕様書に表示する引き継ぎの説明（引き継がないときは null）、
    /// value は入力を作る処理で、呼び出しの直前に評価する。
    /// </summary>
    public Call<TOutput> Call<TInput, TOutput>(Feature<TSystem, TInput, TOutput> feature, Prepare prepare, bool cleanup,
        string? input, Func<TInput> value) =>
        Add<TOutput>(feature.Plan(), prepare, cleanup, input, () => value());

    /// <summary>次の呼び出しの前に行う準備。番号を付けず、判定もしない。</summary>
    public void Prepare(string title, string expected, Action<TSystem> run) => setups.Add(new(title, expected, run));

    private Call<TOutput> Add<TOutput>(FeaturePlan<TSystem> feature, Prepare prepare, bool cleanup, string? input, Func<object?> value)
    {
        var output = new OutputSlot();
        Calls.Add(new(feature, CallSettings.From(prepare, cleanup), VerifyDatabase: false, input, value, setups, output));
        setups = [];
        return new Call<TOutput>(feature.Id, output);
    }
}

/// <summary>呼び出しの参照。Output は事後条件を満たした後にだけ読める。</summary>
public sealed class Call<TOutput>
{
    private readonly string scenario;
    private readonly OutputSlot slot;

    internal Call(string scenario, OutputSlot slot) => (this.scenario, this.slot) = (scenario, slot);

    public TOutput Output => slot.Has ? (TOutput)slot.Value! : throw new InvalidOperationException($"{scenario} の出力がまだありません。");
}

/// <summary>呼び出しの出力の置き場所。実行の開始時に空にする。</summary>
public sealed class OutputSlot
{
    public bool Has { get; private set; }
    public object? Value { get; private set; }

    public void Set(object? value) => (Has, Value) = (true, value);
    public void Clear() => (Has, Value) = (false, null);
}

/// <summary>実行と仕様書の表示に使う、型引数を TSystem だけにした定義。Given・Then は業務でだけ持つ。</summary>
public sealed record ScenarioPlan<TSystem>(
    string Id, string Title, string Goal, string? Given, string? Then,
    IReadOnlyList<CallPlan<TSystem>> Calls)
{
    /// <summary>使えるモード（Runner.Auto または Runner.Guided）。null ならどちらでも実行できる。</summary>
    public string? Mode { get; init; }

    /// <summary>手順が不合格になったら、後続に進まずに終える。</summary>
    public bool StopOnFailure { get; init; }

    /// <summary>呼び出しごとの実行設定を置き換えた定義。settings が null なら C# の定義どおり。</summary>
    public ScenarioPlan<TSystem> With(IReadOnlyList<CallSettings>? settings)
    {
        if (settings == null) return this;
        if (settings.Count != Calls.Count)
            throw new InvalidOperationException($"{Id} の実行設定は呼び出し {settings.Count} 件分ですが、定義は {Calls.Count} 件です。");
        return this with { Calls = [.. Calls.Select((c, i) => c with { Settings = settings[i] })] };
    }

    /// <summary>
    /// アプリで変えたグループを反映した定義。groups はシナリオ ID から設定を返し、null なら C# の定義どおり。
    /// 業務のグループは、業務で設定するまで呼び出し先の機能のグループを使う。業務のグループは手順の通し番号の順に並べる。
    /// </summary>
    public ScenarioPlan<TSystem> WithGroups(Func<string, string?[]?> groups)
    {
        var calls = Calls.Select(c => c with { Feature = c.Feature.WithGroups(groups(c.Feature.Id)) }).ToList();
        if (Given != null && groups(Id) is { } own)
        {
            int total = calls.Sum(c => c.Feature.Steps.Count);
            if (own.Length != total) throw new InvalidOperationException($"{Id} のグループは手順 {own.Length} 件分ですが、定義は {total} 件です。");
            int offset = 0;
            for (int i = 0; i < calls.Count; i++)
            {
                int count = calls[i].Feature.Steps.Count;
                calls[i] = calls[i] with { Feature = calls[i].Feature.WithGroups(own[offset..(offset + count)]) };
                offset += count;
            }
        }
        return this with { Calls = calls };
    }
}

/// <summary>機能の呼び出し。単独実行は呼び出し1件の業務として扱う。</summary>
public sealed record CallPlan<TSystem>(
    FeaturePlan<TSystem> Feature, CallSettings Settings, bool VerifyDatabase,
    string? Input, Func<object?> Value, IReadOnlyList<Setup<TSystem>> Setups, OutputSlot Output)
{
    /// <summary>事前処理を実行するか。アカウント切り替えは Account、それ以外（DB 初期化など）は Initialize に従う。</summary>
    public bool Enabled(Preparation<TSystem> preparation) =>
        preparation.Kind == "account" ? Settings.Account : Settings.Initialize;
}

public sealed record FeaturePlan<TSystem>(
    string Id, string Title,
    IReadOnlyList<Preparation<TSystem>> Preparations,
    Check<TSystem> Given,
    IReadOnlyList<Step<TSystem>> Steps,
    Check<TSystem> Then,
    Func<TSystem, object?> Output,
    IReadOnlyList<Preparation<TSystem>> Cleanups,
    Action<object?> Bind,
    string? Short = null)
{
    /// <summary>手順のグループを置き換えた定義。null なら変えない。空欄のグループはグループなしにする。</summary>
    public FeaturePlan<TSystem> WithGroups(string?[]? groups)
    {
        if (groups == null) return this;
        if (groups.Length != Steps.Count)
            throw new InvalidOperationException($"{Id} のグループは手順 {groups.Length} 件分ですが、定義は {Steps.Count} 件です。");
        return this with
        {
            Steps = [.. Steps.Select((s, i) => new Step<TSystem>
            {
                Number = s.Number, Title = s.Title, Action = s.Action,
                Group = string.IsNullOrWhiteSpace(groups[i]) ? null : groups[i],
                Expected = s.Expected, Do = s.Do, Ready = s.Ready, Check = s.Check, Database = s.Database
            })]
        };
    }
}

public sealed record Check<TSystem>(string Text, Func<TSystem, Observation[]> Run,
    Func<TSystem, Judgment, Observation[]>? Confirm = null);

/// <summary>事前処理・事後処理。番号を付けず、目視判定もしない。Person はアカウント切り替えの相手。</summary>
public sealed record Preparation<TSystem>(string Kind, string Title, Action<TSystem> Run, string? Person = null);

/// <summary>業務の準備。呼び出しの間に行う DB 登録など。</summary>
public sealed record Setup<TSystem>(string Title, string Expected, Action<TSystem> Run);

public sealed class Preparations<TSystem>
{
    internal List<Preparation<TSystem>> Items { get; } = [];

    public void InitializeDatabase(Action<TSystem> run) => Items.Add(new("initialize", "DBを初期化する", run));
    public void SwitchAccount(string person, Action<TSystem> run) => Items.Add(new("account", person + "に切り替える", run, person));
    public void Run(string title, Action<TSystem> run) => Items.Add(new("cleanup", title, run));
}

public sealed record DatabaseVerification<TSystem>(
    string Title, IReadOnlyList<TableSchema> Tables, Func<TSystem, TableSet> Actual, Func<TSystem, TableSet> Expected);

public sealed class Step<TSystem>
{
    public required int Number { get; init; }
    public required string Title { get; init; }
    public required string Action { get; init; }
    public string? Group { get; init; }
    public string Expected { get; internal set; } = "";
    public Action<TSystem> Do { get; internal set; } = _ => { };
    /// <summary>操作後の画像を撮ってよいか。null なら、画面の変化が止まったときに撮る。</summary>
    public Func<TSystem, bool>? Ready { get; internal set; }
    public Func<TSystem, Observation[]> Check { get; internal set; } = _ => [];
    public DatabaseVerification<TSystem>? Database { get; internal set; }
}

public sealed class Steps<TSystem>
{
    private string? group;
    internal List<Step<TSystem>> Items { get; } = [];

    public StepBuilder<TSystem> Step(string title, string action)
    {
        var step = new Step<TSystem> { Number = Items.Count + 1, Title = title, Action = action, Group = group };
        Items.Add(step);
        return new(step);
    }

    /// <summary>連続した手順を1段階だけまとめる。</summary>
    public void Group(string name, Action<Steps<TSystem>> body)
    {
        group = name;
        body(this);
        group = null;
    }
}

public sealed class StepBuilder<TSystem>(Step<TSystem> step)
{
    public StepBuilder<TSystem> Do(Action<TSystem> action)
    {
        step.Do = action;
        return this;
    }

    /// <summary>
    /// 操作の後、条件を満たしてから画像を撮り、期待値を確かめる。読み込みに時間がかかる画面など、表示が遅れて変わる手順に付ける。
    /// 10秒以内に満たさなければ、この手順を不合格にする。
    /// </summary>
    public StepBuilder<TSystem> CaptureWhen(Func<TSystem, bool> ready)
    {
        step.Ready = ready;
        return this;
    }

    /// <summary>期待値の文言と自動確認。伴走モードではこの文言1件を判定する。</summary>
    public StepBuilder<TSystem> Expect(string text, Func<TSystem, Observation[]> check)
    {
        step.Expected = text;
        step.Check = check;
        return this;
    }

    /// <summary>この手順の直後に DB の行と列を照合する。機能の単独実行でだけ行う。</summary>
    public StepBuilder<TSystem> VerifyDatabase(string title, IReadOnlyList<TableSchema> tables,
        Func<TSystem, TableSet> actual, Func<TSystem, TableSet> expected)
    {
        step.Database = new(title, tables, actual, expected);
        return this;
    }
}
