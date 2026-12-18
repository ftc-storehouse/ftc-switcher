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
    string? SharedEnvDirectory,
    string? SharedEnvRejectReason,
    string? CreatorAssetsDirectory,
    string? ModelsDirectory,
    string? WebDistDirectory,
    bool ForceHwndFallback,
    bool EnableDevTools)
{
    public bool UsingSharedEnvironment => !string.IsNullOrWhiteSpace(SharedEnvDirectory);
    public string EffectiveUserDataFolder => UsingSharedEnvironment ? SharedEnvDirectory! : UserDataFolder;

    private static readonly HashSet<string> ForbiddenCredentialSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "vault", "accounts", "credentials", "credential", "secrets", "secret",
        "auth", "tokens", "keyring", "keychain", "protect", "crypto",
        ".ssh", ".codex", ".claude", ".gemini", ".aws", ".azure", ".kube", ".gnupg", ".docker", ".npm", ".antigravity"
    };

    public static StageHostCliOptions Parse(string[] args)
    {
        string? pipe = null;
        int parentPid = 0;
        int x = 160, y = 120, w = 512, h = 608;
        int bucketIdx = (int)StageWindowBucket.Standard;
        long owner = 0;
        string? udf = null;
        string? rawSharedEnv = null;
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
                case "--shared-env-dir" when next is not null: rawSharedEnv = next; i++; break;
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

        string? validatedSharedEnv = null;
        string? sharedRejectReason = null;
        if (TryNormalizeAndValidateSharedEnvDir(rawSharedEnv, out string normalizedShared, out string? rejectReason))
        {
            validatedSharedEnv = normalizedShared;
        }
        else if (!string.IsNullOrEmpty(rejectReason))
        {
            sharedRejectReason = rejectReason;
        }

        return new StageHostCliOptions(
            PipeName: pipe,
            ParentPid: parentPid,
            InitialRect: new Rectangle(x, y, spec.Width, spec.Height),
            InitialBucket: bucket,
            OwnerHwnd: new IntPtr(owner),
            UserDataFolder: resolvedUdf,
            SharedEnvDirectory: validatedSharedEnv,
            SharedEnvRejectReason: sharedRejectReason,
            CreatorAssetsDirectory: creatorDir,
            ModelsDirectory: modelsDir,
            WebDistDirectory: webDist,
            ForceHwndFallback: forceHwnd,
            EnableDevTools: devTools);
    }

    /// <summary>
    /// Normalizes and validates T-22 <c>--shared-env-dir</c>.
    /// Empty/whitespace returns <c>false</c> with <c>rejectReason = null</c> (fall back to isolated UserDataFolder).
    /// Unsafe targets (drive roots, system directories, user profile/AppData roots, credential/vault/browser folders,
    /// UNC/device paths, or symlinks escaping to them) fail closed with a non-null <paramref name="rejectReason"/>.
    /// </summary>
    public static bool TryNormalizeAndValidateSharedEnvDir(string? rawPath, out string normalizedPath, out string? rejectReason)
    {
        normalizedPath = string.Empty;
        rejectReason = null;

        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        string trimmed = rawPath.Trim();
        if (trimmed.IndexOfAny(['\0', '*', '?', '<', '>', '|']) >= 0)
        {
            rejectReason = "invalid_characters";
            return false;
        }
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            rejectReason = "unc_or_device_path_forbidden";
            return false;
        }
        if (trimmed.Length >= 2 && trimmed[1] == ':' && !Path.IsPathFullyQualified(trimmed))
        {
            rejectReason = "drive_relative_path_forbidden";
            return false;
        }

        string full;
        try
        {
            full = NormalizeDirPath(Path.GetFullPath(trimmed));
        }
        catch
        {
            rejectReason = "malformed_path";
            return false;
        }

        if (!ValidateCanonicalSharedEnvPath(full, out rejectReason))
            return false;

        if (File.Exists(full))
        {
            rejectReason = "target_is_existing_file";
            return false;
        }

        // If the directory or any existing ancestor is a reparse point / symlink, validate its resolved final target too.
        try
        {
            string? probe = full;
            while (!string.IsNullOrEmpty(probe))
            {
                if (Directory.Exists(probe))
                {
                    var di = new DirectoryInfo(probe);
                    if (di.LinkTarget is not null)
                    {
                        var resolved = di.ResolveLinkTarget(returnFinalTarget: true);
                        if (resolved is null)
                        {
                            rejectReason = "unresolvable_symlink_forbidden";
                            return false;
                        }
                        string resolvedFull = NormalizeDirPath(Path.GetFullPath(resolved.FullName));
                        if (!ValidateCanonicalSharedEnvPath(resolvedFull, out rejectReason))
                            return false;
                    }
                }
                string? parent = Path.GetDirectoryName(probe);
                if (string.Equals(parent, probe, StringComparison.OrdinalIgnoreCase)) break;
                probe = parent;
            }
        }
        catch
        {
            rejectReason = "symlink_inspection_failed";
            return false;
        }

        normalizedPath = full;
        return true;
    }

    private static bool ValidateCanonicalSharedEnvPath(string full, out string? rejectReason)
    {
        rejectReason = null;
        string? root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
        {
            rejectReason = "missing_drive_root";
            return false;
        }
        string trimmedRoot = NormalizeDirPath(root);
        if (full.Equals(trimmedRoot, StringComparison.OrdinalIgnoreCase))
        {
            rejectReason = "drive_root_forbidden";
            return false;
        }

        string[] forbiddenSubtrees =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
        ];
        foreach (string sysDir in forbiddenSubtrees)
        {
            if (IsSameOrDescendant(full, sysDir))
            {
                rejectReason = "system_directory_forbidden";
                return false;
            }
        }

        string usersDir = Path.Combine(root, "Users");
        if (IsSamePath(full, usersDir))
        {
            rejectReason = "system_directory_forbidden";
            return false;
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string commonAppData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string tempRoot = Path.GetTempPath();

        string[] forbiddenExactRoots =
        [
            userProfile,
            localAppData,
            roamingAppData,
            commonAppData,
            tempRoot,
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            string.IsNullOrEmpty(localAppData) ? string.Empty : Path.Combine(localAppData, "FtcSwitcher"),
            string.IsNullOrEmpty(localAppData) ? string.Empty : Path.Combine(localAppData, "CodexModeSwitcher"),
            string.IsNullOrEmpty(roamingAppData) ? string.Empty : Path.Combine(roamingAppData, "FtcSwitcher"),
        ];
        foreach (string rootDir in forbiddenExactRoots)
        {
            if (IsSamePath(full, rootDir))
            {
                rejectReason = "profile_or_appdata_root_forbidden";
                return false;
            }
        }

        string[] forbiddenCredentialSubtrees =
        [
            CombineIfBase(roamingAppData, "Microsoft", "Credentials"),
            CombineIfBase(roamingAppData, "Microsoft", "Protect"),
            CombineIfBase(roamingAppData, "Microsoft", "Crypto"),
            CombineIfBase(localAppData, "Microsoft", "Credentials"),
            CombineIfBase(localAppData, "Microsoft", "Vault"),
            CombineIfBase(localAppData, "Microsoft", "Edge"),
            CombineIfBase(localAppData, "Google", "Chrome"),
            CombineIfBase(localAppData, "BraveSoftware"),
            CombineIfBase(roamingAppData, "Mozilla"),
            CombineIfBase(localAppData, "Antigravity"),
            CombineIfBase(roamingAppData, "Antigravity"),
            CombineIfBase(userProfile, ".config"),
            CombineIfBase(userProfile, ".git-credentials"),
        ];
        foreach (string credDir in forbiddenCredentialSubtrees)
        {
            if (IsSameOrDescendant(full, credDir))
            {
                rejectReason = "credential_directory_forbidden";
                return false;
            }
        }

        string relativeToRoot = full.Length > trimmedRoot.Length ? full[trimmedRoot.Length..] : string.Empty;
        foreach (string segment in relativeToRoot.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            if (ForbiddenCredentialSegments.Contains(segment))
            {
                rejectReason = "credential_directory_forbidden";
                return false;
            }
        }

        return true;
    }

    private static string CombineIfBase(string basePath, params string[] parts)
    {
        if (string.IsNullOrWhiteSpace(basePath)) return string.Empty;
        string current = basePath;
        foreach (string p in parts) current = Path.Combine(current, p);
        return current;
    }

    private static string NormalizeDirPath(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool IsSamePath(string candidate, string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        string normTarget = NormalizeDirPath(Path.GetFullPath(target));
        return candidate.Equals(normTarget, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSameOrDescendant(string candidate, string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        string normTarget = NormalizeDirPath(Path.GetFullPath(target));
        if (candidate.Equals(normTarget, StringComparison.OrdinalIgnoreCase)) return true;
        return candidate.StartsWith(normTarget + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var options = StageHostCliOptions.Parse(args);
        if (!string.IsNullOrEmpty(options.SharedEnvRejectReason))
        {
            Console.Error.WriteLine($"INVALID_SHARED_ENV_DIR:{options.SharedEnvRejectReason}");
            return 13;
        }

        using var form = new StageHostForm(options);
        Application.Run(form);
        form.EnsureWebViewProcessTreeTerminated();
        return form.ExitCode;
    }
}
