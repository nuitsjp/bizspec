using System.Reflection;
using System.Runtime.InteropServices;

namespace BizSpec.Testing;

/// <summary>
/// 何を、誰が、どの環境で実行したか。実行の開始時に記録する。
/// User と Machine は記録にだけ残し、仕様書には出力しない。
/// </summary>
public sealed record RunEnvironment
{
    /// <summary>アプリが自分のバージョンをテスト用 exe に渡す環境変数。</summary>
    public const string AppVersion = "BIZSPEC_APP_VERSION";

    /// <summary>テスト用 exe をビルドしたときのコミットと、未コミットの変更の有無。Git で管理していなければ null。</summary>
    public string? Commit { get; init; }
    public bool? Modified { get; init; }

    /// <summary>実行を指示したアプリのバージョン。コマンドラインと Studio からの実行では null。</summary>
    public string? App { get; init; }

    /// <summary>BizSpec.Testing のバージョン。</summary>
    public required string Library { get; init; }

    public required string User { get; init; }
    public required string Machine { get; init; }
    public required string Os { get; init; }
    public required string Runtime { get; init; }

    internal static RunEnvironment Current()
    {
        var source = Assembly.GetEntryAssembly()!.GetCustomAttributes<AssemblyMetadataAttribute>();
        string? Find(string key) => source.FirstOrDefault(a => a.Key == "BizSpec.Testing." + key)?.Value;
        return new()
        {
            Commit = Find("Commit"),
            Modified = Find("Modified") is { } modified ? modified == "true" : null,
            App = Environment.GetEnvironmentVariable(AppVersion),
            Library = typeof(RunEnvironment).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion,
            User = Environment.UserName,
            Machine = Environment.MachineName,
            Os = RuntimeInformation.OSDescription,
            Runtime = RuntimeInformation.FrameworkDescription
        };
    }
}
