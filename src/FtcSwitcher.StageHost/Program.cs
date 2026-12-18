using System.Drawing;
using System.Windows.Forms;
using FtcSwitcher.True3D;

namespace FtcSwitcher.StageHost;

internal sealed record StageHostCliOptions(
    string? PipeName,
    int ParentPid,
    Rectangle InitialRect,
    StageWindowBucket InitialBucket,
    IntPtr OwnerHwnd,
    string UserDataFolder,
    string? CreatorAssetsDirectory,
    string? ModelsDirectory,
    string? WebDistDirectory,
    bool ForceHwndFallback,
    bool EnableDevTools)
{
    public static StageHostCliOptions Parse(string[] args)
    {
        string? pipe = null;
        int parentPid = 0;
        int x = 160, y = 120, w = 512, h = 608;
        int bucketIdx = (int)StageWindowBucket.Standard;
        long owner = 0;
        string? udf = null;
        string? creatorDir = null;
        string? modelsDir = null;
        string? webDist = null;
        bool forceHwnd = false;
        bool devTools = false;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string? next = i + 1 < args.Length ? args[i + 1] : null;
            switch (a)
            {
                case "--pipe" when next is not null: pipe = next; i++; break;
                case "--parent-pid" when next is not null && int.TryParse(next, out int pp): parentPid = pp; i++; break;
                case "--x" when next is not null && int.TryParse(next, out int vx): x = vx; i++; break;
                case "--y" when next is not null && int.TryParse(next, out int vy): y = vy; i++; break;
                case "--width" when next is not null && int.TryParse(next, out int vw): w = Math.Max(64, vw); i++; break;
                case "--height" when next is not null && int.TryParse(next, out int vh): h = Math.Max(64, vh); i++; break;
                case "--bucket" when next is not null && int.TryParse(next, out int vb): bucketIdx = vb; i++; break;
                case "--owner" when next is not null && long.TryParse(next, out long vo): owner = vo; i++; break;
                case "--user-data-dir" when next is not null: udf = next; i++; break;
                case "--creator-assets" when next is not null: creatorDir = next; i++; break;
                case "--models-dir" when next is not null: modelsDir = next; i++; break;
                case "--web-dist" when next is not null: webDist = next; i++; break;
                case "--force-hwnd": forceHwnd = true; break;
                case "--devtools": devTools = true; break;
            }
        }

        var bucket = (uint)bucketIdx < (uint)StageBucketLayout.Buckets.Length
            ? (StageWindowBucket)bucketIdx
            : StageBucketLayout.SelectBucket(w, h);
        var spec = StageBucketLayout.GetSpec(bucket);

        string resolvedUdf = !string.IsNullOrWhiteSpace(udf)
            ? Path.GetFullPath(udf)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FtcSwitcher",
                "StageHost-WebView2");

        return new StageHostCliOptions(
            PipeName: pipe,
            ParentPid: parentPid,
            InitialRect: new Rectangle(x, y, spec.Width, spec.Height),
            InitialBucket: bucket,
            OwnerHwnd: new IntPtr(owner),
            UserDataFolder: resolvedUdf,
            CreatorAssetsDirectory: creatorDir,
            ModelsDirectory: modelsDir,
            WebDistDirectory: webDist,
            ForceHwndFallback: forceHwnd,
            EnableDevTools: devTools);
    }
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var options = StageHostCliOptions.Parse(args);

        using var form = new StageHostForm(options);
        Application.Run(form);
        form.EnsureWebViewProcessTreeTerminated();
        return form.ExitCode;
    }
}
