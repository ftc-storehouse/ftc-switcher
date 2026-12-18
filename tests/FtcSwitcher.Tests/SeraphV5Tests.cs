using System.Numerics;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Tests;

internal static class SeraphV5Tests
{
    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var recipe = True3DCatalog.BuildPresets()[0].Clone();
        var cfg = recipe.True3D!;
        cfg.ExternalModelPath = "builtin:Sendagaya_Shino.vrm";
        cfg.ArtifactKind = True3DArtifactKind.SeraphSixWings;
        cfg.CameraFraming = 0;
        cfg.ArtifactScale = 100;

        var mesh = new True3DMeshAccumulator();
        True3DArtifactBuilder.BuildArtifact3D(mesh, cfg);
        Check(mesh.Indices.Count > 0 && mesh.Vertices.All(v => v.Meta.X == 9f && v.BoneWeights == Vector4.Zero),
            "六翼需要独立的不透明材质，不能走额度透明片或 VRM 蒙皮");
        Check(mesh.Vertices.Max(v => Math.Abs(v.Pos.X)) <= .77f, "收翼超出半身镜头");
        foreach (float side in new[] { True3DBoneGroup.WingLeft, True3DBoneGroup.WingRight })
        {
            var sideVertices = mesh.Vertices.Where(v => v.Meta.Y == side).ToArray();
            for (int tier = 0; tier < 3; tier++)
                Check(sideVertices.Where(v => v.Meta.Z == tier).Select(v => v.Meta.W).Distinct().Count() == 3,
                    "每侧每对翼都应有主飞羽、次飞羽和覆羽");
        }
        Check(mesh.Vertices.All(v => float.IsFinite(v.Pos.LengthSquared()) &&
              MathF.Abs(v.Normal.LengthSquared() - 1f) < .002f), "六翼网格含无效位置或法线");

        // Exercise the real b4 layout, skinning, depth, MSAA resolve and premultiplied readback.
        const int width = 320, height = 280;
        using var renderer = new D3D11SceneRenderer(width, height);
        renderer.UpdateScene(recipe);
        Check(renderer.ActiveExternalModel != null && renderer.ZeroClipOrbZoom >= .36f, "Shino 旧版全角度构图失效");
        var portrait = new True3DCameraState(0, 4, 1.32f, .04f, .5f, QuotaRatio: 0f, AbsoluteCamera: true);
        byte[] Render(True3DCameraState camera)
        {
            renderer.RenderFrame(camera);
            return renderer.ReadOffscreenBgraPremultiplied();
        }

        var empty = Render(portrait);
        var half = Render(portrait with { QuotaRatio = .5f });
        var full = Render(portrait with { QuotaRatio = 1f });
        int wing = 0, bright = 0, first = 0, second = 0;
        for (int n = 0; n < empty.Length; n += 4)
        {
            int x = n / 4 % width, y = n / 4 / width;
            int alpha = empty[n + 3];
            Check(Math.Max(empty[n], Math.Max(empty[n + 1], empty[n + 2])) <= alpha, "输出必须保持预乘 alpha");
            if (x < 3 || x >= width - 3 || y < 3) Check(alpha == 0, "收翼或头顶意外裁切");
            if (Math.Abs(x - width / 2) < 78 || alpha != 255) continue;
            wing++;
            if (empty[n + 2] > 190 && empty[n + 1] > 198 && empty[n] > 190) bright++;
            if (Math.Abs(half[n] - empty[n]) > 3) first++;
            if (Math.Abs(full[n] - half[n]) > 3) second++;
            Check(half[n + 3] == 255 && full[n + 3] == 255, "额度改变了羽片的不透明度");
        }
        Check(wing > 1500 && bright > wing * .5f, $"零额度羽翼仍应以明亮的象牙白为主：{bright}/{wing}");
        Check(first > 20 && second > 20, $"半额与满额应依次点亮羽脉：{first}/{second}");

        var wide = portrait with { Zoom = .64f };
        int Span(float spread)
        {
            var pixels = Render(wide with { WingSpread = spread });
            int radius = 0;
            for (int i = 3; i < pixels.Length; i += 4)
                if (pixels[i] >= 128) radius = Math.Max(radius, Math.Abs(i / 4 % width - width / 2));
            return radius;
        }
        int closed = Span(0), lifting = Span(.5f), open = Span(1);
        Check(closed < lifting && lifting < open && open > 2 * closed && open < width / 2 - 3,
            $"起飞时翼展应连续舒展且完整入镜：{closed}/{lifting}/{open}");
    }
}
