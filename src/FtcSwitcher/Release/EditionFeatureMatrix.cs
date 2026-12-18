namespace FtcSwitcher.Release;

/// <summary>
/// Canonical release edition tiers for single-repo compile-time trimming (06 P-04 #4, P-05).
/// </summary>
internal enum ReleaseEditionKind
{
    /// <summary>Default personal/development build with all modules enabled.</summary>
    FullEdition = 0,

    /// <summary>Public open-source distribution build (strips unverified bundled assets &amp; embedded auth seeds).</summary>
    PublicDistribution = 1,

    /// <summary>Pure store-safe companion build (strips account switching, credential vault, mobile remote, credential sync &amp; unverified portraits).</summary>
    StoreEdition = 2
}

/// <summary>
/// Injectable compile-time edition flag set used to evaluate all three matrices in a single test run.
/// </summary>
[Flags]
internal enum EditionFlags
{
    None = 0,
    FullEdition = None,
    PublicDistribution = 1 << 0,
    StoreEdition = 1 << 1
}

/// <summary>
/// Logical product modules classified by release distribution sensitivity.
/// </summary>
internal enum FeatureModule
{
    // High-sensitivity / strippable modules (06 P-04 #4, P-05)
    AccountSwitching = 0,
    CredentialVault = 1,
    MobileRemoteControl = 2,
    CredentialCloudSync = 3,
    EmbeddedUnverifiedPortraits = 4,

    // Pure companion / stage / forge / local utility modules retained across all editions
    DesktopCompanion = 100,
    Stage3D = 101,
    Stage2D = 102,
    CreationForge = 103,
    LocalTools = 104,
    TrustedEventReadOnly = 105,
    LocalAssetImport = 106
}

/// <summary>
/// Immutable evaluated feature matrix for a given <see cref="EditionFlags"/> configuration.
/// </summary>
internal sealed record EditionFeatureSnapshot(
    ReleaseEditionKind Edition,
    EditionFlags Flags,
    bool AllowEmbeddedAuthSeeds,
    IReadOnlySet<FeatureModule> EnabledModules,
    IReadOnlySet<FeatureModule> DisabledModules,
    IReadOnlySet<FeatureModule> RestrictedModules)
{
    public bool IsEnabled(FeatureModule module) => EnabledModules.Contains(module);
}

/// <summary>
/// Single-repository compile-time edition trimming boundary (06 P-04 #4 &amp; P-05).
/// When neither <c>STORE_EDITION</c> nor <c>PUBLIC_DISTRIBUTION</c> is defined by MSBuild,
/// the build defaults to <see cref="ReleaseEditionKind.FullEdition"/> without modifying <c>.csproj</c>.
/// </summary>
internal static class EditionFeatureMatrix
{
    // ---- Compile-time symbol binding (injected by MSBuild during release integration) ----
#if STORE_EDITION
    public const bool IsStoreEditionCompiled = true;
    public const ReleaseEditionKind CompiledEdition = ReleaseEditionKind.StoreEdition;
    public const bool AllowAccountSwitching = false;
    public const bool AllowCredentialVault = false;
    public const bool AllowMobileRemoteControl = false;
    public const bool AllowCredentialCloudSync = false;
    public const bool AllowEmbeddedUnverifiedPortraits = false;
    public const bool AllowEmbeddedAuthSeeds = false;
#elif PUBLIC_DISTRIBUTION
    public const bool IsStoreEditionCompiled = false;
    public const ReleaseEditionKind CompiledEdition = ReleaseEditionKind.PublicDistribution;
    public const bool AllowAccountSwitching = true;
    public const bool AllowCredentialVault = true;
    public const bool AllowMobileRemoteControl = true;
    public const bool AllowCredentialCloudSync = true;
    public const bool AllowEmbeddedUnverifiedPortraits = false;
    public const bool AllowEmbeddedAuthSeeds = false;
#else
    public const bool IsStoreEditionCompiled = false;
    public const ReleaseEditionKind CompiledEdition = ReleaseEditionKind.FullEdition;
    public const bool AllowAccountSwitching = true;
    public const bool AllowCredentialVault = true;
    public const bool AllowMobileRemoteControl = true;
    public const bool AllowCredentialCloudSync = true;
    public const bool AllowEmbeddedUnverifiedPortraits = true;
    public const bool AllowEmbeddedAuthSeeds = true;
#endif

#if PUBLIC_DISTRIBUTION
    public const bool IsPublicDistributionCompiled = true;
#else
    public const bool IsPublicDistributionCompiled = false;
#endif

#if STORE_EDITION && PUBLIC_DISTRIBUTION
    public const EditionFlags CompiledFlags = EditionFlags.StoreEdition | EditionFlags.PublicDistribution;
#elif STORE_EDITION
    public const EditionFlags CompiledFlags = EditionFlags.StoreEdition;
#elif PUBLIC_DISTRIBUTION
    public const EditionFlags CompiledFlags = EditionFlags.PublicDistribution;
#else
    public const EditionFlags CompiledFlags = EditionFlags.FullEdition;
#endif

    // Clean core capabilities remain available in every edition (including StoreEdition).
    public const bool AllowDesktopCompanion = true;
    public const bool AllowStage3D = true;
    public const bool AllowStage2D = true;
    public const bool AllowCreationForge = true;
    public const bool AllowLocalTools = true;
    public const bool AllowTrustedEventReadOnly = true;
    public const bool AllowLocalAssetImport = true;

    private static readonly FeatureModule[] AllModules =
    [
        FeatureModule.AccountSwitching,
        FeatureModule.CredentialVault,
        FeatureModule.MobileRemoteControl,
        FeatureModule.CredentialCloudSync,
        FeatureModule.EmbeddedUnverifiedPortraits,
        FeatureModule.DesktopCompanion,
        FeatureModule.Stage3D,
        FeatureModule.Stage2D,
        FeatureModule.CreationForge,
        FeatureModule.LocalTools,
        FeatureModule.TrustedEventReadOnly,
        FeatureModule.LocalAssetImport
    ];

    private static readonly FeatureModule[] RestrictedModuleArray =
    [
        FeatureModule.AccountSwitching,
        FeatureModule.CredentialVault,
        FeatureModule.MobileRemoteControl,
        FeatureModule.CredentialCloudSync,
        FeatureModule.EmbeddedUnverifiedPortraits
    ];

    private static readonly IReadOnlyDictionary<FeatureModule, IReadOnlyList<string>> StripPatternsByModule =
        new Dictionary<FeatureModule, IReadOnlyList<string>>
        {
            [FeatureModule.AccountSwitching] =
            [
                "src/FtcSwitcher/AccountManagerForm.cs",
                "src/FtcSwitcher/AntigravityAddAccountForm.cs",
                "src/FtcSwitcher/AntigravityDesktopController.cs",
                "src/FtcSwitcher/AntigravityProtobuf.cs",
                "src/FtcSwitcher/AntigravityQuotaService.cs",
                "src/FtcSwitcher/AntigravitySqliteHelper.cs",
                "src/FtcSwitcher/AntigravitySwitchCoordinator.cs",
                "src/FtcSwitcher/CockpitToolsImporter.cs",
                "src/FtcSwitcher/CodexConfigService.cs",
                "src/FtcSwitcher/CodexDesktopController.cs",
                "src/FtcSwitcher/CodexQuotaService.cs",
                "src/FtcSwitcher/MultiInstanceManager.cs",
                "src/FtcSwitcher/MultiInstanceManagerForm.cs",
                "src/FtcSwitcher/QuotaRequestGuard.cs",
                "src/FtcSwitcher/SwitchCoordinator.cs"
            ],
            [FeatureModule.CredentialVault] =
            [
                "src/FtcSwitcher/AntigravityCredentialStore.cs",
                "src/FtcSwitcher/AntigravityNativeCliAuthService.cs",
                "src/FtcSwitcher/AntigravityOAuthService.cs",
                "src/FtcSwitcher/AntigravityVault.cs",
                "src/FtcSwitcher/CodexAuthVault.cs",
                "src/FtcSwitcher/EmbeddedAuth.json",
                "src/FtcSwitcher/EmbeddedOAuthClients.json",
                "src/FtcSwitcher/GoogleCloudAuthService.cs"
            ],
            [FeatureModule.MobileRemoteControl] =
            [
                "android/**",
                "src/FtcSwitcher/Assets/MobileRemoteApp.html",
                "src/FtcSwitcher/MobileAgentSessionManager.cs",
                "src/FtcSwitcher/MobileClipboardTransferService.cs",
                "src/FtcSwitcher/MobileConPtyService.cs",
                "src/FtcSwitcher/MobileEd25519.cs",
                "src/FtcSwitcher/MobileIceP2pEngine.cs",
                "src/FtcSwitcher/MobileNetworkDiscovery.cs",
                "src/FtcSwitcher/MobileNotificationService.cs",
                "src/FtcSwitcher/MobileRawWebSocket.cs",
                "src/FtcSwitcher/MobileRemoteForm.cs",
                "src/FtcSwitcher/MobileRemoteServer.cs",
                "src/FtcSwitcher/MobileScreenStreamService.cs",
                "src/FtcSwitcher/Remote/**",
                "src/FtcSwitcher/StreamHostClientBridge.cs",
                "src/FtcSwitcher/StreamHostProcess.cs"
            ],
            [FeatureModule.CredentialCloudSync] =
            [
                "src/FtcSwitcher/AgentSyncAdapters.cs",
                "src/FtcSwitcher/Argon2idKdf.cs",
                "src/FtcSwitcher/CloudSyncCrypto.cs",
                "src/FtcSwitcher/CloudSyncEngine.cs",
                "src/FtcSwitcher/CloudSyncForm.cs",
                "src/FtcSwitcher/CloudSyncModels.cs",
                "src/FtcSwitcher/GoogleDriveSyncProvider.cs",
                "src/FtcSwitcher/NotionMemorySyncProvider.cs",
                "src/FtcSwitcher/PersonalMemoryService.cs",
                "src/FtcSwitcher/S3CompatibleSyncProvider.cs",
                "src/FtcSwitcher/Sync/**",
                "src/FtcSwitcher/WebDavSyncProvider.cs"
            ],
            [FeatureModule.EmbeddedUnverifiedPortraits] =
            [
                "src/FtcSwitcher/Assets/AnimePortraits/*.jpg"
            ]
        };

    private static readonly IReadOnlyList<string> StoreStripPatterns = StripPatternsByModule.Values
        .SelectMany(static list => list)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static readonly IReadOnlyList<string> PublicStripPatterns =
    [
        "src/FtcSwitcher/Assets/AnimePortraits/*.jpg",
        "src/FtcSwitcher/EmbeddedAuth.json",
        "src/FtcSwitcher/EmbeddedOAuthClients.json"
    ];

    public static EditionFeatureSnapshot Current { get; } = Evaluate(CompiledFlags);

    /// <summary>Returns the canonical list of restricted / strippable high-sensitivity modules.</summary>
    public static IReadOnlyList<FeatureModule> GetRestrictedModules() => RestrictedModuleArray;

    /// <summary>Returns the full catalog of declared feature modules.</summary>
    public static IReadOnlyList<FeatureModule> GetAllModules() => AllModules;

    /// <summary>
    /// Resolves the effective edition from injectable flags. When both <see cref="EditionFlags.StoreEdition"/>
    /// and <see cref="EditionFlags.PublicDistribution"/> are set, <see cref="ReleaseEditionKind.StoreEdition"/> wins.
    /// </summary>
    public static ReleaseEditionKind ResolveEdition(EditionFlags flags)
    {
        if (flags.HasFlag(EditionFlags.StoreEdition))
            return ReleaseEditionKind.StoreEdition;
        if (flags.HasFlag(EditionFlags.PublicDistribution))
            return ReleaseEditionKind.PublicDistribution;
        return ReleaseEditionKind.FullEdition;
    }

    public static bool IsRestrictedModule(FeatureModule module) =>
        module is FeatureModule.AccountSwitching
            or FeatureModule.CredentialVault
            or FeatureModule.MobileRemoteControl
            or FeatureModule.CredentialCloudSync
            or FeatureModule.EmbeddedUnverifiedPortraits;

    /// <summary>Checks whether <paramref name="module"/> is enabled in the currently compiled edition.</summary>
    public static bool IsEnabled(FeatureModule module) => IsEnabled(module, CompiledFlags);

    /// <summary>Pure-function check for whether <paramref name="module"/> is enabled under <paramref name="flags"/>.</summary>
    public static bool IsEnabled(FeatureModule module, EditionFlags flags)
    {
        var edition = ResolveEdition(flags);
        return module switch
        {
            FeatureModule.AccountSwitching => edition != ReleaseEditionKind.StoreEdition,
            FeatureModule.CredentialVault => edition != ReleaseEditionKind.StoreEdition,
            FeatureModule.MobileRemoteControl => edition != ReleaseEditionKind.StoreEdition,
            FeatureModule.CredentialCloudSync => edition != ReleaseEditionKind.StoreEdition,
            FeatureModule.EmbeddedUnverifiedPortraits => edition == ReleaseEditionKind.FullEdition,

            FeatureModule.DesktopCompanion => true,
            FeatureModule.Stage3D => true,
            FeatureModule.Stage2D => true,
            FeatureModule.CreationForge => true,
            FeatureModule.LocalTools => true,
            FeatureModule.TrustedEventReadOnly => true,
            FeatureModule.LocalAssetImport => true,

            _ => false
        };
    }

    /// <summary>Returns whether embedded auth seed JSON resources may be bundled/read under <paramref name="flags"/>.</summary>
    public static bool AllowsEmbeddedAuthSeeds(EditionFlags flags) =>
        ResolveEdition(flags) == ReleaseEditionKind.FullEdition;

    /// <summary>Evaluates the complete feature matrix for <paramref name="flags"/>.</summary>
    public static EditionFeatureSnapshot Evaluate(EditionFlags flags)
    {
        var edition = ResolveEdition(flags);
        var enabled = new HashSet<FeatureModule>();
        var disabled = new HashSet<FeatureModule>();

        foreach (var module in AllModules)
        {
            if (IsEnabled(module, flags))
                enabled.Add(module);
            else
                disabled.Add(module);
        }

        return new EditionFeatureSnapshot(
            Edition: edition,
            Flags: flags,
            AllowEmbeddedAuthSeeds: AllowsEmbeddedAuthSeeds(flags),
            EnabledModules: enabled,
            DisabledModules: disabled,
            RestrictedModules: new HashSet<FeatureModule>(RestrictedModuleArray));
    }

    /// <summary>Returns repository-relative file glob patterns grouped by restricted module for physical stripping.</summary>
    public static IReadOnlyDictionary<FeatureModule, IReadOnlyList<string>> GetStripFilePatternsByModule() =>
        StripPatternsByModule;

    /// <summary>
    /// Declares the repository-relative file boundary patterns to physically exclude when packaging a
    /// pure <c>STORE_EDITION</c> release (06 P-04 #4). Never lists <c>True3D/</c>, <c>Forge/</c>, or <c>Release/</c>.
    /// </summary>
    public static IReadOnlyList<string> GetStripFilePatternsForStoreEdition() => StoreStripPatterns;

    /// <summary>
    /// Declares repository-relative file patterns excluded from <c>PUBLIC_DISTRIBUTION</c> packages (06 P-05).
    /// </summary>
    public static IReadOnlyList<string> GetStripFilePatternsForPublicDistribution() => PublicStripPatterns;
}
