using BizSpec.Core.Validation;
using BizSpec.Testing;
using static BizSpec.TestProtocol;

namespace BizSpec.Tests;

public sealed class TestExecutionTests
{
    [Theory]
    [InlineData(Runner.Guided, Runner.Auto)]
    [InlineData(Runner.Auto, Runner.Guided)]
    [InlineData(null, "invalid")]
    public void Create_RejectsUnsupportedModeBeforeWritingRecords(string? allowed, string requested)
    {
        var plan = new ScenarioPlan<object>("case", "確認", "目的", null, null, []) { Mode = allowed };
        var runs = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        Assert.Throws<InvalidOperationException>(() => Runner.Create(plan, requested, runs));
        Assert.False(Directory.Exists(runs));
    }

    [Fact]
    public void RecordFile_PublishesOnlyCompletedRecordsAndDoesNotOverwriteThem()
    {
        var run = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var partial = Path.Combine(run, "record.json.partial");
            File.WriteAllText(partial, "{");
            Assert.False(RecordFolder.HasRecord(run));

            const string final = """{"status":"エラー"}""";
            RunRecordFile.Write(run, final);
            Assert.True(RecordFolder.HasRecord(run));
            Assert.False(File.Exists(partial));
            Assert.Throws<IOException>(() => RunRecordFile.Write(run, "{}"));
            Assert.Equal(final, File.ReadAllText(Path.Combine(run, "record.json")));
        }
        finally { TemporaryFolder.Delete(run); }
    }

    [Fact]
    public void PipeMessages_PreserveTheWireFormatAndKeepEachMessageOnOneLine()
    {
        Assert.Equal("""{"protocol":2}""", Encode(new Hello(TestProtocol.Version)));
        const string body = "{\n  \"scenario\": \"確認\"\n}";
        var request = new Request("POST", "runs", body);
        var line = Encode(request);
        Assert.DoesNotContain('\n', line);
        Assert.Equal(request, Decode<Request>(line));

        var reply = new Reply(400, "不正な要求です。\n本文がありません。");
        line = Encode(reply);
        Assert.DoesNotContain('\n', line);
        Assert.Equal(reply, Decode<Reply>(line));
        Assert.Equal("""{"status":204,"text":null}""", Encode(new Reply(204)));
    }
}
