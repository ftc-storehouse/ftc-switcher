using System.Buffers.Binary;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Media;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FtcSwitcher.Extensions;
using FtcSwitcher.Forge;
using FtcSwitcher.True3D;
using FtcSwitcher.Voice;

namespace FtcSwitcher.Companion;

/// <summary>
/// Standalone isolated interactive playground for Project AETHER (launched via <c>--aether-playground</c>).
/// Completely bypasses the production single-instance mutex and live user AppData/credentials,
/// hosting a live de-elevated <see cref="WebView2StageBackend"/> (Group C transparent 3D VRM stage with
/// full 54-bone motion, 6-wing seraph rig, hand-mounted katana &amp; ribbon trails, and optional loopback
/// T-20 local LLM + P5 local Kokoro TTS lip-sync integration on <c>127.0.0.1</c>).
/// Closing the form strictly tears down the entire <c>msedgewebview2.exe</c> tree and removes temp sandbox data.
/// </summary>
internal sealed class AetherInteractivePlaygroundForm : ModernFormBase, IPlaygroundVoiceBackend
{
    private static readonly Uri LocalT20HealthUri = new("http://127.0.0.1:8081/health");
    private static readonly Uri LocalT20CompletionUri = new("http://127.0.0.1:8081/completion");
    private static readonly Uri LocalVoiceHealthUri = new("http://127.0.0.1:8191/health");
    private static readonly Uri LocalVoiceAsrUri = new("http://127.0.0.1:8191/asr");
    private static readonly Uri LocalVoiceTtsUri = new("http://127.0.0.1:8191/tts");

    private static readonly string[] SupportedAiMotions =
    [
        "idle_breath", "wave_hello", "happy_jump", "thinking_chin",
        "sit_edge", "dance_groove", "spin_hero", "dawn_q", "dawn_r"
    ];

    private static readonly string[] SupportedAiEmotions =
    [
        "happy", "relaxed", "focused", "surprised", "calm", "excited"
    ];

    private readonly string _sandboxRoot;
    private readonly string _stageUserDataDir;
    private readonly string _creatorAssetsDir;
    private readonly string? _modelsDir;
    private readonly string[] _availableVrms;

    private readonly AetherCompanionRuntime _runtime;
    private readonly WinMmMicrophoneRecorder _micRecorder = new();
    private readonly PlaygroundVoiceInteractionController _voiceInteraction;
    private readonly IReadOnlyList<MicrophoneDeviceInfo> _micDevices;
    private readonly HttpClient _loopbackHttp = new() { Timeout = TimeSpan.FromSeconds(25) };
    private readonly CancellationTokenSource _cts = new();
    private readonly object _audioGate = new();

    private WebView2StageBackend? _stageBackend;
    private AetherControlCenterForm? _controlCenterForm;
    private ForgeWorkshopForm? _forgeForm;
    private SoundPlayer? _activeSoundPlayer;
    private MemoryStream? _activeWavStream;

    private readonly ComboBox _vrmCombo = new();
    private readonly ComboBox _micCombo = new();
    private readonly CheckBox _chkWings = new();
    private readonly CheckBox _chkNpr = new();
    private readonly CheckBox _chkStepped12 = new();
    private readonly CheckBox _chkReducedFlash = new();
    private readonly CheckBox _chkMuted = new();
    private readonly Label _stageStateLbl = new();
    private readonly Label _telemetryLbl = new();
    private readonly Label _localAiStatusLbl = new();
    private readonly TextBox _chatInputBox = new();
    private readonly Label _chatReplyLbl = new();
    private readonly Label _logLbl = new();

    private readonly ModernRoundedButton _btnDawnR;
    private readonly ModernRoundedButton _btnComboQ;
    private readonly ModernRoundedButton _btnCancel;
    private readonly ModernRoundedButton _btnMeetingS3;
    private readonly ModernRoundedButton _btnOpenControlCenter;
    private readonly ModernRoundedButton _btnOpenForge;
    private readonly ModernRoundedButton _btnMoveCorner;
    private readonly ModernRoundedButton _btnVoicePtt;
    private readonly ModernRoundedButton _btnSendChat;
    private readonly ModernRoundedButton _btnProbeLocalAi;

    private readonly System.Windows.Forms.Timer _telemetryTimer;
    private readonly System.Windows.Forms.Timer _micUiTimer;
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
        _micDevices = WinMmMicrophoneRecorder.ListInputDevices();
        _voiceInteraction = new PlaygroundVoiceInteractionController(_micRecorder, this);

        _runtime = new AetherCompanionRuntime(new AetherCompanionRuntimeOptions(
            InitialMode: CompanionMode.PureTool,
            MemoryStorageDirectory: Path.Combine(_sandboxRoot, "memory"),
            BiTemporalGraphFilePath: Path.Combine(_sandboxRoot, "memory", "bitemporal.json"),
            OnHideAllTopMostWindows: () =>
            {
                if (!IsDisposed && IsHandleCreated)
                    BeginInvoke(new Action(() => _ = SuspendStageToS3Async("控制中心触发会议/反作弊隐身")));
            }));

        Text = "Project AETHER · 实机交互体验台（全骨骼 + 六翼 + 本地语音对话）";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(S(680), S(726));
        BackColor = Palette.Surface;

        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        Location = new Point(
            Math.Max(wa.Left + 28, wa.Left + (wa.Width - Width) / 2 - S(190)),
            Math.Max(wa.Top + 24, wa.Top + (wa.Height - Height) / 2));

        _btnDawnR = MakeFlatButton("⚔️ R · 一羽破晓 (5.20s)", primary: true, accentOverride: Palette.AccentAntigravity);
        _btnComboQ = MakeFlatButton("⚡ Q · 三连击（可连点）", primary: true, accentOverride: Palette.AccentGateway);
        _btnCancel = MakeFlatButton("⏹ 立即取消");
        _btnMeetingS3 = MakeFlatButton("🤫 一键会议隐身 (S3 整树释放)", primary: true, accentOverride: Palette.WarningDot);
        _btnOpenControlCenter = MakeFlatButton("✨ 打开 Project AETHER 控制中心", primary: true, accentOverride: Palette.AccentAntigravity);
        _btnOpenForge = MakeFlatButton("🎬 打开创作工坊 (Forge)", primary: true, accentOverride: Palette.AccentGateway);
        _btnMoveCorner = MakeFlatButton("📐 切换舞台位置（右/左下）");
        _btnVoicePtt = MakeFlatButton("🎙 点击开始说话（再点发送 / 按住 F2）", primary: true, accentOverride: Palette.AccentAntigravity);
        _btnSendChat = MakeFlatButton("💬 发送文字 & 触发动作", primary: true, accentOverride: Palette.AccentGateway);
        _btnProbeLocalAi = MakeFlatButton("🔄 检测本地服务");

        BuildUi();
        HookEvents();

        _telemetryTimer = new System.Windows.Forms.Timer { Interval = 750 };
        _telemetryTimer.Tick += (_, _) => _ = RefreshTelemetryAsync();
        _telemetryTimer.Start();

        _micUiTimer = new System.Windows.Forms.Timer { Interval = 100 };
        _micUiTimer.Tick += (_, _) => UpdateVoiceRecordingUi();

        Shown += (_, _) =>
        {
            _ = StartOrRestartStageAsync();
            _ = _voiceInteraction.RefreshLocalServicesAsync(_cts.Token);
        };
    }

    private void BuildUi()
    {
        int pad = S(16);
        int w = ClientSize.Width - pad * 2;
        int y = pad;

        Controls.Add(new Label
        {
            Text = "✨ Project AETHER · 实机交互体验台",
            Font = UiPaintCache.PixelFont(16.5, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            Bounds = new Rectangle(pad, y, w, S(28))
        });
        y += S(28);

        Controls.Add(new Label
        {
            Text = "全 54 骨惯性动画 + 三对分层六翼 + 右手武士刀丝带 + 可选 127.0.0.1 本地 Qwen3/Kokoro 语音口型（关闭自动 0 残留）",
            Font = UiPaintCache.PixelFont(10, false, DeviceDpi),
            ForeColor = Palette.TextSecondary,
            Bounds = new Rectangle(pad, y, w, S(20))
        });
        y += S(26);

        // Card 1: Stage & Full-Body Motions
        var card1 = MakeCard(pad, y, w, S(282));
        Controls.Add(card1);
        int cx = S(12), cy = S(10), cw = card1.Width - S(24), gap = S(8);

        card1.Controls.Add(new Label
        {
            Text = "1. C 组透明 3D 舞台（WebView2 DirectComposition · 54 骨惯性驱动 · 零 PBO 掉帧）",
            Font = UiPaintCache.PixelFont(11.5, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            Bounds = new Rectangle(cx, cy, cw, S(22))
        });
        cy += S(26);

        card1.Controls.Add(new Label
        {
            Text = "角色 VRM：",
            Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            Bounds = new Rectangle(cx, cy + S(4), S(82), S(22))
        });
        _vrmCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _vrmCombo.Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi);
        _vrmCombo.Bounds = new Rectangle(cx + S(84), cy, S(255), S(26));
        foreach (var vrm in _availableVrms) _vrmCombo.Items.Add(vrm);
        if (_vrmCombo.Items.Count > 0) _vrmCombo.SelectedIndex = 0;
        card1.Controls.Add(_vrmCombo);

        _btnMoveCorner.Bounds = new Rectangle(cx + S(348), cy - S(1), cw - S(348), S(28));
        card1.Controls.Add(_btnMoveCorner);
        cy += S(34);

        // Combat / Skill row
        int btnW3 = (cw - gap * 2) / 3;
        _btnDawnR.Bounds = new Rectangle(cx, cy, btnW3, S(34));
        _btnComboQ.Bounds = new Rectangle(cx + btnW3 + gap, cy, btnW3, S(34));
        _btnCancel.Bounds = new Rectangle(cx + (btnW3 + gap) * 2, cy, cw - (btnW3 + gap) * 2, S(34));
        card1.Controls.Add(_btnDawnR);
        card1.Controls.Add(_btnComboQ);
        card1.Controls.Add(_btnCancel);
        cy += S(40);

        // Daily & living companion motions row (7 buttons)
        var dailyButtons = new (string Label, string ClipId)[]
        {
            ("静息微风", "idle_breath"),
            ("回眸挥手", "wave_hello"),
            ("跃起欢呼", "happy_jump"),
            ("托腮思索", "thinking_chin"),
            ("窗沿晃腿", "sit_edge"),
            ("踏拍摇摆", "dance_groove"),
            ("转身定势", "spin_hero")
        };
        int dGap = S(6);
        int dBtnW = (cw - dGap * (dailyButtons.Length - 1)) / dailyButtons.Length;
        for (int i = 0; i < dailyButtons.Length; i++)
        {
            var (lbl, clipId) = dailyButtons[i];
            var btn = MakeFlatButton(lbl);
            btn.Font = UiPaintCache.PixelFont(10, false, DeviceDpi);
            btn.Bounds = new Rectangle(cx + i * (dBtnW + dGap), cy, dBtnW, S(28));
            btn.Click += (_, _) => _ = SendStageCommandAsync(clipId, cancel: false, $"已流畅切换全身动作：{lbl}（{clipId}）");
            card1.Controls.Add(btn);
        }
        cy += S(35);

        // Visual & Render toggles
        _chkWings.Text = "分层六翼";
        _chkWings.Checked = true;
        _chkWings.Font = UiPaintCache.PixelFont(10, false, DeviceDpi);
        _chkWings.ForeColor = Palette.TextPrimary;
        _chkWings.Bounds = new Rectangle(cx, cy, S(92), S(24));
        card1.Controls.Add(_chkWings);

        _chkNpr.Text = "二次元描边";
        _chkNpr.Checked = false;
        _chkNpr.Font = UiPaintCache.PixelFont(10, false, DeviceDpi);
        _chkNpr.ForeColor = Palette.TextPrimary;
        _chkNpr.Bounds = new Rectangle(cx + S(96), cy, S(106), S(24));
        card1.Controls.Add(_chkNpr);

        _chkStepped12.Text = "12fps 骨骼抽帧";
        _chkStepped12.Checked = false;
        _chkStepped12.Font = UiPaintCache.PixelFont(10, false, DeviceDpi);
        _chkStepped12.ForeColor = Palette.TextPrimary;
        _chkStepped12.Bounds = new Rectangle(cx + S(206), cy, S(128), S(24));
        card1.Controls.Add(_chkStepped12);

        _chkReducedFlash.Text = "减闪护眼";
        _chkReducedFlash.Checked = false;
        _chkReducedFlash.Font = UiPaintCache.PixelFont(10, false, DeviceDpi);
        _chkReducedFlash.ForeColor = Palette.TextPrimary;
        _chkReducedFlash.Bounds = new Rectangle(cx + S(340), cy, S(92), S(24));
        card1.Controls.Add(_chkReducedFlash);

        _chkMuted.Text = "静音";
        _chkMuted.Checked = false;
        _chkMuted.Font = UiPaintCache.PixelFont(10, false, DeviceDpi);
        _chkMuted.ForeColor = Palette.TextPrimary;
        _chkMuted.Bounds = new Rectangle(cx + S(438), cy, S(68), S(24));
        card1.Controls.Add(_chkMuted);
        cy += S(28);

        _btnMeetingS3.Bounds = new Rectangle(cx, cy, cw, S(32));
        card1.Controls.Add(_btnMeetingS3);
        cy += S(38);

        _stageStateLbl.Text = "舞台状态：正在降权启动 FtcSwitcher.StageHost.exe…";
        _stageStateLbl.Font = UiPaintCache.PixelFont(9.8, false, DeviceDpi);
        _stageStateLbl.ForeColor = Palette.TextSecondary;
        _stageStateLbl.Bounds = new Rectangle(cx, cy, cw, S(20));
        card1.Controls.Add(_stageStateLbl);

        y += card1.Height + S(10);

        // Card 2: Loopback Local Voice Input (Whisper ASR :8191) + Local AI (T-20 :8081) + Kokoro TTS Lip-Sync (:8191)
        var cardAi = MakeCard(pad, y, w, S(172));
        Controls.Add(cardAi);
        cardAi.Controls.Add(new Label
        {
            Text = "2. 本地语音输入 & AI 实机联动（Whisper 语音识别 + Qwen3 动作决策 + Kokoro 语音口型）",
            Font = UiPaintCache.PixelFont(11.0, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            Bounds = new Rectangle(cx, S(10), cw - S(128), S(22))
        });
        _btnProbeLocalAi.Font = UiPaintCache.PixelFont(9.5, false, DeviceDpi);
        _btnProbeLocalAi.Bounds = new Rectangle(cw - S(112), S(7), S(124), S(26));
        cardAi.Controls.Add(_btnProbeLocalAi);

        _localAiStatusLbl.Text = "本地服务状态：正在探测 127.0.0.1:8081 / :8191 …";
        _localAiStatusLbl.Font = UiPaintCache.PixelFont(9.5, false, DeviceDpi);
        _localAiStatusLbl.ForeColor = Palette.TextSecondary;
        _localAiStatusLbl.Bounds = new Rectangle(cx, S(34), cw, S(20));
        cardAi.Controls.Add(_localAiStatusLbl);

        // Voice Input row: Microphone selector + Push-to-Talk / Click-to-Record button
        cardAi.Controls.Add(new Label
        {
            Text = "麦克风：",
            Font = UiPaintCache.PixelFont(10.0, false, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            Bounds = new Rectangle(cx, S(61), S(56), S(22))
        });
        _micCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _micCombo.Font = UiPaintCache.PixelFont(9.8, false, DeviceDpi);
        _micCombo.Bounds = new Rectangle(cx + S(58), S(58), S(218), S(26));
        foreach (var dev in _micDevices) _micCombo.Items.Add(dev);
        if (_micCombo.Items.Count > 0) _micCombo.SelectedIndex = 0;
        cardAi.Controls.Add(_micCombo);

        _btnVoicePtt.Font = UiPaintCache.PixelFont(10.0, true, DeviceDpi);
        _btnVoicePtt.Bounds = new Rectangle(cx + S(284), S(56), cw - S(284), S(30));
        cardAi.Controls.Add(_btnVoicePtt);

        // Text input row (also displays recognized speech text)
        _chatInputBox.Text = "你好呀，挥挥手或者展示一下一羽破晓吧！";
        _chatInputBox.Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi);
        _chatInputBox.Bounds = new Rectangle(cx, S(95), cw - S(178), S(28));
        cardAi.Controls.Add(_chatInputBox);

        _btnSendChat.Font = UiPaintCache.PixelFont(10, true, DeviceDpi);
        _btnSendChat.Bounds = new Rectangle(cx + cw - S(170), S(93), S(170), S(30));
        cardAi.Controls.Add(_btnSendChat);

        _chatReplyLbl.Text = "语音提示：点击「开始说话」或按住 F2 直接对话（松开/再点即由本地 Whisper 识别 → 动作 + 配音回复）。";
        _chatReplyLbl.Font = UiPaintCache.PixelFont(9.6, false, DeviceDpi);
        _chatReplyLbl.ForeColor = Palette.TextPrimary;
        _chatReplyLbl.Bounds = new Rectangle(cx, S(130), cw, S(34));
        cardAi.Controls.Add(_chatReplyLbl);

        y += cardAi.Height + S(10);

        // Card 3: Full Desktop UI Windows
        var card2 = MakeCard(pad, y, w, S(84));
        Controls.Add(card2);
        card2.Controls.Add(new Label
        {
            Text = "3. 全新桌面交互窗体（共享隔离沙箱运行时）",
            Font = UiPaintCache.PixelFont(11.2, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            Bounds = new Rectangle(cx, S(10), cw, S(20))
        });
        int halfW = (cw - gap) / 2;
        _btnOpenControlCenter.Bounds = new Rectangle(cx, S(36), halfW, S(36));
        _btnOpenForge.Bounds = new Rectangle(cx + halfW + gap, S(36), cw - halfW - gap, S(36));
        card2.Controls.Add(_btnOpenControlCenter);
        card2.Controls.Add(_btnOpenForge);

        y += card2.Height + S(10);

        // Card 4: Live Telemetry
        var card3 = MakeCard(pad, y, w, S(106));
        Controls.Add(card3);
        card3.Controls.Add(new Label
        {
            Text = "4. 实时帧率、硬件遥测与内存隔离监测",
            Font = UiPaintCache.PixelFont(11.2, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            Bounds = new Rectangle(cx, S(8), cw, S(20))
        });

        _telemetryLbl.Text = "等待首帧回执…";
        _telemetryLbl.Font = UiPaintCache.PixelFont(9.8, false, DeviceDpi);
        _telemetryLbl.ForeColor = Palette.TextPrimary;
        _telemetryLbl.Bounds = new Rectangle(cx, S(32), cw, S(44));
        card3.Controls.Add(_telemetryLbl);

        _logLbl.Text = "提示：直接点击任意日常动作或 R/Q 技能，在桌面右下角观看丝滑全身 54 骨动画与六翼/刀光！";
        _logLbl.Font = UiPaintCache.PixelFont(9.5, false, DeviceDpi);
        _logLbl.ForeColor = Palette.TextSecondary;
        _logLbl.Bounds = new Rectangle(cx, S(79), cw, S(20));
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
        _chkWings.CheckedChanged += (_, _) => _ = SendRawMotionControlAsync($"stage_config?wings={(_chkWings.Checked ? 1 : 0)}", false, _chkWings.Checked ? "已展开分层六翼。" : "已收起隐藏分层六翼。");
        _chkReducedFlash.CheckedChanged += (_, _) => SetStatusLog(_chkReducedFlash.Checked ? "已开启减闪护眼模式。" : "已恢复标准闪白对比度。");
        _chkMuted.CheckedChanged += (_, _) =>
        {
            _voiceInteraction.SetMuted(_chkMuted.Checked);
            SetStatusLog(_chkMuted.Checked ? "已静音空间音频与本地语音。" : "已开启空间音频与本地语音。");
        };

        _btnDawnR.Click += (_, _) => _ = SendStageCommandAsync("dawn_r", cancel: false, "已触发 R · 《一羽破晓》5.20s（全身 54 骨 + 六翼展开 + 右手拔刀丝带 + 2.92s 命中）！");
        _btnComboQ.Click += (_, _) => _ = SendStageCommandAsync("dawn_q", cancel: false, "已入队 Q · 三连击（掠羽 / 回岚 / 坠星，可连续点击衔接）！");
        _btnCancel.Click += (_, _) => _ = _voiceInteraction.CancelAllAsync(cancelStage: true, reason: "user_cancel_button");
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
        _btnProbeLocalAi.Click += (_, _) => _ = _voiceInteraction.RefreshLocalServicesAsync(_cts.Token);
        _btnVoicePtt.Click += (_, _) =>
        {
            var (devId, devLabel) = GetSelectedMicrophone();
            _ = _voiceInteraction.ToggleRecordingAsync(devId, devLabel);
        };
        _btnSendChat.Click += (_, _) => _ = _voiceInteraction.SubmitTextAsync(_chatInputBox.Text);
        _chatInputBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                _ = _voiceInteraction.SubmitTextAsync(_chatInputBox.Text);
            }
        };

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F2)
            {
                e.SuppressKeyPress = true;
                var (devId, devLabel) = GetSelectedMicrophone();
                _ = _voiceInteraction.OnF2KeyDownAsync(devId, devLabel);
            }
        };
        KeyUp += (_, e) =>
        {
            if (e.KeyCode == Keys.F2)
            {
                e.SuppressKeyPress = true;
                _ = _voiceInteraction.OnF2KeyUpAsync();
            }
        };

        // Window focus loss immediately cancels pending probe, recording, ASR, LLM, and speech playback.
        Deactivate += (_, _) => _voiceInteraction.OnFocusLost();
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
            OutlineWidth: 0.0016f,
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
        _voiceInteraction.SetMeetingMode(false);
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
                _stageStateLbl.Text = $"舞台状态：S0 运行中 · 路径={backend.DisplayPath} · 降权={backend.IsDeElevated} · Job={backend.IsJobBound} · VRM={(ready?.VrmLoaded == true ? "已加载" : "加载中")}";
                SetStatusLog($"透明 3D 舞台已就绪（{rect.Width}×{rect.Height}，GPU={ready?.Renderer ?? "探测中"}）。");
                if (!_chkWings.Checked)
                    await SendRawMotionControlAsync("stage_config?wings=0", false, "已同步六翼状态。").ConfigureAwait(true);
                await RefreshTelemetryAsync().ConfigureAwait(true);
            }
            else
            {
                _stageStateLbl.Text = $"舞台状态：启动失败（{backend.LastError ?? "未知错误"}）";
                SetStatusLog("提示：请确认已编译 FtcSwitcher.sln Release。");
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
            _voiceInteraction.SetMeetingMode(true);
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
        SetStatusLog($"已实时下发参数：VRM={opts.ModelRelativePath ?? "默认"}, 二次元描边={opts.NprEnabled}, 12fps抽帧={opts.SteppedAnimationEnabled}。");
    }

    private void MoveStageToNextCorner()
    {
        _cornerIndex = (_cornerIndex + 1) % 2;
        var backend = _stageBackend;
        if (backend is null || !backend.IsReady) return;
        var rect = ComputeStageRect();
        backend.ApplyBounds(rect, IntPtr.Zero, visible: true, topMost: true);
        SetStatusLog($"已仅平移舞台至屏幕{(_cornerIndex == 0 ? "右下角" : "左下角")}（SWP_NOSIZE 零重建交换链）。");
    }

    private async Task SendStageCommandAsync(string baseMotionId, bool cancel, string okLog, string? emotion = null)
    {
        string flags = $"tier=3&reducedFlash={(_chkReducedFlash.Checked ? 1 : 0)}&muted={(_chkMuted.Checked ? 1 : 0)}&smear=1&wings={(_chkWings.Checked ? 1 : 0)}";
        if (!string.IsNullOrWhiteSpace(emotion))
            flags += $"&emotion={Uri.EscapeDataString(emotion)}";
        string motion = cancel ? baseMotionId : $"{baseMotionId}?{flags}";
        await SendRawMotionControlAsync(motion, cancel, okLog).ConfigureAwait(true);
    }

    private async Task SendRawMotionControlAsync(string motionIdWithQuery, bool cancel, string okLog)
    {
        var backend = _stageBackend;
        if (backend is null || !backend.IsReady)
        {
            if (cancel || _meetingHidden || _voiceInteraction.IsInMeetingMode)
            {
                SetStatusLog(cancel ? okLog : "会议隐身中，已忽略动作唤醒请求。");
                return;
            }
            SetStatusLog("透明舞台未运行，正在自动唤醒…");
            await StartOrRestartStageAsync().ConfigureAwait(true);
            backend = _stageBackend;
            if (backend is null || !backend.IsReady) return;
        }

        int seq = Interlocked.Increment(ref _cmdSeq);
        var cmd = new StageControlCommand(
            RequestId: $"pg-{seq}",
            PlayInstanceId: cancel ? $"pg-cancel-{seq}" : $"pg-play-{seq}",
            WorkVersion: "1.0",
            MotionId: motionIdWithQuery,
            StartTimeUs: 0,
            Cancel: cancel);

        var ack = await backend.SendControlAsync(cmd, timeoutMs: 2500).ConfigureAwait(true);
        if (!IsDisposed)
            SetStatusLog(ack is { Accepted: true } ? okLog : $"指令未获确认（accepted={ack?.Accepted}）。");
    }

    private (uint DeviceId, string Label) GetSelectedMicrophone()
    {
        if (_micCombo.SelectedItem is MicrophoneDeviceInfo info)
            return (info.DeviceId, info.DisplayName);
        return (WinMmMicrophoneRecorder.WaveMapperDeviceId, "系统默认麦克风");
    }

    private void DispatchUi(Action action)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(action); } catch { }
        }
        else
        {
            action();
        }
    }

    // ---------- IPlaygroundVoiceBackend implementation ----------

    async Task<LocalAiServiceProbeResult> IPlaygroundVoiceBackend.ProbeServicesAsync(CancellationToken ct)
    {
        bool t20Online = await ProbeEndpointAsync(LocalT20HealthUri, ct).ConfigureAwait(false);
        var (voiceOnline, zhVoice, whisperModel) = await ProbeVoiceEndpointAsync(ct).ConfigureAwait(false);
        return new LocalAiServiceProbeResult(t20Online, voiceOnline, zhVoice, whisperModel);
    }

    async Task<string?> IPlaygroundVoiceBackend.TranscribeAsync(byte[] wavBytes, string whisperModel, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var audioContent = new ByteArrayContent(wavBytes);
        audioContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audioContent, "file", "ptt.wav");
        form.Add(new StringContent(whisperModel), "model");
        form.Add(new StringContent("zh"), "language");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, ct);
        linked.CancelAfter(20_000);
        using var resp = await _loopbackHttp.PostAsync(LocalVoiceAsrUri, form, linked.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;

        string raw = await resp.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(raw);
        if (doc.RootElement.TryGetProperty("text", out var textEl))
            return (textEl.GetString() ?? string.Empty).Trim();
        return null;
    }

    async Task<LocalAiReactionResult?> IPlaygroundVoiceBackend.QueryReactionAsync(string userText, CancellationToken ct)
    {
        string grammar = ConstrainedJsonDecoderContract.GenerateReactionGbnf(
            SupportedAiMotions, SupportedAiEmotions, maxShortLineChars: 36);
        string fullPrompt =
            "<|im_start|>system\n" +
            "/no_think\n你是活泼可爱的桌面3D伴侣。只输出一行合法JSON，按用户意图精准选择 skillId：挥手=wave_hello，开心跳跃=happy_jump，思考=thinking_chin，休息坐下=sit_edge，跳舞=dance_groove，转身耍帅=spin_hero，连击斩击=dawn_q，破晓大招=dawn_r，平静待机=idle_breath；emotion 从 happy/relaxed/focused/surprised/calm/excited 中选择；shortLine 用不超过28字的自然口语中文回复。<|im_end|>\n" +
            $"<|im_start|>user\n{userText}<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n";

        var reqObj = new
        {
            prompt = fullPrompt,
            n_predict = 128,
            temperature = 0.25,
            grammar,
            stop = new[] { "<|im_end|>" }
        };
        using var content = new StringContent(JsonSerializer.Serialize(reqObj), Encoding.UTF8, "application/json");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, ct);
        linked.CancelAfter(6000);
        using var resp = await _loopbackHttp.PostAsync(LocalT20CompletionUri, content, linked.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;

        string raw = await resp.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(raw);
        string generated = doc.RootElement.TryGetProperty("content", out var cEl) ? (cEl.GetString() ?? string.Empty).Trim() : string.Empty;
        int braceStart = generated.IndexOf('{');
        int braceEnd = generated.LastIndexOf('}');
        if (braceStart < 0 || braceEnd <= braceStart) return null;

        string jsonSlice = generated[braceStart..(braceEnd + 1)];
        var validated = ConstrainedJsonDecoderContract.ValidateConstrainedOutput(
            jsonSlice, SupportedAiMotions, SupportedAiEmotions, maxShortLineChars: 48);
        if (validated.IsValid && validated.Payload is not null)
            return new LocalAiReactionResult(validated.Payload.SkillId, validated.Payload.Emotion, validated.Payload.ShortLine);
        return null;
    }

    async Task<byte[]?> IPlaygroundVoiceBackend.SynthesizeTtsAsync(string replyText, string kokoroVoice, CancellationToken ct)
    {
        var payload = new { text = replyText, engine = "kokoro", voice = kokoroVoice, lang = "zh-cn", speed = 1.05 };
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, ct);
        linked.CancelAfter(15_000);
        using var resp = await _loopbackHttp.PostAsync(LocalVoiceTtsUri, content, linked.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync(linked.Token).ConfigureAwait(false);
    }

    async Task IPlaygroundVoiceBackend.PlaySpeechWithLipSyncAsync(byte[] wavBytes, Func<bool> shouldContinue, CancellationToken ct)
    {
        if (wavBytes.Length < 44 || IsDisposed || !shouldContinue()) return;

        float[] envelope = ExtractWavRmsEnvelope(wavBytes, stepMs: 40);
        if (envelope.Length == 0 || !shouldContinue()) return;

        StopSpeechPlaybackInternal();
        if (!shouldContinue()) return;

        var ms = new MemoryStream(wavBytes, writable: false);
        var player = new SoundPlayer(ms);
        lock (_audioGate)
        {
            if (IsDisposed || !shouldContinue())
            {
                player.Dispose();
                ms.Dispose();
                return;
            }
            _activeWavStream = ms;
            _activeSoundPlayer = player;
            player.Play();
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, ct);
        try
        {
            foreach (float level in envelope)
            {
                if (IsDisposed || linked.IsCancellationRequested || !shouldContinue())
                {
                    StopSpeechPlaybackInternal();
                    return;
                }
                var backend = _stageBackend;
                if (backend is { IsReady: true })
                {
                    var pkt = new Gpu3DStatePacket { Zoom = 1f, EnergyPulse = level, SmileDelta = 0.25f };
                    backend.PushState(in pkt);
                }
                await Task.Delay(40, linked.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            StopSpeechPlaybackInternal();
            return;
        }

        var bEnd = _stageBackend;
        if (!IsDisposed && bEnd is { IsReady: true })
        {
            var calm = new Gpu3DStatePacket { Zoom = 1f, EnergyPulse = 0f, SmileDelta = 0.1f };
            bEnd.PushState(in calm);
        }
    }

    void IPlaygroundVoiceBackend.StopSpeechPlayback() => StopSpeechPlaybackInternal();

    Task IPlaygroundVoiceBackend.SendStageMotionAsync(string motionId, string emotion, string logMessage, CancellationToken ct)
    {
        if (IsDisposed || ct.IsCancellationRequested) return Task.CompletedTask;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DispatchUi(async () =>
        {
            try
            {
                if (!IsDisposed && !ct.IsCancellationRequested && !_meetingHidden && !_voiceInteraction.IsInMeetingMode)
                    await SendStageCommandAsync(motionId, cancel: false, logMessage, emotion).ConfigureAwait(true);
            }
            catch { }
            finally { tcs.TrySetResult(); }
        });
        return tcs.Task;
    }

    Task IPlaygroundVoiceBackend.SendStageCancelAsync(string reason, CancellationToken ct)
    {
        if (IsDisposed) return Task.CompletedTask;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DispatchUi(async () =>
        {
            try
            {
                var backend = _stageBackend;
                if (!IsDisposed && backend is { IsReady: true })
                {
                    await SendStageCommandAsync("dawn_r", cancel: true, $"已取消演出与声音（{reason}），平滑过渡回静息微风。").ConfigureAwait(true);
                }
                else
                {
                    SetStatusLog($"已取消所有语音与动作任务（{reason}）。");
                }
            }
            catch { }
            finally { tcs.TrySetResult(); }
        });
        return tcs.Task;
    }

    void IPlaygroundVoiceBackend.OnServiceStatusUpdated(LocalAiServiceProbeResult probe)
    {
        DispatchUi(() =>
        {
            string t20Text = probe.T20Online ? "🟢 T-20 Qwen3 (:8081) 在线" : "⚪ T-20 (:8081) 未启动（走离线规则兜底）";
            string whisperLabel = probe.WhisperModel.Contains("turbo", StringComparison.OrdinalIgnoreCase) ? "Whisper-Turbo" : "Whisper-Small";
            string voiceText = probe.VoiceOnline ? $"🟢 P5 {whisperLabel}+Kokoro (:8191 · {probe.KokoroZhVoice}) 在线" : "⚪ P5 语音服务 (:8191) 未启动";
            _localAiStatusLbl.Text = $"{t20Text}  |  {voiceText}";
        });
    }

    void IPlaygroundVoiceBackend.OnTranscriptRecognized(string text, long asrElapsedMs)
    {
        DispatchUi(() =>
        {
            _chatInputBox.Text = text;
            SetStatusLog($"🎙 Whisper 离线识别完成（{asrElapsedMs}ms）：「{text}」");
        });
    }

    void IPlaygroundVoiceBackend.OnReplyStatusUpdated(string text)
    {
        DispatchUi(() => _chatReplyLbl.Text = text);
    }

    void IPlaygroundVoiceBackend.OnLogMessage(string text)
    {
        DispatchUi(() => SetStatusLog(text));
    }

    void IPlaygroundVoiceBackend.OnRecordingUiStateChanged(bool isRecording, bool isTranscribing)
    {
        DispatchUi(() =>
        {
            if (isRecording)
            {
                _btnVoicePtt.Enabled = true;
                _micUiTimer.Start();
                UpdateVoiceRecordingUi();
            }
            else if (isTranscribing)
            {
                _micUiTimer.Stop();
                _btnVoicePtt.Enabled = false;
                _btnVoicePtt.IsDanger = false;
                _btnVoicePtt.IsPrimary = true;
                _btnVoicePtt.Text = "⏳ 本地 Whisper 语音识别中…";
            }
            else
            {
                _micUiTimer.Stop();
                _btnVoicePtt.Enabled = true;
                ResetVoiceButtonToIdle();
            }
        });
    }

    private async Task<(bool Online, string ZhVoice, string WhisperModel)> ProbeVoiceEndpointAsync(CancellationToken ct)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, ct);
            linked.CancelAfter(1500);
            using var resp = await _loopbackHttp.GetAsync(LocalVoiceHealthUri, linked.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (false, "zf_xiaoxiao", "faster-whisper-small");
            string body = await resp.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            bool hasV11Zh = doc.RootElement.TryGetProperty("kokoro_v1_1_zh", out var v11) && v11.ValueKind == JsonValueKind.True;
            bool hasTurbo = doc.RootElement.TryGetProperty("whisper_turbo", out var wt) && wt.ValueKind == JsonValueKind.True;
            return (true, hasV11Zh ? "zf_001" : "zf_xiaoxiao", hasTurbo ? "faster-whisper-large-v3-turbo" : "faster-whisper-small");
        }
        catch
        {
            return (false, "zf_xiaoxiao", "faster-whisper-small");
        }
    }

    private async Task<bool> ProbeEndpointAsync(Uri uri, CancellationToken ct)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, ct);
            linked.CancelAfter(1200);
            using var resp = await _loopbackHttp.GetAsync(uri, linked.Token).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private void UpdateVoiceRecordingUi()
    {
        if (IsDisposed || !_micRecorder.IsRecording) return;
        double sec = _micRecorder.ElapsedSeconds;
        int bars = Math.Clamp((int)Math.Round(_micRecorder.LastLevel * 6), 0, 6);
        string meter = new string('█', bars) + new string('░', 6 - bars);
        _btnVoicePtt.IsDanger = true;
        _btnVoicePtt.IsPrimary = false;
        _btnVoicePtt.Text = $"⏹ 停止并发送 ({sec:F1}s · {meter})";
    }

    private void ResetVoiceButtonToIdle()
    {
        if (IsDisposed) return;
        _btnVoicePtt.IsDanger = false;
        _btnVoicePtt.IsPrimary = true;
        _btnVoicePtt.Text = "🎙 点击开始说话（再点发送 / 按住 F2）";
    }

    private void StopSpeechPlaybackInternal()
    {
        SoundPlayer? oldPlayer;
        MemoryStream? oldStream;
        lock (_audioGate)
        {
            oldPlayer = _activeSoundPlayer;
            oldStream = _activeWavStream;
            _activeSoundPlayer = null;
            _activeWavStream = null;
        }
        try { oldPlayer?.Stop(); oldPlayer?.Dispose(); } catch { }
        try { oldStream?.Dispose(); } catch { }

        var backend = _stageBackend;
        if (!IsDisposed && backend is { IsReady: true })
        {
            var calm = new Gpu3DStatePacket { Zoom = 1f, EnergyPulse = 0f, SmileDelta = 0.08f };
            backend.PushState(in calm);
        }
    }

    private static float[] ExtractWavRmsEnvelope(byte[] wav, int stepMs)
    {
        if (wav.Length < 44 || wav[0] != 'R' || wav[1] != 'I' || wav[2] != 'F' || wav[3] != 'F')
            return [];

        int numChannels = Math.Clamp(BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22, 2)), (short)1, (short)8);
        int sampleRate = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24, 4));
        int bitsPerSample = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34, 2));
        if (sampleRate < 8000 || sampleRate > 96000 || bitsPerSample != 16)
            return [];

        int dataOffset = 12;
        int dataLength = 0;
        while (dataOffset + 8 <= wav.Length)
        {
            int chunkLen = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(dataOffset + 4, 4));
            if (wav[dataOffset] == 'd' && wav[dataOffset + 1] == 'a' && wav[dataOffset + 2] == 't' && wav[dataOffset + 3] == 'a')
            {
                dataOffset += 8;
                dataLength = Math.Min(chunkLen, wav.Length - dataOffset);
                break;
            }
            int paddedLen = Math.Max(0, chunkLen);
            if ((paddedLen & 1) == 1) paddedLen++;
            dataOffset += 8 + paddedLen;
        }
        if (dataLength <= 0) return [];

        int samplesPerStep = Math.Max(1, sampleRate * numChannels * stepMs / 1000);
        int totalSamples = dataLength / 2;
        int frames = Math.Min(300, Math.Max(1, totalSamples / samplesPerStep));
        var env = new float[frames];
        for (int f = 0; f < frames; f++)
        {
            int start = f * samplesPerStep;
            int end = Math.Min(totalSamples, start + samplesPerStep);
            double sumSq = 0;
            for (int s = start; s < end; s++)
            {
                short sample = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(dataOffset + s * 2, 2));
                double norm = sample / 32768.0;
                sumSq += norm * norm;
            }
            double rms = Math.Sqrt(sumSq / Math.Max(1, end - start));
            env[f] = (float)Math.Clamp(rms * 5.5, 0.0, 1.0);
        }
        return env;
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
                    double fpsApprox = tel.GpuFrameMsP95 > 0.5 ? Math.Round(1000.0 / tel.GpuFrameMsP95, 1) : 0;
                    _telemetryLbl.Text =
                        $"GPU：{ready?.Renderer ?? "N/A"} | 硬加速={(ready?.IsSwiftShader == true ? "否(SwiftShader)" : "是")} | 路径={backend.DisplayPath}\r\n" +
                        $"帧节拍 P95={tel.GpuFrameMsP95:F2} ms（≈{fpsApprox:F0} FPS）| JS CPU P95={tel.CpuFrameMsP95:F2} ms | StageHost={tel.PrivateWorkingSetMb:F1} MiB（{tel.ProcessCount} 进程）\r\n" +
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
        try { _cts.Cancel(); } catch { }
        try { _telemetryTimer.Stop(); _telemetryTimer.Dispose(); } catch { }
        try { _micUiTimer.Stop(); _micUiTimer.Dispose(); } catch { }
        try { _voiceInteraction.Dispose(); } catch { }
        try { _micRecorder.Dispose(); } catch { }
        StopSpeechPlaybackInternal();
        try { _controlCenterForm?.Close(); _controlCenterForm?.Dispose(); } catch { }
        try { _forgeForm?.Close(); _forgeForm?.Dispose(); } catch { }
        DisposeStageBackend();
        try { _runtime.Dispose(); } catch { }
        try { _loopbackHttp.Dispose(); } catch { }
        try { _cts.Dispose(); } catch { }

        // Brief retry wait so Windows releases WebView2 lock handles cleanly on exit
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                if (!Directory.Exists(_sandboxRoot)) break;
                Directory.Delete(_sandboxRoot, recursive: true);
                break;
            }
            catch
            {
                Thread.Sleep(120);
            }
        }
    }
}
