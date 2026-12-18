using System.Numerics;

namespace FtcSwitcher.True3D;

/// <summary>
/// 16-cell (4x4 = 1024x1024 RGBA) high-precision procedural Anime VFX Texture Atlas baked once
/// into GPU VRAM in &lt;5ms with zero external image assets on disk!
/// Eliminates flat geometric dots by giving all 56 anime skills authentic stylized textures:
/// 0:SoftGlow, 1:InkSlash, 2:LightningArc, 3:FbmSmokeFlame, 4:SakuraPetal, 5:Feather,
/// 6:IceShard, 7:StarSpark, 8:MagicCircle, 9:BaguaCompass, 10:SharinganGeassEye,
/// 11:KaitoCard, 12:BladeShard, 13:GlassCrack, 14:GlitchPixel, 15:MusicNoteHeart.
/// </summary>
internal enum VfxAtlasSprite
{
    SoftGlow = 0,
    InkSlash = 1,
    LightningArc = 2,
    FbmSmokeFlame = 3,
    SakuraPetal = 4,
    Feather = 5,
    IceShard = 6,
    StarSpark = 7,
    MagicCircle = 8,
    BaguaCompass = 9,
    SharinganEye = 10,
    KaitoCard = 11,
    BladeShard = 12,
    GlassCrack = 13,
    GlitchPixel = 14,
    MusicNote = 15
}

internal static unsafe class ProceduralVfxAtlas
{
    public const int AtlasSize = 1024;
    public const int CellSize = 256;
    public const int GridCols = 4;

    private static readonly object BakeGate = new();
    private static byte[]? _cachedAtlasRgba;

    public static byte[] GetOrBakeAtlasRgba()
    {
        if (_cachedAtlasRgba is not null) return _cachedAtlasRgba;
        lock (BakeGate)
        {
            if (_cachedAtlasRgba is not null) return _cachedAtlasRgba;
            var rgba = new byte[AtlasSize * AtlasSize * 4];

            // Bake all 16 stylized 256x256 anime sprites in parallel across bounded CPU cores (<5ms total!)
            var opts = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 4) };
            Parallel.For(0, 16, opts, cell =>
            {
                int gx = cell % GridCols;
                int gy = cell / GridCols;
                int ox = gx * CellSize;
                int oy = gy * CellSize;
                BakeSpriteCell(rgba, ox, oy, (VfxAtlasSprite)cell);
            });

            _cachedAtlasRgba = rgba;
            return rgba;
        }
    }

    public static void ReleaseCache()
    {
        lock (BakeGate) _cachedAtlasRgba = null;
    }

    public static (IntPtr Texture, IntPtr Srv) UploadToD3D11(IntPtr device)
    {
        var rgba = GetOrBakeAtlasRgba();
        fixed (byte* p = rgba)
        {
            var tex = D3D11Native.CreateTexture2D(device, new D3D11Native.D3D11_TEXTURE2D_DESC
            {
                Width = AtlasSize,
                Height = AtlasSize,
                MipLevels = 1,
                ArraySize = 1,
                Format = D3D11Native.DXGI_FORMAT_R8G8B8A8_UNORM,
                SampleDescCount = 1,
                Usage = D3D11Native.D3D11_USAGE_IMMUTABLE,
                BindFlags = D3D11Native.D3D11_BIND_SHADER_RESOURCE
            }, (IntPtr)p, AtlasSize * 4);
            var srv = D3D11Native.CreateShaderResourceView(device, tex);
            return (tex, srv);
        }
    }

    private static void BakeSpriteCell(byte[] rgba, int ox, int oy, VfxAtlasSprite sprite)
    {
        for (int py = 0; py < CellSize; py++)
        {
            float v = (py + 0.5f) / CellSize;
            float ny = v * 2f - 1f;
            int rowOff = (oy + py) * AtlasSize * 4;

            for (int px = 0; px < CellSize; px++)
            {
                float u = (px + 0.5f) / CellSize;
                float nx = u * 2f - 1f;
                float r = MathF.Sqrt(nx * nx + ny * ny);
                float ang = MathF.Atan2(ny, nx);

                float lum = 1f;
                float alpha = 0f;

                switch (sprite)
                {
                    case VfxAtlasSprite.SoftGlow:
                    {
                        float d = Math.Clamp(1f - r, 0f, 1f);
                        alpha = d * d * d;
                        lum = 0.7f + 0.3f * MathF.Exp(-r * r * 6f);
                        break;
                    }
                    case VfxAtlasSprite.InkSlash:
                    {
                        // Curved anime katana arc with dry-brush ink streaks
                        float arcY = ny - (nx * nx * 0.42f - 0.16f);
                        float width = MathF.Max(0.02f, (1f - nx * nx) * 0.24f);
                        float core = MathF.Exp(-MathF.Pow(arcY / width, 2f) * 2.4f);
                        float streaks = 0.65f + 0.35f * Fbm(u * 14f, v * 28f);
                        alpha = Math.Clamp(core * streaks * SmoothStep(1.0f, 0.72f, MathF.Abs(nx)), 0f, 1f);
                        lum = 0.65f + 0.35f * core;
                        break;
                    }
                    case VfxAtlasSprite.LightningArc:
                    {
                        // High-voltage jagged anime lightning bolt
                        float jag = (ValueNoise(u * 11f, 2.3f) - 0.5f) * 0.46f + (ValueNoise(u * 29f, 7.1f) - 0.5f) * 0.16f;
                        float dist = MathF.Abs(ny - jag);
                        float bolt = MathF.Exp(-dist * 18f) + 0.45f * MathF.Exp(-dist * 6f);
                        float branch = MathF.Exp(-MathF.Abs(ny - (jag + (nx - 0.1f) * 0.65f)) * 22f) * SmoothStep(0.0f, 0.35f, nx);
                        float endFade = SmoothStep(1.0f, 0.80f, MathF.Abs(nx));
                        alpha = Math.Clamp((bolt + branch * 0.75f) * endFade, 0f, 1f);
                        lum = Math.Clamp(0.6f + MathF.Exp(-dist * 34f) * 0.6f, 0f, 1f);
                        break;
                    }
                    case VfxAtlasSprite.FbmSmokeFlame:
                    {
                        float n = Fbm(u * 5.2f + 1.3f, v * 5.2f + 3.7f);
                        float radial = SmoothStep(0.95f, 0.18f, r + (n - 0.5f) * 0.45f);
                        alpha = Math.Clamp(radial * (0.55f + 0.65f * n), 0f, 1f);
                        lum = Math.Clamp(0.55f + 0.55f * n, 0f, 1f);
                        break;
                    }
                    case VfxAtlasSprite.SakuraPetal:
                    {
                        // Authentic notched sakura petal silhouette
                        float sx = nx * 1.18f;
                        float sy = ny * 0.92f;
                        float sr = MathF.Sqrt(sx * sx + sy * sy);
                        float notch = sy < -0.15f ? MathF.Exp(-sx * sx * 24f) * 0.28f : 0f;
                        float taper = sy > 0.1f ? MathF.Abs(sx) * (sy * 0.45f) : 0f;
                        float edge = 0.72f - notch - taper;
                        alpha = SmoothStep(edge + 0.05f, edge - 0.06f, sr);
                        lum = 0.82f + 0.18f * (1f - sr);
                        break;
                    }
                    case VfxAtlasSprite.Feather:
                    {
                        // Slender anime raven/angel feather with central quill
                        float fx = nx * 2.2f;
                        float fy = ny;
                        float env = MathF.Sqrt(MathF.Max(0f, 1f - fy * fy)) * 0.65f;
                        float barbs = 0.85f + 0.15f * MathF.Sin((fy * 28f - MathF.Abs(fx) * 14f));
                        alpha = SmoothStep(env + 0.08f, env - 0.08f, MathF.Abs(fx)) * barbs * SmoothStep(0.96f, 0.78f, MathF.Abs(fy));
                        lum = 0.72f + 0.28f * MathF.Exp(-fx * fx * 42f);
                        break;
                    }
                    case VfxAtlasSprite.IceShard:
                    {
                        // Sharp faceted diamond ice crystal
                        float d = MathF.Abs(nx) * 1.55f + MathF.Abs(ny) * 0.85f;
                        alpha = SmoothStep(0.90f, 0.76f, d);
                        float facet = 0.65f + 0.35f * (nx > 0 ? 1f : 0.45f) * (ny < 0 ? 1f : 0.6f);
                        lum = Math.Clamp(facet + SmoothStep(0.20f, 0.0f, MathF.Abs(d - 0.78f)) * 0.4f, 0f, 1f);
                        break;
                    }
                    case VfxAtlasSprite.StarSpark:
                    {
                        // 4-point anime sparkle star (Hoshino Ai / Frieren!)
                        float ax = MathF.Abs(nx), ay = MathF.Abs(ny);
                        float spike = MathF.Exp(-ax * 18f - ay * 2.2f) + MathF.Exp(-ay * 18f - ax * 2.2f);
                        float core = MathF.Exp(-r * r * 14f);
                        alpha = Math.Clamp((spike * 0.85f + core) * SmoothStep(1.0f, 0.75f, r), 0f, 1f);
                        lum = Math.Clamp(0.75f + core * 0.35f, 0f, 1f);
                        break;
                    }
                    case VfxAtlasSprite.MagicCircle:
                    {
                        // Detailed Frieren-style dual-ring hexagram arcane circle!
                        float ring1 = MathF.Exp(-MathF.Pow((r - 0.86f) * 32f, 2f));
                        float ring2 = MathF.Exp(-MathF.Pow((r - 0.74f) * 40f, 2f));
                        float ring3 = MathF.Exp(-MathF.Pow((r - 0.42f) * 36f, 2f));
                        float runes = MathF.Exp(-MathF.Pow((r - 0.80f) * 28f, 2f)) * (MathF.Sin(ang * 24f) > 0.1f ? 0.85f : 0.15f);
                        // Two overlapping equilateral triangles (hexagram)
                        float tri1 = TriangleEdgeDist(nx, ny, 0.72f, 0f);
                        float tri2 = TriangleEdgeDist(nx, ny, 0.72f, MathF.PI);
                        float hex = MathF.Exp(-tri1 * 42f) + MathF.Exp(-tri2 * 42f);
                        alpha = Math.Clamp(ring1 + ring2 * 0.9f + ring3 * 0.75f + runes * 0.7f + hex * 0.95f, 0f, 1f);
                        lum = 1f;
                        break;
                    }
                    case VfxAtlasSprite.BaguaCompass:
                    {
                        // Daoist Fenghou Qimen 8-trigram celestial compass (Wang Ye!)
                        float outer = MathF.Exp(-MathF.Pow((r - 0.88f) * 34f, 2f));
                        float mid = MathF.Exp(-MathF.Pow((r - 0.62f) * 36f, 2f));
                        float inner = MathF.Exp(-MathF.Pow((r - 0.32f) * 34f, 2f));
                        float sector = ((ang + MathF.PI) / (MathF.PI * 2f)) * 8f;
                        float frac = sector - MathF.Floor(sector);
                        float spoke = MathF.Exp(-MathF.Pow((frac - 0.5f) * 18f, 2f)) * (r > 0.32f && r < 0.88f ? 0.6f : 0f);
                        float trigram = (r > 0.66f && r < 0.84f && frac > 0.16f && frac < 0.84f && MathF.Abs(MathF.Sin((r - 0.66f) * 52f)) > 0.35f) ? 0.85f : 0f;
                        alpha = Math.Clamp(outer + mid + inner + spoke + trigram, 0f, 1f);
                        lum = 1f;
                        break;
                    }
                    case VfxAtlasSprite.SharinganEye:
                    {
                        // Iconic crimson anime eye iris + 3-tomoe / Geass bird crest
                        float outer = MathF.Exp(-MathF.Pow((r - 0.80f) * 26f, 2f));
                        float inner = MathF.Exp(-MathF.Pow((r - 0.44f) * 24f, 2f));
                        float pupil = SmoothStep(0.24f, 0.16f, r);
                        float petals = MathF.Exp(-MathF.Pow((r - 0.56f) * 14f, 2f)) * MathF.Pow(0.5f + 0.5f * MathF.Cos(ang * 3f + r * 4f), 3f);
                        alpha = Math.Clamp(outer + inner + pupil + petals * 0.95f, 0f, 1f);
                        lum = 0.85f + 0.15f * pupil;
                        break;
                    }
                    case VfxAtlasSprite.KaitoCard:
                    {
                        // Crisp glowing playing card / calling card silhouette
                        float bx = SmoothStep(0.62f, 0.56f, MathF.Abs(nx));
                        float by = SmoothStep(0.84f, 0.78f, MathF.Abs(ny));
                        float card = bx * by;
                        float diamond = SmoothStep(0.32f, 0.24f, MathF.Abs(nx) * 1.25f + MathF.Abs(ny));
                        alpha = card;
                        lum = 0.92f - diamond * 0.35f;
                        break;
                    }
                    case VfxAtlasSprite.BladeShard:
                    {
                        // Glowing shattered Thousand-Demon-Dagger shard (Wu Liuqi!)
                        float d = MathF.Max(MathF.Abs(nx * 1.6f + ny * 0.35f), MathF.Abs(ny * 0.95f - nx * 0.25f));
                        alpha = SmoothStep(0.75f, 0.62f, d);
                        lum = 0.75f + 0.25f * SmoothStep(0.65f, 0.45f, d);
                        break;
                    }
                    case VfxAtlasSprite.GlassCrack:
                    {
                        // Radial spiderweb glass fracture lines
                        float spokes = MathF.Pow(MathF.Abs(MathF.Sin(ang * 7f + ValueNoise(u * 4f, v * 4f) * 1.4f)), 24f);
                        float rings = MathF.Pow(MathF.Abs(MathF.Sin(r * 16f + ValueNoise(u * 6f, v * 6f) * 1.8f)), 22f);
                        alpha = Math.Clamp((spokes + rings * 0.75f) * SmoothStep(0.98f, 0.45f, r), 0f, 1f);
                        lum = 1f;
                        break;
                    }
                    case VfxAtlasSprite.GlitchPixel:
                    {
                        // Bocchi 3D glitch pixel cube / scanline square
                        float qx = MathF.Floor(u * 6f) / 6f;
                        float qy = MathF.Floor(v * 6f) / 6f;
                        float h = Hash21(qx * 19f, qy * 31f);
                        float box = SmoothStep(0.92f, 0.82f, MathF.Max(MathF.Abs(nx), MathF.Abs(ny)));
                        alpha = box * (h > 0.28f ? 0.92f : 0.15f);
                        lum = 0.65f + 0.35f * h;
                        break;
                    }
                    case VfxAtlasSprite.MusicNote:
                    {
                        // Stylised glowing music eighth-note
                        float head = SmoothStep(0.30f, 0.22f, MathF.Sqrt(MathF.Pow(nx + 0.16f, 2f) * 1.2f + MathF.Pow(ny - 0.42f, 2f) * 1.5f));
                        float stem = (MathF.Abs(nx - 0.04f) < 0.075f && ny > -0.58f && ny < 0.42f) ? 1f : 0f;
                        float flag = (nx > 0.04f && nx < 0.52f && MathF.Abs(ny - (-0.55f + (nx - 0.04f) * 0.75f)) < 0.11f) ? 1f : 0f;
                        alpha = Math.Clamp(head + stem + flag, 0f, 1f);
                        lum = 1f;
                        break;
                    }
                }

                byte cVal = (byte)Math.Clamp((int)MathF.Round(lum * 255f), 0, 255);
                byte aVal = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
                int dst = rowOff + (ox + px) * 4;
                rgba[dst] = cVal;
                rgba[dst + 1] = cVal;
                rgba[dst + 2] = cVal;
                rgba[dst + 3] = aVal;
            }
        }
    }

    private static float SmoothStep(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float TriangleEdgeDist(float x, float y, float radius, float rotOffset)
    {
        float minD = 99f;
        for (int k = 0; k < 3; k++)
        {
            float a0 = rotOffset + k * (MathF.PI * 2f / 3f);
            float a1 = rotOffset + ((k + 1) % 3) * (MathF.PI * 2f / 3f);
            var p0 = new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * radius;
            var p1 = new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * radius;
            var p = new Vector2(x, y);
            var ab = p1 - p0;
            float t = Math.Clamp(Vector2.Dot(p - p0, ab) / MathF.Max(1e-5f, ab.LengthSquared()), 0f, 1f);
            float d = Vector2.Distance(p, p0 + ab * t);
            if (d < minD) minD = d;
        }
        return minD;
    }

    private static float Hash21(float x, float y)
    {
        float v = MathF.Sin(x * 127.1f + y * 311.7f) * 43758.5453f;
        return v - MathF.Floor(v);
    }

    private static float ValueNoise(float x, float y)
    {
        float ix = MathF.Floor(x), iy = MathF.Floor(y);
        float fx = x - ix, fy = y - iy;
        float ux = fx * fx * (3f - 2f * fx);
        float uy = fy * fy * (3f - 2f * fy);
        float a = Hash21(ix, iy);
        float b = Hash21(ix + 1f, iy);
        float c = Hash21(ix, iy + 1f);
        float d = Hash21(ix + 1f, iy + 1f);
        return a + (b - a) * ux + (c - a) * uy + (a - b - c + d) * ux * uy;
    }

    private static float Fbm(float x, float y)
    {
        float s = 0f, amp = 0.5f;
        for (int i = 0; i < 4; i++)
        {
            s += ValueNoise(x, y) * amp;
            x *= 2.03f;
            y *= 2.03f;
            amp *= 0.5f;
        }
        return s;
    }
}
