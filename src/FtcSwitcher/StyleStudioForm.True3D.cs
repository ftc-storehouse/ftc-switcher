using System.Diagnostics;
using System.Drawing.Drawing2D;
using FtcSwitcher.True3D;

namespace FtcSwitcher;

/// <summary>
/// Flagship True 3D VRM/GLB Model Studio Tab (`❖ 真 3D 模型`) inside StyleStudioForm.
/// Embeds a zero-IPC, in-process dedicated-GPU-thread Direct3D 11 + DirectComposition native WS_CHILD
/// viewport directly inside `_liveStage` for locked display-VSync (100-360Hz) 360° drag/orbit,
/// wheel zoom, instant BlendShape sculpting, and 24+ 3D wings/weapons/halos quota artifacts!
/// </summary>
internal sealed partial class StyleStudioForm
{
    private static readonly string[] True3DSubTabLabels = ["模型与搭配", "笑容与表情", "神环与武器", "⚡ 动作与演武", "材质与交互"];

    private Panel _true3DTopBar = null!;
    private Panel _true3DSubTabRow = null!;
    private ScrollStagePanel _rightTrue3DScroll = null!;
    private UiCanvasPanel _true3DStageHost = null!;
    private ModernRoundedButton _true3DImportBtn = null!;
    private ModernRoundedButton _true3DAutoSpinBtn = null!;
    private readonly List<ModernRoundedButton> _true3DSubTabBtns = [];
    private readonly List<ModernRoundedButton> _true3DViewBtns = [];
    private readonly List<Action> _true3DRefreshers = [];
    private readonly List<Control> _true3DThemedControls = [];
    private Label _true3DStatusHint = null!;

    private int _true3DSubTabIndex;
    private True3DArtifactCategory _true3DArtifactCat = True3DArtifactCategory.All;

    // Zero-IPC in-process dedicated GPU render thread viewport (only alive while on True 3D tab!)
    private True3DLiveViewport? _studioLiveViewport;
    private Bitmap? _true3DStageSnapshot; // Optional test-only snapshot for headless DrawToBitmap verification

    // 360° Left-Drag Orbit Input Tracking (all smoothing & inertia runs natively inside True3DLiveViewport GPU thread!)
    private bool _stageOrbitDragging;
    private Point _stageOrbitLastPt;
    private long _stageOrbitLastTicks;
    private bool _stageAutoSpin;

    private True3DAvatarConfig EnsureTrue3DConfig()
    {
        _recipe.PortraitId = null;
        _recipe.True3D ??= True3DCatalog.BuildPresets()[0].True3D!;
        _recipe.True3D.Enabled = true;
        if (string.IsNullOrWhiteSpace(_recipe.True3D.ExternalModelPath))
        {
            var models = True3DModelLibrary.ListAllModels(_appDataOverride);
            if (models.Count > 0) _recipe.True3D.ExternalModelPath = models[0].Id;
        }
        return _recipe.True3D;
    }

    private void BuildRightTrue3DPane(int x, int y, int w, int h)
    {
        // 1. Prominent Import .vrm/.glb + Quick Camera View Bar
        int topH = S(62);
        _true3DTopBar = new Panel
        {
            Bounds = new Rectangle(x, y, w, topH),
            BackColor = Palette.Surface
        };

        int importW = S(172), spinW = S(84), btnH = S(28);
        _true3DImportBtn = MakeFlatButton("+ 导入 .vrm / .glb 模型", primary: true);
        _true3DImportBtn.Bounds = new Rectangle(0, 0, importW, btnH);
        _true3DImportBtn.Font = UiPaintCache.PixelFont(11.6, true, DeviceDpi);
        _true3DImportBtn.Click += (_, _) => ImportExternalTrue3DModelDialog();

        _true3DAutoSpinBtn = MakeFlatButton("↻ 自动巡展");
        _true3DAutoSpinBtn.Bounds = new Rectangle(w - spinW, 0, spinW, btnH);
        _true3DAutoSpinBtn.Font = UiPaintCache.PixelFont(11.2, false, DeviceDpi);
        _true3DAutoSpinBtn.Click += (_, _) =>
        {
            _stageAutoSpin = !_stageAutoSpin;
            StyleToggleButton(_true3DAutoSpinBtn, _stageAutoSpin);
            _studioLiveViewport?.SetAutoSpin(_stageAutoSpin);
        };

        _true3DStatusHint = new Label
        {
            Text = "支持直接拖入 .vrm/.glb · 免费下载：VRoid Studio / Hub / CC0 / 模之屋",
            Font = UiPaintCache.PixelFont(11.2, false, DeviceDpi),
            ForeColor = Palette.TextSecondary,
            BackColor = Palette.Surface,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Bounds = new Rectangle(importW + S(8), 0, Math.Max(S(120), _true3DAutoSpinBtn.Left - importW - S(14)), btnH)
        };

        // Row 2: Quick Framing (半身 / 全身 / 特写) + Quick 360° Angles (正脸 / 45° / 90° / 背面)
        (string Label, Action Act)[] views =
        [
            ("半身像", () => SetTrue3DFraming(0)),
            ("全身像", () => SetTrue3DFraming(1)),
            ("面部特写", () => SetTrue3DFraming(2)),
            ("正脸 0°", () => SnapStudioOrbit(0f, 4f)),
            ("侧颜 45°", () => SnapStudioOrbit(42f, 5f)),
            ("侧面 90°", () => SnapStudioOrbit(90f, 4f)),
            ("背面 180°", () => SnapStudioOrbit(180f, 6f))
        ];
        int vGap = S(5), vw = (w - vGap * (views.Length - 1)) / views.Length;
        for (int i = 0; i < views.Length; i++)
        {
            var act = views[i].Act;
            var btn = MakeFlatButton(views[i].Label);
            btn.Bounds = new Rectangle(i * (vw + vGap), S(33), i == views.Length - 1 ? (w - i * (vw + vGap)) : vw, S(25));
            btn.Font = UiPaintCache.PixelFont(11.0, i < 3, DeviceDpi);
            btn.Click += (_, _) => act();
            _true3DViewBtns.Add(btn);
            _true3DTopBar.Controls.Add(btn);
        }

        _true3DTopBar.Controls.AddRange([_true3DImportBtn, _true3DStatusHint, _true3DAutoSpinBtn]);
        Controls.Add(_true3DTopBar);

        // 2. 4 Clean Sculpting / Artifact / Material Sub-Tabs
        int subY = y + topH + S(4), subH = S(29);
        _true3DSubTabRow = new Panel
        {
            Bounds = new Rectangle(x, subY, w, subH),
            BackColor = Palette.Surface
        };
        int sGap = S(6), sbw = (w - sGap * (True3DSubTabLabels.Length - 1)) / True3DSubTabLabels.Length;
        for (int i = 0; i < True3DSubTabLabels.Length; i++)
        {
            int idx = i;
            var btn = MakeFlatButton(True3DSubTabLabels[i]);
            btn.Bounds = new Rectangle(i * (sbw + sGap), 0, i == True3DSubTabLabels.Length - 1 ? (w - i * (sbw + sGap)) : sbw, subH);
            btn.Font = UiPaintCache.PixelFont(11.5, true, DeviceDpi);
            btn.Click += (_, _) => SelectTrue3DSubTab(idx);
            _true3DSubTabBtns.Add(btn);
            _true3DSubTabRow.Controls.Add(btn);
        }
        Controls.Add(_true3DSubTabRow);

        // 3. Scrollable Content Pane
        int scrollY = subY + subH + S(6);
        _rightTrue3DScroll = new ScrollStagePanel
        {
            Bounds = new Rectangle(x, scrollY, w, Math.Max(S(180), y + h - scrollY)),
            AutoScroll = true,
            BackColor = Palette.Surface
        };
        Controls.Add(_rightTrue3DScroll);

        // Enable drag-and-drop of .vrm / .glb models AND .vrma / .vmd / .bvh mocap files right onto StyleStudioForm!
        AllowDrop = true;
        DragEnter += (_, e) =>
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true
                && e.Data.GetData(DataFormats.FileDrop) is string[] files
                && files.Any(f => True3DModelLibrary.IsSupportedModelFile(f) || VrmaVmdMotionLoader.IsSupportedMotionFile(f)))
                e.Effect = DragDropEffects.Copy;
        };
        DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files)
            {
                var firstModel = files.FirstOrDefault(True3DModelLibrary.IsSupportedModelFile);
                if (!string.IsNullOrWhiteSpace(firstModel))
                {
                    ImportAndActivateExternalModel(firstModel);
                    return;
                }
                var firstMotion = files.FirstOrDefault(VrmaVmdMotionLoader.IsSupportedMotionFile);
                if (!string.IsNullOrWhiteSpace(firstMotion))
                    ImportAndPlayMotionFile(firstMotion);
            }
        };

        // Native WS_CHILD DirectComposition host control mounted directly inside _liveStage (0ms move/resize/clip sync!)
        _true3DStageHost = new UiCanvasPanel
        {
            Bounds = GetTrue3DChildStageBounds(),
            Cursor = Cursors.Hand,
            Visible = false,
            BackColor = Palette.Surface
        };
        _true3DStageHost.Paint += (_, e) =>
        {
            PaintStudioStageBackdrop(e.Graphics, _liveStage.ClientRectangle, -_true3DStageHost.Left, -_true3DStageHost.Top);
            // Draw optional test snapshot ONLY when live GPU viewport is not active (zero ghosting during live 360° orbit!)
            if (_studioLiveViewport is null && _true3DStageSnapshot is not null)
            {
                float sc = MathF.Min(_true3DStageHost.Width / (float)_true3DStageSnapshot.Width, _true3DStageHost.Height / (float)_true3DStageSnapshot.Height);
                float dw = _true3DStageSnapshot.Width * sc, dh = _true3DStageSnapshot.Height * sc;
                e.Graphics.DrawImage(_true3DStageSnapshot, (_true3DStageHost.Width - dw) / 2f, (_true3DStageHost.Height - dh) / 2f, dw, dh);
            }
        };
        _true3DStageHost.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            var parentPt = new Point(e.X + _true3DStageHost.Left, e.Y + _true3DStageHost.Top);
            if (_stageExportPngRect.Contains(parentPt)) { ExportAvatarPng(); return; }
            BeginTrue3DStageDrag(_true3DStageHost, e.Location);
        };
        _true3DStageHost.MouseMove += (_, e) => UpdateTrue3DStageDrag(e.Location);
        _true3DStageHost.MouseUp += (_, e) => { if (e.Button == MouseButtons.Left) EndTrue3DStageDrag(_true3DStageHost); };
        _true3DStageHost.MouseWheel += (_, e) =>
        {
            if (!IsTrue3DStageMode()) return;
            _studioLiveViewport?.AddZoomDelta(e.Delta > 0 ? 0.14f : -0.14f);
        };
        _true3DStageHost.MouseDoubleClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || !IsTrue3DStageMode()) return;
            _studioLiveViewport?.SnapOrbit(12f, 4f, zoom: 1.0f, smileBounce: 38f);
        };
        _liveStage.Controls.Add(_true3DStageHost);

        // Keep DirectComposition viewport sized & paused cleanly when form resizes / hides
        SizeChanged += (_, _) => SyncStudioGpuBounds();
        VisibleChanged += (_, _) => SyncStudioGpuBounds();

        // Fallback wheel & double-click hooks on _liveStage outer rim
        _liveStage.MouseWheel += (_, e) =>
        {
            if (!IsTrue3DStageMode()) return;
            _studioLiveViewport?.AddZoomDelta(e.Delta > 0 ? 0.14f : -0.14f);
        };
        _liveStage.MouseDoubleClick += (_, _) =>
        {
            if (!IsTrue3DStageMode()) return;
            _studioLiveViewport?.SnapOrbit(12f, 4f, zoom: 1.0f, smileBounce: 38f);
        };
    }

    private Rectangle GetTrue3DChildStageBounds()
    {
        if (_liveStage is null) return new Rectangle(6, 33, 272, 185);
        int topPad = S(33), botPad = S(24);
        return new Rectangle(S(6), topPad, Math.Max(64, _liveStage.Width - S(12)), Math.Max(64, _liveStage.Height - topPad - botPad));
    }

    private bool IsTrue3DStageMode() => _mainTabIndex == 4 || (_hoverPreviewRecipe ?? _recipe).IsTrue3D;

    private void OnEnterTrue3DTab()
    {
        if (!_recipe.IsTrue3D)
        {
            PushUndoSnapshot();
            var curName = _recipe.Name;
            EnsureTrue3DConfig();
            if (string.IsNullOrWhiteSpace(curName) || curName == "三刀流剑士(索隆)")
                _recipe.Name = "千駄谷 篠 · 圣光六翼";
            ApplyRecipeMutation(commitImmediately: true);
            SyncCodeBoxAndName();
        }
        UpdateTrue3DSubTabButtons();
        RebuildTrue3DSubTab();
        if (_true3DStageHost is not null)
        {
            _true3DStageHost.Bounds = GetTrue3DChildStageBounds();
            _true3DStageHost.Visible = true;
        }
        if (Visible && IsHandleCreated)
            EnsureStudioLiveViewport();
        _liveStage.Invalidate();
    }

    private void OnLeaveTrue3DTab()
    {
        _stageAutoSpin = false;
        StyleToggleButton(_true3DAutoSpinBtn, false);
        if (_true3DStageHost is not null) _true3DStageHost.Visible = false;
        DisposeStudioGpuHost();
    }

    private void SelectTrue3DSubTab(int idx)
    {
        idx = Math.Clamp(idx, 0, True3DSubTabLabels.Length - 1);
        _true3DSubTabIndex = idx;
        UpdateTrue3DSubTabButtons();
        RebuildTrue3DSubTab();
    }

    internal void SelectTrue3DSubTabForTest(int idx) => SelectTrue3DSubTab(idx);

    internal void SetTrue3DStageSnapshotForTest(Bitmap bmp)
    {
        DisposeStudioGpuHost();
        var old = _true3DStageSnapshot;
        _true3DStageSnapshot = (Bitmap)bmp.Clone();
        old?.Dispose();
        _true3DStageHost?.Invalidate();
        _liveStage?.Invalidate();
    }

    private void UpdateTrue3DSubTabButtons()
    {
        for (int i = 0; i < _true3DSubTabBtns.Count; i++)
            StyleToggleButton(_true3DSubTabBtns[i], i == _true3DSubTabIndex);
        int fr = _recipe.True3D?.CameraFraming ?? 0;
        for (int i = 0; i < Math.Min(3, _true3DViewBtns.Count); i++)
            StyleToggleButton(_true3DViewBtns[i], i == fr);
        for (int i = 3; i < _true3DViewBtns.Count; i++)
            StyleToggleButton(_true3DViewBtns[i], false);
        StyleToggleButton(_true3DImportBtn, true);
        StyleToggleButton(_true3DAutoSpinBtn, _stageAutoSpin);
    }

    private void SetTrue3DFraming(int framing)
    {
        PushUndoSnapshot();
        var cfg = EnsureTrue3DConfig();
        cfg.CameraFraming = Math.Clamp(framing, 0, 2);
        var (yaw, pitch, _) = _studioLiveViewport?.GetCurrentAngles() ?? (cfg.SavedYawDeg, cfg.SavedPitchDeg, 1.0f);
        _studioLiveViewport?.SnapOrbit(yaw, pitch, zoom: 1.0f);
        UpdateTrue3DSubTabButtons();
        NotifyTrue3DRecipeEdited(commitImmediately: true);
    }

    private void SnapStudioOrbit(float yawDeg, float pitchDeg)
    {
        if (_recipe.True3D is not null)
        {
            _recipe.True3D.SavedYawDeg = yawDeg;
            _recipe.True3D.SavedPitchDeg = pitchDeg;
        }
        _studioLiveViewport?.SnapOrbit(yawDeg, pitchDeg);
    }

    private void ImportExternalTrue3DModelDialog()
    {
        using var ofd = new OpenFileDialog
        {
            Title = "导入标准 3D 动漫模型 (.vrm / .glb)",
            Filter = "3D 动漫模型 (*.vrm;*.glb)|*.vrm;*.glb|VRM 模型 (*.vrm)|*.vrm|glTF 二进制 (*.glb)|*.glb",
            CheckFileExists = true
        };
        if (ofd.ShowDialog(this) == DialogResult.OK)
            ImportAndActivateExternalModel(ofd.FileName);
    }

    private void ImportAndActivateExternalModel(string filePath)
    {
        if (!True3DModelLibrary.TryImportModelFile(filePath, out var importedPath, out var err, _appDataOverride))
        {
            SetCodeStatus(err, isError: true);
            return;
        }
        PushUndoSnapshot();
        var cfg = EnsureTrue3DConfig();
        cfg.ExternalModelPath = importedPath;
        _recipe.Name = Path.GetFileNameWithoutExtension(importedPath);
        if (_mainTabIndex != 4) SelectMainTab(4);
        SyncCodeBoxAndName();
        NotifyTrue3DRecipeEdited(commitImmediately: true);
        if (_true3DSubTabIndex == 0) RebuildTrue3DSubTab();
        SetCodeStatus($"★ 已导入 3D 模型「{_recipe.Name}」，左键拖动可 360° 自由旋转！", isError: false);
    }

    private void NotifyTrue3DRecipeEdited(bool commitImmediately)
    {
        _recipe.Clamp();

        // Instant lock-free push to dedicated GPU render thread (<0.01ms, ZERO disk/IPC/WinForms stall!)
        if (_studioLiveViewport is not null)
            _studioLiveViewport.SetRecipe(_recipe);
        else if (_mainTabIndex == 4 && Visible && IsHandleCreated)
            EnsureStudioLiveViewport();

        // During rapid slider dragging (commitImmediately == false), skip settings.json disk I/O and Base64 look-code encoding!
        if (!commitImmediately) return;

        ApplyRecipeMutation(commitImmediately: true);
        SyncCodeBoxOnly();

        // Only refresh static PNG cache in background if user explicitly enabled Low-RAM Static Mode;
        // otherwise ModeBadgeForm updates its live in-process GPU viewport directly in <1ms via _onStyleChanged!
        if (_settings.True3DLowRamStaticMode && _recipe.IsTrue3D)
        {
            True3DStaticCache.RequestBackgroundRefresh(_recipe, 112, _recipe.True3D!.SavedYawDeg, _recipe.True3D.SavedPitchDeg, 0.86f, _appDataOverride, () =>
            {
                try { if (!IsDisposed && IsHandleCreated) BeginInvoke(_onStyleChanged); } catch { }
            });
        }
    }

    // ==================== Left Stage 360° Orbit Mouse Hooks (Zero-Latency Lock-Free!) ====================

    private void BeginTrue3DStageDrag(Control targetCtrl, Point pt)
    {
        _stageOrbitDragging = true;
        _stageOrbitLastPt = pt;
        _stageOrbitLastTicks = Stopwatch.GetTimestamp();
        _stageAutoSpin = false;
        StyleToggleButton(_true3DAutoSpinBtn, false);
        targetCtrl.Capture = true;
        targetCtrl.Cursor = Cursors.SizeWE;
        _studioLiveViewport?.BeginOrbitDrag();
    }

    private void UpdateTrue3DStageDrag(Point pt)
    {
        if (!_stageOrbitDragging) return;
        int dx = pt.X - _stageOrbitLastPt.X;
        int dy = pt.Y - _stageOrbitLastPt.Y;
        if (dx == 0 && dy == 0) return;
        long nowTicks = Stopwatch.GetTimestamp();
        float dtSec = Math.Clamp((float)((nowTicks - _stageOrbitLastTicks) / (double)Stopwatch.Frequency), 0.002f, 0.05f);
        _stageOrbitLastPt = pt;
        _stageOrbitLastTicks = nowTicks;

        float dYaw = dx * 0.85f;
        float dPitch = dy * 0.45f;
        _studioLiveViewport?.AddOrbitDragDelta(dYaw, dPitch, dYaw / dtSec, dPitch / dtSec);
    }

    private void EndTrue3DStageDrag(Control targetCtrl)
    {
        if (!_stageOrbitDragging) return;
        _stageOrbitDragging = false;
        targetCtrl.Capture = false;
        targetCtrl.Cursor = Cursors.Hand;

        // Let GPU render thread finish silky inertia glide WITHOUT any disk/readback stall!
        // Persist final resting angle cleanly once inertia settles.
        _studioLiveViewport?.EndOrbitDrag((finalYaw, finalPitch) =>
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(() =>
                {
                    if (IsDisposed || _recipe.True3D is null) return;
                    _recipe.True3D.SavedYawDeg = finalYaw;
                    _recipe.True3D.SavedPitchDeg = finalPitch;
                    ApplyRecipeMutation(commitImmediately: true);
                    SyncCodeBoxOnly();
                });
            }
            catch { }
        });
    }

    private bool HandleTrue3DStageMouseDown(MouseEventArgs e)
    {
        if (!IsTrue3DStageMode() || e.Button != MouseButtons.Left) return false;
        if (_stageBgToggleRect.Contains(e.Location) || _stageRingToggleRect.Contains(e.Location) || _stageExportPngRect.Contains(e.Location))
            return false;
        BeginTrue3DStageDrag(_liveStage, e.Location);
        return true;
    }

    private bool HandleTrue3DStageMouseMove(MouseEventArgs e)
    {
        if (!_stageOrbitDragging) return false;
        UpdateTrue3DStageDrag(e.Location);
        return true;
    }

    private bool HandleTrue3DStageMouseUp(MouseEventArgs e)
    {
        if (!_stageOrbitDragging) return false;
        EndTrue3DStageDrag(_liveStage);
        return true;
    }

    private bool StepTrue3DStageMotion(float dt) => false; // All True 3D physics & VSync run natively inside True3DLiveViewport GPU thread!

    // ==================== In-Process Dedicated GPU Viewport Lifecycle ====================

    private void EnsureStudioLiveViewport()
    {
        if (IsDisposed || !IsHandleCreated || _mainTabIndex != 4 || _true3DStageHost is null) return;
        if (_studioLiveViewport is not null)
        {
            SyncStudioGpuBounds();
            return;
        }
        try
        {
            _true3DStageHost.Bounds = GetTrue3DChildStageBounds();
            _true3DStageHost.Visible = true;
            _studioLiveViewport = True3DLiveViewport.CreateForChildControl(_true3DStageHost, _recipe);
            _studioLiveViewport.SetAutoSpin(_stageAutoSpin);
            _studioLiveViewport.SetVisibilityAndSize(Visible && WindowState != FormWindowState.Minimized, _true3DStageHost.Width, _true3DStageHost.Height);
            _true3DStageHost.Invalidate();
        }
        catch { }
    }

    private void SyncStudioGpuBounds()
    {
        if (IsDisposed || !IsHandleCreated || _true3DStageHost is null) return;
        bool show = Visible && WindowState != FormWindowState.Minimized && _mainTabIndex == 4;
        if (_true3DStageHost.Visible != show) _true3DStageHost.Visible = show;
        if (show)
        {
            var r = GetTrue3DChildStageBounds();
            if (_true3DStageHost.Bounds != r) _true3DStageHost.Bounds = r;
            if (_studioLiveViewport is null) EnsureStudioLiveViewport();
            else _studioLiveViewport.SetVisibilityAndSize(true, r.Width, r.Height);
        }
        else
        {
            _studioLiveViewport?.SetVisibilityAndSize(false, _true3DStageHost.Width, _true3DStageHost.Height);
        }
    }

    private void DisposeStudioGpuHost()
    {
        var vp = Interlocked.Exchange(ref _studioLiveViewport, null);
        try { vp?.Dispose(); } catch { }
        var s = Interlocked.Exchange(ref _true3DStageSnapshot, null);
        try { s?.Dispose(); } catch { }
    }

    // ==================== Right Pane Sub-Tab Builders (All Crisp Native GDI ClearType!) ====================

    private void RebuildTrue3DSubTab()
    {
        if (_rightTrue3DScroll is null) return;
        _rightTrue3DScroll.SuspendLayout();
        try
        {
            foreach (Control c in _rightTrue3DScroll.Controls) c.Dispose();
            _rightTrue3DScroll.Controls.Clear();
            _true3DRefreshers.Clear();
            _true3DThemedControls.Clear();

            var cfg = EnsureTrue3DConfig();
            int w = _rightTrue3DScroll.ClientSize.Width - S(18);
            if (w < S(240)) w = _rightTrue3DScroll.Width - S(22);
            int y = S(4);

            switch (_true3DSubTabIndex)
            {
                case 0: y = BuildTrue3DModelsAndPresetsTab(cfg, w, y); break;
                case 1: y = BuildTrue3DExpressionSculptTab(cfg, w, y); break;
                case 2: y = BuildTrue3DArtifactsTab(cfg, w, y); break;
                case 3: y = BuildTrue3DActionAndSkillArenaTab(cfg, w, y); break;
                default: y = BuildTrue3DMaterialAndInteractionTab(cfg, w, y); break;
            }

            _rightTrue3DScroll.AutoScrollMinSize = new Size(0, y + S(16));
        }
        finally
        {
            _rightTrue3DScroll.ResumeLayout(true);
        }
    }

    private int BuildTrue3DModelsAndPresetsTab(True3DAvatarConfig cfg, int w, int y)
    {
        y = AddTrue3DSectionHeader("① 高精 3D 动漫模型库（内置官方 CC0 VRM + 本地拖入模型）", w, y);
        var models = True3DModelLibrary.ListAllModels(_appDataOverride);
        int cols = 2, gap = S(8), cw = (w - gap * (cols - 1)) / cols, ch = S(52);
        for (int i = 0; i < models.Count; i++)
        {
            var entry = models[i];
            int col = i % cols, row = i / cols;
            var card = new UiCanvasPanel
            {
                Bounds = new Rectangle(col * (cw + gap), y + row * (ch + gap), cw, ch),
                Cursor = Cursors.Hand,
                BackColor = Palette.Surface
            };
            bool IsSel() => string.Equals(cfg.ExternalModelPath, entry.Id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(cfg.ExternalModelPath, entry.FilePath, StringComparison.OrdinalIgnoreCase);

            card.Paint += (_, e) => PaintTrue3DSelectableCard(e.Graphics, card.ClientRectangle, entry.DisplayName, entry.Tag, entry.DefaultArtifactPrimaryHex, IsSel());
            card.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                PushUndoSnapshot();
                var c = EnsureTrue3DConfig();
                c.ExternalModelPath = entry.Id;
                _recipe.Name = entry.DisplayName.Split('·')[0].Trim();
                SyncCodeBoxAndName();
                NotifyTrue3DRecipeEdited(commitImmediately: true);
                RefreshTrue3DPaneSelections();
                SetCodeStatus($"★ 已切换高精 3D 模型「{entry.DisplayName}」", isError: false);
            };
            _rightTrue3DScroll.Controls.Add(card);
            _true3DThemedControls.Add(card);
        }
        int rows = (models.Count + cols - 1) / cols;
        y += Math.Max(1, rows) * (ch + gap) + S(8);

        y = AddTrue3DSectionHeader("② 一键套装搭配（模型 + 表情 + 炫酷 3D 背饰/武器）", w, y);
        (string Title, string Sub, string ModelId, True3DArtifactKind Art, string C1, string C2, int Smile, int Open, int Asym, int WinkL, True3DRenderStyle Style)[] sets =
        [
            ("圣光六翼天使 · 甜笑", "千駄谷篠 + 圣光六翼 + 三渲二", "builtin:Sendagaya_Shino.vrm", True3DArtifactKind.SeraphSixWings, "#38BDF8", "#BAE6FD", 45, 0, 0, 0, True3DRenderStyle.GenshinCel),
            ("国风御剑飞剑阵 · 少年", "千駄谷渋 + 10剑剑阵 + 赛博青", "builtin:Sendagaya_Shibu.vrm", True3DArtifactKind.CelestialSwordArray, "#38BDF8", "#2DD4BF", 25, 0, 32, 0, True3DRenderStyle.GenshinCel),
            ("符文能量巨剑 · 机能少女", "维塔 Vita + 刀脊充能巨剑", "builtin:Vita.vrm", True3DArtifactKind.RuneGreatsword, "#F59E0B", "#EF4444", 30, 0, 48, 0, True3DRenderStyle.CyberRim),
            ("高达机械光翼 · 全息蓝", "千駄谷篠 + 机械光翼 + 灿烂笑", "builtin:Sendagaya_Shino.vrm", True3DArtifactKind.MechaEnergyWings, "#06B6D4", "#3B82F6", 82, 35, 0, 0, True3DRenderStyle.CyberRim),
            ("涂山九尾灵火 · 炽焰", "维塔 Vita + 九尾逐根点亮", "builtin:Vita.vrm", True3DArtifactKind.NineTailsFoxAura, "#F97316", "#FDE047", 52, 0, 28, 0, True3DRenderStyle.PvcFigure),
            ("星辉魔法杖 · 单侧坏笑", "千駄谷渋 + 魔力水晶杖 + Wink", "builtin:Sendagaya_Shibu.vrm", True3DArtifactKind.ArcaneStarStaff, "#8B5CF6", "#38BDF8", 40, 8, 78, 100, True3DRenderStyle.PorcelainJade),
            ("敦煌飞天功德轮 · 金耀", "千駄谷篠 + 立体丝带光轮", "builtin:Sendagaya_Shino.vrm", True3DArtifactKind.DunhuangRibbonHalo, "#F59E0B", "#FDE047", 36, 0, 0, 0, True3DRenderStyle.GenshinCel),
            ("西洋六芒星魔法阵 · 暗夜", "维塔 Vita + 紫粉星阵", "builtin:Vita.vrm", True3DArtifactKind.AstralMagicCircle, "#A855F7", "#EC4899", -20, 0, 35, 0, True3DRenderStyle.InkWash3D)
        ];

        for (int i = 0; i < sets.Length; i++)
        {
            var s = sets[i];
            int col = i % cols, row = i / cols;
            var card = new UiCanvasPanel
            {
                Bounds = new Rectangle(col * (cw + gap), y + row * (ch + gap), cw, ch),
                Cursor = Cursors.Hand,
                BackColor = Palette.Surface
            };
            card.Paint += (_, e) => PaintTrue3DSelectableCard(e.Graphics, card.ClientRectangle, s.Title, s.Sub, s.C1,
                cfg.ArtifactKind == s.Art && string.Equals(cfg.ExternalModelPath, s.ModelId, StringComparison.OrdinalIgnoreCase));
            card.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                PushUndoSnapshot();
                var c = EnsureTrue3DConfig();
                c.ExternalModelPath = s.ModelId;
                c.ArtifactKind = s.Art;
                c.ArtifactPrimaryHex = s.C1;
                c.ArtifactSecondaryHex = s.C2;
                c.SmileArc = s.Smile;
                c.MouthOpenness = s.Open;
                c.SmileAsymmetry = s.Asym;
                c.LeftEyeClose = s.WinkL;
                c.RightEyeClose = 0;
                c.RenderStyle = s.Style;
                _recipe.Name = s.Title;
                _recipe.RingHex = s.C1;
                SyncCodeBoxAndName();
                NotifyTrue3DRecipeEdited(commitImmediately: true);
                RefreshTrue3DPaneSelections();
                SetCodeStatus($"★ 已一键套用「{s.Title}」全套 3D 造型！", isError: false);
            };
            _rightTrue3DScroll.Controls.Add(card);
            _true3DThemedControls.Add(card);
        }
        return y + ((sets.Length + cols - 1) / cols) * (ch + gap) + S(8);
    }

    private int BuildTrue3DExpressionSculptTab(True3DAvatarConfig cfg, int w, int y)
    {
        y = AddTrue3DSectionHeader("① 一键微表情预设（驱动模型真实 BlendShape 变形）", w, y);
        (string Name, int Smile, int Open, int Asym, int WL, int WR, int Brow, bool Fang)[] quickMoods =
        [
            ("委屈撇嘴", -85, 0, 0, 0, 0, -35, false),
            ("高冷平静", 0, 0, 0, 0, 0, 8, false),
            ("温柔甜笑", 58, 0, 0, 0, 0, 0, false),
            ("灿烂露齿笑", 95, 55, 0, 0, 0, 0, false),
            ("单侧坏笑 Wink", 42, 8, 85, 100, 0, 14, true)
        ];
        int qGap = S(6), qbw = (w - qGap * (quickMoods.Length - 1)) / quickMoods.Length;
        for (int i = 0; i < quickMoods.Length; i++)
        {
            var m = quickMoods[i];
            var btn = MakeFlatButton(m.Name);
            btn.Bounds = new Rectangle(i * (qbw + qGap), y, i == quickMoods.Length - 1 ? (w - i * (qbw + qGap)) : qbw, S(28));
            btn.Font = UiPaintCache.PixelFont(11.0, false, DeviceDpi);
            btn.Click += (_, _) =>
            {
                PushUndoSnapshot();
                var c = EnsureTrue3DConfig();
                c.SmileArc = m.Smile;
                c.MouthOpenness = m.Open;
                c.SmileAsymmetry = m.Asym;
                c.LeftEyeClose = m.WL;
                c.RightEyeClose = m.WR;
                c.BrowTilt = m.Brow;
                c.MouthOverlay = m.Fang ? True3DMouthOverlay.SingleFang : True3DMouthOverlay.None;
                NotifyTrue3DRecipeEdited(commitImmediately: true);
                RefreshTrue3DPaneSelections();
            };
            _rightTrue3DScroll.Controls.Add(btn);
            _true3DThemedControls.Add(btn);
        }
        y += S(38);

        y = AddTrue3DSectionHeader("② 笑容弧度与唇部连续精调（支持单侧不对称坏笑）", w, y);
        y = AddTrue3DSliderRow(w, y,
            ("笑容弧度（撇嘴 ↔ 甜笑 ↔ 大笑）", -100, 100, 32, "", () => EnsureTrue3DConfig().SmileArc, v => EnsureTrue3DConfig().SmileArc = v),
            ("单侧坏笑不对称（左扬 ↔ 右扬）", -100, 100, 0, "", () => EnsureTrue3DConfig().SmileAsymmetry, v => EnsureTrue3DConfig().SmileAsymmetry = v));
        y = AddTrue3DSliderRow(w, y,
            ("嘴角上扬微调", -50, 50, 15, "", () => EnsureTrue3DConfig().MouthCornerLift, v => EnsureTrue3DConfig().MouthCornerLift = v),
            ("张口露齿度", 0, 100, 0, "%", () => EnsureTrue3DConfig().MouthOpenness, v => EnsureTrue3DConfig().MouthOpenness = v));

        y = AddTrue3DCheckboxRow(w, y,
            ("笑容自动联动弯眼与卧蚕", () => EnsureTrue3DConfig().SmileLinkCheekAndEye, v => EnsureTrue3DConfig().SmileLinkCheekAndEye = v),
            ("开启小虎牙 (VRM Fang)", () => EnsureTrue3DConfig().MouthOverlay == True3DMouthOverlay.SingleFang, v => EnsureTrue3DConfig().MouthOverlay = v ? True3DMouthOverlay.SingleFang : True3DMouthOverlay.None));

        y = AddTrue3DSectionHeader("③ 左右眼独立 Wink 与眉眼情绪", w, y);
        y = AddTrue3DSliderRow(w, y,
            ("左眼闭合 / 独立 Wink", 0, 100, 0, "%", () => EnsureTrue3DConfig().LeftEyeClose, v => EnsureTrue3DConfig().LeftEyeClose = v),
            ("右眼闭合 / 独立 Wink", 0, 100, 0, "%", () => EnsureTrue3DConfig().RightEyeClose, v => EnsureTrue3DConfig().RightEyeClose = v));
        y = AddTrue3DSliderRow(w, y,
            ("眉眼情绪（委屈 ↔ 英气）", -45, 45, 0, "°", () => EnsureTrue3DConfig().BrowTilt, v => EnsureTrue3DConfig().BrowTilt = v),
            ("星光高光眼开关", 0, 1, 0, "", () => EnsureTrue3DConfig().EyeHighlight == True3DEyeHighlightStyle.SparkleCross ? 1 : 0,
                v => EnsureTrue3DConfig().EyeHighlight = v > 0 ? True3DEyeHighlightStyle.SparkleCross : True3DEyeHighlightStyle.TwinStar));

        return y + S(6);
    }

    private int BuildTrue3DArtifactsTab(True3DAvatarConfig cfg, int w, int y)
    {
        y = AddTrue3DSectionHeader("① 炫酷 3D 背饰与武器额度载体（实时映射 AI 剩余额度 0%→100%）", w, y);

        // Category pills
        int cGap = S(5), cbw = (w - cGap * (True3DCatalog.ArtifactCategories.Length - 1)) / True3DCatalog.ArtifactCategories.Length;
        for (int i = 0; i < True3DCatalog.ArtifactCategories.Length; i++)
        {
            var cat = True3DCatalog.ArtifactCategories[i];
            var btn = MakeFlatButton(cat.Label);
            btn.Bounds = new Rectangle(i * (cbw + cGap), y, i == True3DCatalog.ArtifactCategories.Length - 1 ? (w - i * (cbw + cGap)) : cbw, S(25));
            btn.Font = UiPaintCache.PixelFont(11.0, cat.Category == _true3DArtifactCat, DeviceDpi);
            StyleToggleButton(btn, cat.Category == _true3DArtifactCat);
            btn.Click += (_, _) => { _true3DArtifactCat = cat.Category; RebuildTrue3DSubTab(); };
            _rightTrue3DScroll.Controls.Add(btn);
            _true3DThemedControls.Add(btn);
        }
        y += S(32);

        // Filtered artifact cards (+ None option)
        var list = new List<True3DArtifactMeta>();
        if (_true3DArtifactCat == True3DArtifactCategory.All)
            list.Add(new(True3DArtifactKind.None, "无背饰（纯 3D 角色）", "仅展示纯粹 3D 动漫人物建模", True3DArtifactCategory.All, "#94A3B8", "#64748B"));
        list.AddRange(True3DCatalog.Artifacts.Where(a => _true3DArtifactCat == True3DArtifactCategory.All || a.Category == _true3DArtifactCat));

        int cols = 2, gap = S(7), cw = (w - gap * (cols - 1)) / cols, ch = S(48);
        for (int i = 0; i < list.Count; i++)
        {
            var art = list[i];
            int col = i % cols, row = i / cols;
            var card = new UiCanvasPanel
            {
                Bounds = new Rectangle(col * (cw + gap), y + row * (ch + gap), cw, ch),
                Cursor = Cursors.Hand,
                BackColor = Palette.Surface
            };
            card.Paint += (_, e) => PaintTrue3DSelectableCard(e.Graphics, card.ClientRectangle, art.Name, art.ShortDesc, art.DefaultPrimaryHex, cfg.ArtifactKind == art.Kind);
            card.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                PushUndoSnapshot();
                var c = EnsureTrue3DConfig();
                c.ArtifactKind = art.Kind;
                if (art.Kind != True3DArtifactKind.None)
                {
                    c.ArtifactPrimaryHex = art.DefaultPrimaryHex;
                    c.ArtifactSecondaryHex = art.DefaultSecondaryHex;
                    _recipe.RingHex = art.DefaultPrimaryHex;
                }
                NotifyTrue3DRecipeEdited(commitImmediately: true);
                RefreshTrue3DPaneSelections();
                SetCodeStatus($"★ 已装备 3D 额度载体「{art.Name}」", isError: false);
            };
            _rightTrue3DScroll.Controls.Add(card);
            _true3DThemedControls.Add(card);
        }
        y += ((list.Count + cols - 1) / cols) * (ch + gap) + S(8);

        y = AddTrue3DSectionHeader("② 能量光效配色与挂载位姿精调", w, y);
        y = AddTrue3DColorSwatchRow("主光色", w, y, ["#38BDF8", "#06B6D4", "#8B5CF6", "#EC4899", "#F97316", "#F59E0B", "#10B981", "#EF4444", "#F8FAFC"],
            () => EnsureTrue3DConfig().ArtifactPrimaryHex, hex => { EnsureTrue3DConfig().ArtifactPrimaryHex = hex; _recipe.RingHex = hex; });
        y = AddTrue3DColorSwatchRow("副光色", w, y, ["#818CF8", "#BAE6FD", "#2DD4BF", "#A855F7", "#FDE047", "#F472B6", "#34D399", "#FB7185", "#94A3B8"],
            () => EnsureTrue3DConfig().ArtifactSecondaryHex, hex => EnsureTrue3DConfig().ArtifactSecondaryHex = hex);

        y = AddTrue3DSliderRow(w, y,
            ("背饰整体缩放", 65, 145, 100, "%", () => EnsureTrue3DConfig().ArtifactScale, v => EnsureTrue3DConfig().ArtifactScale = v),
            ("HDR 霓虹辉光强度", 0, 120, 75, "%", () => EnsureTrue3DConfig().BloomIntensity, v => EnsureTrue3DConfig().BloomIntensity = v));
        y = AddTrue3DSliderRow(w, y,
            ("上下挂载高度", -40, 40, 0, "", () => EnsureTrue3DConfig().ArtifactOffsetY, v => EnsureTrue3DConfig().ArtifactOffsetY = v),
            ("前后景深间距", -30, 40, 0, "", () => EnsureTrue3DConfig().ArtifactDepthZ, v => EnsureTrue3DConfig().ArtifactDepthZ = v));
        y = AddTrue3DSliderRow(w, y,
            ("3D 俯仰倾角", -35, 35, 8, "°", () => EnsureTrue3DConfig().ArtifactTiltDeg, v => EnsureTrue3DConfig().ArtifactTiltDeg = v),
            ("描边线稿粗细", 0, 150, 68, "%", () => EnsureTrue3DConfig().OutlineWeight, v => EnsureTrue3DConfig().OutlineWeight = v));

        return y + S(6);
    }

    private int BuildTrue3DMaterialAndInteractionTab(True3DAvatarConfig cfg, int w, int y)
    {
        y = AddTrue3DSectionHeader("① 6 种实时 GPU 渲染材质风格（Direct3D 11 HLSL 5.0）", w, y);
        int cols = 3, gap = S(7), bw = (w - gap * (cols - 1)) / cols, bh = S(30);
        for (int i = 0; i < True3DCatalog.RenderStyles.Length; i++)
        {
            var st = True3DCatalog.RenderStyles[i];
            int col = i % cols, row = i / cols;
            var btn = MakeFlatButton(st.Label);
            btn.Bounds = new Rectangle(col * (bw + gap), y + row * (bh + gap), bw, bh);
            btn.Font = UiPaintCache.PixelFont(11.4, cfg.RenderStyle == st.Style, DeviceDpi);
            StyleToggleButton(btn, cfg.RenderStyle == st.Style);
            btn.Click += (_, _) =>
            {
                PushUndoSnapshot();
                EnsureTrue3DConfig().RenderStyle = st.Style;
                NotifyTrue3DRecipeEdited(commitImmediately: true);
                RebuildTrue3DSubTab();
            };
            _rightTrue3DScroll.Controls.Add(btn);
            _true3DThemedControls.Add(btn);
        }
        y += 2 * (bh + gap) + S(8);

        y = AddTrue3DSectionHeader("② 肤色光影、天使环与原贴图染色叠加", w, y);
        y = AddTrue3DSliderRow(w, y,
            ("肤色阴影冷暖（冷紫 ↔ 暖桃）", -50, 50, 25, "", () => EnsureTrue3DConfig().SkinShadowWarmth, v => EnsureTrue3DConfig().SkinShadowWarmth = v),
            ("发丝天使环高光", 0, 100, 78, "%", () => EnsureTrue3DConfig().HairAngelRingStrength, v => EnsureTrue3DConfig().HairAngelRingStrength = v));
        y = AddTrue3DSliderRow(w, y,
            ("服饰金属光泽", 0, 100, 24, "%", () => EnsureTrue3DConfig().OutfitMetallic, v => EnsureTrue3DConfig().OutfitMetallic = v),
            ("自定义染色强度（0%=原贴图）", 0, 100, 0, "%", () => EnsureTrue3DConfig().MaterialTintStrength, v => EnsureTrue3DConfig().MaterialTintStrength = v));
        y = AddTrue3DColorSwatchRow("发色染色", w, y, ["#181C26", "#E9EEF8", "#F9A8D4", "#38BDF8", "#8B5CF6", "#2DD4BF", "#FACC15", "#EF4444", "#10B981"],
            () => _recipe.HairHex, hex => _recipe.HairHex = hex);
        y = AddTrue3DColorSwatchRow("服饰染色", w, y, ["#161B28", "#F8FAFC", "#1E3A8A", "#0F766E", "#7C3AED", "#BE123C", "#F97316", "#334155", "#0EA5E9"],
            () => _recipe.OutfitHex, hex => _recipe.OutfitHex = hex);

        y = AddTrue3DSectionHeader("③ 桌面 360° 交互与极致流畅模式（硬件 GPU 零延迟直出）", w, y);
        y = AddTrue3DCheckboxRow(w, y,
            ("桌面左键拖动 360° 旋转人物（移动球用 Alt+左键）", () => !_settings.OrbLeftDragMovesWindow, v => { _settings.OrbLeftDragMovesWindow = !v; CommitStyleChange(); }),
            ("松手后自动回正正脸视角", () => EnsureTrue3DConfig().AutoRecenterAfterDrag, v => EnsureTrue3DConfig().AutoRecenterAfterDrag = v));
        y = AddTrue3DCheckboxRow(w, y,
            ("极速硬件 GPU 常驻渲染（0ms 丝滑旋转，推荐开启）", () => !_settings.True3DLowRamStaticMode, v => { _settings.True3DLowRamStaticMode = !v; _settings.True3DPersistentGpuOrb = v; CommitStyleChange(); }),
            ("实时桌面环境光照同步（随暗黑IDE/壁纸柔和反光）", () => _settings.True3DDesktopGiEnabled, v => { _settings.True3DDesktopGiEnabled = v; CommitStyleChange(); }));
        y = AddTrue3DCheckboxRow(w, y,
            ("全屏游戏 / 视频自动静默避让（不抢显卡不挡屏）", () => _settings.True3DFullscreenYieldEnabled, v => { _settings.True3DFullscreenYieldEnabled = v; CommitStyleChange(); }),
            ("显示底部极简额度微标 %", () => _recipe.ShowQuotaChip, v => _recipe.ShowQuotaChip = v));

        return y + S(8);
    }

    // ==================== Sub-Tab 3: ⚡ V4 Action, Mocap (.vrma/.vmd/.bvh) & 56-Character Theatrical Skill Arena ====================

    private int BuildTrue3DActionAndSkillArenaTab(True3DAvatarConfig cfg, int w, int y)
    {
        var activePack = AnimeSkillCatalog.ResolveForRecipe(_recipe);

        y = AddTrue3DSectionHeader("① 实时 GPU 骨骼动作演武（内置 20 套 + 全球 .vrma / .vmd / .bvh 动捕通吃）", w, y);
        (string Label, string ClipId, bool LoopBase)[] quickActions =
        [
            ("呼吸待机", "idle_breath", true),
            ("元气挥手", "wave_hello", false),
            ("欢呼起跳", "happy_jump", false),
            ("托腮沉思", "thinking_chin", true),
            ("伸懒腰", "stretch_yawn", false),
            ("坐窗晃腿", "sit_edge", true),
            ("扒窗偷看", "peek_side", true),
            ("节拍轻舞", "dance_groove", true),
            ("360°回旋", "spin_hero", false),
            ("⚔ 三段连招", "_combo", false)
        ];
        int cols = 5, gap = S(6), bw = (w - gap * (cols - 1)) / cols, bh = S(28);
        for (int i = 0; i < quickActions.Length; i++)
        {
            var act = quickActions[i];
            int col = i % cols, row = i / cols;
            bool isBaseSel = act.LoopBase && string.Equals(cfg.DefaultActionId ?? "idle_breath", act.ClipId, StringComparison.OrdinalIgnoreCase);
            var btn = MakeFlatButton(act.Label, primary: act.ClipId == "_combo");
            btn.Bounds = new Rectangle(col * (bw + gap), y + row * (bh + gap), col == cols - 1 ? (w - col * (bw + gap)) : bw, bh);
            btn.Font = UiPaintCache.PixelFont(10.8, act.ClipId == "_combo" || isBaseSel, DeviceDpi);
            StyleToggleButton(btn, isBaseSel || act.ClipId == "_combo");
            btn.Click += (_, _) =>
            {
                if (act.ClipId == "_combo")
                {
                    var pCol = True3DMeshAccumulator.HexToLinear(activePack.BasicSkill.PrimaryHex, new System.Numerics.Vector3(0.22f, 0.78f, 1f));
                    _studioLiveViewport?.TriggerComboHit(activePack.BasicSkill.Weapon == SummonWeaponKind.None ? SummonWeaponKind.Katana : activePack.BasicSkill.Weapon, pCol);
                    SetCodeStatus($"⚔ 演武台连招触发 · 连续点击可打出三段连击！", isError: false);
                }
                else if (act.LoopBase)
                {
                    cfg.DefaultActionId = act.ClipId;
                    _studioLiveViewport?.SetBaseActionById(act.ClipId);
                    NotifyTrue3DRecipeEdited(commitImmediately: true);
                    RebuildTrue3DSubTab();
                }
                else
                {
                    _studioLiveViewport?.PlayOneShotActionById(act.ClipId);
                }
            };
            _rightTrue3DScroll.Controls.Add(btn);
            _true3DThemedControls.Add(btn);
        }
        y += 2 * (bh + gap) + S(6);

        // Import .vrma / .vmd / .bvh button + Stop Action button
        int impMotW = (w - S(8)) * 2 / 3;
        var impMotBtn = MakeFlatButton("+ 导入 .vrma / .vmd / .bvh 真动捕动作文件（支持直接拖入窗口）", primary: false);
        impMotBtn.Bounds = new Rectangle(0, y, impMotW, S(28));
        impMotBtn.Font = UiPaintCache.PixelFont(11.0, true, DeviceDpi);
        impMotBtn.Click += (_, _) => ImportExternalMotionDialog();
        _rightTrue3DScroll.Controls.Add(impMotBtn);
        _true3DThemedControls.Add(impMotBtn);

        var stopMotBtn = MakeFlatButton("↺ 恢复待机", primary: false);
        stopMotBtn.Bounds = new Rectangle(impMotW + S(8), y, w - impMotW - S(8), S(28));
        stopMotBtn.Font = UiPaintCache.PixelFont(11.0, false, DeviceDpi);
        stopMotBtn.Click += (_, _) =>
        {
            cfg.CustomMotionPath = null;
            cfg.DefaultActionId = "idle_breath";
            _studioLiveViewport?.CancelActionsAndSkill();
            _studioLiveViewport?.SetBaseActionById("idle_breath");
            DesktopVfxStage.AbortActiveStage();
            NotifyTrue3DRecipeEdited(commitImmediately: true);
        };
        _rightTrue3DScroll.Controls.Add(stopMotBtn);
        _true3DThemedControls.Add(stopMotBtn);
        y += S(36);

        // ② 56 Famous Anime Characters Authentic Original Skill Selector + Live Fullscreen Cast!
        y = AddTrue3DSectionHeader($"② 56 位知名动漫原著技能装备（当前：{activePack.CharacterName} · {activePack.UltimateSkill.SkillTitle}）", w, y);

        var skillCombo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = UiPaintCache.PixelFont(11.4, false, DeviceDpi),
            Bounds = new Rectangle(0, y, w, S(28)),
            BackColor = Palette.CardBackground,
            ForeColor = Palette.TextPrimary
        };
        int selIdx = 0;
        var allPacks = AnimeSkillCatalog.AllPacks;
        for (int i = 0; i < allPacks.Count; i++)
        {
            var pk = allPacks[i];
            skillCombo.Items.Add($"{pk.CharacterName}（{pk.Series}）— Q:{pk.BasicSkill.SkillTitle} | R:{pk.UltimateSkill.SkillTitle}");
            if (pk.CharacterId.Equals(activePack.CharacterId, StringComparison.OrdinalIgnoreCase)) selIdx = i;
        }
        if (skillCombo.Items.Count > 0) skillCombo.SelectedIndex = selIdx;
        skillCombo.SelectedIndexChanged += (_, _) =>
        {
            if (skillCombo.SelectedIndex < 0 || skillCombo.SelectedIndex >= allPacks.Count) return;
            var picked = allPacks[skillCombo.SelectedIndex];
            PushUndoSnapshot();
            cfg.EquippedSkillPackId = picked.CharacterId;
            NotifyTrue3DRecipeEdited(commitImmediately: true);
            PreviewSkillOnStudioStage(picked.BasicSkill);
            SetCodeStatus($"⚡ 已装备「{picked.CharacterName}」原著技能：{picked.BasicSkill.SkillTitle} / {picked.UltimateSkill.SkillTitle}", isError: false);
            RebuildTrue3DSubTab();
        };
        _rightTrue3DScroll.Controls.Add(skillCombo);
        _true3DThemedControls.Add(skillCombo);
        y += S(34);

        // 4 Theatrical Live Action Buttons (Cast Q / Cast Ultimate R / Gravity Collapse Sandbox / Record 3s GIF!)
        int qGap = S(6), qbw = (w - qGap) / 2, qbh = S(32);
        var btnCastQ = MakeFlatButton($"⚡ 试放小技：{activePack.BasicSkill.SkillTitle}", primary: false);
        btnCastQ.Bounds = new Rectangle(0, y, qbw, qbh);
        btnCastQ.Font = UiPaintCache.PixelFont(11.0, true, DeviceDpi);
        btnCastQ.Click += (_, _) => TriggerStudioSkillCast(activePack.BasicSkill);

        var btnCastR = MakeFlatButton($"🔥 实机全屏大招：{activePack.UltimateSkill.SkillTitle}", primary: true);
        btnCastR.Bounds = new Rectangle(qbw + qGap, y, w - qbw - qGap, qbh);
        btnCastR.Font = UiPaintCache.PixelFont(11.0, true, DeviceDpi);
        btnCastR.Click += (_, _) => TriggerStudioSkillCast(activePack.UltimateSkill);
        _rightTrue3DScroll.Controls.AddRange([btnCastQ, btnCastR]);
        _true3DThemedControls.Add(btnCastQ); _true3DThemedControls.Add(btnCastR);
        y += qbh + S(6);

        var btnSandbox = MakeFlatButton("🌌 桌面重力坍缩游乐场（鼠标抓扔图标 · Esc复原）", primary: false);
        btnSandbox.Bounds = new Rectangle(0, y, qbw, S(28));
        btnSandbox.Font = UiPaintCache.PixelFont(10.6, false, DeviceDpi);
        btnSandbox.Click += (_, _) => TriggerStudioSkillCast(AnimeSkillCatalog.GravityCollapseSandboxSkill);

        var btnExportGif = MakeFlatButton("● 录 3 秒大招高燃动图 (.gif 直出)", primary: false);
        btnExportGif.Bounds = new Rectangle(qbw + qGap, y, w - qbw - qGap, S(28));
        btnExportGif.Font = UiPaintCache.PixelFont(10.6, true, DeviceDpi);
        btnExportGif.Click += (_, _) => ExportHighEnergySkillGif(activePack.UltimateSkill);
        _rightTrue3DScroll.Controls.AddRange([btnSandbox, btnExportGif]);
        _true3DThemedControls.Add(btnSandbox); _true3DThemedControls.Add(btnExportGif);
        y += S(34);

        // Shareable JSON Skill Code (FTCS1) export / import
        var btnCopySk = MakeFlatButton("📋 复制当前奥义技能码 (FTCS1 JSON)", primary: false);
        btnCopySk.Bounds = new Rectangle(0, y, qbw, S(26));
        btnCopySk.Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi);
        btnCopySk.Click += (_, _) =>
        {
            var skCode = AnimeSkillCatalog.EncodeSkillCode(activePack.UltimateSkill);
            try { Clipboard.SetText(skCode); } catch { }
            SetCodeStatus($"★ 已复制「{activePack.UltimateSkill.SkillTitle}」FTCS1 技能码到剪贴板！", isError: false);
        };

        var btnImpSk = MakeFlatButton("↓ 从剪贴板试放分享技能码", primary: false);
        btnImpSk.Bounds = new Rectangle(qbw + qGap, y, w - qbw - qGap, S(26));
        btnImpSk.Font = UiPaintCache.PixelFont(10.5, false, DeviceDpi);
        btnImpSk.Click += (_, _) =>
        {
            string clipText = "";
            try { clipText = Clipboard.GetText(); } catch { }
            if (AnimeSkillCatalog.TryDecodeSkillCode(clipText, out var decodedSk, out var skErr) && decodedSk is not null)
            {
                TriggerStudioSkillCast(decodedSk);
                SetCodeStatus($"🔥 正在实机试放分享技能「{decodedSk.SkillTitle}」！", isError: false);
            }
            else
            {
                SetCodeStatus(skErr, isError: true);
            }
        };
        _rightTrue3DScroll.Controls.AddRange([btnCopySk, btnImpSk]);
        _true3DThemedControls.Add(btnCopySk); _true3DThemedControls.Add(btnImpSk);
        y += S(34);

        // ③ Window Physical Docking Platform Selector
        y = AddTrue3DSectionHeader("③ 真实桌面窗口物理停靠（SetWinEventHook 零轮询随窗移动）", w, y);
        (string Label, int ModeVal)[] dockModes =
        [
            ("自由悬浮", 0),
            ("坐活动窗口顶边", 1),
            ("扒窗口侧边偷看", 2),
            ("贴靠任务栏坐姿", 3)
        ];
        int dGap = S(6), dbw = (w - dGap * 3) / 4;
        for (int i = 0; i < dockModes.Length; i++)
        {
            var dm = dockModes[i];
            var btn = MakeFlatButton(dm.Label);
            btn.Bounds = new Rectangle(i * (dbw + dGap), y, i == 3 ? (w - i * (dbw + dGap)) : dbw, S(26));
            btn.Font = UiPaintCache.PixelFont(10.8, _settings.True3DDockMode == dm.ModeVal, DeviceDpi);
            StyleToggleButton(btn, _settings.True3DDockMode == dm.ModeVal);
            btn.Click += (_, _) =>
            {
                _settings.True3DDockMode = dm.ModeVal;
                CommitStyleChange();
                RebuildTrue3DSubTab();
            };
            _rightTrue3DScroll.Controls.Add(btn);
            _true3DThemedControls.Add(btn);
        }
        y += S(34);

        // ④ Full Theatrical VFX, Audio Pulse & AI Companion Switches
        y = AddTrue3DSectionHeader("④ 全屏特效、WASAPI 音乐律动、打字充能与 AI 联动开关", w, y);
        y = AddTrue3DCheckboxRow(w, y,
            ("0.45s 动漫 Cut-In 书法特写条", () => _settings.SkillCutInBannerEnabled, v => { _settings.SkillCutInBannerEnabled = v; CommitStyleChange(); }),
            ("零依赖合成震撼技能音效", () => _settings.SkillSfxEnabled, v => { _settings.SkillSfxEnabled = v; CommitStyleChange(); }));
        y = AddTrue3DCheckboxRow(w, y,
            ("启用真实屏幕 3D 物理碎裂", () => _settings.SkillScreenShatterEnabled, v => { _settings.SkillScreenShatterEnabled = v; CommitStyleChange(); }),
            ("启用桌面文件只读安全摧毁幻术", () => _settings.SkillFileIllusionEnabled, v => { _settings.SkillFileIllusionEnabled = v; CommitStyleChange(); }));
        y = AddTrue3DCheckboxRow(w, y,
            ("全局热键 Ctrl+Shift+Q(连招) / R(奥义)", () => _settings.SkillGlobalHotkeysEnabled, v => { _settings.SkillGlobalHotkeysEnabled = v; CommitStyleChange(); }),
            ("AI 截图排错联动「一刀斩 BUG」", () => _settings.AiBugSlashEnabled, v => { _settings.AiBugSlashEnabled = v; CommitStyleChange(); }));
        y = AddTrue3DCheckboxRow(w, y,
            ("WASAPI 桌面音乐频谱律动（翅膀神环踩点发光）", () => _settings.True3DMusicPulseEnabled, v => { _settings.True3DMusicPulseEnabled = v; CommitStyleChange(); }),
            ("零隐私打字节拍充能光晕（绝不录键）", () => _settings.True3DTypingAuraEnabled, v => { _settings.True3DTypingAuraEnabled = v; CommitStyleChange(); }));

        return y + S(10);
    }

    private void PreviewSkillOnStudioStage(SkillVfxDescriptor skill)
    {
        var clip = VrmaVmdMotionLoader.GetBuiltinOrDefault(skill.MotionClipId);
        var pCol = True3DMeshAccumulator.HexToLinear(skill.PrimaryHex, new System.Numerics.Vector3(0.22f, 0.78f, 1f));
        var sCol = True3DMeshAccumulator.HexToLinear(skill.SecondaryHex, new System.Numerics.Vector3(0.68f, 0.35f, 1f));
        _studioLiveViewport?.TriggerSkillPerformance(clip, skill.Weapon, pCol, sCol, skill.ImpactNormTime, skill.EnableBulletTime, skill.GhostMode);
    }

    private void TriggerStudioSkillCast(SkillVfxDescriptor skill)
    {
        PreviewSkillOnStudioStage(skill);
        var opts = new SkillPlaybackOptions(
            _settings.SkillCutInBannerEnabled,
            _settings.SkillSfxEnabled,
            _settings.SkillScreenShatterEnabled,
            _settings.SkillFileIllusionEnabled);
        var origin = new Point(Left + _liveStage.Left + _liveStage.Width / 2, Top + _liveStage.Top + _liveStage.Height / 2);
        DesktopVfxStage.LaunchFullscreenSkill(skill, origin, opts, _studioLiveViewport);
        SetCodeStatus($"🔥 正在实机释放「{skill.SkillTitle}」— 随时按 Esc 可 0ms 秒停复原！", isError: false);
    }

    private void ImportExternalMotionDialog()
    {
        using var ofd = new OpenFileDialog
        {
            Title = "导入标准 3D 动捕动作 (.vrma / .vmd / .bvh)",
            Filter = "全格式动捕 (*.vrma;*.vmd;*.bvh)|*.vrma;*.vmd;*.bvh|VRM Animation (*.vrma)|*.vrma|MMD 动作 (*.vmd)|*.vmd|Biovision 动捕 (*.bvh)|*.bvh",
            CheckFileExists = true
        };
        if (ofd.ShowDialog(this) == DialogResult.OK)
            ImportAndPlayMotionFile(ofd.FileName);
    }

    private void ImportAndPlayMotionFile(string filePath)
    {
        if (!VrmaVmdMotionLoader.TryLoadMotionFile(filePath, out var clip, out var err) || clip is null)
        {
            SetCodeStatus(err, isError: true);
            return;
        }
        PushUndoSnapshot();
        var cfg = EnsureTrue3DConfig();
        cfg.CustomMotionPath = filePath;
        if (_mainTabIndex != 4) SelectMainTab(4);
        _studioLiveViewport?.SetBaseAction(clip);
        NotifyTrue3DRecipeEdited(commitImmediately: true);
        SetCodeStatus($"★ 已导入 {clip.SourceFormat.ToUpperInvariant()} 动捕「{clip.DisplayName}」({clip.DurationSec:F1}s) 并实时循环播放！", isError: false);
    }

    private void ExportHighEnergySkillGif(SkillVfxDescriptor skill)
    {
        using var sfd = new SaveFileDialog
        {
            Title = "导出 3 秒高燃大招动图 (GIF)",
            Filter = "动态 GIF (*.gif)|*.gif",
            FileName = $"FTC_{skill.CharacterName}_{skill.SkillTitle}.gif".Replace(" ", "")
        };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;

        string targetPath = sfd.FileName;
        SetCodeStatus("● 正在 GPU 极速渲染 24 帧高燃大招动图，请稍候…", isError: false);
        _ = Task.Run(() =>
        {
            var frames = new List<Bitmap>(24);
            try
            {
                var scr = Screen.FromControl(this).Bounds;
                int gw = 640, gh = Math.Max(360, (int)Math.Round(640.0 * scr.Height / Math.Max(1, scr.Width)));
                using var bgFull = new Bitmap(scr.Width, scr.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bgFull))
                    g.CopyFromScreen(scr.Left, scr.Top, 0, 0, new Size(scr.Width, scr.Height), CopyPixelOperation.SourceCopy);
                using var bgSmall = new Bitmap(gw, gh, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var g2 = Graphics.FromImage(bgSmall))
                {
                    g2.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g2.DrawImage(bgFull, 0, 0, gw, gh);
                }

                for (int i = 0; i < 24; i++)
                {
                    float nt = 0.14f + (i / 23f) * 0.72f;
                    frames.Add(DesktopVfxStage.RenderOfflineVfxProof(skill, bgSmall, nt));
                }
                AnimatedGifExporter.SaveAnimatedGif(frames, targetPath, frameDelayCs: 8);
                BeginInvoke(() => SetCodeStatus($"✓ 高燃大招动图已导出：{Path.GetFileName(targetPath)}", isError: false));
            }
            catch (Exception ex)
            {
                BeginInvoke(() => SetCodeStatus($"导出动图失败：{ex.Message}", isError: true));
            }
            finally
            {
                foreach (var f in frames) f.Dispose();
            }
        });
    }

    private int AddTrue3DSectionHeader(string title, int w, int y)
    {
        var lbl = new Label
        {
            Text = title,
            Font = UiPaintCache.PixelFont(11.8, true, DeviceDpi),
            ForeColor = Palette.TextPrimary,
            BackColor = Palette.Surface,
            Bounds = new Rectangle(0, y, w, S(22)),
            TextAlign = ContentAlignment.MiddleLeft
        };
        _rightTrue3DScroll.Controls.Add(lbl);
        _true3DThemedControls.Add(lbl);
        return y + S(26);
    }

    private int AddTrue3DSliderRow(int w, int y,
        (string Label, int Min, int Max, int Def, string Suffix, Func<int> Get, Action<int> Set) left,
        (string Label, int Min, int Max, int Def, string Suffix, Func<int> Get, Action<int> Set) right)
    {
        int gap = S(8), sw = (w - gap) / 2, sh = S(36);
        void AddOne(int ox, (string Label, int Min, int Max, int Def, string Suffix, Func<int> Get, Action<int> Set) spec)
        {
            var sl = new UiFineSlider(spec.Label, spec.Min, spec.Max, spec.Def, spec.Suffix, spec.Get, (v, final) =>
            {
                if (!_sliderUndoCaptured) { PushUndoSnapshot(); _sliderUndoCaptured = true; }
                spec.Set(v);
                if (final) _sliderUndoCaptured = false;
                NotifyTrue3DRecipeEdited(commitImmediately: final);
            }, () => Palette, () => CornerStyle, DeviceDpi)
            {
                Bounds = new Rectangle(ox, y, sw, sh)
            };
            _rightTrue3DScroll.Controls.Add(sl);
            _true3DRefreshers.Add(() => sl.Invalidate());
            _true3DThemedControls.Add(sl);
        }
        AddOne(0, left);
        AddOne(sw + gap, right);
        return y + sh + S(7);
    }

    private int AddTrue3DCheckboxRow(int w, int y, (string Text, Func<bool> Get, Action<bool> Set) a, (string Text, Func<bool> Get, Action<bool> Set) b)
    {
        int gap = S(8), cw = (w - gap) / 2;
        void AddChk(int ox, (string Text, Func<bool> Get, Action<bool> Set) spec)
        {
            var chk = new CheckBox
            {
                Text = spec.Text,
                Checked = spec.Get(),
                Font = UiPaintCache.PixelFont(11.0, false, DeviceDpi),
                ForeColor = Palette.TextSecondary,
                BackColor = Palette.Surface,
                Bounds = new Rectangle(ox + S(2), y, cw - S(4), S(24))
            };
            chk.CheckedChanged += (_, _) =>
            {
                if (_syncingInputs) return;
                PushUndoSnapshot();
                spec.Set(chk.Checked);
                NotifyTrue3DRecipeEdited(commitImmediately: true);
            };
            _rightTrue3DScroll.Controls.Add(chk);
            _true3DThemedControls.Add(chk);
        }
        AddChk(0, a);
        AddChk(cw + gap, b);
        return y + S(28);
    }

    private int AddTrue3DColorSwatchRow(string label, int w, int y, string[] hexes, Func<string?> getter, Action<string> setter)
    {
        var lbl = new Label
        {
            Text = label,
            Font = UiPaintCache.PixelFont(11.2, false, DeviceDpi),
            ForeColor = Palette.TextSecondary,
            BackColor = Palette.Surface,
            Bounds = new Rectangle(0, y, S(64), S(24)),
            TextAlign = ContentAlignment.MiddleLeft
        };
        _rightTrue3DScroll.Controls.Add(lbl);
        _true3DThemedControls.Add(lbl);

        int dotSz = S(22), gap = S(6), ox = S(68);
        for (int i = 0; i < hexes.Length; i++)
        {
            var hex = hexes[i];
            SwitcherPalette.TryParseHexColor(hex, out var col);
            var dot = new UiCanvasPanel
            {
                Bounds = new Rectangle(ox + i * (dotSz + gap), y + S(1), dotSz, dotSz),
                Cursor = Cursors.Hand,
                BackColor = Palette.Surface
            };
            dot.Paint += (_, e) =>
            {
                e.Graphics.Clear(Palette.Surface);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                bool sel = string.Equals(getter(), hex, StringComparison.OrdinalIgnoreCase);
                var r = Rectangle.Inflate(dot.ClientRectangle, -2, -2);
                e.Graphics.FillEllipse(UiPaintCache.Brush(col), r);
                e.Graphics.DrawEllipse(UiPaintCache.Pen(sel ? Palette.AccentAntigravity : Palette.Border, sel ? 2.0f : 1.0f), new Rectangle(1, 1, dot.Width - 3, dot.Height - 3));
            };
            dot.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                PushUndoSnapshot();
                setter(hex);
                NotifyTrue3DRecipeEdited(commitImmediately: true);
                RefreshTrue3DPaneSelections();
            };
            _rightTrue3DScroll.Controls.Add(dot);
            _true3DRefreshers.Add(() => dot.Invalidate());
            _true3DThemedControls.Add(dot);
        }
        return y + S(30);
    }

    private void PaintTrue3DSelectableCard(Graphics g, Rectangle rect, string title, string subtitle, string swatchHex, bool selected)
    {
        g.Clear(Palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var bg = selected ? Palette.GetSoftTint(Palette.AccentAntigravity) : Palette.CardBackground;
        var border = selected ? Palette.AccentAntigravity : Palette.Border;
        UiPaintCache.DrawRounded(g, new Rectangle(0, 0, rect.Width - 1, rect.Height - 1), bg, border, BtnR, selected ? 1.8f : 1.0f);

        SwitcherPalette.TryParseHexColor(swatchHex, out var swCol);
        int sw = S(12), sy = (rect.Height - sw) / 2;
        g.FillEllipse(UiPaintCache.Brush(swCol), S(10), sy, sw, sw);
        g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb(140, Color.White), 1.1f), S(10), sy, sw, sw);

        int tx = S(28), tw = Math.Max(S(60), rect.Width - tx - S(8));
        UiTypography.DrawCrispText(g, title, UiPaintCache.PixelFont(11.6, true, DeviceDpi),
            new Rectangle(tx, S(5), tw, S(18)), Palette.TextPrimary, bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        UiTypography.DrawCrispText(g, subtitle, UiPaintCache.PixelFont(10.5, false, DeviceDpi),
            new Rectangle(tx, S(24), tw, S(17)), Palette.TextSecondary, bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void RefreshTrue3DPaneSelections()
    {
        foreach (var act in _true3DRefreshers) act();
        foreach (var c in _true3DThemedControls) c.Invalidate();
        UpdateTrue3DSubTabButtons();
        _liveStage?.Invalidate();
    }

    private void RefreshTrue3DPaneTheme()
    {
        if (_true3DTopBar is null) return;
        _true3DTopBar.BackColor = Palette.Surface;
        _true3DSubTabRow.BackColor = Palette.Surface;
        _rightTrue3DScroll.BackColor = Palette.Surface;
        _true3DStatusHint.BackColor = Palette.Surface;
        _true3DStatusHint.ForeColor = Palette.TextSecondary;
        _true3DStageHost?.Invalidate();
        UpdateTrue3DSubTabButtons();
        foreach (var c in _true3DThemedControls)
        {
            if (c is Label l) { l.BackColor = Palette.Surface; l.ForeColor = l.Font.Bold ? Palette.TextPrimary : Palette.TextSecondary; }
            else if (c is CheckBox chk) { chk.BackColor = Palette.Surface; chk.ForeColor = Palette.TextSecondary; }
            else if (c is ModernRoundedButton mb) StyleToggleButton(mb, mb.IsPrimary);
            else { c.BackColor = Palette.Surface; c.Invalidate(); }
        }
    }
}
