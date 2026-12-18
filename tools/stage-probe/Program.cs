using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace StageProbe;

internal static class Program
{
    private const uint ATTACH_PARENT_PROCESS = 0xFFFFFFFF;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(uint dwProcessId);

    [STAThread]
    private static int Main(string[] args)
    {
        if (!Console.IsOutputRedirected)
            AttachConsole(ATTACH_PARENT_PROCESS);

        ApplicationConfiguration.Initialize();

        var options = ProbeOptions.Parse(args);
        if (!File.Exists(options.VrmPath))
        {
            var errJson = JsonSerializer.Serialize(new
            {
                renderer = "",
                vendor = "",
                isSwiftShader = false,
                firstFrameMs = 0.0,
                avgFps = 0.0,
                totalPrivateWsMb = 0.0,
                processCount = 0,
                exitCode = 2,
                error = $"VRM not found: {options.VrmPath}"
            });
            Console.WriteLine(errJson);
            return 2;
        }

        using var form = new ProbeHostForm(options);
        Application.Run(form);

        var result = form.Result;
        int remainingWebView = form.WaitAndVerifyWebViewExit();
        var payload = new
        {
            renderer = result.Renderer,
            vendor = result.Vendor,
            isSwiftShader = result.IsSwiftShader,
            firstFrameMs = Math.Round(result.FirstFrameMs, 2),
            avgFps = Math.Round(result.AvgFps, 2),
            totalPrivateWsMb = Math.Round(result.TotalPrivateWsMb, 2),
            processCount = result.ProcessCount,
            vrmLoaded = result.VrmLoaded,
            vrmError = result.VrmError,
            effekseerLoaded = result.EffekseerLoaded,
            remainingWebViewProcesses = remainingWebView,
            exitCode = result.ExitCode
        };

        string line = JsonSerializer.Serialize(payload);
        Console.WriteLine(line);
        Console.Out.Flush();

        if (!string.IsNullOrWhiteSpace(options.OutJsonPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(options.OutJsonPath))!);
            File.WriteAllText(options.OutJsonPath, line + Environment.NewLine);
        }

        return result.ExitCode;
    }
}

internal sealed record ProbeOptions(
    string VrmPath,
    string Background,
    int Seconds,
    int Width,
    int Height,
    string? ScreenshotPath,
    string? ScreenshotWhitePath,
    string? ScreenshotBlackPath,
    string? OutJsonPath)
{
    public static ProbeOptions Parse(string[] args)
    {
        string vrm = Path.Combine("assets", "models", "Sendagaya_Shibu.vrm");
        string bg = "transparent";
        int seconds = 15;
        int width = 460;
        int height = 620;
        string? screenshot = null;
        string? screenshotWhite = null;
        string? screenshotBlack = null;
        string? outJson = null;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string? next = i + 1 < args.Length ? args[i + 1] : null;
            switch (a)
            {
                case "--vrm" when next is not null:
                    vrm = next; i++; break;
                case "--bg" when next is not null:
                    bg = next.ToLowerInvariant(); i++; break;
                case "--seconds" when next is not null && int.TryParse(next, out int s):
                    seconds = Math.Clamp(s, 1, 300); i++; break;
                case "--width" when next is not null && int.TryParse(next, out int w):
                    width = Math.Clamp(w, 200, 1920); i++; break;
                case "--height" when next is not null && int.TryParse(next, out int h):
                    height = Math.Clamp(h, 200, 1440); i++; break;
                case "--screenshot" when next is not null:
                    screenshot = next; i++; break;
                case "--screenshot-white" when next is not null:
                    screenshotWhite = next; i++; break;
                case "--screenshot-black" when next is not null:
                    screenshotBlack = next; i++; break;
                case "--out-json" when next is not null:
                    outJson = next; i++; break;
            }
        }

        return new ProbeOptions(
            Path.GetFullPath(vrm),
            bg,
            seconds,
            width,
            height,
            screenshot,
            screenshotWhite,
            screenshotBlack,
            outJson);
    }
}

internal sealed class ProbeResult
{
    public string Renderer { get; set; } = "";
    public string Vendor { get; set; } = "";
    public bool IsSwiftShader { get; set; }
    public double FirstFrameMs { get; set; }
    public double AvgFps { get; set; }
    public double TotalPrivateWsMb { get; set; }
    public int ProcessCount { get; set; }
    public bool VrmLoaded { get; set; }
    public string VrmError { get; set; } = "";
    public bool EffekseerLoaded { get; set; }
    public int ExitCode { get; set; } = 1;
}

internal sealed class ProbeHostForm : Form
{
    private readonly ProbeOptions _options;
    private readonly WebView2 _webView;
    private readonly Stopwatch _startupSw = Stopwatch.StartNew();
    private readonly string _userDataFolder;
    private string? _stagedVrmPath;
    private Form? _backdropForm;
    private uint _browserPid;
    private int _capturedFrames;
    private double _lastAvgFps;
    private bool _readyReceived;
    private readonly System.Windows.Forms.Timer _runTimer;

    public ProbeResult Result { get; } = new();

    public ProbeHostForm(ProbeOptions options)
    {
        _options = options;
        _userDataFolder = Path.Combine(Path.GetTempPath(), "ftc-stage-probe-udf");

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = new Rectangle(180, 140, options.Width, options.Height);
        TopMost = true;
        ShowInTaskbar = false;
        // Keep Opacity = 0 until JS sends first-frame 'ready' to prevent startup white flash (P-08 #2)
        Opacity = 0.0;
        BackColor = Color.Black;

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.Transparent, // 00FFFFFF
        };
        Controls.Add(_webView);

        _runTimer = new System.Windows.Forms.Timer { Interval = _options.Seconds * 1000 };
        _runTimer.Tick += async (_, _) =>
        {
            _runTimer.Stop();
            await CaptureAndFinalizeAsync();
        };

        Load += async (_, _) => await InitProbeAsync();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Extend DWM glass into full client area so WebView2's transparent DirectComposition swapchain composites with per-pixel alpha
        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(Handle, ref margins);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Fill with 0-alpha black so DWM treats client pixels outside WebView2 alpha as transparent
        e.Graphics.Clear(Color.FromArgb(0, 0, 0, 0));
    }

    private async Task InitProbeAsync()
    {
        try
        {
            if (_options.Background is "white" or "black")
            {
                EnsureBackdrop(_options.Background == "white" ? Color.White : Color.Black);
            }

            Directory.CreateDirectory(_userDataFolder);
            var env = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: _userDataFolder);

            await _webView.EnsureCoreWebView2Async(env);
            var core = _webView.CoreWebView2;
            _browserPid = core.BrowserProcessId;

            string distDir = LocateWebDistDir();
            // Stage only the explicit --vrm file into virtual host root so strict single-origin CSP
            // (https://probe.local) serves it read-only without exposing arbitrary host directories.
            _stagedVrmPath = Path.Combine(distDir, "model.vrm");
            File.Copy(_options.VrmPath, _stagedVrmPath, overwrite: true);

            core.SetVirtualHostNameToFolderMapping(
                "probe.local",
                distDir,
                CoreWebView2HostResourceAccessKind.DenyCors);

            // Lock down external navigation per P-08 #7
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith("https://probe.local/", StringComparison.OrdinalIgnoreCase))
                    e.Cancel = true;
            };

            core.WebMessageReceived += (_, e) => HandleWebMessage(e.WebMessageAsJson);

            // Page always renders transparent canvas when we test true DWM compositing over backdrop
            string pageBg = _options.Background == "transparent" ? "transparent" : "transparent";
            core.Navigate($"https://probe.local/index.html?bg={pageBg}");

            // Safety timeout if ready never fires
            _ = Task.Delay(TimeSpan.FromSeconds(_options.Seconds + 15)).ContinueWith(_ =>
            {
                if (!IsDisposed && IsHandleCreated && !_readyReceived)
                {
                    BeginInvoke(() =>
                    {
                        Result.ExitCode = 3;
                        Close();
                    });
                }
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"StageProbe init failed: {ex}");
            Result.ExitCode = 4;
            Close();
        }
    }

    private void EnsureBackdrop(Color color)
    {
        if (_backdropForm is null || _backdropForm.IsDisposed)
        {
            _backdropForm = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(Bounds.X - 20, Bounds.Y - 20, Bounds.Width + 40, Bounds.Height + 40),
                BackColor = color,
                ShowInTaskbar = false,
                TopMost = true,
            };
            _backdropForm.Show();
            BringToFront();
            TopMost = true;
        }
        else
        {
            _backdropForm.BackColor = color;
            _backdropForm.Refresh();
            BringToFront();
            TopMost = true;
        }
    }

    private void HideBackdrop()
    {
        if (_backdropForm is not null && !_backdropForm.IsDisposed)
        {
            _backdropForm.Close();
            _backdropForm.Dispose();
            _backdropForm = null;
        }
    }

    private void HandleWebMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string type = root.TryGetProperty("type", out var tp) ? tp.GetString() ?? "" : "";
            if (type == "ready" && !_readyReceived)
            {
                _readyReceived = true;
                Result.FirstFrameMs = _startupSw.Elapsed.TotalMilliseconds;
                Result.Renderer = root.TryGetProperty("renderer", out var r) ? r.GetString() ?? "" : "";
                Result.Vendor = root.TryGetProperty("vendor", out var v) ? v.GetString() ?? "" : "";
                Result.IsSwiftShader = root.TryGetProperty("isSwiftShader", out var sw) && sw.GetBoolean();
                Result.VrmLoaded = root.TryGetProperty("vrmLoaded", out var vl) && vl.GetBoolean();
                Result.VrmError = root.TryGetProperty("vrmError", out var ve) ? ve.GetString() ?? "" : "";
                Result.EffekseerLoaded = root.TryGetProperty("effekseerLoaded", out var el) && el.GetBoolean();
                Opacity = 1.0;
                BringToFront();
                _runTimer.Start();
            }
            else if (type == "stats")
            {
                _capturedFrames = root.TryGetProperty("frames", out var f) ? f.GetInt32() : _capturedFrames;
                _lastAvgFps = root.TryGetProperty("avgFps", out var fps) ? fps.GetDouble() : _lastAvgFps;
                if (root.TryGetProperty("effekseerLoaded", out var el) && el.GetBoolean())
                    Result.EffekseerLoaded = true;
            }
        }
        catch
        {
            // Ignore malformed messages
        }
    }

    private async Task CaptureAndFinalizeAsync()
    {
        try
        {
            // Sample process tree private working set BEFORE closing WebView2
            var (totalMb, procCount) = SampleProcessGroupPrivateWsMb(_browserPid);
            Result.TotalPrivateWsMb = totalMb;
            Result.ProcessCount = procCount;
            Result.AvgFps = _lastAvgFps;

            if (!string.IsNullOrWhiteSpace(_options.ScreenshotPath))
            {
                CaptureRegion(_options.ScreenshotPath);
            }

            if (!string.IsNullOrWhiteSpace(_options.ScreenshotWhitePath))
            {
                EnsureBackdrop(Color.White);
                await Task.Delay(350);
                CaptureRegion(_options.ScreenshotWhitePath);
            }

            if (!string.IsNullOrWhiteSpace(_options.ScreenshotBlackPath))
            {
                EnsureBackdrop(Color.Black);
                await Task.Delay(350);
                CaptureRegion(_options.ScreenshotBlackPath);
            }

            HideBackdrop();
            Result.ExitCode = 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Capture/finalize error: {ex}");
            Result.ExitCode = 5;
        }
        finally
        {
            _webView.Dispose();
            if (!string.IsNullOrWhiteSpace(_stagedVrmPath) && File.Exists(_stagedVrmPath))
            {
                try { File.Delete(_stagedVrmPath); } catch { }
            }
            Close();
        }
    }

    private void CaptureRegion(string path)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var rect = Bounds;
        using var bmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(rect.Left, rect.Top, 0, 0, rect.Size, CopyPixelOperation.SourceCopy);
        }
        bmp.Save(full, ImageFormat.Png);
    }

    public int WaitAndVerifyWebViewExit()
    {
        if (_browserPid == 0)
            return 0;

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 4000)
        {
            var pids = FindProcessTreePids(_browserPid);
            if (pids.Count == 0)
                return 0;
            Thread.Sleep(100);
        }

        // Force-clean any stragglers belonging strictly to this probe's browser process tree
        foreach (int pid in FindProcessTreePids(_browserPid))
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (!p.HasExited)
                    p.Kill(entireProcessTree: true);
            }
            catch { }
        }
        Thread.Sleep(200);
        return FindProcessTreePids(_browserPid).Count;
    }

    private static string LocateWebDistDir()
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "web", "dist"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "web", "dist")),
            Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "tools", "stage-probe", "web", "dist")),
            Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "web", "dist")),
        ];
        foreach (string c in candidates)
        {
            if (File.Exists(Path.Combine(c, "index.html")))
                return c;
        }
        throw new DirectoryNotFoundException("Could not locate tools/stage-probe/web/dist/index.html. Run npm run build first.");
    }

    private static (double totalMb, int count) SampleProcessGroupPrivateWsMb(uint browserPid)
    {
        var pids = new HashSet<int> { Environment.ProcessId };
        if (browserPid != 0)
        {
            foreach (int p in FindProcessTreePids(browserPid))
                pids.Add(p);
        }

        long totalBytes = 0;
        int aliveCount = 0;
        foreach (int pid in pids)
        {
            if (TryGetPrivateWorkingSetBytes(pid, out long bytes))
            {
                totalBytes += bytes;
                aliveCount++;
            }
        }
        return (totalBytes / (1024.0 * 1024.0), aliveCount);
    }

    private static List<int> FindProcessTreePids(uint rootPid)
    {
        var result = new List<int>();
        if (rootPid == 0) return result;

        var parentMap = new Dictionary<int, int>();
        var alive = new HashSet<int>();

        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1))
            return result;

        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32First(snap, ref entry))
            {
                do
                {
                    int pid = (int)entry.th32ProcessID;
                    int ppid = (int)entry.th32ParentProcessID;
                    alive.Add(pid);
                    parentMap[pid] = ppid;
                }
                while (Process32Next(snap, ref entry));
            }
        }
        finally
        {
            CloseHandle(snap);
        }

        if (!alive.Contains((int)rootPid))
            return result;

        var queue = new Queue<int>();
        var visited = new HashSet<int> { (int)rootPid };
        queue.Enqueue((int)rootPid);

        while (queue.Count > 0)
        {
            int cur = queue.Dequeue();
            result.Add(cur);
            foreach (var kv in parentMap)
            {
                if (kv.Value == cur && visited.Add(kv.Key))
                    queue.Enqueue(kv.Key);
            }
        }
        return result;
    }

    private static bool TryGetPrivateWorkingSetBytes(int pid, out long bytes)
    {
        bytes = 0;
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_VM_READ, false, pid);
        if (hProc == IntPtr.Zero)
            hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero)
            return false;

        try
        {
            var ex2 = new PROCESS_MEMORY_COUNTERS_EX2 { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX2>() };
            if (K32GetProcessMemoryInfo(hProc, out ex2, ex2.cb))
            {
                bytes = (long)(ex2.PrivateWorkingSetSize > 0 ? ex2.PrivateWorkingSetSize : ex2.WorkingSetSize);
                return true;
            }
            var ex1 = new PROCESS_MEMORY_COUNTERS_EX { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX>() };
            if (K32GetProcessMemoryInfo(hProc, out ex1, ex1.cb))
            {
                bytes = (long)ex1.WorkingSetSize;
                return true;
            }
            return false;
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint PROCESS_VM_READ = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool K32GetProcessMemoryInfo(IntPtr hProcess, out PROCESS_MEMORY_COUNTERS_EX2 ppsmemCounters, uint cb);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool K32GetProcessMemoryInfo(IntPtr hProcess, out PROCESS_MEMORY_COUNTERS_EX ppsmemCounters, uint cb);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_MEMORY_COUNTERS_EX
    {
        public uint cb;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
        public UIntPtr PrivateUsage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_MEMORY_COUNTERS_EX2
    {
        public uint cb;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
        public UIntPtr PrivateUsage;
        public UIntPtr PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }
}
