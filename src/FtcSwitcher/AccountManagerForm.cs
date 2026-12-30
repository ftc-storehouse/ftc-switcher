using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Text;
using SaveFileDialog = System.Windows.Forms.SaveFileDialog;

namespace FtcSwitcher;

internal enum AccountManagerPlatform { Antigravity = 0, Codex = 1 }

/// <summary>
/// Minimalist high-FPS circular Account Overview for Antigravity &amp; Codex.
/// Uses zero-allocation UiPaintCache, surgical dirty-rect hover invalidation,
/// Pending OAuth cards, circular status/quota gauges, and right-click secondary actions.
/// </summary>
internal sealed class AccountManagerForm : ModernFormBase
{
    private const int WmNcHitTest = 0x0084;
    private enum StatusFilter { All, Healthy, Attention }

    internal sealed record QuotaCellView(string ShortLabel, string FullLabel, double Percent, string ResetText, bool IsLow);

    internal sealed class AccountCardViewModel
    {
        public required AccountManagerPlatform Platform { get; init; }
        public required string AccountKey { get; init; }
        public required string Email { get; init; }
        public string? DisplayName { get; init; }
        public string? Tier { get; init; }
        public bool IsActive { get; init; }
        public bool IsPendingOAuth { get; init; }
        public bool IsForbidden { get; init; }
        public string? ForbiddenReason { get; init; }
        public bool AuthLocked { get; init; }
        public DateTime? BackoffUntilUtc { get; init; }
        public string? BackoffReason { get; init; }
        public bool NeedsWebValidation { get; init; }
        public string? ValidationUrl { get; init; }
        public string? LastQuotaError { get; init; }
        public string? Notes { get; init; }
        public IReadOnlyList<string> Tags { get; init; } = [];
        public long? AvailableAiCredits { get; init; }
        public DateTime? RefreshedAtUtc { get; init; }
        public IReadOnlyList<QuotaCellView> QuotaCells { get; init; } = [];
        public double? PrimaryPercent { get; init; }
        public string? PrimaryResetText { get; init; }
        public double CompositeScore { get; init; } = -1;
        public bool IsExpired { get; init; }
        public AntigravityAccountRecord? RawAntigravity { get; init; }
    }

    private sealed record HitZone(Rectangle Rect, string Kind, string? Payload = null, string? Tooltip = null);

    private readonly string? _codexHomeOverride;
    private readonly string? _appDataOverride;
    private readonly bool _isPreviewFixture;
    private readonly IReadOnlyList<AccountCardViewModel>? _previewItems;

    private AccountManagerPlatform _platform;
    private StatusFilter _statusFilter = StatusFilter.All;
    private bool _privacyMode;
    private bool _agClientRunning;
    private bool _codexClientRunning;
    private string? _selectedAgKey;
    private string? _selectedCodexKey;
    private List<AccountCardViewModel> _allItems = [];
    private List<AccountCardViewModel> _filteredItems = [];
    private readonly HashSet<string> _refreshingKeys = new(StringComparer.OrdinalIgnoreCase);
    private bool _batchRefreshing;
    private float _refreshSpinDeg;
    private readonly object _spinAnimKey = new();
    private CancellationTokenSource? _batchRefreshCts;
    private string? _statusFeedback;
    private DateTime _statusFeedbackUntilUtc = DateTime.MinValue;

    private Rectangle _headerRect, _toolbarRect, _searchBoxRect, _hoveredChromeRect;
    private readonly List<HitZone> _chromeHits = [];
    private string? _hoveredChromeKey;

    private readonly TextBox _searchBox;
    private readonly CardsViewport _viewport;
    private readonly ContextMenuStrip _popupMenu = new();
    private readonly ToolTip _toolTip = new() { AutoPopDelay = 8000, InitialDelay = 280, ReshowDelay = 100 };
    private string? _lastTooltipText;

    public event EventHandler<string>? SwitchAntigravityRequested;
    public event EventHandler<string>? SwitchCodexRequested;
    public event EventHandler<(string? PrefillEmail, string? PrefillNotes)>? AddAntigravityAccountRequested;
    public event EventHandler? AddCodexAccountRequested;
    public event EventHandler? LoginCodexBrowserRequested;
    public event EventHandler<AccountManagerPlatform>? ImportCockpitToolsRequested;
    public event EventHandler<string>? MultiOpenAntigravityRequested;
    public event EventHandler<string>? MultiOpenCodexRequested;
    public event EventHandler? RefreshCodexStatusRequested;
    public event EventHandler? AccountsMutated;

    public AccountManagerForm(
        SwitcherPalette palette,
        AccountManagerPlatform initialPlatform = AccountManagerPlatform.Antigravity,
        string? appDataOverride = null,
        string? codexHomeOverride = null,
        IReadOnlyList<AccountCardViewModel>? previewFixtureItems = null)
        : base(palette)
    {
        _platform = initialPlatform;
        _appDataOverride = appDataOverride;
        _codexHomeOverride = codexHomeOverride;
        _isPreviewFixture = previewFixtureItems is not null;
        _previewItems = previewFixtureItems;

        ShowInTaskbar = true;
        AutoScaleMode = AutoScaleMode.None;
        DragHeaderHeight = 0; // Custom WndProc handles both resize edges + header drag
        Text = "FTC Switcher · 账号总览";
        ModernMenuStyling.Apply(_popupMenu, Palette, CornerStyle);

        _searchBox = new TextBox { BorderStyle = BorderStyle.None, PlaceholderText = "搜索账号 / 备注...", BackColor = palette.CardBackground, ForeColor = palette.TextPrimary };
        _searchBox.TextChanged += (_, _) => { ApplyFilterAndSort(); Invalidate(_toolbarRect); };
        Controls.Add(_searchBox);

        _viewport = new CardsViewport(this);
        Controls.Add(_viewport);

        MinimumSize = new Size(ScalePx(760), ScalePx(520));
        ClientSize = new Size(ScalePx(1040), ScalePx(696));
        LayoutChromeAndChildren();
        ReloadAccountsFromStore();
    }

    public AccountManagerPlatform CurrentPlatform => _platform;

    public void UpdatePalette(SwitcherPalette palette) => ApplyStyleUpdate(palette, GlobalCornerStyle, GlobalOpacityPercent);

    public override void ApplyStyleUpdate(SwitcherPalette palette, UiCornerStyle cornerStyle, int opacityPercent)
    {
        base.ApplyStyleUpdate(palette, cornerStyle, opacityPercent);
        _searchBox.BackColor = palette.CardBackground;
        _searchBox.ForeColor = palette.TextPrimary;
        _viewport.BackColor = palette.Surface;
        ModernMenuStyling.Apply(_popupMenu, palette, cornerStyle);
    }

    internal void RenderOffscreenPreview(Bitmap target)
    {
        LayoutChromeAndChildren();
        _ = Handle;
        _ = _viewport.Handle;
        DrawToBitmap(target, new Rectangle(0, 0, target.Width, target.Height));
        using var vpBmp = new Bitmap(Math.Max(1, _viewport.Width), Math.Max(1, _viewport.Height));
        using (var vg = Graphics.FromImage(vpBmp)) _viewport.RenderDirect(vg);
        using var g = Graphics.FromImage(target);
        g.DrawImageUnscaled(vpBmp, _viewport.Left, _viewport.Top);
    }

    public void FocusPlatform(AccountManagerPlatform platform)
    {
        if (_platform != platform) { _platform = platform; _statusFilter = StatusFilter.All; }
        ReloadAccountsFromStore();
    }

    public void RefreshState(AntigravityStatusReport? agStatus, SwitcherStatusReport? codexStatus, string? feedback = null)
    {
        if (agStatus is not null) { _agClientRunning = agStatus.IsDesktopRunning; _selectedAgKey = agStatus.ActiveAccount?.AccountKey; }
        if (codexStatus is not null) { _codexClientRunning = codexStatus.IsDesktopRunning; _selectedCodexKey = codexStatus.Account.SelectedAccountKey; }
        if (!string.IsNullOrWhiteSpace(feedback)) SetTransientStatus(feedback);
        if (!_isPreviewFixture) ReloadAccountsFromStore(); else Invalidate(true);
    }

    public void SetTransientStatus(string message, int durationSeconds = 5)
    {
        _statusFeedback = message;
        _statusFeedbackUntilUtc = DateTime.UtcNow.AddSeconds(durationSeconds);
        Invalidate(_headerRect);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); LayoutChromeAndChildren(); Invalidate(true); }
    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutChromeAndChildren(); Invalidate(true); }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F)) { _searchBox.Focus(); _searchBox.SelectAll(); return true; }
        if (keyData == Keys.F5) { _ = TriggerBatchRefreshAsync(); return true; }
        if (keyData == Keys.Escape && _searchBox.Focused && !string.IsNullOrEmpty(_searchBox.Text)) { _searchBox.Clear(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != WmNcHitTest) return;
        var pt = PointToClient(Cursor.Position);
        if (WindowState != FormWindowState.Maximized)
        {
            var edge = ScalePx(6);
            bool l = pt.X <= edge, r = pt.X >= ClientSize.Width - edge, t = pt.Y <= edge, b = pt.Y >= ClientSize.Height - edge;
            var hit = (t, b, l, r) switch
            {
                (true, _, true, _) => 13, (true, _, _, true) => 14, (_, true, true, _) => 16, (_, true, _, true) => 17,
                (_, _, true, _) => 10, (_, _, _, true) => 11, (true, _, _, _) => 12, (_, true, _, _) => 15, _ => 0
            };
            if (hit != 0) { m.Result = (IntPtr)hit; return; }
        }
        if (_headerRect.Contains(pt) && FindChromeHit(pt) is null) m.Result = (IntPtr)2;
    }

    // ==================== Data Model & Filtering ====================

    public void ReloadAccountsFromStore()
    {
        if (_isPreviewFixture && _previewItems is not null) { _allItems = [.. _previewItems]; ApplyFilterAndSort(); return; }

        var items = new List<AccountCardViewModel>();
        var settings = SwitcherSettings.Load(_appDataOverride);
        if (_platform == AccountManagerPlatform.Antigravity)
        {
            var activeKey = _selectedAgKey ?? settings.SelectedAntigravityAccountKey;
            foreach (var rec in AntigravityVault.LoadAllRecords(_appDataOverride, includePendingOAuth: true))
            {
                var q = AntigravityQuotaService.GetCachedQuota(rec.AccountKey) ?? rec.PersistedQuota;
                if (q is not null && AntigravityQuotaService.GetCachedQuota(rec.AccountKey) is null)
                    AntigravityQuotaService.UpdateCachedQuota(rec.AccountKey, q);
                items.Add(BuildAntigravityViewModel(rec, q, !rec.IsPendingAuthorization && !string.IsNullOrWhiteSpace(activeKey) && rec.AccountKey.Equals(activeKey, StringComparison.OrdinalIgnoreCase)));
            }
        }
        else
        {
            var activeKey = _selectedCodexKey ?? settings.SelectedChatGptAccountKey;
            var metaMap = CodexAuthVault.LoadAllAccountMetadata(_appDataOverride);
            foreach (var acc in CodexAuthVault.ListSavedAccounts(activeKey, _appDataOverride))
            {
                metaMap.TryGetValue(acc.AccountKey, out var meta);
                items.Add(BuildCodexViewModel(acc, CodexQuotaService.GetCachedQuota(acc.AccountKey), meta));
            }
        }

        _allItems = items;
        ApplyFilterAndSort();
    }

    internal static AccountCardViewModel BuildAntigravityViewModel(AntigravityAccountRecord rec, AntigravityQuotaSnapshot? q, bool isActive)
    {
        var cells = new List<QuotaCellView>(4);
        if (q is not null && !rec.IsPendingAuthorization)
        {
            var (g5, gw, c5, cw) = (q.GetGeminiFiveHourBucket(), q.GetGeminiWeeklyBucket(), q.GetClaudeFiveHourBucket(), q.GetClaudeWeeklyBucket());
            if (g5 is not null || gw is not null || c5 is not null || cw is not null)
            {
                if (g5 is not null) cells.Add(MakeCell("Gemini 5h", "Gemini · 5h", AntigravityQuotaSnapshot.GetEffectiveBucketPercent(g5), g5.ResetsAtUnix));
                if (gw is not null) cells.Add(MakeCell("Gemini 周", "Gemini · Weekly", AntigravityQuotaSnapshot.GetEffectiveBucketPercent(gw), gw.ResetsAtUnix));
                if (c5 is not null) cells.Add(MakeCell("Claude 5h", "Claude · 5h", AntigravityQuotaSnapshot.GetEffectiveBucketPercent(c5), c5.ResetsAtUnix));
                if (cw is not null) cells.Add(MakeCell("Claude 周", "Claude · Weekly", AntigravityQuotaSnapshot.GetEffectiveBucketPercent(cw), cw.ResetsAtUnix));
            }
            else if (q.EffectiveFiveHourRemainingPercent.HasValue || q.EffectiveWeeklyRemainingPercent.HasValue)
            {
                if (q.EffectiveFiveHourRemainingPercent is { } fh) cells.Add(MakeCell("5h 额度", "5 小时额度", fh, q.FiveHourResetsAtUnix));
                if (q.EffectiveWeeklyRemainingPercent is { } wk) cells.Add(MakeCell("周额度", "Weekly 额度", wk, q.WeeklyResetsAtUnix));
            }
            else if (q.EffectivePrimaryRemainingPercent is { } prim && !q.IsForbidden)
                cells.Add(MakeCell("模型配额", "模型剩余配额", prim, q.PrimaryModelResetsAtUnix));
        }

        var primaryCell = cells.Count > 0 ? cells.OrderBy(c => c.Percent).First() : null;
        var valUrl = !string.IsNullOrWhiteSpace(rec.ValidationUrl) ? rec.ValidationUrl : (!string.IsNullOrWhiteSpace(q?.ValidationUrl) ? AntigravityQuotaService.FormatGoogleValidationUrl(q.ValidationUrl, rec.Email) : null);
        var tier = (rec.SubscriptionTier ?? q?.SubscriptionTier)?.Trim().ToUpperInvariant();

        var guardSnap = QuotaRequestGuard.GetAccountStateSnapshot("antigravity", rec.AccountKey);
        var isLocked = rec.AuthLocked || guardSnap.IsHardLocked;
        var lockReason = rec.EffectiveLockReason ?? guardSnap.HardLockReason;
        var backoffUntil = guardSnap.IsInBackoff(QuotaRequestGuard.UtcNow) ? guardSnap.BackoffUntilUtc : null;

        return new AccountCardViewModel
        {
            Platform = AccountManagerPlatform.Antigravity, AccountKey = rec.AccountKey,
            Email = string.IsNullOrWhiteSpace(rec.Email) ? rec.DisplayLabel : rec.Email, DisplayName = rec.DisplayName,
            Tier = rec.IsPendingAuthorization ? null : (string.IsNullOrWhiteSpace(tier) ? "FREE" : tier),
            IsActive = isActive, IsPendingOAuth = rec.IsPendingAuthorization,
            IsForbidden = rec.IsForbidden || q?.IsForbidden == true || isLocked,
            ForbiddenReason = lockReason ?? rec.ForbiddenReason ?? q?.ForbiddenReason,
            AuthLocked = isLocked,
            BackoffUntilUtc = backoffUntil,
            BackoffReason = backoffUntil.HasValue ? guardSnap.BackoffReason : null,
            NeedsWebValidation = rec.NeedsWebValidation || !string.IsNullOrWhiteSpace(valUrl), ValidationUrl = valUrl,
            LastQuotaError = backoffUntil.HasValue
                ? $"限流退避中，{backoffUntil.Value.ToLocalTime():HH:mm:ss} 后可重试"
                : rec.LastQuotaError,
            Notes = rec.Notes, Tags = rec.Tags ?? [],
            AvailableAiCredits = rec.AvailableAiCredits ?? q?.AvailableAiCredits,
            RefreshedAtUtc = q?.SampledAtUtc ?? rec.LastQuotaErrorAtUtc,
            QuotaCells = cells, PrimaryPercent = primaryCell?.Percent, PrimaryResetText = primaryCell?.ResetText,
            CompositeScore = q?.ComputeCompositeScore() ?? -1.0, RawAntigravity = rec
        };
    }

    internal static AccountCardViewModel BuildCodexViewModel(SavedChatGptAccount acc, AccountQuotaSnapshot? q, CodexAccountMetadata? meta)
    {
        var cells = new List<QuotaCellView>(2);
        if (q?.EffectiveFiveHourRemainingPercent is { } fh) cells.Add(MakeCell("5h 额度", "Codex · 5h", fh, q.FiveHourResetsAtUnix));
        if (q?.EffectiveWeeklyRemainingPercent is { } wk) cells.Add(MakeCell("周额度", "Codex · Weekly", wk, q.WeeklyResetsAtUnix));
        var primaryCell = cells.Count > 0 ? cells.OrderBy(c => c.Percent).First() : null;
        return new AccountCardViewModel
        {
            Platform = AccountManagerPlatform.Codex, AccountKey = acc.AccountKey,
            Email = string.IsNullOrWhiteSpace(acc.Email) ? acc.DisplayLabel : acc.Email,
            Tier = string.IsNullOrWhiteSpace(acc.PlanType) ? "FREE" : acc.PlanType.Trim().ToUpperInvariant(),
            IsActive = acc.IsSelected, IsExpired = acc.IsExpired, IsForbidden = acc.IsExpired,
            ForbiddenReason = acc.IsExpired ? "令牌已过期" : null, Notes = meta?.Notes, Tags = meta?.Tags ?? [],
            RefreshedAtUtc = q?.SampledAtUtc, QuotaCells = cells, PrimaryPercent = primaryCell?.Percent,
            PrimaryResetText = primaryCell?.ResetText, CompositeScore = cells.Count > 0 ? cells.Average(c => c.Percent) : -1.0
        };
    }

    private static QuotaCellView MakeCell(string shortLbl, string fullLbl, double pct, long? resetUnix)
    {
        var c = Math.Clamp(pct, 0.0, 100.0);
        return new(shortLbl, fullLbl, c, AntigravityQuotaSnapshot.FormatResetCountdown(resetUnix), c < 15.0);
    }

    private static bool IsAttention(AccountCardViewModel a) =>
        a.IsPendingOAuth || a.IsForbidden || a.AuthLocked || a.NeedsWebValidation
        || (a.BackoffUntilUtc.HasValue && a.BackoffUntilUtc.Value > QuotaRequestGuard.UtcNow)
        || !string.IsNullOrWhiteSpace(a.LastQuotaError) || a.PrimaryPercent is < 15.0;

    private void ApplyFilterAndSort()
    {
        var q = _searchBox.Text.Trim();
        IEnumerable<AccountCardViewModel> seq = _allItems;
        if (!string.IsNullOrEmpty(q))
            seq = seq.Where(a => a.Email.Contains(q, StringComparison.OrdinalIgnoreCase) || (a.Notes?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) || (a.Tier?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) || a.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)));
        seq = _statusFilter switch { StatusFilter.Healthy => seq.Where(a => !IsAttention(a)), StatusFilter.Attention => seq.Where(IsAttention), _ => seq };

        _filteredItems = seq
            .OrderByDescending(a => a.IsActive)
            .ThenByDescending(a => !a.IsPendingOAuth && !a.IsForbidden && !a.NeedsWebValidation)
            .ThenByDescending(a => a.PrimaryPercent ?? -1.0)
            .ThenByDescending(a => a.CompositeScore)
            .ThenByDescending(a => AntigravityStatusReport.TierRank(a.Tier))
            .ThenBy(a => a.Email, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _viewport.ResetLayoutAndInvalidate();
        Invalidate();
    }

    private void LayoutChromeAndChildren()
    {
        var w = Math.Max(ScalePx(680), ClientSize.Width);
        var h = Math.Max(ScalePx(440), ClientSize.Height);
        var pad = ScalePx(18);
        _headerRect = new Rectangle(0, 0, w, ScalePx(50));
        _toolbarRect = new Rectangle(pad, _headerRect.Bottom + ScalePx(6), w - pad * 2, ScalePx(42));
        _searchBox.Font = UiPaintCache.PixelFont(12.0, false, DeviceDpi);

        var sw = Math.Clamp(ScalePx(210), ScalePx(140), Math.Max(ScalePx(140), w - ScalePx(580)));
        var sh = ScalePx(28);
        _searchBoxRect = new Rectangle(_toolbarRect.Left + ScalePx(10), _toolbarRect.Top + (_toolbarRect.Height - sh) / 2, sw, sh);
        var tbH = Math.Min(_searchBox.PreferredHeight, sh - ScalePx(6));
        _searchBox.Bounds = new Rectangle(_searchBoxRect.Left + ScalePx(26), _searchBoxRect.Top + (sh - tbH) / 2, Math.Max(40, _searchBoxRect.Width - ScalePx(string.IsNullOrEmpty(_searchBox.Text) ? 34 : 48)), tbH);

        var viewTop = _toolbarRect.Bottom + ScalePx(12);
        _viewport.Bounds = new Rectangle(pad, viewTop, w - pad * 2, Math.Max(120, h - viewTop - ScalePx(14)));
        _viewport.ResetLayoutAndInvalidate();
    }

    // ==================== Zero-Allocation Chrome Painting ====================

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Palette.Surface);
        _chromeHits.Clear();

        DrawTopHeader(g);
        DrawMinimalToolbar(g);
        if (!DwmRoundedApplied) UiPaintCache.DrawRounded(g, new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1), Color.Transparent, Palette.Border, 14);
    }

    private void DrawTopHeader(Graphics g)
    {
        var dpi = DeviceDpi;
        var titleFont = UiPaintCache.PixelFont(15.5, true, dpi);
        var tinyFont = UiPaintCache.PixelFont(11.0, false, dpi);
        var tinyBold = UiPaintCache.PixelFont(11.0, true, dpi);
        var pad = ScalePx(18);
        var cy = _headerRect.Top + _headerRect.Height / 2;

        var titleW = TextRenderer.MeasureText("账号总览", titleFont).Width + ScalePx(4);
        var titleRect = new Rectangle(pad, cy - ScalePx(13), titleW, ScalePx(26));
        UiTypography.DrawCrispText(g, "账号总览", titleFont, titleRect, Palette.TextPrimary, Palette.Surface, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        // Compact segmented platform switch
        var segH = ScalePx(28); var agW = ScalePx(92); var cxW = ScalePx(66); var sp = ScalePx(3);
        var segRect = new Rectangle(titleRect.Right + ScalePx(14), cy - segH / 2, agW + cxW + sp * 2, segH);
        var track = Palette.GetTrackBackground();
        UiPaintCache.DrawRounded(g, segRect, track, Palette.Border, segH / 2);

        void DrawSeg(Rectangle r, string id, string text, bool active, Color accent, string tip)
        {
            var bg = active ? Palette.CardBackground : (_hoveredChromeKey == id ? Palette.SurfaceHover : track);
            if (active || _hoveredChromeKey == id) UiPaintCache.DrawRounded(g, r, bg, active ? SwitcherPalette.BlendColor(Palette.Border, accent, 0.35) : Color.Transparent, r.Height / 2);
            UiTypography.DrawCrispText(g, text, active ? tinyBold : tinyFont, r, active ? accent : Palette.TextSecondary, bg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            _chromeHits.Add(new(r, id, null, tip));
        }
        DrawSeg(new Rectangle(segRect.Left + sp, segRect.Top + sp, agW, segH - sp * 2), "plat_ag", "Antigravity", _platform == AccountManagerPlatform.Antigravity, Palette.AccentAntigravity, "查看 Antigravity 账号总览");
        DrawSeg(new Rectangle(segRect.Left + sp + agW, segRect.Top + sp, cxW, segH - sp * 2), "plat_codex", "Codex", _platform == AccountManagerPlatform.Codex, Palette.AccentAccount, "查看 Codex 账号总览");

        // Window controls
        var bsz = ScalePx(28);
        var closeR = new Rectangle(_headerRect.Right - pad - bsz, cy - bsz / 2, bsz, bsz);
        var maxR = new Rectangle(closeR.Left - ScalePx(4) - bsz, cy - bsz / 2, bsz, bsz);
        var minR = new Rectangle(maxR.Left - ScalePx(4) - bsz, cy - bsz / 2, bsz, bsz);
        DrawWinBtn(g, minR, "win_min", "最小化", false);
        DrawWinBtn(g, maxR, "win_max", WindowState == FormWindowState.Maximized ? "还原" : "最大化", false);
        DrawWinBtn(g, closeR, "win_close", "关闭", true);

        // Client status pill
        var running = _platform == AccountManagerPlatform.Antigravity ? _agClientRunning : _codexClientRunning;
        var cText = running ? "客户端运行中" : "客户端未运行";
        var cw = TextRenderer.MeasureText(cText, tinyFont).Width + ScalePx(24);
        var cRect = new Rectangle(minR.Left - ScalePx(10) - cw, cy - ScalePx(12), cw, ScalePx(24));
        UiPaintCache.DrawRounded(g, cRect, Palette.CardBackground, Palette.Border, ScalePx(12));
        var d = ScalePx(6);
        g.FillEllipse(UiPaintCache.Brush(running ? Palette.HealthyDot : Palette.TextSecondary), cRect.Left + ScalePx(8), cy - d / 2, d, d);
        UiTypography.DrawCrispText(g, cText, tinyFont, new Rectangle(cRect.Left + ScalePx(18), cRect.Top, cRect.Width - ScalePx(22), cRect.Height), Palette.TextSecondary, Palette.CardBackground, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        // Compliance refresh policy pill
        var cfg = SwitcherSettings.Load(_appDataOverride);
        var (lockedCnt, boCnt) = QuotaRequestGuard.GetStatusCounts(_platform == AccountManagerPlatform.Antigravity ? "antigravity" : "codex");
        var pLabel = cfg.QuotaPollMode switch
        {
            QuotaPollMode.ManualOnly => "仅手动 ▾",
            QuotaPollMode.PassiveOnly => "仅被动 ▾",
            _ => $"低频 {cfg.QuotaAutoPollIntervalMinutes}m ▾"
        };
        if (lockedCnt > 0 || boCnt > 0) pLabel += $" · 护{lockedCnt + boCnt}";
        var pw = TextRenderer.MeasureText(pLabel, tinyBold).Width + ScalePx(18);
        var pRect = new Rectangle(cRect.Left - ScalePx(8) - pw, cy - ScalePx(12), pw, ScalePx(24));
        var pWarn = lockedCnt > 0 || boCnt > 0;
        var pBg = _hoveredChromeKey == "act_policy" ? Palette.SurfaceHover : (pWarn ? Palette.GetSoftTint(Palette.WarningDot) : Palette.CardBackground);
        var pFg = pWarn ? Palette.WarningDot : Palette.AccentGateway;
        UiPaintCache.DrawRounded(g, pRect, pBg, pWarn ? Palette.WarningDot : Palette.Border, ScalePx(12));
        UiTypography.DrawCrispText(g, pLabel, tinyBold, pRect, pFg, pBg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        _chromeHits.Add(new(pRect, "act_policy", null, "配置配额刷新策略（低频/被动/仅手动）、熔断状态与合规提醒"));

        // Transient status feedback
        var msg = DateTime.UtcNow < _statusFeedbackUntilUtc || _batchRefreshing ? _statusFeedback : null;
        if (!string.IsNullOrWhiteSpace(msg) && pRect.Left - segRect.Right > ScalePx(100))
            UiTypography.DrawCrispText(g, msg, tinyFont, new Rectangle(segRect.Right + ScalePx(12), _headerRect.Top, pRect.Left - segRect.Right - ScalePx(24), _headerRect.Height), Palette.AccentGateway, Palette.Surface, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void DrawMinimalToolbar(Graphics g)
    {
        var dpi = DeviceDpi;
        var tinyFont = UiPaintCache.PixelFont(11.0, false, dpi);
        var tinyBold = UiPaintCache.PixelFont(11.0, true, dpi);
        UiPaintCache.DrawRounded(g, _toolbarRect, Palette.CardBackground, Palette.Border, ScalePx(11));
        var cy = _toolbarRect.Top + _toolbarRect.Height / 2;

        UiPaintCache.DrawRounded(g, _searchBoxRect, Palette.CardBackground, _searchBox.Focused ? Palette.AccentGateway : Palette.Border, ScalePx(8));
        UiIcons.Search(g, new Rectangle(_searchBoxRect.Left + ScalePx(8), cy - ScalePx(5), ScalePx(11), ScalePx(11)), Palette.TextSecondary);
        if (!string.IsNullOrEmpty(_searchBox.Text))
        {
            var cr = new Rectangle(_searchBoxRect.Right - ScalePx(20), cy - ScalePx(8), ScalePx(16), ScalePx(16));
            UiTypography.DrawCrispText(g, "×", UiPaintCache.PixelFont(12.0, true, dpi), cr, Palette.TextSecondary, Palette.CardBackground, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            _chromeHits.Add(new(cr, "search_clear", null, "清空搜索"));
        }

        var total = _allItems.Count; var attn = _allItems.Count(IsAttention);
        var x = _searchBoxRect.Right + ScalePx(10);
        foreach (var (kind, lbl) in new[] { (StatusFilter.All, $"全部 {total}"), (StatusFilter.Healthy, $"正常 {total - attn}"), (StatusFilter.Attention, $"异常 {attn}") })
        {
            var active = _statusFilter == kind;
            var id = $"flt_{kind}";
            var w = TextRenderer.MeasureText(lbl, active ? tinyBold : tinyFont).Width + ScalePx(18);
            var r = new Rectangle(x, cy - ScalePx(13), w, ScalePx(26));
            var bg = active ? Palette.GetSoftTint(Palette.AccentGateway) : (_hoveredChromeKey == id ? Palette.SurfaceHover : Palette.Surface);
            UiPaintCache.DrawRounded(g, r, bg, active ? Palette.AccentGateway : Palette.Border, ScalePx(13));
            UiTypography.DrawCrispText(g, lbl, active ? tinyBold : tinyFont, r, active ? Palette.AccentGateway : Palette.TextSecondary, bg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            _chromeHits.Add(new(r, id, null, $"筛选：{lbl}"));
            x = r.Right + ScalePx(6);
        }

        // Right essential actions
        var rx = _toolbarRect.Right - ScalePx(10);
        var bh = ScalePx(28);
        var eyeR = new Rectangle(rx - bh, cy - bh / 2, bh, bh);
        var eyeBg = _privacyMode ? Palette.GetSoftTint(Palette.AccentGateway) : (_hoveredChromeKey == "act_privacy" ? Palette.SurfaceHover : Palette.Surface);
        UiPaintCache.DrawRounded(g, eyeR, eyeBg, _privacyMode ? Palette.AccentGateway : Palette.Border, ScalePx(8));
        UiIcons.Eye(g, eyeR, _privacyMode ? Palette.AccentGateway : Palette.TextSecondary);
        _chromeHits.Add(new(eyeR, "act_privacy", null, _privacyMode ? "关闭隐私隐藏" : "隐藏邮箱"));
        rx = eyeR.Left - ScalePx(6);

        var ckW = TextRenderer.MeasureText("Cockpit导入", tinyBold).Width + ScalePx(18);
        var ckR = new Rectangle(rx - ckW, cy - bh / 2, ckW, bh);
        var ckBg = _hoveredChromeKey == "act_cockpit" ? Palette.GetSoftTint(Palette.AccentAntigravity) : Palette.Surface;
        UiPaintCache.DrawRounded(g, ckR, ckBg, _hoveredChromeKey == "act_cockpit" ? Palette.AccentAntigravity : Palette.Border, ScalePx(8));
        UiTypography.DrawCrispText(g, "Cockpit导入", tinyBold, ckR, Palette.AccentAntigravity, ckBg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        _chromeHits.Add(new(ckR, "act_cockpit", null, "从本机 Cockpit Tools 一键导入"));
        rx = ckR.Left - ScalePx(6);

        var refText = _batchRefreshing ? "停止刷新" : "串行刷新";
        var refW = TextRenderer.MeasureText(refText, tinyBold).Width + ScalePx(30);
        var refR = new Rectangle(rx - refW, cy - bh / 2, refW, bh);
        var refBg = _batchRefreshing ? Palette.GetSoftTint(Palette.AccentGateway) : (_hoveredChromeKey == "act_refresh_all" ? Palette.SurfaceHover : Palette.Surface);
        UiPaintCache.DrawRounded(g, refR, refBg, _batchRefreshing ? Palette.AccentGateway : Palette.Border, ScalePx(8));
        UiIcons.RefreshRotated(g, new Rectangle(refR.Left + ScalePx(7), cy - ScalePx(6), ScalePx(12), ScalePx(12)), _batchRefreshing ? Palette.AccentGateway : Palette.TextSecondary, _batchRefreshing ? _refreshSpinDeg : 0f);
        UiTypography.DrawCrispText(g, refText, tinyBold, new Rectangle(refR.Left + ScalePx(22), refR.Top, refR.Width - ScalePx(26), refR.Height), _batchRefreshing ? Palette.AccentGateway : Palette.TextPrimary, refBg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        _chromeHits.Add(new(refR, "act_refresh_all", null, _batchRefreshing ? "取消串行刷新" : "单路串行按需刷新缓存已过期的未受限账号 (F5，自动跳过冷却与熔断账号)"));
        rx = refR.Left - ScalePx(6);

        var addW = TextRenderer.MeasureText("添加账号", tinyBold).Width + ScalePx(28);
        var addR = new Rectangle(rx - addW, cy - bh / 2, addW, bh);
        var addBg = _hoveredChromeKey == "act_add" ? SwitcherPalette.BlendColor(Palette.AccentGateway, Color.White, Palette.IsDark ? 0.14 : 0.08) : Palette.AccentGateway;
        UiPaintCache.DrawRounded(g, addR, addBg, Color.Transparent, ScalePx(8));
        UiIcons.Plus(g, new Rectangle(addR.Left + ScalePx(7), cy - ScalePx(6), ScalePx(12), ScalePx(12)), Color.White);
        UiTypography.DrawCrispText(g, "添加账号", tinyBold, new Rectangle(addR.Left + ScalePx(21), addR.Top, addR.Width - ScalePx(25), addR.Height), Color.White, addBg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        _chromeHits.Add(new(addR, "act_add", null, _platform == AccountManagerPlatform.Antigravity ? "添加 / 导入反重力账号" : "添加 / 登录 Codex 账号"));
    }

    private void DrawWinBtn(Graphics g, Rectangle r, string id, string tip, bool danger)
    {
        var hov = _hoveredChromeKey == id;
        if (hov) UiPaintCache.DrawRounded(g, r, danger ? Color.FromArgb(220, 38, 38) : Palette.SurfaceHover, Color.Transparent, ScalePx(7));
        var p = UiPaintCache.Pen(hov && danger ? Color.White : Palette.TextSecondary, 1.5f, roundCap: true);
        var (cx, cy, rad) = (r.Left + r.Width / 2, r.Top + r.Height / 2, ScalePx(4));
        if (id == "win_min") g.DrawLine(p, cx - rad, cy + 1, cx + rad, cy + 1);
        else if (id == "win_max") g.DrawRectangle(p, cx - rad, cy - rad, rad * 2, rad * 2);
        else { g.DrawLine(p, cx - rad, cy - rad, cx + rad, cy + rad); g.DrawLine(p, cx + rad, cy - rad, cx - rad, cy + rad); }
        _chromeHits.Add(new(r, id, null, tip));
    }

    // ==================== Surgical Dirty-Rect Mouse Handling ====================

    private HitZone? FindChromeHit(Point pt) { for (var i = _chromeHits.Count - 1; i >= 0; i--) if (_chromeHits[i].Rect.Contains(pt)) return _chromeHits[i]; return null; }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = FindChromeHit(e.Location);
        var key = hit?.Kind;
        if (!string.Equals(key, _hoveredChromeKey, StringComparison.Ordinal))
        {
            var prevRect = _hoveredChromeRect;
            _hoveredChromeKey = key;
            _hoveredChromeRect = hit?.Rect ?? Rectangle.Empty;
            Cursor = hit is not null ? Cursors.Hand : Cursors.Default;
            if (!prevRect.IsEmpty) Invalidate(Rectangle.Inflate(prevRect, 2, 2));
            if (!_hoveredChromeRect.IsEmpty) Invalidate(Rectangle.Inflate(_hoveredChromeRect, 2, 2));
        }
        UpdateTooltip(this, hit?.Tooltip);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoveredChromeKey is not null)
        {
            var prev = _hoveredChromeRect;
            _hoveredChromeKey = null; _hoveredChromeRect = Rectangle.Empty; Cursor = Cursors.Default;
            if (!prev.IsEmpty) Invalidate(Rectangle.Inflate(prev, 2, 2));
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (_headerRect.Contains(e.Location) && FindChromeHit(e.Location) is null)
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var hit = FindChromeHit(e.Location);
        if (hit is null) return;
        switch (hit.Kind)
        {
            case "win_min": WindowState = FormWindowState.Minimized; break;
            case "win_max": WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; break;
            case "win_close": Close(); break;
            case "plat_ag": FocusPlatform(AccountManagerPlatform.Antigravity); break;
            case "plat_codex": FocusPlatform(AccountManagerPlatform.Codex); break;
            case "search_clear": _searchBox.Clear(); break;
            case "flt_All": _statusFilter = StatusFilter.All; ApplyFilterAndSort(); break;
            case "flt_Healthy": _statusFilter = StatusFilter.Healthy; ApplyFilterAndSort(); break;
            case "flt_Attention": _statusFilter = StatusFilter.Attention; ApplyFilterAndSort(); break;
            case "act_privacy": _privacyMode = !_privacyMode; _viewport.Invalidate(); Invalidate(hit.Rect); break;
            case "act_policy": ShowRefreshPolicyMenu(hit.Rect); break;
            case "act_cockpit": ImportCockpitToolsRequested?.Invoke(this, _platform); break;
            case "act_refresh_all": if (_batchRefreshing) _batchRefreshCts?.Cancel(); else _ = TriggerBatchRefreshAsync(); break;
            case "act_add":
                if (_platform == AccountManagerPlatform.Antigravity) AddAntigravityAccountRequested?.Invoke(this, (null, null));
                else ShowCodexAddMenu(hit.Rect);
                break;
        }
    }

    private void ShowRefreshPolicyMenu(Rectangle anchor)
    {
        var cfg = SwitcherSettings.Load(_appDataOverride);
        var (lockedCnt, boCnt) = QuotaRequestGuard.GetStatusCounts();
        _popupMenu.Items.Clear();
        _popupMenu.Items.Add(new ToolStripMenuItem("合规提醒：建议保持单一主账号稳定使用，降低高频切号") { Enabled = false });
        _popupMenu.Items.Add(new ToolStripSeparator());

        void AddMode(string text, QuotaPollMode mode)
        {
            var it = new ToolStripMenuItem(text) { Checked = cfg.QuotaPollMode == mode };
            it.Click += (_, _) =>
            {
                cfg.QuotaPollMode = mode;
                cfg.TrySave(_appDataOverride);
                Invalidate(_headerRect);
                SetTransientStatus($"已切换刷新策略：{text}");
            };
            _popupMenu.Items.Add(it);
        }
        AddMode("低频自动刷新（推荐）", QuotaPollMode.LowFrequency);
        AddMode("仅被动读本地缓存与日志", QuotaPollMode.PassiveOnly);
        AddMode("仅手动刷新（零自动联网）", QuotaPollMode.ManualOnly);
        _popupMenu.Items.Add(new ToolStripSeparator());

        foreach (var mins in new[] { 15, 30, 60, 120 })
        {
            var m = mins;
            var it = new ToolStripMenuItem(m == 30 ? $"自动刷新间隔：{m} 分钟（推荐）" : $"自动刷新间隔：{m} 分钟")
            {
                Checked = cfg.QuotaAutoPollIntervalMinutes == m
            };
            it.Click += (_, _) =>
            {
                cfg.QuotaAutoPollIntervalMinutes = m;
                cfg.TrySave(_appDataOverride);
                Invalidate(_headerRect);
                SetTransientStatus($"自动刷新间隔已调整为 {m} 分钟");
            };
            _popupMenu.Items.Add(it);
        }
        _popupMenu.Items.Add(new ToolStripSeparator());

        var onlyRun = new ToolStripMenuItem("仅在客户端运行时自动刷新") { Checked = cfg.PollOnlyWhenClientRunning };
        onlyRun.Click += (_, _) => { cfg.PollOnlyWhenClientRunning = !cfg.PollOnlyWhenClientRunning; cfg.TrySave(_appDataOverride); Invalidate(_headerRect); };
        _popupMenu.Items.Add(onlyRun);

        var preferCli = new ToolStripMenuItem("优先官方 agy CLI 查活跃额度") { Checked = cfg.AntigravityPreferOfficialCliQuota };
        preferCli.Click += (_, _) => { cfg.AntigravityPreferOfficialCliQuota = !cfg.AntigravityPreferOfficialCliQuota; cfg.TrySave(_appDataOverride); Invalidate(_headerRect); };
        _popupMenu.Items.Add(preferCli);

        if (boCnt > 0 || lockedCnt > 0)
        {
            _popupMenu.Items.Add(new ToolStripSeparator());
            _popupMenu.Items.Add(new ToolStripMenuItem($"当前保护态：熔断锁定 {lockedCnt} / 限流退避 {boCnt}") { Enabled = false });
            if (boCnt > 0)
            {
                _popupMenu.Items.Add("清除全部临时限流退避", null, (_, _) =>
                {
                    QuotaRequestGuard.ClearAllBackoffs();
                    ReloadAccountsFromStore();
                    Invalidate(_headerRect);
                    SetTransientStatus("已清除全部临时限流退避计时。");
                });
            }
        }
        ModernMenuStyling.Apply(_popupMenu, Palette, CornerStyle);
        _popupMenu.Show(this, new Point(anchor.Left, anchor.Bottom + 4));
    }

    private void ShowCodexAddMenu(Rectangle anchor)
    {
        _popupMenu.Items.Clear();
        _popupMenu.Items.Add("🌐 浏览器登录新账号 (codex login)…", null, (_, _) => LoginCodexBrowserRequested?.Invoke(this, EventArgs.Empty));
        _popupMenu.Items.Add("📂 导入 auth.json 文件…", null, (_, _) => AddCodexAccountRequested?.Invoke(this, EventArgs.Empty));
        _popupMenu.Items.Add("🚀 从 Cockpit Tools 导入 Codex 账号", null, (_, _) => ImportCockpitToolsRequested?.Invoke(this, AccountManagerPlatform.Codex));
        ModernMenuStyling.Apply(_popupMenu, Palette, CornerStyle);
        _popupMenu.Show(this, new Point(anchor.Left, anchor.Bottom + 4));
    }

    // ==================== Account Actions ====================

    private async Task RefreshSingleAccountAsync(AccountCardViewModel vm, bool bypassManualDebounce = false)
    {
        if (_isPreviewFixture) return;
        if (vm.IsPendingOAuth) { AddAntigravityAccountRequested?.Invoke(this, (vm.Email, vm.Notes)); return; }
        if (vm.Platform == AccountManagerPlatform.Codex) { SetTransientStatus("正在刷新 Codex 配额…"); RefreshCodexStatusRequested?.Invoke(this, EventArgs.Empty); return; }
        if (!_refreshingKeys.Add(vm.AccountKey)) return;
        _viewport.Invalidate();
        SetTransientStatus($"正在刷新 {MaskEmail(vm.Email)}…", 15);
        try
        {
            var settings = SwitcherSettings.Load(_appDataOverride);
            var rec = AntigravityVault.LoadAccount(vm.AccountKey, _appDataOverride) ?? vm.RawAntigravity;
            if (rec is null) return;
            var (_, _, err) = await Task.Run(() => AntigravitySwitchCoordinator.RefreshAccountTokenAndQuotaAsync(
                rec, _appDataOverride, CancellationToken.None,
                isManual: true, bypassManualDebounce: bypassManualDebounce,
                isActiveDesktopAccount: vm.IsActive, settings: settings));
            if (IsDisposed) return;
            ReloadAccountsFromStore();
            AccountsMutated?.Invoke(this, EventArgs.Empty);
            SetTransientStatus(string.IsNullOrWhiteSpace(err) ? $"已刷新：{MaskEmail(vm.Email)}" : $"{MaskEmail(vm.Email)}：{err}", 8);
        }
        finally { _refreshingKeys.Remove(vm.AccountKey); if (!IsDisposed) { Invalidate(_headerRect); _viewport.Invalidate(); } }
    }

    private async Task UnlockAndRetryAccountAsync(AccountCardViewModel vm)
    {
        if (_isPreviewFixture || vm.Platform != AccountManagerPlatform.Antigravity) return;
        AntigravitySwitchCoordinator.UnlockAccountForRetry(vm.AccountKey, _appDataOverride);
        ReloadAccountsFromStore();
        await RefreshSingleAccountAsync(vm, bypassManualDebounce: true);
    }

    private async Task TriggerBatchRefreshAsync()
    {
        if (_isPreviewFixture) return;
        if (_platform == AccountManagerPlatform.Codex) { SetTransientStatus("正在刷新 Codex 配额…"); RefreshCodexStatusRequested?.Invoke(this, EventArgs.Empty); return; }
        if (_batchRefreshing) return;
        var targets = _filteredItems.Where(a => !a.IsPendingOAuth).ToList();
        if (targets.Count == 0) { SetTransientStatus("没有可刷新的已授权账号。"); return; }

        _batchRefreshing = true;
        _batchRefreshCts?.Dispose();
        _batchRefreshCts = new CancellationTokenSource();
        var ct = _batchRefreshCts.Token;
        UiMotionClock.Request(_spinAnimKey, dt =>
        {
            if (IsDisposed || !_batchRefreshing) return false;
            _refreshSpinDeg = (_refreshSpinDeg + 360f * dt) % 360f;
            Invalidate(_toolbarRect);
            return true;
        });
        Invalidate(_toolbarRect);

        // Stage 4: Strictly serial single-concurrency refresh, hard-skipping locked/cooling accounts.
        int done = 0, ok = 0, skipped = 0;
        var settings = SwitcherSettings.Load(_appDataOverride);
        try
        {
            SetTransientStatus($"串行按需刷新中 0/{targets.Count}…", 60);
            foreach (var vm in targets)
            {
                if (IsDisposed || ct.IsCancellationRequested) break;
                var rec = AntigravityVault.LoadAccount(vm.AccountKey, _appDataOverride) ?? vm.RawAntigravity;
                if (rec is null) { done++; continue; }

                if (rec.IsCircuitLocked)
                {
                    skipped++;
                    done++;
                    SetTransientStatus($"串行刷新 {done}/{targets.Count}（跳过受限/锁定 {skipped}）…", 30);
                    continue;
                }

                var preDec = QuotaRequestGuard.EvaluateAccountProbe(
                    "antigravity", rec.AccountKey, isManual: false,
                    (AntigravityQuotaService.GetCachedQuota(rec.AccountKey) ?? rec.PersistedQuota)?.SampledAtUtc,
                    rec.IsCircuitLocked, rec.EffectiveLockReason);
                if (!preDec.Allowed)
                {
                    skipped++;
                    done++;
                    SetTransientStatus($"串行刷新 {done}/{targets.Count}（跳过冷却/退避 {skipped}）…", 30);
                    continue;
                }

                _refreshingKeys.Add(vm.AccountKey);
                _viewport.Invalidate();
                try
                {
                    var (_, _, err) = await Task.Run(() => AntigravitySwitchCoordinator.RefreshAccountTokenAndQuotaAsync(
                        rec, _appDataOverride, ct,
                        isManual: false, isActiveDesktopAccount: vm.IsActive, settings: settings), ct);
                    if (string.IsNullOrWhiteSpace(err)) ok++;
                }
                catch (OperationCanceledException) { break; }
                finally
                {
                    _refreshingKeys.Remove(vm.AccountKey);
                    done++;
                    if (!IsDisposed)
                    {
                        ReloadAccountsFromStore();
                        SetTransientStatus($"串行刷新 {done}/{targets.Count}（成功 {ok} / 跳过 {skipped}）…", 30);
                    }
                }
            }

            if (!IsDisposed)
            {
                _refreshingKeys.Clear();
                ReloadAccountsFromStore();
                AccountsMutated?.Invoke(this, EventArgs.Empty);
                SetTransientStatus(ct.IsCancellationRequested
                    ? $"已停止（{done}/{targets.Count}，成功 {ok}，跳过 {skipped}）"
                    : $"串行刷新完成：{ok} 正常，跳过 {skipped}（冷却/受限）", 8);
            }
        }
        finally { _batchRefreshing = false; _refreshingKeys.Clear(); if (!IsDisposed) { Invalidate(_toolbarRect); Invalidate(_headerRect); } }
    }

    private void TriggerPrimaryCardAction(AccountCardViewModel vm)
    {
        if (vm.IsPendingOAuth) { AddAntigravityAccountRequested?.Invoke(this, (vm.Email, vm.Notes)); return; }
        if (vm.Platform == AccountManagerPlatform.Antigravity) SwitchAntigravityRequested?.Invoke(this, vm.AccountKey);
        else SwitchCodexRequested?.Invoke(this, vm.AccountKey);
    }

    private void ShowCardContextMenu(AccountCardViewModel vm, Point pt)
    {
        _popupMenu.Items.Clear();
        _popupMenu.Items.Add(vm.IsPendingOAuth ? "继续 Google OAuth 授权…" : (vm.IsActive ? "重新应用当前账号" : "切换到此账号"), null, (_, _) => TriggerPrimaryCardAction(vm));
        if (!vm.IsPendingOAuth)
        {
            _popupMenu.Items.Add("刷新配额（防抖 60s）", null, (_, _) => _ = RefreshSingleAccountAsync(vm));
            if (vm.Platform == AccountManagerPlatform.Antigravity
                && (vm.IsForbidden || vm.AuthLocked || vm.NeedsWebValidation || (vm.BackoffUntilUtc.HasValue && vm.BackoffUntilUtc.Value > QuotaRequestGuard.UtcNow)))
            {
                _popupMenu.Items.Add("🔓 解除锁定并重试", null, (_, _) => _ = UnlockAndRetryAccountAsync(vm));
            }
            _popupMenu.Items.Add("以此账号独立多开窗口", null, (_, _) => { if (vm.Platform == AccountManagerPlatform.Antigravity) MultiOpenAntigravityRequested?.Invoke(this, vm.AccountKey); else MultiOpenCodexRequested?.Invoke(this, vm.AccountKey); });
        }
        _popupMenu.Items.Add(new ToolStripSeparator());
        _popupMenu.Items.Add("编辑备注与标签…", null, (_, _) => EditNotes(vm));
        _popupMenu.Items.Add("查看详细信息…", null, (_, _) => ShowDetails(vm));
        if (!vm.IsPendingOAuth) _popupMenu.Items.Add("导出账号 JSON…", null, (_, _) => ExportAccount(vm));
        _popupMenu.Items.Add(new ToolStripSeparator());
        _popupMenu.Items.Add("从本地移除", null, (_, _) => DeleteAccount(vm));
        ModernMenuStyling.Apply(_popupMenu, Palette, CornerStyle);
        _popupMenu.Show(_viewport, pt);
    }

    private void EditNotes(AccountCardViewModel vm)
    {
        if (_isPreviewFixture) return;
        using var dlg = new EditNotesDialog(Palette, vm);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var tags = dlg.TagsText.Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var saved = vm.Platform == AccountManagerPlatform.Antigravity ? AntigravityVault.UpdateAccountMetadata(vm.AccountKey, dlg.NotesText, tags, _appDataOverride) : CodexAuthVault.UpdateAccountMetadata(vm.AccountKey, dlg.NotesText, tags, _appDataOverride);
        if (saved) { ReloadAccountsFromStore(); SetTransientStatus($"已更新备注：{MaskEmail(vm.Email)}"); }
    }

    private void ShowDetails(AccountCardViewModel vm)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"平台：{(vm.Platform == AccountManagerPlatform.Antigravity ? "Antigravity" : "Codex")}   邮箱：{vm.Email}");
        sb.AppendLine($"状态：{(vm.IsPendingOAuth ? "待 OAuth 授权" : vm.IsActive ? "当前激活使用中" : "已保存备用")}   等级：{vm.Tier ?? "未授权"}");
        if (!string.IsNullOrWhiteSpace(vm.Notes)) sb.AppendLine($"备注：{vm.Notes}");
        if (vm.Tags.Count > 0) sb.AppendLine($"标签：{string.Join(" / ", vm.Tags)}");
        if (vm.AvailableAiCredits.HasValue) sb.AppendLine($"可用 AI 积分：{vm.AvailableAiCredits.Value:N0}");
        if (vm.RawAntigravity is { } ag && !string.IsNullOrWhiteSpace(ag.ProjectId)) sb.AppendLine($"GCP Project：{ag.ProjectId}（Enterprise ToS: {(ag.IsGcpTos ? "是" : "否")}）");
        if (vm.NeedsWebValidation) sb.AppendLine($"\n【网页验证链接】\n{vm.ValidationUrl ?? "暂无"}");
        if (vm.AuthLocked || vm.IsForbidden)
            sb.AppendLine($"\n【熔断保护】已锁定自动探测（原因：{vm.ForbiddenReason ?? "账号受限/授权失效"}）。完成官方处理后请右键「解除锁定并重试」。");
        if (vm.BackoffUntilUtc is { } bo && bo > QuotaRequestGuard.UtcNow)
            sb.AppendLine($"\n【限流退避】{vm.BackoffReason ?? "429/5xx"}，下次允许刷新时间：{bo.ToLocalTime():HH:mm:ss}");
        if (!string.IsNullOrWhiteSpace(vm.LastQuotaError)) sb.AppendLine($"\n【最近错误】{vm.LastQuotaError}");
        if (vm.QuotaCells.Count > 0) { sb.AppendLine("\n【配额明细】"); foreach (var c in vm.QuotaCells) sb.AppendLine($"  • {c.FullLabel}：{c.Percent:0.#}%（重置：{c.ResetText}）"); }
        if (vm.RefreshedAtUtc.HasValue) sb.AppendLine($"\n最后刷新：{vm.RefreshedAtUtc.Value.ToLocalTime():yyyy/MM/dd HH:mm:ss}");
        sb.AppendLine("\n【合规提示】官方服务条款对多账号并行与高频切换有明确限制，保持单一主账号稳定使用并降低自动化频率最安全。");

        using var dlg = new AccountDetailsDialog(Palette, vm, sb.ToString(),
            onEditNotes: () => EditNotes(vm),
            onMultiOpen: () => { if (vm.Platform == AccountManagerPlatform.Antigravity) MultiOpenAntigravityRequested?.Invoke(this, vm.AccountKey); else MultiOpenCodexRequested?.Invoke(this, vm.AccountKey); },
            onExport: () => ExportAccount(vm));
        dlg.ShowDialog(this);
    }

    private sealed class EditNotesDialog : ModernFormBase
    {
        private readonly TextBox _notesBox = new(), _tagsBox = new();
        public string NotesText => _notesBox.Text;
        public string TagsText => _tagsBox.Text;

        public EditNotesDialog(SwitcherPalette palette, AccountCardViewModel vm) : base(palette)
        {
            StartPosition = FormStartPosition.CenterParent;
            TopMost = true;
            ShowInTaskbar = false;
            DragHeaderHeight = 52;
            Font = UiPaintCache.PixelFont(12.2, false, DeviceDpi);
            ClientSize = new Size(ScalePx(430), ScalePx(250));
            Controls.Add(CreateModernHeader("编辑备注与标签", vm.Email, Palette.AccentAntigravity, heightDip: 52));

            var pad = ScalePx(18);
            var fullW = ClientSize.Width - pad * 2;
            Controls.Add(new Label { Text = "账号备注：", ForeColor = Palette.TextSecondary, Font = UiPaintCache.PixelFont(11.6, true, DeviceDpi), AutoSize = true, Location = new Point(pad, ScalePx(64)), Tag = "themed_sub" });
            _notesBox.Text = vm.Notes ?? "";
            _notesBox.PlaceholderText = "例如：主力开发号…";
            var nWrap = WrapRoundedInput(_notesBox, pad: new Padding(10, 6, 10, 6));
            nWrap.SetBounds(pad, ScalePx(86), fullW, ScalePx(34));
            Controls.Add(nWrap);

            Controls.Add(new Label { Text = "标签（逗号分隔）：", ForeColor = Palette.TextSecondary, Font = UiPaintCache.PixelFont(11.6, true, DeviceDpi), AutoSize = true, Location = new Point(pad, ScalePx(130)), Tag = "themed_sub" });
            _tagsBox.Text = string.Join(", ", vm.Tags);
            _tagsBox.PlaceholderText = "例如：主力, 备用, PRO";
            var tWrap = WrapRoundedInput(_tagsBox, pad: new Padding(10, 6, 10, 6));
            tWrap.SetBounds(pad, ScalePx(152), fullW, ScalePx(34));
            Controls.Add(tWrap);

            var cancel = MakeFlatButton("取消");
            cancel.DialogResult = DialogResult.Cancel;
            cancel.SetBounds(ClientSize.Width - pad - ScalePx(82), ScalePx(200), ScalePx(82), ScalePx(34));
            var ok = MakeFlatButton("保存", primary: true, accentOverride: Palette.AccentAntigravity);
            ok.DialogResult = DialogResult.OK;
            ok.SetBounds(cancel.Left - ScalePx(90), ScalePx(200), ScalePx(82), ScalePx(34));
            Controls.AddRange([ok, cancel]);
            AcceptButton = ok;
            CancelButton = cancel;
        }
    }

    private sealed class AccountDetailsDialog : ModernFormBase
    {
        public AccountDetailsDialog(SwitcherPalette palette, AccountCardViewModel vm, string detailText, Action onEditNotes, Action onMultiOpen, Action onExport) : base(palette)
        {
            StartPosition = FormStartPosition.CenterParent;
            TopMost = true;
            ShowInTaskbar = false;
            DragHeaderHeight = 52;
            Font = UiPaintCache.PixelFont(12.2, false, DeviceDpi);
            ClientSize = new Size(ScalePx(520), ScalePx(416));
            Controls.Add(CreateModernHeader("账号详情", vm.Email, Palette.AccentAntigravity, heightDip: 52));

            var pad = ScalePx(18);
            var fullW = ClientSize.Width - pad * 2;
            var box = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Text = detailText,
                Font = UiPaintCache.PixelFont(11.8, false, DeviceDpi, mono: true)
            };
            var boxWrap = WrapRoundedInput(box, pad: new Padding(10, 8, 10, 8));
            boxWrap.SetBounds(pad, ScalePx(64), fullW, ScalePx(292));
            Controls.Add(boxWrap);

            var by = ScalePx(368);
            var bNote = MakeFlatButton("编辑备注"); bNote.SetBounds(pad, by, ScalePx(86), ScalePx(34)); bNote.Click += (_, _) => { Close(); onEditNotes(); };
            var bMulti = MakeFlatButton("独立多开"); bMulti.SetBounds(pad + ScalePx(94), by, ScalePx(86), ScalePx(34)); bMulti.Enabled = !vm.IsPendingOAuth; bMulti.Click += (_, _) => { Close(); onMultiOpen(); };
            var bExp = MakeFlatButton("导出 JSON"); bExp.SetBounds(pad + ScalePx(188), by, ScalePx(92), ScalePx(34)); bExp.Enabled = !vm.IsPendingOAuth; bExp.Click += (_, _) => { Close(); onExport(); };
            var bClose = MakeFlatButton("关闭", primary: true, accentOverride: Palette.AccentAntigravity); bClose.DialogResult = DialogResult.OK; bClose.SetBounds(ClientSize.Width - pad - ScalePx(84), by, ScalePx(84), ScalePx(34));
            Controls.AddRange([bNote, bMulti, bExp, bClose]);
            AcceptButton = bClose;
            CancelButton = bClose;
        }
    }

    private void ExportAccount(AccountCardViewModel vm)
    {
        var safe = new string(vm.Email.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray());
        using var sfd = new SaveFileDialog { Title = "导出账号 JSON", Filter = "JSON 文件 (*.json)|*.json", FileName = $"{(vm.Platform == AccountManagerPlatform.Antigravity ? "antigravity" : "codex")}-{safe}.json" };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;
        if (vm.Platform == AccountManagerPlatform.Antigravity)
        {
            var rec = AntigravityVault.LoadAccount(vm.AccountKey, _appDataOverride) ?? vm.RawAntigravity;
            if (rec is null) return;
            File.WriteAllText(sfd.FileName, AntigravityVault.SerializeAccountsForExport([rec]), Encoding.UTF8);
            SetTransientStatus($"已导出：{Path.GetFileName(sfd.FileName)}");
        }
        else if (CodexAuthVault.TryExportSavedAccount(vm.AccountKey, sfd.FileName, CodexConfigService.ResolveCodexHome(_codexHomeOverride), _appDataOverride, out var msg)) SetTransientStatus(msg);
        else MessageBox.Show(this, msg, "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void DeleteAccount(AccountCardViewModel vm)
    {
        if (_isPreviewFixture) return;
        if (MessageBox.Show(this, $"确认从本地保险箱移除账号：\n{vm.Email}\n\n（不影响云端或 Cockpit 原数据）", "确认移除", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        var settings = SwitcherSettings.Load(_appDataOverride);
        var ok = vm.Platform == AccountManagerPlatform.Antigravity ? AntigravityVault.RemoveAccount(vm.AccountKey, settings, _appDataOverride) : CodexAuthVault.RemoveSavedAccount(vm.AccountKey, settings, _appDataOverride);
        if (ok) { ReloadAccountsFromStore(); AccountsMutated?.Invoke(this, EventArgs.Empty); SetTransientStatus($"已移除：{MaskEmail(vm.Email)}"); }
    }

    private string MaskEmail(string email) => !_privacyMode || string.IsNullOrWhiteSpace(email) ? email : (email.IndexOf('@') is > 2 and var at ? $"{email[..2]}***{email[at..]}" : "***");

    private void UpdateTooltip(Control target, string? tip)
    {
        if (string.Equals(_lastTooltipText, tip, StringComparison.Ordinal)) return;
        _lastTooltipText = tip;
        if (string.IsNullOrWhiteSpace(tip)) _toolTip.Hide(target); else _toolTip.SetToolTip(target, tip);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { UiMotionClock.Cancel(_spinAnimKey); _batchRefreshCts?.Cancel(); _batchRefreshCts?.Dispose(); _popupMenu.Dispose(); _toolTip.Dispose(); }
        base.Dispose(disposing);
    }

    // ==================== High-FPS Dirty-Rect Circular Cards Viewport ====================

    private sealed class CardsViewport : Control
    {
        private readonly AccountManagerForm _owner;
        private readonly List<HitZone> _hits = [];
        private readonly List<(Rectangle Rect, string Key)> _cards = [];
        private int _scrollY, _contentH, _dragStartY, _dragStartScroll;
        private Rectangle _sbTrack, _sbThumb, _hoveredRect;
        private bool _draggingThumb;
        private string? _hoveredId;

        public CardsViewport(AccountManagerForm owner)
        {
            _owner = owner;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = owner.Palette.Surface;
            TabStop = true;
        }

        public void ResetLayoutAndInvalidate() { _cards.Clear(); _scrollY = Math.Max(0, Math.Min(_scrollY, Math.Max(0, _contentH - Height))); Invalidate(); }
        internal void RenderDirect(Graphics g) => PaintCore(g, Rectangle.Empty);

        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); ScrollTo(_scrollY - (e.Delta > 0 ? _owner.ScalePx(72) : -_owner.ScalePx(72))); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.PageDown) ScrollTo(_scrollY + Math.Max(120, Height - 60));
            else if (e.KeyCode == Keys.PageUp) ScrollTo(_scrollY - Math.Max(120, Height - 60));
            else if (e.KeyCode == Keys.Home) ScrollTo(0);
            else if (e.KeyCode == Keys.End) ScrollTo(_contentH);
        }

        private void ScrollTo(int y) { var c = Math.Clamp(y, 0, Math.Max(0, _contentH - Height)); if (c != _scrollY) { _scrollY = c; Invalidate(); } }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); Focus();
            if (e.Button != MouseButtons.Left) return;
            if (_sbThumb.Contains(e.Location)) { _draggingThumb = true; _dragStartY = e.Y; _dragStartScroll = _scrollY; Capture = true; }
            else if (_sbTrack.Contains(e.Location)) ScrollTo((int)Math.Round(Math.Clamp((double)(e.Y - _sbTrack.Top - _sbThumb.Height / 2) / Math.Max(1, _sbTrack.Height - _sbThumb.Height), 0, 1) * Math.Max(1, _contentH - Height)));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_draggingThumb) { ScrollTo(_dragStartScroll + (int)Math.Round((double)(e.Y - _dragStartY) / Math.Max(1, _sbTrack.Height - _sbThumb.Height) * Math.Max(1, _contentH - Height))); return; }
            var hit = FindHit(e.Location);
            var id = hit is null ? null : $"{hit.Kind}:{hit.Payload}";
            if (!string.Equals(id, _hoveredId, StringComparison.Ordinal))
            {
                var prev = _hoveredRect;
                _hoveredId = id;
                _hoveredRect = hit?.Rect ?? Rectangle.Empty;
                Cursor = hit is not null && hit.Kind != "quota_tip" ? Cursors.Hand : Cursors.Default;
                if (!prev.IsEmpty) Invalidate(Rectangle.Inflate(prev, 2, 2));
                if (!_hoveredRect.IsEmpty) Invalidate(Rectangle.Inflate(_hoveredRect, 2, 2));
            }
            _owner.UpdateTooltip(this, hit?.Tooltip);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoveredId is not null) { var p = _hoveredRect; _hoveredId = null; _hoveredRect = Rectangle.Empty; Cursor = Cursors.Default; if (!p.IsEmpty) Invalidate(Rectangle.Inflate(p, 2, 2)); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_draggingThumb) { _draggingThumb = false; Capture = false; return; }
            if (e.Button == MouseButtons.Right)
            {
                foreach (var (r, k) in _cards) if (r.Contains(e.Location)) { var ctx = _owner._filteredItems.FirstOrDefault(a => a.AccountKey.Equals(k, StringComparison.OrdinalIgnoreCase)); if (ctx is not null) _owner.ShowCardContextMenu(ctx, e.Location); return; }
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            var hit = FindHit(e.Location);
            if (hit is null || string.IsNullOrWhiteSpace(hit.Payload) || hit.Kind == "quota_tip") return;
            var vm = _owner._filteredItems.FirstOrDefault(a => a.AccountKey.Equals(hit.Payload, StringComparison.OrdinalIgnoreCase));
            if (vm is null) return;

            switch (hit.Kind)
            {
                case "card_switch": _owner.TriggerPrimaryCardAction(vm); break;
                case "card_refresh":
                    _ = vm.Platform == AccountManagerPlatform.Antigravity
                        && (vm.NeedsWebValidation || vm.IsForbidden || vm.AuthLocked || (vm.BackoffUntilUtc.HasValue && vm.BackoffUntilUtc.Value > QuotaRequestGuard.UtcNow))
                        ? _owner.UnlockAndRetryAccountAsync(vm)
                        : _owner.RefreshSingleAccountAsync(vm);
                    break;
                case "card_detail": _owner.ShowDetails(vm); break;
                case "card_delete": _owner.DeleteAccount(vm); break;
                case "card_web_verify": if (!string.IsNullOrWhiteSpace(vm.ValidationUrl)) try { Process.Start(new ProcessStartInfo(vm.ValidationUrl) { UseShellExecute = true }); _owner.SetTransientStatus("已打开验证页，验证完成后直接点击卡片右下角 ↻ 刷新即可解锁复检。"); } catch { } break;
                case "card_copy_verify": if (!string.IsNullOrWhiteSpace(vm.ValidationUrl)) try { Clipboard.SetText(vm.ValidationUrl); _owner.SetTransientStatus("已复制验证链接，验证完成后点击卡片 ↻ 刷新即可复检。"); } catch { } break;
            }
        }

        private HitZone? FindHit(Point pt) { for (var i = _hits.Count - 1; i >= 0; i--) if (_hits[i].Rect.Contains(pt)) return _hits[i]; return null; }

        private readonly Dictionary<(int Dpi, string Text), int> _measureCache = new();
        private bool _recordHits = true;

        private int MeasureCached(string text, Font font)
        {
            var key = (_owner.DeviceDpi, text);
            if (_measureCache.TryGetValue(key, out var w)) return w;
            w = TextRenderer.MeasureText(text, font).Width;
            if (_measureCache.Count < 64) _measureCache[key] = w;
            return w;
        }

        protected override void OnPaint(PaintEventArgs e) => PaintCore(e.Graphics, e.ClipRectangle);

        private void PaintCore(Graphics g, Rectangle clipRect)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            var items = _owner._filteredItems;
            if (items.Count == 0)
            {
                g.Clear(_owner.Palette.Surface);
                _hits.Clear(); _cards.Clear(); _sbTrack = _sbThumb = Rectangle.Empty;
                _contentH = Height; DrawEmpty(g); return;
            }

            var partial = !clipRect.IsEmpty && (clipRect.Width < Width || clipRect.Height < Height) && _cards.Count > 0;
            if (partial)
            {
                g.FillRectangle(UiPaintCache.Brush(_owner.Palette.Surface), clipRect);
            }
            else
            {
                g.Clear(_owner.Palette.Surface);
                _hits.Clear(); _cards.Clear(); _sbTrack = _sbThumb = Rectangle.Empty;
            }
            _recordHits = !partial;

            var usableW = Math.Max(240, Width - _owner.ScalePx(10));
            var gap = _owner.ScalePx(14);
            var cols = usableW >= _owner.ScalePx(1240) ? 4 : usableW >= _owner.ScalePx(740) ? 3 : 2;
            var cardW = (usableW - gap * (cols - 1)) / cols;
            var cardH = _owner.ScalePx(264);
            var rows = (items.Count + cols - 1) / cols;
            var y = _owner.ScalePx(2);

            for (var r = 0; r < rows; r++)
            {
                var sy = y - _scrollY;
                if (sy + cardH >= -20 && sy <= Height + 20)
                {
                    for (var c = 0; c < cols && r * cols + c < items.Count; c++)
                    {
                        var vm = items[r * cols + c];
                        var cr = new Rectangle(c * (cardW + gap), sy, cardW, cardH);
                        if (!partial) _cards.Add((cr, vm.AccountKey));
                        if (!partial || cr.IntersectsWith(clipRect)) DrawCard(g, vm, cr);
                    }
                }
                y += cardH + gap;
            }
            _recordHits = true;

            _contentH = y + _owner.ScalePx(4);
            var maxS = Math.Max(0, _contentH - Height);
            if (_scrollY > maxS) _scrollY = maxS;
            if (_contentH > Height)
            {
                var sbW = _owner.ScalePx(6);
                _sbTrack = new Rectangle(Width - sbW - _owner.ScalePx(2), _owner.ScalePx(4), sbW, Height - _owner.ScalePx(8));
                var th = Math.Max(_owner.ScalePx(36), (int)Math.Round((double)Height / _contentH * _sbTrack.Height));
                _sbThumb = new Rectangle(_sbTrack.Left, _sbTrack.Top + (int)Math.Round((double)_scrollY / Math.Max(1, maxS) * (_sbTrack.Height - th)), sbW, th);
                if (!partial || _sbTrack.IntersectsWith(clipRect))
                    UiPaintCache.DrawRounded(g, _sbThumb, _draggingThumb ? _owner.Palette.AccentGateway : (_owner.Palette.IsDark ? Color.FromArgb(71, 85, 105) : Color.FromArgb(203, 213, 225)), Color.Transparent, sbW / 2);
            }
        }

        private void DrawEmpty(Graphics g)
        {
            var pal = _owner.Palette; var dpi = _owner.DeviceDpi;
            var r = new Rectangle((Width - Math.Min(_owner.ScalePx(400), Width - 32)) / 2, Math.Max(_owner.ScalePx(40), (Height - _owner.ScalePx(110)) / 3), Math.Min(_owner.ScalePx(400), Width - 32), _owner.ScalePx(110));
            UiPaintCache.DrawRounded(g, r, pal.CardBackground, pal.Border, _owner.ScalePx(14));
            UiTypography.DrawCrispText(g, _owner._allItems.Count == 0 ? $"暂无 {(_owner._platform == AccountManagerPlatform.Antigravity ? "Antigravity" : "Codex")} 账号" : "没有匹配的账号", UiPaintCache.PixelFont(13.0, true, dpi), new Rectangle(r.Left + 16, r.Top + 22, r.Width - 32, 26), pal.TextPrimary, pal.CardBackground, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            UiTypography.DrawCrispText(g, _owner._allItems.Count == 0 ? "点击右上角「添加账号」或「Cockpit导入」即可同步。" : "请清空搜索或切换筛选条件。", UiPaintCache.PixelFont(12.0, false, dpi), new Rectangle(r.Left + 16, r.Top + 54, r.Width - 32, 34), pal.TextSecondary, pal.CardBackground, TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        }

        private void DrawCard(Graphics g, AccountCardViewModel vm, Rectangle cardRect)
        {
            var pal = _owner.Palette; var dpi = _owner.DeviceDpi;
            var pad = _owner.ScalePx(13);
            var activeAccent = vm.Platform == AccountManagerPlatform.Antigravity ? pal.AccentGateway : pal.AccentAccount;
            var cardBg = pal.CardBackground;
            UiPaintCache.DrawRounded(g, cardRect, cardBg, vm.IsActive ? activeAccent : pal.Border, _owner.ScalePx(14), vm.IsActive ? 2.0f : 1.0f);

            var (innerL, innerR) = (cardRect.Left + pad, cardRect.Right - pad);
            var innerW = innerR - innerL;
            var hTop = cardRect.Top + _owner.ScalePx(11);
            var hH = _owner.ScalePx(24);
            var hCy = hTop + hH / 2;
            var br = innerR;

            if (!string.IsNullOrWhiteSpace(vm.Tier)) br = DrawBadgeR(g, br, hCy, vm.Tier, GetTierColors(vm.Tier, pal)) - _owner.ScalePx(5);
            if (vm.IsActive) br = DrawBadgeR(g, br, hCy, "当前", (Color.FromArgb(16, 185, 129), Color.White)) - _owner.ScalePx(5);

            var emailR = new Rectangle(innerL, hTop, Math.Max(30, br - innerL - _owner.ScalePx(4)), hH);
            UiTypography.DrawCrispText(g, _owner.MaskEmail(vm.Email), UiPaintCache.PixelFont(13.0, true, dpi), emailR, pal.TextPrimary, cardBg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            if (_recordHits && !_owner._privacyMode) _hits.Add(new(emailR, "card_detail", vm.AccountKey, string.IsNullOrWhiteSpace(vm.Notes) ? $"{vm.Email}（点击查看详情 / 右键更多操作）" : $"{vm.Email}\n备注：{vm.Notes}"));

            // Center Circular Status & Quota Ring
            var isRef = _owner._refreshingKeys.Contains(vm.AccountKey);
            var ringD = _owner.ScalePx(116);
            var ringR = new Rectangle(cardRect.Left + (cardRect.Width - ringD) / 2, hTop + hH + _owner.ScalePx(8), ringD, ringD);
            DrawRing(g, vm, ringR, isRef);

            // Middle Compact Strip
            var fH = _owner.ScalePx(30);
            var fTop = cardRect.Bottom - _owner.ScalePx(11) - fH;
            var stripR = new Rectangle(innerL, ringR.Bottom + _owner.ScalePx(8), innerW, Math.Max(_owner.ScalePx(24), fTop - _owner.ScalePx(8) - ringR.Bottom - _owner.ScalePx(8)));

            if (vm.NeedsWebValidation) DrawVerifyBtns(g, vm, stripR, cardBg);
            else if (vm.QuotaCells.Count > 0) DrawQuotaChips(g, vm, stripR);
            else
            {
                var hint = !string.IsNullOrWhiteSpace(vm.Notes) ? $"备注：{vm.Notes}" : (vm.IsExpired ? "登录令牌已过期 · 请重新登录" : vm.IsPendingOAuth ? "点击下方「去授权」完成 Google 登录" : "");
                if (!string.IsNullOrEmpty(hint)) UiTypography.DrawCrispText(g, hint, UiPaintCache.PixelFont(11.0, false, dpi), stripR, pal.TextSecondary, cardBg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }

            // Slim Bottom Footer
            var fCy = fTop + fH / 2;
            var swR = new Rectangle(innerL, fCy - _owner.ScalePx(13), _owner.ScalePx(68), _owner.ScalePx(26));
            var swHov = _hoveredId == $"card_switch:{vm.AccountKey}";
            var accentForBtn = vm.IsPendingOAuth ? pal.AccentAntigravity : activeAccent;
            var swBg = vm.IsActive ? pal.GetSoftTint(Color.FromArgb(16, 185, 129)) : (swHov ? accentForBtn : pal.GetSoftTint(accentForBtn));
            var swFg = vm.IsActive ? (pal.IsDark ? Color.FromArgb(110, 231, 183) : Color.FromArgb(5, 150, 105)) : (swHov ? Color.White : accentForBtn);
            UiPaintCache.DrawRounded(g, swR, swBg, Color.Transparent, swR.Height / 2);
            var tinyBold = UiPaintCache.PixelFont(11.0, true, dpi);
            if (vm.IsActive || vm.IsPendingOAuth)
                UiTypography.DrawCrispText(g, vm.IsPendingOAuth ? "去授权" : "使用中", tinyBold, swR, swFg, swBg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            else
            {
                UiIcons.Play(g, new Rectangle(swR.Left + _owner.ScalePx(9), swR.Top + (swR.Height - _owner.ScalePx(10)) / 2, _owner.ScalePx(10), _owner.ScalePx(10)), swFg);
                UiTypography.DrawCrispText(g, "切换", tinyBold, new Rectangle(swR.Left + _owner.ScalePx(20), swR.Top, swR.Width - _owner.ScalePx(24), swR.Height), swFg, swBg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
            if (_recordHits) _hits.Add(new(swR, "card_switch", vm.AccountKey, vm.IsPendingOAuth ? "打开 OAuth 授权完成登录" : (vm.IsActive ? "重新应用当前账号" : $"切换到 {vm.Email}")));

            var icSz = _owner.ScalePx(26); var icGap = _owner.ScalePx(4);
            var delR = new Rectangle(innerR - icSz, fCy - icSz / 2, icSz, icSz);
            var infR = new Rectangle(delR.Left - icGap - icSz, fCy - icSz / 2, icSz, icSz);
            var refR = new Rectangle(infR.Left - icGap - icSz, fCy - icSz / 2, icSz, icSz);
            DrawFooterIcon(g, refR, "card_refresh", vm.AccountKey, vm.IsPendingOAuth ? "去授权" : "刷新配额", UiIcons.Refresh, false, isRef ? activeAccent : null);
            DrawFooterIcon(g, infR, "card_detail", vm.AccountKey, "详情 / 备注 / 导出 / 多开", UiIcons.Info, false);
            DrawFooterIcon(g, delR, "card_delete", vm.AccountKey, "移除账号", UiIcons.Trash, true);

            var tLeft = swR.Right + _owner.ScalePx(8);
            var tRight = refR.Left - _owner.ScalePx(6);
            if (tRight - tLeft > _owner.ScalePx(32))
            {
                var tLbl = isRef ? "刷新中…" : (vm.RefreshedAtUtc is { } u ? (u.ToLocalTime().Date == DateTime.Today ? u.ToLocalTime().ToString("HH:mm") : u.ToLocalTime().ToString("MM/dd HH:mm")) : "");
                if (!string.IsNullOrEmpty(tLbl)) UiTypography.DrawCrispText(g, tLbl, UiPaintCache.PixelFont(11.0, false, dpi), new Rectangle(tLeft, fTop, tRight - tLeft, fH), isRef ? activeAccent : pal.TextSecondary, cardBg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
        }

        private void DrawRing(Graphics g, AccountCardViewModel vm, Rectangle ringR, bool isRef)
        {
            var pal = _owner.Palette; var dpi = _owner.DeviceDpi;
            var stroke = Math.Max(6f, _owner.ScalePx(8));
            var inset = (int)Math.Ceiling(stroke / 2f) + 1;
            var arcR = new Rectangle(ringR.Left + inset, ringR.Top + inset, ringR.Width - inset * 2, ringR.Height - inset * 2);

            var emerald = Color.FromArgb(16, 185, 129);
            var amber = pal.IsDark ? Color.FromArgb(251, 191, 36) : Color.FromArgb(217, 119, 6);
            var crimson = pal.IsDark ? Color.FromArgb(248, 113, 113) : Color.FromArgb(220, 38, 38);

            string st; Color stCol, ringCol, innerFill; bool dashed = false; double sweep = vm.PrimaryPercent ?? 0;
            if (isRef) { st = "刷新中"; stCol = ringCol = pal.AccentGateway; innerFill = pal.GetSoftTint(pal.AccentGateway); dashed = true; sweep = 100; }
            else if (vm.IsPendingOAuth) { st = "待授权"; stCol = ringCol = pal.AccentAntigravity; innerFill = pal.GetSoftTint(pal.AccentAntigravity); dashed = true; sweep = 100; }
            else if (vm.NeedsWebValidation) { st = "需网页验证"; stCol = amber; ringCol = Color.FromArgb(245, 158, 11); innerFill = pal.IsDark ? Color.FromArgb(44, 34, 18) : Color.FromArgb(255, 251, 235); dashed = true; sweep = 100; }
            else if (vm.IsForbidden) { st = vm.IsExpired ? "已过期" : "已受限"; stCol = ringCol = crimson; innerFill = pal.IsDark ? Color.FromArgb(52, 24, 32) : Color.FromArgb(254, 242, 242); dashed = true; sweep = 100; }
            else if (!string.IsNullOrWhiteSpace(vm.LastQuotaError) && !vm.PrimaryPercent.HasValue) { st = "查询失败"; stCol = amber; ringCol = pal.IsDark ? Color.FromArgb(100, 116, 139) : Color.FromArgb(203, 213, 225); innerFill = pal.IsDark ? Color.FromArgb(24, 29, 40) : Color.FromArgb(248, 250, 252); dashed = true; sweep = 100; }
            else if (!vm.PrimaryPercent.HasValue) { st = "待刷新"; stCol = pal.TextSecondary; ringCol = pal.Border; innerFill = pal.IsDark ? Color.FromArgb(24, 29, 40) : Color.FromArgb(248, 250, 252); sweep = 0; }
            else if (vm.PrimaryPercent.Value < 15.0) { st = !string.IsNullOrWhiteSpace(vm.LastQuotaError) ? "低配额·失败" : "低配额"; stCol = crimson; ringCol = Color.FromArgb(239, 68, 68); innerFill = pal.IsDark ? Color.FromArgb(52, 24, 32) : Color.FromArgb(254, 242, 244); }
            else if (vm.PrimaryPercent.Value < 40.0) { st = !string.IsNullOrWhiteSpace(vm.LastQuotaError) ? "上次数据" : "偏低"; stCol = amber; ringCol = Color.FromArgb(245, 158, 11); innerFill = pal.IsDark ? Color.FromArgb(40, 34, 22) : Color.FromArgb(255, 251, 235); }
            else { st = !string.IsNullOrWhiteSpace(vm.LastQuotaError) ? "上次数据" : "正常"; stCol = !string.IsNullOrWhiteSpace(vm.LastQuotaError) ? amber : emerald; ringCol = emerald; innerFill = pal.IsDark ? Color.FromArgb(22, 30, 38) : Color.FromArgb(244, 252, 248); }

            var fillIn = inset + (int)Math.Ceiling(stroke / 2f) + 1;
            var fillR = new Rectangle(ringR.Left + fillIn, ringR.Top + fillIn, ringR.Width - fillIn * 2, ringR.Height - fillIn * 2);
            g.FillEllipse(UiPaintCache.Brush(innerFill), fillR);
            g.DrawEllipse(UiPaintCache.Pen(pal.IsDark ? Color.FromArgb(42, 49, 66) : Color.FromArgb(228, 235, 244), stroke), arcR);
            if (dashed) g.DrawEllipse(UiPaintCache.Pen(ringCol, stroke * 0.78f, DashStyle.Dash, true), arcR);
            else if (sweep > 0) g.DrawArc(UiPaintCache.Pen(ringCol, stroke, DashStyle.Solid, true), arcR, -90f, Math.Max(8f, (float)(Math.Clamp(sweep, 0, 100) * 3.6)));

            var (tw, tl, cy) = (fillR.Width - _owner.ScalePx(8), fillR.Left + _owner.ScalePx(4), fillR.Top + fillR.Height / 2);
            UiTypography.DrawCrispText(g, st, UiPaintCache.PixelFont(11.0, true, dpi), new Rectangle(tl, cy - _owner.ScalePx(33), tw, _owner.ScalePx(16)), stCol, innerFill, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

            var centerBig = vm.IsPendingOAuth ? "OAuth" : (vm.PrimaryPercent is { } pv ? (pv is > 0 and < 1 ? "<1%" : $"{pv:0}%") : "--");
            var bigFont = UiPaintCache.PixelFont(vm.IsPendingOAuth ? 17.5 : 23.0, true, dpi);
            UiTypography.DrawCrispText(g, centerBig, bigFont, new Rectangle(tl, cy - _owner.ScalePx(15), tw, _owner.ScalePx(28)), vm.PrimaryPercent is < 15.0 ? crimson : pal.TextPrimary, innerFill, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

            var sub = vm.IsPendingOAuth ? "点击去授权" : vm.NeedsWebValidation ? (vm.PrimaryPercent.HasValue ? "上次数据" : "需验证") : vm.IsExpired ? "请重新登录" : vm.IsForbidden ? "不可用" : !string.IsNullOrWhiteSpace(vm.LastQuotaError) && !vm.PrimaryPercent.HasValue ? "点击重试" : !vm.PrimaryPercent.HasValue ? "点击获取" : (vm.PrimaryResetText ?? "已重置");
            UiTypography.DrawCrispText(g, sub, UiPaintCache.PixelFont(11.0, false, dpi), new Rectangle(tl, cy + _owner.ScalePx(15), tw, _owner.ScalePx(16)), pal.TextSecondary, innerFill, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            if (_recordHits) _hits.Add(new(ringR, "card_refresh", vm.AccountKey, vm.IsPendingOAuth ? "点击继续 OAuth 授权" : (!string.IsNullOrWhiteSpace(vm.LastQuotaError) ? $"错误：{vm.LastQuotaError}（点击圆环重试）" : "点击圆环刷新配额")));
        }

        private void DrawQuotaChips(Graphics g, AccountCardViewModel vm, Rectangle area)
        {
            var pal = _owner.Palette; var dpi = _owner.DeviceDpi;
            var cells = vm.QuotaCells;
            var chipH = _owner.ScalePx(22);
            var rows = cells.Count <= 2 ? 1 : 2;
            var totalH = rows * chipH + (rows - 1) * _owner.ScalePx(5);
            var sy = area.Top + Math.Max(0, (area.Height - totalH) / 2);
            var cw = cells.Count == 1 ? area.Width * 2 / 3 : (area.Width - _owner.ScalePx(6)) / 2;

            for (var i = 0; i < cells.Count && i < 4; i++)
            {
                var c = cells[i];
                var r = cells.Count == 1
                    ? new Rectangle(area.Left + (area.Width - cw) / 2, sy, cw, chipH)
                    : new Rectangle(area.Left + (i % 2) * (cw + _owner.ScalePx(6)), sy + (i / 2) * (chipH + _owner.ScalePx(5)), cw, chipH);
                var bg = c.IsLow ? (pal.IsDark ? Color.FromArgb(58, 28, 36) : Color.FromArgb(253, 242, 244)) : (pal.IsDark ? Color.FromArgb(22, 26, 36) : Color.FromArgb(245, 247, 251));
                UiPaintCache.DrawRounded(g, r, bg, c.IsLow ? (pal.IsDark ? Color.FromArgb(127, 29, 29) : Color.FromArgb(251, 207, 232)) : Color.Transparent, _owner.ScalePx(7));
                var dotC = c.Percent < 15 ? Color.FromArgb(239, 68, 68) : c.Percent < 40 ? Color.FromArgb(245, 158, 11) : Color.FromArgb(34, 197, 94);
                var dd = _owner.ScalePx(6);
                g.FillEllipse(UiPaintCache.Brush(dotC), r.Left + _owner.ScalePx(7), r.Top + (r.Height - dd) / 2, dd, dd);
                var pctTxt = c.Percent is > 0 and < 1 ? "<1%" : $"{c.Percent:0}%";
                var pctW = MeasureCached("100%", UiPaintCache.PixelFont(11.0, true, dpi)) + _owner.ScalePx(4);
                UiTypography.DrawCrispText(g, c.ShortLabel, UiPaintCache.PixelFont(11.0, false, dpi), new Rectangle(r.Left + _owner.ScalePx(16), r.Top, Math.Max(20, r.Width - pctW - _owner.ScalePx(22)), r.Height), pal.TextSecondary, bg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                UiTypography.DrawCrispText(g, pctTxt, UiPaintCache.PixelFont(11.0, true, dpi), new Rectangle(r.Right - pctW - _owner.ScalePx(6), r.Top, pctW, r.Height), c.IsLow ? (pal.IsDark ? Color.FromArgb(248, 113, 113) : Color.FromArgb(220, 38, 38)) : pal.TextPrimary, bg, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                if (_recordHits) _hits.Add(new(r, "quota_tip", null, $"{c.FullLabel}：剩余 {pctTxt}（重置：{c.ResetText}）"));
            }
        }

        private void DrawVerifyBtns(Graphics g, AccountCardViewModel vm, Rectangle area, Color cardBg)
        {
            var pal = _owner.Palette; var dpi = _owner.DeviceDpi;
            var amber = pal.IsDark ? Color.FromArgb(251, 191, 36) : Color.FromArgb(217, 119, 6);
            var bdr = pal.IsDark ? Color.FromArgb(180, 120, 20) : Color.FromArgb(245, 158, 11);
            var bh = _owner.ScalePx(28); var gap = _owner.ScalePx(8); var hw = (area.Width - gap) / 2;
            var top = area.Top + Math.Max(0, (area.Height - bh) / 2);

            void DrawBtn(Rectangle r, string kind, string text, Action<Graphics, Rectangle, Color> icon, string tip)
            {
                var bg = _hoveredId == $"{kind}:{vm.AccountKey}" ? (pal.IsDark ? Color.FromArgb(60, 44, 18) : Color.FromArgb(254, 243, 199)) : cardBg;
                UiPaintCache.DrawRounded(g, r, bg, bdr, _owner.ScalePx(8));
                icon(g, new Rectangle(r.Left + _owner.ScalePx(10), top + (bh - _owner.ScalePx(11)) / 2, _owner.ScalePx(11), _owner.ScalePx(11)), amber);
                UiTypography.DrawCrispText(g, text, UiPaintCache.PixelFont(11.0, true, dpi), new Rectangle(r.Left + _owner.ScalePx(22), top, r.Width - _owner.ScalePx(26), bh), amber, bg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                if (_recordHits) _hits.Add(new(r, kind, vm.AccountKey, tip));
            }
            DrawBtn(new Rectangle(area.Left, top, hw, bh), "card_web_verify", "网页验证", UiIcons.ExternalLink, "在浏览器打开 Google 人机验证页");
            DrawBtn(new Rectangle(area.Left + hw + gap, top, area.Width - hw - gap, bh), "card_copy_verify", "复制链接", UiIcons.Copy, "复制验证链接");
        }

        private void DrawFooterIcon(Graphics g, Rectangle r, string kind, string key, string tip, Action<Graphics, Rectangle, Color> draw, bool danger, Color? activeTint = null)
        {
            var pal = _owner.Palette;
            var hov = _hoveredId == $"{kind}:{key}";
            if (hov) UiPaintCache.DrawRounded(g, r, danger ? (pal.IsDark ? Color.FromArgb(72, 24, 32) : Color.FromArgb(254, 226, 226)) : pal.SurfaceHover, Color.Transparent, _owner.ScalePx(6));
            draw(g, r, hov ? (danger ? Color.FromArgb(220, 38, 38) : pal.AccentGateway) : (activeTint ?? pal.TextSecondary));
            if (_recordHits) _hits.Add(new(r, kind, key, tip));
        }

        private int DrawBadgeR(Graphics g, int rx, int cy, string text, (Color Bg, Color Fg) cols)
        {
            var f = UiPaintCache.PixelFont(11.0, true, _owner.DeviceDpi);
            var w = MeasureCached(text, f) + _owner.ScalePx(12);
            var r = new Rectangle(rx - w, cy - _owner.ScalePx(9.5), w, _owner.ScalePx(19));
            UiPaintCache.DrawRounded(g, r, cols.Bg, Color.Transparent, r.Height / 2);
            UiTypography.DrawCrispText(g, text, f, r, cols.Fg, cols.Bg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            return r.Left;
        }

        private static (Color, Color) GetTierColors(string tier, SwitcherPalette p) => tier.ToUpperInvariant() switch
        {
            "ULTRA" => (Color.FromArgb(124, 58, 237), Color.White),
            "PRO" => (Color.FromArgb(2, 132, 199), Color.White),
            "PLUS" => (Color.FromArgb(13, 148, 136), Color.White),
            "TEAM" => (Color.FromArgb(79, 70, 229), Color.White),
            _ => (p.IsDark ? Color.FromArgb(46, 53, 70) : Color.FromArgb(226, 232, 240), p.TextSecondary)
        };
    }
}
