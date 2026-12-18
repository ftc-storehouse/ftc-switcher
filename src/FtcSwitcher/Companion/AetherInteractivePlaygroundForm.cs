using System.Diagnostics;
using System.Drawing;
using System.IO;
using FtcSwitcher.Forge;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Companion;

/// <summary>
/// Standalone isolated interactive playground for Project AETHER (launched via <c>--aether-playground</c>).
/// Completely bypasses the production single-instance mutex and live user AppData/credentials,
/// hosting a live de-elevated <see cref="WebView2StageBackend"/> (Group C transparent 3D VRM stage)
/// alongside one-click launchers for <see cref="AetherControlCenterForm"/> and <see cref="ForgeWorkshopForm"/>.
/// Closing the form strictly tears down the entire <c>msedgewebview2.exe</c> tree and removes temp sandbox data.
/// </summary>
internal sealed class AetherInteractivePlaygroundForm : ModernFormBase
{
    private readonly string _sandboxRoot;
    private readonly string _stageUserDataDir;
    private readonly string _creatorAssetsDir;
    private readonly string? _modelsDir;
    private readonly string[] _availableVrms;

    private readonly AetherCompanionRuntime _runtime;
    private WebView2StageBackend? _stageBackend;
    private AetherControlCenterForm? _controlCenterForm;
    private ForgeWorkshopForm? _forgeForm;

    private readonly ComboBox _vrmCombo = new();
    private readonly CheckBox _chkNpr = new();
    private readonly CheckBox _chkStepped12 = new();
    private readonly CheckBox _chkReducedFlash = new();
    private readonly CheckBox _chkMuted = new();
    private readonly Label _stageStateLbl = new();
    private readonly Label _telemetryLbl = new();
    private readonly Label _logLbl = new();

    private readonly ModernRoundedButton _btnDawnR;
    private readonly ModernRoundedButton _btnComboQ;
    private readonly ModernRoundedButton _btnCancel;
    private readonly ModernRoundedButton _btnMeetingS3;
    private readonly ModernRoundedButton _btnOpenControlCenter;
    private readonly ModernRoundedButton _btnOpenForge;
    private readonly ModernRoundedButton _btnMoveCorner;

    private readonly System.Windows.Forms.Timer _telemetryTimer;
    private int _cmdSeq;
    private int _cornerIndex;
    private bool _stageBusy;
    private bool _meetingHidden;
    private bool _cleanedUp;

    public AetherInteractivePlaygroundForm(SwitcherPalette? palette = null)
        : base(palette ?? SwitcherPalette.Current())
    {
        CornerStyle = UiCornerStyle.CuteRound;
        FallbackCornerRadius = UiStyleMetrics.CardRadius(CornerStyle);
        ShowInTaskbar = true;
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "ftc-aether-playground-" + Guid.NewGuid().ToString("N")[..8]);
        _stageUserDataDir = Path.Combine(_sandboxRoot, "wv2-udf");
        _creatorAssetsDir = Path.Combine(_sandboxRoot, "CreatorAssets");
        Directory.CreateDirectory(_stageUserDataDir);
        Directory.CreateDirectory(_creatorAssetsDir);

        _modelsDir = TryLocateModelsDirectory();
        _availableVrms = DiscoverBuiltInVrms(_modelsDir);

        _runtime = new AetherCompanionRuntime(new AetherCompanionRuntimeOptions(
            InitialMode: CompanionMode.PureTool,
            MemoryStorageDirectory: Path.Combine(_sandboxRoot, "memory"),
            BiTemporalGraphFilePath: Path.Combine(_sandboxRoot, "memory", "bitemporal.json"),
            OnHideAllTopMostWindows: () =>
            {
                if (!IsDisposed && IsHandleCreated)
                    BeginInvoke(new Action(() => _ = SuspendStageToS3Async("控制中心触发会议/反作弊隐身")));
            }));

        Text = "Project AETHER · 实机交互体验台（隔离沙箱）";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(S(620), S(520));
        BackColor = Palette.Surface;

        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        Location = new Point(
            Math.Max(wa.Left + 32, wa.Left + (wa.Width - Width) / 2 - S(180)),
            Math.Max(wa.Top + 32, wa.Top + (wa.Height - Height) / 2));

        _btnDawnR = MakeFlatButton("⚔️ 播放 R · 一羽破晓 (5.20s)", primary: true, accentOverride: Palette.AccentAntigravity);
        _btnComboQ = MakeFlatButton("⚡ 触发 Q · 三连击（可连点）", primary: true, accentOverride: Palette.AccentGateway);
        _btnCancel = MakeFlatButton("⏹ 立即取消演出");
        _btnMeetingS3 = MakeFlatButton("🤫 一键会议隐身 (S3 整树释放)", primary: true, accentOverride: Palette.WarningDot);
        _btnOpenControlCenter = MakeFlatButton("✨ 打开 Project AETHER 控制中心", primary: true, accentOverride: Palette.AccentAntigravity);
        _btnOpenForge = MakeFlatButton("🎬 打开创作工坊 (Forge)", primary: true, accentOverride: Palette.AccentGateway);
        _btnMoveCorner = MakeFlatButton("📐 切换舞台位置（右/左下）");

        BuildUi();
        HookEvents();

        _telemetryTimer = new System.Windows.Forms.Timer { Interval = 750 };
        _telemetryTimer.Tick += (_, _) => _ = RefreshTelemetryAsync();
        _telemetryTimer.Start();

        Shown += (_, _) => _ = StartOrRestartStageAsync();
    }

    private void BuildUi()
    {
        int pad = S(18);
        int w = ClientSize.Width - pad * 2;
        int y = pad;

        var titleLbl = new Label
        {
            Text = "✨ Project AETHER · 实机交互体验台",
            Font = UiPaintCache.PixelFont(17, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            AutoSize = false,
            Bounds = new Rectangle(pad, y, w, S(30))
        };
        Controls.Add(titleLbl);
        y += S(30);

        var subLbl = new Label
        {
            Text = "完全隔离运行（不触碰正在运行的正式版托盘与账号凭据）· 关闭本窗口自动整树回收 0 残留",
            Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi),
            ForeColor = Palette.TextSecondary,
            AutoSize = false,
            Bounds = new Rectangle(pad, y, w, S(22))
        };
        Controls.Add(subLbl);
        y += S(30);

        // Card 1: Live WebView2 Transparent 3D Stage
        var card1 = MakeCard(pad, y, w, S(218));
        Controls.Add(card1);
        int cy = S(12);
        int cw = card1.Width - S(24);
        int cx = S(12);

        card1.Controls.Add(new Label
        {
            Text = "1. C 组正式透明 3D 舞台（WebView2 DirectComposition + Three.js + VRM 1.0）",
            Font = UiPaintCache.PixelFont(12, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            Bounds = new Rectangle(cx, cy, cw, S(22))
        });
        cy += S(28);

        card1.Controls.Add(new Label
        {
            Text = "当前角色 VRM：",
            Font = UiPaintCache.PixelFont(11, false, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            Bounds = new Rectangle(cx, cy + S(4), S(108), S(22))
        });
        _vrmCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _vrmCombo.Font = UiPaintCache.PixelFont(11, false, DeviceDpi);
        _vrmCombo.Bounds = new Rectangle(cx + S(110), cy, S(230), S(28));
        foreach (var vrm in _availableVrms) _vrmCombo.Items.Add(vrm);
        if (_vrmCombo.Items.Count > 0) _vrmCombo.SelectedIndex = 0;
        card1.Controls.Add(_vrmCombo);

        _btnMoveCorner.Bounds = new Rectangle(cx + S(350), cy - S(1), cw - S(350), S(30));
        card1.Controls.Add(_btnMoveCorner);
        cy += S(36);

        int btnGap = S(8);
        int btnW3 = (cw - btnGap * 2) / 3;
        _btnDawnR.Bounds = new Rectangle(cx, cy, btnW3, S(36));
        _btnComboQ.Bounds = new Rectangle(cx + btnW3 + btnGap, cy, btnW3, S(36));
        _btnCancel.Bounds = new Rectangle(cx + (btnW3 + btnGap) * 2, cy, cw - (btnW3 + btnGap) * 2, S(36));
        card1.Controls.Add(_btnDawnR);
        card1.Controls.Add(_btnComboQ);
        card1.Controls.Add(_btnCancel);
        cy += S(44);

        _chkNpr.Text = "NPR 二次元描边 + SDF 脸影";
        _chkNpr.Checked = true;
        _chkNpr.Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi);
        _chkNpr.ForeColor = Palette.TextPrimary;
        _chkNpr.Bounds = new Rectangle(cx, cy, S(215), S(24));
        card1.Controls.Add(_chkNpr);

        _chkStepped12.Text = "12fps 骨骼抽帧";
        _chkStepped12.Checked = false;
        _chkStepped12.Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi);
        _chkStepped12.ForeColor = Palette.TextPrimary;
        _chkStepped12.Bounds = new Rectangle(cx + S(220), cy, S(140), S(24));
        card1.Controls.Add(_chkStepped12);

        _chkReducedFlash.Text = "减闪护眼";
        _chkReducedFlash.Checked = false;
        _chkReducedFlash.Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi);
        _chkReducedFlash.ForeColor = Palette.TextPrimary;
        _chkReducedFlash.Bounds = new Rectangle(cx + S(365), cy, S(95), S(24));
        card1.Controls.Add(_chkReducedFlash);

        _chkMuted.Text = "静音";
        _chkMuted.Checked = false;
        _chkMuted.Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi);
        _chkMuted.ForeColor = Palette.TextPrimary;
        _chkMuted.Bounds = new Rectangle(cx + S(465), cy, S(75), S(24));
        card1.Controls.Add(_chkMuted);
        cy += S(30);

        _btnMeetingS3.Bounds = new Rectangle(cx, cy, cw, S(34));
        card1.Controls.Add(_btnMeetingS3);
        cy += S(40);

        _stageStateLbl.Text = "舞台状态：正在降权启动 FtcSwitcher.StageHost.exe…";
        _stageStateLbl.Font = UiPaintCache.PixelFont(10, false, DeviceDpi);
        _stageStateLbl.ForeColor = Palette.TextSecondary;
        _stageStateLbl.Bounds = new Rectangle(cx, cy, cw, S(20));
        card1.Controls.Add(_stageStateLbl);

        y += card1.Height + S(12);

        // Card 2: Full Desktop UI Windows
        var card2 = MakeCard(pad, y, w, S(92));
        Controls.Add(card2);
        card2.Controls.Add(new Label
        {
            Text = "2. 全新桌面交互窗体（Wave 4–5 正式 UI · 共享隔离沙箱运行时）",
            Font = UiPaintCache.PixelFont(12, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            Bounds = new Rectangle(cx, S(12), cw, S(22))
        });
        int halfW = (cw - btnGap) / 2;
        _btnOpenControlCenter.Bounds = new Rectangle(cx, S(42), halfW, S(38));
        _btnOpenForge.Bounds = new Rectangle(cx + halfW + btnGap, S(42), cw - halfW - btnGap, S(38));
        card2.Controls.Add(_btnOpenControlCenter);
        card2.Controls.Add(_btnOpenForge);

        y += card2.Height + S(12);

        // Card 3: Live Telemetry
        var card3 = MakeCard(pad, y, w, S(118));
        Controls.Add(card3);
        card3.Controls.Add(new Label
        {
            Text = "3. 实时硬件遥测与内存隔离监测",
            Font = UiPaintCache.PixelFont(12, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            Bounds = new Rectangle(cx, S(10), cw, S(22))
        });

        _telemetryLbl.Text = "等待首帧回执…";
        _telemetryLbl.Font = UiPaintCache.PixelFont(10, false, DeviceDpi);
        _telemetryLbl.ForeColor = Palette.TextPrimary;
        _telemetryLbl.Bounds = new Rectangle(cx, S(36), cw, S(46));
        card3.Controls.Add(_telemetryLbl);

        _logLbl.Text = "提示：点击「播放 R · 一羽破晓」或「触发 Q · 三连击」即可在桌面右下角观看透明 3D 角色实时演出。";
        _logLbl.Font = UiPaintCache.PixelFont(9.5, false, DeviceDpi);
        _logLbl.ForeColor = Palette.TextSecondary;
        _logLbl.Bounds = new Rectangle(cx, S(86), cw, S(24));
        card3.Controls.Add(_logLbl);
    }

    private int S(int px) => (int)Math.Round(px * (Math.Max(96, DeviceDpi) / 96.0));

    private Panel MakeCard(int x, int y, int width, int height) => new()
    {
        Bounds = new Rectangle(x, y, width, height),
        BackColor = Palette.CardBackground,
        BorderStyle = BorderStyle.FixedSingle
    };

    private void HookEvents()
    {
        _vrmCombo.SelectedIndexChanged += (_, _) => ApplyCurrentRenderOptions();
        _chkNpr.CheckedChanged += (_, _) => ApplyCurrentRenderOptions();
        _chkStepped12.CheckedChanged += (_, _) => ApplyCurrentRenderOptions();
        _chkReducedFlash.CheckedChanged += (_, _) => SetStatusLog(_chkReducedFlash.Checked ? "已开启减闪护眼模式（下次演出生效）。" : "已恢复标准闪白对比度。");
        _chkMuted.CheckedChanged += (_, _) => SetStatusLog(_chkMuted.Checked ? "已静音空间音频。" : "已开启 Web Audio HRTF 空间音效。");

        _btnDawnR.Click += (_, _) => _ = SendStageCommandAsync("dawn_r", cancel: false, "已触发 R · 《一羽破晓》5.20s（2.92s 命中闪白/顿帧）！");
        _btnComboQ.Click += (_, _) => _ = SendStageCommandAsync("dawn_q", cancel: false, "已入队 Q · 三连击（可连点 3 次衔接三段斩击）！");
        _btnCancel.Click += (_, _) => _ = SendStageCommandAsync("dawn_r", cancel: true, "已发送毫秒级取消指令（清理残余音效与拖尾）。");
        _btnMoveCorner.Click += (_, _) => MoveStageToNextCorner();

        _btnMeetingS3.Click += (_, _) =>
        {
            if (_meetingHidden)
                _ = StartOrRestartStageAsync();
            else
                _ = SuspendStageToS3Async("用户点击一键会议隐身");
        };

        _btnOpenControlCenter.Click += (_, _) => OpenControlCenter();
        _btnOpenForge.Click += (_, _) => OpenForgeWorkshop();
    }

    private Rectangle ComputeStageRect()
    {
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        int w = 512, h = 608;
        return (_cornerIndex % 2) switch
        {
            0 => new Rectangle(wa.Right - w - 24, wa.Bottom - h - 18, w, h),
            _ => new Rectangle(wa.Left + 24, wa.Bottom - h - 18, w, h)
        };
    }

    private StageRenderOptions BuildRenderOptions()
    {
        string? selectedVrm = _vrmCombo.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(selectedVrm) || selectedVrm.StartsWith("(", StringComparison.Ordinal))
            selectedVrm = null;

        return new StageRenderOptions(
            NprEnabled: _chkNpr.Checked,
            OutlineEnabled: _chkNpr.Checked,
            SdfFaceShadowEnabled: _chkNpr.Checked,
            SteppedAnimationEnabled: _chkStepped12.Checked,
            SteppedAnimationFps: 12,
            ModelRelativePath: selectedVrm);
    }

    private async Task StartOrRestartStageAsync()
    {
        if (_stageBusy || IsDisposed) return;
        _stageBusy = true;
        _meetingHidden = false;
        UpdateMeetingButtonUi();
        _stageStateLbl.Text = "舞台状态：正在降权启动 FtcSwitcher.StageHost.exe（WebView2 DirectComposition）…";

        try
        {
            DisposeStageBackend();

            var opts = new WebView2StageHostOptions(
                UserDataFolder: _stageUserDataDir,
                CreatorAssetsDirectory: _creatorAssetsDir,
                ModelsDirectory: _modelsDir,
                ForceHwndFallback: false,
                InitialRenderOptions: BuildRenderOptions());

            var backend = new WebView2StageBackend(opts);
            _stageBackend = backend;

            var rect = ComputeStageRect();
            bool ok = await backend.StartAsync(rect, IntPtr.Zero, timeoutMs: 20_000).ConfigureAwait(true);
            if (IsDisposed)
            {
                DisposeStageBackend();
                return;
            }

            if (ok && backend.IsReady)
            {
                var ready = backend.LastReady;
                _stageStateLbl.Text = $"舞台状态：S0 运行中 · 路径={backend.DisplayPath} · 降权={backend.IsDeElevated} · Job={backend.IsJobBound} · VRM={(ready?.VrmLoaded == true ? "已加载" : "占位/加载中")}";
                SetStatusLog($"透明 3D 舞台已就绪（右下角 {rect.Width}×{rect.Height}，GPU={ready?.Renderer ?? "探测中"}）。");
                await RefreshTelemetryAsync().ConfigureAwait(true);
            }
            else
            {
                _stageStateLbl.Text = $"舞台状态：启动失败（{backend.LastError ?? "未知错误"}）";
                SetStatusLog("提示：若首次构建缺少 StageHost.exe，请先编译 FtcSwitcher.sln。");
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                _stageStateLbl.Text = $"舞台状态：异常（{ex.Message}）";
        }
        finally
        {
            _stageBusy = false;
        }
    }

    private async Task SuspendStageToS3Async(string reason)
    {
        if (_stageBusy || IsDisposed) return;
        _stageBusy = true;
        try
        {
            _meetingHidden = true;
            UpdateMeetingButtonUi();
            var backend = _stageBackend;
            if (backend is not null)
            {
                backend.RequestHideImmediate();
                backend.SetRunState(StageRunState.S3Hibernated);
                int remaining = backend.LastTerminationRemainingProcesses;
                DisposeStageBackend();
                _stageStateLbl.Text = $"舞台状态：S3 休眠隐身（{reason} · msedgewebview2 残留={remaining}）";
                SetStatusLog($"已进入 S3 整树释放（残留子进程={remaining}），点「唤醒透明 3D 舞台」可随时恢复。");
            }
            else
            {
                _stageStateLbl.Text = $"舞台状态：S3 休眠隐身（{reason}）";
            }
            await RefreshTelemetryAsync().ConfigureAwait(true);
        }
        finally
        {
            _stageBusy = false;
        }
    }

    private void UpdateMeetingButtonUi()
    {
        if (IsDisposed) return;
        _btnMeetingS3.Text = _meetingHidden
            ? "▶ 唤醒透明 3D 舞台 (S0)"
            : "🤫 一键会议隐身 (S3 整树释放)";
    }

    private void ApplyCurrentRenderOptions()
    {
        var backend = _stageBackend;
        if (backend is null || !backend.IsReady) return;
        var opts = BuildRenderOptions();
        backend.SetRenderOptions(opts);
        SetStatusLog($"已实时下发渲染参数：VRM={opts.ModelRelativePath ?? "默认"}, NPR={opts.NprEnabled}, 12fps抽帧={opts.SteppedAnimationEnabled}。");
    }

    private void MoveStageToNextCorner()
    {
        _cornerIndex = (_cornerIndex + 1) % 2;
        var backend = _stageBackend;
        if (backend is null || !backend.IsReady) return;
        var rect = ComputeStageRect();
        backend.ApplyBounds(rect, IntPtr.Zero, visible: true, topMost: true);
        SetStatusLog($"已仅平移舞台窗口至屏幕{(_cornerIndex == 0 ? "右下角" : "左下角")}（SWP_NOSIZE 零重建交换链）。");
    }

    private async Task SendStageCommandAsync(string baseMotionId, bool cancel, string okLog)
    {
        var backend = _stageBackend;
        if (backend is null || !backend.IsReady)
        {
            SetStatusLog("透明舞台当前处于休眠/未启动状态，正在为你自动唤醒…");
            await StartOrRestartStageAsync().ConfigureAwait(true);
            backend = _stageBackend;
            if (backend is null || !backend.IsReady) return;
        }

        int seq = Interlocked.Increment(ref _cmdSeq);
        string flags = $"tier=3&reducedFlash={(_chkReducedFlash.Checked ? 1 : 0)}&muted={(_chkMuted.Checked ? 1 : 0)}&smear=1";
        string motion = cancel ? baseMotionId : $"{baseMotionId}?{flags}";
        var cmd = new StageControlCommand(
            RequestId: $"pg-{seq}",
            PlayInstanceId: cancel ? $"pg-cancel-{seq}" : $"pg-play-{baseMotionId}-{seq}",
            WorkVersion: "1.0",
            MotionId: motion,
            StartTimeUs: 0,
            Cancel: cancel);

        var ack = await backend.SendControlAsync(cmd, timeoutMs: 2500).ConfigureAwait(true);
        if (!IsDisposed)
            SetStatusLog(ack is { Accepted: true } ? okLog : $"舞台控制指令未获确认（accepted={ack?.Accepted}）。");
    }

    private async Task RefreshTelemetryAsync()
    {
        if (IsDisposed) return;
        try
        {
            using var curProc = Process.GetCurrentProcess();
            double mainPrivMb = curProc.PrivateMemorySize64 / (1024.0 * 1024.0);
            bool hasD3D11 = false;
            try
            {
                foreach (ProcessModule m in curProc.Modules)
                {
                    if (string.Equals(m.ModuleName, "d3d11.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        hasD3D11 = true;
                        break;
                    }
                }
            }
            catch { }

            var backend = _stageBackend;
            if (backend is { IsReady: true })
            {
                var tel = await backend.RequestTelemetryAsync(timeoutMs: 900).ConfigureAwait(true);
                if (IsDisposed) return;
                var ready = backend.LastReady;
                if (tel is not null)
                {
                    _telemetryLbl.Text =
                        $"GPU：{ready?.Renderer ?? "N/A"} | SwiftShader={(ready?.IsSwiftShader == true ? "是(软渲染)" : "否(硬加速)")} | 路径={backend.DisplayPath}\r\n" +
                        $"StageHost 进程组：{tel.PrivateWorkingSetMb:F1} MiB（{tel.ProcessCount} 进程）| CPU P95={tel.CpuFrameMsP95:F2} ms | 渲染帧={tel.RenderFrameCount}\r\n" +
                        $"当前主控进程：私有工作集 {mainPrivMb:F1} MiB | 主进程 d3d11.dll={(hasD3D11 ? "已加载" : "零加载 OK")}";
                    return;
                }
            }

            _telemetryLbl.Text =
                $"StageHost：未运行（S3 休眠中 · 0 子进程）\r\n" +
                $"当前主控进程：私有工作集 {mainPrivMb:F1} MiB | 主进程 d3d11.dll={(hasD3D11 ? "已加载" : "零加载 OK")}";
        }
        catch { }
    }

    private void OpenControlCenter()
    {
        if (_controlCenterForm is not { IsDisposed: false })
        {
            var services = _runtime.BuildControlCenterServices(initialRemoteControlEnabled: false, isExistingUser: true);
            var f = new AetherControlCenterForm(Palette, UiCornerStyle.CuteRound, services);
            f.FormClosed += (_, _) => { if (ReferenceEquals(_controlCenterForm, f)) _controlCenterForm = null; };
            _controlCenterForm = f;
        }
        _controlCenterForm.Show();
        _controlCenterForm.BringToFront();
        _controlCenterForm.Activate();
        SetStatusLog("已打开 Project AETHER 控制中心（4 标签页均已接通沙箱运行时）。");
    }

    private void OpenForgeWorkshop()
    {
        if (_forgeForm is not { IsDisposed: false })
        {
            var f = new ForgeWorkshopForm(Palette);
            f.FormClosed += (_, _) => { if (ReferenceEquals(_forgeForm, f)) _forgeForm = null; };
            _forgeForm = f;
        }
        _forgeForm.Show();
        _forgeForm.BringToFront();
        _forgeForm.Activate();
        SetStatusLog("已打开创作工坊 Forge（6 工作区 + 九轨自绘时间轴）。");
    }

    private void SetStatusLog(string text)
    {
        if (!IsDisposed) _logLbl.Text = text;
    }

    private void DisposeStageBackend()
    {
        var b = _stageBackend;
        _stageBackend = null;
        if (b is not null)
        {
            try { b.Dispose(); } catch { }
        }
    }

    private static string? TryLocateModelsDirectory()
    {
        var cur = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && cur is not null; i++)
        {
            var candidate = Path.Combine(cur.FullName, "assets", "models");
            if (Directory.Exists(candidate)) return candidate;
            var candidate2 = Path.Combine(cur.FullName, "Assets", "Models");
            if (Directory.Exists(candidate2)) return candidate2;
            cur = cur.Parent;
        }
        return null;
    }

    private static string[] DiscoverBuiltInVrms(string? modelsDir)
    {
        if (string.IsNullOrWhiteSpace(modelsDir) || !Directory.Exists(modelsDir))
            return ["(未检测到本地 .vrm，将使用程序化替身)"];

        var files = Directory.GetFiles(modelsDir, "*.vrm", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Cast<string>()
            .OrderBy(n => n.Equals("Sendagaya_Shibu.vrm", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return files.Length > 0 ? files : ["(未检测到本地 .vrm，将使用程序化替身)"];
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        CleanupAll();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            CleanupAll();
        base.Dispose(disposing);
    }

    private void CleanupAll()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;
        try { _telemetryTimer.Stop(); _telemetryTimer.Dispose(); } catch { }
        try { _controlCenterForm?.Close(); _controlCenterForm?.Dispose(); } catch { }
        try { _forgeForm?.Close(); _forgeForm?.Dispose(); } catch { }
        DisposeStageBackend();
        try { _runtime.Dispose(); } catch { }
        try { if (Directory.Exists(_sandboxRoot)) Directory.Delete(_sandboxRoot, recursive: true); } catch { }
    }
}
