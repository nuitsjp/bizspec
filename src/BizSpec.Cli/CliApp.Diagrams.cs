using System.Diagnostics.CodeAnalysis;

namespace BizSpec.Cli;

public static partial class CliApp
{
    private static bool TryParseDiagramArgs(string[] args, string selector, string usage, TextWriter stderr,
        [NotNullWhen(true)] out string? input, out string? output, out string? selection)
    {
        input = output = selection = null;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            var parts = arg.Split('=', 2);
            if (parts[0] == selector || parts[0] is "-o" or "--output")
            {
                var value = parts.Length == 2 ? parts[1] : i + 1 < args.Length ? args[++i] : null;
                if (string.IsNullOrWhiteSpace(value) || value.StartsWith('-'))
                {
                    stderr.WriteLine($"オプション {parts[0]} の値を指定してください。");
                    return false;
                }
                if (parts[0] == selector) selection = value;
                else output = value;
            }
            else if (!TryAcceptPositionalArg(arg, ref input, stderr)) return false;
        }
        if (string.IsNullOrWhiteSpace(input))
        {
            stderr.WriteLine(usage);
            return false;
        }
        return true;
    }
}
