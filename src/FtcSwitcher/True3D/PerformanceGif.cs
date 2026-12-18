namespace FtcSwitcher.True3D;

internal static class PerformanceGif
{
    internal static void Export(AvatarRecipe recipe, SkillVfxDescriptor skill, string path, bool reduce)
    {
        using var film = new PerformanceRenderer(recipe, skill, 640, 360, false, reduce);
        int count = (int)Math.Round(film.DurationSec * 20);
        IEnumerable<Bitmap> Frames()
        {
            for (int i = 0; i < count; i++)
            {
                using var frame = film.RenderBitmap(film.DurationSec * i / count);
                yield return frame;
            }
        }
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            AnimatedGifExporter.WriteFrames(Frames(), 640, 360, temp, 5);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
