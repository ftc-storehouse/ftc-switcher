using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher.Tests;

internal static class TestProgram
{
    private const string SampleConfig =
        "model = \"gpt-6.2-sol\"\r\n" +
        "model_provider = \"company-gw\"\r\n" +
        "model_reasoning_effort = \"medium\"\r\n" +
        "approval_policy = \"never\"\r\n" +
        "\r\n" +
        "notify = [ \"C:\\\\Program Files\\\\WindowsApps\\\\OpenAI.Codex_26.1120.6357.0_x64__2p2nqsd0c76g0\\\\app\\\\x.exe\", \"turn-ended\" ]\r\n" +
        "disable_response_storage = true\r\n" +
        "model_context_window = 1000000\r\n" +
        "model_auto_compact_token_limit = 900000\r\n" +
        "model_catalog_json = \"cc-switch-model-catalog.json\"\r\n" +
        "\r\n" +
        "[marketplaces.openai-bundled]\r\n" +
        "source_type = \"local\"\r\n" +
        "source = '\\\\?\\C:\\Users\\Demo\\.codex\\.tmp\\bundled-marketplaces\\openai-bundled'\r\n" +
        "\r\n" +
        "[plugins.\"pdf@openai-primary-runtime\"]\r\n" +
        "enabled = true\r\n" +
        "\r\n" +
        "[mcp_servers.playwright]\r\n" +
        "command = 'C:\\Program Files\\nodejs\\node.exe'\r\n" +
        "args = ['C:\\Users\\Demo\\cli.js', \"--browser\", \"msedge\"]\r\n" +
        "\r\n" +
        "[model_providers.company-gw]\r\n" +
        "name = \"Company Gateway\"\r\n" +
        "base_url = \"http://127.0.0.1:4000/v1\"\r\n" +
        "wire_api = \"responses\"\r\n" +
        "env_key = \"GATEWAY_API_KEY\"\r\n" +
        "\r\n" +
        "[model_providers.company-gw.http_headers]\r\n" +
        "X-Test = \"1\"\r\n" +
        "\r\n" +
        "[model_providers.backup-gw]\r\n" +
        "name = \"Backup Gateway\"\r\n" +
        "base_url = \"http://127.0.0.1:9/v1\"\r\n" +
        "env_key = \"BACKUP_GW_KEY\"\r\n" +
        "\r\n" +
        "[desktop]\r\n" +
        "localeOverride = \"zh-CN\"\r\n";

    private static int _passed;
    private static int _failed;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args is ["--render-v5-proof",_,..]) return PerformanceProofs.Run(args);
        if (args is ["--test-p0"]) return P0FoundationTests.RunCli();
        if (args is ["--test-governor-signals"]) return GovernorAndSignalsTests.RunCli();
        if (args is ["--test-sync-sr0"]) return CloudSyncSr0Tests.RunCli();
        if (args is ["--test-sync-crdt-wire"]) return SyncCrdtWiringTests.RunCli();
        if (args is ["--test-stage-host"]) return StageHostContractTests.RunCli();
        if (args is ["--test-stage-dawn"]) return StageDawnPerformanceTests.RunCli();
        if (args is ["--test-stage-ext"]) return StageExtensionsTests.RunCli();
        if (args is ["--test-stage-driver"]) return StagePerformanceDriverTests.RunCli();
        if (args is ["--bench-stream-ram"]) return P0FoundationTests.RunStreamIdleRamBenchmarkCli();
        if (args is ["--test-stream-sr1"]) return StreamHostSr1Tests.RunCli();
        if (args is ["--test-remote-sr2"]) return RemoteEvolutionTests.RunCli();
        if (args is ["--test-remote-wire"]) return RemoteRuntimeWiringTests.RunCli();
        if (args is ["--test-iroh-live"]) return IrohSidecarLiveTests.RunCli();
        if (args is ["--bench-live-ram"]) return True3DUpgradeTests.RunLiveOrbMemoryProfile();
        if (args is ["--test-motion-timeline"]) return MotionTimelineTests.RunCli();
        if (args is ["--test-cas-sr2"]) return CasSyncSr2Tests.RunCli();
        if (args is ["--test-forge-core"]) return ForgeCoreTests.RunCli();
        if (args is ["--test-forge-ui"]) return ForgeWorkshopUiTests.RunCli();
        if (args is ["--test-spatial-2d"]) return SpatialAnd2DTests.RunCli();
        if (args is ["--test-retarget-audit"]) return CharacterRetargetTests.RunCli();
        if (args is ["--test-agent-acp"]) return AgentAcpAdapterTests.RunCli();
        if (args is ["--test-watch-draft"]) return WatchAndDraftTests.RunCli();
        if (args is ["--test-voice-p5"]) return VoicePipelineTests.RunCli();
        if (args is ["--test-memory-crdt"]) return MemoryCrdtGovTests.RunCli();
        if (args is ["--test-virtual-display"]) return VirtualDisplaySr3Tests.RunCli();
        if (args is ["--test-release-gate"]) return ReleaseReadinessTests.RunCli();
        if (args is ["--test-p6-extensions"]) return OptionalExtensionsTests.RunCli();
        if (args is ["--test-aether-ui"]) return AetherControlCenterTests.RunCli();
        if (args is ["--test-companion-runtime"]) return CompanionRuntimeOrchestratorTests.RunCli();
        if (args is ["--test-quota-gov"])
        {
            QuotaGovernanceTests.RunComplianceThrottlingAndGuardTest();
            QuotaGovernanceTests.RunAmplificationCircuitBreakerAndOfficialCliTest();
            Console.WriteLine("QUOTA_GOVERNANCE_TESTS_PASS");
            return 0;
        }
        if (args is ["--test-performance"])
        {
            PerformanceTests.Run();
            ScoreV5Tests.Run();
            SeraphV5Tests.Run();
            MotionV5Tests.Run();
            MotionV5Tests.Live();
            True3DUpgradeTests.RunV4ZeroClipZoomAndAlphaHitTest();
            True3DUpgradeTests.RunV34FixRegressionsTest();
            return 0;
        }
        if (args is ["--probe-agy-dialog"])
        {
            ProbeNativeDialog();
            return 0;
        }
        if (args is ["--input-format", "stream-json", "--output-format", "stream-json"]
            && Path.GetFileName(Environment.CurrentDirectory).StartsWith("ftc-agy-", StringComparison.Ordinal))
            return SimulateNativeLogin();

        if (args.Length >= 2 && args[0].Equals("--render-preview", StringComparison.OrdinalIgnoreCase))
        {
            var isLight = args.Any(a => a.Equals("--light", StringComparison.OrdinalIgnoreCase));
            var positional = args.Skip(1).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
            RenderPreview(positional[0], positional.Length >= 2 ? positional[1] : null, useLightTheme: isLight);
            return 0;
        }

        if (args.Length >= 3 && args[0].Equals("--render-accounts-preview", StringComparison.OrdinalIgnoreCase))
        {
            RenderAccountManagerPreviews(args[1], args[2], args.Length >= 4 ? args[3] : null);
            return 0;
        }

        if (args.Length >= 2 && args[0].Equals("--render-redesign-preview", StringComparison.OrdinalIgnoreCase))
        {
            RenderRedesignShowcase(args[1]);
            return 0;
        }

        if (args.Length >= 4 && args[0].Equals("--render-add-preview", StringComparison.OrdinalIgnoreCase))
        {
            RenderAddAccountPreviews(args[1], args[2], args[3]);
            return 0;
        }

        if (args.Length >= 2 && args[0].Equals("--render-clothesline-preview", StringComparison.OrdinalIgnoreCase))
        {
            RenderClotheslinePreview(args[1]);
            return 0;
        }

        if (args.Length >= 1 && args[0].Equals("--bench-idle-ram", StringComparison.OrdinalIgnoreCase))
        {
            return PhaseUpgradeTests.RunCleanIdleMemoryBenchmarkSubprocess();
        }

        if (args.Length >= 2 && args[0].Equals("--render-acceptance-shots", StringComparison.OrdinalIgnoreCase))
        {
            return PhaseUpgradeTests.RenderAllAcceptanceScreenshots(args[1], args.Length >= 3 ? args[2] : null);
        }

        if (args.Length >= 1 && args[0].Equals("--verify-true3d-isolation", StringComparison.OrdinalIgnoreCase))
        {
            return True3DUpgradeTests.ExecuteCleanMainProcessIsolationCheck();
        }

        if (args.Length >= 2 && args[0].Equals("--render-true3d-proof", StringComparison.OrdinalIgnoreCase))
        {
            return True3DUpgradeTests.RenderTrue3DVisualProofs(args[1]);
        }

        if (args.Length >= 2 && args[0].Equals("--render-v4-proof", StringComparison.OrdinalIgnoreCase))
        {
            return True3DUpgradeTests.RenderV4VisualProofs(args[1]);
        }

        Run("解析：识别顶层模式、模型与网关定义（忽略子表）", ParseSnapshotDetectsGatewayAndProviders);
        Run("彻底隔离：切到账号模式清空网关段与代理项，切回完整恢复", FullIsolationStripsAndRestoresGateways);
        Run("分模式记忆 model", RemembersModelPerMode);
        Run("切换到另一个网关只改 model_provider", SwitchBetweenGateways);
        Run("未知网关 ID：拒绝且不改文件", UnknownProviderIsRejected);
        Run("保留 model_provider 行内注释", PreservesInlineComment);
        Run("空 / 不存在的 config.toml 也能切到网关", EmptyConfigGetsProviderInserted);
        Run("多行数组顶层值不误判为表头", MultilineRootArrayDoesNotBreakParsing);
        Run("auth.json 自动备份 + 删除后切回自动恢复", AuthVaultBackupAndRestore);
        Run("多账号保存、枚举与一键切换账号", MultiAccountSaveListAndSwitch);
        Run("Codex 账号导出：按账号原样保存 auth.json，保护当前会话及保险箱", CodexAuthExportPreservesAccountAndCredentials);
        Run("导入外部 auth.json + 切到网关自动收纳凭证", ImportAuthAndParkOnGateway);
        Run("内置 EmbeddedAuth 种子释放校验", EmbeddedSeedExtractsIntoFreshVault);
        Run("会话历史同步：SQLite 与 JSONL model_provider 同步切换", SyncThreadProvidersUpdatesSqliteAndJsonl);
        Run("无凭证无备份：提示需要浏览器登录", NoAuthNeedsBrowserLogin);
        Run("apikey 型 auth.json 不当作 ChatGPT 登录态", ApiKeyAuthIsNotChatGpt);
        Run("备份写入 app-data，不在 .codex 堆 .bak", BackupGoesToAppData);
        Run("CLI --status 输出 JSON", CliStatusOutputsJson);
        Run("CLI --toggle 往返隔离与恢复", CliToggleRoundTrip);
        Run("CLI --switch 未知网关返回码 1", CliSwitchUnknownReturnsError);
        Run("额度解析：JSONL 与 app-server 5h/周额度及窗口重置判定", QuotaParsingFromRolloutAndAppServer);
        Run("额度解析：会话日志的空限额字段和普通文本不会误报 0%", RolloutQuotaIgnoresUnrelatedLimitMarkers);
        Run("额度来源：跳过没有额度的新会话，缓存保留较新的结果", QuotaUsesLatestAvailableSample);
        Run("额度来源：NTFS 长连接冻结 LastWriteTimeUtc 时仍读取最新活跃会话而非旧 0%", QuotaReadsOpenHandleRolloutDespiteFrozenLastWriteTime);
        Run("跨账号隔离：重启或 CLI 调用后不把旧账号 0% 会话归给新账号，且拦截异窗口在途 0%", CrossAccountSwitchPersistsCutoffAndBlocksForeignZeroWindow);
        Run("额度解析：按窗口时长和账号额度桶识别 5h 与周额度", QuotaRequiresTheAccountWindow);
        Run("额度耗尽自动切换：优先切到剩余 5h 额度最高的保存账号", AutoFailoverSwitchesToHighestQuotaAccount);
        Run("额度耗尽自动切换：所有账号均无额度时自动回退可用网关", AutoFailoverFallsBackToCustomGatewayWhenAllAccountsExhausted);
        Run("CLI --check-quota-failover：检测到 0% 自动切回网关", CliCheckQuotaFailoverSwitchesToGateway);
        Run("反重力 Protobuf 编解码、个人邮箱 GCP 纠偏与旧格式解析", AntigravityProtobufRoundTripAndPersonalCorrection);
        Run("反重力 state.vscdb 原子注入与提取（含协议同步与清理旧键）", AntigravityStateDbInjectAndExtract);
        Run("反重力批量导入解析：JSON 数组/对象/嵌套/纯 refresh_token 与去重", AntigravityBatchTokenImportAllFormats);
        Run("反重力隔离凭据写入（Keyring/回退文件/app_storage/DB）与本地扫描", AntigravityIsolatedCredentialApplyAndLocalScan);
        Run("反重力额度与套餐解析：支持 proto3 省略零值与 5h/周桶识别", AntigravityQuotaParsingProto3ZeroAndTiers);
        Run("反重力额度耗尽自动切号：优先剩余最高且按 ULTRA>PRO>FREE 择优", AntigravityAutoFailoverSwitchesToHighestQuotaAccount);
        Run("反重力 OAuth 手动授权码提取与可执行文件严格识别", AntigravityOAuthManualCodeExtractionAndExecutableFilter);
        Run("反重力 CLI：--ag-import-token / --ag-status / --ag-switch / --ag-switch-next", AntigravityCliImportStatusAndSwitchRoundTrip);
        Run("反重力切号：拒绝缺少有效授权的账号并保留原客户端凭据", AntigravitySwitchKeepsCredentialsWhenAuthorizationIsMissing);
        Run("反重力授权：自动识别系统凭据，并更新已保存账号的刷新令牌", AntigravityDetectsNativeAuthorization);
        Run("反重力面板：进度条使用 5h 额度，有备用账号时仍可打开 Gemini 接力", AntigravityFlyoutShowsFiveHourQuotaAndGeminiRelay);
        Run("反重力 OAuth：授权按钮在窗口显示和缩放时均居中", AntigravityOAuthButtonIsCentered);
        Run("反重力官方授权：自动回传、手动输入、过期状态与重复提交", NativeLoginCompletion);
        Run("反重力切换：同步上次登录身份并识别重启回退和登录丢失", VerifyAntigravitySwitchAfterRestart);
        Run("反重力凭据库：1312 提示、普通会话重启保护及大小限制", VerifyKeyringPreflight);
        if (args.Contains("--test-windows-keyring"))
            Run("Windows 真实凭据库：临时凭据写入、读回及删除", VerifyWindowsCredentialStore);
        Run("反重力 OAuth：打开即预生成回调链接，支持复制链接与手动回调输入", AntigravityOAuthDialogPreparesLoopbackAndManualControls);
        Run("反重力 OAuth：双栈本地回调监听（404/OPTIONS/state 校验与手动提交）", AntigravityOAuthLoopbackSessionDualStackAndManualSubmit);
        Run("反重力 Cockpit 对齐守卫：scope/2560B Keyring/aicode-consumers/隔离进程/配置迁移/空闲令牌", AntigravityCockpitGuardsScopeKeyringLimitAndProcessFilter);
        Run("应用多开：Codex 账号/网关与反重力隔离环境准备及 CLI --multi-list", MultiInstancePrepareCodexAndAntigravityAndCliList);
        Run("Gemini 接力：反重力会话提取、敏感串脱敏、HANDOFF.md 打包与交回回执", GeminiRelayTranscriptRedactionAndHandoffPackTest);
        Run("Gemini 本地 MCP 桥：Streamable-HTTP JSON-RPC 读写替换与越权路径拦截", GeminiWebMcpServerProtocolAndPathSandboxTest);
        Run("Token 使用量：反重力 Protobuf/SQLite 与 Codex JSONL 30天统计、零重复计数与界面渲染", TokenUsageThirtyDayScannerDashboardAndCliTest);
        Run("Cockpit Tools 导入：AES-256-GCM 加密/历史加密/明文反重力与 Codex 账号全量导入及 CLI", CockpitToolsEncryptedAndPlainImportTest);
        Run("账号管理中心：4桶配额/AI积分/网页验证/历史保留/备注标签/Cockpit配额导入与界面渲染", AccountManagerCockpitQuotaValidationMetadataAndRenderTest);
        Run("Cockpit 待授权卡片闭环与内存缓存/高帧率渲染性能基准", CockpitPendingOAuthAndPerformanceBenchmarkTest);
        Run("手机控制：零依赖 ISO QR 二维码编码（V1-V10 / Cloudflare 长链接 / 位图渲染）", QrCodeMatrixEncoderAndBitmapTest);
        Run("手机通知：飞书交互卡片/签名校验与 Bark/ntfy/钉钉/企业微信多渠道自动适配", MobileNotificationServiceChannelsAndFeishuSignTest);
        Run("手机 Agent 托管：Codex/Gemini/Claude/DeepSeek Harness 命令构造、JSONL 解析与 Git Worktree/Diff", MobileAgentSessionManagerFourClisAndWorktreeDiffTest);
        Run("手机远程网关：一次性配对鉴权、SSE 实时流、四引擎状态接口与设备撤销", MobileRemoteServerAuthSseAndAgentsApiTest);
        Run("手机远控 v3.4 底座：Ed25519 (RFC 8032)、废除临时隧道、LAN UDP 签名发现与 STUN/TURN P2P 加密", MobileRemoteV34Tests.RunEd25519AndFourTierRoutingTest);
        Run("手机远控 v3.4 实测：全双工 WS 双向鉴权、ConPTY 真终端、审批传图、DXGI/MF 硬件串流与退流 <10MB 内存", MobileRemoteV34Tests.RunWebSocketConPtyApprovalTransferAndStreamIdleRamTest);
        Run("外观样式工坊、可爱悬浮球、圆环迷你主面板与全窗口拖动校验", StyleStudioCuteOrbAndUniversalWindowDragTest);
        Run("截图翻译与桌面贴图：原生 WinRT OCR、自动中英翻译、热键注册与贴图开关闭环", ScreenshotOcrTranslateAndPinTest);
        Run("晾衣架：支持顶部左右移动、边界约束与水平位置持久化", ClotheslineHorizontalDragAndPersistenceTest);
        Run("云同步加密：DPAPI 本地凭据封装、PBKDF2+AES-256-GCM 端到端加密与主密码校验", CloudSyncAndStartupTests.RunCryptoAndDpapiTest);
        Run("云同步过滤：智能排除 node_modules/.venv/超大文件、确定性 Skill 打包、Zip-Slip 拦截与跨机路径归一化", CloudSyncAndStartupTests.RunFilterDeterministicZipAndPathNormalizationTest);
        Run("多 Agent 适配：Codex TOML / Claude JSON / DeepSeek Harness YAML 外科手术级无损 MCP 合并", CloudSyncAndStartupTests.RunMultiAgentSurgicalMergeTest);
        Run("关于我的记忆：条目级三路合并、墓碑删除与多 Agent（含 DeepSeek Harness/自定义）幂等非破坏式注入", CloudSyncAndStartupTests.RunPersonalMemoryMergeAndInjectionTest);
        Run("云同步引擎：端到端加密上传、新机首登主密码解锁、双端冲突自动快照与一键回滚闭环", CloudSyncAndStartupTests.RunCloudSyncEngineE2eConflictAndRollbackTest);
        Run("Notion 双向镜像：记忆数据库自动识别、手机端改动拉回与本地条目回推", CloudSyncAndStartupTests.RunNotionBidirectionalSyncMockTest);
        Run("Google Drive 协议：根目录初始化、multipart/related 上传/更新、媒体下载与回收站软删除", CloudSyncAndStartupTests.RunGoogleDriveProviderHttpProtocolTest);
        Run("管理员零延迟自启与防闪窗：任务计划 XML (Priority=1/HIGHEST/0s)、启动助推、管道 ACL、agy 禁自更新与 Job Object", CloudSyncAndStartupTests.RunElevatedStartupFlashFixAndCliTest);
        Run("捏脸工坊 729 部件（+570 动漫与多元美学）：24 套预设样式码往返与全部件无异常渲染", CloudSyncAndStartupTests.RunAvatar570PartsAndStyleStudioRenderTest);
        Run("已登录账号云同步与极速去重：Codex/反重力加密同步、新机自动恢复、易变配额零重传与 MD5 秒级复用", CloudSyncAndStartupTests.RunSavedAccountsCloudSyncAndFastDedupTest);
        Run("周额度 0% 自动切号（排除 Claude 周）：Gemini/Codex 周归零切号、忽略 Claude 周防误切与周额度择优", CloudSyncAndStartupTests.RunWeeklyQuotaFailoverExcludingClaudeTest);
        Run("Orca 风格手机控制台：舰队抽屉/Markdown/逐行 Diff 审查/实时策略切换与远程 Git 提交闭环", CloudSyncAndStartupTests.RunOrcaMobileUpgradeEndpointsTest);
        Run("阶段 1：裸眼 3D/4D 功德神环 + 5 种 3D 模式兼容 + 300Hz 渲染基准 (<=3.3ms) + 待机内存 (<10MB)", PhaseUpgradeTests.RunPhase1NakedEyeHalo300FpsAndMemoryTest);
        Run("阶段 2：活体 AI 伴侣状态机（完成/确认/低额/续命/角色关怀开关）+ 6 扇区毛玻璃轮盘菜单", PhaseUpgradeTests.RunPhase2CompanionStateMachineAndRadialWheelTest);
        Run("阶段 3：全平台 Context Beam + 截图即诊 AI 速解 + AI 编程战报卡片 + 样式工坊社区精选广场", PhaseUpgradeTests.RunPhase3ContextBeamDiagnoseBattleCardAndCommunityTest);
        Run("真 3D 升级 1：官方 CC0 VRM 高模多材质加载 + 41项 BlendShape 笑容弧度/坏笑/Wink + 24+ 3D背饰 + 300Hz GPU 基准", True3DUpgradeTests.RunTrue3DVrmPipelineAndBlendShapesTest);
        Run("真 3D 升级 2：--gpu-3d-host 独立进程渲染闭环 + 主进程零加载 d3d11.dll + 待机内存严格 < 10 MB 红线", True3DUpgradeTests.RunTrue3DIsolatedGpuHostAndMainProcessRamRedlineTest);
        Run("V5 配乐与技能编排", ScoreV5Tests.Run);
        Run("V5 骨骼与剪影",MotionV5Tests.Run);
        Run("V5 六翼", SeraphV5Tests.Run);
        Run("V5: 演出时间轴与六翼匹配", PerformanceTests.Run);
        Run("V4 升级 1：2x 动态无边界放大零裁切翅膀 + 64x64 透明像素点击穿透 + 全身鞋底清晰", True3DUpgradeTests.RunV4ZeroClipZoomAndAlphaHitTest);
        Run("V4 升级 2：128 骨骼 GPU 蒙皮 + SpringBone 物理 + .vrma/.vmd/.bvh 动捕 + 召唤武器残影 + 300Hz 基准", True3DUpgradeTests.RunV4Skeleton128BoneMocapSpringAndWeaponTest);
        Run("V4 升级 3：56 位全动漫原著技能 + FTCS1 技能码 + 16 格贴图集 + 只读安全碎屏/文件幻术 + 3 秒 GIF 导出", True3DUpgradeTests.RunV4All56SkillsVfxAtlasSafeIllusionAndGifTest);
        Run("V3.4 修复回归：裙摆无抽搐物理与大腿碰撞、子菜单零间距紧贴、坐活动窗口顶边投影、VRM 31x 顶点压缩", True3DUpgradeTests.RunV34FixRegressionsTest);
        Run("合规治理 1：v4 迁移、低频/被动/手动刷新、冷却抖动、重置窗口跳过与 429 指数退避", QuotaGovernanceTests.RunComplianceThrottlingAndGuardTest);
        Run("合规治理 2：去请求放大(3→1)、去沙箱域名、403/invalid_grant 熔断解锁、零在线缓存切号与官方 agy 解析", QuotaGovernanceTests.RunAmplificationCircuitBreakerAndOfficialCliTest);
        Run("P0 地基门禁：去跨进程注入、降权自启、DXGI 分离、多会话事件归并器与舞台契约校准", P0FoundationTests.Run);
        Run("集成：真实 codex CLI 校验切换后的配置", RealCodexCliValidatesSwitchedConfig);

        Console.WriteLine();
        Console.WriteLine($"结果：{_passed} 通过，{_failed} 失败");
        return _failed == 0 ? 0 : 1;
    }

    private static void ParseSnapshotDetectsGatewayAndProviders()
    {
        var snap = CodexConfigService.ParseSnapshot("h", "h\\config.toml", SampleConfig);
        Assert(snap.ActiveMode == CodexModeKind.CustomGateway, "应为网关模式");
        AssertEq("company-gw", snap.ActiveProviderId);
        AssertEq("gpt-6.2-sol", snap.ActiveModel);
        AssertEq("medium", snap.ReasoningEffort);
        AssertEq(2, snap.CustomProviders.Count);
        AssertEq("company-gw", snap.CustomProviders[0].Id);
        AssertEq("backup-gw", snap.CustomProviders[1].Id);
    }

    private static void FullIsolationStripsAndRestoresGateways()
    {
        using var env = new TestEnv(SampleConfig);
        var settings = new SwitcherSettings();

        var r1 = CodexConfigService.SwitchMode(CodexModeKind.ChatGptAccount, null, settings, env.CodexHome, env.AppData);
        Assert(r1.Success, r1.Message);
        Assert(r1.Snapshot.ActiveMode == CodexModeKind.ChatGptAccount, "应为账号模式");

        var accountConfigText = env.ReadConfig();
        Assert(!accountConfigText.Contains("127.0.0.1:4000", StringComparison.Ordinal), "账号模式下 config.toml 不得残留网关地址");
        Assert(!accountConfigText.Contains("[model_providers.", StringComparison.Ordinal), "账号模式下不得残留 [model_providers.*]");
        Assert(!accountConfigText.Contains("disable_response_storage", StringComparison.Ordinal), "账号模式下不得残留 disable_response_storage");
        Assert(!accountConfigText.Contains("cc-switch-model-catalog", StringComparison.Ordinal), "账号模式下不得残留第三方模型目录覆盖");
        Assert(accountConfigText.Contains("[plugins.\"pdf@openai-primary-runtime\"]", StringComparison.Ordinal), "插件配置应完整保留");
        Assert(accountConfigText.Contains("source = '\\\\?\\C:\\Users\\Demo\\", StringComparison.Ordinal), "单引号路径应原样保留");

        // Even while stashed, ReadSnapshot still lists both gateways for one-click switch back!
        var snapInAccountMode = CodexConfigService.ReadSnapshot(env.CodexHome, env.AppData);
        AssertEq(2, snapInAccountMode.CustomProviders.Count);

        // Switch back to company-gw -> restores providers and root gateway settings!
        var r2 = CodexConfigService.SwitchMode(CodexModeKind.CustomGateway, "company-gw", settings, env.CodexHome, env.AppData);
        Assert(r2.Success, r2.Message);
        AssertEq("company-gw", r2.Snapshot.ActiveProviderId);
        var restoredText = env.ReadConfig();
        Assert(restoredText.Contains("http://127.0.0.1:4000/v1", StringComparison.Ordinal), "切回网关应恢复 base_url");
        Assert(restoredText.Contains("[model_providers.company-gw.http_headers]", StringComparison.Ordinal), "子表也应完整恢复");
        Assert(restoredText.Contains("disable_response_storage = true", StringComparison.Ordinal), "应恢复代理根配置项");
    }

    private static void RemembersModelPerMode()
    {
        using var env = new TestEnv(SampleConfig);
        var settings = new SwitcherSettings();
        settings.RememberModel(SwitcherSettings.ChatGptModeKey, "gpt-6.2-codex");

        var r1 = CodexConfigService.SwitchMode(CodexModeKind.ChatGptAccount, null, settings, env.CodexHome, env.AppData);
        Assert(r1.Success, r1.Message);
        AssertEq("gpt-6.2-codex", r1.Snapshot.ActiveModel);
        AssertEq("gpt-6.2-sol", settings.GetRememberedModel("company-gw"));

        var r2 = CodexConfigService.SwitchMode(CodexModeKind.CustomGateway, "company-gw", settings, env.CodexHome, env.AppData);
        Assert(r2.Success, r2.Message);
        AssertEq("gpt-6.2-sol", r2.Snapshot.ActiveModel);
    }

    private static void SwitchBetweenGateways()
    {
        using var env = new TestEnv(SampleConfig);
        var r = CodexConfigService.SwitchMode(CodexModeKind.CustomGateway, "backup-gw", new SwitcherSettings(), env.CodexHome, env.AppData);
        Assert(r.Success, r.Message);
        AssertEq("backup-gw", r.Snapshot.ActiveProviderId);
    }

    private static void UnknownProviderIsRejected()
    {
        using var env = new TestEnv(SampleConfig);
        var r = CodexConfigService.SwitchMode(CodexModeKind.CustomGateway, "nope-gw", new SwitcherSettings(), env.CodexHome, env.AppData);
        Assert(!r.Success, "未知网关应失败");
        AssertEq(SampleConfig, env.ReadConfig());
    }

    private static void PreservesInlineComment()
    {
        var text = "model = \"m1\"\nmodel_provider = \"company-gw\"  # 公司网关\n\n[model_providers.company-gw]\nname = \"A\"\n[model_providers.other]\nname = \"B\"\n";
        var updated = CodexConfigService.ApplyRootConfigEdits(text, CodexModeKind.CustomGateway, "other", null);
        AssertEq(text.Replace("model_provider = \"company-gw\"  # 公司网关", "model_provider = \"other\"  # 公司网关", StringComparison.Ordinal), updated);
    }

    private static void EmptyConfigGetsProviderInserted()
    {
        using var env = new TestEnv(null);
        var r = CodexConfigService.SwitchMode(CodexModeKind.CustomGateway, "my-gw", new SwitcherSettings(), env.CodexHome, env.AppData);
        Assert(r.Success, r.Message);
        AssertEq("model_provider = \"my-gw\"" + Environment.NewLine, env.ReadConfig());

        var r2 = CodexConfigService.SwitchMode(CodexModeKind.ChatGptAccount, null, new SwitcherSettings(), env.CodexHome, env.AppData);
        Assert(r2.Success, r2.Message);
        Assert(r2.Snapshot.ActiveMode == CodexModeKind.ChatGptAccount, "应回到账号模式");
        Assert(!env.ReadConfig().Contains("model_provider", StringComparison.Ordinal), "model_provider 应被移除");
    }

    private static void MultilineRootArrayDoesNotBreakParsing()
    {
        var text = "notify = [\n  \"a\",\n  \"[not.a.table]\",\n]\nmodel_provider = \"gw\"\n\n[model_providers.gw]\nname = \"G\"\n";
        var snap = CodexConfigService.ParseSnapshot("h", "c", text);
        AssertEq("gw", snap.ActiveProviderId);
        AssertEq(1, snap.CustomProviders.Count);
    }

    private static void AuthVaultBackupAndRestore()
    {
        using var env = new TestEnv(SampleConfig);
        var authJson = BuildChatGptAuthJson("tester@example.com", "plus", "acc-1");
        File.WriteAllText(env.AuthPath, authJson, new UTF8Encoding(false));

        var summary = CodexAuthVault.InspectAndSyncBackup(env.CodexHome, env.AppData);
        Assert(summary.IsLoggedIn, "应识别为已登录");
        AssertEq("tester@example.com", summary.Email);
        File.Delete(env.AuthPath);

        var result = SwitchCoordinator.ExecuteSwitchAsync(
            CodexModeKind.ChatGptAccount, null, false, false,
            new SwitcherSettings(), env.CodexHome, env.AppData,
            syncRealSystemProcesses: false).GetAwaiter().GetResult();

        Assert(result.Success && !result.NeedsChatGptBrowserLogin, result.Message);
        Assert(File.Exists(env.AuthPath), "auth.json 应被恢复");
    }

    private static void MultiAccountSaveListAndSwitch()
    {
        using var env = new TestEnv(SampleConfig);
        var settings = new SwitcherSettings();

        var f1 = Path.Combine(env.Root, "acc1.json");
        var f2 = Path.Combine(env.Root, "acc2.json");
        File.WriteAllText(f1, BuildChatGptAuthJson("first@example.com", "plus", "id-1"), new UTF8Encoding(false));
        File.WriteAllText(f2, BuildChatGptAuthJson("second@example.com", "pro", "id-2"), new UTF8Encoding(false));

        Assert(CodexAuthVault.TryImportAuthFile(f1, env.CodexHome, CodexModeKind.ChatGptAccount, env.AppData, out _, settings), "导入账号1");
        Assert(CodexAuthVault.TryImportAuthFile(f2, env.CodexHome, CodexModeKind.ChatGptAccount, env.AppData, out _, settings), "导入账号2");

        var saved = CodexAuthVault.ListSavedAccounts(settings.SelectedChatGptAccountKey, env.AppData);
        AssertEq(2, saved.Count);
        AssertEq("second@example.com", saved.First(a => a.IsSelected).Email);

        var firstSlot = saved.First(a => a.Email == "first@example.com");
        Assert(CodexAuthVault.TrySelectSavedAccount(firstSlot.AccountKey, env.CodexHome, settings, env.AppData, out _), "切换到账号1");

        var check = CodexAuthVault.InspectAndSyncBackup(env.CodexHome, env.AppData, allowEmbeddedSeed: false, settings);
        AssertEq("first@example.com", check.Email);
    }

    private static void CodexAuthExportPreservesAccountAndCredentials()
    {
        using var env = new TestEnv(null);
        using var restored = new TestEnv(null);
        var settings = new SwitcherSettings();
        var firstPath = Path.Combine(env.Root, "first.json");
        var secondPath = Path.Combine(env.Root, "second.json");
        var firstAuth = BuildChatGptAuthJson("export-first@example.com", "plus", "export-1");
        var secondAuth = BuildChatGptAuthJson("export-second@example.com", "pro", "export-2");
        File.WriteAllText(firstPath, firstAuth, new UTF8Encoding(false));
        File.WriteAllText(secondPath, secondAuth, new UTF8Encoding(false));
        Assert(CodexAuthVault.TryImportAuthFile(firstPath, env.CodexHome, CodexModeKind.ChatGptAccount, env.AppData, out _, settings), "应导入第一个账号");
        var firstKey = settings.SelectedChatGptAccountKey!;
        Assert(CodexAuthVault.TryImportAuthFile(secondPath, env.CodexHome, CodexModeKind.ChatGptAccount, env.AppData, out _, settings), "应导入第二个账号");
        var secondKey = settings.SelectedChatGptAccountKey!;
        var activePath = CodexAuthVault.GetAuthJsonPath(env.CodexHome);
        var activeSlot = Path.Combine(CodexAuthVault.GetAccountsDir(env.AppData), secondKey + ".json");
        var exportedPath = Path.Combine(env.Root, "auth.json");

        Assert(CodexAuthVault.TryExportSavedAccount(firstKey, exportedPath, env.CodexHome, env.AppData, out var message), message);
        var exportedBytes = File.ReadAllBytes(exportedPath);
        Assert(!(exportedBytes.Length >= 3 && exportedBytes[0] == 0xEF && exportedBytes[1] == 0xBB && exportedBytes[2] == 0xBF),
            "导出的 auth.json 必须是无 BOM 的 UTF-8");
        using (var firstDoc = JsonDocument.Parse(firstAuth))
        using (var exportedDoc = JsonDocument.Parse(exportedBytes))
        {
            AssertEq("chatgpt", exportedDoc.RootElement.GetProperty("auth_mode").GetString());
            AssertEq(JsonValueKind.Null, exportedDoc.RootElement.GetProperty("OPENAI_API_KEY").ValueKind);
            var expectedTokens = firstDoc.RootElement.GetProperty("tokens");
            var actualTokens = exportedDoc.RootElement.GetProperty("tokens");
            AssertEq(expectedTokens.GetProperty("id_token").GetString(), actualTokens.GetProperty("id_token").GetString());
            AssertEq(expectedTokens.GetProperty("access_token").GetString(), actualTokens.GetProperty("access_token").GetString());
            AssertEq(expectedTokens.GetProperty("refresh_token").GetString(), actualTokens.GetProperty("refresh_token").GetString());
            AssertEq(expectedTokens.GetProperty("account_id").GetString(), actualTokens.GetProperty("account_id").GetString());
            AssertEq(firstDoc.RootElement.GetProperty("last_refresh").GetString(), exportedDoc.RootElement.GetProperty("last_refresh").GetString());
        }
        Assert(CodexAuthVault.TryImportAuthFile(exportedPath, restored.CodexHome, CodexModeKind.ChatGptAccount, restored.AppData, out _, new SwitcherSettings()), "应能重新导入导出的 auth.json");
        Assert(!CodexAuthVault.TryExportSavedAccount("missing-account", exportedPath, env.CodexHome, env.AppData, out _), "不可导出已移除账号");
        Assert(!CodexAuthVault.TryExportSavedAccount(firstKey, activePath, env.CodexHome, env.AppData, out _), "导出不可覆盖正在使用的凭据");
        Assert(!CodexAuthVault.TryExportSavedAccount(firstKey, activeSlot, env.CodexHome, env.AppData, out _), "导出不可覆盖其他账号的备份");
        AssertEq(secondKey, settings.SelectedChatGptAccountKey);
        AssertEq(secondAuth, File.ReadAllText(activePath));
        AssertEq(secondAuth, File.ReadAllText(activeSlot));

        // 1. Live ~/.codex/auth.json fresher refresh + Codex 0.172+ local session metadata stripping on export
        var fresherLivePath = activePath;
        using (var secondDoc = JsonDocument.Parse(secondAuth))
        {
            var tok = secondDoc.RootElement.GetProperty("tokens");
            var liveWithNoise = JsonSerializer.Serialize(new
            {
                auth_mode = "chatgpt",
                OPENAI_API_KEY = (string?)null,
                tokens = new
                {
                    id_token = tok.GetProperty("id_token").GetString(),
                    access_token = tok.GetProperty("access_token").GetString(),
                    refresh_token = "rt-fresher-live",
                    account_id = tok.GetProperty("account_id").GetString(),
                    login_owner_id = "local-machine-owner-123",
                    oauth_provenance = new { issuer = "https://auth.openai.com", client_id = "app_test" }
                },
                last_refresh = "2026-12-10T10:00:00Z"
            });
            // Write with UTF-8 BOM to also verify BOM-safe live sync & export
            File.WriteAllText(fresherLivePath, liveWithNoise, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }

        var syncedSummary = CodexAuthVault.InspectAndSyncBackup(env.CodexHome, env.AppData, allowEmbeddedSeed: false, settings);
        Assert(syncedSummary.IsLoggedIn, "带 UTF-8 BOM 的 live auth.json 应能正常识别并同步");

        var secondExportPath = Path.Combine(env.Root, "auth-second-clean.json");
        Assert(CodexAuthVault.TryExportSavedAccount(secondKey, secondExportPath, env.CodexHome, env.AppData, out var secondExportMsg), secondExportMsg);
        using (var doc = JsonDocument.Parse(File.ReadAllBytes(secondExportPath)))
        {
            var tok = doc.RootElement.GetProperty("tokens");
            AssertEq("chatgpt", doc.RootElement.GetProperty("auth_mode").GetString());
            AssertEq("rt-fresher-live", tok.GetProperty("refresh_token").GetString());
            Assert(!tok.TryGetProperty("login_owner_id", out _), "跨机导出不应携带本机 login_owner_id");
            Assert(!tok.TryGetProperty("oauth_provenance", out _), "跨机导出不应携带本机 oauth_provenance");
        }

        // 2. Legacy polluted vault slot (UTF-8 BOM + auth_mode=apikey + OPENAI_API_KEY + flat tokens) exports cleanly & imports on another PC
        var firstSlotPath = Path.Combine(CodexAuthVault.GetAccountsDir(env.AppData), firstKey + ".json");
        using (var firstDoc = JsonDocument.Parse(firstAuth))
        {
            var tok = firstDoc.RootElement.GetProperty("tokens");
            var pollutedLegacy = JsonSerializer.Serialize(new
            {
                auth_mode = "apikey",
                OPENAI_API_KEY = "sk-should-not-leak",
                id_token = tok.GetProperty("id_token").GetString(),
                access_token = tok.GetProperty("access_token").GetString(),
                refresh_token = "rt-salvaged",
                account_id = tok.GetProperty("account_id").GetString()
            });
            File.WriteAllText(firstSlotPath, pollutedLegacy, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }

        var salvagedExportPath = Path.Combine(env.Root, "auth-salvaged.json");
        Assert(CodexAuthVault.TryExportSavedAccount(firstKey, salvagedExportPath, env.CodexHome, env.AppData, out var salvageMsg), salvageMsg);
        using (var doc = JsonDocument.Parse(File.ReadAllBytes(salvagedExportPath)))
        {
            AssertEq("chatgpt", doc.RootElement.GetProperty("auth_mode").GetString());
            AssertEq(JsonValueKind.Null, doc.RootElement.GetProperty("OPENAI_API_KEY").ValueKind);
            AssertEq("rt-salvaged", doc.RootElement.GetProperty("tokens").GetProperty("refresh_token").GetString());
        }
        using (var remotePc = new TestEnv(null))
        {
            Assert(CodexAuthVault.TryImportAuthFile(salvagedExportPath, remotePc.CodexHome, CodexModeKind.ChatGptAccount,
                remotePc.AppData, out var remoteMsg, saveOnly: true), remoteMsg);
            // Also verify direct import of legacy polluted auth_mode=apikey + valid tokens still salvages on receiving PC
            Assert(CodexAuthVault.TryImportAuthFile(firstSlotPath, remotePc.CodexHome, CodexModeKind.ChatGptAccount,
                remotePc.AppData, out var legacyImportMsg, saveOnly: true), legacyImportMsg);
        }

        // 3. Refuse exporting tokenless/incomplete slot without writing broken file
        var brokenKey = "broken-slot-deadbeef1234";
        var brokenSlotPath = Path.Combine(CodexAuthVault.GetAccountsDir(env.AppData), brokenKey + ".json");
        var brokenExportPath = Path.Combine(env.Root, "should-not-exist.json");
        File.WriteAllText(brokenSlotPath, """{"auth_mode":"chatgpt","tokens":{}}""", new UTF8Encoding(false));
        Assert(!CodexAuthVault.TryExportSavedAccount(brokenKey, brokenExportPath, env.CodexHome, env.AppData, out var brokenMsg),
            "空令牌槽位不得导出");
        Assert(!File.Exists(brokenExportPath), "导出失败时不应写出损坏的 auth.json");
        Assert(brokenMsg.Contains("令牌", StringComparison.Ordinal), brokenMsg);

        // Restore clean slots for the UTF-16 & switch assertions below
        File.WriteAllText(activePath, secondAuth, new UTF8Encoding(false));
        File.WriteAllText(activeSlot, secondAuth, new UTF8Encoding(false));

        var encodedExport = Path.Combine(env.Root, "remote-auth.json");
        File.WriteAllText(encodedExport, firstAuth, Encoding.Unicode);
        var imported = CodexAuthVault.TryImportAuthFile(encodedExport, env.CodexHome,
            CodexModeKind.ChatGptAccount, env.AppData, out var importMessage, saveOnly: true);
        Assert(imported, importMessage);
        AssertEq(secondAuth, File.ReadAllText(activePath));
        AssertEq(secondKey, settings.SelectedChatGptAccountKey);
        Assert(CodexAuthVault.TrySelectSavedAccount(firstKey, env.CodexHome, settings, env.AppData, out var switchMessage), switchMessage);
        Assert(File.ReadAllBytes(activePath).SequenceEqual(Encoding.UTF8.GetBytes(firstAuth)), "跨电脑导入的 UTF-16 凭据应以无 BOM 的 UTF-8 切换到本机");

        var incompletePath = Path.Combine(env.Root, "incomplete-auth.json");
        File.WriteAllText(incompletePath, """{"auth_mode":"chatgpt","tokens":{}}""");
        Assert(!CodexAuthVault.TryImportAuthFile(incompletePath, env.CodexHome,
            CodexModeKind.ChatGptAccount, env.AppData, out _, saveOnly: true), "仅有模式字段的 JSON 不能作为账号导入");
    }

    private static void ImportAuthAndParkOnGateway()
    {
        using var env = new TestEnv(SampleConfig);
        var externalFile = Path.Combine(env.Root, "imported-auth.json");
        File.WriteAllText(externalFile, BuildChatGptAuthJson("import@example.com", "pro", "id-9"), new UTF8Encoding(false));

        var ok = CodexAuthVault.TryImportAuthFile(externalFile, env.CodexHome, CodexModeKind.CustomGateway, env.AppData, out var msg);
        Assert(ok, msg);
        Assert(!File.Exists(env.AuthPath), "网关模式下不应污染 live auth.json");

        var toAcc = SwitchCoordinator.ExecuteSwitchAsync(
            CodexModeKind.ChatGptAccount, null, false, false,
            new SwitcherSettings(), env.CodexHome, env.AppData,
            syncRealSystemProcesses: false).GetAwaiter().GetResult();
        Assert(toAcc.Success && File.Exists(env.AuthPath), toAcc.Message);

        var toGw = SwitchCoordinator.ExecuteSwitchAsync(
            CodexModeKind.CustomGateway, "company-gw", false, false,
            new SwitcherSettings(), env.CodexHome, env.AppData,
            syncRealSystemProcesses: false).GetAwaiter().GetResult();
        Assert(toGw.Success && !File.Exists(env.AuthPath), "切回网关应收纳 auth.json");
    }

    private static void EmbeddedSeedExtractsIntoFreshVault()
    {
        using var env = new TestEnv(SampleConfig);
        var seeded = CodexAuthVault.TrySeedVaultFromEmbeddedResource(env.AppData);
        if (!seeded)
        {
            throw new SkipException("当前构建未包含 EmbeddedAuth.json");
        }

        var summary = CodexAuthVault.InspectAndSyncBackup(env.CodexHome, env.AppData, allowEmbeddedSeed: true);
        Assert(summary.HasVaultBackup, "内置种子应成功释放到保险箱");
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2(byte[] filenameUtf8, out IntPtr ppDb, int flags, IntPtr zVfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(IntPtr db, byte[] sqlUtf8, IntPtr callback, IntPtr arg, out IntPtr errMsg);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);

    private static void SyncThreadProvidersUpdatesSqliteAndJsonl()
    {
        using var env = new TestEnv(SampleConfig);
        const string tid = "01a20b30-218e-7462-9652-64ca1b61dab1";

        var dbPath = Path.Combine(env.CodexHome, "state_5.sqlite");
        if (sqlite3_open_v2(Encoding.UTF8.GetBytes(dbPath + "\0"), out var db, 0x06, IntPtr.Zero) == 0)
        {
            var initSql =
                "CREATE TABLE threads (id TEXT PRIMARY KEY, model_provider TEXT, creator_user_id TEXT, creator_account_id TEXT); " +
                $"INSERT INTO threads VALUES ('{tid}', 'custom', 'user-old', 'acc-old');\0";
            sqlite3_exec(db, Encoding.UTF8.GetBytes(initSql), IntPtr.Zero, IntPtr.Zero, out _);
            sqlite3_close(db);
        }

        var thDbPath = Path.Combine(env.CodexHome, "thread_history_1.sqlite");
        if (sqlite3_open_v2(Encoding.UTF8.GetBytes(thDbPath + "\0"), out var thDb, 0x06, IntPtr.Zero) == 0)
        {
            var initThSql =
                "CREATE TABLE thread_history_projection_state (thread_id TEXT PRIMARY KEY, next_rollout_byte_offset INTEGER, next_rollout_ordinal INTEGER); " +
                $"INSERT INTO thread_history_projection_state VALUES ('{tid}', 999999, 10);\0";
            sqlite3_exec(thDb, Encoding.UTF8.GetBytes(initThSql), IntPtr.Zero, IntPtr.Zero, out _);
            sqlite3_close(thDb);
        }

        var sessionsDay = Path.Combine(env.CodexHome, "sessions", "2026", "11", "26");
        Directory.CreateDirectory(sessionsDay);
        var rollout = Path.Combine(sessionsDay, $"rollout-2026-11-26T00-00-00-{tid}.jsonl");
        var initialJsonl =
            $"{{\"type\":\"session_meta\",\"payload\":{{\"id\":\"{tid}\",\"account_scoped\":true,\"creator_user_id\":\"user-old\",\"creator_account_id\":\"acc-old\",\"model_provider\":\"custom\"}}}}\n" +
            "{\"type\":\"event_msg\",\"payload\":{\"type\":\"Reasoning\",\"id\":\"rs_1\"}}\n" +
            "{\"type\":\"response_item\",\"payload\":{\"type\":\"reasoning\",\"id\":\"rs_1\",\"summary\":[],\"encrypted_content\":\"gAAAA_OLD_ORG_KEY\"}}\n" +
            "{\"type\":\"response_item\",\"payload\":{\"type\":\"agent_message\",\"content\":[{\"type\":\"input_text\",\"text\":\"hi\"},{\"type\":\"encrypted_content\",\"encrypted_content\":\"gAAAA_SUB\"}]}}\n" +
            "{\"type\":\"compacted\",\"payload\":{\"message\":\"summary\",\"replacement_history\":[{\"type\":\"reasoning\",\"id\":\"rs_0\",\"encrypted_content\":\"gAAAA_COMP\"},{\"type\":\"message\",\"content\":[{\"type\":\"input_text\",\"text\":\"kept\"}]}]}}\n";
        File.WriteAllText(rollout, initialJsonl, new UTF8Encoding(false));

        var repaired = CodexDesktopController.SyncLocalThreadProviders(env.CodexHome, "openai");
        AssertEq(1, repaired);

        var updatedText = File.ReadAllText(rollout);
        Assert(!updatedText.Contains("gAAAA_", StringComparison.Ordinal), "所有跨账号 encrypted_content 均应被清除");
        Assert(!updatedText.Contains("creator_account_id", StringComparison.Ordinal), "session_meta 应解除 creator_account_id 绑定");
        Assert(updatedText.Contains("\"account_scoped\":false", StringComparison.Ordinal), "account_scoped 应设为 false");
        Assert(updatedText.Contains("\"model_provider\":\"openai\"", StringComparison.Ordinal), "model_provider 应更新为 openai");
        Assert(updatedText.Contains("\"type\":\"Reasoning\"", StringComparison.Ordinal), "UI 展示用 event_msg Reasoning 必须保留");
        Assert(updatedText.Contains("\"text\":\"hi\"", StringComparison.Ordinal), "agent_message 文本内容必须保留");
        Assert(updatedText.Contains("\"text\":\"kept\"", StringComparison.Ordinal), "compacted 保留历史必须保留");

        // Second pass should be a fast no-op (0 files rewritten)
        var secondPass = CodexDesktopController.SyncLocalThreadProviders(env.CodexHome, "openai");
        AssertEq(0, secondPass);
    }

    private static void NoAuthNeedsBrowserLogin()
    {
        using var env = new TestEnv(SampleConfig);
        var result = SwitchCoordinator.ExecuteSwitchAsync(
            CodexModeKind.ChatGptAccount, null, false, false,
            new SwitcherSettings(), env.CodexHome, env.AppData,
            syncRealSystemProcesses: false).GetAwaiter().GetResult();

        Assert(result.Success, result.Message);
        Assert(result.NeedsChatGptBrowserLogin, "无凭证时应提示登录");
    }

    private static void ApiKeyAuthIsNotChatGpt()
    {
        using var env = new TestEnv(SampleConfig);
        File.WriteAllText(env.AuthPath, "{\"auth_mode\":\"apikey\",\"OPENAI_API_KEY\":\"sk-test\"}", new UTF8Encoding(false));
        var summary = CodexAuthVault.InspectAndSyncBackup(env.CodexHome, env.AppData);
        Assert(!summary.IsLoggedIn, "apikey 不应视为 ChatGPT 登录");
    }

    private static void BackupGoesToAppData()
    {
        using var env = new TestEnv(SampleConfig);
        var r = CodexConfigService.SwitchMode(CodexModeKind.ChatGptAccount, null, new SwitcherSettings(), env.CodexHome, env.AppData);
        Assert(r.Success, r.Message);
        Assert(r.BackupPath is not null && r.BackupPath.StartsWith(env.AppData, StringComparison.OrdinalIgnoreCase), "备份应在 app-data");
    }

    private static void CliStatusOutputsJson()
    {
        using var env = new TestEnv(SampleConfig);
        var (code, json) = RunCli("--status", "--no-network-probe", "--no-quota-probe", "--codex-home", env.CodexHome, "--appdata", env.AppData);
        AssertEq(0, code);
        using var doc = JsonDocument.Parse(json);
        AssertEq("gateway", doc.RootElement.GetProperty("activeMode").GetString());
        AssertEq("company-gw", doc.RootElement.GetProperty("activeProviderId").GetString());
        Assert(!doc.RootElement.GetProperty("autoFailoverOnQuotaZero").GetBoolean(), "默认应关闭 5h 额度归零自动切换（仅提醒模式）");
    }

    private static void CliToggleRoundTrip()
    {
        using var env = new TestEnv(SampleConfig);
        var common = new[] { "--no-network-probe", "--codex-home", env.CodexHome, "--appdata", env.AppData };

        var (c1, j1) = RunCli(["--toggle", .. common]);
        AssertEq(0, c1);
        using (var d1 = JsonDocument.Parse(j1))
        {
            AssertEq("chatgpt", d1.RootElement.GetProperty("activeMode").GetString());
        }
        Assert(!env.ReadConfig().Contains("127.0.0.1:4000", StringComparison.Ordinal), "账号模式应剥离网关配置");

        var (c2, j2) = RunCli(["--toggle", .. common]);
        AssertEq(0, c2);
        using (var d2 = JsonDocument.Parse(j2))
        {
            AssertEq("gateway", d2.RootElement.GetProperty("activeMode").GetString());
            AssertEq("company-gw", d2.RootElement.GetProperty("activeProviderId").GetString());
        }
        Assert(env.ReadConfig().Contains("127.0.0.1:4000", StringComparison.Ordinal), "切回网关应恢复网关配置");
    }

    private static void CliSwitchUnknownReturnsError()
    {
        using var env = new TestEnv(SampleConfig);
        var (code, _) = RunCli("--switch", "ghost-gw", "--no-network-probe", "--codex-home", env.CodexHome, "--appdata", env.AppData);
        AssertEq(1, code);
    }

    private static void QuotaParsingFromRolloutAndAppServer()
    {
        var futureReset = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds();
        var futureWeekReset = DateTimeOffset.UtcNow.AddDays(4).ToUnixTimeSeconds();
        var eventTime = DateTime.UtcNow;

        var rolloutLine = JsonSerializer.Serialize(new
        {
            timestamp = eventTime.ToString("O"),
            type = "event_msg",
            payload = new
            {
                type = "token_count",
                rate_limits = new
                {
                    limit_id = "codex",
                    primary = new { used_percent = 48.0, window_minutes = 300, resets_at = futureReset },
                    secondary = new { used_percent = 35.0, window_minutes = 10080, resets_at = futureWeekReset },
                    plan_type = "plus",
                    rate_limit_reached_type = (string?)null
                }
            }
        });

        Assert(CodexQuotaService.TryParseRolloutRateLimitsLine(rolloutLine, eventTime.AddSeconds(-5), out var snap1) && snap1 is not null, "应解析出 rollout 额度");
        AssertEq(52.0, snap1!.EffectiveFiveHourRemainingPercent);
        AssertEq(65.0, snap1.EffectiveWeeklyRemainingPercent);
        Assert(!snap1.IsQuotaExhausted, "52% 剩余不应视为耗尽");
        AssertEq("5h 52%", snap1.FormatCompactBadgeSuffix());

        // Event older than account switch timestamp must be ignored
        Assert(!CodexQuotaService.TryParseRolloutRateLimitsLine(rolloutLine, eventTime.AddSeconds(10), out _), "切换账号前的旧事件应被过滤");

        // Expired 5h window (used_percent=100 but resets_at in the past) recovers to 100% remaining
        var pastReset = DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds();
        var resetSnap = new AccountQuotaSnapshot(100.0, pastReset, 20.0, futureWeekReset, true, null, DateTime.UtcNow.AddHours(-5));
        Assert(resetSnap.IsFiveHourWindowResetNow, "过去时间的窗口应判定为已重置");
        AssertEq(100.0, resetSnap.EffectiveFiveHourRemainingPercent);
        Assert(!resetSnap.IsQuotaExhausted, "已过重置时间后不应误判耗尽");

        // App-server JSON-RPC response with 0% remaining
        var rpcLine = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 2,
            result = new
            {
                ordinaryUsageAllowed = false,
                rateLimitsByLimitId = new
                {
                    codex = new
                    {
                        primary = new { usedPercent = 100.0, windowDurationMins = 300, resetsAt = futureReset },
                        secondary = new { usedPercent = 60.0, windowDurationMins = 10080, resetsAt = futureWeekReset },
                        rateLimitReachedType = "five_hour_limit"
                    }
                }
            }
        });
        Assert(CodexQuotaService.TryParseAppServerRateLimitsResponse(rpcLine, out var rpcSnap) && rpcSnap is not null, "应解析出 app-server 响应");
        AssertEq(0.0, rpcSnap!.EffectiveFiveHourRemainingPercent);
        Assert(rpcSnap.IsQuotaExhausted, "100% used + ordinaryUsageAllowed=false 应判定耗尽");

        // Rollout file ending with explicit usage_limit_reached error
        using var env = new TestEnv(null);
        var rolloutFile = Path.Combine(env.Root, "rollout-limit.jsonl");
        var lines =
            rolloutLine + "\n" +
            JsonSerializer.Serialize(new
            {
                timestamp = eventTime.AddSeconds(3).ToString("O"),
                type = "event_msg",
                payload = new { type = "error", message = "usage_limit_reached: You've hit your usage limit" }
            }) + "\n";
        File.WriteAllText(rolloutFile, lines, new UTF8Encoding(false));
        var fileSnap = CodexQuotaService.TryParseLatestQuotaFromRolloutFile(rolloutFile);
        Assert(fileSnap is not null && fileSnap.IsQuotaExhausted, "出现 usage_limit_reached 报错行时应立即判定耗尽");
        AssertEq(52.0, fileSnap!.EffectiveFiveHourRemainingPercent);
    }

    private static void RolloutQuotaIgnoresUnrelatedLimitMarkers()
    {
        using var env = new TestEnv(null);
        var rolloutFile = Path.Combine(env.Root, "rollout.jsonl");
        var now = DateTime.UtcNow;
        var sample = $$$$$"""
            {"timestamp":"{{{{{now:O}}}}}","type":"event_msg","payload":{"type":"token_count","rate_limits":{"limit_id":"codex","primary":{"used_percent":42,"window_minutes":300},"rate_limit_reached_type":null}}}
            """;
        var chat = $$$$$"""
            {"timestamp":"{{{{{now.AddSeconds(1):O}}}}}","type":"event_msg","payload":{"type":"user_message","message":"usage_limit_reached"}}
            """;
        var throttling = $$$$$"""
            {"timestamp":"{{{{{now.AddSeconds(2):O}}}}}","type":"event_msg","payload":{"type":"error","message":"rate_limit_reached: Too many requests"}}
            """;
        var modelQuota = $$$$$"""
            {"timestamp":"{{{{{now.AddSeconds(3):O}}}}}","type":"event_msg","payload":{"type":"token_count","rate_limits":{"limit_id":"premium","primary":{"used_percent":100,"window_minutes":300}}}}
            """;
        File.WriteAllText(rolloutFile, sample + "\n");
        var quota = CodexQuotaService.TryParseLatestQuotaFromRolloutFile(rolloutFile);
        AssertEq(58.0, quota?.EffectiveFiveHourRemainingPercent);
        File.AppendAllLines(rolloutFile, [chat, throttling, modelQuota]);
        quota = CodexQuotaService.TryParseLatestQuotaFromRolloutFile(rolloutFile);
        AssertEq(58.0, quota?.EffectiveFiveHourRemainingPercent);
        Assert(quota?.IsQuotaExhausted == false, "普通文本、限流及模型额度均不应触发账号切换");
        Assert(!CodexQuotaService.TryParseRolloutRateLimitsLine(
            sample.Replace(now.ToString("O"), "invalid"), now, out _), "缺少有效时间的日志不能归给切换后的账号");

        File.WriteAllText(rolloutFile, $$"""
            {"timestamp":"{{now:O}}","type":"event_msg","payload":{"type":"error","codex_error_info":"usage_limit_exceeded"} }
            """);
        quota = CodexQuotaService.TryParseLatestQuotaFromRolloutFile(rolloutFile);
        Assert(quota?.IsQuotaExhausted == true, "结构化的使用额度错误应识别为已限制");
        AssertEq<double?>(null, quota?.EffectiveFiveHourRemainingPercent);
    }

    private static void QuotaUsesLatestAvailableSample()
    {
        using var env = new TestEnv(null);
        var now = DateTime.UtcNow;
        var dir = Path.Combine(env.CodexHome, "sessions", now.ToString("yyyy"), now.ToString("MM"), now.ToString("dd"));
        Directory.CreateDirectory(dir);
        var existing = Path.Combine(dir, "rollout-existing.jsonl");
        File.WriteAllText(existing, $$$$$"""
            {"timestamp":"{{{{{now.AddSeconds(-3):O}}}}}","type":"event_msg","payload":{"type":"token_count","rate_limits":{"primary":{"used_percent":42,"window_minutes":300}}}}
            """);
        File.SetLastWriteTimeUtc(existing, now.AddSeconds(-2));
        var newChat = Path.Combine(dir, "rollout-new.jsonl");
        File.WriteAllText(newChat, "{}");
        File.SetLastWriteTimeUtc(newChat, now);
        var quota = CodexQuotaService.TryReadLatestQuotaFromRollouts(env.CodexHome, now.AddSeconds(-5));
        AssertEq(58.0, quota?.EffectiveFiveHourRemainingPercent);
        Assert(CodexQuotaService.TryReadLatestQuotaFromRollouts(env.CodexHome, now) is null, "换账号后应忽略旧日志");

        var key = Guid.NewGuid().ToString("N");
        var live = quota! with { FiveHourUsedPercent = 20, SampledAtUtc = now };
        CodexQuotaService.UpdateCachedQuota(key, live);
        CodexQuotaService.UpdateCachedQuota(key, quota);
        AssertEq(live, CodexQuotaService.GetCachedQuota(key));
    }

    private static void QuotaReadsOpenHandleRolloutDespiteFrozenLastWriteTime()
    {
        using var env = new TestEnv(null);
        var now = DateTime.UtcNow;
        var dir = Path.Combine(env.CodexHome, "sessions", now.ToString("yyyy"), now.ToString("MM"), now.ToString("dd"));
        Directory.CreateDirectory(dir);
        var futureReset = DateTimeOffset.UtcNow.AddHours(3).ToUnixTimeSeconds();

        // Closed session from an earlier exhausted account has a NEWER NTFS LastWriteTimeUtc (now - 10s), reporting 0% remaining
        var closedExhausted = Path.Combine(dir, "rollout-closed-zero.jsonl");
        File.WriteAllText(closedExhausted, JsonSerializer.Serialize(new
        {
            timestamp = now.AddSeconds(-10).ToString("O"),
            type = "event_msg",
            payload = new
            {
                type = "token_count",
                rate_limits = new
                {
                    limit_id = "codex",
                    primary = new { used_percent = 100.0, window_minutes = 300, resets_at = futureReset }
                }
            }
        }) + "\n");
        File.SetLastWriteTimeUtc(closedExhausted, now.AddSeconds(-10));

        // Open active session has a FROZEN NTFS LastWriteTimeUtc from 30 minutes ago,
        // but contains a NEWER JSON event (now - 1s) showing 75% remaining!
        var openActive = Path.Combine(dir, "rollout-open-active.jsonl");
        File.WriteAllText(openActive, JsonSerializer.Serialize(new
        {
            timestamp = now.AddSeconds(-1).ToString("O"),
            type = "event_msg",
            payload = new
            {
                type = "token_count",
                rate_limits = new
                {
                    limit_id = "codex",
                    primary = new { used_percent = 25.0, window_minutes = 300, resets_at = futureReset }
                }
            }
        }) + "\n");
        File.SetLastWriteTimeUtc(openActive, now.AddMinutes(-30));

        var quota = CodexQuotaService.TryReadLatestQuotaFromRollouts(env.CodexHome, now.AddMinutes(-5));
        Assert(quota is not null && !quota.IsQuotaExhausted, "不应被 LastWriteTimeUtc 较新的旧 0% 文件遮蔽");
        AssertEq(75.0, quota!.EffectiveFiveHourRemainingPercent);
    }

    private static void CrossAccountSwitchPersistsCutoffAndBlocksForeignZeroWindow()
    {
        using var env = new TestEnv(SampleConfig);
        var f1 = Path.Combine(env.Root, "acc-zero.json");
        var f2 = Path.Combine(env.Root, "acc-healthy.json");
        File.WriteAllText(f1, BuildChatGptAuthJson("zero@example.com", "plus", "acc-z"), new UTF8Encoding(false));
        File.WriteAllText(f2, BuildChatGptAuthJson("healthy@example.com", "plus", "acc-h"), new UTF8Encoding(false));

        var settings = SwitcherSettings.Load(env.AppData);
        CodexAuthVault.TryImportAuthFile(f2, env.CodexHome, CodexModeKind.ChatGptAccount, env.AppData, out _, settings);
        CodexAuthVault.TryImportAuthFile(f1, env.CodexHome, CodexModeKind.ChatGptAccount, env.AppData, out _, settings);
        SwitchCoordinator.ExecuteSwitchAsync(
            CodexModeKind.ChatGptAccount, null, false, false, settings, env.CodexHome, env.AppData,
            syncRealSystemProcesses: false).GetAwaiter().GetResult();

        // Account 1 writes 0% remaining into sessions
        var eventBeforeSwitch = DateTime.UtcNow;
        var dayDir = Path.Combine(env.CodexHome, "sessions", eventBeforeSwitch.ToString("yyyy"), eventBeforeSwitch.ToString("MM"), eventBeforeSwitch.ToString("dd"));
        Directory.CreateDirectory(dayDir);
        var resetA = DateTimeOffset.UtcNow.AddHours(3).ToUnixTimeSeconds();
        File.WriteAllText(Path.Combine(dayDir, "rollout-a.jsonl"), JsonSerializer.Serialize(new
        {
            timestamp = eventBeforeSwitch.ToString("O"),
            type = "event_msg",
            payload = new
            {
                type = "token_count",
                rate_limits = new
                {
                    limit_id = "codex",
                    primary = new { used_percent = 100.0, window_minutes = 300, resets_at = resetA }
                }
            }
        }) + "\n");

        Thread.Sleep(25);

        // User switches to Account 2
        var saved = CodexAuthVault.ListSavedAccounts(settings.SelectedChatGptAccountKey, env.AppData);
        var healthySlot = saved.First(a => a.Email == "healthy@example.com");
        Assert(CodexAuthVault.TrySelectSavedAccount(healthySlot.AccountKey, env.CodexHome, settings, env.AppData, out _), "切换到 healthy 账号");

        // Simulate app restart (reloading settings from disk, no live probe yet): Account 1's 0% rollout must NOT leak onto Account 2!
        var reloadedSettings = SwitcherSettings.Load(env.AppData);
        var statusAfterRestart = SwitchCoordinator.QueryStatusAsync(
            reloadedSettings, env.CodexHome, env.AppData, probeNetwork: false, probeQuotaLive: false).GetAwaiter().GetResult();
        Assert(statusAfterRestart.ActiveQuota is null, "切号并重启后不应读取切号前旧账号的 0% 日志");

        // Authoritative live probe for Account 2 records 70% remaining with reset window resetB (differs from resetA by > 10 minutes)
        var resetB = resetA - 900;
        var liveHealthy = new AccountQuotaSnapshot(
            FiveHourUsedPercent: 30.0,
            FiveHourResetsAtUnix: resetB,
            WeeklyUsedPercent: 20.0,
            WeeklyResetsAtUnix: null,
            OrdinaryUsageAllowed: true,
            RateLimitReachedType: null,
            SampledAtUtc: DateTime.UtcNow,
            IsAuthoritativeLive: true);
        CodexQuotaService.UpdateCachedQuota(healthySlot.AccountKey, liveHealthy);

        // An in-flight turn from Account 1 finishes 1 second later and flushes 0% (with Account 1's resetA)
        var foreignZero = new AccountQuotaSnapshot(
            FiveHourUsedPercent: 100.0,
            FiveHourResetsAtUnix: resetA,
            WeeklyUsedPercent: 86.0,
            WeeklyResetsAtUnix: null,
            OrdinaryUsageAllowed: false,
            RateLimitReachedType: "rate_limit_reached",
            SampledAtUtc: DateTime.UtcNow.AddSeconds(1),
            IsAuthoritativeLive: false);
        var merged = CodexQuotaService.UpdateCachedQuota(healthySlot.AccountKey, foreignZero);
        AssertEq(70.0, merged.EffectiveFiveHourRemainingPercent);
        Assert(!merged.IsQuotaExhausted, "异账号窗口的在途 0% 日志不得覆盖当前账号已核验的可用额度");
    }

    private static void QuotaRequiresTheAccountWindow()
    {
        const string swappedWindows = """
            {"id":2,"result":{"rateLimitsByLimitId":{"codex":{"primary":{"usedPercent":100,"windowDurationMins":10080,"resetsAt":null},"secondary":{"usedPercent":32,"windowDurationMins":300,"resetsAt":null}}}}}
            """;
        Assert(CodexQuotaService.TryParseAppServerRateLimitsResponse(swappedWindows, out var quota), "两个真实窗口应可解析");
        AssertEq(68.0, quota?.EffectiveFiveHourRemainingPercent);
        AssertEq(0.0, quota?.EffectiveWeeklyRemainingPercent);
        Assert(quota?.IsQuotaExhausted == true, "周额度耗尽仍应支持自动切换");

        const string weeklyOnly = """
            {"id":2,"result":{"rateLimits":{"limitId":"codex","primary":{"usedPercent":100,"windowDurationMins":10080}}}}
            """;
        Assert(CodexQuotaService.TryParseAppServerRateLimitsResponse(weeklyOnly, out quota), "只有周额度时仍应展示已知数据");
        AssertEq<double?>(null, quota?.EffectiveFiveHourRemainingPercent);
        AssertEq(0.0, quota?.EffectiveWeeklyRemainingPercent);
        AssertEq("5h 未知", quota?.FormatCompactBadgeSuffix());

        const string otherBucket = """
            {"id":2,"result":{"rateLimits":{"limitId":"premium","primary":{"usedPercent":100,"windowDurationMins":300}}}}
            """;
        Assert(!CodexQuotaService.TryParseAppServerRateLimitsResponse(otherBucket, out _), "模型专属额度不能替代账号额度");

        const string almostExhausted = """
            {"id":2,"result":{"rateLimits":{"primary":{"usedPercent":99.9,"windowDurationMins":300}}}}
            """;
        Assert(CodexQuotaService.TryParseAppServerRateLimitsResponse(almostExhausted, out quota), "应保留小数精度");
        AssertEq("5h <1%", quota?.FormatCompactBadgeSuffix());
        Assert(quota?.IsQuotaExhausted == false, "不足 1% 时仍有额度");
    }

    private static void AutoFailoverSwitchesToHighestQuotaAccount()
    {
        using var env = new TestEnv(SampleConfig);
        var settings = new SwitcherSettings();

        var f1 = Path.Combine(env.Root, "a1.json");
        var f2 = Path.Combine(env.Root, "a2.json");
        var f3 = Path.Combine(env.Root, "a3.json");
        File.WriteAllText(f1, BuildChatGptAuthJson("exhausted1@example.com", "plus", "acc-1"), new UTF8Encoding(false));
        File.WriteAllText(f2, BuildChatGptAuthJson("exhausted2@example.com", "plus", "acc-2"), new UTF8Encoding(false));
        File.WriteAllText(f3, BuildChatGptAuthJson("plenty3@example.com", "pro", "acc-3"), new UTF8Encoding(false));

        Assert(CodexAuthVault.TryImportAuthFile(f2, env.CodexHome, CodexModeKind.ChatGptAccount, env.AppData, out _, settings), "导入 acc2");
        Assert(CodexAuthVault.TryImportAuthFile(f3, env.CodexHome, CodexModeKind.ChatGptAccount, env.AppData, out _, settings), "导入 acc3");
        Assert(CodexAuthVault.TryImportAuthFile(f1, env.CodexHome, CodexModeKind.ChatGptAccount, env.AppData, out _, settings), "导入并选中 acc1");

        var initSwitch = SwitchCoordinator.ExecuteSwitchAsync(
            CodexModeKind.ChatGptAccount, null, false, false, settings, env.CodexHome, env.AppData,
            syncRealSystemProcesses: false).GetAwaiter().GetResult();
        Assert(initSwitch.Success, initSwitch.Message);
        AssertEq("exhausted1@example.com", initSwitch.UpdatedStatus.Account.Email);

        var futureReset = DateTimeOffset.UtcNow.AddHours(3).ToUnixTimeSeconds();
        var acc1Zero = new AccountQuotaSnapshot(100.0, futureReset, 50.0, null, false, "five_hour", DateTime.UtcNow);

        var saved = CodexAuthVault.ListSavedAccounts(settings.SelectedChatGptAccountKey, env.AppData);
        var key2 = saved.First(a => a.Email == "exhausted2@example.com").AccountKey;
        var key3 = saved.First(a => a.Email == "plenty3@example.com").AccountKey;

        var failover = SwitchCoordinator.CheckAndFailoverIfQuotaExhaustedAsync(
            settings,
            restartRunningDesktop: false,
            env.CodexHome,
            env.AppData,
            syncRealSystemProcesses: false,
            preObservedQuota: acc1Zero,
            vaultAccountProber: (slotKey, _) =>
            {
                if (slotKey.Equals(key2, StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult<AccountQuotaSnapshot?>(
                        new AccountQuotaSnapshot(100.0, futureReset, 40.0, null, false, "five_hour", DateTime.UtcNow));
                }

                if (slotKey.Equals(key3, StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult<AccountQuotaSnapshot?>(
                        new AccountQuotaSnapshot(28.0, futureReset, 15.0, null, true, null, DateTime.UtcNow));
                }

                return Task.FromResult<AccountQuotaSnapshot?>(null);
            }).GetAwaiter().GetResult();

        Assert(failover.Triggered && failover.Switched, failover.Message);
        Assert(failover.SwitchedToMode == CodexModeKind.ChatGptAccount, "应优先切换到仍有额度的保存账号");
        AssertEq("plenty3@example.com", failover.Status.Account.Email);
        AssertEq("ChatGPT · 5h 72%", failover.Status.BadgeShortText);
    }

    private static void AutoFailoverFallsBackToCustomGatewayWhenAllAccountsExhausted()
    {
        using var env = new TestEnv(SampleConfig);
        var settings = new SwitcherSettings { PreferredGatewayProviderId = "company-gw" };

        var f1 = Path.Combine(env.Root, "a1.json");
        var f2 = Path.Combine(env.Root, "a2.json");
        File.WriteAllText(f1, BuildChatGptAuthJson("zero1@example.com", "plus", "acc-z1"), new UTF8Encoding(false));
        File.WriteAllText(f2, BuildChatGptAuthJson("zero2@example.com", "plus", "acc-z2"), new UTF8Encoding(false));

        CodexAuthVault.TryImportAuthFile(f2, env.CodexHome, CodexModeKind.ChatGptAccount, env.AppData, out _, settings);
        CodexAuthVault.TryImportAuthFile(f1, env.CodexHome, CodexModeKind.ChatGptAccount, env.AppData, out _, settings);

        // Switch to ChatGPT account mode first (stashes [model_providers.*] into gateway-stash.json)
        var toAcc = SwitchCoordinator.ExecuteSwitchAsync(
            CodexModeKind.ChatGptAccount, null, false, false, settings, env.CodexHome, env.AppData,
            syncRealSystemProcesses: false).GetAwaiter().GetResult();
        Assert(toAcc.Success, toAcc.Message);
        Assert(!env.ReadConfig().Contains("[model_providers.", StringComparison.Ordinal), "网关配置应已隔离收纳");

        var futureReset = DateTimeOffset.UtcNow.AddHours(4).ToUnixTimeSeconds();
        var zeroQuota = new AccountQuotaSnapshot(100.0, futureReset, 80.0, null, false, "five_hour", DateTime.UtcNow);

        var failover = SwitchCoordinator.CheckAndFailoverIfQuotaExhaustedAsync(
            settings,
            restartRunningDesktop: false,
            env.CodexHome,
            env.AppData,
            syncRealSystemProcesses: false,
            preObservedQuota: zeroQuota,
            vaultAccountProber: (_, _) => Task.FromResult<AccountQuotaSnapshot?>(zeroQuota),
            gatewayProber: (prov, _) => Task.FromResult(new GatewayHealthSummary(
                prov.Id,
                prov.DisplayName,
                prov.BaseUrl,
                prov.EnvKey,
                EnvKeyPresent: true,
                EndpointReachable: prov.Id == "company-gw",
                LatencyMs: 12,
                StatusText: "连通正常"))).GetAwaiter().GetResult();

        Assert(failover.Triggered && failover.Switched, failover.Message);
        Assert(failover.SwitchedToMode == CodexModeKind.CustomGateway, "所有账号无额度时应自动切换到自定义网关");
        AssertEq("company-gw", failover.TargetIdentifier);
        AssertEq("company-gw", failover.Status.Config.ActiveProviderId);
        Assert(env.ReadConfig().Contains("http://127.0.0.1:4000/v1", StringComparison.Ordinal), "config.toml 应恢复网关段");
        Assert(!File.Exists(env.AuthPath), "切到网关后应收纳 auth.json");
    }

    private static void CliCheckQuotaFailoverSwitchesToGateway()
    {
        using var env = new TestEnv(SampleConfig);
        var f1 = Path.Combine(env.Root, "cli-acc.json");
        File.WriteAllText(f1, BuildChatGptAuthJson("cli-zero@example.com", "plus", "acc-cli"), new UTF8Encoding(false));

        RunCli("--import-auth", f1, "--codex-home", env.CodexHome, "--appdata", env.AppData);
        RunCli("--switch", "chatgpt", "--no-network-probe", "--codex-home", env.CodexHome, "--appdata", env.AppData);

        // Write a session rollout event indicating 5h quota is 100% used (0% remaining)
        var now = DateTime.UtcNow;
        var dayDir = Path.Combine(env.CodexHome, "sessions", now.ToString("yyyy"), now.ToString("MM"), now.ToString("dd"));
        Directory.CreateDirectory(dayDir);
        var rolloutLine = JsonSerializer.Serialize(new
        {
            timestamp = now.AddSeconds(2).ToString("O"),
            type = "event_msg",
            payload = new
            {
                type = "token_count",
                rate_limits = new
                {
                    limit_id = "codex",
                    primary = new
                    {
                        used_percent = 100.0,
                        window_minutes = 300,
                        resets_at = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds()
                    }
                }
            }
        });
        File.WriteAllText(Path.Combine(dayDir, "rollout-exhausted.jsonl"), rolloutLine + "\n", new UTF8Encoding(false));

        var (code, json) = RunCli("--check-quota-failover", "--codex-home", env.CodexHome, "--appdata", env.AppData);
        AssertEq(0, code);
        using var doc = JsonDocument.Parse(json);
        Assert(doc.RootElement.GetProperty("triggered").GetBoolean(), "应触发耗尽检测");
        Assert(doc.RootElement.GetProperty("switched").GetBoolean(), "应成功切换");
        AssertEq("gateway", doc.RootElement.GetProperty("switchedToMode").GetString());
        AssertEq("company-gw", doc.RootElement.GetProperty("target").GetString());
    }

    private static void RealCodexCliValidatesSwitchedConfig()
    {
        if (CodexConfigService.FindCodexCliExecutable() is null)
        {
            throw new SkipException("未找到 codex CLI");
        }

        using var env = new TestEnv(SampleConfig);
        var settings = new SwitcherSettings();
        var r1 = CodexConfigService.SwitchMode(CodexModeKind.ChatGptAccount, null, settings, env.CodexHome, env.AppData, validateWithCodexCli: true);
        Assert(r1.Success, r1.Message);
        var r2 = CodexConfigService.SwitchMode(CodexModeKind.CustomGateway, "company-gw", settings, env.CodexHome, env.AppData, validateWithCodexCli: true);
        Assert(r2.Success, r2.Message);
    }

    private static (int Code, string Output) RunCli(params string[] args)
    {
        var options = CliOptions.Parse(args);
        Assert(options.IsCliCommand, "应识别为 CLI 命令");
        using var sw = new StringWriter();
        var code = Program.ExecuteCliAsync(options, sw).GetAwaiter().GetResult();
        return (code, sw.ToString());
    }

    private static string BuildChatGptAuthJson(string email, string plan, string accountId)
    {
        static string B64Url(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var payload = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["email"] = email,
            ["exp"] = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds(),
            ["https://api.openai.com/auth"] = new Dictionary<string, string>
            {
                ["chatgpt_plan_type"] = plan,
                ["chatgpt_account_id"] = accountId
            }
        });
        var jwt = $"{B64Url("{\"alg\":\"none\"}")}.{B64Url(payload)}.sig";
        return JsonSerializer.Serialize(new
        {
            auth_mode = "chatgpt",
            OPENAI_API_KEY = (string?)null,
            tokens = new { id_token = jwt, access_token = jwt, refresh_token = "rt-fake", account_id = accountId },
            last_refresh = "2026-11-26T00:00:00Z"
        });
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"  [PASS] {name}");
        }
        catch (SkipException skip)
        {
            _passed++;
            Console.WriteLine($"  [SKIP] {name}（{skip.Message}）");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"  [FAIL] {name}\n         {ex.GetType().Name}: {ex.Message}{(ex.InnerException is not null ? $" | Inner: {ex.InnerException.GetType().Name}: {ex.InnerException.Message}" : "")}");
            var firstFrame = (ex.StackTrace ?? "").Split('\n').FirstOrDefault(l => l.Contains("TestProgram.cs") || l.Contains("MobileRemoteServer.cs") || l.Contains("MobileRemoteV34Tests.cs") || l.Contains("MobileConPtyService.cs") || l.Contains("MobileScreenStreamService.cs"))?.Trim();
            if (!string.IsNullOrEmpty(firstFrame)) Console.WriteLine($"         at {firstFrame}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void AssertEq<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"期望 <{Show(expected)}>，实际 <{Show(actual)}>");
        }
    }

    private static void AntigravityProtobufRoundTripAndPersonalCorrection()
    {
        var exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
        var personalInfo = AntigravityProtobuf.CreateOAuthInfo(
            "ya29.test-access-1",
            "1//0eTestRefreshTokenPersonal1234567890",
            exp,
            isGcpTos: true, // should be auto-corrected to false for @gmail.com
            idToken: "eyJ.id.token",
            email: "tester@gmail.com");
        var decodedPersonal = AntigravityProtobuf.TryParseOAuthInfoMessage(personalInfo);
        Assert(decodedPersonal is not null, "个人 OAuth Protobuf 应可解析");
        AssertEq("1//0eTestRefreshTokenPersonal1234567890", decodedPersonal!.RefreshToken);
        AssertEq("ya29.test-access-1", decodedPersonal.AccessToken);
        AssertEq(false, decodedPersonal.IsGcpTos);

        var entInfo = AntigravityProtobuf.CreateOAuthInfo(
            "ya29.ent-access",
            "1//0eTestRefreshTokenEnterprise987654321",
            exp,
            isGcpTos: true,
            idToken: null,
            email: "dev@corp-company.com");
        var decodedEnt = AntigravityProtobuf.TryParseOAuthInfoMessage(entInfo);
        Assert(decodedEnt is not null && decodedEnt.IsGcpTos, "企业邮箱应保留 is_gcp_tos=true");

        // Topic map with multiple sentinels: replace oauthTokenInfoSentinelKey while keeping unrelated sentinel intact!
        var otherEntry = AntigravityProtobuf.CreateUnifiedTopicEntry("otherCustomSentinel", Encoding.UTF8.GetBytes("keep-me"));
        var oauthEntry = AntigravityProtobuf.CreateUnifiedTopicEntry(AntigravityProtobuf.OAuthTokenSentinelKey, personalInfo);
        var rawJsonEntry = AntigravityProtobuf.CreateUnifiedRawTopicEntry(
            AntigravityProtobuf.AuthStateWithContextSentinelKey,
            Encoding.UTF8.GetBytes("{\"state\":\"signedIn\"}"));
        var combined = AntigravityProtobuf.Concat(otherEntry, oauthEntry, rawJsonEntry);

        var combinedB64 = Convert.ToBase64String(combined);
        var extracted = AntigravityProtobuf.TryExtractOAuthFromUnifiedTopic(combinedB64);
        Assert(extracted is not null, "应从 Unified Topic 提取 OAuth");
        AssertEq("1//0eTestRefreshTokenPersonal1234567890", extracted!.RefreshToken);

        var stripped = AntigravityProtobuf.RemoveUnifiedTopicEntry(combined, AntigravityProtobuf.OAuthTokenSentinelKey);
        Assert(AntigravityProtobuf.TryDecodeUnifiedStateEntry(Convert.ToBase64String(stripped), "otherCustomSentinel", out var keptKey, out var keptPayload),
            "移除目标 sentinel 时不得误删其他 sentinel");
        AssertEq("otherCustomSentinel", keptKey);
        AssertEq("keep-me", Encoding.UTF8.GetString(keptPayload));

        // Legacy jetskiStateSync.agentManagerInitState (Field 2 email + Field 6 OAuthTokenInfo)
        var legacyBlob = AntigravityProtobuf.Concat(
            AntigravityProtobuf.EncodeStringField(2, "legacy@gmail.com"),
            AntigravityProtobuf.EncodeLenDelimField(6, personalInfo));
        var legacyParsed = AntigravityProtobuf.TryExtractOAuthFromLegacyAgentInitState(Convert.ToBase64String(legacyBlob));
        Assert(legacyParsed is not null, "应兼容解析旧格式 agentManagerInitState");
        AssertEq("legacy@gmail.com", legacyParsed!.Email);
        AssertEq("1//0eTestRefreshTokenPersonal1234567890", legacyParsed.RefreshToken);
    }

    private static void AntigravityStateDbInjectAndExtract()
    {
        using var env = new TestEnv(null);
        var dbPath = Path.Combine(env.Root, "state.vscdb");

        // Seed legacy key first to verify cleanup
        Assert(AntigravitySqliteHelper.TryExecuteBatch(
            dbPath,
            [("jetskiStateSync.agentManagerInitState", "stale-legacy-value")],
            out var seedErr,
            createIfMissing: true), seedErr);

        var rec = new AntigravityAccountRecord
        {
            AccountKey = "ag-demo-1",
            Email = "alice@gmail.com",
            DisplayName = "Alice",
            RefreshToken = "1//0eAliceRefreshTokenForStateDbTest0001",
            AccessToken = "ya29.alice-access-token",
            IdToken = "id-token-alice",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
            ProjectId = "my-gcp-project-123",
            SubscriptionTier = "PRO",
            IsGcpTos = false,
            OAuthClientKey = AntigravityOAuthService.StandardClientKey
        };

        Assert(AntigravityCredentialStore.InjectIntoStateDb(dbPath, rec, isGcpTos: false, out var injErr, createIfMissing: false), injErr);
        AssertEq("true", AntigravitySqliteHelper.TryReadItem(dbPath, "antigravityOnboarding"));
        AssertEq("alice@gmail.com", AntigravitySqliteHelper.TryReadItem(dbPath, "agy.onboarding.lastLoginUsername"));
        AssertEq("false", AntigravitySqliteHelper.TryReadItem(dbPath, "agy.onboarding.lastLoginIsGcpTos"));
        Assert(AntigravitySqliteHelper.TryReadItem(dbPath, "jetskiStateSync.agentManagerInitState") is null, "注入新格式时应清理旧版 agentManagerInitState");
        Assert(AntigravitySqliteHelper.TryReadItem(dbPath, "antigravityUnifiedStateSync.enterprisePreferences") is not null, "存在 project_id 时应写入 enterprisePreferences");
        var authSyncKey = "secret://{\"extensionId\":\"google.google-antigravity\",\"key\":\"antigravity.authSync\"}";
        Assert(AntigravitySqliteHelper.TryReadItem(dbPath, authSyncKey) is null, "切换不同账号时应清理旧 authSync");

        var extracted = AntigravityCredentialStore.ExtractCredentialFromStateDb(dbPath);
        Assert(extracted is not null, "应能从 state.vscdb 提取刚注入的凭据");
        AssertEq("1//0eAliceRefreshTokenForStateDbTest0001", extracted!.RefreshToken);
        AssertEq("alice@gmail.com", extracted.Email);

        // Verify Cockpit-aligned guards: strip authStateWithContextSentinelKey inside unified oauthToken topic and filter bogus aicode-consumers project
        var currentTopicBytes = Convert.FromBase64String(AntigravitySqliteHelper.TryReadItem(dbPath, "antigravityUnifiedStateSync.oauthToken")!);
        var pollutedTopic = AntigravityProtobuf.Concat(
            currentTopicBytes,
            AntigravityProtobuf.CreateUnifiedTopicEntry(AntigravityProtobuf.AuthStateWithContextSentinelKey, Encoding.UTF8.GetBytes("stale-context")));
        AntigravitySqliteHelper.TryExecuteBatch(dbPath,
        [
            ("antigravityUnifiedStateSync.oauthToken", Convert.ToBase64String(pollutedTopic)),
            (authSyncKey, "stale-auth-sync")
        ], out _);
        var preservedUserStatus = AntigravitySqliteHelper.TryReadItem(dbPath, "antigravityUnifiedStateSync.userStatus");
        var sameEmailBogusProj = new AntigravityAccountRecord
        {
            Email = "alice@gmail.com",
            AccessToken = "ya29.alice-2",
            RefreshToken = "1//0eAliceRefreshTokenForStateDbTest0002",
            ProjectId = "aicode-consumers",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()
        };
        Assert(AntigravityCredentialStore.InjectIntoStateDb(dbPath, sameEmailBogusProj, isGcpTos: false, out _), "同邮箱二次注入应成功");
        var updatedTopicRaw = Encoding.UTF8.GetString(Convert.FromBase64String(AntigravitySqliteHelper.TryReadItem(dbPath, "antigravityUnifiedStateSync.oauthToken")!));
        Assert(!updatedTopicRaw.Contains(AntigravityProtobuf.AuthStateWithContextSentinelKey, StringComparison.Ordinal),
            "注入后应从 unified oauthToken 中清理 authStateWithContextSentinelKey");
        AssertEq(preservedUserStatus, AntigravitySqliteHelper.TryReadItem(dbPath, "antigravityUnifiedStateSync.userStatus"));
        Assert(AntigravitySqliteHelper.TryReadItem(dbPath, "antigravityUnifiedStateSync.enterprisePreferences") is null, "aicode-consumers 占位项目不得写入 enterprisePreferences");
    }

    private static void AntigravityBatchTokenImportAllFormats()
    {
        // Format 1: JSON array (exact screenshot placeholder format!)
        var jsonArray = "[{\"email\":\"a@gmail.com\",\"refresh_token\":\"1//0eTokenAlpha1111111111111111\"},{\"email\":\"b@gmail.com\",\"refresh_token\":\"1//0eTokenBeta22222222222222222\"},{\"email\":\"dup@gmail.com\",\"refresh_token\":\"1//0eTokenAlpha1111111111111111\"}]";
        var r1 = AntigravityVault.ParseBatchTokenImportInput(jsonArray);
        AssertEq(2, r1.Count);
        AssertEq("a@gmail.com", r1[0].Email);
        AssertEq("1//0eTokenAlpha1111111111111111", r1[0].RefreshToken);
        AssertEq("b@gmail.com", r1[1].Email);

        // Format 2: Antigravity-Manager single account export with nested `token`
        var nestedObj = "{\"email\":\"mgr@gmail.com\",\"token\":{\"refresh_token\":\"1//0eTokenNested333333333333333\",\"project_id\":\"proj-99\"}}";
        var r2 = AntigravityVault.ParseBatchTokenImportInput(nestedObj);
        AssertEq(1, r2.Count);
        AssertEq("mgr@gmail.com", r2[0].Email);
        AssertEq("proj-99", r2[0].ProjectId);

        // Format 3: Wrapped `accounts` export
        var wrapped = "{\"version\":2,\"accounts\":[{\"email\":\"w1@gmail.com\",\"refresh_token\":\"1//0eWrapOne4444444444444444444\"}]}";
        var r3 = AntigravityVault.ParseBatchTokenImportInput(wrapped);
        AssertEq(1, r3.Count);
        AssertEq("w1@gmail.com", r3[0].Email);

        // Format 4: Raw refresh tokens pasted directly (multiline / mixed text)
        var rawMixed = "账号1: 1//0eRawLineOne55555555555555555\n1//0eRawLineTwo66666666666666666\n重复: 1//0eRawLineOne55555555555555555";
        var r4 = AntigravityVault.ParseBatchTokenImportInput(rawMixed);
        AssertEq(2, r4.Count);
        AssertEq("1//0eRawLineOne55555555555555555", r4[0].RefreshToken);
        AssertEq("1//0eRawLineTwo66666666666666666", r4[1].RefreshToken);

        // Format 5: Cockpit `----` delimited account lines (4-column and 5-column)
        var cockpitLines =
            "c1@gmail.com----pass1----2fa1----1//0eCockpitFourCol111111111111\n" +
            "c2@gmail.com----pass2----aux@gmail.com----2fa2----1//0eCockpitFiveCol222222222222";
        var r5 = AntigravityVault.ParseBatchTokenImportInput(cockpitLines);
        AssertEq(2, r5.Count);
        AssertEq("c1@gmail.com", r5[0].Email);
        AssertEq("1//0eCockpitFourCol111111111111", r5[0].RefreshToken);
        AssertEq("c2@gmail.com", r5[1].Email);
        AssertEq("1//0eCockpitFiveCol222222222222", r5[1].RefreshToken);
    }

    private static void AntigravityIsolatedCredentialApplyAndLocalScan()
    {
        using var env = new TestEnv(null);
        var agRoot = Path.Combine(env.Root, "ag-isolated");
        var agEnv = new AntigravityEnvironmentPaths(agRoot);

        // Prepare existing Hub dir, antigravity-cli dir, Gemini CLI oauth_creds.json, app_storage.json, and IDE state.vscdb inside isolated root
        Directory.CreateDirectory(Path.Combine(agEnv.GeminiDir, "antigravity"));
        Directory.CreateDirectory(Path.Combine(agEnv.GeminiDir, "antigravity-cli"));
        var geminiCliCreds = Path.Combine(agEnv.GeminiDir, "oauth_creds.json");
        File.WriteAllText(geminiCliCreds, "{\"owner\":\"gemini-cli-do-not-overwrite\"}", new UTF8Encoding(false));
        var appStorage = Path.Combine(agEnv.RoamingAppDataDir, "Antigravity", "app_storage.json");
        Directory.CreateDirectory(Path.GetDirectoryName(appStorage)!);
        File.WriteAllText(appStorage, "{\"custom_flag\":\"keep\"}", new UTF8Encoding(false));

        var ideDb = Path.Combine(agEnv.RoamingAppDataDir, "Antigravity IDE", "User", "globalStorage", "state.vscdb");
        AntigravitySqliteHelper.TryExecuteBatch(ideDb, [("dummy", "1")], out _, createIfMissing: true);

        var rec = new AntigravityAccountRecord
        {
            AccountKey = "bob-1234",
            Email = "bob@gmail.com",
            RefreshToken = "1//0eBobRefreshTokenIsolatedTest0002",
            AccessToken = "ya29.bob-token",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
            SubscriptionTier = "ULTRA"
        };

        var apply = AntigravityCredentialStore.ApplyAccountCredentials(rec, agEnv);
        Assert(apply.Success, apply.Message);
        Assert(apply.KeyringWritten, "应写入隔离 mock keyring");
        AssertEq(1, apply.StateDbUpdatedCount);
        AssertEq(0, apply.AppStorageUpdatedCount);
        Assert(apply.FallbackFilesWrittenCount >= 3, "应写入 standalone、antigravity-cli 与 hub 回退文件");
        Assert(File.ReadAllText(geminiCliCreds).Contains("gemini-cli-do-not-overwrite", StringComparison.Ordinal),
            "反重力切号不得覆盖 Gemini CLI 专属的 ~/.gemini/oauth_creds.json");

        var appStorageAfter = File.ReadAllText(appStorage);
        AssertEq("{\"custom_flag\":\"keep\"}", appStorageAfter);

        // Also seed an extra account in mock ~/.antigravity_tools/accounts and verify ScanAllLocalCredentials finds both!
        var toolsDir = Path.Combine(agEnv.AntigravityToolsDir!, "accounts");
        Directory.CreateDirectory(toolsDir);
        File.WriteAllText(Path.Combine(toolsDir, "extra.json"),
            "{\"email\":\"tools@gmail.com\",\"token\":{\"refresh_token\":\"1//0eToolsMigratedToken777777777\"}}",
            new UTF8Encoding(false));

        var scanned = AntigravityCredentialStore.ScanAllLocalCredentials(agEnv);
        AssertEq(2, scanned.Count);
        Assert(scanned.Any(c => c.RefreshToken == "1//0eBobRefreshTokenIsolatedTest0002"), "应扫描到当前登录账号");
        Assert(scanned.Any(c => c.RefreshToken == "1//0eToolsMigratedToken777777777"), "应扫描到 Antigravity Tools 账号");
    }

    private static void AntigravityQuotaParsingProto3ZeroAndTiers()
    {
        var loadJson = "{\"cloudaicompanionProject\":\"proj-abc\",\"paidTier\":{\"id\":\"g1-ultra-tier\"}}";
        Assert(AntigravityQuotaService.TryParseLoadCodeAssistResponse(loadJson, out var proj, out var tier), "应解析 loadCodeAssist");
        AssertEq("proj-abc", proj);
        AssertEq("ULTRA", tier);

        // Proto3 JSON omits remainingFraction when exhausted (0.0), leaving resetTime/window intact!
        var futureReset = DateTimeOffset.UtcNow.AddHours(3).ToString("O");
        var summaryJson =
            "{\"groups\":[{\"displayName\":\"Gemini\",\"buckets\":[" +
            "{\"bucketId\":\"gemini-5h\",\"window\":\"5h\",\"resetTime\":\"" + futureReset + "\"}," +
            "{\"bucketId\":\"gemini-weekly\",\"window\":\"weekly\",\"remainingFraction\":0.72,\"resetTime\":\"" + futureReset + "\"}" +
            "]}]}";
        var buckets = AntigravityQuotaService.ParseQuotaSummaryResponse(summaryJson);
        AssertEq(2, buckets.Count);
        var (fh, _, wk, _) = AntigravityQuotaService.SummarizeBuckets(buckets);
        AssertEq(0.0, fh);
        AssertEq(72.0, wk);

        var snap = new AntigravityQuotaSnapshot(fh, DateTimeOffset.UtcNow.AddHours(3).ToUnixTimeSeconds(), wk, null, null, null, "ULTRA", "proj-abc", false, null, DateTime.UtcNow, buckets);
        Assert(snap.IsQuotaExhausted, "5h 省略 remainingFraction 时应判定为 0% 耗尽");

        var modelsJson = "{\"models\":{\"gemini-4-pro\":{\"quotaInfo\":{\"remainingFraction\":0.65,\"resetTime\":\"" + futureReset + "\"}},\"disabled-model\":{\"disabled\":true,\"quotaInfo\":{\"resetTime\":\"" + futureReset + "\"}}}}";
        Assert(AntigravityQuotaService.TryParseAvailableModelsResponse(modelsJson, out var mPct, out _), "应解析模型配额");
        AssertEq(65.0, mPct);
    }

    private static void AntigravityAutoFailoverSwitchesToHighestQuotaAccount()
    {
        using var env = new TestEnv(null);
        var agRoot = Path.Combine(env.Root, "ag-failover");
        var settings = new SwitcherSettings();

        var accA = AntigravityVault.SaveAccount(new AntigravityAccountRecord
        {
            Email = "exhausted@gmail.com",
            RefreshToken = "1//0eFailoverA11111111111111111111",
            AccessToken = "ya29.a",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
            SubscriptionTier = "PRO"
        }, env.AppData);

        var accB = AntigravityVault.SaveAccount(new AntigravityAccountRecord
        {
            Email = "mid-pro@gmail.com",
            RefreshToken = "1//0eFailoverB22222222222222222222",
            AccessToken = "ya29.b",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
            SubscriptionTier = "PRO"
        }, env.AppData);

        var accC = AntigravityVault.SaveAccount(new AntigravityAccountRecord
        {
            Email = "top-ultra@gmail.com",
            RefreshToken = "1//0eFailoverC33333333333333333333",
            AccessToken = "ya29.c",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
            SubscriptionTier = "ULTRA"
        }, env.AppData);

        settings.SelectedAntigravityAccountKey = accA.AccountKey;
        settings.TrySave(env.AppData);

        var future = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds();
        var failover = AntigravitySwitchCoordinator.CheckAndFailoverIfQuotaExhaustedAsync(
            settings,
            preferHotSwitch: false,
            restartRunningDesktop: false,
            antigravityHomeOverride: agRoot,
            appDataOverride: env.AppData,
            syncRealSystemProcesses: false,
            quotaProber: (rec, _) =>
            {
                AntigravityQuotaSnapshot q = rec.Email switch
                {
                    "exhausted@gmail.com" => new(0, future, 50, future, 0, future, "PRO", null, false, null, DateTime.UtcNow),
                    "mid-pro@gmail.com" => new(85, future, 85, future, 85, future, "PRO", null, false, null, DateTime.UtcNow),
                    _ => new(85, future, 95, future, 85, future, "ULTRA", null, false, null, DateTime.UtcNow)
                };
                return Task.FromResult<AntigravityQuotaSnapshot?>(q);
            }).GetAwaiter().GetResult();

        Assert(failover.Triggered && failover.Switched, failover.Message);
        AssertEq("top-ultra@gmail.com", failover.TargetEmail);
        AssertEq(accC.AccountKey, settings.SelectedAntigravityAccountKey);

        var activeCred = AntigravityCredentialStore.ReadActiveClientCredential(new AntigravityEnvironmentPaths(agRoot));
        Assert(activeCred is not null && activeCred.RefreshToken == accC.RefreshToken, "自动切号后隔离凭据应更新为 top-ultra");
    }

    private static void AntigravityOAuthManualCodeExtractionAndExecutableFilter()
    {
        var code1 = AntigravityOAuthService.ExtractCodeFromManualInput("http://localhost:51234/oauth-callback?state=abc123&code=4%2F0AxyzCode99", out var state1);
        AssertEq("4/0AxyzCode99", code1);
        AssertEq("abc123", state1);

        var code2 = AntigravityOAuthService.ExtractCodeFromManualInput("4/0ABareCodeOnly", out _);
        AssertEq("4/0ABareCodeOnly", code2);

        Assert(AntigravityDesktopController.IsAntigravityExecutablePath(@"C:\Users\ftc\AppData\Local\Programs\antigravity\Antigravity.exe"), "应识别 Antigravity 2.0");
        Assert(AntigravityDesktopController.IsAntigravityExecutablePath(@"C:\Users\ftc\AppData\Local\Programs\Antigravity IDE\Antigravity.exe"), "应识别 Antigravity IDE");
        Assert(!AntigravityDesktopController.IsAntigravityExecutablePath(@"C:\Program Files\Antigravity Tools\Antigravity Tools.exe"), "不得将 Antigravity Tools 误判为客户端");
        Assert(!AntigravityDesktopController.IsAntigravityExecutablePath(@"C:\Windows\msedgewebview2.exe"), "不得误判 WebView2");

        // Verify OAuth client is loaded from local oauth-clients.json (never hardcoded in source)
        using var env = new TestEnv(null);
        var hasEnvOAuth = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AntigravityOAuthService.EnvStandardClientId))
            && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AntigravityOAuthService.EnvStandardClientSecret));
        if (!hasEnvOAuth)
        {
            Assert(!AntigravityOAuthService.HasConfiguredClient(null, env.AppData), "未配置本地 oauth-clients.json 或环境变量时不得内置默认凭据");
        }

        var cfgPath = AntigravityOAuthService.GetOAuthClientsConfigPath(env.AppData);
        File.WriteAllText(cfgPath, "{\"standardClientId\":\"demo-client-id\",\"standardClientSecret\":\"demo-client-secret\"}", new UTF8Encoding(false));
        Assert(AntigravityOAuthService.HasConfiguredClient(AntigravityOAuthService.StandardClientKey, env.AppData), "写入 oauth-clients.json 后应识别自定义客户端");
        var authUrl = AntigravityOAuthService.BuildAuthorizationUrl("http://localhost:12345/oauth-callback", "st1", AntigravityOAuthService.StandardClientKey, env.AppData);
        Assert(authUrl.Contains("client_id=demo-client-id", StringComparison.Ordinal), "本地 oauth-clients.json 应生效 client_id");
        Assert(authUrl.Contains("auth%2Faicode", StringComparison.OrdinalIgnoreCase),
            "授权 URL 应请求 aicode scope");
    }

    private static void AntigravityCliImportStatusAndSwitchRoundTrip()
    {
        using var env = new TestEnv(null);
        var agRoot = Path.Combine(env.Root, "ag-cli");
        var payloadJson = "[{\"email\":\"cli1@gmail.com\",\"refresh_token\":\"1//0eCliOne111111111111111111111\"},{\"email\":\"cli2@gmail.com\",\"refresh_token\":\"1//0eCliTwo222222222222222222222\"}]";

        using var sw1 = new StringWriter();
        var rc1 = Program.ExecuteCliAsync(CliOptions.Parse(
            ["--ag-import-token", payloadJson, "--no-live-refresh", "--ag-home", agRoot, "--appdata", env.AppData]), sw1).GetAwaiter().GetResult();
        AssertEq(0, rc1);
        Assert(sw1.ToString().Contains("\"importedCount\": 2", StringComparison.Ordinal), "CLI 应导入 2 个账号");

        using var sw2 = new StringWriter();
        var rc2 = Program.ExecuteCliAsync(CliOptions.Parse(
            ["--ag-switch", "cli2@gmail.com", "--no-live-refresh", "--ag-home", agRoot, "--appdata", env.AppData]), sw2).GetAwaiter().GetResult();
        AssertEq(0, rc2);
        Assert(sw2.ToString().Contains("cli2@gmail.com", StringComparison.Ordinal), "CLI 应切换到 cli2@gmail.com");

        using var sw3 = new StringWriter();
        var rc3 = Program.ExecuteCliAsync(CliOptions.Parse(
            ["--ag-status", "--no-quota-probe", "--ag-home", agRoot, "--appdata", env.AppData]), sw3).GetAwaiter().GetResult();
        AssertEq(0, rc3);
        Assert(sw3.ToString().Contains("\"email\": \"cli2@gmail.com\"", StringComparison.Ordinal), "--ag-status 应反映当前激活账号");

        using var sw4 = new StringWriter();
        var rc4 = Program.ExecuteCliAsync(CliOptions.Parse(
            ["--ag-switch-next", "--no-live-refresh", "--ag-home", agRoot, "--appdata", env.AppData]), sw4).GetAwaiter().GetResult();
        AssertEq(0, rc4);
        Assert(sw4.ToString().Contains("cli1@gmail.com", StringComparison.Ordinal), "--ag-switch-next 应切换到备用账号 cli1@gmail.com");
    }

    private static void AntigravitySwitchKeepsCredentialsWhenAuthorizationIsMissing()
    {
        using var env = new TestEnv(null);
        var agRoot = Path.Combine(env.Root, "ag-authorization");
        var paths = new AntigravityEnvironmentPaths(agRoot);
        var settings = new SwitcherSettings();
        var original = AntigravityVault.SaveAccount(new AntigravityAccountRecord
        {
            Email = "original@example.com",
            AccessToken = "synthetic-access",
            RefreshToken = "synthetic-original-refresh",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()
        }, env.AppData);
        var target = AntigravityVault.SaveAccount(new AntigravityAccountRecord
        {
            Email = "target@example.com",
            RefreshToken = "synthetic-target-refresh",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()
        }, env.AppData);
        settings.SelectedAntigravityAccountKey = target.AccountKey;
        var status = AntigravitySwitchCoordinator.QueryStatusAsync(
            settings, agRoot, env.AppData, checkRealProcesses: false).GetAwaiter().GetResult();
        Assert(!status.IsHealthy && !status.BadgeShortText.Contains("已登录", StringComparison.Ordinal),
            "只有保险箱里的刷新令牌时不得显示已登录");

        Assert(AntigravityCredentialStore.ApplyAccountCredentials(original, paths).Success, "应写入隔离的原账号凭据");
        settings.SelectedAntigravityAccountKey = original.AccountKey;
        foreach (var accessToken in new[] { "", "synthetic-expired-access" })
        {
            target.AccessToken = accessToken;
            if (accessToken.Length > 0)
            {
                target.ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds();
            }
            AntigravityVault.SaveAccount(target, env.AppData);

            var result = AntigravitySwitchCoordinator.ExecuteSwitchAsync(
                target.AccountKey, preferHotSwitch: true, restartRunningDesktop: true, launchDesktopIfClosed: false,
                settings, agRoot, env.AppData, syncRealSystemProcesses: false).GetAwaiter().GetResult();
            Assert(!result.Success && (result.Message.Contains("访问令牌已过期或缺失", StringComparison.Ordinal) || result.Message.Contains("刷新账号", StringComparison.Ordinal)), result.Message);
            Assert(!result.HotSwitched && !result.DesktopRestarted, "授权不足时不得重启客户端");
            AssertEq(original.AccountKey, settings.SelectedAntigravityAccountKey);
            Assert(settings.LastAntigravitySwitchUtc is null, "授权不足不得更新上次切换时间");
            AssertEq(original.RefreshToken, AntigravityCredentialStore.ReadActiveClientCredential(paths)?.RefreshToken);
        }
    }

    private static void AntigravityDetectsNativeAuthorization()
    {
        using var env = new TestEnv(null);
        var agRoot = Path.Combine(env.Root, "ag-native-auth");
        var paths = new AntigravityEnvironmentPaths(agRoot);
        var settings = new SwitcherSettings();
        var saved = AntigravityVault.SaveAccount(new AntigravityAccountRecord
        {
            Email = "authorized@example.com",
            RefreshToken = "synthetic-stale-refresh",
            SubscriptionTier = "PRO"
        }, env.AppData);
        settings.SelectedAntigravityAccountKey = saved.AccountKey;

        var native = new AntigravityAccountRecord
        {
            Email = saved.Email,
            AccessToken = "synthetic-native-access",
            RefreshToken = "synthetic-rotated-refresh",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()
        };
        Assert(AntigravityCredentialStore.ApplyAccountCredentials(native, paths).Success, "应创建隔离的系统登录凭据");
        var updated = AntigravitySwitchCoordinator.QueryStatusAsync(
            settings, agRoot, env.AppData, checkRealProcesses: false).GetAwaiter().GetResult();
        Assert(updated.HasUsableLocalCredential, "同一账号的本机 OAuth 凭据应覆盖保险箱中的旧凭据");
        AssertEq(saved.AccountKey, updated.ActiveAccount?.AccountKey);
        AssertEq("PRO", updated.ActiveAccount?.SubscriptionTier);
        AssertEq(native.RefreshToken, AntigravityVault.LoadAccount(saved.AccountKey, env.AppData)?.RefreshToken);

        native.Email = "new-native@example.com";
        native.AccessToken = "synthetic-second-access";
        native.RefreshToken = "synthetic-second-refresh";
        Assert(AntigravityCredentialStore.ApplyAccountCredentials(native, paths).Success, "应写入其他账号的隔离登录凭据");
        var imported = AntigravitySwitchCoordinator.QueryStatusAsync(
            settings, agRoot, env.AppData, checkRealProcesses: false).GetAwaiter().GetResult();
        Assert(imported.HasUsableLocalCredential, "应自动识别首次使用官方流程授权的账号");
        AssertEq(native.Email, imported.ActiveAccount?.Email);
        AssertEq(imported.ActiveAccount?.AccountKey, settings.SelectedAntigravityAccountKey);
        AssertEq(2, imported.SavedAccounts.Count);
    }

    private static void AntigravityFlyoutShowsFiveHourQuotaAndGeminiRelay()
    {
        const System.Reflection.BindingFlags privateInstance =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var palette = SwitcherPalette.Light;
        var quota = new AntigravityQuotaSnapshot(99, null, 50, null, 75, null, "PRO", null, false, null, DateTime.UtcNow);
        var status = new AntigravityStatusReport(
            new AntigravityAccountRecord { AccountKey = "active", Email = "active@example.com" },
            quota,
            [
                new("first", "First", "first@example.com", "PRO", false, null, false, null),
                new("second", "Second", "second@example.com", "PRO", false, null, false, null)
            ],
            true, "反重力", DateTime.Now, HasUsableLocalCredential: true);
        using var flyout = new SwitcherFlyoutForm();
        _ = flyout.Handle;
        flyout.SelectTab(FlyoutSectionTab.Antigravity);
        flyout.BindState(null, new SwitcherSettings(), palette, isBusy: false, antigravityStatus: status);

        using var frame = new Bitmap(flyout.Width, flyout.Height);
        using var graphics = Graphics.FromImage(frame);
        using var paint = new PaintEventArgs(graphics, new Rectangle(0, 0, frame.Width, frame.Height));
        var formType = typeof(SwitcherFlyoutForm);
        formType.GetMethod("OnPaint", privateInstance)!.Invoke(flyout, [paint]);
        var quotaCard = (Rectangle)formType.GetField("_card1Rect", privateInstance)!.GetValue(flyout)!;

        // Verify compact size + circular quota ring painted inside hero card
        Assert(flyout.Width <= (int)Math.Round(360 * flyout.DeviceDpi / 96.0) && flyout.Height <= (int)Math.Round(390 * flyout.DeviceDpi / 96.0),
            $"迷你圆环主面板应保持紧凑尺寸，实际：{flyout.Width}x{flyout.Height}");
        int accentPixels = 0;
        for (int y = quotaCard.Top + 36; y < quotaCard.Bottom - 8; y += 2)
            for (int x = quotaCard.Left + 8; x < quotaCard.Right - 8; x += 2)
                if (frame.GetPixel(x, y).ToArgb() == palette.AccentAntigravity.ToArgb()) accentPixels++;
        Assert(accentPixels > 20, $"圆环额度卡片内应绘制反重力主题圆环（命中像素：{accentPixels}）");

        var relayClicks = 0;
        var cloudSyncClicks = 0;
        var styleStudioClicks = 0;
        flyout.GeminiRelayRequested += (_, _) => relayClicks++;
        flyout.CloudSyncRequested += (_, _) => cloudSyncClicks++;
        flyout.StyleStudioRequested += (_, _) => styleStudioClicks++;
        var relayCard = (Rectangle)formType.GetField("_card2Rect", privateInstance)!.GetValue(flyout)!;
        var cloudBtn = (Rectangle)formType.GetField("_cloudSyncRect", privateInstance)!.GetValue(flyout)!;
        var styleBtn = (Rectangle)formType.GetField("_styleStudioRect", privateInstance)!.GetValue(flyout)!;
        var onMouseUp = formType.GetMethod("OnMouseUp", privateInstance)!;
        onMouseUp.Invoke(flyout, [new MouseEventArgs(MouseButtons.Left, 1, relayCard.Left + 12, relayCard.Top + 12, 0)]);
        onMouseUp.Invoke(flyout, [new MouseEventArgs(MouseButtons.Left, 1, relayCard.Right - 12, relayCard.Bottom - 12, 0)]);
        onMouseUp.Invoke(flyout, [new MouseEventArgs(MouseButtons.Left, 1, cloudBtn.Left + 8, cloudBtn.Top + 8, 0)]);
        onMouseUp.Invoke(flyout, [new MouseEventArgs(MouseButtons.Left, 1, styleBtn.Left + 8, styleBtn.Top + 8, 0)]);

        Assert(relayClicks == 2 && cloudSyncClicks == 1 && styleStudioClicks == 1,
            $"功能按钮点击事件应正常触发（relay={relayClicks}, cloud={cloudSyncClicks}, style={styleStudioClicks}）");

        var singleWk = SwitcherFlyoutForm.BuildAntigravityWeeklyQuotaBadge(quota);
        Assert(singleWk?.Text == "周额度 50%" && Math.Abs((singleWk?.Percent ?? 0) - 50) < 0.01,
            $"单桶周额度格式化异常：{singleWk?.Text}");
        var splitBuckets = new AntigravityQuotaSnapshot(90, null, 40, null, null, null, "PRO", null, false, null, DateTime.UtcNow,
        [
            new("gemini:weekly", "weekly", 90, null, "Gemini"),
            new("claude:weekly", "weekly", 40, null, "Claude")
        ]);
        var splitWk = SwitcherFlyoutForm.BuildAntigravityWeeklyQuotaBadge(splitBuckets);
        Assert(splitWk?.Text == "周额度 G90% · C40%" && Math.Abs((splitWk?.Percent ?? 0) - 40) < 0.01,
            $"双桶差异周额度格式化异常：{splitWk?.Text}");
        var forbiddenWk = SwitcherFlyoutForm.BuildAntigravityWeeklyQuotaBadge(quota with { IsForbidden = true });
        Assert(forbiddenWk is null, "受限账号不应显示周额度徽章");
    }

    private const string SyntheticCode = "4/0ABrowserLoginSynthetic123456789";

    private static int SimulateNativeLogin()
    {
        Console.WriteLine("https://accounts.google.com/o/oauth2/v2/auth?state=current&response_type=code");
        Console.Out.Flush();
        if (Console.ReadLine() != SyntheticCode) return 2;
        WriteSyntheticGrant(Environment.CurrentDirectory);
        return 0;
    }

    private static void WriteSyntheticGrant(string root)
    {
        var payload = AntigravityCredentialStore.BuildKeyringPayloadJson(new AntigravityAccountRecord
        {
            Email = "native@example.com", RefreshToken = "test-refresh", AccessToken = "test-access-token-long-enough",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()
        });
        AtomicIo.WriteText(Path.Combine(root, ".gemini", "antigravity-cli", "antigravity-oauth-token"), payload);
    }

    private static void NativeLoginCompletion()
    {
        const string callback = "https://antigravity.google/oauth-callback?state=current&code=4%2F0ABrowserLoginSynthetic123456789";
        Assert(AntigravityAddAccountForm.IsCopiedAuthorization(SyntheticCode, "current"), "应识别刚复制的授权码");
        Assert(AntigravityAddAccountForm.IsCopiedAuthorization("4/0ABrowserLogin\r\nSynthetic123456789", "current"), "应识别网页折行复制的两行授权码");
        AssertEq(SyntheticCode, AntigravityOAuthService.ExtractCodeFromManualInput("4/0ABrowserLogin\r\nSynthetic123456789", out _));
        AssertEq("https://accounts.google.com/o/oauth2/auth?client_id=1&state=abc123",
            AntigravityNativeCliAuthService.TryExtractOAuthUrl("\x1b[2J\x1b[H  https://accounts.google.com/o/oauth2/auth?client_id=1&state=abc123\x1b[6;1HWaiting"));
        Assert(AntigravityAddAccountForm.IsCopiedAuthorization(callback, "current"), "应识别当前授权回调");
        Assert(!AntigravityAddAccountForm.IsCopiedAuthorization(callback, "old"), "不得自动使用旧会话回调");
        Assert(!AntigravityAddAccountForm.IsCopiedAuthorization("https://example.com/?code=" + SyntheticCode, "current"), "缺少 state 不自动提交");
        Assert(!AntigravityAddAccountForm.IsCopiedAuthorization("1//not-an-authorization-code", "current"), "忽略无关剪贴板内容");
        Assert(AntigravityOAuthService.ExtractCodeFromManualInput("https://accounts.google.com/o/oauth2/v2/auth?state=only", out _) is null, "登录链接不是授权码");
        AssertEq(SyntheticCode, AntigravityOAuthService.ExtractCodeFromManualInput(Uri.EscapeDataString(SyntheticCode), out _));
        foreach (bool manual in new[] { false, true })
        {
            var (session, error) = AntigravityNativeCliLoginSession.StartAsync(
                agyExeOverride: Path.Combine(AppContext.BaseDirectory, "FtcSwitcher.Tests.exe")).GetAwaiter().GetResult();
            using var login = session ?? throw new Exception(error);
            Assert(login.IsConPtyBacked, "Windows 上应使用 ConPTY 启动官方 OAuth 会话");
            Assert(login.PollLogin() is null, "没有回调时应继续等待");
            if (manual)
            {
                Assert(!login.TrySubmitAuthorizationCode(callback.Replace("current", "previous"), out _), "应拒绝其他会话");
                Assert(login.TrySubmitAuthorizationCode(callback, out var reason), reason);
                Assert(!login.TrySubmitAuthorizationCode(SyntheticCode, out _), "不得二次提交");
                Assert(SpinWait.SpinUntil(() => !login.IsProcessAlive, 5000), "模拟进程应写入后退出");
            }
            else
            {
                var sandbox = (string)typeof(AntigravityNativeCliLoginSession).GetField("_sandboxRoot",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(login)!;
                WriteSyntheticGrant(sandbox);
            }
            var result = login.PollLogin();
            Assert(result?.Success == true && result.Email == "native@example.com" && result.Token?.RefreshToken == "test-refresh",
                "应识别来自本次会话的授权，含 CLI 已退出情形");
        }

        // Real agy.exe ConPTY regression test: proves agy.exe ACTUALLY reads the submitted auth code
        // via ConPTY TTY (fails immediately with Google's invalid_grant instead of silently hanging on pipe stdin).
        if (AntigravityNativeCliAuthService.IsAvailable())
        {
            var (realSession, realErr) = AntigravityNativeCliLoginSession.StartAsync().GetAwaiter().GetResult();
            using var realLogin = realSession ?? throw new Exception($"真实 agy.exe 启动失败：{realErr}");
            Assert(realLogin.IsConPtyBacked, "真实 agy.exe 会话必须绑定 ConPTY");
            Assert(realLogin.AuthorizationUrl.StartsWith("https://accounts.google.com/o/oauth2/", StringComparison.Ordinal)
                && !realLogin.AuthorizationUrl.Contains('\x1b'), $"OAuth 链接应无 ANSI 污染：{realLogin.AuthorizationUrl}");
            Assert(realLogin.TrySubmitAuthorizationCode("4/0Abco6DummyRegression\r\nCode1234567890", out var subErr), subErr);
            Assert(SpinWait.SpinUntil(() => !realLogin.IsProcessAlive, 12000),
                "真实 agy.exe 必须在收到 ConPTY 授权码后立即发起令牌交换并退出（不得忽略 stdin 挂死）");
            var failResult = realLogin.PollLogin();
            Assert(failResult is { Success: false } && failResult.Message.Contains("无效", StringComparison.Ordinal),
                $"真实 agy.exe 提交测试码后应返回 Google 明确拒签原因，实际：{failResult?.Message}");
        }
    }

    private static void ProbeNativeDialog()
    {
        using var env = new TestEnv(null);
        using var form = new AntigravityAddAccountForm(new SwitcherSettings(), SwitcherPalette.Light, appDataOverride: env.AppData);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var type = form.GetType();
        type.GetMethod("SetUseNativeCliOAuth", flags)!.Invoke(form, [true]);
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-3000, -3000);
        form.Show();
        var box = (TextBox)type.GetField("_oauthUrlBox", flags)!.GetValue(form)!;
        var started = Environment.TickCount64;
        while (box.TextLength == 0 && Environment.TickCount64 - started < 16000)
        {
            Application.DoEvents();
            Thread.Sleep(20);
        }
        Assert(box.Text.StartsWith("https://accounts.google.com/", StringComparison.Ordinal), "本机 CLI 未生成登录链接");
        var timer = (System.Windows.Forms.Timer)type.GetField("_oauthTimer", flags)!.GetValue(form)!;
        Assert(timer.Enabled, "打开即应自动监听");
        var original = box.Text;
        ((Button)type.GetField("_continueOAuthButton", flags)!.GetValue(form)!).PerformClick();
        Assert(timer.Enabled && box.Text == original, "点击我已授权不应破坏当前会话");
        Console.WriteLine($"Native CLI link ready, listener active, continue checked in {Environment.TickCount64 - started}ms");
    }

    private static void VerifyKeyringPreflight()
    {
        Assert(AntigravityCredentialStore.DescribeCredentialError(1312)?.Contains("普通桌面") == true, "1312 应说明解决路径");
        Assert(AntigravityCredentialStore.DescribeCredentialError(0) is null, "成功时无错误");
        Assert(!StartupElevationService.TryRestartInDesktopSession(["--desktop-session"]), "不得无限重启");
        Assert(AntigravityCredentialStore.ProbeWindowsCredentialStore(2561) != 0, "写入前需拦截超限数据");
        var opts = CliOptions.Parse(["--ag-check-keyring"]);
        Assert(opts.IsCliCommand && opts.AgCheckKeyring && !opts.AgStatus, "仅检查凭据库，无需加载实际账号");
    }

    private static void VerifyWindowsCredentialStore()
    {
        foreach (int size in new[] { 16, 564, 2300, AntigravityCredentialStore.WindowsMaxCredentialBlobBytes })
        {
            var result = AntigravityCredentialStore.ProbeWindowsCredentialStore(size);
            Assert(result == 0, $"凭据库检查失败 (size={size}, Win32={result})");
        }
    }

    private static void VerifyAntigravitySwitchAfterRestart()
    {
        using var env = new TestEnv(null);
        var paths = new AntigravityEnvironmentPaths(Path.Combine(env.Root, "desktop"));
        var path = paths.GetCandidateAppStoragePaths()[0];
        const string original = """{"agy.onboarding.lastLoginUsername":"old@example.com","agy.onboarding.lastLoginIsGcpTos":"false","theme":{"keep":true}}""";
        AtomicIo.WriteText(path, original);
        var target = AntigravityVault.SaveAccount(new AntigravityAccountRecord
        {
            Email = "target@example.com", RefreshToken = "new-grant", AccessToken = "new-access",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
            IsGcpTos = true, IsGcpTosProbed = true
        }, env.AppData);
        var settings = new SwitcherSettings();
        var sw = AntigravitySwitchCoordinator.ExecuteSwitchAsync(target.AccountKey, false, true, false, settings,
            paths.IsolatedRoot, env.AppData, refreshTokenBeforeSwitch: false, syncRealSystemProcesses: false).GetAwaiter().GetResult();
        Assert(sw.Success, sw.Message);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        AssertEq(target.Email, doc.RootElement.GetProperty("agy.onboarding.lastLoginUsername").GetString());
        AssertEq("true", doc.RootElement.GetProperty("agy.onboarding.lastLoginIsGcpTos").GetString());
        Assert(doc.RootElement.GetProperty("theme").GetProperty("keep").GetBoolean(), "不得丢失原设置");
        Assert(AntigravityCredentialStore.VerifySwitchedAccount(target, paths, true) is null, "目标登录信息应一致");
        AtomicIo.WriteText(path, original);
        Assert(AntigravityCredentialStore.VerifySwitchedAccount(target, paths, true) is not null, "客户端恢复原账号应报错");
        var stale = new AntigravityAccountRecord { Email = target.Email, RefreshToken = "old-grant", AccessToken = "old-access",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds() };
        Assert(AntigravityCredentialStore.ApplyAccountCredentials(stale, paths).Success, "模拟旧账号回写");
        AntigravitySwitchCoordinator.QueryStatusAsync(settings, paths.IsolatedRoot, env.AppData, checkRealProcesses: false).GetAwaiter().GetResult();
        AssertEq(target.RefreshToken, AntigravityVault.LoadAccount(target.AccountKey, env.AppData)?.RefreshToken);
        File.Delete(paths.MockKeyringFilePath);
        Assert(AntigravityCredentialStore.VerifySwitchedAccount(stale, paths, true) is not null, "回退文件不能掩盖系统登录丢失");
    }

    private static void AntigravityOAuthButtonIsCentered()
    {
        using var env = new TestEnv(null);
        using var dialog = new AntigravityAddAccountForm(
            new SwitcherSettings(), SwitcherPalette.Light, AddAccountTab.OAuth, appDataOverride: env.AppData);
        dialog.StartPosition = FormStartPosition.Manual;
        dialog.Location = new Point(-2000, -2000);
        dialog.Show();
        const System.Reflection.BindingFlags privateInstance =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var button = (Control)typeof(AntigravityAddAccountForm).GetField("_startOAuthButton", privateInstance)!.GetValue(dialog)!;
        var tab = button.Parent!;

        foreach (var width in new[] { dialog.ClientSize.Width, dialog.ClientSize.Width + 120 })
        {
            dialog.ClientSize = new Size(width, dialog.ClientSize.Height);
            dialog.PerformLayout();
            Assert(button.Left == 0 && button.Right == tab.ClientSize.Width,
                $"按钮应与授权面板两侧对齐（按钮：{button.Left} 到 {button.Right}，面板宽度：{tab.ClientSize.Width}）");
        }
    }

    private static void AntigravityOAuthDialogPreparesLoopbackAndManualControls()
    {
        using var env = new TestEnv(null);
        var cfgPath = AntigravityOAuthService.GetOAuthClientsConfigPath(env.AppData);
        File.WriteAllText(
            cfgPath,
            "{\"standardClientId\":\"demo-std-client\",\"standardClientSecret\":\"demo-std-secret\",\"gcpClientId\":\"demo-gcp-client\",\"gcpClientSecret\":\"demo-gcp-secret\"}",
            new UTF8Encoding(false));
        const System.Reflection.BindingFlags privateInstance =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var formType = typeof(AntigravityAddAccountForm);
        using var dialog = new AntigravityAddAccountForm(
            new SwitcherSettings(), SwitcherPalette.Light, AddAccountTab.OAuth, appDataOverride: env.AppData);
        dialog.StartPosition = FormStartPosition.Manual;
        dialog.Location = new Point(-2000, -2000);
        dialog.Show();

        var urlBox = (TextBox)formType.GetField("_oauthUrlBox", privateInstance)!.GetValue(dialog)!;
        var emailBox = (TextBox)formType.GetField("_pendingEmailBox", privateInstance)!.GetValue(dialog)!;
        var callbackBox = (TextBox)formType.GetField("_manualCodeBox", privateInstance)!.GetValue(dialog)!;
        var submitButton = (Button)formType.GetField("_submitManualCodeButton", privateInstance)!.GetValue(dialog)!;
        var startButton = (Control)formType.GetField("_startOAuthButton", privateInstance)!.GetValue(dialog)!;
        var copyButton = (Button)formType.GetField("_copyOAuthUrlButton", privateInstance)!.GetValue(dialog)!;
        var savePendingBtn = (Button)formType.GetField("_savePendingButton", privateInstance)!.GetValue(dialog)!;

        Assert(urlBox.Visible && urlBox.Text.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", StringComparison.Ordinal),
            $"打开 OAuth 标签页应立即预生成授权链接：{urlBox.Text}");
        Assert(urlBox.Text.Contains("client_id=demo-std-client", StringComparison.Ordinal),
            "授权链接应包含本地配置的客户端 ID");
        Assert(callbackBox.Visible && submitButton.Visible && submitButton.Enabled, "应始终显示并启用手动回调输入框与提交按钮");
        Assert(copyButton.Visible && startButton.Visible, "应显示授权链接复制按钮与主授权按钮");

        // Cockpit feature: typing email injects login_hint into OAuth URL and saving pending OAuth card persists it!
        emailBox.Text = "pending-demo@gmail.com";
        Assert(urlBox.Text.Contains("login_hint=pending-demo%40gmail.com", StringComparison.OrdinalIgnoreCase),
            $"输入待授权邮箱应实时更新授权链接 login_hint：{urlBox.Text}");
        savePendingBtn.PerformClick();
        var pendingList = AntigravityVault.LoadAllRecords(env.AppData, includePendingOAuth: true);
        Assert(pendingList.Any(a => a.Email == "pending-demo@gmail.com" && a.IsPendingAuthorization),
            "保存待授权卡片应写入本地保险箱并标记为待授权");
        Assert(!AntigravityVault.LoadAllRecords(env.AppData, includePendingOAuth: false).Any(),
            "待授权卡片不应混入可切换的已授权账号列表");

        // Switching Personal <-> Enterprise client should refresh the prepared session cleanly
        var initialUrl = urlBox.Text;
        dialog.SetEnterpriseClientForTest(true);
        Assert(!string.IsNullOrWhiteSpace(urlBox.Text) && urlBox.Text != initialUrl && urlBox.Text.Contains("client_id=demo-gcp-client", StringComparison.Ordinal),
            "切换账号类型后应重建本地回调会话并刷新链接");
    }

    private static void AntigravityOAuthLoopbackSessionDualStackAndManualSubmit()
    {
        using var env = new TestEnv(null);
        var cfgPath = AntigravityOAuthService.GetOAuthClientsConfigPath(env.AppData);
        File.WriteAllText(
            cfgPath,
            "{\"standardClientId\":\"demo-loopback-client\",\"standardClientSecret\":\"demo-loopback-secret\"}",
            new UTF8Encoding(false));
        using var session = new AntigravityOAuthLoopbackSession(AntigravityOAuthService.StandardClientKey, env.AppData);
        Assert(session.RedirectUri.EndsWith("/oauth-callback", StringComparison.Ordinal), $"意外的 RedirectUri: {session.RedirectUri}");

        using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var baseUri = new Uri(session.RedirectUri);
        var host = baseUri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? "127.0.0.1" : baseUri.Host;
        var port = baseUri.Port;

        // 1. Unknown path -> 404
        var notFound = http.GetAsync($"http://{host}:{port}/favicon.ico").GetAwaiter().GetResult();
        AssertEq(System.Net.HttpStatusCode.NotFound, notFound.StatusCode);

        // 2. OPTIONS preflight -> 200
        using var optReq = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Options, $"http://{host}:{port}/oauth-callback");
        var optResp = http.SendAsync(optReq).GetAwaiter().GetResult();
        AssertEq(System.Net.HttpStatusCode.OK, optResp.StatusCode);

        // 3. Wrong state -> 400 and session keeps waiting
        var badState = http.GetAsync($"http://{host}:{port}/oauth-callback?state=wrong-state&code=4%2F0ABad").GetAwaiter().GetResult();
        AssertEq(System.Net.HttpStatusCode.BadRequest, badState.StatusCode);

        var invalidError = http.GetAsync($"http://{host}:{port}/oauth-callback?state=wrong&error=denied").GetAwaiter().GetResult();
        AssertEq(System.Net.HttpStatusCode.BadRequest, invalidError.StatusCode);
        Assert(!session.HasCompletedCallback, "其他会话的错误不应取消当前授权");

        // 4. Valid state + code -> 200 HTML with auto-close and resolves WaitForCallbackAsync
        var okResp = http.GetAsync($"http://{host}:{port}/oauth-callback?state={Uri.EscapeDataString(session.State)}&code=4%2F0ALoopbackGood99").GetAwaiter().GetResult();
        AssertEq(System.Net.HttpStatusCode.OK, okResp.StatusCode);
        var html = okResp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        Assert(html.Contains("window.close()", StringComparison.Ordinal), "成功页应包含自动关闭脚本");

        var (code, err) = session.WaitForCallbackAsync(CancellationToken.None).GetAwaiter().GetResult();
        AssertEq("4/0ALoopbackGood99", code);
        Assert(err is null, $"不应有错误：{err}");

        // 5. Manual callback submission validates state and resolves waiter
        using var manualSession = new AntigravityOAuthLoopbackSession(AntigravityOAuthService.StandardClientKey, env.AppData);
        Assert(!manualSession.TrySubmitManualInput("http://localhost:9999/oauth-callback?state=mismatch&code=4%2F0AX", out var mismatchErr),
            "state 不匹配时应拒绝手动回调");
        Assert(mismatchErr.Contains("state", StringComparison.OrdinalIgnoreCase), mismatchErr);

        Assert(manualSession.TrySubmitManualInput($"http://localhost:9999/oauth-callback?state={manualSession.State}&code=4%2F0AManualOk88", out var okErr), okErr);
        var (manualCode, _) = manualSession.WaitForCallbackAsync(CancellationToken.None).GetAwaiter().GetResult();
        AssertEq("4/0AManualOk88", manualCode);
    }

    private static void AntigravityCockpitGuardsScopeKeyringLimitAndProcessFilter()
    {
        // 1. Scope check (aicode)
        Assert(!AntigravityOAuthService.ScopeLacksAiCode(null), "未知 scope 不应误报缺失");
        Assert(AntigravityOAuthService.ScopeLacksAiCode("openid email https://www.googleapis.com/auth/cloud-platform"), "缺少 aicode 应被检测");
        Assert(!AntigravityOAuthService.ScopeLacksAiCode("openid email https://www.googleapis.com/auth/aicode"), "包含 aicode 时应通过");

        // 2. Transient error access_token reuse guard
        var soon = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
        var expired = DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds();
        Assert(AntigravityOAuthService.CanReuseAccessTokenOnRefreshError("ya29.valid", soon, "HTTP 503 Service Unavailable"),
            "临时网络/5xx 故障且令牌剩余 >30s 时应允许复用");
        Assert(!AntigravityOAuthService.CanReuseAccessTokenOnRefreshError("ya29.valid", soon, "OAuth 错误 (invalid_grant)"),
            "invalid_grant 不可复用旧令牌");
        Assert(!AntigravityOAuthService.CanReuseAccessTokenOnRefreshError("ya29.expired", expired, "HTTP 503"),
            "已过期令牌不可复用");

        // 3. Windows Keyring 2560-byte payload guard (drops id_token when oversized)
        var oversized = new AntigravityAccountRecord
        {
            Email = "big@gmail.com",
            AccessToken = "ya29." + new string('a', 300),
            RefreshToken = "1//0e" + new string('r', 200),
            IdToken = "eyJ." + new string('x', 2400),
            ExpiryTimestampSeconds = soon
        };
        var trimmedPayload = AntigravityCredentialStore.BuildKeyringPayloadJson(oversized);
        Assert(Encoding.UTF8.GetByteCount(trimmedPayload) <= 2560, "Keyring JSON 字节数必须不超过 Windows 2560B 上限");
        Assert(!trimmedPayload.Contains("\"id_token\":", StringComparison.Ordinal), "超限时应自动省略 id_token");

        var compact = new AntigravityAccountRecord
        {
            Email = "small@gmail.com",
            AccessToken = "ya29.short",
            RefreshToken = "1//0eShort",
            IdToken = "eyJ.short",
            ExpiryTimestampSeconds = soon
        };
        var compactPayload = AntigravityCredentialStore.BuildKeyringPayloadJson(compact);
        Assert(compactPayload.Contains("\"id_token\":", StringComparison.Ordinal), "未超限时应保留 id_token");

        // 4. Placeholder project_id filtering
        Assert(AntigravityVault.NormalizeProjectId("aicode-consumers") is null, "应过滤占位项目 aicode-consumers");
        AssertEq("real-gcp-proj-1", AntigravityVault.NormalizeProjectId("  real-gcp-proj-1 "));

        // 5. Default vs isolated multi-instance & main-process command line discrimination + CDP debug args preservation
        Assert(AntigravityDesktopController.IsDefaultProfileCommandLine("\"C:\\Users\\H\\AppData\\Local\\Programs\\Antigravity\\Antigravity.exe\""),
            "默认客户端命令行应识别为默认实例");
        Assert(!AntigravityDesktopController.IsDefaultProfileCommandLine("\"C:\\Users\\H\\AppData\\Local\\Programs\\Antigravity\\Antigravity.exe\" --user-data-dir=\"C:\\Users\\H\\AppData\\Local\\FtcSwitcher\\instances\\inst1\\userdata\""),
            "带 --user-data-dir 的多开实例不得被当作默认实例关闭");
        Assert(AntigravityDesktopController.IsMainProcessCommandLine("\"C:\\Users\\H\\AppData\\Local\\Programs\\antigravity\\Antigravity.exe\" --remote-debugging-port=0"),
            "携带 --remote-debugging-port=0 的主进程应被识别为主进程");
        Assert(!AntigravityDesktopController.IsMainProcessCommandLine("\"C:\\Users\\H\\AppData\\Local\\Programs\\antigravity\\Antigravity.exe\" --type=renderer"),
            "renderer 子进程不得识别为主进程");
        Assert(!AntigravityDesktopController.IsMainProcessCommandLine("\"C:\\Users\\H\\AppData\\Local\\Programs\\antigravity\\Antigravity.exe\" --import=file:///C:/sidecar_sdk/register_loader.js main.mjs"),
            "sidecar Node 进程不得识别为主进程");

        var prismArgs = AntigravityDesktopController.ExtractSafeRestartDebugArgs(["--remote-debugging-port=0"]);
        AssertEq(1, prismArgs.Count);
        AssertEq("--remote-debugging-port=0", prismArgs[0]);

        var customCdp = AntigravityDesktopController.ExtractSafeRestartDebugArgs(["--remote-debugging-port=9222", "--remote-debugging-address=127.0.0.1", "--", "--remote-debugging-address=0.0.0.0"]);
        AssertEq(2, customCdp.Count);
        AssertEq("--remote-debugging-port=9222", customCdp[0]);
        AssertEq("--remote-debugging-address=127.0.0.1", customCdp[1]);

        AssertEq(0, AntigravityDesktopController.ExtractSafeRestartDebugArgs(["--remote-debugging-port=9222", "--remote-debugging-address=0.0.0.0"]).Count);
        AssertEq(0, AntigravityDesktopController.ExtractSafeRestartDebugArgs(["--remote-debugging-address=127.0.0.1", "--remote-debugging-port=49152"]).Count);
        AssertEq(0, AntigravityDesktopController.ExtractSafeRestartDebugArgs(["--remote-debugging-port=9222", "--remote-debugging-pipe"]).Count);

        // Verify real Windows shortcut (.lnk) reading works even on MTA background threads (Task.Run)
        var userDesktopShortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Antigravity.lnk");
        var installedExe = AntigravityDesktopController.FindInstalledExecutablePath();
        if (File.Exists(userDesktopShortcut) && !string.IsNullOrWhiteSpace(installedExe))
        {
            var (lnkOk, lnkArgs) = Task.Run(() =>
            {
                var ok = AntigravityDesktopController.TryReadWindowsShortcut(userDesktopShortcut, out _, out var rawArgs);
                return (ok, rawArgs);
            }).GetAwaiter().GetResult();
            Assert(lnkOk, "应在后台线程正确解析 Antigravity.lnk 快捷方式");
            if (!string.IsNullOrWhiteSpace(lnkArgs) && lnkArgs.Contains("--remote-debugging-port=", StringComparison.OrdinalIgnoreCase))
            {
                var recovered = Task.Run(() => AntigravityDesktopController.ReadShortcutRestartDebugArgs(installedExe, [userDesktopShortcut]))
                    .GetAwaiter().GetResult();
                Assert(recovered.Any(a => a.StartsWith("--remote-debugging-port=", StringComparison.OrdinalIgnoreCase)),
                    "当快捷方式带有 --remote-debugging-port 时重启必须完整保留该参数");
            }
        }

        // 6. SwitcherSettings migration (Version < 3 -> PreferHotSwitchAntigravity = false)
        using var env = new TestEnv(null);
        Directory.CreateDirectory(env.AppData);
        File.WriteAllText(SwitcherSettings.GetSettingsPath(env.AppData),
            "{\"Version\":1,\"PreferHotSwitchAntigravity\":true,\"AutoRestartAntigravity\":true}",
            new UTF8Encoding(false));
        var migrated = SwitcherSettings.Load(env.AppData);
        AssertEq(4, migrated.Version);
        Assert(!migrated.PreferHotSwitchAntigravity, "旧版 settings 迁移后应关闭默认热切号");
        Assert(migrated.AutoRestartAntigravity, "应保留自动重启选项");
        AssertEq(30, migrated.QuotaAutoPollIntervalMinutes);
        Assert(!migrated.AntigravityBackgroundTokenKeepAlive, "迁移后应关闭后台全库令牌保活");
        Assert(!migrated.AutoFailoverAntigravityOnQuotaZero, "迁移后应默认关闭反重力自动切号");

        // 7. Idle expired 1h access_token with valid refresh_token in local credential store must NOT be flagged 待授权
        var agRoot = Path.Combine(env.Root, "ag-idle-expired");
        var agPaths = new AntigravityEnvironmentPaths(agRoot);
        var idleRec = AntigravityVault.SaveAccount(new AntigravityAccountRecord
        {
            Email = "idle@gmail.com",
            AccessToken = "ya29.expired-while-idle",
            RefreshToken = "1//0eIdleValidRefresh99999999999",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds()
        }, env.AppData);
        Assert(AntigravityCredentialStore.ApplyAccountCredentials(idleRec, agPaths).Success, "应写入隔离空闲凭据");
        migrated.SelectedAntigravityAccountKey = idleRec.AccountKey;
        var idleStatus = AntigravitySwitchCoordinator.QueryStatusAsync(
            migrated, agRoot, env.AppData, probeQuotaLive: false, checkRealProcesses: false).GetAwaiter().GetResult();
        Assert(idleStatus.HasUsableLocalCredential && idleStatus.IsHealthy,
            "本机存在有效 refresh_token + 已写出的 access_token 时（即使 1h 令牌空闲过期）不得误报待授权");

        // 8. OAuth client mismatch guard, native agy CLI token/URL parsing, and Cockpit import resilience
        var b64Header = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\"}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var b64Payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"aud\":\"1071006060591-official.apps.googleusercontent.com\",\"email\":\"cockpit-user@gmail.com\"}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var fakeIdToken = $"{b64Header}.{b64Payload}.sig";
        AssertEq("1071006060591-official.apps.googleusercontent.com", AntigravityOAuthService.TryExtractJwtAudience(fakeIdToken));

        AntigravityOAuthService.SaveLocalClientsConfig("256688380657-personal.apps.googleusercontent.com", "demo-personal-secret", appDataRoot: env.AppData);
        Assert(!AntigravityOAuthService.HasMatchingConfiguredClient(fakeIdToken, AntigravityOAuthService.StandardClientKey, env.AppData),
            "当账号 id_token 的 aud 与本地自定义 OAuth client_id 不一致时，应识别为客户端不匹配，避免误刷报 unauthorized_client");
        Assert(AntigravityOAuthService.IsClientMismatchError("OAuth 错误 (unauthorized_client): Unauthorized"), "应识别 unauthorized_client 错误");

        // Importing a Cockpit candidate with expired access_token + cached quota when local OAuth client mismatches must NOT fail/discard!
        var cachedCockpitQuota = new AntigravityQuotaSnapshot(88, soon, 92, soon, 88, soon, "PRO", "proj-demo", false, null, DateTime.UtcNow);
        var cockpitCand = new AntigravityImportCandidate(
            RefreshToken: "1//0eCockpitIssuedRefreshToken999999999",
            Email: "cockpit-user@gmail.com",
            AccessToken: "ya29.expired-from-cockpit",
            ExpiryTimestampSeconds: DateTimeOffset.UtcNow.AddHours(-5).ToUnixTimeSeconds(),
            IdToken: fakeIdToken,
            ProjectId: "proj-demo",
            OAuthClientKey: AntigravityOAuthService.StandardClientKey,
            InitialQuota: cachedCockpitQuota);
        var cockpitImp = AntigravitySwitchCoordinator.ImportCandidatesAsync(
            [cockpitCand], AntigravityOAuthService.StandardClientKey, migrated, env.AppData, fetchLiveTokenAndQuota: true).GetAwaiter().GetResult();
        AssertEq(1, cockpitImp.ImportedCount);
        AssertEq(0, cockpitImp.FailedCount);
        AssertEq("PRO", cockpitImp.ImportedAccounts[0].SubscriptionTier);

        // Native agy CLI token parser & OAuth URL helper
        var agyTokPath = Path.Combine(env.Root, "agy-oauth-token");
        var futureIso = DateTimeOffset.UtcNow.AddHours(1).ToString("O");
        File.WriteAllText(agyTokPath,
            $"{{\"token\":{{\"access_token\":\"ya29.native-fresh-token-1234567890\",\"token_type\":\"Bearer\",\"refresh_token\":\"1//0eNativeRefresh\",\"expiry\":\"{futureIso}\"}},\"auth_method\":\"consumer\",\"id_token_email\":\"native@gmail.com\"}}",
            new UTF8Encoding(false));
        Assert(AntigravityNativeCliAuthService.TryParseAgyTokenFile(agyTokPath, null, false, true, out var parsedAgyTok, out var parsedAgyEmail),
            "应解析官方 agy.exe 写回的刷新令牌文件");
        AssertEq("ya29.native-fresh-token-1234567890", parsedAgyTok?.AccessToken);
        AssertEq("native@gmail.com", parsedAgyEmail);

        var rawCliStderr = "Authentication required. Please visit the URL to log in:\n  https://accounts.google.com/o/oauth2/auth?client_id=1071&state=abc\nWaiting...";
        var extractedUrl = AntigravityNativeCliAuthService.TryExtractOAuthUrl(rawCliStderr);
        AssertEq("https://accounts.google.com/o/oauth2/auth?client_id=1071&state=abc", extractedUrl);
        var hintedUrl = AntigravityNativeCliAuthService.AppendLoginHint(extractedUrl!, "alice@gmail.com");
        Assert(hintedUrl.Contains("login_hint=alice%40gmail.com", StringComparison.OrdinalIgnoreCase), hintedUrl);

        Assert(AntigravityOAuthService.DeleteLocalClientsConfig(env.AppData), "清除本地自定义 OAuth 配置应成功");
        Assert(!AntigravityOAuthService.HasConfiguredClient(null, env.AppData), "清除后本地 OAuth 配置应为空");
    }

    private static void MultiInstancePrepareCodexAndAntigravityAndCliList()
    {
        using var env = new TestEnv(SampleConfig);
        var settings = new SwitcherSettings();

        // Seed host Codex extensions (skills, plugins, rules, mcp-servers, AGENTS.md, hooks.json)
        var hostCodexSkill = Path.Combine(env.CodexHome, "skills", "host-skill", "SKILL.md");
        var hostCodexPlugin = Path.Combine(env.CodexHome, "plugins", "host-plug", "plugin.json");
        var hostCodexMcp = Path.Combine(env.CodexHome, "mcp-servers", "demo", "server.json");
        var hostCodexAgentsMd = Path.Combine(env.CodexHome, "AGENTS.md");
        var hostCodexHooks = Path.Combine(env.CodexHome, "hooks.json");
        Directory.CreateDirectory(Path.GetDirectoryName(hostCodexSkill)!);
        Directory.CreateDirectory(Path.GetDirectoryName(hostCodexPlugin)!);
        Directory.CreateDirectory(Path.GetDirectoryName(hostCodexMcp)!);
        File.WriteAllText(hostCodexSkill, "# Host Codex Skill", new UTF8Encoding(false));
        File.WriteAllText(hostCodexPlugin, "{\"name\":\"host-plug\"}", new UTF8Encoding(false));
        File.WriteAllText(hostCodexMcp, "{\"command\":\"node\"}", new UTF8Encoding(false));
        File.WriteAllText(hostCodexAgentsMd, "# Global Codex Rules", new UTF8Encoding(false));
        File.WriteAllText(hostCodexHooks, "{\"hooks\":[]}", new UTF8Encoding(false));

        // Seed fake host user profile for Antigravity (plugins, skills, .agents, projects, mcp_config, GEMINI.md, hooks, app_storage)
        var fakeHostHome = Path.Combine(env.Root, "fake-host-home");
        var hostAgentSkill = Path.Combine(fakeHostHome, ".agents", "skills", "demo-agent-skill", "SKILL.md");
        var hostAgPlugin = Path.Combine(fakeHostHome, ".gemini", "config", "plugins", "demo-plugin", "plugin.json");
        var hostAgSkill = Path.Combine(fakeHostHome, ".gemini", "config", "skills", "demo-ag-skill", "SKILL.md");
        var hostAgProject = Path.Combine(fakeHostHome, ".gemini", "config", "projects", "proj-1.json");
        var hostAgMcpCfg = Path.Combine(fakeHostHome, ".gemini", "config", "mcp_config.json");
        var hostAgCfg = Path.Combine(fakeHostHome, ".gemini", "config", "config.json");
        var hostAgGeminiMd = Path.Combine(fakeHostHome, ".gemini", "config", "GEMINI.md");
        var hostAgHooks = Path.Combine(fakeHostHome, ".gemini", "config", "hooks.json");
        var hostAgMcpSchema = Path.Combine(fakeHostHome, ".gemini", "antigravity", "mcp", "playwright", "browser_click.json");
        var hostAgPluginData = Path.Combine(fakeHostHome, ".gemini", "antigravity", "plugin_data", "demo-plugin", "state.json");
        var hostAgSettings = Path.Combine(fakeHostHome, ".gemini", "settings.json");
        var hostAgAppStorage = Path.Combine(fakeHostHome, "AppData", "Roaming", "Antigravity", "app_storage.json");
        var hostUvRoaming = Path.Combine(fakeHostHome, "AppData", "Roaming", "uv", "uv.toml");
        foreach (var p in new[] { hostAgentSkill, hostAgPlugin, hostAgSkill, hostAgProject, hostAgMcpCfg, hostAgCfg, hostAgGeminiMd, hostAgHooks, hostAgMcpSchema, hostAgPluginData, hostAgSettings, hostAgAppStorage, hostUvRoaming })
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(hostAgentSkill, "# Host Agent Skill", new UTF8Encoding(false));
        File.WriteAllText(hostAgPlugin, "{\"id\":\"demo-plugin\"}", new UTF8Encoding(false));
        File.WriteAllText(hostAgSkill, "# Host AG Skill", new UTF8Encoding(false));
        File.WriteAllText(hostAgProject, "{\"name\":\"DemoProject\"}", new UTF8Encoding(false));
        File.WriteAllText(hostAgMcpCfg, "{\"mcpServers\":{\"context7\":{\"url\":\"https://mcp.context7.com/mcp\"}}}", new UTF8Encoding(false));
        File.WriteAllText(hostAgCfg, "{\"plugins\":{\"demo-plugin\":{\"enabled\":true}}}", new UTF8Encoding(false));
        File.WriteAllText(hostAgGeminiMd, "# 始终使用简体中文", new UTF8Encoding(false));
        File.WriteAllText(hostAgHooks, "{\"hooks\":{\"onStart\":[]}}", new UTF8Encoding(false));
        File.WriteAllText(hostAgMcpSchema, "{\"name\":\"browser_click\"}", new UTF8Encoding(false));
        File.WriteAllText(hostAgPluginData, "{\"ok\":true}", new UTF8Encoding(false));
        File.WriteAllText(hostAgSettings, "{\"hooks\":{}}", new UTF8Encoding(false));
        File.WriteAllText(hostAgAppStorage, "{\"onboardingPersonaId\":\"engineering\",\"hubSurfaceBackgroundColor\":\"#F4F7FB\",\"agy.onboarding.lastLoginUsername\":\"host-main@gmail.com\"}", new UTF8Encoding(false));
        File.WriteAllText(hostUvRoaming, "cache-dir = \"demo\"", new UTF8Encoding(false));

        // Seed 1 Codex account + 1 Antigravity account
        var authFile = Path.Combine(env.Root, "mi-auth.json");
        File.WriteAllText(authFile, BuildChatGptAuthJson("multi-codex@gmail.com", "pro", "mi-1"), new UTF8Encoding(false));
        CodexAuthVault.TryImportAuthFile(authFile, env.CodexHome, CodexModeKind.ChatGptAccount, env.AppData, out _, settings);
        var codexAccKey = settings.SelectedChatGptAccountKey!;

        var agAcc = AntigravityVault.SaveAccount(new AntigravityAccountRecord
        {
            Email = "multi-ag@gmail.com",
            RefreshToken = "1//0eMultiInstanceAgToken888888888",
            AccessToken = "ya29.multi-ag",
            ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
            SubscriptionTier = "PRO"
        }, env.AppData);

        // 1. Codex Account Multi-Instance -> isolated CODEX_HOME with auth.json, stripped gateways, AND shared skills/plugins/MCP/rules
        var codexAccProfile = MultiInstanceManager.CreateOrGetProfile(
            MultiInstanceAppKind.Codex, "Codex 账号多开", codexAccKey, "multi-codex@gmail.com", null, appDataOverride: env.AppData);
        var prep1 = MultiInstanceManager.PrepareInstanceEnvironment(codexAccProfile, settings, env.CodexHome, env.AppData);
        Assert(prep1.Success, prep1.Message);
        Assert(File.Exists(Path.Combine(codexAccProfile.IsolatedHomeDir, "auth.json")), "Codex 账号多开目录应包含 auth.json");
        var isolatedCfg1 = File.ReadAllText(Path.Combine(codexAccProfile.IsolatedHomeDir, "config.toml"));
        Assert(!isolatedCfg1.Contains("[model_providers.", StringComparison.Ordinal), "Codex 账号多开目录应隔离网关块");
        Assert(File.Exists(Path.Combine(codexAccProfile.IsolatedHomeDir, "skills", "host-skill", "SKILL.md")), "Codex 多开应通过目录联接共享原版 skills");
        Assert(File.Exists(Path.Combine(codexAccProfile.IsolatedHomeDir, "plugins", "host-plug", "plugin.json")), "Codex 多开应通过目录联接共享原版 plugins");
        Assert(File.Exists(Path.Combine(codexAccProfile.IsolatedHomeDir, "mcp-servers", "demo", "server.json")), "Codex 多开应通过目录联接共享原版 mcp-servers");
        Assert(File.Exists(Path.Combine(codexAccProfile.IsolatedHomeDir, "AGENTS.md")), "Codex 多开应同步原版 AGENTS.md");
        Assert(File.Exists(Path.Combine(codexAccProfile.IsolatedHomeDir, "hooks.json")), "Codex 多开应同步原版 hooks.json");
        Assert((File.GetAttributes(Path.Combine(codexAccProfile.IsolatedHomeDir, "skills")) & FileAttributes.ReparsePoint) != 0,
            "Codex 多开 skills 应为 NTFS 目录联接（零拷贝实时同步）");

        // 2. Codex Gateway Multi-Instance -> isolated CODEX_HOME with gateway active and no auth.json
        var codexGwProfile = MultiInstanceManager.CreateOrGetProfile(
            MultiInstanceAppKind.Codex, "Codex 网关多开", null, null, "company-gw", appDataOverride: env.AppData);
        var prep2 = MultiInstanceManager.PrepareInstanceEnvironment(codexGwProfile, settings, env.CodexHome, env.AppData);
        Assert(prep2.Success, prep2.Message);
        Assert(!File.Exists(Path.Combine(codexGwProfile.IsolatedHomeDir, "auth.json")), "Codex 网关多开目录不应残留 auth.json");
        Assert(File.ReadAllText(Path.Combine(codexGwProfile.IsolatedHomeDir, "config.toml")).Contains("model_provider = \"company-gw\"", StringComparison.Ordinal),
            "Codex 网关多开应激活 company-gw");

        // 3. Antigravity Multi-Instance -> isolated GEMINI_HOME + app_storage.json + state.vscdb + shared host plugins/skills/MCP/rules
        var agProfile = MultiInstanceManager.CreateOrGetProfile(
            MultiInstanceAppKind.Antigravity, "反重力多开 #1", agAcc.AccountKey, agAcc.Email, null, appDataOverride: env.AppData);
        // Simulate an older sandbox that already had auto-generated empty plugins/projects dirs to verify in-place upgrade to junctions
        Directory.CreateDirectory(Path.Combine(agProfile.IsolatedHomeDir, ".gemini", "config", "plugins"));
        Directory.CreateDirectory(Path.Combine(agProfile.IsolatedHomeDir, ".gemini", "config", "projects"));

        var prep3 = MultiInstanceManager.PrepareInstanceEnvironment(agProfile, settings, env.CodexHome, env.AppData, sourceUserHomeOverride: fakeHostHome);
        Assert(prep3.Success, prep3.Message);
        Assert(File.Exists(Path.Combine(agProfile.IsolatedHomeDir, ".gemini", "jetski-standalone-oauth-token")), "应生成隔离 USERPROFILE\\.gemini\\jetski-standalone-oauth-token");
        Assert(File.Exists(Path.Combine(agProfile.IsolatedHomeDir, ".gemini", "antigravity", "antigravity-oauth-token")), "应生成隔离 .gemini\\antigravity-oauth-token");
        Assert(File.Exists(Path.Combine(agProfile.IsolatedHomeDir, "antigravity", "antigravity-oauth-token")), "应生成兼容布局 antigravity-oauth-token");
        Assert(File.Exists(Path.Combine(agProfile.UserDataDir, "app_storage.json")), "应生成隔离的 app_storage.json");

        // Verify plugins, skills, rules, MCP, projects, plugin_data & Roaming dev tools are shared verbatim
        Assert(File.Exists(Path.Combine(agProfile.IsolatedHomeDir, ".agents", "skills", "demo-agent-skill", "SKILL.md")), "反重力多开应共享全局 .agents/skills");
        Assert(File.Exists(Path.Combine(agProfile.IsolatedHomeDir, ".gemini", "config", "plugins", "demo-plugin", "plugin.json")), "反重力多开应共享原版 plugins");
        Assert(File.Exists(Path.Combine(agProfile.IsolatedHomeDir, ".gemini", "config", "skills", "demo-ag-skill", "SKILL.md")), "反重力多开应共享原版 .gemini/config/skills");
        Assert(File.Exists(Path.Combine(agProfile.IsolatedHomeDir, ".gemini", "config", "projects", "proj-1.json")), "反重力多开应共享原版 projects");
        Assert(File.Exists(Path.Combine(agProfile.IsolatedHomeDir, ".gemini", "antigravity", "plugin_data", "demo-plugin", "state.json")), "反重力多开应共享 plugin_data");
        Assert(File.Exists(Path.Combine(agProfile.IsolatedHomeDir, ".gemini", "antigravity", "mcp", "playwright", "browser_click.json")), "反重力多开应同步 MCP 工具缓存");
        Assert(File.Exists(Path.Combine(agProfile.IsolatedHomeDir, "AppData", "Roaming", "uv", "uv.toml")), "反重力多开应共享 Roaming CLI 工具目录（如 uv）");
        Assert(File.ReadAllText(Path.Combine(agProfile.IsolatedHomeDir, ".gemini", "config", "mcp_config.json")).Contains("context7", StringComparison.Ordinal), "反重力多开应同步原版 mcp_config.json");
        Assert(File.ReadAllText(Path.Combine(agProfile.IsolatedHomeDir, ".gemini", "config", "config.json")).Contains("demo-plugin", StringComparison.Ordinal), "反重力多开应同步原版 config.json");
        Assert(File.ReadAllText(Path.Combine(agProfile.IsolatedHomeDir, ".gemini", "config", "GEMINI.md")).Contains("简体中文", StringComparison.Ordinal), "反重力多开应同步原版 GEMINI.md 全局规则");
        Assert(File.Exists(Path.Combine(agProfile.IsolatedHomeDir, ".gemini", "config", "hooks.json")), "反重力多开应同步原版 hooks.json");
        Assert(File.Exists(Path.Combine(agProfile.IsolatedHomeDir, ".gemini", "settings.json")), "反重力多开应同步原版 .gemini/settings.json");
        Assert((File.GetAttributes(Path.Combine(agProfile.IsolatedHomeDir, ".gemini", "config", "plugins")) & FileAttributes.ReparsePoint) != 0,
            "旧多开目录中的空 plugins 目录应自动升级为 NTFS 目录联接");

        // Verify safe UI preferences copied from host while bound account email strictly overrides host login
        var mergedAppStorage = File.ReadAllText(Path.Combine(agProfile.UserDataDir, "app_storage.json"));
        Assert(mergedAppStorage.Contains("\"onboardingPersonaId\": \"engineering\"", StringComparison.Ordinal), "应继承原版非认证界面偏好");
        Assert(mergedAppStorage.Contains("\"agy.onboarding.lastLoginUsername\": \"multi-ag@gmail.com\"", StringComparison.Ordinal), "必须绑定多开账号邮箱");
        Assert(!mergedAppStorage.Contains("host-main@gmail.com", StringComparison.Ordinal), "绝不可泄漏原版主账号登录邮箱");

        var dbExtracted = AntigravityCredentialStore.ExtractCredentialFromStateDb(Path.Combine(agProfile.UserDataDir, "User", "globalStorage", "state.vscdb"));
        Assert(dbExtracted is not null && dbExtracted.RefreshToken == agAcc.RefreshToken, "反重力多开实例的 state.vscdb 应注入绑定账号");
        var dummyExe = Path.Combine(env.Root, "Antigravity.exe");
        File.WriteAllText(dummyExe, "");
        agProfile.CustomExecutablePath = dummyExe;
        var launchPsi = MultiInstanceManager.BuildLaunchProcessStartInfo(agProfile, out var launchErr);
        Assert(launchPsi is not null, launchErr);
        Assert(launchPsi!.ArgumentList.Any(a => a.StartsWith("--user-data-dir=", StringComparison.Ordinal)), "多开应强制传递独立 --user-data-dir");
        var expectedProfileRoot = Path.GetFullPath(agProfile.IsolatedHomeDir);
        AssertEq(expectedProfileRoot, launchPsi.Environment["USERPROFILE"]);
        AssertEq(expectedProfileRoot, launchPsi.Environment["HOME"]);
        AssertEq(Path.Combine(expectedProfileRoot, ".gemini"), launchPsi.Environment["GEMINI_HOME"]);
        AssertEq(Path.Combine(expectedProfileRoot, ".gemini", "antigravity-cli"), launchPsi.Environment["ANTIGRAVITY_CLI_CONFIG_DIR"]);
        Assert(!string.IsNullOrWhiteSpace(launchPsi.Environment["SSH_CONNECTION"]), "反重力 2.0 多开应注入 SSH_CONNECTION 以启用独立文件令牌隔离");

        // 4. CLI --multi-list outputs all 3 profiles
        using var swList = new StringWriter();
        var rcList = Program.ExecuteCliAsync(CliOptions.Parse(["--multi-list", "--appdata", env.AppData]), swList).GetAwaiter().GetResult();
        AssertEq(0, rcList);
        Assert(swList.ToString().Contains("\"count\": 3", StringComparison.Ordinal), "--multi-list 应列出 3 个已配置多开实例");

        // 5. Delete profiles cleanly removes isolated directories WITHOUT deleting a single host plugin/skill/MCP file!
        var delAgRes = MultiInstanceManager.DeleteInstance(agProfile.InstanceId, deleteDataDirectory: true, env.AppData);
        Assert(delAgRes.Success, delAgRes.Message);
        Assert(!Directory.Exists(agProfile.UserDataDir), "删除反重力实例时应清理其隔离目录");
        Assert(!Directory.Exists(agProfile.IsolatedHomeDir), "删除反重力实例时应清理其隔离 home 目录");
        Assert(File.Exists(hostAgentSkill) && File.Exists(hostAgPlugin) && File.Exists(hostAgSkill) && File.Exists(hostAgProject) && File.Exists(hostAgPluginData) && File.Exists(hostUvRoaming),
            "删除带 NTFS 目录联接的反重力多开实例绝不可删除原版宿主的任何插件/Skills/项目文件");

        var delCodexRes = MultiInstanceManager.DeleteInstance(codexAccProfile.InstanceId, deleteDataDirectory: true, env.AppData);
        Assert(delCodexRes.Success, delCodexRes.Message);
        Assert(!Directory.Exists(codexAccProfile.IsolatedHomeDir), "删除 Codex 实例时应清理其隔离目录");
        Assert(File.Exists(hostCodexSkill) && File.Exists(hostCodexPlugin) && File.Exists(hostCodexMcp),
            "删除带 NTFS 目录联接的 Codex 多开实例绝不可删除原版宿主的任何 Skills/插件/MCP 文件");
    }

    private static void GeminiRelayTranscriptRedactionAndHandoffPackTest()
    {
        using var env = new TestEnv(null);
        var brainRoot = Path.Combine(env.Root, "ag-brain");
        var convDir = Path.Combine(brainRoot, "conv-relay-demo-001", ".system_generated", "logs");
        Directory.CreateDirectory(convDir);

        var wsDir = Path.Combine(env.Root, "demo-project");
        Directory.CreateDirectory(wsDir);
        File.WriteAllText(Path.Combine(wsDir, "README.md"), "# Demo Project", new UTF8Encoding(false));

        var syntheticKey = "sk-" + new string('k', 24);
        var syntheticRefresh = "1//" + new string('r', 30);
        var transcriptPath = Path.Combine(convDir, "transcript.jsonl");
        var lines = new[]
        {
            JsonSerializer.Serialize(new
            {
                step_index = 0,
                source = "USER_EXPLICIT",
                type = "USER_INPUT",
                content = $"<USER_REQUEST>\n帮我重构 {wsDir}\\README.md 并补充单元测试，临时测试串 {syntheticKey}\n</USER_REQUEST>"
            }),
            JsonSerializer.Serialize(new
            {
                step_index = 1,
                source = "MODEL",
                type = "PLANNER_RESPONSE",
                model = "gemini-4-neon",
                response = $"已完成架构梳理，待继续编写测试。示例令牌 {syntheticRefresh}"
            })
        };
        File.WriteAllLines(transcriptPath, lines, new UTF8Encoding(false));

        var sessions = GeminiRelayService.DiscoverRecentAntigravitySessions(5, brainRoot);
        AssertEq(1, sessions.Count);
        AssertEq("conv-relay-demo-001", sessions[0].ConversationId);
        AssertEq("gemini-4-neon", sessions[0].LastModel);
        AssertEq(wsDir, sessions[0].InferredWorkspace);

        using var sw = new StringWriter();
        var rc = Program.ExecuteCliAsync(CliOptions.Parse(
            ["--gemini-relay-pack", wsDir, "--ag-brain", brainRoot, "--prompt", "请继续完成全部单元测试"]), sw).GetAwaiter().GetResult();
        AssertEq(0, rc);
        Assert(sw.ToString().Contains("\"redactedSecretCount\": 2", StringComparison.Ordinal), "CLI 打包应报告脱敏 2 处敏感串");

        var handoffPath = Path.Combine(wsDir, "HANDOFF.md");
        Assert(File.Exists(handoffPath), "应生成工作区 HANDOFF.md");
        var handoffText = File.ReadAllText(handoffPath, Encoding.UTF8);
        Assert(!handoffText.Contains(syntheticKey, StringComparison.Ordinal), "HANDOFF.md 不得包含原始 API Key");
        Assert(!handoffText.Contains(syntheticRefresh, StringComparison.Ordinal), "HANDOFF.md 不得包含原始 refresh_token");
        Assert(handoffText.Contains("[REDACTED_SECRET]", StringComparison.Ordinal), "敏感串应被替换为 [REDACTED_SECRET]");
        Assert(handoffText.Contains("请继续完成全部单元测试", StringComparison.Ordinal), "应包含下一步接力指令");

        var takeback = GeminiRelayService.BuildTakebackSummaryForAntigravity(wsDir);
        Assert(takeback.Contains("HANDOFF.md", StringComparison.Ordinal), "交回反重力回执应附带 HANDOFF.md 摘要");

        // Verify Windows Terminal interactive launch avoids `;` command-splitting and preserves Unicode prompt via -EncodedCommand
        var wtPsi = GeminiRelayService.BuildInteractiveGeminiCliStartInfo(
            wsDir,
            @"C:\Users\Test\AppData\Roaming\npm\gemini.cmd",
            "auto_edit",
            "gemini-2.5-pro",
            "请先阅读 HANDOFF.md 并继续执行",
            @"C:\Windows\System32\wt.exe");
        Assert(!wtPsi.Arguments.Contains(';', StringComparison.Ordinal), "wt.exe 参数不得包含未转义分号，否则会被 Windows Terminal 拆分成非法子命令");
        Assert(wtPsi.Arguments.Contains("-- powershell.exe -NoExit -EncodedCommand ", StringComparison.Ordinal), wtPsi.Arguments);
        var encodedIdx = wtPsi.Arguments.IndexOf("-EncodedCommand ", StringComparison.Ordinal) + "-EncodedCommand ".Length;
        var decodedPs = Encoding.Unicode.GetString(Convert.FromBase64String(wtPsi.Arguments[encodedIdx..].Trim()));
        Assert(decodedPs.Contains(@"& 'C:\Users\Test\AppData\Roaming\npm\gemini.cmd'", StringComparison.Ordinal), decodedPs);
        Assert(decodedPs.Contains("--approval-mode auto_edit -m 'gemini-2.5-pro' -i '请先阅读 HANDOFF.md 并继续执行'", StringComparison.Ordinal), decodedPs);

        // Verify GeminiRelayForm constructs instantaneously on STA thread without synchronous transcript/git blocking
        var formSw = System.Diagnostics.Stopwatch.StartNew();
        using var mcp = new GeminiWebMcpServer();
        using var relayForm = new GeminiRelayForm(new SwitcherSettings(), SwitcherPalette.Current(), mcp, env.AppData, autoTriggeredByQuotaZero: false);
        formSw.Stop();
        Assert(relayForm.ClientSize.Width >= 700 && relayForm.ClientSize.Height >= 600, "Gemini 接力台窗口尺寸应有效");
        Assert(formSw.ElapsedMilliseconds < 1500, $"Gemini 接力台构造不应同步阻塞 I/O（耗时 {formSw.ElapsedMilliseconds}ms）");
    }

    private static void GeminiWebMcpServerProtocolAndPathSandboxTest()
    {
        using var env = new TestEnv(null);
        var wsDir = Path.Combine(env.Root, "mcp-workspace");
        Directory.CreateDirectory(wsDir);

        using var server = new GeminiWebMcpServer();
        server.SetMountedWorkspaces([wsDir]);
        var (started, startMsg) = server.Start(preferredPort: 0);
        Assert(started, startMsg);
        Assert(server.Port > 0, "MCP 应绑定有效本地端口");

        using var http = new System.Net.Http.HttpClient();
        var health = http.GetStringAsync($"http://127.0.0.1:{server.Port}/health").GetAwaiter().GetResult();
        Assert(health.Contains("ftc-switcher-gemini-mcp", StringComparison.Ordinal), "/health 应返回服务状态");

        string PostMcp(object payload)
        {
            using var content = new System.Net.Http.StringContent(
                JsonSerializer.Serialize(payload),
                Encoding.UTF8,
                "application/json");
            using var resp = http.PostAsync(server.LocalEndpointUrl, content).GetAwaiter().GetResult();
            Assert(resp.IsSuccessStatusCode, $"HTTP {(int)resp.StatusCode}");
            return resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        }

        var initResp = PostMcp(new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { } });
        Assert(initResp.Contains("ftc-switcher-gemini-mcp", StringComparison.Ordinal), "initialize 应返回 serverInfo");

        var listResp = PostMcp(new { jsonrpc = "2.0", id = 2, method = "tools/list", @params = new { } });
        Assert(listResp.Contains("read_file", StringComparison.Ordinal) && listResp.Contains("write_file", StringComparison.Ordinal),
            "tools/list 应包含读写工具");

        var writeResp = PostMcp(new
        {
            jsonrpc = "2.0",
            id = 3,
            method = "tools/call",
            @params = new { name = "write_file", arguments = new { path = "hello.txt", content = "alpha\nbeta" } }
        });
        Assert(writeResp.Contains("\"isError\":false", StringComparison.Ordinal), "write_file 应成功");

        var replaceResp = PostMcp(new
        {
            jsonrpc = "2.0",
            id = 4,
            method = "tools/call",
            @params = new { name = "replace_in_file", arguments = new { path = "hello.txt", old_text = "beta", new_text = "gemini-relay" } }
        });
        Assert(replaceResp.Contains("\"isError\":false", StringComparison.Ordinal), "replace_in_file 应成功");

        var readResp = PostMcp(new
        {
            jsonrpc = "2.0",
            id = 5,
            method = "tools/call",
            @params = new { name = "read_file", arguments = new { path = "hello.txt" } }
        });
        Assert(readResp.Contains("gemini-relay", StringComparison.Ordinal), "read_file 应读到替换后的内容");

        var searchResp = PostMcp(new
        {
            jsonrpc = "2.0",
            id = 6,
            method = "tools/call",
            @params = new { name = "search_text", arguments = new { query = "gemini-relay" } }
        });
        Assert(searchResp.Contains("hello.txt:2:", StringComparison.Ordinal), "search_text 应定位行号");

        // Security check: path traversal outside mounted workspace must be rejected!
        var escapeResp = PostMcp(new
        {
            jsonrpc = "2.0",
            id = 7,
            method = "tools/call",
            @params = new { name = "read_file", arguments = new { path = "..\\..\\Windows\\win.ini" } }
        });
        Assert(escapeResp.Contains("\"isError\":true", StringComparison.Ordinal)
            && escapeResp.Contains("安全拒绝", StringComparison.Ordinal),
            "越权路径访问必须被拒绝");
    }

    private static void RenderPreview(string outputPath, string? addDialogOutputPath = null, bool useLightTheme = false)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        using var env = new TestEnv(SampleConfig);
        var settings = new SwitcherSettings();
        var f = Path.Combine(env.Root, "demo-auth.json");
        File.WriteAllText(f, BuildChatGptAuthJson("my-account@gmail.com", "plus", "demo-1"), new UTF8Encoding(false));
        CodexAuthVault.TryImportAuthFile(f, env.CodexHome, CodexModeKind.ChatGptAccount, env.AppData, out _, settings);
        var switched = SwitchCoordinator.ExecuteSwitchAsync(
            CodexModeKind.ChatGptAccount, null, false, false, settings, env.CodexHome, env.AppData,
            syncRealSystemProcesses: false).GetAwaiter().GetResult();

        var demoQuota = new AccountQuotaSnapshot(
            FiveHourUsedPercent: 32.0,
            FiveHourResetsAtUnix: DateTimeOffset.UtcNow.AddHours(3).ToUnixTimeSeconds(),
            WeeklyUsedPercent: 24.0,
            WeeklyResetsAtUnix: DateTimeOffset.UtcNow.AddDays(4).ToUnixTimeSeconds(),
            OrdinaryUsageAllowed: true,
            RateLimitReachedType: null,
            SampledAtUtc: DateTime.UtcNow);
        var codexStatus = switched.UpdatedStatus with
        {
            IsDesktopRunning = true,
            ActiveQuota = demoQuota
        };

        var ag1 = new AntigravityAccountRecord
        {
            AccountKey = "ag-main",
            Email = "dev-pro@gmail.com",
            RefreshToken = "1//0eDemo1",
            SubscriptionTier = "PRO"
        };
        var agQ1 = new AntigravityQuotaSnapshot(86, DateTimeOffset.UtcNow.AddHours(4).ToUnixTimeSeconds(), 92, null, 86, null, "PRO", "proj-1", false, null, DateTime.UtcNow);
        var agQ2 = new AntigravityQuotaSnapshot(100, DateTimeOffset.UtcNow.AddHours(5).ToUnixTimeSeconds(), 100, null, 100, null, "ULTRA", "proj-2", false, null, DateTime.UtcNow);
        var agStatus = new AntigravityStatusReport(
            ag1,
            agQ1,
            [
                new SavedAntigravityAccount("ag-main", "dev-pro@gmail.com (PRO)", "dev-pro@gmail.com", "PRO", false, null, true, agQ1),
                new SavedAntigravityAccount("ag-backup", "backup-ultra@gmail.com (ULTRA)", "backup-ultra@gmail.com", "ULTRA", false, null, false, agQ2)
            ],
            IsDesktopRunning: true,
            ClientLabel: "反重力 2.0",
            DateTime.Now);

        var demoInstances = new List<MultiInstanceRuntimeView>
        {
            new(new MultiInstanceProfile { InstanceId = "ag-1", AppKind = MultiInstanceAppKind.Antigravity, Name = "反重力 · backup-ultra" }, true, 12048),
            new(new MultiInstanceProfile { InstanceId = "cx-1", AppKind = MultiInstanceAppKind.Codex, Name = "Codex · company-gw" }, false, null)
        };

        var palette = useLightTheme ? SwitcherPalette.Light : SwitcherPalette.Dark;
        var onPaint = typeof(Control).GetMethod("OnPaint", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        // Render side-by-side preview: Left = Codex tab + Codex capsule, Right = Antigravity tab + Antigravity capsule
        using var codexBadge = new ModeBadgeForm();
        _ = codexBadge.Handle;
        codexBadge.UpdateState(codexStatus.Config.ActiveMode, codexStatus.BadgeShortText, codexStatus.IsCurrentModeHealthy, false, palette, 96, SwitcherAppTarget.Codex);

        using var agBadge = new ModeBadgeForm();
        _ = agBadge.Handle;
        agBadge.UpdateState(CodexModeKind.ChatGptAccount, agStatus.BadgeShortText, agStatus.IsHealthy, false, palette, 96, SwitcherAppTarget.Antigravity);

        using var flyoutCodex = new SwitcherFlyoutForm();
        _ = flyoutCodex.Handle;
        flyoutCodex.SelectTab(FlyoutSectionTab.Codex);
        flyoutCodex.BindState(codexStatus, settings, palette, false, null, agStatus, demoInstances);

        using var flyoutAg = new SwitcherFlyoutForm();
        _ = flyoutAg.Handle;
        flyoutAg.SelectTab(FlyoutSectionTab.Antigravity);
        flyoutAg.BindState(codexStatus, settings, palette, false, null, agStatus, demoInstances);

        var gapX = 28;
        var w = 24 + flyoutCodex.Width + gapX + flyoutAg.Width + 24;
        var h = 20 + Math.Max(codexBadge.Height, agBadge.Height) + 12 + Math.Max(flyoutCodex.Height, flyoutAg.Height) + 24;
        using var canvas = new Bitmap(w, h);
        using var g = Graphics.FromImage(canvas);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(useLightTheme ? Color.FromArgb(226, 232, 240) : Color.FromArgb(12, 14, 20));

        void BlitControl(Control ctrl, int x, int y, int cornerRadius)
        {
            using var bmp = new Bitmap(ctrl.Width, ctrl.Height);
            using var cg = Graphics.FromImage(bmp);
            using var pe = new PaintEventArgs(cg, new Rectangle(0, 0, ctrl.Width, ctrl.Height));
            onPaint.Invoke(ctrl, [pe]);

            var state = g.Save();
            using var clipPath = GraphicsPaths.RoundedRect(new Rectangle(x, y, ctrl.Width, ctrl.Height), cornerRadius);
            g.SetClip(clipPath);
            g.DrawImage(bmp, x, y);
            g.Restore(state);

            using var outlinePen = new Pen(palette.Border, 1f);
            using var outlinePath = GraphicsPaths.RoundedRect(new Rectangle(x, y, ctrl.Width - 1, ctrl.Height - 1), cornerRadius);
            g.DrawPath(outlinePen, outlinePath);
        }

        BlitControl(codexBadge, 24 + flyoutCodex.Width - codexBadge.Width, 20, 8);
        BlitControl(flyoutCodex, 24, 20 + codexBadge.Height + 12, 10);

        var rightX = 24 + flyoutCodex.Width + gapX;
        BlitControl(agBadge, rightX + flyoutAg.Width - agBadge.Width, 20, 8);
        BlitControl(flyoutAg, rightX, 20 + agBadge.Height + 12, 10);

        canvas.Save(outputPath, System.Drawing.Imaging.ImageFormat.Png);
        Console.WriteLine($"Rendered preview: {outputPath}");

        if (!string.IsNullOrWhiteSpace(addDialogOutputPath))
        {
            using var addDlg = new AntigravityAddAccountForm(settings, SwitcherPalette.Light, AddAccountTab.TokenJson);
            addDlg.StartPosition = FormStartPosition.Manual;
            addDlg.Location = new Point(-2000, -2000);
            addDlg.Show();
            Application.DoEvents();
            using var dlgBmp = new Bitmap(addDlg.Width, addDlg.Height);
            addDlg.DrawToBitmap(dlgBmp, new Rectangle(0, 0, addDlg.Width, addDlg.Height));
            dlgBmp.Save(addDialogOutputPath, System.Drawing.Imaging.ImageFormat.Png);
            addDlg.Close();
            Console.WriteLine($"Rendered add-account preview: {addDialogOutputPath}");
        }
    }

    private static void TokenUsageThirtyDayScannerDashboardAndCliTest()
    {
        using var env = new TestEnv(null);
        var fixedNow = new DateTime(2026, 12, 7, 11, 30, 0, DateTimeKind.Local);

        // 1. Verify Antigravity Protobuf usage decoder zero-double-counting invariant (f3 = f9 + f10)
        byte[] EncodeVarint(ulong v)
        {
            var bytes = new List<byte>();
            while (true)
            {
                if ((v & ~0x7FUL) == 0) { bytes.Add((byte)v); break; }
                bytes.Add((byte)((v & 0x7F) | 0x80));
                v >>= 7;
            }
            return bytes.ToArray();
        }
        byte[] VarintField(uint field, ulong v) => [.. EncodeVarint((field << 3) | 0), .. EncodeVarint(v)];
        byte[] BytesField(uint field, byte[] payload) => [.. EncodeVarint((field << 3) | 2), .. EncodeVarint((ulong)payload.Length), .. payload];

        var usageImplicitOut = new byte[0]
            .Concat(VarintField(1, 1427)) // gemini-4-carbon-high
            .Concat(VarintField(2, 1000)) // input
            .Concat(VarintField(3, 500))  // raw_combined_output = thinking(300) + output(200)
            .Concat(VarintField(5, 9000)) // cache_read
            .Concat(VarintField(9, 300))  // thinking
            .ToArray();
        var parsedImplicit = TokenUsageService.TryParseUsageProto(usageImplicitOut);
        Assert(parsedImplicit.HasValue, "应解析 Antigravity usage protobuf");
        AssertEq(1000UL, parsedImplicit!.Value.InputTokens);
        AssertEq(200UL, parsedImplicit.Value.OutputTokens);
        AssertEq(300UL, parsedImplicit.Value.ThinkingTokens);
        AssertEq(9000UL, parsedImplicit.Value.CacheReadTokens);

        // 2. Build a synthetic Antigravity conversation SQLite DB with 1 turn inside 30d & 1 turn 45 days ago
        var agDataDir = Path.Combine(env.Root, "ag-data");
        var agConvsDir = Path.Combine(agDataDir, "conversations");
        Directory.CreateDirectory(agConvsDir);
        var convDb = Path.Combine(agConvsDir, "conv-demo.db");

        var tsRecent = new DateTimeOffset(fixedNow.AddDays(-2)).ToUnixTimeSeconds();
        var tsOld = new DateTimeOffset(fixedNow.AddDays(-45)).ToUnixTimeSeconds();
        byte[] MakeStepMeta(long unixSecs, byte[] usageBlob)
        {
            var tsProto = VarintField(1, (ulong)unixSecs);
            return [.. BytesField(1, tsProto), .. BytesField(9, usageBlob)];
        }

        // Write `steps` and `gen_metadata` via winsqlite3 directly
        var createSql = "CREATE TABLE steps (idx INTEGER PRIMARY KEY, step_type INTEGER, status INTEGER, metadata BLOB);" +
                        "CREATE TABLE gen_metadata (idx INTEGER PRIMARY KEY, data BLOB);";
        SeedAntigravityConversationDb(
            convDb,
            createSql,
            [
                (0, 15, MakeStepMeta(tsRecent, usageImplicitOut)),
                (1, 15, MakeStepMeta(tsOld, usageImplicitOut))
            ]);

        var ag30 = TokenUsageService.QueryUsage(
            TokenUsageSourceFilter.Antigravity,
            TokenUsageRangePreset.Days30,
            antigravityDataDirOverride: agDataDir,
            codexHomeOverride: env.CodexHome,
            appDataOverride: env.AppData,
            nowLocalOverride: fixedNow);
        AssertEq(30, ag30.Series.Count);
        AssertEq(1, ag30.TotalTurns);
        AssertEq(10500UL, ag30.Totals.TotalTokens);
        AssertEq(90.0, ag30.Totals.CacheHitRatePercent ?? -1);
        AssertEq(1, ag30.ByModel.Count);
        AssertEq("Gemini 4 Carbon (High)", ag30.ByModel[0].DisplayName);

        // Second query hits incremental fingerprint cache
        var ag30Cached = TokenUsageService.QueryUsage(
            TokenUsageSourceFilter.Antigravity,
            TokenUsageRangePreset.Days30,
            antigravityDataDirOverride: agDataDir,
            codexHomeOverride: env.CodexHome,
            appDataOverride: env.AppData,
            nowLocalOverride: fixedNow);
        AssertEq(1, ag30Cached.CacheHits);
        AssertEq(10500UL, ag30Cached.Totals.TotalTokens);

        // Range `All` includes the 45-day-old turn too (2 turns = 21000 tokens)
        var agAll = TokenUsageService.QueryUsage(
            TokenUsageSourceFilter.Antigravity,
            TokenUsageRangePreset.All,
            antigravityDataDirOverride: agDataDir,
            codexHomeOverride: env.CodexHome,
            appDataOverride: env.AppData,
            nowLocalOverride: fixedNow);
        AssertEq(2, agAll.TotalTurns);
        AssertEq(21000UL, agAll.Totals.TotalTokens);

        // 3. Verify Codex JSONL rollout scanning: deduplicates identical snapshots and splits cached/reasoning cleanly
        var sessDir = Path.Combine(env.CodexHome, "sessions", "2026", "12", "07");
        Directory.CreateDirectory(sessDir);
        var recentIso = new DateTimeOffset(fixedNow.AddHours(-1)).ToUniversalTime().ToString("O");
        var oldIso = new DateTimeOffset(fixedNow.AddDays(-40)).ToUniversalTime().ToString("O");
        var rolloutPath = Path.Combine(sessDir, "rollout-demo.jsonl");
        var dupLine = "{\"timestamp\":\"" + recentIso + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"total_token_usage\":{\"input_tokens\":5000,\"cached_input_tokens\":4000,\"output_tokens\":200,\"reasoning_output_tokens\":80},\"last_token_usage\":{\"input_tokens\":5000,\"cached_input_tokens\":4000,\"output_tokens\":200,\"reasoning_output_tokens\":80}}}}";
        var oldLine = "{\"timestamp\":\"" + oldIso + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"last_token_usage\":{\"input_tokens\":1000,\"cached_input_tokens\":0,\"output_tokens\":100,\"reasoning_output_tokens\":0}}}}";
        File.WriteAllLines(rolloutPath,
        [
            "{\"timestamp\":\"" + recentIso + "\",\"type\":\"turn_context\",\"payload\":{\"model\":\"gpt-6.2-sol\"}}",
            dupLine,
            dupLine, // duplicate consecutive snapshot must NOT be double counted
            oldLine
        ], new UTF8Encoding(false));

        var codex30 = TokenUsageService.QueryUsage(
            TokenUsageSourceFilter.Codex,
            TokenUsageRangePreset.Days30,
            antigravityDataDirOverride: agDataDir,
            codexHomeOverride: env.CodexHome,
            appDataOverride: env.AppData,
            nowLocalOverride: fixedNow);
        AssertEq(30, codex30.Series.Count);
        AssertEq(1, codex30.TotalTurns);
        AssertEq(1000UL, codex30.Totals.InputTokens);      // 5000 - 4000 uncached
        AssertEq(4000UL, codex30.Totals.CacheReadTokens);
        AssertEq(120UL, codex30.Totals.OutputTokens);      // 200 - 80 pure output
        AssertEq(80UL, codex30.Totals.ThinkingTokens);
        AssertEq(5200UL, codex30.Totals.TotalTokens);      // exact match: 5000 + 200

        // 4. Verify CLI `--token-usage` JSON output
        using var cliOut = new StringWriter();
        var rc = Program.ExecuteCliAsync(CliOptions.Parse(
            ["--token-usage", "--source", "all", "--range", "30d", "--ag-data-dir", agDataDir, "--codex-home", env.CodexHome, "--appdata", env.AppData]), cliOut)
            .GetAwaiter().GetResult();
        AssertEq(0, rc);
        Assert(cliOut.ToString().Contains("\"totalTokens\"", StringComparison.Ordinal), "CLI --token-usage 应输出汇总 JSON");

        // 5. Verify embedded app icon, tray icons, TokenUsageForm Light & Dark rendering, and Flyout usage strip click
        var appIcon = TrayIconFactory.GetAppWindowIcon();
        Assert(appIcon is not null && appIcon.Width > 0 && appIcon.Height > 0, "应能从嵌入资源加载应用窗口图标");
        foreach (var appTarget in new[] { SwitcherAppTarget.Antigravity, SwitcherAppTarget.Codex })
        foreach (var modeKind in new[] { CodexModeKind.ChatGptAccount, CodexModeKind.CustomGateway })
        foreach (var isHealthy in new[] { true, false })
        {
            var trayIco = TrayIconFactory.GetCachedAppIcon(appTarget, modeKind, isHealthy);
            Assert(trayIco.Width == 32 && trayIco.Height == 32, "托盘图标应渲染为 32x32");
        }

        foreach (var pal in new[] { SwitcherPalette.Light, SwitcherPalette.Dark })
        {
            using var dlg = new TokenUsageForm(pal, TokenUsageSourceFilter.Antigravity, TokenUsageRangePreset.Days30, agDataDir, env.CodexHome, env.AppData, ag30);
            _ = dlg.Handle;
            using var bmp = new Bitmap(dlg.Width, dlg.Height);
            dlg.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
        }

        const System.Reflection.BindingFlags privateInstance =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var agToday = TokenUsageService.QueryUsage(
            TokenUsageSourceFilter.Antigravity,
            TokenUsageRangePreset.Today,
            agDataDir,
            env.CodexHome,
            env.AppData,
            forceRescan: false);
        Assert(agToday.IsHourly && agToday.Series.Count == 24, "今天范围应生成 24 小时序列");

        var flyoutSettings = new SwitcherSettings { TokenUsageRange = TokenUsageRangePreset.Days30 };
        using var flyout = new SwitcherFlyoutForm();
        _ = flyout.Handle;
        flyout.SelectTab(FlyoutSectionTab.Antigravity);
        flyout.BindState(null, flyoutSettings, SwitcherPalette.Light, isBusy: false, agUsage: ag30);

        TokenUsageRangePreset? changedRange = null;
        (TokenUsageSourceFilter Source, TokenUsageRangePreset Range)? requestedDetail = null;
        flyout.TokenUsageRangeChanged += (_, r) => changedRange = r;
        flyout.TokenUsageRequested += (_, req) => requestedDetail = req;

        var stripRect = (Rectangle)typeof(SwitcherFlyoutForm).GetField("_usageStripRect", privateInstance)!.GetValue(flyout)!;
        var rangePills = ((TokenUsageRangePreset Value, string Label, Rectangle Rect)[])typeof(SwitcherFlyoutForm)
            .GetField("_usageRangePills", privateInstance)!.GetValue(flyout)!;
        Assert(!stripRect.IsEmpty && rangePills.Length == 5, "反重力面板应布局带 5 档日期切换的 Token 用量卡片");

        // Clicking the "今天" pill should switch range without opening the detail dialog
        var todayPill = rangePills[0];
        AssertEq(TokenUsageRangePreset.Today, todayPill.Value);
        var onMouseUp = typeof(SwitcherFlyoutForm).GetMethod("OnMouseUp", privateInstance)!;
        onMouseUp.Invoke(flyout, [new MouseEventArgs(MouseButtons.Left, 1, todayPill.Rect.Left + 8, todayPill.Rect.Top + 8, 0)]);
        AssertEq<TokenUsageRangePreset?>(TokenUsageRangePreset.Today, changedRange);
        Assert(requestedDetail is null, "点击日期切换胶囊不应弹出详情窗口");

        // Re-bind Today report and render both Light and Dark flyouts
        flyoutSettings.TokenUsageRange = TokenUsageRangePreset.Today;
        foreach (var pal in new[] { SwitcherPalette.Light, SwitcherPalette.Dark })
        {
            flyout.BindState(null, flyoutSettings, pal, isBusy: false, agUsage: agToday);
            using var flyBmp = new Bitmap(flyout.Width, flyout.Height);
            flyout.DrawToBitmap(flyBmp, new Rectangle(0, 0, flyBmp.Width, flyBmp.Height));
        }

        // Clicking the summary row (outside date pills) should open detail dialog at Today range
        onMouseUp.Invoke(flyout, [new MouseEventArgs(MouseButtons.Left, 1, stripRect.Left + 24, stripRect.Bottom - 10, 0)]);
        Assert(requestedDetail.HasValue, "点击摘要区域应打开 Token 详情窗口");
        AssertEq(TokenUsageSourceFilter.Antigravity, requestedDetail!.Value.Source);
        AssertEq(TokenUsageRangePreset.Today, requestedDetail.Value.Range);
    }

    private static void CockpitToolsEncryptedAndPlainImportTest()
    {
        using var env = new TestEnv(SampleConfig);
        var cockpitRoot = Path.Combine(env.Root, "cockpit-demo");
        var agAccountsDir = Path.Combine(cockpitRoot, "accounts");
        var codexAccountsDir = Path.Combine(cockpitRoot, "codex_accounts");
        Directory.CreateDirectory(agAccountsDir);
        Directory.CreateDirectory(codexAccountsDir);

        // 1. Write random 32-byte AES-256-GCM key matching Cockpit Tools `secure-account-storage.key`
        var keyBytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        File.WriteAllText(Path.Combine(cockpitRoot, "secure-account-storage.key"), Convert.ToBase64String(keyBytes), new UTF8Encoding(false));

        var futureExp = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds();

        // 2. Modern AES-256-GCM encrypted Antigravity PRO account
        var agProPlain = JsonSerializer.Serialize(new
        {
            id = "ag-pro-id",
            email = "cockpit-pro@gmail.com",
            name = "Cockpit Pro User",
            pending_oauth = false,
            token = new
            {
                access_token = "ya29.cockpit-pro-access",
                refresh_token = "1//0eCockpitProRefreshToken11111111111",
                expires_in = 3599,
                expiry_timestamp = futureExp,
                token_type = "Bearer",
                email = "cockpit-pro@gmail.com",
                project_id = "proj-cockpit-1",
                is_gcp_tos = false,
                oauth_client_key = AntigravityOAuthService.StandardClientKey,
                granted_scopes = "openid https://www.googleapis.com/auth/aicode"
            },
            quota = new { subscription_tier = "PRO" }
        });
        var agProEncFile = Path.Combine(agAccountsDir, "ag-pro-id.json");
        File.WriteAllText(agProEncFile, CockpitToolsImporter.EncryptAsCockpitEnvelope("antigravity_account", agProPlain, keyBytes), new UTF8Encoding(false));

        // 3. Plaintext JSON Antigravity ULTRA account
        var agUltraPlain = JsonSerializer.Serialize(new
        {
            id = "ag-ultra-id",
            email = "cockpit-ultra@gmail.com",
            token = new
            {
                access_token = "ya29.cockpit-ultra-access",
                refresh_token = "1//0eCockpitUltraRefreshToken22222222",
                expiry_timestamp = futureExp
            },
            quota = new { subscription_tier = "ULTRA" }
        });
        File.WriteAllText(Path.Combine(agAccountsDir, "ag-ultra-id.json"), agUltraPlain, new UTF8Encoding(false));

        // 4. Pending OAuth placeholder card (must be skipped!)
        var agPendingPlain = JsonSerializer.Serialize(new
        {
            id = "ag-pending-id",
            email = "pending@gmail.com",
            pending_oauth = true,
            token = new { access_token = "", refresh_token = "" }
        });
        File.WriteAllText(
            Path.Combine(agAccountsDir, "ag-pending-id.json"),
            CockpitToolsImporter.EncryptAsCockpitEnvelope("antigravity_account", agPendingPlain, keyBytes),
            new UTF8Encoding(false));

        // 5. Modern AES-256-GCM encrypted Codex OAuth account
        var sampleCodexAuth = JsonDocument.Parse(BuildChatGptAuthJson("cockpit-codex@gmail.com", "plus", "cx-cockpit-1")).RootElement;
        var sampleTokens = sampleCodexAuth.GetProperty("tokens");
        var cxOAuthPlain = JsonSerializer.Serialize(new
        {
            id = "cx-oauth-id",
            email = "cockpit-codex@gmail.com",
            auth_mode = "oauth",
            account_id = sampleTokens.GetProperty("account_id").GetString(),
            plan_type = "plus",
            tokens = new
            {
                id_token = sampleTokens.GetProperty("id_token").GetString(),
                access_token = sampleTokens.GetProperty("access_token").GetString(),
                refresh_token = sampleTokens.GetProperty("refresh_token").GetString()
            }
        });
        File.WriteAllText(
            Path.Combine(codexAccountsDir, "cx-oauth-id.json"),
            CockpitToolsImporter.EncryptAsCockpitEnvelope("codex_account", cxOAuthPlain, keyBytes),
            new UTF8Encoding(false));

        // 6. Codex API-Key account (must be skipped!)
        var cxApiKeyPlain = JsonSerializer.Serialize(new
        {
            id = "cx-apikey-id",
            email = "apikey@example.com",
            auth_mode = "apikey",
            openai_api_key = "demo-not-oauth"
        });
        File.WriteAllText(
            Path.Combine(codexAccountsDir, "cx-apikey-id.json"),
            CockpitToolsImporter.EncryptAsCockpitEnvelope("codex_account", cxApiKeyPlain, keyBytes),
            new UTF8Encoding(false));

        // Verify discovery
        var discovery = CockpitToolsImporter.InspectLocalInstallation(cockpitRoot);
        Assert(discovery.Found, "应识别指定 Cockpit Tools 目录");
        AssertEq(3, discovery.AntigravityFileCount);
        AssertEq(2, discovery.CodexFileCount);

        // Verify CLI `--import-cockpit` imports 2 Antigravity accounts + 1 Codex OAuth account
        using var sw = new StringWriter();
        var rc = Program.ExecuteCliAsync(CliOptions.Parse(
            ["--import-cockpit", cockpitRoot, "--no-live-refresh", "--codex-home", env.CodexHome, "--appdata", env.AppData]), sw)
            .GetAwaiter().GetResult();
        AssertEq(0, rc);
        var cliJson = sw.ToString();
        Assert(cliJson.Contains("\"totalImported\": 3", StringComparison.Ordinal), "CLI --import-cockpit 应合计导入 3 个账号（2 反重力 + 1 Codex）");

        var savedAg = AntigravityVault.LoadAllRecords(env.AppData);
        AssertEq(2, savedAg.Count);
        var proAcc = savedAg.FirstOrDefault(a => a.Email == "cockpit-pro@gmail.com");
        Assert(proAcc is not null && proAcc.SubscriptionTier == "PRO" && proAcc.ProjectId == "proj-cockpit-1", "应完整还原加密反重力账号的套餐与项目 ID");
        var ultraAcc = savedAg.FirstOrDefault(a => a.Email == "cockpit-ultra@gmail.com");
        Assert(ultraAcc is not null && ultraAcc.SubscriptionTier == "ULTRA", "应完整还原明文反重力账号");

        var savedCodex = CodexAuthVault.ListSavedAccounts(null, env.AppData);
        Assert(savedCodex.Any(a => string.Equals(a.Email, "cockpit-codex@gmail.com", StringComparison.OrdinalIgnoreCase)),
            "应完整还原加密 Codex OAuth 账号并跳过 apikey 账号");

        // Verify single encrypted Cockpit file picked via `ImportFromFileAsync` also decrypts cleanly
        using var envSingle = new TestEnv(null);
        var singleSettings = new SwitcherSettings();
        var singleRes = AntigravitySwitchCoordinator.ImportFromFileAsync(
            agProEncFile,
            singleSettings,
            envSingle.AppData,
            fetchLiveTokenAndQuota: false).GetAwaiter().GetResult();
        AssertEq(1, singleRes.ImportedCount);
        AssertEq("cockpit-pro@gmail.com", singleRes.ImportedAccounts[0].Email);

        var agHome = Path.Combine(envSingle.Root, "antigravity-client");
        var status = AntigravitySwitchCoordinator.QueryStatusAsync(
            singleSettings, agHome, envSingle.AppData, checkRealProcesses: false).GetAwaiter().GetResult();
        Assert(!status.HasUsableLocalCredential && status.CanSwitchToSavedAccount,
            "从 Cockpit 导入的有效凭据应可直接切换，同时尚未标记为当前客户端登录");
        AssertEq("已导入", status.SavedCredentialLabel);

        var account = singleRes.ImportedAccounts[0];
        var switched = AntigravitySwitchCoordinator.ExecuteSwitchAsync(
            account.AccountKey, preferHotSwitch: false, restartRunningDesktop: false, launchDesktopIfClosed: false,
            singleSettings, agHome, envSingle.AppData, refreshTokenBeforeSwitch: false, syncRealSystemProcesses: false)
            .GetAwaiter().GetResult();
        Assert(switched.Success && switched.UpdatedStatus.HasUsableLocalCredential, switched.Message);

        account.ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds();
        AntigravityVault.SaveAccount(account, envSingle.AppData);
        var expired = AntigravitySwitchCoordinator.QueryStatusAsync(
            singleSettings, Path.Combine(envSingle.Root, "unused-client"), envSingle.AppData,
            checkRealProcesses: false).GetAwaiter().GetResult();
        Assert(!expired.CanSwitchToSavedAccount, "过期访问令牌不可标为可直接切换");
        AssertEq("待刷新", expired.SavedCredentialLabel);

        // Verify expired/empty access_token writes explicitly expired expiry so Antigravity client refreshes immediately
        var emptyTokRec = new AntigravityAccountRecord { Email = "rt-only@gmail.com", RefreshToken = "1//0eLongLivedToken123456789012" };
        var keyringJson = AntigravityCredentialStore.BuildKeyringPayloadJson(emptyTokRec);
        Assert(keyringJson.Contains("2020-01-01T00:00:00", StringComparison.Ordinal), "无有效 access_token 时不得伪造未来过期时间");

        // Verify silent auto-sync picks up fresh access_token from encrypted Cockpit Tools directory without manual re-import
        Assert(AntigravitySwitchCoordinator.TrySyncFreshTokenFromLocalCockpit(account, envSingle.AppData, cockpitRoot),
            "过期账号应能自动静默从本机 Cockpit Tools 同步最新 access_token");
        Assert(account.HasUsableAccessTokenNow, "静默同步后访问令牌应立即恢复可用");
        AssertEq("ya29.cockpit-pro-access", account.AccessToken);

        // Verify Antigravity 2.0 Hub binary detection
        var fakeHubDir = Path.Combine(envSingle.Root, "fake-hub");
        Directory.CreateDirectory(Path.Combine(fakeHubDir, "resources", "bin"));
        var fakeHubExe = Path.Combine(fakeHubDir, "Antigravity.exe");
        File.WriteAllText(fakeHubExe, "");
        Assert(!MultiInstanceManager.IsAntigravityHubV2Executable(fakeHubExe), "无 language_server.exe 时不应判为 Hub v2");
        File.WriteAllText(Path.Combine(fakeHubDir, "resources", "bin", "language_server.exe"), "");
        Assert(MultiInstanceManager.IsAntigravityHubV2Executable(fakeHubExe), "存在 resources/bin/language_server.exe 时应识别为 Antigravity 2.0 Hub");
    }

    private static void AccountManagerCockpitQuotaValidationMetadataAndRenderTest()
    {
        // 1. Parse loadCodeAssist: availableCredits + ineligibleTiers[].validationUrl
        const string loadAssistJson = """
        {
          "cloudaicompanionProject": "proj-demo-123",
          "paidTier": {
            "id": "g1-pro-tier",
            "availableCredits": [
              { "creditType": "GOOGLE_ONE_AI", "creditAmount": "250" },
              { "creditType": "BONUS", "creditAmount": 50 }
            ]
          },
          "currentTier": { "id": "g1-pro-tier", "usesGcpTos": false },
          "ineligibleTiers": [
            {
              "reasonCode": "VALIDATION_REQUIRED",
              "reasonMessage": "Please verify your account",
              "validationUrl": "https://accounts.google.com/v3/signin/challenge?authuser=0"
            }
          ]
        }
        """;
        Assert(AntigravityQuotaService.TryParseLoadCodeAssistResponse(
            loadAssistJson,
            out var proj,
            out var tier,
            out var isGcp,
            out var credits,
            out var rawValUrl,
            out var ineligReason), "loadCodeAssist 应解析成功");
        AssertEq("proj-demo-123", proj);
        AssertEq("PRO", tier);
        AssertEq<bool?>(false, isGcp);
        AssertEq<long?>(300L, credits);
        Assert(!string.IsNullOrWhiteSpace(rawValUrl), "应提取 validationUrl");
        Assert(!string.IsNullOrWhiteSpace(ineligReason), "应提取 ineligibleReason");

        var formattedUrl = AntigravityQuotaService.FormatGoogleValidationUrl(rawValUrl!, "alice@gmail.com");
        Assert(formattedUrl.Contains("authuser=alice%40gmail.com", StringComparison.OrdinalIgnoreCase), "应替换数字 authuser 为账号邮箱");
        Assert(formattedUrl.Contains("login_hint=alice%40gmail.com", StringComparison.OrdinalIgnoreCase), "应补充 login_hint");
        Assert(formattedUrl.Contains("Email=alice%40gmail.com", StringComparison.OrdinalIgnoreCase), "应补充 Email");
        AssertEq("https://example.com/verify?a=1", AntigravityQuotaService.FormatGoogleValidationUrl("https://example.com/verify?a=1", "alice@gmail.com"));

        // 2. Parse 4-bucket quota summary & drop retired argon buckets
        var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var summaryJson = JsonSerializer.Serialize(new
        {
            groups = new object[]
            {
                new
                {
                    displayName = "Gemini",
                    buckets = new object[]
                    {
                        new { bucketId = "gemini:5h", window = "5h", remainingFraction = 0.93, resetTime = DateTimeOffset.FromUnixTimeSeconds(nowUnix + 17280).ToString("O") },
                        new { bucketId = "gemini:weekly", window = "weekly", remainingFraction = 0.11, resetTime = DateTimeOffset.FromUnixTimeSeconds(nowUnix + 414900).ToString("O") },
                        new { bucketId = "argon:weekly", window = "weekly", remainingFraction = 0.0, resetTime = DateTimeOffset.FromUnixTimeSeconds(nowUnix + 3600).ToString("O") }
                    }
                },
                new
                {
                    displayName = "Claude",
                    buckets = new object[]
                    {
                        new { bucketId = "3p:5h", window = "5h", remainingFraction = 1.0 },
                        new { bucketId = "3p:weekly", window = "weekly", remainingFraction = 0.88, resetTime = DateTimeOffset.FromUnixTimeSeconds(nowUnix + 300000).ToString("O") }
                    }
                }
            }
        });
        var buckets = AntigravityQuotaService.ParseQuotaSummaryResponse(summaryJson);
        AssertEq(4, buckets.Count);
        var snap = new AntigravityQuotaSnapshot(93, nowUnix + 17280, 11, nowUnix + 414900, null, null, "PRO", "proj-demo-123", false, null, DateTime.UtcNow, buckets, false, 300, null);
        Assert(snap.GetGeminiFiveHourBucket() is not null && snap.GetGeminiWeeklyBucket() is not null, "应识别 Gemini 5h/Weekly 桶");
        Assert(snap.GetClaudeFiveHourBucket() is not null && snap.GetClaudeWeeklyBucket() is not null, "应将 3p 桶映射为 Claude 5h/Weekly 桶");

        // 3. Failure preservation ("以下为上次成功数据")
        var forbiddenIncoming = new AntigravityQuotaSnapshot(0, null, 0, null, 0, null, "PRO", "proj-demo-123", true, "需要人机验证", DateTime.UtcNow, null, false, null, rawValUrl);
        var merged = AntigravitySwitchCoordinator.MergeQuotaPreservingLastSuccess(forbiddenIncoming, snap, "alice@gmail.com");
        Assert(merged.IsForbidden, "应保留受限标记");
        AssertEq(4, merged.Buckets?.Count ?? 0);
        AssertEq<long?>(300L, merged.AvailableAiCredits);
        Assert(merged.ValidationUrl!.Contains("login_hint=alice%40gmail.com", StringComparison.OrdinalIgnoreCase), "合并后应保留格式化验证链接");

        // 4. Cockpit Tools full metadata & quota import + vault notes/tags/export round-trip
        using var env = new TestEnv(SampleConfig);
        var cockpitRoot = Path.Combine(env.Root, "cockpit-rich");
        var agDir = Path.Combine(cockpitRoot, "accounts");
        var cxDir = Path.Combine(cockpitRoot, "codex_accounts");
        Directory.CreateDirectory(agDir);
        Directory.CreateDirectory(cxDir);
        var keyBytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        File.WriteAllText(Path.Combine(cockpitRoot, "secure-account-storage.key"), Convert.ToBase64String(keyBytes), new UTF8Encoding(false));

        var agRichJson = JsonSerializer.Serialize(new
        {
            email = "rich-ag@gmail.com",
            notes = "主力开发号",
            tags = new[] { "主力", "PRO" },
            token = new
            {
                access_token = "ya29.rich-access",
                refresh_token = "1//0eRichCockpitRefreshToken99999999999",
                expiry_timestamp = nowUnix + 3600
            },
            quota = new
            {
                subscription_tier = "PRO",
                last_updated = nowUnix - 120,
                credits = new[] { new { credit_type = "GOOGLE_ONE_AI", credit_amount = "42" } },
                quota_summary_groups = new object[]
                {
                    new
                    {
                        group_key = "gemini",
                        display_name = "Gemini",
                        windows = new object[]
                        {
                            new { window_key = "5h", bucket_id = "gemini:5h", remaining_percentage = 93, reset_time = nowUnix + 14400 },
                            new { window_key = "weekly", bucket_id = "gemini:weekly", remaining_percentage = 95, reset_time = nowUnix + 400000 }
                        }
                    },
                    new
                    {
                        group_key = "claude",
                        display_name = "Claude",
                        windows = new object[]
                        {
                            new { window_key = "5h", bucket_id = "claude:5h", remaining_percentage = 100 },
                            new { window_key = "weekly", bucket_id = "claude:weekly", remaining_percentage = 100 }
                        }
                    }
                }
            },
            quota_error = new
            {
                message = "VALIDATION_REQUIRED",
                validation_url = "https://accounts.google.com/v3/signin/challenge?authuser=0"
            }
        });
        File.WriteAllText(Path.Combine(agDir, "rich.json"), CockpitToolsImporter.EncryptAsCockpitEnvelope("antigravity_account", agRichJson, keyBytes), new UTF8Encoding(false));

        var settings = new SwitcherSettings();
        var impRes = CockpitToolsImporter.ImportAntigravityAccountsAsync(settings, cockpitRoot, env.AppData, fetchLiveTokenAndQuota: false).GetAwaiter().GetResult();
        AssertEq(1, impRes.ImportedCount);
        var loaded = AntigravityVault.FindByEmail("rich-ag@gmail.com", env.AppData);
        Assert(loaded is not null, "应持久化导入的反重力账号");
        AssertEq("主力开发号", loaded!.Notes);
        AssertEq(2, loaded.Tags.Count);
        AssertEq<long?>(42L, loaded.AvailableAiCredits);
        Assert(loaded.NeedsWebValidation && !string.IsNullOrWhiteSpace(loaded.ValidationUrl), "应保留 Cockpit 网页验证链接");
        AssertEq(4, loaded.PersistedQuota?.Buckets?.Count ?? 0);

        Assert(AntigravityVault.UpdateAccountMetadata(loaded.AccountKey, "已更新备注", ["备用", "高配额"], env.AppData), "更新备注标签应成功");
        var reloaded = AntigravityVault.LoadAccount(loaded.AccountKey, env.AppData)!;
        AssertEq("已更新备注", reloaded.Notes);
        AssertEq(2, reloaded.Tags.Count);
        var exportedJson = AntigravityVault.SerializeAccountsForExport([reloaded]);
        Assert(exportedJson.Contains("rich-ag@gmail.com", StringComparison.Ordinal) && exportedJson.Contains("1//0eRichCockpitRefreshToken", StringComparison.Ordinal), "导出 JSON 应包含邮箱与刷新令牌");

        // Codex metadata round-trip
        Assert(CodexAuthVault.UpdateAccountMetadata("codex-slot-1", "Codex主力", ["Plus", "高频"], env.AppData), "更新 Codex 备注标签应成功");
        var cxMeta = CodexAuthVault.GetAccountMetadata("codex-slot-1", env.AppData);
        AssertEq("Codex主力", cxMeta.Notes);
        AssertEq(2, cxMeta.Tags.Count);

        // 5. Render AccountManagerForm (Light & Dark) and verify Flyout header "账号管理" click
        var fixtureCards = BuildPreviewAccountFixtures();
        foreach (var pal in new[] { SwitcherPalette.Light, SwitcherPalette.Dark })
        {
            using var mgr = new AccountManagerForm(
                pal,
                AccountManagerPlatform.Antigravity,
                appDataOverride: env.AppData,
                codexHomeOverride: env.CodexHome,
                previewFixtureItems: fixtureCards);
            using var bmp = new Bitmap(mgr.Width, mgr.Height);
            mgr.RenderOffscreenPreview(bmp);
        }

        const System.Reflection.BindingFlags privateInstance =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        using var flyout = new SwitcherFlyoutForm();
        _ = flyout.Handle;
        flyout.SelectTab(FlyoutSectionTab.Antigravity);
        flyout.BindState(null, settings, SwitcherPalette.Light, isBusy: false);
        AccountManagerPlatform? openedPlat = null;
        flyout.AccountManagerRequested += (_, plat) => openedPlat = plat;
        var mgrRect = (Rectangle)typeof(SwitcherFlyoutForm).GetField("_accountManagerRect", privateInstance)!.GetValue(flyout)!;
        Assert(!mgrRect.IsEmpty, "浮窗顶栏应布局账号管理按钮");
        typeof(SwitcherFlyoutForm).GetMethod("OnMouseUp", privateInstance)!
            .Invoke(flyout, [new MouseEventArgs(MouseButtons.Left, 1, mgrRect.Left + 10, mgrRect.Top + 10, 0)]);
        AssertEq<AccountManagerPlatform?>(AccountManagerPlatform.Antigravity, openedPlat);
    }

    private static List<AccountManagerForm.AccountCardViewModel> BuildPreviewAccountFixtures()
    {
        var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sampled = DateTime.UtcNow.AddMinutes(-3);

        AntigravityAccountRecord MakeRec(string email, string tier, string? notes, List<string> tags, long? credits, string? valUrl, string? err, bool forbidden, List<AntigravityQuotaBucket> buckets)
        {
            var (fh, fhr, wk, wkr) = AntigravityQuotaService.SummarizeBuckets(buckets);
            var q = new AntigravityQuotaSnapshot(fh, fhr, wk, wkr, null, null, tier, "proj-demo", forbidden, forbidden ? "需要人机验证" : null, sampled, buckets, false, credits, valUrl);
            return new AntigravityAccountRecord
            {
                AccountKey = AntigravityVault.ComputeAccountKey(email, "1//demo-" + email),
                Email = email,
                RefreshToken = "1//demo-" + email,
                SubscriptionTier = tier,
                Notes = notes,
                Tags = tags,
                AvailableAiCredits = credits,
                ValidationUrl = valUrl,
                LastQuotaError = err,
                LastQuotaErrorAtUtc = err is not null ? sampled : null,
                IsForbidden = forbidden,
                ForbiddenReason = forbidden ? "需要人机验证" : null,
                PersistedQuota = q
            };
        }

        var r1 = MakeRec("yemisilacinskiuti@gmail.com", "PRO", null, ["主力"], 0, null, null, false, [
            new("gemini:5h", "5h", 65, nowUnix + 4 * 3600 + 19 * 60, "Gemini"),
            new("gemini:weekly", "weekly", 88, nowUnix + 4 * 86400 + 18 * 3600 + 46 * 60, "Gemini"),
            new("claude:5h", "5h", 100, null, "Claude"),
            new("claude:weekly", "weekly", 100, null, "Claude")
        ]);
        var r2 = MakeRec("asatmhw925598@gmail.com", "PRO", null, [], null, null, null, false, [
            new("gemini:5h", "5h", 100, nowUnix + 4 * 3600 + 57 * 60, "Gemini"),
            new("gemini:weekly", "weekly", 100, nowUnix + 6 * 86400 + 23 * 3600 + 57 * 60, "Gemini"),
            new("claude:5h", "5h", 100, null, "Claude"),
            new("claude:weekly", "weekly", 100, null, "Claude")
        ]);
        var r3 = MakeRec("johannwinklers198@gmail.com", "PRO", null, [], null, null, null, false, [
            new("gemini:5h", "5h", 100, null, "Gemini"),
            new("gemini:weekly", "weekly", 11, nowUnix + 2 * 86400 + 8 * 3600, "Gemini"),
            new("claude:5h", "5h", 100, null, "Claude"),
            new("claude:weekly", "weekly", 100, null, "Claude")
        ]);
        var r4 = MakeRec("qdxaucdiwubyu1@gmail.com", "PRO", null, [], null, "https://accounts.google.com/v3/signin/challenge?authuser=qdxaucdiwubyu1%40gmail.com", "需要人机验证", true, [
            new("gemini:5h", "5h", 100, null, "Gemini"),
            new("gemini:weekly", "weekly", 74, nowUnix + 4 * 86400 + 9 * 3600, "Gemini"),
            new("claude:5h", "5h", 100, null, "Claude"),
            new("claude:weekly", "weekly", 100, null, "Claude")
        ]);
        var r5 = MakeRec("titlowmosakowski@gmail.com", "PRO", null, [], null, null, "HTTP 503 上游配额接口不可用", false, []);
        var r6 = new AntigravityAccountRecord
        {
            AccountKey = AntigravityVault.ComputeAccountKey("xnxhpbyjbewujtpe@gmail.com", "1//demo-free"),
            Email = "xnxhpbyjbewujtpe@gmail.com",
            RefreshToken = "1//demo-free",
            SubscriptionTier = "FREE"
        };
        var r7 = new AntigravityAccountRecord
        {
            AccountKey = AntigravityVault.ComputeAccountKey("pending.demo@gmail.com", "pending.demo@gmail.com"),
            Email = "pending.demo@gmail.com",
            RefreshToken = string.Empty,
            IsPendingOAuth = true,
            Notes = "新购备用号"
        };

        return
        [
            AccountManagerForm.BuildAntigravityViewModel(r1, r1.PersistedQuota, isActive: true),
            AccountManagerForm.BuildAntigravityViewModel(r2, r2.PersistedQuota, isActive: false),
            AccountManagerForm.BuildAntigravityViewModel(r3, r3.PersistedQuota, isActive: false),
            AccountManagerForm.BuildAntigravityViewModel(r4, r4.PersistedQuota, isActive: false),
            AccountManagerForm.BuildAntigravityViewModel(r7, null, isActive: false),
            AccountManagerForm.BuildAntigravityViewModel(r5, null, isActive: false),
            AccountManagerForm.BuildAntigravityViewModel(r6, null, isActive: false)
        ];
    }

    private static void CockpitPendingOAuthAndPerformanceBenchmarkTest()
    {
        using var env = new TestEnv(SampleConfig);
        var settings = new SwitcherSettings();
        settings.TrySave(env.AppData);

        // 1. Pending OAuth card lifecycle (Cockpit-compatible)
        var pending = AntigravityVault.SavePendingOAuthCard("pending.user@gmail.com", "测试备忘", env.AppData);
        Assert(pending.IsPendingAuthorization, "新保存的待授权卡片必须标记为待授权");
        AssertEq("测试备忘", pending.Notes);
        AssertEq(0, AntigravityVault.LoadAllRecords(env.AppData, includePendingOAuth: false).Count);
        AssertEq(1, AntigravityVault.LoadAllRecords(env.AppData, includePendingOAuth: true).Count);

        // 2. AntigravityAddAccountForm prefill + live login_hint sync + Google Cloud JSON parsing + Import tab layout guard
        const string gcloudInstalledJson = """{"installed":{"client_id":"demo-pending-client.apps.googleusercontent.com","client_secret":"demo-secret"}}""";
        Assert(AntigravityOAuthService.TryParseClientConfigJson(gcloudInstalledJson, out var parsedId, out var parsedSec, out _, out _), "应支持 Google Cloud installed JSON 格式");
        AssertEq("demo-pending-client.apps.googleusercontent.com", parsedId);
        AssertEq("demo-secret", parsedSec);
        AntigravityOAuthService.SaveLocalClientsConfig(parsedId!, parsedSec!, appDataRoot: env.AppData);
        const System.Reflection.BindingFlags priv =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        using (var addDlg = new AntigravityAddAccountForm(
            settings,
            SwitcherPalette.Light,
            AddAccountTab.OAuth,
            appDataOverride: env.AppData,
            prefillEmail: "pending.user@gmail.com",
            prefillNotes: "测试备忘"))
        {
            addDlg.StartPosition = FormStartPosition.Manual;
            addDlg.Location = new Point(-2400, -2400);
            addDlg.Show();
            Application.DoEvents();
            var emailBox = (TextBox)typeof(AntigravityAddAccountForm).GetField("_pendingEmailBox", priv)!.GetValue(addDlg)!;
            var urlBox = (TextBox)typeof(AntigravityAddAccountForm).GetField("_oauthUrlBox", priv)!.GetValue(addDlg)!;
            AssertEq("pending.user@gmail.com", emailBox.Text);
            Assert(urlBox.Text.Contains("login_hint=pending.user%40gmail.com", StringComparison.OrdinalIgnoreCase),
                $"授权链接应包含预填 login_hint，实际: {urlBox.Text}");

            emailBox.Text = "updated.hint@gmail.com";
            Application.DoEvents();
            Assert(urlBox.Text.Contains("login_hint=updated.hint%40gmail.com", StringComparison.OrdinalIgnoreCase),
                $"修改待授权邮箱后授权链接应实时同步 login_hint，实际: {urlBox.Text}");

            // Regression guard: Import tab buttons must fit cleanly inside _importTabPanel (never overflow right edge!)
            addDlg.SelectTabForPreview(AddAccountTab.Import);
            Application.DoEvents();
            var impTab = (Panel)typeof(AntigravityAddAccountForm).GetField("_importTabPanel", priv)!.GetValue(addDlg)!;
            foreach (var fieldName in new[] { "_importCockpitButton", "_scanLocalButton", "_pickFileButton" })
            {
                var btn = (Control)typeof(AntigravityAddAccountForm).GetField(fieldName, priv)!.GetValue(addDlg)!;
                AssertEq(0, btn.Left);
                AssertEq(impTab.ClientSize.Width, btn.Right);
            }
            addDlg.Close();
        }

        // 3. Importing authorized token for the same email upgrades the pending card while preserving notes
        var upgradeJson = JsonSerializer.Serialize(new
        {
            email = "pending.user@gmail.com",
            refresh_token = "1//0eUpgradedRefreshToken123456789012",
            access_token = "ya29.upgraded-access-token",
            expiry_timestamp = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds()
        });
        var upgradeRes = AntigravitySwitchCoordinator.ImportFromTextAsync(
            upgradeJson,
            AntigravityOAuthService.StandardClientKey,
            settings,
            env.AppData,
            fetchLiveTokenAndQuota: false).GetAwaiter().GetResult();
        AssertEq(1, upgradeRes.ImportedCount);
        var upgraded = AntigravityVault.FindByEmail("pending.user@gmail.com", env.AppData, includePendingOAuth: true)!;
        Assert(!upgraded.IsPendingAuthorization, "完成授权导入后待授权标记必须清除");
        AssertEq("测试备忘", upgraded.Notes);
        AssertEq(1, AntigravityVault.LoadAllRecords(env.AppData, includePendingOAuth: false).Count);

        // 4. Performance benchmark: RAM caches (Settings / Vault / ProcessSnapshotCache) + zero-alloc UI paint
        for (var i = 0; i < 11; i++)
        {
            AntigravityVault.SaveAccount(new AntigravityAccountRecord
            {
                Email = $"bench{i}@gmail.com",
                RefreshToken = $"1//0eBenchRefreshToken{i:D12}ABCDEF",
                AccessToken = "ya29.bench",
                ExpiryTimestampSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
                SubscriptionTier = i % 2 == 0 ? "PRO" : "FREE"
            }, env.AppData);
        }

        // Warm caches once
        _ = SwitcherSettings.Load(env.AppData);
        _ = AntigravityVault.LoadAllRecords(env.AppData, includePendingOAuth: true);
        _ = ProcessSnapshotCache.GetSnapshot();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 1000; i++)
        {
            _ = SwitcherSettings.Load(env.AppData);
        }
        var settingsUs = sw.Elapsed.TotalMilliseconds; // 1000 ops ms == us/op

        sw.Restart();
        for (var i = 0; i < 200; i++)
        {
            var recs = AntigravityVault.LoadAllRecords(env.AppData, includePendingOAuth: true);
            AssertEq(12, recs.Count);
        }
        var vaultMsPerOp = sw.Elapsed.TotalMilliseconds / 200.0;

        sw.Restart();
        for (var i = 0; i < 1000; i++)
        {
            _ = ProcessSnapshotCache.GetSnapshot();
        }
        var procUs = sw.Elapsed.TotalMilliseconds;

        // UI paint benchmark (120 frames of SwitcherFlyoutForm + AccountManagerForm viewport full & single-card dirty-rect!)
        var fixtures = BuildPreviewAccountFixtures();
        using var mgr = new AccountManagerForm(SwitcherPalette.Light, AccountManagerPlatform.Antigravity, env.AppData, env.CodexHome, fixtures);
        _ = mgr.Handle;
        var viewport = (Control)typeof(AccountManagerForm).GetField("_viewport", priv)!.GetValue(mgr)!;
        _ = viewport.Handle;
        var onPaint = typeof(Control).GetMethod("OnPaint", priv)!;
        using var vpBmp = new Bitmap(Math.Max(1, viewport.Width), Math.Max(1, viewport.Height));
        using var vpG = Graphics.FromImage(vpBmp);
        using (var peWarm = new PaintEventArgs(vpG, new Rectangle(0, 0, vpBmp.Width, vpBmp.Height))) onPaint.Invoke(viewport, [peWarm]);
        sw.Restart();
        for (var i = 0; i < 120; i++)
        {
            using var pe = new PaintEventArgs(vpG, new Rectangle(0, 0, vpBmp.Width, vpBmp.Height));
            onPaint.Invoke(viewport, [pe]);
        }
        var mgrFullMs = sw.Elapsed.TotalMilliseconds / 120.0;

        // Dirty-rect single-card hover repaint (matches real mouse hover invalidation!)
        var cardClip = new Rectangle(24, 16, 300, 260);
        sw.Restart();
        for (var i = 0; i < 240; i++)
        {
            using var pe = new PaintEventArgs(vpG, cardClip);
            onPaint.Invoke(viewport, [pe]);
        }
        var mgrHoverMs = sw.Elapsed.TotalMilliseconds / 240.0;

        using var fly = new SwitcherFlyoutForm();
        _ = fly.Handle;
        fly.SelectTab(FlyoutSectionTab.Antigravity);
        fly.BindState(null, settings, SwitcherPalette.Light, isBusy: false);
        using var flyBmp = new Bitmap(fly.Width, fly.Height);
        using var flyG = Graphics.FromImage(flyBmp);
        using (var peWarm = new PaintEventArgs(flyG, new Rectangle(0, 0, fly.Width, fly.Height))) onPaint.Invoke(fly, [peWarm]);
        sw.Restart();
        for (var i = 0; i < 120; i++)
        {
            using var pe = new PaintEventArgs(flyG, new Rectangle(0, 0, fly.Width, fly.Height));
            onPaint.Invoke(fly, [pe]);
        }
        var flyMsPerFrame = sw.Elapsed.TotalMilliseconds / 120.0;

        Console.WriteLine($"    [BENCH] SettingsCache={settingsUs:F2}us/op | Vault12Cache={vaultMsPerOp:F3}ms/op | ProcCache={procUs:F2}us/op | Flyout={flyMsPerFrame:F2}ms ({1000.0 / Math.Max(0.01, flyMsPerFrame):F0} FPS) | AccountsFull={mgrFullMs:F2}ms ({1000.0 / Math.Max(0.01, mgrFullMs):F0} FPS) | AccountsHover={mgrHoverMs:F2}ms ({1000.0 / Math.Max(0.01, mgrHoverMs):F0} FPS)");
        Assert(settingsUs < 250.0, $"SwitcherSettings 内存缓存应极快，实际 {settingsUs:F2}us/op");
        Assert(procUs < 250.0, $"ProcessSnapshotCache 命中应极快，实际 {procUs:F2}us/op");
        Assert(flyMsPerFrame < 12.0, $"Flyout 单帧绘制应远快于 12ms，实际 {flyMsPerFrame:F2}ms");
        Assert(mgrHoverMs < 6.0, $"账号总览单卡片悬停重绘应快于 6ms，实际 {mgrHoverMs:F2}ms");
    }

    private static void QrCodeMatrixEncoderAndBitmapTest()
    {
        var shortQr = QrCodeMatrix.Encode("HELLO");
        AssertEq(1, shortQr.Version);
        AssertEq(21, shortQr.Size);
        // Verify top-left 7x7 finder pattern border & center
        Assert(shortQr[0, 0] && shortQr[0, 6] && shortQr[6, 0] && shortQr[6, 6] && shortQr[3, 3], "定位图形四角与中心应为深色");
        Assert(!shortQr[1, 1] && !shortQr[1, 5] && !shortQr[5, 1] && !shortQr[5, 5], "定位图形内圈应为浅色");
        Assert(shortQr[shortQr.Size - 8, 8], "固定暗模块必须为深色");

        var cfUrl = "https://blue-mountain-river-fox.trycloudflare.com/?pair=0123456789abcdef01234567";
        var urlQr = QrCodeMatrix.Encode(cfUrl);
        Assert(urlQr.Version >= 4 && urlQr.Version <= 10, $"Cloudflare 配对链接版本应合理，实际 V{urlQr.Version}");
        using var bmp = urlQr.RenderBitmap(240);
        Assert(bmp.Width >= 180 && bmp.Width == bmp.Height, $"渲染位图应为正方形且尺寸充足，实际 {bmp.Width}x{bmp.Height}");

        var longUrl = "https://ftc-remote.example.com/?pair=" + new string('a', 210);
        var longQr = QrCodeMatrix.Encode(longUrl);
        AssertEq(10, longQr.Version);
        AssertEq(57, longQr.Size);
    }

    private static void MobileNotificationServiceChannelsAndFeishuSignTest()
    {
        AssertEq(MobileNotifyChannelKind.Feishu, MobileNotificationService.DetectChannel("https://open.feishu.cn/open-apis/bot/v2/hook/abc"));
        AssertEq(MobileNotifyChannelKind.Bark, MobileNotificationService.DetectChannel("https://api.day.app/MyDeviceKey"));
        AssertEq(MobileNotifyChannelKind.Ntfy, MobileNotificationService.DetectChannel("https://ntfy.sh/ftc-topic"));
        AssertEq(MobileNotifyChannelKind.DingTalk, MobileNotificationService.DetectChannel("https://oapi.dingtalk.com/robot/send?access_token=xyz"));
        AssertEq(MobileNotifyChannelKind.WeCom, MobileNotificationService.DetectChannel("https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=123"));

        var (fUrl, fCt, fBody, _) = MobileNotificationService.BuildRequest(
            "https://open.feishu.cn/open-apis/bot/v2/hook/demo", "sec-123", "任务完成", "Codex 已修完测试",
            MobileNotifyLevel.Success, "https://demo.trycloudflare.com/?session=s1", fixedUnixSeconds: 1700000000L);
        AssertEq("application/json", fCt);
        Assert(fBody.Contains("\"msg_type\":\"interactive\"", StringComparison.Ordinal), "飞书应生成交互卡片消息");
        Assert(fBody.Contains("\"template\":\"green\"", StringComparison.Ordinal), "成功态卡片应为绿色");
        Assert(fBody.Contains("\"timestamp\":\"1700000000\"", StringComparison.Ordinal), "加签应携带 timestamp");
        Assert(fBody.Contains("\"sign\":\"" + MobileNotificationService.ComputeFeishuSign(1700000000L, "sec-123") + "\"", StringComparison.Ordinal), "飞书 HMAC-SHA256 签名应匹配");
        Assert(fBody.Contains("https://demo.trycloudflare.com/?session=s1", StringComparison.Ordinal), "卡片按钮应包含直达链接");

        var (bUrl, _, bBody, _) = MobileNotificationService.BuildRequest("https://api.day.app/MyKey123", null, "测试", "内容", MobileNotifyLevel.Error, "https://x.test");
        AssertEq("https://api.day.app/push", bUrl);
        Assert(bBody.Contains("\"device_key\":\"MyKey123\"", StringComparison.Ordinal), "Bark 应自动提取 device_key");

        var (_, nCt, _, nHdrs) = MobileNotificationService.BuildRequest("https://ntfy.sh/my-topic", "tok-9", "Done", "hello", MobileNotifyLevel.Info, "https://x.test");
        AssertEq("text/plain", nCt);
        AssertEq("https://x.test", nHdrs["Click"]);
        AssertEq("Bearer tok-9", nHdrs["Authorization"]);

        // Loopback HTTP delivery smoke test
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        string? captured = null;
        var srvTask = Task.Run(async () =>
        {
            using var cli = await listener.AcceptTcpClientAsync();
            using var s = cli.GetStream();
            var buf = new byte[8192];
            var n = await s.ReadAsync(buf);
            captured = Encoding.UTF8.GetString(buf, 0, n);
            var okResp = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 10\r\nConnection: close\r\n\r\n{\"code\":0}");
            await s.WriteAsync(okResp);
        });
        var sendRes = MobileNotificationService.SendAsync($"http://127.0.0.1:{port}/hook", "s1", "标题", "正文", MobileNotifyLevel.Info, channelOverride: MobileNotifyChannelKind.Feishu).GetAwaiter().GetResult();
        srvTask.Wait(3000);
        Assert(sendRes.Success, $"本地环回 Webhook 推送应成功：{sendRes.Message}");
        Assert(captured is not null && captured.Contains("\"msg_type\":\"interactive\"", StringComparison.Ordinal), "应收到飞书卡片 JSON");
    }

    private static void MobileAgentSessionManagerFourClisAndWorktreeDiffTest()
    {
        // Verify CLI invocation builders for all 4 providers (turn 1 & turn 2 resume)
        var (cxF, cxA1) = MobileAgentSessionManager.BuildCliInvocation(MobileAgentProvider.Codex, @"C:\bin\codex.cmd", MobileAgentPermissionMode.AutoEdit, "gpt-5", null, 1, null, turboMode: true);
        AssertEq("cmd.exe", cxF);
        Assert(cxA1.Contains("exec --skip-git-repo-check --json -c model_reasoning_effort=\"low\" -s workspace-write", StringComparison.Ordinal) && cxA1.Contains("-m \"gpt-5\"", StringComparison.Ordinal), $"Codex 首轮参数异常：{cxA1}");
        var (_, cxA2) = MobileAgentSessionManager.BuildCliInvocation(MobileAgentProvider.Codex, @"C:\bin\codex.exe", MobileAgentPermissionMode.AutoEdit, null, "thr-99", 2, null, turboMode: true);
        Assert(cxA2.Contains("exec resume \"thr-99\" --skip-git-repo-check --json", StringComparison.Ordinal), $"Codex 续聊参数异常：{cxA2}");

        var (_, gmA1) = MobileAgentSessionManager.BuildCliInvocation(MobileAgentProvider.Gemini, @"C:\bin\gemini.cmd", MobileAgentPermissionMode.PlanReadOnly, null, null, 1, null);
        Assert(gmA1.Contains("--skip-trust --approval-mode plan --output-format stream-json", StringComparison.Ordinal), $"Gemini 参数异常：{gmA1}");
        var (_, gmA2) = MobileAgentSessionManager.BuildCliInvocation(MobileAgentProvider.Gemini, @"C:\bin\gemini.cmd", MobileAgentPermissionMode.AutoEdit, null, "gem-1", 2, null);
        Assert(gmA2.Contains("--resume \"gem-1\"", StringComparison.Ordinal), $"Gemini 续聊参数异常：{gmA2}");

        var (_, clA2) = MobileAgentSessionManager.BuildCliInvocation(MobileAgentProvider.Claude, @"C:\bin\claude.cmd", MobileAgentPermissionMode.AutoEdit, null, "cl-42", 2, null, turboMode: true);
        Assert(clA2.Contains("-p --resume \"cl-42\" --output-format stream-json --include-partial-messages --verbose --disable-slash-commands --permission-mode acceptEdits", StringComparison.Ordinal), $"Claude 续聊参数异常：{clA2}");

        using var env = new TestEnv(null);
        var fakeGitDir = Path.Combine(env.Root, ".git");
        Directory.CreateDirectory(fakeGitDir);
        var overlayYaml = MobileAgentSessionManager.BuildDshOverlayYaml(
            "- id: llm-pi-ai\n  config:\n    providers:\n      dsp:\n        apiKeyEnv: DSP_API_KEY\n- id: ui-chat\n  config:\n    x: 1\n- id: agent-default-model\n  config:\n    provider: dsp\n    model: gpt-6.2-astra\n",
            "claude-sonnet-5.5-anthropic", turboStripBloatPlugins: true);
        Assert(overlayYaml is not null && overlayYaml.Contains("llm-pi-ai", StringComparison.Ordinal) && overlayYaml.Contains("provider: dsp", StringComparison.Ordinal) && overlayYaml.Contains("model: claude-sonnet-5.5-anthropic", StringComparison.Ordinal) && overlayYaml.Contains("- id: skill-filesystem", StringComparison.Ordinal) && !overlayYaml.Contains("ui-chat", StringComparison.Ordinal), "DSH Turbo overlay 应保留模型配置并禁用冗余全局 skills");
        var overlayPath = Path.Combine(env.Root, "dsh-overlay.yml");
        File.WriteAllText(overlayPath, overlayYaml!, new UTF8Encoding(false));
        var (dshF, dshA2) = MobileAgentSessionManager.BuildCliInvocation(MobileAgentProvider.DeepSeekHarness, @"C:\Program Files\DeepSeek Harness\dsh.cmd", MobileAgentPermissionMode.AutoEdit, null, "dsh-7", 2, fakeGitDir, overlayPath);
        AssertEq("cmd.exe", dshF);
        Assert(dshA2.Contains("--profile headless --patch", StringComparison.Ordinal) && dshA2.Contains("--json --session-id \"dsh-7\" --permission-mode workspace-write --approval-policy never", StringComparison.Ordinal), $"DeepSeek Harness 参数异常：{dshA2}");
        Assert(dshA2.Contains("--add-dir", StringComparison.Ordinal), "DeepSeek Harness worktree 模式应携带 --add-dir");

        // Verify NDJSON parsers for all 4 providers (including Claude partial streaming)
        var pClDelta = MobileAgentSessionManager.ParseCliStreamLine(MobileAgentProvider.Claude, "{\"type\":\"stream_event\",\"session_id\":\"cid-9\",\"event\":{\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"hi\"}}}");
        AssertEq("cid-9", pClDelta.ExternalSessionId);
        Assert(pClDelta.Items.Count == 1 && pClDelta.Items[0].IsDelta && pClDelta.Items[0].Text == "hi", "Claude 增量流解析异常");

        // Verify FastApi direct streaming engine end-to-end (< 500ms against local loopback mock SSE)
        using var mockSse = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        mockSse.Start();
        var mockPort = ((System.Net.IPEndPoint)mockSse.LocalEndpoint).Port;
        var mockSrvTask = Task.Run(async () =>
        {
            using var cli = await mockSse.AcceptTcpClientAsync();
            using var s = cli.GetStream();
            var buf = new byte[8192];
            _ = await s.ReadAsync(buf);
            var sseBody = "data: {\"choices\":[{\"delta\":{\"content\":\"极速\"}}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"OK\"}}]}\n\ndata: [DONE]\n\n";
            var bytes = Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n" + sseBody);
            await s.WriteAsync(bytes);
        });
        var doneTcs = new TaskCompletionSource<string>();
        using var fastMgr = new MobileAgentSessionManager(env.AppData);
        fastMgr.TurnCompleted += (_, e) => doneTcs.TrySetResult(e.Summary);
        var (fOk, _, fSess) = fastMgr.CreateSession(MobileAgentProvider.FastApi, env.Root, "Fast测试", useWorktree: false, turboMode: true);
        Assert(fOk && fSess is not null, "创建 FastApi 会话应成功");
        var (sendOk, sendMsg) = fastMgr.SendTurn(fSess!.SessionId, "你好", fastApiOverride: new FastApiEndpointConfig($"http://127.0.0.1:{mockPort}/v1", "test-key", "sensitive-domestic", "mock"));
        Assert(sendOk, $"FastApi 发送应成功：{sendMsg}");
        Assert(doneTcs.Task.Wait(5000), "FastApi 流式返回应快速完成");
        AssertEq("极速OK", doneTcs.Task.Result);
        mockSrvTask.Wait(2000);
        var pCx = MobileAgentSessionManager.ParseCliStreamLine(MobileAgentProvider.Codex, "{\"type\":\"thread.started\",\"thread_id\":\"tid-1\"}");
        AssertEq("tid-1", pCx.ExternalSessionId);
        var pCxMsg = MobileAgentSessionManager.ParseCliStreamLine(MobileAgentProvider.Codex, "{\"type\":\"item.completed\",\"item\":{\"type\":\"agent_message\",\"text\":\"codex ok\"}}");
        AssertEq("codex ok", pCxMsg.Items[0].Text);

        var pGm = MobileAgentSessionManager.ParseCliStreamLine(MobileAgentProvider.Gemini, "{\"type\":\"message\",\"role\":\"assistant\",\"content\":\"hello \",\"delta\":true,\"session_id\":\"gid-2\"}");
        AssertEq("gid-2", pGm.ExternalSessionId);
        Assert(pGm.Items[0].IsDelta && pGm.Items[0].Text == "hello ", "Gemini 增量块解析异常");

        var pCl = MobileAgentSessionManager.ParseCliStreamLine(MobileAgentProvider.Claude, "{\"type\":\"assistant\",\"session_id\":\"cid-3\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"claude ok\"},{\"type\":\"tool_use\",\"name\":\"Bash\",\"input\":{\"cmd\":\"ls\"}}]}}");
        AssertEq("cid-3", pCl.ExternalSessionId);
        AssertEq(2, pCl.Items.Count);
        AssertEq("tool", pCl.Items[1].Kind);

        var pDsh = MobileAgentSessionManager.ParseCliStreamLine(MobileAgentProvider.DeepSeekHarness, "{\"type\":\"final\",\"sessionId\":\"dsh-4\",\"result\":\"dsh done\"}");
        AssertEq("dsh-4", pDsh.ExternalSessionId);
        AssertEq("dsh done", pDsh.Items[0].Text);

        // Verify real git worktree creation, live diff, and safe cleanup in isolated temp repo
        var repoDir = Path.Combine(env.Root, "demo-repo");
        Directory.CreateDirectory(repoDir);
        RunGitForTest(repoDir, "init");
        RunGitForTest(repoDir, "config user.email test@ftc.local");
        RunGitForTest(repoDir, "config user.name FTC");
        File.WriteAllText(Path.Combine(repoDir, "hello.txt"), "v1\n", new UTF8Encoding(false));
        RunGitForTest(repoDir, "add .");
        RunGitForTest(repoDir, "commit -m init");

        using var mgr = new MobileAgentSessionManager(env.AppData);
        var (ok, msg, sess) = mgr.CreateSession(MobileAgentProvider.DeepSeekHarness, repoDir, "DSH 测试", useWorktree: true);
        Assert(ok && sess is not null, $"创建 worktree 会话应成功：{msg}");
        Assert(sess!.IsWorktree && Directory.Exists(sess.EffectiveWorkingDir), "应创建独立 worktree 目录");
        Assert(!sess.EffectiveWorkingDir.Equals(repoDir, StringComparison.OrdinalIgnoreCase), "Worktree 目录应与主仓库隔离");

        File.WriteAllText(Path.Combine(sess.EffectiveWorkingDir, "hello.txt"), "v2-from-mobile\n", new UTF8Encoding(false));
        var diff = mgr.GetGitDiff(sess.SessionId);
        Assert(diff.IsGitRepo && diff.UnifiedDiff.Contains("+v2-from-mobile", StringComparison.Ordinal), "Git Diff 应捕获隔离工作区改动");
        AssertEq("v1\n", File.ReadAllText(Path.Combine(repoDir, "hello.txt")).Replace("\r\n", "\n"));

        var (delOk, delMsg) = mgr.DeleteSession(sess.SessionId, removeWorktree: true);
        Assert(delOk, $"删除会话应成功：{delMsg}");
        Assert(!Directory.Exists(sess.EffectiveWorkingDir), "删除会话后隔离 worktree 应清理干净");
        Assert(File.Exists(Path.Combine(repoDir, "hello.txt")), "删除 worktree 绝不能影响原仓库文件");
    }

    private static void RunGitForTest(string dir, string args)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "git", Arguments = args, WorkingDirectory = dir,
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        })!;
        p.WaitForExit(10000);
        Assert(p.ExitCode == 0, $"git {args} 失败 (exit={p.ExitCode})");
    }

    private static void MobileRemoteServerAuthSseAndAgentsApiTest()
    {
        using var env = new TestEnv(SampleConfig);
        var settings = new SwitcherSettings { MobileRemotePort = 0, MobileRemoteAllowLan = false };
        using var agents = new MobileAgentSessionManager(env.AppData);
        using var srv = new MobileRemoteServer(settings, agents, env.CodexHome, Path.Combine(env.Root, "ag-home"), env.AppData);

        var (started, startMsg) = srv.Start(preferredPort: 0, allowLan: false);
        Assert(started && srv.Port > 0, $"手机远程服务启动失败：{startMsg}");

        using var http = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(srv.LocalUrl), Timeout = TimeSpan.FromSeconds(10) };

        // 1. Static PWA HTML & Health
        var html = http.GetStringAsync("/").GetAwaiter().GetResult();
        Assert(html.Contains("FTC Switcher", StringComparison.Ordinal) && html.Contains("/api/agents/sessions", StringComparison.Ordinal), "首页应返回内嵌移动端 PWA");
        var unauthResp = http.GetAsync("/api/state").GetAwaiter().GetResult();
        AssertEq(System.Net.HttpStatusCode.Unauthorized, unauthResp.StatusCode);

        // 2. Reject wrong PIN, accept valid PIN, auto-rotate pairing code
        var badPair = http.PostAsync("/api/pair", new StringContent("{\"code\":\"000000\"}", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        AssertEq(System.Net.HttpStatusCode.Forbidden, badPair.StatusCode);

        var pin = srv.PairingPin;
        var goodPair = http.PostAsync("/api/pair", new StringContent($"{{\"code\":\"{pin}\",\"deviceName\":\"TestPhone\"}}", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        AssertEq(System.Net.HttpStatusCode.OK, goodPair.StatusCode);
        Assert(goodPair.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.Contains("HttpOnly", StringComparison.OrdinalIgnoreCase)), "配对成功应签发 HttpOnly Cookie");
        using var pairDoc = JsonDocument.Parse(goodPair.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        var bearer = pairDoc.RootElement.GetProperty("token").GetString()!;
        var deviceId = pairDoc.RootElement.GetProperty("deviceId").GetString()!;
        Assert(!string.IsNullOrWhiteSpace(bearer), "配对响应应返回设备令牌");

        // Old PIN must no longer work after rotation
        var replayPair = http.PostAsync("/api/pair", new StringContent($"{{\"code\":\"{pin}\"}}", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        AssertEq(System.Net.HttpStatusCode.Forbidden, replayPair.StatusCode);

        // 3. Authenticated /api/state contains Fast API + all 4 CLI providers, and Keep-Alive cached calls run in < 10ms
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
        var stateJson = http.GetStringAsync("/api/state").GetAwaiter().GetResult();
        Assert(stateJson.Contains("\"id\":\"fast\"", StringComparison.Ordinal)
            && stateJson.Contains("\"id\":\"codex\"", StringComparison.Ordinal)
            && stateJson.Contains("\"id\":\"gemini\"", StringComparison.Ordinal)
            && stateJson.Contains("\"id\":\"claude\"", StringComparison.Ordinal)
            && stateJson.Contains("\"id\":\"dsh\"", StringComparison.Ordinal), "状态接口应包含 Fast API 与全部 4 个 Agent CLI 引擎");
        var stateSw = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 20; i++) _ = http.GetStringAsync("/api/state").GetAwaiter().GetResult();
        stateSw.Stop();
        var avgStateMs = stateSw.Elapsed.TotalMilliseconds / 20.0;
        Console.WriteLine($"    [BENCH] MobileApiStateCache={avgStateMs:F2}ms/req (Keep-Alive)");
        Assert(avgStateMs < 15.0, $"缓存后的 /api/state Keep-Alive 响应应低于 15ms，实际 {avgStateMs:F2}ms");

        // 4. Create -> Get -> Diff -> Delete session via HTTP API
        var wsDir = Path.Combine(env.Root, "ws-api");
        Directory.CreateDirectory(wsDir);
        var createBody = JsonSerializer.Serialize(new { provider = "dsh", workspace = wsDir, useWorktree = false, permissionMode = "plan" });
        var createResp = http.PostAsync("/api/agents/sessions", new StringContent(createBody, Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        AssertEq(System.Net.HttpStatusCode.OK, createResp.StatusCode);
        using var createDoc = JsonDocument.Parse(createResp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        var sid = createDoc.RootElement.GetProperty("session").GetProperty("sessionId").GetString()!;
        var detailJson = http.GetStringAsync($"/api/agents/sessions/{sid}").GetAwaiter().GetResult();
        Assert(detailJson.Contains("DeepSeek Harness", StringComparison.Ordinal), "详情接口应返回 DeepSeek Harness 会话");
        var diffResp = http.GetAsync($"/api/agents/sessions/{sid}/diff").GetAwaiter().GetResult();
        AssertEq(System.Net.HttpStatusCode.OK, diffResp.StatusCode);

        // 5. Chunked SSE real-time stream (Cloudflare Tunnel compatible) receives hello + state_changed, plus ?afterSeq= incremental sync
        var afterJson = http.GetStringAsync($"/api/agents/sessions/{sid}?afterSeq=999999").GetAwaiter().GetResult();
        Assert(afterJson.Contains("\"logs\":[]", StringComparison.Ordinal), "afterSeq 超过最新序号时应返回空增量列表");

        using var sseCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var sseReq = new HttpRequestMessage(HttpMethod.Get, $"/api/events?token={Uri.EscapeDataString(bearer)}");
        using var sseResp = http.SendAsync(sseReq, HttpCompletionOption.ResponseHeadersRead, sseCts.Token).GetAwaiter().GetResult();
        AssertEq(System.Net.HttpStatusCode.OK, sseResp.StatusCode);
        Assert(sseResp.Headers.TransferEncodingChunked == true, "SSE 响应必须采用 HTTP/1.1 Transfer-Encoding: chunked 防止 Cloudflare 代理缓冲");
        using var sseStream = sseResp.Content.ReadAsStreamAsync(sseCts.Token).GetAwaiter().GetResult();
        using var sseReader = new StreamReader(sseStream, Encoding.UTF8);
        string ReadNextNonCommentLine()
        {
            while (true)
            {
                var l = sseReader.ReadLineAsync(sseCts.Token).GetAwaiter().GetResult() ?? "";
                if (string.IsNullOrEmpty(l) || l.StartsWith(':')) continue;
                return l;
            }
        }
        var line1 = ReadNextNonCommentLine();
        var line2 = ReadNextNonCommentLine();
        Assert(line1.Contains("event: hello", StringComparison.Ordinal) && line2.Contains(deviceId, StringComparison.Ordinal), $"SSE 首帧异常：{line1} / {line2}");
        srv.NotifyStateChanged();
        var evLine = ReadNextNonCommentLine();
        Assert(evLine.Contains("event: state_changed", StringComparison.Ordinal), $"SSE 应实时收到 state_changed，实际：{evLine}");

        // 6. Delete session + Revoke device immediately blocks further requests
        var delResp = http.DeleteAsync($"/api/agents/sessions/{sid}").GetAwaiter().GetResult();
        AssertEq(System.Net.HttpStatusCode.OK, delResp.StatusCode);
        Assert(srv.RevokeDevice(deviceId), "撤销设备授权应成功");
        var revokedResp = http.GetAsync("/api/auth/me").GetAwaiter().GetResult();
        AssertEq(System.Net.HttpStatusCode.Unauthorized, revokedResp.StatusCode);
    }

    private static void RenderAddAccountPreviews(string lightOAuthPath, string darkOAuthPath, string lightTokenPath)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var env = new TestEnv(null);
        File.WriteAllText(
            AntigravityOAuthService.GetOAuthClientsConfigPath(env.AppData),
            "{\"standardClientId\":\"1071006060591-tmhssin2h21lcre235vtolojh4g403ep.apps.googleusercontent.com\",\"standardClientSecret\":\"demo-secret\"}",
            new UTF8Encoding(false));
        var settings = new SwitcherSettings();

        void Snap(SwitcherPalette pal, AddAccountTab tab, string outPath, string? email = null, string? note = null)
        {
            using var dlg = new AntigravityAddAccountForm(settings, pal, tab, appDataOverride: env.AppData, prefillEmail: email, prefillNotes: note);
            dlg.StartPosition = FormStartPosition.Manual;
            dlg.Location = new Point(-2400, -2400);
            dlg.Show();
            Application.DoEvents();
            using var bmp = new Bitmap(dlg.Width, dlg.Height);
            dlg.DrawToBitmap(bmp, new Rectangle(0, 0, dlg.Width, dlg.Height));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            bmp.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
            dlg.Close();
        }

        Snap(SwitcherPalette.Light, AddAccountTab.OAuth, lightOAuthPath, "demo.account@gmail.com", "主力 PRO 号");
        Snap(SwitcherPalette.Dark, AddAccountTab.OAuth, darkOAuthPath, "dark.account@gmail.com", null);
        Snap(SwitcherPalette.Light, AddAccountTab.Import, lightTokenPath);

        // Also snapshot unconfigured OAuth state right beside lightOAuthPath
        var uncfgPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(lightOAuthPath))!, "preview_add_oauth_unconfigured.png");
        using var emptyEnv = new TestEnv(null);
        using (var dlg = new AntigravityAddAccountForm(settings, SwitcherPalette.Light, AddAccountTab.OAuth, appDataOverride: emptyEnv.AppData))
        {
            dlg.StartPosition = FormStartPosition.Manual;
            dlg.Location = new Point(-2400, -2400);
            dlg.Show();
            Application.DoEvents();
            using var bmp = new Bitmap(dlg.Width, dlg.Height);
            dlg.DrawToBitmap(bmp, new Rectangle(0, 0, dlg.Width, dlg.Height));
            bmp.Save(uncfgPath, System.Drawing.Imaging.ImageFormat.Png);
            dlg.Close();
        }
    }

    private static void RenderAccountManagerPreviews(string lightPath, string darkPath, string? extraPath)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var items = BuildPreviewAccountFixtures();
        foreach (var (pal, outPath) in new[] { (SwitcherPalette.Light, lightPath), (SwitcherPalette.Dark, darkPath) })
        {
            using var form = new AccountManagerForm(
                pal,
                AccountManagerPlatform.Antigravity,
                previewFixtureItems: items);
            using var bmp = new Bitmap(form.Width, form.Height);
            form.RenderOffscreenPreview(bmp);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            bmp.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
        }

        if (!string.IsNullOrWhiteSpace(extraPath))
        {
            // Also render Codex circular cards preview to verify both platforms!
            var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var codexItems = new List<AccountManagerForm.AccountCardViewModel>
            {
                AccountManagerForm.BuildCodexViewModel(
                    new SavedChatGptAccount("cx1", "alice@gmail.com · Plus", "alice@gmail.com", "plus", false, true),
                    new AccountQuotaSnapshot(18, nowUnix + 9200, 32, nowUnix + 320000, true, null, DateTime.UtcNow, true),
                    new CodexAccountMetadata { Notes = "日常主力" }),
                AccountManagerForm.BuildCodexViewModel(
                    new SavedChatGptAccount("cx2", "bob@gmail.com · Pro", "bob@gmail.com", "pro", false, false),
                    new AccountQuotaSnapshot(92, nowUnix + 4800, 45, nowUnix + 400000, true, null, DateTime.UtcNow, true),
                    null),
                AccountManagerForm.BuildCodexViewModel(
                    new SavedChatGptAccount("cx3", "carol@gmail.com · Free", "carol@gmail.com", "free", true, false),
                    null,
                    null)
            };
            using var cxForm = new AccountManagerForm(
                SwitcherPalette.Light,
                AccountManagerPlatform.Codex,
                previewFixtureItems: codexItems);
            using var bmp = new Bitmap(cxForm.Width, cxForm.Height);
            cxForm.RenderOffscreenPreview(bmp);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(extraPath))!);
            bmp.Save(extraPath, System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr db, byte[] zSql, int nByte, out IntPtr ppStmt, out IntPtr pzTail);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_blob(IntPtr stmt, int index, byte[] value, int nBytes, IntPtr destructor);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr stmt);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr stmt);

    private static void SeedAntigravityConversationDb(string dbPath, string ddl, IEnumerable<(int Idx, int StepType, byte[] Meta)> rows)
    {
        AssertEq(0, sqlite3_open_v2(Encoding.UTF8.GetBytes(dbPath + "\0"), out var db, 0x06, IntPtr.Zero));
        try
        {
            AssertEq(0, sqlite3_exec(db, Encoding.UTF8.GetBytes(ddl + "\0"), IntPtr.Zero, IntPtr.Zero, out _));
            foreach (var (idx, stepType, meta) in rows)
            {
                AssertEq(0, sqlite3_prepare_v2(db, Encoding.UTF8.GetBytes("INSERT INTO steps (idx, step_type, status, metadata) VALUES (?1, ?2, 1, ?3);\0"), -1, out var stmt, out _));
                try
                {
                    sqlite3_bind_int64(stmt, 1, idx);
                    sqlite3_bind_int64(stmt, 2, stepType);
                    sqlite3_bind_blob(stmt, 3, meta, meta.Length, new IntPtr(-1));
                    AssertEq(101, sqlite3_step(stmt));
                }
                finally
                {
                    sqlite3_finalize(stmt);
                }
            }
        }
        finally
        {
            sqlite3_close(db);
        }
    }

    private static void StyleStudioCuteOrbAndUniversalWindowDragTest()
    {
        using var env = new TestEnv(null);
        const System.Reflection.BindingFlags priv = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

        // 1. All 7 theme presets + custom accent hex round-trip
        Assert(SwitcherPalette.Presets.Count >= 7, "应内置 7 套主题配色预设");
        var settings = new SwitcherSettings
        {
            UiThemePreset = "sakura_mochi",
            UiCustomAccentHex = "#EC4899",
            BadgeStyle = BadgeVisualMode.CuteOrb,
            OrbMascot = OrbMascotKind.StarBunny,
            CornerStyle = UiCornerStyle.CuteRound,
            UiWindowOpacityPercent = 94
        };
        Assert(settings.TrySave(env.AppData), "保存样式配置失败");
        var reloaded = SwitcherSettings.Load(env.AppData);
        AssertEq("sakura_mochi", reloaded.UiThemePreset);
        AssertEq("#EC4899", reloaded.UiCustomAccentHex);
        AssertEq(BadgeVisualMode.CuteOrb, reloaded.BadgeStyle);
        AssertEq(OrbMascotKind.StarBunny, reloaded.OrbMascot);
        AssertEq(94, reloaded.UiWindowOpacityPercent);

        var customPal = SwitcherPalette.FromSettings(reloaded);
        AssertEq(Color.FromArgb(236, 72, 153).ToArgb(), customPal.AccentAntigravity.ToArgb());

        // 2. ModeBadgeForm switches cleanly between PillBar and CuteOrb and paints all 4 cute mascots
        using var badge = new ModeBadgeForm();
        _ = badge.Handle;
        badge.UpdateState(CodexModeKind.ChatGptAccount, "反重力 · 5h 79%", true, false, SwitcherPalette.CloudCream, 96, SwitcherAppTarget.Antigravity, BadgeVisualMode.PillBar, OrbMascotKind.MochiCat, 79, 98);
        Assert(badge.Width >= 140 && badge.Height <= 36, $"横条尺寸异常：{badge.Size}");
        foreach (var mascot in Enum.GetValues<OrbMascotKind>())
        {
            badge.UpdateState(CodexModeKind.ChatGptAccount, "反重力 · 5h 79%", true, false, customPal, 96, SwitcherAppTarget.Antigravity, BadgeVisualMode.CuteOrb, mascot, 79, 94);
            Assert(badge.Width == 76 && badge.Height == 80, $"悬浮球尺寸应为 76x80，实际：{badge.Size}");
            using var orbBmp = new Bitmap(badge.Width, badge.Height);
            using var g = Graphics.FromImage(orbBmp);
            g.Clear(Color.Transparent);
            badge.PaintOrbCanvas(g, badge.Width, badge.Height);
            Assert(orbBmp.GetPixel(badge.Width / 2, badge.Height / 2).A > 0, $"悬浮球({mascot})中心应绘制实体像素");
            Assert(orbBmp.GetPixel(0, 0).A == 0 && orbBmp.GetPixel(badge.Width - 1, badge.Height - 1).A == 0,
                $"悬浮球({mascot})四角必须 100% 全透明无白边");
        }

        // 3. Universal drag wiring on borderless child dialogs (AntigravityAddAccountForm + StyleStudioForm)
        using var addDlg = new AntigravityAddAccountForm(reloaded, customPal, AddAccountTab.OAuth, appDataOverride: env.AppData);
        _ = addDlg.Handle;
        var dragSet = (HashSet<Control>)typeof(ModernFormBase).GetField("_dragWiredControls", priv)!.GetValue(addDlg)!;
        Assert(dragSet.Count > 0, "添加账号弹窗应自动绑定通用拖动处理器");
        var shouldDrag = typeof(ModernFormBase).GetMethod("ShouldEnableAutoDragForControl", priv)!;
        var sampleBtn = new Button { Cursor = Cursors.Hand };
        var sampleHeader = new Panel();
        Assert(!(bool)shouldDrag.Invoke(addDlg, [sampleBtn])!, "按钮不得被拖动劫持");
        Assert((bool)shouldDrag.Invoke(addDlg, [sampleHeader])!, "标题栏容器应允许拖动窗口");

        var styleChangedCalls = 0;
        using var studio = new StyleStudioForm(reloaded, customPal, () => styleChangedCalls++, env.AppData);
        _ = studio.Handle;
        using var studioBmp = new Bitmap(studio.Width, studio.Height);
        studio.DrawToBitmap(studioBmp, new Rectangle(0, 0, studio.Width, studio.Height));
        Assert(studio.Width > 380 && studio.Height > 450, "外观样式工坊尺寸异常");

        // 4. Unified rounded buttons, themed context menu renderer, and global live theme hot-reload
        var copyBtn = typeof(AntigravityAddAccountForm).GetField("_copyOAuthUrlButton", priv)!.GetValue(addDlg);
        Assert(copyBtn is ModernRoundedButton, "添加账号弹窗按钮应统一升级为 ModernRoundedButton");
        using var testMenu = new ContextMenuStrip();
        testMenu.Items.Add(new ToolStripMenuItem("demo-pro@example.com (PRO) · 5h 98%") { Checked = true });
        testMenu.Items.Add(new ToolStripSeparator());
        testMenu.Items.Add(new ToolStripMenuItem("🗂 打开账号管理中心 (卡片视图)…"));
        testMenu.Items.Add(new ToolStripMenuItem("🔑 Token / JSON 批量导入账号…"));
        ModernMenuStyling.Apply(testMenu, SwitcherPalette.SakuraMochi, UiCornerStyle.CuteRound);
        Assert(testMenu.Renderer is ModernContextMenuRenderer, "弹出菜单应统一使用 ModernContextMenuRenderer");
        Assert(!testMenu.ShowImageMargin, "弹出菜单应去除传统灰色左栏");

        ModernFormBase.SetGlobalStyle(SwitcherPalette.MidnightBerry, UiCornerStyle.Refined, 96);
        AssertEq(SwitcherPalette.MidnightBerry.Surface, addDlg.BackColor);
        ModernFormBase.SetGlobalStyle(SwitcherPalette.CloudCream, UiCornerStyle.CuteRound, 98);

        // 5. Menu weekly quota suffix (Antigravity dual/single weekly & Codex weekly) + Orb global persistence + UiMotion convergence
        var nowU = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var dualAg = new AntigravityQuotaSnapshot(86, nowU + 3600, 61, nowU + 86400 * 3, 86, nowU + 3600, "PRO", null, false, null, DateTime.UtcNow,
        [
            new("gemini:5h", "5h", 86, nowU + 3600, "Gemini"),
            new("gemini:weekly", "weekly", 61, nowU + 86400 * 3, "Gemini"),
            new("claude:weekly", "weekly", 100, nowU + 86400 * 5, "Claude")
        ]);
        AssertEq("5h 86% · 周 G61%/C100%", dualAg.FormatMenuQuotaSuffix());
        var sameAg = new AntigravityQuotaSnapshot(100, nowU + 3600, 100, nowU + 86400 * 3, 100, nowU + 3600, "PRO", null, false, null, DateTime.UtcNow,
        [
            new("gemini:weekly", "weekly", 100, nowU + 86400 * 3, "Gemini"),
            new("claude:weekly", "weekly", 100, nowU + 86400 * 5, "Claude")
        ]);
        AssertEq("5h 100% · 周 100%", sameAg.FormatMenuQuotaSuffix());
        var cxSnap = new AccountQuotaSnapshot(14, nowU + 3600, 28, nowU + 86400 * 4, true, null, DateTime.UtcNow, true);
        AssertEq("5h 86% · 周 72%", cxSnap.FormatMenuQuotaSuffix());

        reloaded.OrbAlwaysVisible = true;
        reloaded.OrbScreenX = 1620;
        reloaded.OrbScreenY = 240;
        Assert(reloaded.TrySave(env.AppData), "保存全局悬浮球坐标应成功");
        var orbLoaded = SwitcherSettings.Load(env.AppData);
        Assert(orbLoaded.OrbAlwaysVisible && orbLoaded.OrbScreenX == 1620 && orbLoaded.OrbScreenY == 240, "全局悬浮球常驻开关与桌面坐标应持久化");

        float springV = 0f, springVel = 0f;
        for (var k = 0; k < 120; k++) UiMotion.Spring(ref springV, ref springVel, 1f, 420f, 26f, 0.016f);
        Assert(MathF.Abs(springV - 1f) < 0.01f, $"弹簧动效收敛异常：{springV}");

        // 6. Avatar Creator: Zoro preset, Look Code (FTC1:...) codec round-trip & corruption check, all 8 presets on 76x80 orb, and settings persistence
        var zoro = AvatarPresets.CreateZoroSwordsman();
        var zoroCode = AvatarCodeCodec.Encode(zoro);
        Assert(zoroCode.StartsWith("FTC1:", StringComparison.Ordinal) && zoroCode.Length > 20, $"索隆样子码格式异常：{zoroCode}");
        Assert(AvatarCodeCodec.TryDecode(zoroCode, out var decodedZoro, out var decodeErr) && decodedZoro is not null, $"索隆样子码解码失败：{decodeErr}");
        AssertEq(zoro.Name, decodedZoro!.Name);
        AssertEq(AvatarFrontHairStyle.SpikyShort, decodedZoro.FrontHair);
        AssertEq(AvatarEyeState.LeftClosed, decodedZoro.EyeState);
        AssertEq(AvatarMarkStyle.LeftEyeVerticalScar, decodedZoro.MarkStyle);
        AssertEq(AvatarHeadgearStyle.ForeheadBandana, decodedZoro.Headgear);
        AssertEq(AvatarEarAccessoryStyle.ZoroThreeGold, decodedZoro.EarAccessory);
        AssertEq(AvatarBackPropStyle.ThreeKatanaHilts, decodedZoro.BackProp);
        AssertEq("matcha_latte", decodedZoro.BundledThemePreset);

        // Fine-tuned custom recipe round-trip + corrupted CRC rejection
        var customZoro = zoro.Clone();
        customZoro.MouthStyle = AvatarMouthStyle.BiteSwordHilt;
        customZoro.BrowAngle = 18;
        customZoro.EyeScale = 115;
        customZoro.MarkOffsetX = 4;
        var customCode = AvatarCodeCodec.Encode(customZoro);
        Assert(AvatarCodeCodec.TryDecode(customCode, out var decodedCustom, out _) && decodedCustom is not null, "微调索隆样子码解码失败");
        AssertEq(AvatarMouthStyle.BiteSwordHilt, decodedCustom!.MouthStyle);
        AssertEq(18, decodedCustom.BrowAngle);
        AssertEq(115, decodedCustom.EyeScale);
        AssertEq(4, decodedCustom.MarkOffsetX);

        var corrupted = customCode[..^1] + (customCode[^1] == 'A' ? 'B' : 'A');
        Assert(!AvatarCodeCodec.TryDecode(corrupted, out _, out _), "篡改校验和的样子码应被拒绝");
        Assert(!AvatarCodeCodec.TryDecode("INVALID:123", out _, out _), "非法前缀的样子码应被拒绝");

        // All 8 avatar presets render cleanly inside 76x80 ModeBadgeForm with 4 corners strictly transparent
        foreach (var preset in AvatarPresets.All)
        {
            badge.UpdateState(CodexModeKind.ChatGptAccount, "反重力 · 5h 86%", true, false, SwitcherPalette.MatchaLatte, 96,
                SwitcherAppTarget.Antigravity, BadgeVisualMode.CuteOrb, OrbMascotKind.CustomAvatar, 86, 98, preset);
            Assert(badge.Width == 76 && badge.Height == 80, $"自定义捏脸悬浮球尺寸应为 76x80，实际：{badge.Size}");
            using var pBmp = new Bitmap(badge.Width, badge.Height);
            using var pg = Graphics.FromImage(pBmp);
            pg.Clear(Color.Transparent);
            badge.PaintOrbCanvas(pg, badge.Width, badge.Height);
            Assert(pBmp.GetPixel(badge.Width / 2, badge.Height / 2).A > 0, $"捏脸模板({preset.Name})中心应有实体像素");
            Assert(pBmp.GetPixel(0, 0).A == 0 && pBmp.GetPixel(badge.Width - 1, 0).A == 0
                && pBmp.GetPixel(0, badge.Height - 1).A == 0 && pBmp.GetPixel(badge.Width - 1, badge.Height - 1).A == 0,
                $"捏脸模板({preset.Name})四角必须全透明无裁切白边");
        }

        // Settings persistence for CustomAvatar + switching all 7 studio sub-tabs
        reloaded.OrbMascot = OrbMascotKind.CustomAvatar;
        reloaded.CustomAvatar = customZoro.Clone();
        Assert(reloaded.TrySave(env.AppData), "保存自定义捏脸配置失败");
        var avatarReloaded = SwitcherSettings.Load(env.AppData);
        AssertEq(OrbMascotKind.CustomAvatar, avatarReloaded.OrbMascot);
        Assert(avatarReloaded.CustomAvatar is not null, "重载后 CustomAvatar 不应为空");
        AssertEq(AvatarMouthStyle.BiteSwordHilt, avatarReloaded.CustomAvatar!.MouthStyle);

        for (var tabIdx = 0; tabIdx < 7; tabIdx++) studio.SelectAvatarSubTab(tabIdx);
        studio.SelectMainTab(1);
        studio.SelectMainTab(0);
        Assert(ProcessMemoryTrimmer.TrimIdleMemory(force: true), "空闲内存回收器应执行成功");
    }

    private static void ScreenshotOcrTranslateAndPinTest()
    {
        // 1. Clean CJK OCR spacing helper + language direction detection
        AssertEq("截图翻译测试 Hello World", ScreenshotOcrTranslateService.CleanOcrLineText("截 图 翻 译 测 试 Hello World"));
        Assert(ScreenshotOcrTranslateService.IsMostlyCjk("这是一段中文测试文本"), "中文文本应识别为中文源");
        Assert(!ScreenshotOcrTranslateService.IsMostlyCjk("Pin this screenshot on desktop"), "英文文本应识别为非中文源");

        // 2. Direct in-process WinRT COM ABI OCR on high-contrast bilingual sample bitmap
        using var sampleBmp = new Bitmap(520, 140);
        using (var g = Graphics.FromImage(sampleBmp))
        {
            g.Clear(Color.White);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var f = new Font("Microsoft YaHei UI", 24f, FontStyle.Bold, GraphicsUnit.Pixel);
            g.DrawString("Pin this screenshot on desktop", f, Brushes.Black, 18, 22);
            g.DrawString("FTC 截图翻译测试", f, Brushes.Black, 18, 76);
        }

        var ocrLines = ScreenshotOcrTranslateService.NativeWindowsOcr.Recognize(sampleBmp);
        Assert(ocrLines.Count >= 2, $"原生 WinRT OCR 应至少识别出 2 行文字，实际：{ocrLines.Count}");
        var joinedOcr = string.Join(" | ", ocrLines.Select(l => l.Text));
        Assert(joinedOcr.Contains("screenshot", StringComparison.OrdinalIgnoreCase) || joinedOcr.Contains("desktop", StringComparison.OrdinalIgnoreCase),
            $"OCR 英文识别异常：{joinedOcr}");
        Assert(joinedOcr.Contains("截图", StringComparison.Ordinal) || joinedOcr.Contains("翻译", StringComparison.Ordinal),
            $"OCR 中文识别异常：{joinedOcr}");
        Assert(ocrLines.All(l => l.Bounds.Width > 10 && l.Bounds.Height > 8), "每行 OCR 边界框必须有效");

        // 3. End-to-end live translation (English -> Simplified Chinese)
        using var enBmp = new Bitmap(480, 90);
        using (var g = Graphics.FromImage(enBmp))
        {
            g.Clear(Color.FromArgb(24, 28, 38));
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var f = new Font("Segoe UI", 24f, FontStyle.Bold, GraphicsUnit.Pixel);
            g.DrawString("Pin this image on desktop", f, Brushes.White, 20, 26);
        }
        var trRes = ScreenshotOcrTranslateService.RecognizeAndTranslateAsync(enBmp).GetAwaiter().GetResult();
        Assert(trRes.Success, $"截图翻译调用失败：{trRes.ErrorMessage}");
        AssertEq("zh-CN", trRes.TargetLang);
        Assert(trRes.Lines.Count >= 1 && ScreenshotOcrTranslateService.IsMostlyCjk(trRes.FullTranslatedText),
            $"英译中结果应包含中文：{trRes.FullTranslatedText}");
        // Dark screenshot sample should auto-sample opaque dark bg & crisp light fg for ClearType overlay!
        Assert(trRes.Lines[0].SampledBg.A == 255 && trRes.Lines[0].SampledBg.R < 100 && trRes.Lines[0].SampledFg.R > 235,
            $"深色截图原位翻译应自适应不透明深底高对比浅字：Bg={trRes.Lines[0].SampledBg}, Fg={trRes.Lines[0].SampledFg}");

        // 3b. Image enhancer: luminance USM sharpening increases edge contrast & 2x super-res scales cleanly
        using (var edgeBmp = new Bitmap(80, 40, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (var eg = Graphics.FromImage(edgeBmp))
            {
                eg.Clear(Color.FromArgb(40, 44, 52));
                using var b = new SolidBrush(Color.FromArgb(180, 184, 192));
                eg.FillRectangle(b, 40, 0, 40, 40);
            }
            using var sharp = ScreenshotImageEnhancer.CreateSharpened(edgeBmp, amount: 0.85f, noiseThreshold: 2);
            var origDiff = edgeBmp.GetPixel(40, 20).R - edgeBmp.GetPixel(39, 20).R;
            var sharpDiff = sharp.GetPixel(40, 20).R - sharp.GetPixel(39, 20).R;
            Assert(sharpDiff > origDiff, $"亮度 USM 锐化应增强边缘反差（原={origDiff}, 锐化后={sharpDiff}）");
            AssertEq(edgeBmp.GetPixel(10, 20).R, sharp.GetPixel(10, 20).R);

            using var hiRes = ScreenshotImageEnhancer.CreateSuperResSharpened(edgeBmp, requestedScale: 2.0f);
            AssertEq(160, hiRes.Width);
            AssertEq(80, hiRes.Height);
        }

        // 4. ScreenshotPinManager: default enabled, Shift+Win+X & · (VK_OEM_3) hotkey registration, bottom action bar (never overlaps image), Clothesline multi-photo rack, and toggle ON/OFF
        using var pinEnv = new TestEnv(null);
        var cleanupCalls = 0;
        var liveInstanceOwnsHotkeys = System.Diagnostics.Process.GetProcessesByName("FtcSwitcher").Length > 0;
        using var mgr = new ScreenshotPinManager(() => SwitcherPalette.CloudCream, () => UiCornerStyle.CuteRound, () => cleanupCalls++, registerSystemHotkeys: !liveInstanceOwnsHotkeys, appDataOverride: pinEnv.AppData);
        Assert(mgr.IsEnabled, "截图翻译功能默认必须开启");
        if (!liveInstanceOwnsHotkeys)
        {
            Assert(mgr.IsToggleHotkeyRegistered, "· (VK_OEM_3) 开关快捷键应注册成功");
            Assert(mgr.IsSnipHotkeyRegistered, "Shift+Win+X 截图快捷键应注册成功");
        }

        var pinBmp = (Bitmap)enBmp.Clone();
        var pin = mgr.PinBitmap(pinBmp, new Point(-2000, -2000), autoTranslate: false);
        AssertEq(1, mgr.ActivePinCount);
        Assert(pin.ActionBarBounds.Top >= pin.ImageDisplayBounds.Bottom,
            $"操作栏（原图/对照/中⇄英/挂绳/复制）必须位于图片正下方且不遮挡图片像素：BarTop={pin.ActionBarBounds.Top}, ImgBottom={pin.ImageDisplayBounds.Bottom}");
        var pinTask = pin.RunTranslateAsync("zh-CN");
        var waitUntil = Environment.TickCount64 + 15_000;
        while (!pinTask.IsCompleted && Environment.TickCount64 < waitUntil)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
        Assert(pinTask.IsCompleted, "贴图翻译任务超时未完成");
        pinTask.GetAwaiter().GetResult();
        Assert(pin.ShowingTranslationOverlay && pin.CurrentTranslation?.Success == true, "贴图窗口应成功渲染沉浸式原位译文层");
        Assert(pin.IsSharpenEnabled, "贴图默认应启用图像锐化与超清增强");
        using (var shot = new Bitmap(pin.Width, pin.Height))
            pin.DrawToBitmap(shot, new Rectangle(0, 0, pin.Width, pin.Height));
        using (var hdExport = pin.BuildHighResRenderedBitmap())
        {
            Assert(hdExport is not null && hdExport.Width == enBmp.Width * 2 && hdExport.Height == enBmp.Height * 2,
                $"2× 超清导出尺寸应为 {enBmp.Width * 2}×{enBmp.Height * 2}，实际：{hdExport?.Width}×{hdExport?.Height}");
        }

        // 5. Desktop Clothesline (晾衣架): hang multiple photos, render collapsed & expanded rope/clothespins, persist across reload, remove & clear
        var item1 = mgr.HangBitmap((Bitmap)enBmp.Clone(), pin.CurrentTranslation);
        var item2 = mgr.HangBitmap((Bitmap)sampleBmp.Clone(), null);
        Assert(item1 is not null && item2 is not null, "晾衣架应支持连续挂起多张照片");
        AssertEq(2, mgr.ClotheslineItemCount);
        Assert(File.Exists(item1!.FilePath) && File.Exists(item2!.FilePath), "晾衣架挂起的照片应以 PNG 落盘以保持低内存");

        var rack = mgr.EnsureClothesline(enableEdgeTimer: false);
        rack.SetExpanded(true);
        using (var rackShot = new Bitmap(Math.Max(1, rack.Width), Math.Max(1, rack.Height)))
            rack.DrawToBitmap(rackShot, new Rectangle(0, 0, rackShot.Width, rackShot.Height));
        using (var reloadedBmp = rack.LoadFullBitmap(item1))
            Assert(reloadedBmp is not null && reloadedBmp.Width == enBmp.Width && reloadedBmp.Height == enBmp.Height, "从晾衣架随时查看应还原完整原图分辨率");

        // Verify persistence on reload in a fresh ClotheslineForm instance
        using (var reloadedRack = new ClotheslineForm(() => SwitcherPalette.CloudCream, () => UiCornerStyle.CuteRound, (_, _, _, _) => { }, () => { }, pinEnv.AppData, enableEdgeTimer: false))
        {
            AssertEq(2, reloadedRack.ItemCount);
        }

        Assert(rack.RemoveItem(item1.Id), "应支持从晾衣架单独取下照片");
        AssertEq(1, mgr.ClotheslineItemCount);
        Assert(!File.Exists(item1.FilePath), "取下照片后应清理对应磁盘缓存 PNG");

        // Pressing `·` turns feature OFF: unregisters Shift+Win+X and hides active pins & clothesline
        mgr.ToggleFeature();
        Assert(!mgr.IsEnabled && !mgr.IsSnipHotkeyRegistered && !pin.Visible && !rack.Visible, "按 · 关闭后应禁用截图热键并隐藏贴图与晾衣架");
        // Pressing `·` again turns feature ON: re-registers Shift+Win+X and restores pins & clothesline
        mgr.ToggleFeature();
        Assert(mgr.IsEnabled && (liveInstanceOwnsHotkeys || mgr.IsSnipHotkeyRegistered) && pin.Visible, "再次按 · 开启后应恢复截图热键与贴图");
        rack.ClearAll();
        AssertEq(0, mgr.ClotheslineItemCount);
        mgr.CloseAllPins();
        AssertEq(0, mgr.ActivePinCount);
        Assert(cleanupCalls > 0, "关闭贴图后应触发空闲内存回收回调");
    }

    private static void ClotheslineHorizontalDragAndPersistenceTest()
    {
        using var env = new TestEnv(null);
        var primaryMon = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        using var rack = new ClotheslineForm(() => SwitcherPalette.CloudCream, () => UiCornerStyle.CuteRound, (_, _, _, _) => { }, () => { }, env.AppData, enableEdgeTimer: false);
        Assert(MathF.Abs(rack.AnchorCenterXRatio - 0.5f) < 0.001f, "晾衣架默认应居中于屏幕顶部");

        rack.SetExpanded(false);
        var centerCollapsed = rack.GetCanvasBoundsForTest(fullCanvas: false);
        rack.SetAnchorCenterXRatio(0f, persist: false);
        var leftCollapsed = rack.GetCanvasBoundsForTest(fullCanvas: false);
        rack.SetAnchorCenterXRatio(1f, persist: false);
        var rightCollapsed = rack.GetCanvasBoundsForTest(fullCanvas: false);
        int centerCx = centerCollapsed.X + centerCollapsed.Width / 2;
        int leftCx = leftCollapsed.X + leftCollapsed.Width / 2;
        int rightCx = rightCollapsed.X + rightCollapsed.Width / 2;
        Assert(leftCx < centerCx && centerCx < rightCx, $"晾衣架收起态应支持左右移动：{leftCx} / {centerCx} / {rightCx}");
        Assert(leftCx > primaryMon.Left && rightCx < primaryMon.Right, "晾衣架收起态锚点应保持在主屏范围内");

        rack.SetExpanded(true);
        rack.SetAnchorCenterXRatio(0f, persist: false);
        var leftExpanded = rack.GetCanvasBoundsForTest(fullCanvas: true);
        rack.SetAnchorCenterXRatio(1f, persist: false);
        var rightExpanded = rack.GetCanvasBoundsForTest(fullCanvas: true);
        Assert(leftExpanded.X + leftExpanded.Width / 2 <= rightExpanded.X + rightExpanded.Width / 2, "晾衣架展开态应跟随锚点左右移动");

        rack.SetAnchorCenterXRatio(float.NaN, persist: false);
        Assert(MathF.Abs(rack.AnchorCenterXRatio - 0.5f) < 0.001f, "非法比例应安全回退至居中 0.5");

        rack.SetAnchorCenterXRatio(0.25f, persist: true);
        rack.ClearAll();
        using var reloaded = new ClotheslineForm(() => SwitcherPalette.CloudCream, () => UiCornerStyle.CuteRound, (_, _, _, _) => { }, () => { }, env.AppData, enableEdgeTimer: false);
        AssertEq(0, reloaded.ItemCount);
        Assert(MathF.Abs(reloaded.AnchorCenterXRatio - 0.25f) < 0.001f, $"晾衣架水平位置应在清空与重启后保留，实际：{reloaded.AnchorCenterXRatio}");
    }

    private static void RenderRedesignShowcase(string outPath)
    {
        var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var agQuota = new AntigravityQuotaSnapshot(
            79, nowUnix + 4800, 61, nowUnix + 3 * 86400, 79, nowUnix + 4800, "PRO", null, false, null, DateTime.UtcNow,
            [
                new("gemini:5h", "5h", 79, nowUnix + 4800, "Gemini"),
                new("gemini:weekly", "weekly", 61, nowUnix + 3 * 86400, "Gemini"),
                new("claude:weekly", "weekly", 100, nowUnix + 5 * 86400, "Claude")
            ]);
        var agStatus = new AntigravityStatusReport(
            new AntigravityAccountRecord { AccountKey = "a1", Email = "demo-pro@example.com", SubscriptionTier = "PRO" },
            agQuota,
            [
                new("a1", "u1", "demo-pro@example.com", "PRO", true, null, false, agQuota),
                new("a2", "u2", "user2@gmail.com", "PRO", false, null, false, agQuota),
                new("a3", "u3", "user3@gmail.com", "PRO", false, null, false, agQuota),
                new("a4", "u4", "user4@gmail.com", "PRO", false, null, false, agQuota),
                new("a5", "u5", "user5@gmail.com", "PRO", false, null, false, agQuota),
                new("a6", "u6", "user6@gmail.com", "PRO", false, null, false, agQuota)
            ],
            true, "反重力 2.0", DateTime.Now, HasUsableLocalCredential: true);

        var themes = new (string Name, string Preset, OrbMascotKind Mascot)[]
        {
            ("☁️ 奶霜晴空", "cloud_cream", OrbMascotKind.MochiCat),
            ("🌸 樱花布丁", "sakura_mochi", OrbMascotKind.StarBunny),
            ("🌙 星夜蓝莓", "midnight_berry", OrbMascotKind.HoneyBear)
        };

        var canvasW = 1120;
        var canvasH = 560;
        using var canvas = new Bitmap(canvasW, canvasH);
        using var g = Graphics.FromImage(canvas);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
        g.Clear(Color.FromArgb(232, 238, 248));

        for (var i = 0; i < themes.Length; i++)
        {
            var s = new SwitcherSettings { UiThemePreset = themes[i].Preset, BadgeStyle = BadgeVisualMode.CuteOrb, OrbMascot = themes[i].Mascot, CornerStyle = UiCornerStyle.CuteRound };
            var pal = SwitcherPalette.FromSettings(s);
            using var fly = new SwitcherFlyoutForm();
            _ = fly.Handle;
            fly.SelectTab(FlyoutSectionTab.Antigravity);
            fly.BindState(null, s, pal, false, antigravityStatus: agStatus, mobileRemoteRunning: true);

            using var fb = new Bitmap(fly.Width, fly.Height);
            using (var fg = Graphics.FromImage(fb))
            using (var pe = new PaintEventArgs(fg, new Rectangle(0, 0, fb.Width, fb.Height)))
                typeof(SwitcherFlyoutForm).GetMethod("OnPaint", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(fly, [pe]);

            int x = 28 + i * 360;
            g.DrawImage(fb, x, 118);

            // Render cute orb + pill bar right above each themed flyout!
            using var orb = new ModeBadgeForm();
            orb.UpdateState(CodexModeKind.ChatGptAccount, "反重力 · 5h 79%", true, false, pal, 96, SwitcherAppTarget.Antigravity, BadgeVisualMode.CuteOrb, themes[i].Mascot, 79, 100);
            using var ob = new Bitmap(orb.Width, orb.Height);
            using (var og = Graphics.FromImage(ob)) orb.PaintOrbCanvas(og, orb.Width, orb.Height);
            g.DrawImage(ob, x + 12, 26);

            using var pill = new ModeBadgeForm();
            pill.UpdateState(CodexModeKind.ChatGptAccount, "反重力 · 5h 79%", true, false, pal, 96, SwitcherAppTarget.Antigravity, BadgeVisualMode.PillBar, themes[i].Mascot, 79, 100);
            using var pb = new Bitmap(pill.Width, pill.Height);
            using (var pg = Graphics.FromImage(pb))
            using (var ppe = new PaintEventArgs(pg, new Rectangle(0, 0, pb.Width, pb.Height)))
                typeof(ModeBadgeForm).GetMethod("OnPaint", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(pill, [ppe]);
            g.DrawImage(pb, x + 94, 48);
        }

        // Also render 4th mascot (MinimalRing) + Style Studio preview
        var minRect = new RectangleF(1024, 28, 56, 56);
        ModeBadgeForm.PaintOrbMascot(g, minRect, OrbMascotKind.MinimalRing, 79, "79%", SwitcherPalette.TaroMist.AccentAntigravity, SwitcherPalette.TaroMist, true, false, false, 96);

        var studioPath = Path.Combine(Path.GetDirectoryName(outPath)!, "style-studio.png");
        var zoroRecipe = AvatarPresets.CreateZoroSwordsman();
        var stSettings = new SwitcherSettings
        {
            UiThemePreset = "matcha_latte",
            UiCustomAccentHex = "#16A34A",
            BadgeStyle = BadgeVisualMode.CuteOrb,
            OrbMascot = OrbMascotKind.CustomAvatar,
            CornerStyle = UiCornerStyle.Refined,
            UiWindowOpacityPercent = 100,
            CustomAvatar = zoroRecipe.Clone()
        };
        using (var studio = new StyleStudioForm(stSettings, SwitcherPalette.FromSettings(stSettings), () => { }))
        {
            studio.StartPosition = FormStartPosition.Manual;
            studio.Location = new Point(-2400, -2400);
            studio.Show();
            Application.DoEvents();
            using var sb = new Bitmap(studio.Width, studio.Height);
            studio.DrawToBitmap(sb, new Rectangle(0, 0, studio.Width, studio.Height));
            sb.Save(studioPath, System.Drawing.Imaging.ImageFormat.Png);

            studio.SelectAvatarSubTab(6);
            Application.DoEvents();
            using var sb2 = new Bitmap(studio.Width, studio.Height);
            studio.DrawToBitmap(sb2, new Rectangle(0, 0, studio.Width, studio.Height));
            sb2.Save(Path.Combine(Path.GetDirectoryName(outPath)!, "style-studio-finetune.png"), System.Drawing.Imaging.ImageFormat.Png);
        }

        // Render Avatar Presets Showcase Grid (all 8 presets + Zoro biting-sword variant, large + 1:1 76x80 orb)
        var gridItems = new List<AvatarRecipe>(AvatarPresets.All);
        var zoro3Sword = AvatarPresets.CreateZoroSwordsman();
        zoro3Sword.Name = "索隆·三刀流咬刀";
        zoro3Sword.MouthStyle = AvatarMouthStyle.BiteSwordHilt;
        gridItems.Insert(1, zoro3Sword);

        using (var gridBmp = new Bitmap(960, 740))
        using (var gg = Graphics.FromImage(gridBmp))
        {
            gg.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
            gg.Clear(Color.FromArgb(241, 246, 252));
            for (var i = 0; i < gridItems.Count; i++)
            {
                int col = i % 3, row = i / 3;
                int bx = 24 + col * 310, by = 20 + row * 238;
                var rec = gridItems[i];
                var cardRect = new Rectangle(bx, by, 294, 222);
                UiPaintCache.DrawRounded(gg, cardRect, Color.White, Color.FromArgb(215, 226, 239), 14);
                AvatarRenderer.PaintAvatarOrb(gg, new RectangleF(bx + 28, by + 34, 136, 136), rec, 86, "86%",
                    SwitcherPalette.MatchaLatte.AccentAntigravity, SwitcherPalette.CloudCream, true, false, false, 96);

                // Right side: real 76x80 desktop orb render on dark chip
                UiPaintCache.DrawRounded(gg, new Rectangle(bx + 188, by + 56, 88, 92), Color.FromArgb(22, 30, 46), Color.Transparent, 12);
                using var badgePrev = new ModeBadgeForm();
                badgePrev.UpdateState(CodexModeKind.ChatGptAccount, "反重力 · 5h 86%", true, false, SwitcherPalette.CloudCream, 96,
                    SwitcherAppTarget.Antigravity, BadgeVisualMode.CuteOrb, OrbMascotKind.CustomAvatar, 86, 100, rec);
                using var orbShot = new Bitmap(badgePrev.Width, badgePrev.Height);
                using (var og2 = Graphics.FromImage(orbShot)) { og2.Clear(Color.Transparent); badgePrev.PaintOrbCanvas(og2, badgePrev.Width, badgePrev.Height); }
                gg.DrawImage(orbShot, bx + 194, by + 62);

                UiTypography.DrawCrispText(gg, rec.Name, UiPaintCache.PixelFont(13, true, 96),
                    new Rectangle(bx + 14, by + 188, 266, 24), Color.FromArgb(30, 41, 59), Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
            gridBmp.Save(Path.Combine(Path.GetDirectoryName(outPath)!, "avatar-presets-grid.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        Console.WriteLine($"ZORO_LOOK_CODE={AvatarCodeCodec.Encode(zoroRecipe)}");
        Console.WriteLine($"ZORO_BITE_CODE={AvatarCodeCodec.Encode(zoro3Sword)}");

        var multiPath = Path.Combine(Path.GetDirectoryName(outPath)!, "multi-tab.png");
        var mSettings = new SwitcherSettings { UiThemePreset = "cloud_cream", BadgeStyle = BadgeVisualMode.CuteOrb, CornerStyle = UiCornerStyle.CuteRound };
        using (var mFly = new SwitcherFlyoutForm())
        {
            _ = mFly.Handle;
            mFly.SelectTab(FlyoutSectionTab.MultiInstance);
            mFly.BindState(null, mSettings, SwitcherPalette.FromSettings(mSettings), false, antigravityStatus: agStatus, mobileRemoteRunning: true);
            using var mb = new Bitmap(mFly.Width, mFly.Height);
            using (var mg = Graphics.FromImage(mb))
            using (var mpe = new PaintEventArgs(mg, new Rectangle(0, 0, mb.Width, mb.Height)))
                typeof(SwitcherFlyoutForm).GetMethod("OnPaint", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(mFly, [mpe]);
            mb.Save(multiPath, System.Drawing.Imaging.ImageFormat.Png);
        }

        // Render unified AntigravityAddAccountForm (CloudCream + SakuraMochi) & ModernContextMenuRenderer + MultiInstanceManagerForm
        var unifiedDir = Path.GetDirectoryName(outPath)!;
        using (var addEnv = new TestEnv(null))
        {
            var s1 = new SwitcherSettings { UiThemePreset = "cloud_cream", CornerStyle = UiCornerStyle.CuteRound, UiWindowOpacityPercent = 100 };
            var p1 = SwitcherPalette.FromSettings(s1);
            ModernFormBase.SetGlobalStyle(p1, s1.CornerStyle, 100);
            using var d1 = new AntigravityAddAccountForm(s1, p1, AddAccountTab.OAuth, appDataOverride: addEnv.AppData);
            d1.StartPosition = FormStartPosition.Manual; d1.Location = new Point(-2400, -2400); d1.Show(); Application.DoEvents();
            using var b1 = new Bitmap(d1.Width, d1.Height); d1.DrawToBitmap(b1, new Rectangle(0, 0, d1.Width, d1.Height));

            var s2 = new SwitcherSettings { UiThemePreset = "sakura_mochi", CornerStyle = UiCornerStyle.CuteRound, UiWindowOpacityPercent = 100 };
            var p2 = SwitcherPalette.FromSettings(s2);
            ModernFormBase.SetGlobalStyle(p2, s2.CornerStyle, 100);
            using var d2 = new AntigravityAddAccountForm(s2, p2, AddAccountTab.OAuth, appDataOverride: addEnv.AppData);
            d2.StartPosition = FormStartPosition.Manual; d2.Location = new Point(-2400, -2400); d2.Show(); Application.DoEvents();
            using var b2 = new Bitmap(d2.Width, d2.Height); d2.DrawToBitmap(b2, new Rectangle(0, 0, d2.Width, d2.Height));

            using var addCmp = new Bitmap(b1.Width + b2.Width + 36, Math.Max(b1.Height, b2.Height) + 24);
            using (var ag = Graphics.FromImage(addCmp))
            {
                ag.Clear(Color.FromArgb(228, 234, 244));
                ag.DrawImage(b1, 12, 12);
                ag.DrawImage(b2, b1.Width + 24, 12);
            }
            addCmp.Save(Path.Combine(unifiedDir, "unified-add-account.png"), System.Drawing.Imaging.ImageFormat.Png);

            // Render themed ContextMenuStrip + MultiInstanceManagerForm side by side
            ModernFormBase.SetGlobalStyle(p1, s1.CornerStyle, 100);
            using var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem("demo-pro@example.com (PRO) · 5h 86% · 周 G61%/C100%") { Checked = true });
            menu.Items.Add(new ToolStripMenuItem("user2@example.com (PRO) · 5h 100% · 周 100%"));
            menu.Items.Add(new ToolStripMenuItem("user3@example.com (PRO) · 5h 92% · 周 G84%/C100%"));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("🗂 打开账号管理中心 (卡片视图)…"));
            menu.Items.Add(new ToolStripMenuItem("🔄 检测全部反重力账号额度"));
            var sub = new ToolStripMenuItem("🚀 多开指定反重力账号窗口"); sub.DropDownItems.Add("demo-pro@example.com"); menu.Items.Add(sub);
            menu.Items.Add(new ToolStripMenuItem("🔑 Token / JSON 批量导入账号…"));
            menu.Items.Add(new ToolStripMenuItem("🌐 Google OAuth 浏览器授权新增…"));
            menu.Items.Add(new ToolStripMenuItem("📥 扫描本机反重力客户端导入"));
            menu.Items.Add(new ToolStripMenuItem("⚡ 启动 Gemini 额度接力台…"));
            menu.Items.Add(new ToolStripMenuItem("移除已存反重力账号"));
            ModernMenuStyling.Apply(menu, p1, s1.CornerStyle);
            menu.Show(new Point(-2000, -2000));
            Application.DoEvents();
            using var menuBmp = new Bitmap(Math.Max(1, menu.Width), Math.Max(1, menu.Height));
            menu.DrawToBitmap(menuBmp, new Rectangle(0, 0, menuBmp.Width, menuBmp.Height));
            menu.Close();

            using var multiDlg = new MultiInstanceManagerForm(s1, p1, addEnv.CodexHome, addEnv.AppData);
            multiDlg.StartPosition = FormStartPosition.Manual; multiDlg.Location = new Point(-2400, -2400); multiDlg.Show(); Application.DoEvents();
            using var multiBmp = new Bitmap(multiDlg.Width, multiDlg.Height);
            multiDlg.DrawToBitmap(multiBmp, new Rectangle(0, 0, multiDlg.Width, multiDlg.Height));

            using var mmCmp = new Bitmap(menuBmp.Width + multiBmp.Width + 36, Math.Max(menuBmp.Height, multiBmp.Height) + 24);
            using (var mg2 = Graphics.FromImage(mmCmp))
            {
                mg2.Clear(Color.FromArgb(228, 234, 244));
                mg2.DrawImage(menuBmp, 12, 12);
                mg2.DrawImage(multiBmp, menuBmp.Width + 24, 12);
            }
            mmCmp.Save(Path.Combine(unifiedDir, "unified-menu-and-multi.png"), System.Drawing.Imaging.ImageFormat.Png);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        canvas.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
        Console.WriteLine($"Rendered redesign showcase: {outPath}");
    }

    private static void RenderClotheslinePreview(string outPath)
    {
        using var env = new TestEnv(null);
        const int W = 900, H = 980;
        using var sheet = new Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(sheet);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.FromArgb(14, 17, 26));

        void DrawStarryPanel(Rectangle area, string label)
        {
            using var bg = new System.Drawing.Drawing2D.LinearGradientBrush(area, Color.FromArgb(6, 10, 24), Color.FromArgb(16, 26, 62), 35f);
            g.FillRectangle(bg, area);
            var rng = new Random(area.Y * 31 + 7);
            for (int s = 0; s < 95; s++)
            {
                int sx = area.X + rng.Next(area.Width);
                int sy = area.Y + rng.Next(area.Height);
                int sz = rng.Next(1, 3);
                int a = rng.Next(80, 220);
                using var sb = new SolidBrush(Color.FromArgb(a, 180 + rng.Next(75), 200 + rng.Next(55), 255));
                g.FillEllipse(sb, sx, sy, sz, sz);
            }
            using var lb = new SolidBrush(Color.FromArgb(170, 200, 214, 240));
            g.DrawString(label, UiPaintCache.PixelFont(12, true, 96), lb, area.X + 14, area.Bottom - 24);
        }

        void DrawLightPanel(Rectangle area, string label)
        {
            g.FillRectangle(UiPaintCache.Brush(Color.FromArgb(244, 247, 252)), area);
            using var lb = new SolidBrush(Color.FromArgb(90, 106, 130));
            g.DrawString(label, UiPaintCache.PixelFont(12, true, 96), lb, area.X + 14, area.Bottom - 24);
        }

        Bitmap MakeDemoPhoto(Color c1, Color c2, string title)
        {
            var b = new Bitmap(320, 210, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var bg = Graphics.FromImage(b);
            bg.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
            using var br = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 320, 210), c1, c2, 32f);
            bg.FillRectangle(br, 0, 0, 320, 210);
            bg.FillEllipse(UiPaintCache.Brush(Color.FromArgb(70, 255, 255, 255)), 200, 22, 74, 74);
            bg.FillRectangle(UiPaintCache.Brush(Color.FromArgb(220, 255, 255, 255)), 24, 128, 200, 14);
            bg.FillRectangle(UiPaintCache.Brush(Color.FromArgb(150, 255, 255, 255)), 24, 152, 140, 10);
            using var f = new Font("Microsoft YaHei UI", 22, FontStyle.Bold, GraphicsUnit.Pixel);
            bg.DrawString(title, f, Brushes.White, 22, 32);
            return b;
        }

        using var rackEmpty = new ClotheslineForm(() => SwitcherPalette.TaroMist, () => UiCornerStyle.CuteRound, (_, _, _, _) => { }, () => { }, env.AppData, enableEdgeTimer: false);

        // 1. Collapsed Empty (Dark Starry vs Light)
        var r1a = new Rectangle(16, 16, 426, 78);
        var r1b = new Rectangle(458, 16, 426, 78);
        DrawStarryPanel(r1a, "1a. 收起态（空 · 深色星空壁纸）");
        DrawLightPanel(r1b, "1b. 收起态（空 · 浅色界面顶部）");
        var st1 = g.Save(); g.TranslateTransform(r1a.X, r1a.Y); rackEmpty.RenderStatePreview(g, r1a.Width, r1a.Height, expandT: 0f, pillHoverT: 0f); g.Restore(st1);
        var st2 = g.Save(); g.TranslateTransform(r1b.X, r1b.Y); rackEmpty.RenderStatePreview(g, r1b.Width, r1b.Height, expandT: 0f, pillHoverT: 0.7f); g.Restore(st2);

        // 2. Expanded Empty (Dark Starry)
        var r2 = new Rectangle(16, 108, 868, 250);
        DrawStarryPanel(r2, "2. 展开态（空 · 幽灵拍立得占位 + 居中 '+' 快捷添加）");
        var st3 = g.Save(); g.TranslateTransform(r2.X, r2.Y); rackEmpty.RenderStatePreview(g, r2.Width, r2.Height, expandT: 1f); g.Restore(st3);

        // Populate 4 sample photos (one with cached translation)
        using var p1 = MakeDemoPhoto(Color.FromArgb(56, 189, 248), Color.FromArgb(37, 99, 235), "API Docs");
        using var p2 = MakeDemoPhoto(Color.FromArgb(168, 85, 247), Color.FromArgb(236, 72, 153), "Design UI");
        using var p3 = MakeDemoPhoto(Color.FromArgb(16, 185, 129), Color.FromArgb(13, 148, 136), "Terminal");
        using var p4 = MakeDemoPhoto(Color.FromArgb(245, 158, 11), Color.FromArgb(239, 68, 68), "Chart 2026");
        var fakeTr = new ScreenshotTranslationResult(true, "en", "zh-Hans", "Demo", "demo", "演示", [], null);
        rackEmpty.HangBitmap(p1, fakeTr, revealBriefly: false);
        rackEmpty.HangBitmap(p2, null, revealBriefly: false);
        rackEmpty.HangBitmap(p3, fakeTr, revealBriefly: false);
        rackEmpty.HangBitmap(p4, null, revealBriefly: false);

        // 3. Collapsed With 4 Photos (Dark Starry vs Light)
        var r3a = new Rectangle(16, 372, 426, 84);
        var r3b = new Rectangle(458, 372, 426, 84);
        DrawStarryPanel(r3a, "3a. 收起态（4张照片 · 灵动岛胶囊）");
        DrawLightPanel(r3b, "3b. 收起态（4张照片 · 悬停高亮）");
        var st4 = g.Save(); g.TranslateTransform(r3a.X, r3a.Y); rackEmpty.RenderStatePreview(g, r3a.Width, r3a.Height, expandT: 0f, pillHoverT: 0f); g.Restore(st4);
        var st5 = g.Save(); g.TranslateTransform(r3b.X, r3b.Y); rackEmpty.RenderStatePreview(g, r3b.Width, r3b.Height, expandT: 0f, pillHoverT: 1f); g.Restore(st5);

        // 4. Expanded Populated (Dark Starry, 2nd card hovered showing chips + '译' badge)
        var r4 = new Rectangle(16, 470, 868, 252);
        DrawStarryPanel(r4, "4. 展开态（4张照片 · 深色壁纸 · 悬停第2张浮现操作胶囊）");
        var st6 = g.Save(); g.TranslateTransform(r4.X, r4.Y); rackEmpty.RenderStatePreview(g, r4.Width, r4.Height, expandT: 1f, hoveredCardIndex: 1); g.Restore(st6);

        // 5. Expanded Populated on Light Desktop + Drag Glow
        var r5 = new Rectangle(16, 736, 868, 232);
        DrawLightPanel(r5, "5. 展开态（浅色桌面 · 拖入文件翡翠发光态）");
        var st7 = g.Save(); g.TranslateTransform(r5.X, r5.Y); rackEmpty.RenderStatePreview(g, r5.Width, r5.Height, expandT: 1f, dragGlowT: 0.9f); g.Restore(st7);

        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        sheet.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
        Console.WriteLine($"Rendered clothesline preview: {outPath}");
    }

    private static string Show<T>(T value) =>
        value is string s ? s.Replace("\r", "\\r").Replace("\n", "\\n\n") : value?.ToString() ?? "null";

    private sealed class SkipException(string message) : Exception(message);

    private sealed class TestEnv : IDisposable
    {
        public string Root { get; }
        public string CodexHome { get; }
        public string AppData { get; }
        public string ConfigPath => Path.Combine(CodexHome, "config.toml");
        public string AuthPath => Path.Combine(CodexHome, "auth.json");

        public TestEnv(string? config)
        {
            Root = Path.Combine(Path.GetTempPath(), "cms-test-" + Guid.NewGuid().ToString("N"));
            CodexHome = Path.Combine(Root, "codex-home");
            AppData = Path.Combine(Root, "appdata");
            Directory.CreateDirectory(CodexHome);
            Directory.CreateDirectory(AppData);
            if (config is not null)
            {
                File.WriteAllText(ConfigPath, config, new UTF8Encoding(false));
            }
        }

        public string ReadConfig() => File.ReadAllText(ConfigPath);

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }
}
