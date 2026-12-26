using System.Text.Encodings.Web;
using System.Text.Json;

namespace BizSpec;

internal static class RunRecordFile
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // record.json があるとアプリは保存先への移動を始める。書き終わるまで別の名前にする。
    public static void Write(string directory, string json)
    {
        var file = Path.Combine(directory, "record.json");
        var partial = file + ".partial";
        File.WriteAllText(partial, json);
        File.Move(partial, file);
    }
}
