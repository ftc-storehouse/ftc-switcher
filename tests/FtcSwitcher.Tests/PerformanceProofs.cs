using System.Drawing.Imaging;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class PerformanceProofs
{
    public static int Run(string[] args)
    {
        string root = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(root);
        var recipe = True3DCatalog.BuildPresets()[0];
        var pack = AnimeSkillCatalog.ResolveForRecipe(recipe);
        bool video = args.Contains("video");
        int width = video ? 1280 : 768;
        foreach (bool combo in new[] { false, true })
        {
            var skill = combo ? pack.BasicSkill : pack.UltimateSkill;
            string name = combo ? "combo" : "dawn";
            using var film = new PerformanceRenderer(recipe, skill, width, width * 9 / 16, combo);
            using var audio = new PerformanceAudio(combo ? skill with { SkillId = "dawn_combo" } : skill, film.DurationSec, film.ImpactSec);
            File.WriteAllBytes(Path.Combine(root, name + ".wav"), audio.Wave);
            float[] cuts = combo ? [0, .165f, .3f, .49f, .97f, 1.02f, 1.33f, 1.84f, 2.08f, 2.36f] :
                [0, .38f, .83f, 1.36f, 1.95f, 2.42f, 2.81f, 2.92f, 3.21f, 3.78f, 4.47f, 5.03f];
            if (video) cuts = Enumerable.Range(0, (int)Math.Ceiling(film.DurationSec * 30)).Select(i => i / 30f).ToArray();
            for (int i = 0; i < cuts.Length; i++)
            {
                using var b = film.RenderBitmap(cuts[i]);
                b.Save(Path.Combine(root, $"{name}-{i:D3}.png"), ImageFormat.Png);
            }
            Console.WriteLine($"{name}: {cuts.Length} frames");
        }
        if (args.Contains("gif"))
            PerformanceGif.Export(recipe, pack.UltimateSkill, Path.Combine(root, "dawn.gif"), false);
        if (args.Contains("all"))
        {
            using var s = new D3D11SceneRenderer(480, 270);
            s.UpdateScene(recipe);
            using (var gallery = new Bitmap(4 * 360, 6 * 240))
            using (var g = Graphics.FromImage(gallery))
            {
                g.Clear(Color.FromArgb(20, 32, 57));
                int index = 0;
                foreach (var c in VrmaVmdMotionLoader.BuiltinClips.Values)
                {
                    float t = c.ContactSec > 0 ? c.ContactSec : c.DurationSec * .48f;
                    s.Animator.SamplePerformance(c, t, .016f, 1, 0, 0, SummonWeaponKind.None, true);
                    var exp = s.Animator.Expression;
                    s.UpdateExternalExpressionsOnly(exp.Blink, exp.Smile, exp.Brow, exp.Mouth);
                    var cam = new True3DCameraState(9, 3, c.FullBodyFraming > .4f ? .44f : 1.2f,
                        c.FullBodyFraming > .4f ? -.89f : -.08f, t, AbsoluteCamera: true, NoFade: true);
                    using var img = s.RenderToBitmap(cam, Color.FromArgb(36, 57, 85));
                    int x = 360 * (index % 4), y = 240 * (index / 4);
                    g.DrawImage(img, x + 2, y + 2, 356, 200);
                    g.DrawString(c.DisplayName, SystemFonts.MessageBoxFont!, Brushes.White, x + 12, y + 208);
                    index++;
                }
                gallery.Save(Path.Combine(root, "motions.png"), ImageFormat.Png);
            }
            foreach (var p in AnimeSkillCatalog.AllPacks)
                foreach (var skill in new[] { p.BasicSkill, p.UltimateSkill })
                {
                    using var f = new PerformanceRenderer(s, skill);
                    using var image = f.RenderBitmap(f.ImpactSec);
                    image.Save(Path.Combine(root, skill.SkillId + "-hit.png"), ImageFormat.Png);
                }
        }
        return 0;
    }
}
