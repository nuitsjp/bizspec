using BizSpec.Cli;
using BizSpec.Testing;

namespace Specifications;

// The recorder is text-only. The runner retains CLI observations or the operator's judgment in record.json.
internal sealed class Session(string directory, CancellationTokenSource stop) : ISystemFactory<Session>, IEvidenceRecorder
{
    public readonly string Work = Path.Combine(directory, "work");
    public string Output { get; set; } = "";
    public string? Input { get; private set; }
    public string[] Command { get; set; } = [];
    public bool Aborted { get; private set; }
    public string? Failure { get; private set; }

    public Observation[] Begin(Procedure procedure, string? handoff, string? input)
    {
        Input = input;
        Output = "";
        if (procedure.Automatic) return [Expect.True("作業場所", Directory.Exists(Work))];
        if (input != null) Console.WriteLine($"{handoff}\n引き継いだ値　{input}");
        Console.WriteLine($"準備　{procedure.Given}");
        return [Confirm("前提条件")];
    }

    public Observation[] Measure(Row row)
    {
        if (row.Measure == null)
        {
            Console.WriteLine($"【{row.Title}】{row.Action}\n期待値　{row.Expected}");
            return [];
        }
        var observation = Expect.True(row.Title, row.Measure(this));
        if (!observation.Passed)
        {
            Failure = $"{row.Title} の実測値が一致しません。";
            stop.Cancel();
        }
        return [observation];
    }

    public Judgment Judge(string target, CancellationToken token)
    {
        var result = ReadJudgment();
        if (!result.Passed)
        {
            Failure = $"{target} の目視判定は不合格です。{result.Comment}";
            stop.Cancel();
        }
        return result;
    }

    public Observation[] Finish(Procedure procedure)
    {
        if (procedure.Automatic || Failure != null) return [Expect.True(procedure.Then, Failure == null)];
        Console.WriteLine($"事後条件　{procedure.Then}\n引き継ぐ番号、版、判断などを実測欄に記入してください。");
        return [Confirm("事後条件")];
    }

    private Observation Confirm(string name)
    {
        var answer = ReadJudgment();
        Output = Input == null ? answer.Comment! : $"{Input}\n{answer.Comment}";
        return Expect.True($"{name}（{answer.Comment}）", answer.Passed);
    }

    private Judgment ReadJudgment()
    {
        while (true)
        {
            Console.Write("ok または ng と実測内容を空白で区切って入力（q で中断）> ");
            var line = Console.ReadLine()?.Trim();
            if (line is null or "q")
            {
                Aborted = true;
                throw new OperationCanceledException();
            }
            if (line.Split(' ', 2, StringSplitOptions.TrimEntries) is ["ok" or "ng", { Length: > 0 } note])
                return new(line.StartsWith("ok ", StringComparison.Ordinal), note);
        }
    }

    public (int Code, string Output) Invoke(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var initial = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(Work);
            int code = CliApp.Run(args, stdout, stderr);
            string text = stdout.ToString() + stderr;
            File.AppendAllText(Path.Combine(directory, "transcript.txt"),
                $"bizspec {string.Join(' ', args)}\n{text}exit {code}\n");
            return (code, text);
        }
        finally { Directory.SetCurrentDirectory(initial); }
    }

    public Session Start() { Directory.CreateDirectory(Work); return this; }
    public IEvidenceRecorder Record(Session system, string path) => this;
    public void Stop(Session system) { }
    public double Seconds => 0;
    public void Pause() { }
    public void Resume() { }
    public void Restore() { }
    public void WaitForChange(long timestamp) { }
    public void Settle() { }
    public void SaveStill(string path) { }
    public void Stop() { }
    public void SaveClip(double start, double end, string path) { }
    public void Dispose() { }
}
