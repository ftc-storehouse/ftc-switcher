using FtcSwitcher.True3D;

namespace FtcSwitcher;

internal sealed partial class StyleStudioForm
{
    private void OpenPerformancePlayer(AnimeCharacterSkillPack pack)
    {
        _studioLiveViewport?.StopPerformance();
        ShowPerformancePlayer(this, _recipe, pack, _settings);
    }

    internal static void ShowPerformancePlayer(Form? owner, AvatarRecipe recipe, AnimeCharacterSkillPack pack, SwitcherSettings settings)
    {
        var screen = (owner != null ? Screen.FromControl(owner) : Screen.FromPoint(Cursor.Position)).WorkingArea;
        int w = Math.Min(1088, Math.Min(screen.Width - 60, (screen.Height - 182) * 16 / 9));
        int h = w * 9 / 16;
        using var player = new Form
        {
            Text = $"{pack.UltimateSkill.SkillTitle}   /   演出预览",
            StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            ClientSize = new(w, h + 92),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            BackColor = Color.FromArgb(18, 29, 50),
            KeyPreview = true,
            AutoScaleMode = AutoScaleMode.None
        };
        var stage = new Panel { Bounds = new(0, 0, w, h), BackColor = player.BackColor };
        var seek = new TrackBar { Bounds = new(10, h + 4, w - 20, 28), Maximum = 1000, AutoSize = false, TickStyle = TickStyle.None, BackColor = player.BackColor };
        var mark = new Label { Bounds = new(w - 136, h + 44, 120, 30), ForeColor = Color.AliceBlue, TextAlign = ContentAlignment.MiddleRight };
        player.Controls.AddRange([stage, seek, mark]);
        using var view = True3DLiveViewport.CreateForChildControl(stage, recipe);
        float length = 0;
        bool combo = false, drag = false;
        void Play(bool q)
        {
            var skill = q ? pack.BasicSkill : pack.UltimateSkill;
            length = new PerformanceTimeline(recipe, skill, q).DurationSec;
            combo = q;
            view.StopPerformance();
            view.PlayPerformance(skill, q, settings.SkillSfxEnabled, settings.PerformanceReduceFlash, settings.PerformanceQuality);
        }
        int x = 16;
        Button Add(string text, Action click, int width = 94)
        {
            var b = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                Bounds = new(x, h + 39, width, 37),
                ForeColor = Color.White,
                BackColor = Color.FromArgb(38, 57, 83),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            b.Click += (_, _) => click();
            player.Controls.Add(b); x += width + 8;
            return b;
        }
        void Toggle() { if (!view.PerformancePlaying) Play(combo); else view.PausePerformance(!view.PerformancePaused); }
        var toggle = Add("暂停", Toggle, 78);
        toggle.BackColor = Color.FromArgb(93, 202, 219);
        toggle.ForeColor = Color.FromArgb(18, 29, 50);
        Add("Q   三连击", () => Play(true));
        Add("R   奥义", () => Play(false));
        Add("命中帧", () =>
        {
            if (!view.PerformancePlaying) Play(combo);
            var track = new PerformanceTimeline(recipe, combo ? pack.BasicSkill : pack.UltimateSkill, combo);
            view.PausePerformance(true); view.SeekPerformance(track.ImpactSec / length);
        });
        float[] speeds = [1, .5f, .25f];
        int speed = 0;
        Button? rate = null;
        rate = Add("1×", () => { speed = (speed + 1) % speeds.Length; view.SetPerformanceSpeed(speeds[speed]); rate!.Text = $"{speeds[speed]}×"; }, 72);
        if (w >= 700)
            Add("全屏奥义", () => PerformanceStage.Play(recipe, pack.UltimateSkill, view,
                player.PointToScreen(new Point(w / 2, h / 2)), settings.SkillSfxEnabled, settings.PerformanceReduceFlash, settings.PerformanceQuality));
        void Scrub()
        {
            if (!view.PerformancePlaying) Play(combo);
            view.PausePerformance(true);
            view.SeekPerformance(seek.Value / 1000f);
        }
        seek.MouseDown += (_, _) => drag = true;
        seek.MouseUp += (_, _) => drag = false;
        seek.Scroll += (_, _) => Scrub();
        player.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                if (PerformanceStage.IsPlaying) PerformanceStage.Stop();
                else player.Close();
            }
            if (e.KeyCode == Keys.Q) Play(true);
            if (e.KeyCode == Keys.R) Play(false);
            if (e.KeyCode == Keys.Space) { Toggle(); e.SuppressKeyPress = true; }
        };
        using var timer = new System.Windows.Forms.Timer { Interval = 50 };
        timer.Tick += (_, _) =>
        {
            if (!drag) seek.Value = Math.Clamp((int)(view.PerformanceProgress * 1000), 0, 1000);
            mark.Text = $"{view.PerformanceProgress * length:F2} / {length:F2} s";
            toggle.Text = !view.PerformancePlaying ? "重播" : view.PerformancePaused ? "继续" : "暂停";
        };
        player.Shown += (_, _) => { Play(false); timer.Start(); };
        player.FormClosing += (_, _) => PerformanceStage.Stop();
        player.ShowDialog(owner);
    }
}
