using BizSpec.Cli;
using BizSpec.Testing;

namespace Specifications;

/// <summary>テスト1回分の作業場所。画面は録画せず、CLI の出力と操作者の判定を記録に残す。</summary>
internal sealed class Session : IEvidenceRecorder
{
    private string directory = "";

    public string Work => Path.Combine(directory, "work");
    public string Output { get; set; } = "";
    public string? Input { get; private set; }
    public string[] Command { get; set; } = [];

    public Observation[] Begin(Procedure procedure, string? handoff, string? input)
    {
        Input = input;
        Output = "";
        if (procedure.Automatic) return [Expect.True("作業場所", Directory.Exists(Work))];
        if (input != null) Console.WriteLine($"{handoff}\n引き継いだ値　{input}");
        Console.WriteLine($"準備　{procedure.Given}");
        return [];
    }

    public Observation[] Measure(Row row)
    {
        if (row.Measure != null) return [Expect.True(row.Title, row.Measure(this))];
        Console.WriteLine($"【{row.Title}】{row.Action}\n期待値　{row.Expected}");
        return [];
    }

    public Observation[] Finish(Procedure procedure)
    {
        if (procedure.Automatic) return [Expect.True(procedure.Then, true)];
        Console.WriteLine($"事後条件　{procedure.Then}\n引き継ぐ番号、版、判断などを実測欄に記入してください。");
        return [];
    }

    /// <summary>前提条件と事後条件の判定。コメントを次の作業に引き継ぐ。</summary>
    public Observation[] Confirm(string name, Judgment judgment)
    {
        Output = Input == null ? judgment.Comment ?? "" : $"{Input}\n{judgment.Comment}";
        return [Expect.True($"{name}（{judgment.Comment}）", judgment.Passed)];
    }

    /// <summary>コンソールから判定を受け取る。</summary>
    public static Judgment Ask(string target, CancellationToken token)
    {
        while (true)
        {
            Console.Write("ok または ng と実測内容を空白で区切って入力（q で中断）> ");
            var line = Console.ReadLine()?.Trim();
            if (line is null or "q") throw new OperationCanceledException();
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

    public sealed class Factory : ISystemFactory<Session>
    {
        public Session Start() => new();
        public IEvidenceRecorder Record(Session session, string path)
        {
            session.directory = Path.GetFullPath(path);
            Directory.CreateDirectory(session.Work);
            return session;
        }
        public void Stop(Session session) { }
    }

    public double Seconds => 0;
    public void Pause() { }
    public void Resume() { }
    public void Restore() { }
    public void WaitForChange(long timestamp, bool ready) { }
    public void Settle() { }
    public void SaveStill(string path) { }
    public void Stop() { }
    public void SaveClip(double start, double end, string path) { }
    public void Dispose() { }
}
