using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace FtcSwitcher;

internal enum CompanionLiveState
{
    Idle = 0,
    AiThinking = 1,
    TaskCompleted = 2,
    AwaitingApproval = 3,
    FailoverAlert = 4,
    QuotaCritical = 5
}

internal readonly record struct CompanionNotification(
    CompanionLiveState State,
    string Text,
    Color AccentColor,
    int DurationMs = 4200,
    bool BounceOrb = true,
    bool FlashHalo = false);

/// <summary>
/// Zero-overhead Living AI Companion state machine linking real Codex / Antigravity activity,
/// quota failover events, and optional character-authentic care reminders to the 3D desktop orb.
/// Strictly event/poll driven with zero background threads or idle CPU usage.
/// </summary>
internal sealed class CompanionStateEngine
{
    private DateTime _lastActivitySeenUtc = DateTime.MinValue;
    private bool _wasActiveRun;
    private string? _lastFailedSessionKey;
    private int _lastPendingApprovalCount;
    private DateTime _sessionStartLocal = DateTime.Now;
    private DateTime _lastCareLineLocal = DateTime.MinValue;
    private DateTime _lastLowQuotaAlertUtc = DateTime.MinValue;
    private CompanionLiveState _currentState = CompanionLiveState.Idle;

    public CompanionLiveState CurrentState => _currentState;

    /// <summary>
    /// Evaluates a trusted multi-session <see cref="CompanionAggregatedSnapshot"/> produced by
    /// <see cref="CompanionEventAggregator"/>. Never infers task completion from silence or disconnects.
    /// </summary>
    public CompanionNotification? EvaluateSnapshot(
        in CompanionAggregatedSnapshot snapshot,
        double? activeQuotaPct,
        bool statusBubblesEnabled,
        bool careLinesEnabled,
        string? portraitId,
        string? characterName,
        Color accent,
        DateTime? nowUtcOverride = null,
        DateTime? nowLocalOverride = null)
    {
        var nowUtc = nowUtcOverride ?? DateTime.UtcNow;
        var nowLocal = nowLocalOverride ?? DateTime.Now;

        if (snapshot.EffectiveStatus == CompanionTaskStatus.AwaitingApproval)
        {
            var prev = _currentState;
            var prevCount = _lastPendingApprovalCount;
            _currentState = CompanionLiveState.AwaitingApproval;
            _lastPendingApprovalCount = snapshot.PendingApprovalCount;
            _lastFailedSessionKey = null;

            if (statusBubblesEnabled && (prev != CompanionLiveState.AwaitingApproval || snapshot.PendingApprovalCount > prevCount))
            {
                var text = snapshot.PendingApprovalCount > 1
                    ? $"⚡ {snapshot.PendingApprovalCount} 项操作等你确认"
                    : "⚡ 等你确认操作";
                return new CompanionNotification(
                    CompanionLiveState.AwaitingApproval,
                    text,
                    Color.FromArgb(245, 158, 11),
                    DurationMs: 5200,
                    BounceOrb: true,
                    FlashHalo: true);
            }
            return null;
        }

        _lastPendingApprovalCount = 0;

        if (snapshot.EffectiveStatus == CompanionTaskStatus.Failed)
        {
            _currentState = CompanionLiveState.Idle;
            var failKey = $"{snapshot.PrimaryTool}:{snapshot.PrimarySessionId}";
            if (statusBubblesEnabled && !string.Equals(_lastFailedSessionKey, failKey, StringComparison.OrdinalIgnoreCase))
            {
                _lastFailedSessionKey = failKey;
                var summary = string.IsNullOrWhiteSpace(snapshot.PrimarySummary)
                    ? "⚠ AI 任务执行失败"
                    : $"⚠ 失败：{Truncate(snapshot.PrimarySummary!, 20)}";
                return new CompanionNotification(
                    CompanionLiveState.Idle,
                    summary,
                    Color.FromArgb(239, 68, 68),
                    DurationMs: 4800,
                    BounceOrb: true,
                    FlashHalo: true);
            }
            return null;
        }

        _lastFailedSessionKey = null;

        if (snapshot.EffectiveStatus == CompanionTaskStatus.Running)
        {
            _currentState = CompanionLiveState.AiThinking;
            return null;
        }

        if (snapshot.HasExplicitNewCompletion)
        {
            _currentState = CompanionLiveState.Idle;
            if (statusBubblesEnabled)
            {
                return new CompanionNotification(
                    CompanionLiveState.TaskCompleted,
                    "✓ AI 任务已完成",
                    Color.FromArgb(16, 185, 129),
                    DurationMs: 4600,
                    BounceOrb: true,
                    FlashHalo: true);
            }
            return null;
        }

        _currentState = CompanionLiveState.Idle;
        return EvaluateIdleReminders(activeQuotaPct, statusBubblesEnabled, careLinesEnabled, portraitId, characterName, accent, nowUtc, nowLocal);
    }

    /// <summary>
    /// Evaluates real Codex/Antigravity session activity without heavy file reads.
    /// Returns an optional CompanionNotification when a meaningful state transition occurs.
    /// </summary>
    public CompanionNotification? EvaluateTick(
        bool isCodexBusy,
        bool isAntigravityBusy,
        bool isAwaitingApproval,
        double? activeQuotaPct,
        bool statusBubblesEnabled,
        bool careLinesEnabled,
        string? portraitId,
        string? characterName,
        Color accent,
        DateTime? nowUtcOverride = null,
        DateTime? nowLocalOverride = null)
    {
        var nowUtc = nowUtcOverride ?? DateTime.UtcNow;
        var nowLocal = nowLocalOverride ?? DateTime.Now;
        bool anyBusy = isCodexBusy || isAntigravityBusy;

        if (isAwaitingApproval)
        {
            var prev = _currentState;
            _currentState = CompanionLiveState.AwaitingApproval;
            if (statusBubblesEnabled && prev != CompanionLiveState.AwaitingApproval)
            {
                return new CompanionNotification(
                    CompanionLiveState.AwaitingApproval,
                    "⚡ 等你确认操作",
                    Color.FromArgb(245, 158, 11),
                    DurationMs: 5200,
                    BounceOrb: true,
                    FlashHalo: true);
            }
            return null;
        }

        if (anyBusy)
        {
            _wasActiveRun = true;
            _lastActivitySeenUtc = nowUtc;
            _currentState = CompanionLiveState.AiThinking;
            return null;
        }

        // Silence after heuristic activity returns cleanly to Idle without fabricating TaskCompleted.
        if (_wasActiveRun && (nowUtc - _lastActivitySeenUtc).TotalSeconds >= 3.5)
        {
            _wasActiveRun = false;
            _currentState = CompanionLiveState.Idle;
            return null;
        }

        if (!_wasActiveRun)
            _currentState = CompanionLiveState.Idle;

        return EvaluateIdleReminders(activeQuotaPct, statusBubblesEnabled, careLinesEnabled, portraitId, characterName, accent, nowUtc, nowLocal);
    }

    private CompanionNotification? EvaluateIdleReminders(
        double? activeQuotaPct,
        bool statusBubblesEnabled,
        bool careLinesEnabled,
        string? portraitId,
        string? characterName,
        Color accent,
        DateTime nowUtc,
        DateTime nowLocal)
    {
        // Low quota gentle halo alert (at most once per 20 minutes)
        if (statusBubblesEnabled && activeQuotaPct.HasValue && activeQuotaPct.Value > 0 && activeQuotaPct.Value <= 10.0
            && (nowUtc - _lastLowQuotaAlertUtc).TotalMinutes >= 20)
        {
            _lastLowQuotaAlertUtc = nowUtc;
            _currentState = CompanionLiveState.QuotaCritical;
            return new CompanionNotification(
                CompanionLiveState.QuotaCritical,
                $"⚠ 额度仅剩 {activeQuotaPct.Value:0}%",
                Color.FromArgb(239, 68, 68),
                DurationMs: 4400,
                BounceOrb: true,
                FlashHalo: true);
        }

        // Optional character-authentic care reminder (long sitting >= 55 min OR late night >= 23:00, at most once per 65 min)
        if (careLinesEnabled && (nowLocal - _lastCareLineLocal).TotalMinutes >= 65)
        {
            bool lateNight = nowLocal.Hour >= 23 || nowLocal.Hour < 4;
            bool longSession = (nowLocal - _sessionStartLocal).TotalMinutes >= 55;
            if (lateNight || longSession)
            {
                _lastCareLineLocal = nowLocal;
                var line = PickCharacterCareLine(portraitId, characterName, lateNight);
                return new CompanionNotification(
                    CompanionLiveState.Idle,
                    line,
                    accent,
                    DurationMs: 5200,
                    BounceOrb: true,
                    FlashHalo: false);
            }
        }

        return null;
    }

    public static CompanionNotification CreateFailoverNotification(string targetLabel, bool switched) =>
        new(
            CompanionLiveState.FailoverAlert,
            switched ? $"⚡ 自动续命 → {Truncate(targetLabel, 18)}" : "⚠ 额度已耗尽",
            switched ? Color.FromArgb(16, 185, 129) : Color.FromArgb(239, 68, 68),
            DurationMs: 4800,
            BounceOrb: true,
            FlashHalo: true);

    public static string PickCharacterCareLine(string? portraitId, string? characterName, bool lateNight)
    {
        var key = (portraitId ?? string.Empty).Replace(AnimePortraitLibrary.BuiltinPrefix, "", StringComparison.OrdinalIgnoreCase).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(key) && !string.IsNullOrWhiteSpace(characterName))
            key = characterName.Trim().ToLowerInvariant();

        return key switch
        {
            "gojo" or "五条悟" => lateNight ? "无下限护体，也别熬太晚哦。" : "最强也要歇会儿，喝口水吧。",
            "frieren" or "芙莉莲" => lateNight ? "深夜了，人类需要好好睡觉。" : "坐久了记得起身活动一下。",
            "luffy" or "蒙奇·d·路飞" => lateNight ? "喂！太晚啦，睡醒再继续冒险！" : "写累了吧，吃点东西歇一会儿！",
            "zoro" or "罗罗诺亚·索隆" => lateNight ? "连剑士也要睡觉，快去休息。" : "别一直坐着，起来活动下筋骨。",
            "tanjiro" or "灶门炭治郎" => lateNight ? "辛苦了！今晚早点休息吧。" : "调整一下呼吸，远眺歇歇眼吧。",
            "nezuko" or "灶门祢豆子" => lateNight ? "唔唔～该休息啦，晚安！" : "唔～站起来伸个懒腰吧！",
            "levi" or "利威尔兵长" => lateNight ? "切，熬夜只会拉低效率，去睡。" : "坐太久不活动可不行，歇两分钟。",
            "anya" or "阿尼亚" => lateNight ? "阿尼亚读到你困啦，快去睡觉！" : "哇酷哇酷！歇五分钟吃颗花生吧～",
            "sukuna" or "两面宿傩" => lateNight ? "夜深了，别让代码消耗你太久。" : "起身舒展一下，别松懈。",
            "nezha" or "nezha2" or "哪吒" => lateNight ? "我命由我不由天，但熬夜伤身！" : "歇口气再战，眼睛也得放松！",
            "naruto" or "漩涡鸣人" => lateNight ? "明天再冲吧，早点睡的说！" : "稍微休息下，喝杯水继续冲！",
            "miku" or "初音未来" => lateNight ? "深夜听首轻音乐，准备休息吧♪" : "起身伸个懒腰，换换心情吧♪",
            "zerotwo" or "02" => lateNight ? "Darling，太晚啦，去休息吧。" : "Darling，看屏幕好久了，歇会儿～",
            _ => lateNight ? "夜深了，注意护眼早点休息哦" : "专注很久了，起来喝口水歇会儿吧"
        };
    }

    /// <summary>
    /// Fast, low-IO probe checking if Antigravity brain transcripts were written in the last few seconds.
    /// </summary>
    public static bool ProbeAntigravityRecentActivity(TimeSpan activeWindow, string? brainRootOverride = null)
    {
        try
        {
            var root = !string.IsNullOrWhiteSpace(brainRootOverride)
                ? brainRootOverride
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity", "brain");
            if (!Directory.Exists(root)) return false;

            var cutoff = DateTime.UtcNow - activeWindow;
            int checkedDirs = 0;
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                if (++checkedDirs > 18) break;
                var di = new DirectoryInfo(dir);
                if (di.LastWriteTimeUtc >= cutoff)
                {
                    var log = Path.Combine(dir, ".system_generated", "logs", "transcript.jsonl");
                    if (File.Exists(log) && File.GetLastWriteTimeUtc(log) >= cutoff) return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..Math.Max(1, max - 1)] + "…";
}

/// <summary>
/// Ephemeral, ultra-minimal translucent glass status bubble that pops smoothly above the 3D orb
/// and immediately disposes its offscreen bitmap on hide (0 KB idle RAM, 0% idle CPU).
/// </summary>
internal sealed class CompanionBubbleForm : Form
{
    private const int WsExToolWindow = 0x00000080, WsExNoActivate = 0x08000000, WsExLayered = 0x00080000;
    private const int WmMouseActivate = 0x0021, MaNoActivate = 3, WmEraseBkgnd = 0x0014;
    private const byte AcSrcOver = 0x00, AcSrcAlpha = 0x01;
    private const int UlwAlpha = 0x02;

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeSize { public int Cx, Cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref NativeSize psize, IntPtr hdcSrc, ref NativePoint pprSrc, int crKey, ref BlendFunction pblend, int dwFlags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);

    private string _text = string.Empty;
    private Color _accent = Color.FromArgb(56, 189, 248);
    private bool _isDark = true;
    private float _alphaT;
    private bool _fadingOut;
    private int _baseAnchorY;
    private long _expireTick;
    private Bitmap? _buffer;

    public event EventHandler? BubbleClicked;

    public CompanionBubbleForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Cursor = Cursors.Hand;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExToolWindow | WsExNoActivate | WsExLayered;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseActivate) { m.Result = (IntPtr)MaNoActivate; return; }
        if (m.Msg == WmEraseBkgnd) { m.Result = (IntPtr)1; return; }
        base.WndProc(ref m);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) BubbleClicked?.Invoke(this, EventArgs.Empty);
        DismissImmediately();
    }

    public void ShowBubble(Rectangle orbBounds, string text, Color accent, bool isDark, int durationMs = 4500)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(text)) return;
        _text = text.Trim();
        _accent = accent;
        _isDark = isDark;
        _fadingOut = false;
        _alphaT = 0.05f;
        _expireTick = Environment.TickCount64 + Math.Clamp(durationMs, 1800, 9000);

        var dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        int S(double dip) => (int)Math.Round(dip * dpi / 96.0);
        var font = UiPaintCache.PixelFont(12.0, true, dpi);
        var measured = TextRenderer.MeasureText(_text, font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        int w = Math.Clamp(measured.Width + S(32), S(86), S(260));
        int h = S(30);
        Size = new Size(w, h);

        var scr = Screen.FromRectangle(orbBounds).WorkingArea;
        int x = Math.Clamp(orbBounds.Left + (orbBounds.Width - w) / 2, scr.Left + 6, Math.Max(scr.Left + 6, scr.Right - w - 6));
        int y = orbBounds.Top - h - S(6);
        if (y < scr.Top + 6) y = Math.Min(scr.Bottom - h - 6, orbBounds.Bottom + S(6));
        _baseAnchorY = y;
        Location = new Point(x, y + S(6));

        if (!Visible) Show();
        RenderFrame();
        UiMotionClock.Request(this, StepAnim);
    }

    public void DismissImmediately()
    {
        UiMotionClock.Cancel(this);
        if (Visible) Hide();
        ReleaseBuffer();
    }

    private bool StepAnim(float dt)
    {
        if (IsDisposed || !IsHandleCreated) return false;
        if (!_fadingOut && Environment.TickCount64 >= _expireTick)
            _fadingOut = true;

        bool moving = UiMotion.Damp(ref _alphaT, _fadingOut ? 0f : 1f, _fadingOut ? 11f : 18f, dt, 0.01f);
        if (_fadingOut && _alphaT <= 0.02f)
        {
            Hide();
            ReleaseBuffer();
            return false;
        }

        var dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        int lift = (int)MathF.Round((1f - UiMotion.EaseOutCubic(_alphaT)) * (float)(6.0 * dpi / 96.0));
        if (Top != _baseAnchorY + lift)
            CodexDesktopController.MoveTopMostNoActivate(Handle, Left, _baseAnchorY + lift);

        RenderFrame();
        return moving || !_fadingOut;
    }

    internal void PaintBubbleCanvas(Graphics g, int w, int h, double dpi)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        int S(double dip) => (int)Math.Round(dip * dpi / 96.0);

        var bg = _isDark ? Color.FromArgb(228, 18, 24, 38) : Color.FromArgb(240, 255, 255, 255);
        var bd = Color.FromArgb(_isDark ? 170 : 195, _accent);
        var fg = _isDark ? Color.White : Color.FromArgb(20, 29, 48);

        var rect = new Rectangle(1, 1, Math.Max(4, w - 3), Math.Max(4, h - 4));
        UiPaintCache.DrawRounded(g, new Rectangle(rect.X, rect.Y + 2, rect.Width, rect.Height), Color.FromArgb(42, 8, 12, 26), Color.Transparent, rect.Height / 2);
        UiPaintCache.DrawRounded(g, rect, bg, bd, rect.Height / 2, 1.3f);

        int dot = S(7);
        int dotX = S(10), dotY = rect.Top + (rect.Height - dot) / 2;
        g.FillEllipse(UiPaintCache.Brush(Color.FromArgb(72, _accent)), dotX - 2, dotY - 2, dot + 4, dot + 4);
        g.FillEllipse(UiPaintCache.Brush(_accent), dotX, dotY, dot, dot);

        var textR = new RectangleF(dotX + dot + S(7), rect.Top, rect.Width - (dotX + dot + S(15)), rect.Height);
        UiTypography.DrawLayeredAlphaText(g, _text, UiPaintCache.PixelFont(12.0, true, dpi), textR, fg, addContrastShadow: _isDark);
    }

    private void RenderFrame()
    {
        if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
        if (_buffer is null || _buffer.Width != Width || _buffer.Height != Height)
        {
            _buffer?.Dispose();
            _buffer = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
        }

        using (var g = Graphics.FromImage(_buffer))
        {
            g.Clear(Color.Transparent);
            PaintBubbleCanvas(g, Width, Height, DeviceDpi > 0 ? DeviceDpi : 96);
        }

        var screenDc = GetDC(IntPtr.Zero);
        var memDc = CreateCompatibleDC(screenDc);
        var hBmp = IntPtr.Zero;
        var oldObj = IntPtr.Zero;
        try
        {
            hBmp = _buffer.GetHbitmap(Color.FromArgb(0));
            oldObj = SelectObject(memDc, hBmp);
            var sz = new NativeSize { Cx = Width, Cy = Height };
            var srcPt = new NativePoint { X = 0, Y = 0 };
            var blend = new BlendFunction
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = (byte)Math.Clamp((int)MathF.Round(_alphaT * 255f), 0, 255),
                AlphaFormat = AcSrcAlpha
            };
            UpdateLayeredWindow(Handle, screenDc, IntPtr.Zero, ref sz, memDc, ref srcPt, 0, ref blend, UlwAlpha);
        }
        finally
        {
            if (oldObj != IntPtr.Zero) SelectObject(memDc, oldObj);
            if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void ReleaseBuffer()
    {
        _buffer?.Dispose();
        _buffer = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            UiMotionClock.Cancel(this);
            ReleaseBuffer();
        }
        base.Dispose(disposing);
    }
}
