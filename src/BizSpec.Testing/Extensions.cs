namespace BizSpec.Testing;

/// <summary>製品側が実装する。テスト対象の起動・終了と、録画の方法を決める。</summary>
public interface ISystemFactory<TSystem>
{
    /// <summary>アプリを起動し、画面操作と DB 操作をまとめたシステムクラスを返す。</summary>
    TSystem Start();

    /// <summary>実行の記録フォルダーに録画を始める。</summary>
    IEvidenceRecorder Record(TSystem system, string directory);

    void Stop(TSystem system);
}

/// <summary>動画と操作前後の画像。秒数は録画を一時停止していた時間を含まない。</summary>
public interface IEvidenceRecorder : IDisposable
{
    double Seconds { get; }
    void Pause();
    void Resume();

    /// <summary>録画対象のウィンドウが最小化されていれば元に戻し、戻した画面が届くまで待つ。手順の操作の前に呼ぶ。</summary>
    void Restore();

    /// <summary>
    /// 指定した時刻（Stopwatch.GetTimestamp）より後の画面が届き、画面の変化が止まるまで待つ。手順の操作の後の画像を撮る前に呼ぶ。
    /// CaptureWhen があれば ready は true。最後に条件を満たさなかった時刻以降の画面を待ち、静止を確かめる時間を短くする。
    /// </summary>
    void WaitForChange(long timestamp, bool ready);

    /// <summary>
    /// 画面の変化が止まるまで待つ。事前処理など、画面の変化を待たずに続けた操作の後、最初の手順の操作前の画像を撮る前に呼ぶ。
    /// 待たないと、操作の途中の画面（利用者を切り替える途中のメニューなど）が操作前の画像に残ることがある。
    /// </summary>
    void Settle();

    void SaveStill(string path);

    /// <summary>録画を終える。この後に SaveClip で区間を書き出せる。</summary>
    void Stop();

    void SaveClip(double start, double end, string path);
}
