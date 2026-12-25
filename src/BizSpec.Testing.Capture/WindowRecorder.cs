using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;

namespace BizSpec.Testing.Capture;

/// <summary>
/// Windows Graphics Capture でアプリの画面を録画する。動画は一定のフレームレートで書き、
/// 一時停止中はフレームを書かないため、伴走モードの判定待ちは動画に含まれない。
/// 録画中に異常終了しても途中まで再生できるよう、Matroska（mkv）に書く。
/// 指定したメインウィンドウに加え、同じプロセスの表示中のウィンドウ（ダイアログ、子ウィンドウ、ドロップダウンなど）も録画し、
/// 画面上の位置と重なり順のとおりにメインウィンドウの画面へ重ねる。範囲はメインウィンドウで、はみ出した部分は切れる。
/// ほかのアプリのウィンドウは映らない。ただし、ウィンドウ単位で録画できないウィンドウ（Windows Server 2025 での、
/// タスクバーに出ない所有ウィンドウなど）は、メインウィンドウがあるモニター全体の録画からその範囲を切り出して重ねる。
/// この範囲には、重なったほかのアプリのウィンドウやロック画面が映ることがある。
/// ウィンドウの大きさが変わったら受け取るフレームの大きさを合わせ、動画は録画開始時の大きさの枠に縮小して収める。
/// 画像はその時点のメインウィンドウの大きさで保存する。
/// </summary>
public sealed class WindowRecorder : IEvidenceRecorder
{
    public const int Fps = 20;
    private const int DiscoverMilliseconds = 100;
    private readonly IntPtr window;
    private readonly uint processId;
    private readonly IDirect3DDevice device;
    private readonly WindowCapture main;
    // メインウィンドウ以外のウィンドウ。order は前面から順に並ぶ。
    private readonly Dictionary<IntPtr, WindowCapture> others = [];
    private List<IntPtr> order = [];
    // ウィンドウ単位で録画できず、モニターの録画から切り出すウィンドウ。
    private readonly HashSet<IntPtr> cropped = [];
    private WindowCapture? monitor;
    private (int Left, int Top) monitorOrigin;
    private readonly object discovery = new();
    private readonly Process encoder;
    private readonly Thread writer;
    private readonly object gate = new();
    private readonly int width, height;
    private byte[]? latest;
    private Picture? still;
    private long latestTicks;
    // ウィンドウが増えたことに最後に気付いた時刻。書き込みスレッドが先に見つけることもある。
    private long opened;
    private long frames;
    private volatile bool paused, stopping;

    private readonly string path;
    private bool stopped;

    public double Seconds => Interlocked.Read(ref frames) / (double)Fps;

    /// <summary>directory に recording.mkv を書く。Dispose で削除する。</summary>
    public WindowRecorder(IntPtr window, string directory)
    {
        this.window = window;
        GetWindowThreadProcessId(window, out processId);
        path = System.IO.Path.Combine(directory, "recording.mkv");
        device = CreateDevice();
        main = new WindowCapture(CreateItem(window), window, device, Compose);
        // yuv420p は偶数の幅と高さが必要。
        width = main.Size.Width & ~1;
        height = main.Size.Height & ~1;
        var start = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
        foreach (var arg in $"-hide_banner -loglevel error -y -f rawvideo -pixel_format bgra -video_size {width}x{height} -framerate {Fps} -i pipe:0 -an -pix_fmt yuv420p -c:v libx264 -preset ultrafast -crf 20 -g {Fps}".Split(' '))
            start.ArgumentList.Add(arg);
        start.ArgumentList.Add(path);
        encoder = Process.Start(start)!;
        Discover();
        main.Start();
        writer = new Thread(Write) { IsBackground = true };
        writer.Start();
    }

    public void Pause() => paused = true;
    public void Resume() => paused = false;

    public void Restore()
    {
        if (!IsIconic(window)) return;
        long restored = Stopwatch.GetTimestamp();
        const int restore = 9;
        ShowWindow(window, restore);
        WaitForChange(restored, ready: false);
    }

    // 操作の後、画面の変化を反映したフレームが届き、描画が止まるまで待つ。変化がなければ上限で打ち切る。
    // 操作で開いたダイアログを取りこぼさないよう、ウィンドウを調べ直し、録画を始めたウィンドウは最初のフレームまで待つ。
    public void WaitForChange(long ticks, bool ready)
    {
        const int limitMilliseconds = 1000;
        var watch = Stopwatch.StartNew();
        while (!ready && Interlocked.Read(ref latestTicks) <= ticks && watch.ElapsedMilliseconds < limitMilliseconds) Thread.Sleep(10);
        Discover();
        watch.Restart();
        while (watch.ElapsedMilliseconds < limitMilliseconds)
        {
            lock (gate)
                if (others.Values.All(c => c.Frame != null) && (cropped.Count == 0 || monitor?.Arrived > opened)) break;
            Thread.Sleep(10);
        }
        // 開いたウィンドウの最初のフレームは中身を描く前のことがあるため、長めに待つ。表示を確かめた後なら要らない。
        bool drawing = !ready && Interlocked.Read(ref opened) > ticks;
        WaitForQuiet(drawing ? 300 : 100, limitMilliseconds);
    }

    public void Settle() => WaitForQuiet(300, 3000);

    // 呼び出してから quietMilliseconds の間、新しいフレームが届かなければ止まったとみなす。
    // 書き込みスレッドが最後のフレームを動画に書けるよう、2フレーム分（100ミリ秒）以上にする。
    private void WaitForQuiet(int quietMilliseconds, int limitMilliseconds)
    {
        long start = Stopwatch.GetTimestamp(), quiet = Stopwatch.Frequency * quietMilliseconds / 1000;
        var watch = Stopwatch.StartNew();
        while (Stopwatch.GetTimestamp() - Math.Max(Interlocked.Read(ref latestTicks), start) < quiet && watch.ElapsedMilliseconds < limitMilliseconds)
            Thread.Sleep(10);
    }

    public void SaveStill(string path)
    {
        Picture frame;
        var watch = Stopwatch.StartNew();
        // 録画開始の直後は最初のフレームが届くまで待つ。
        while (Volatile.Read(ref latest) == null && watch.ElapsedMilliseconds < 3000) Thread.Sleep(10);
        lock (gate) frame = still ?? throw new InvalidOperationException("ウィンドウの画面を取得できません。");
        var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.Pixels, frame.Width * 4);
        var png = new PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }

    /// <summary>同じプロセスの表示中のウィンドウを調べ、録画を始めたり終えたりする。</summary>
    private void Discover()
    {
        lock (discovery)
        {
            long now = Stopwatch.GetTimestamp();
            var found = new List<IntPtr>();
            EnumWindows((handle, _) =>
            {
                if (handle != window && IsWindowVisible(handle) && !IsIconic(handle) && !Cloaked(handle)
                    && GetWindowThreadProcessId(handle, out var id) != 0 && id == processId && Bounds(handle) is { Width: > 0, Height: > 0 })
                    found.Add(handle);
                return true;
            }, IntPtr.Zero);
            List<WindowCapture> closed;
            List<IntPtr> added;
            bool uncropped;
            lock (gate)
            {
                closed = [.. others.Where(o => !found.Contains(o.Key)).Select(o => o.Value)];
                foreach (var c in closed) others.Remove(c.Handle);
                uncropped = cropped.RemoveWhere(h => !found.Contains(h)) > 0;
                added = [.. found.Where(h => !others.ContainsKey(h) && !cropped.Contains(h))];
            }
            foreach (var c in closed) c.Dispose();
            var captures = new List<WindowCapture>();
            var crops = new List<IntPtr>();
            foreach (var handle in added)
            {
                // 見つけてから録画を始めるまでに閉じたウィンドウは飛ばす。
                try { captures.Add(new WindowCapture(CreateItem(handle), handle, device, Compose)); }
                catch (ArgumentException) when (!IsWindowVisible(handle)) { }
                catch (ArgumentException) { crops.Add(handle); }
            }
            WindowCapture? started = null, ended = null;
            bool reordered;
            lock (gate)
            {
                foreach (var c in captures) others[c.Handle] = c;
                cropped.UnionWith(crops);
                if (cropped.Count > 0 && monitor == null) monitor = started = OpenMonitor();
                if (cropped.Count == 0 && monitor != null) (ended, monitor) = (monitor, null);
                reordered = !order.SequenceEqual(found);
                order = found;
                if (captures.Count > 0 || crops.Count > 0) Interlocked.Exchange(ref opened, now);
            }
            foreach (var c in captures) c.Start();
            started?.Start();
            ended?.Dispose();
            if (closed.Count > 0 || uncropped || reordered) Compose();
        }
    }

    // メインウィンドウがあるモニター全体の録画。
    private WindowCapture OpenMonitor()
    {
        const uint nearest = 2;
        var handle = MonitorFromWindow(window, nearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(handle, ref info);
        monitorOrigin = (info.Monitor.Left, info.Monitor.Top);
        return new WindowCapture(CreateMonitorItem(handle), handle, device, Compose);
    }

    // DWM が表示していないウィンドウ（別の仮想デスクトップ、表示前のアプリなど）。
    private static bool Cloaked(IntPtr handle)
    {
        const int cloaked = 14;
        return DwmGetWindowAttribute(handle, cloaked, out int value, sizeof(int)) == 0 && value != 0;
    }

    // メインウィンドウの画面に、ほかのウィンドウを背面から順に重ねる。
    private void Compose()
    {
        lock (gate)
        {
            if (main.Frame is not { } frame) return;
            // 公開済みの画素は書き換えない。別のウィンドウを重ねるときだけ作業用に複製する。
            var canvas = order.Count == 0 ? frame.Pixels : (byte[])frame.Pixels.Clone();
            int w = frame.Width, h = frame.Height;
            var origin = order.Count == 0 ? default : Bounds(window);
            for (int i = order.Count - 1; i >= 0; i--)
            {
                var bounds = Bounds(order[i]);
                int left = bounds.Left - origin.Left, top = bounds.Top - origin.Top;
                if (others.TryGetValue(order[i], out var other) && other.Frame is { } f)
                    Blit(f, 0, 0, f.Width, f.Height, canvas, w, h, left, top);
                else if (cropped.Contains(order[i]) && monitor?.Frame is { } m)
                    Blit(m, bounds.Left - monitorOrigin.Left, bounds.Top - monitorOrigin.Top, bounds.Width, bounds.Height, canvas, w, h, left, top);
            }
            still = order.Count == 0 ? frame : new(canvas, w, h);
            latest = w >= width && h >= height && w - width <= 1 && h - height <= 1
                ? Crop(canvas, w, width, height) : Fit(canvas, w, h);
            Interlocked.Exchange(ref latestTicks, Stopwatch.GetTimestamp());
        }
    }

    // source の (x, y) からの width×height を、canvas の (left, top) に写す。はみ出した部分は写さない。
    private static void Blit(Picture source, int x, int y, int width, int height, byte[] canvas, int canvasWidth, int canvasHeight, int left, int top)
    {
        if (x < 0) { width += x; left -= x; x = 0; }
        if (y < 0) { height += y; top -= y; y = 0; }
        if (left < 0) { width += left; x -= left; left = 0; }
        if (top < 0) { height += top; y -= top; top = 0; }
        width = Math.Min(width, Math.Min(source.Width - x, canvasWidth - left));
        height = Math.Min(height, Math.Min(source.Height - y, canvasHeight - top));
        if (width <= 0) return;
        for (int row = 0; row < height; row++)
            Buffer.BlockCopy(source.Pixels, ((y + row) * source.Width + x) * 4, canvas, ((top + row) * canvasWidth + left) * 4, width * 4);
    }

    // 左上を起点に切り出す。大きさが同じなら、静止画と動画で同じ画素を使える。
    private static byte[] Crop(byte[] region, int w, int width, int height)
    {
        if (w == width && region.Length == width * height * 4) return region;
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) Buffer.BlockCopy(region, y * w * 4, pixels, y * width * 4, width * 4);
        return pixels;
    }

    // 録画開始時の大きさの枠に、縦横比を保って縮小して中央に置く。枠より小さければそのままの大きさで置く。余白は黒。
    private byte[] Fit(byte[] region, int w, int h)
    {
        double scale = Math.Min(1, Math.Min((double)width / w, (double)height / h));
        var scaled = new TransformedBitmap(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, region, w * 4), new ScaleTransform(scale, scale));
        int sw = Math.Min(scaled.PixelWidth, width), sh = Math.Min(scaled.PixelHeight, height);
        var buffer = new byte[sw * sh * 4];
        scaled.CopyPixels(new System.Windows.Int32Rect(0, 0, sw, sh), buffer, sw * 4, 0);
        var pixels = new byte[width * height * 4];
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        int left = (width - sw) / 2, top = (height - sh) / 2;
        for (int y = 0; y < sh; y++) Buffer.BlockCopy(buffer, y * sw * 4, pixels, ((top + y) * width + left) * 4, sw * 4);
        return pixels;
    }

    private void Write()
    {
        var clock = Stopwatch.StartNew();
        long written = 0, discovered = 0;
        var input = encoder.StandardInput.BaseStream;
        while (!stopping)
        {
            if (clock.ElapsedMilliseconds - discovered >= DiscoverMilliseconds)
            {
                Discover();
                discovered = clock.ElapsedMilliseconds;
            }
            long due = (long)(clock.Elapsed.TotalSeconds * Fps);
            for (; written < due; written++)
            {
                byte[]? pixels;
                lock (gate) pixels = latest;
                if (paused || pixels == null) continue;
                input.Write(pixels);
                Interlocked.Increment(ref frames);
            }
            Thread.Sleep(5);
        }
    }

    public void Stop()
    {
        if (stopped) return;
        stopped = true;
        stopping = true;
        writer.Join();
        lock (discovery)
        {
            main.Dispose();
            monitor?.Dispose();
            foreach (var c in others.Values) c.Dispose();
        }
        encoder.StandardInput.Close();
        encoder.WaitForExit();
        if (encoder.ExitCode != 0) throw new InvalidOperationException($"FFmpeg が終了コード {encoder.ExitCode} を返しました。");
    }

    public void Dispose()
    {
        Stop();
        encoder.Dispose();
        File.Delete(path);
    }

    // 動画の一部を切り出して、ブラウザーで再生できる WebM にする。
    public void SaveClip(double start, double end, string destination)
    {
        var source = path;
        var info = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-y", "-ss", F(start), "-to", F(end), "-i", source,
                     "-an", "-c:v", "libvpx-vp9", "-crf", "32", "-b:v", "0", "-deadline", "realtime", "-cpu-used", "8", destination })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException("動画を切り出せませんでした。");
        static string F(double value) => value.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow([In] IntPtr window, [In] ref Guid iid);
        IntPtr CreateForMonitor([In] IntPtr monitor, [In] ref Guid iid);
    }

    private static GraphicsCaptureItem CreateItem(IntPtr window)
    {
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");   // IGraphicsCaptureItem
        var pointer = interop.CreateForWindow(window, ref iid);
        try { return GraphicsCaptureItem.FromAbi(pointer); }
        finally { Marshal.Release(pointer); }
    }

    /// <summary>BGRA の画素。別のスレッドから読むため、参照ごと差し替える。</summary>
    private sealed record Picture(byte[] Pixels, int Width, int Height);

    /// <summary>1つのウィンドウ（またはモニター）の録画。最新のフレームを、ウィンドウの見えている範囲の大きさで持つ。</summary>
    private sealed class WindowCapture : IDisposable
    {
        private readonly IDirect3DDevice device;
        private readonly Direct3D11CaptureFramePool pool;
        private readonly GraphicsCaptureSession session;
        private readonly Action changed;
        private Windows.Graphics.SizeInt32 poolSize;

        public WindowCapture(GraphicsCaptureItem item, IntPtr handle, IDirect3DDevice device, Action changed)
        {
            Handle = handle;
            this.device = device;
            this.changed = changed;
            Size = poolSize = item.Size;
            pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, poolSize);
            pool.FrameArrived += OnFrame;
            session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = true;
            session.IsBorderRequired = false;
        }

        public IntPtr Handle { get; }
        public Windows.Graphics.SizeInt32 Size { get; }
        public Picture? Frame { get; private set; }

        /// <summary>最新のフレームが届いた時刻（Stopwatch.GetTimestamp）。</summary>
        public long Arrived { get; private set; }

        public void Start() => session.StartCapture();

        private void OnFrame(Direct3D11CaptureFramePool sender, object args)
        {
            using var frame = sender.TryGetNextFrame();
            if (frame == null) return;
            using var bitmap = SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Premultiplied).AsTask().GetAwaiter().GetResult();
            var source = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyToBuffer(source.AsBuffer());
            // ウィンドウの内容はフレームの左上にある。大きさが変わった直後のフレームは、内容とフレームの重なる範囲だけを使う。
            var content = frame.ContentSize;
            int w = Math.Min(content.Width, bitmap.PixelWidth), h = Math.Min(content.Height, bitmap.PixelHeight);
            Frame = new(Crop(source, bitmap.PixelWidth, w, h), w, h);
            Arrived = Stopwatch.GetTimestamp();
            changed();
            // 次のフレームからウィンドウの大きさで受け取る。
            if (content.Width != poolSize.Width || content.Height != poolSize.Height)
            {
                poolSize = content;
                sender.Recreate(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, poolSize);
            }
        }

        public void Dispose()
        {
            session.Dispose();
            pool.Dispose();
        }
    }

    // DWM が描く、影を除いたウィンドウの範囲。WGC のフレームと同じ範囲になる。
    private static (int Left, int Top, int Width, int Height) Bounds(IntPtr handle)
    {
        const int extendedFrameBounds = 9;
        DwmGetWindowAttribute(handle, extendedFrameBounds, out Rect r, Marshal.SizeOf<Rect>());
        return (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

    private static GraphicsCaptureItem CreateMonitorItem(IntPtr monitor)
    {
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");   // IGraphicsCaptureItem
        var pointer = interop.CreateForMonitor(monitor, ref iid);
        try { return GraphicsCaptureItem.FromAbi(pointer); }
        finally { Marshal.Release(pointer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels,
        uint count, uint sdkVersion, out IntPtr device, out int level, out IntPtr context);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    private static IDirect3DDevice CreateDevice()
    {
        const int hardware = 1;
        const uint bgraSupport = 0x20;
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, hardware, IntPtr.Zero, bgraSupport, IntPtr.Zero, 0, 7, out var device, out _, out var context));
        Marshal.Release(context);
        var dxgiGuid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, in dxgiGuid, out var dxgi));
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var inspectable));
        Marshal.Release(dxgi);
        Marshal.Release(device);
        try { return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable); }
        finally { Marshal.Release(inspectable); }
    }
}
