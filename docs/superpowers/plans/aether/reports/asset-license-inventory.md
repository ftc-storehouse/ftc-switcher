# P0 资产许可与随包决策清单（`asset-license-inventory`）

> **生成方式**：只读脚本 `scripts/Generate-P0AssetInventory.ps1` 自动扫描（未删改任何本地资产）｜**基线分支**：`feat/p0-foundation`｜**生成日期**：2026-12-18
> **隐私与边界**：仅记录仓库相对路径、字节数与 `SHA-256`，不含任何本机绝对用户路径或凭据；缺少再分发依据的资产默认不纳入公开构建，但不删除用户本地收藏。

## 1　总览统计

| 资产分组 | 扫描路径 | 数量 | 合计大小 (Bytes) | 默认许可状态 | 公开包决策 |
|---|---|---:|---:|---|---|
| 动漫肖像 | `src/FtcSwitcher/Assets/AnimePortraits/*.jpg` | 56 | 947093 | 待核 | 仅本地（不进公开包） |
| 内置 VRM 模型 | `assets/models/*.vrm` | 3 | 21261848 | CC0（待附官方来源链接） | 允许随包（需补来源链接） |
| 《一羽破晓》原画 | `src/FtcSwitcher/Assets/DawnArt/*.png` | 6 | 8669335 | 待核来源 | 待核后决定 |
| **合计** | — | **65** | **30878276**（约 **29.45 MiB**） | — | — |

## 2　内置 VRM 模型（3 项）

| # | 相对路径 | 字节数 | SHA-256 | 许可标注 | 随包决策 |
|---:|---|---:|---|---|---|
| 1 | `assets/models/Sendagaya_Shibu.vrm` | 7582220 | `a51acd240513b11e8616d40d357fc2c8ec1cdb29551ed32f979fb170c2cf12ec` | CC0（待附官方来源链接） | 允许随包（需补官方来源链接） |
| 2 | `assets/models/Sendagaya_Shino.vrm` | 7170404 | `593f83b125acd2c81353b3c7fa360a1c1edf019c9d52655937c2ba5cd8a89de3` | CC0（待附官方来源链接） | 允许随包（需补官方来源链接） |
| 3 | `assets/models/Vita.vrm` | 6509224 | `50911fec9385e2549f16edfc27953d6e73a3aa8aba3f679ad96c06142bb505f1` | CC0（待附官方来源链接） | 允许随包（需补官方来源链接） |

## 3　《一羽破晓》原画资源（6 项）

| # | 相对路径 | 字节数 | SHA-256 | 许可标注 | 随包决策 |
|---:|---|---:|---|---|---|
| 1 | `src/FtcSwitcher/Assets/DawnArt/DawnClouds.png` | 1291824 | `ae58f4d3904047e221c86c8efe4da728eea3c85779307705add8e17ad8df8169` | 待核来源 | 待核后决定（暂不确认公开再分发） |
| 2 | `src/FtcSwitcher/Assets/DawnArt/DawnFace.png` | 618940 | `d31844e282fc1e55aa074b0572183093cc78683376d5501e9ce477f4dcb37702` | 待核来源 | 待核后决定（暂不确认公开再分发） |
| 3 | `src/FtcSwitcher/Assets/DawnArt/DawnIris.png` | 883426 | `a08d1a9be775b7805227e893f92c1de419ce9ffd2ea0192f87b2c5e79cdba8de` | 待核来源 | 待核后决定（暂不确认公开再分发） |
| 4 | `src/FtcSwitcher/Assets/DawnArt/DawnLid.png` | 349549 | `3b16c51c0a43a4a3b245c034fa630554ddda411774fa9339ed5bfdd57a09a64a` | 待核来源 | 待核后决定（暂不确认公开再分发） |
| 5 | `src/FtcSwitcher/Assets/DawnArt/DawnMorning.png` | 2801818 | `39a3eea5a1d7ec0e5e55c8ee0f6e51c989364a4e11d1055a7d7ad09f7a5e95d3` | 待核来源 | 待核后决定（暂不确认公开再分发） |
| 6 | `src/FtcSwitcher/Assets/DawnArt/DawnNight.png` | 2723778 | `d1c7b831d1e815f47200beee7529e4f31776a2f62d7a798043273b9946280ab8` | 待核来源 | 待核后决定（暂不确认公开再分发） |

## 4　动漫肖像资源（56 项）

| # | 相对路径 | 字节数 | SHA-256 | 许可标注 | 随包决策 |
|---:|---|---:|---|---|---|
| 1 | `src/FtcSwitcher/Assets/AnimePortraits/aihoshino.jpg` | 22343 | `659ce21863de844b1f70b67c96065162efd595a502ae958b29e79781c7c42356` | 待核 | 仅本地（不进公开包） |
| 2 | `src/FtcSwitcher/Assets/AnimePortraits/anya.jpg` | 17133 | `2310cb2f2f9269946ba6f0bf4152eedff60b0e842f7cb429ca9a7906cc6fd0fc` | 待核 | 仅本地（不进公开包） |
| 3 | `src/FtcSwitcher/Assets/AnimePortraits/aobing.jpg` | 9008 | `8f721ef1f7bbe3aa7db9860009020f3dd31e036ae6285ac1f3a03e8eaa83d75d` | 待核 | 仅本地（不进公开包） |
| 4 | `src/FtcSwitcher/Assets/AnimePortraits/asuka.jpg` | 19338 | `5ff4961c9d397a9161e8c361318a710de5b82a6e53d6535e912e28f03b91c3cc` | 待核 | 仅本地（不进公开包） |
| 5 | `src/FtcSwitcher/Assets/AnimePortraits/asuna.jpg` | 19600 | `b0f55cd9d7e5b2d16d5a33a32f386c79cbe9c59bf0d04d92bcdda15610cc8553` | 待核 | 仅本地（不进公开包） |
| 6 | `src/FtcSwitcher/Assets/AnimePortraits/bocchi.jpg` | 16812 | `ee4f54e8fc923d89bf52fd4e82fd9d6b5bc5bfb53c63b3c8ef46f1b1bb28e584` | 待核 | 仅本地（不进公开包） |
| 7 | `src/FtcSwitcher/Assets/AnimePortraits/chisato.jpg` | 18540 | `6ddebe6c70fe9cc39c5180b7f43fc827dc4ec0510c070e820fcfef9154c1ab96` | 待核 | 仅本地（不进公开包） |
| 8 | `src/FtcSwitcher/Assets/AnimePortraits/chopper.jpg` | 14304 | `b4f09409504710268d17cbb01fbdf15ee7155d2f23ae4d6a52f7d4ad6a160c7f` | 待核 | 仅本地（不进公开包） |
| 9 | `src/FtcSwitcher/Assets/AnimePortraits/conan.jpg` | 14117 | `4fd09d15b16cabe9a844bfa4b59c30006543fbcc15dc67bdafe68221799b5bb0` | 待核 | 仅本地（不进公开包） |
| 10 | `src/FtcSwitcher/Assets/AnimePortraits/denji.jpg` | 15756 | `b08d4a5680066d9dbd138db13f165bf93da69ac404e27ede4a7860bd9b79241b` | 待核 | 仅本地（不进公开包） |
| 11 | `src/FtcSwitcher/Assets/AnimePortraits/emilia.jpg` | 18638 | `1e7186b041b6747b44ce2f52feb46ed010408a9115dfc347dabe05890e709bd9` | 待核 | 仅本地（不进公开包） |
| 12 | `src/FtcSwitcher/Assets/AnimePortraits/eren.jpg` | 14448 | `dac388cf01839e5b4b18cd2cc6907e1e31e2c4970e411014a7c99f7593dcbb3d` | 待核 | 仅本地（不进公开包） |
| 13 | `src/FtcSwitcher/Assets/AnimePortraits/fengbaobao.jpg` | 12529 | `550cfe7e659c79921f97d8a38cf2890492f9a2a94f90ae049bb4ec20dcfa6fc9` | 待核 | 仅本地（不进公开包） |
| 14 | `src/FtcSwitcher/Assets/AnimePortraits/fern.jpg` | 13092 | `8c3094faa20b8583245413a975e5dd1db8959b2e5a0253e694fd688810e5813f` | 待核 | 仅本地（不进公开包） |
| 15 | `src/FtcSwitcher/Assets/AnimePortraits/frieren.jpg` | 16747 | `9a99466aadac991188b0f0a80ee298b7e3e1b155641bf9d20d7672c4c330a48e` | 待核 | 仅本地（不进公开包） |
| 16 | `src/FtcSwitcher/Assets/AnimePortraits/geto.jpg` | 12618 | `73b33130330f934d50e046847bb834463a7dc7444e0665433f664fcb0472ae00` | 待核 | 仅本地（不进公开包） |
| 17 | `src/FtcSwitcher/Assets/AnimePortraits/gintoki.jpg` | 16628 | `4308050586d55a4b3b110c7744b32070c11eb7534b13b713f40c921a2cfb3b8c` | 待核 | 仅本地（不进公开包） |
| 18 | `src/FtcSwitcher/Assets/AnimePortraits/gojo.jpg` | 11399 | `2bf5bc3c8e4f608651ece605bd957446ad79d73db45c0350fca56d42d87a5637` | 待核 | 仅本地（不进公开包） |
| 19 | `src/FtcSwitcher/Assets/AnimePortraits/goku.jpg` | 17703 | `a514d5ff58f6a25a740f03f4ab7daea698d75f8fdc4f083fedfba673c27dd1d0` | 待核 | 仅本地（不进公开包） |
| 20 | `src/FtcSwitcher/Assets/AnimePortraits/haibara.jpg` | 17046 | `56b239ba71b769529e939d2f51b3eb12fb6d5608e9a4827e695fdaf110debf5e` | 待核 | 仅本地（不进公开包） |
| 21 | `src/FtcSwitcher/Assets/AnimePortraits/ichigo.jpg` | 13366 | `2f95d5364b2f766a0a5168445a767fc53810ef8efdf421e37abef596499bb849` | 待核 | 仅本地（不进公开包） |
| 22 | `src/FtcSwitcher/Assets/AnimePortraits/inuyasha.jpg` | 16114 | `04eeedbb38202e5db6b5756c55606c2b2f028760d0d08f6df7fece7e619d4438` | 待核 | 仅本地（不进公开包） |
| 23 | `src/FtcSwitcher/Assets/AnimePortraits/itachi.jpg` | 15382 | `b7e5dd3982f3ef72700466d790a7cce7c3a40cfce401547391650756be5c06d1` | 待核 | 仅本地（不进公开包） |
| 24 | `src/FtcSwitcher/Assets/AnimePortraits/kaitokid.jpg` | 17796 | `953606086c077b3740ecc4fd1200dcd1b6ae7590bab5a8cfe876e9f14ca18734` | 待核 | 仅本地（不进公开包） |
| 25 | `src/FtcSwitcher/Assets/AnimePortraits/kakashi.jpg` | 14971 | `32db45a0a3bacb2234142b8dd0135e379ece6e1a47a8e794be13eaef006cec1f` | 待核 | 仅本地（不进公开包） |
| 26 | `src/FtcSwitcher/Assets/AnimePortraits/killua.jpg` | 18752 | `5ce5d213e37d5e33a946875f0df91234aa424ceaa59570cef929d3c87fcc6379` | 待核 | 仅本地（不进公开包） |
| 27 | `src/FtcSwitcher/Assets/AnimePortraits/lelouch.jpg` | 17791 | `07bd495e994124de904d3fdf4e2286fbcfaafee6316c75052ac92aca3d7b05b6` | 待核 | 仅本地（不进公开包） |
| 28 | `src/FtcSwitcher/Assets/AnimePortraits/levi.jpg` | 14331 | `110cf7e560634b8c429f5544141eba514ce1f311bfb9b38a9e26055706f9851b` | 待核 | 仅本地（不进公开包） |
| 29 | `src/FtcSwitcher/Assets/AnimePortraits/luffy.jpg` | 28064 | `a9552b5fce55d7b7c90112e8aa83a448634d140c1635c8fc144bcaa90e1ce449` | 待核 | 仅本地（不进公开包） |
| 30 | `src/FtcSwitcher/Assets/AnimePortraits/mai.jpg` | 17416 | `a2c9c5a0c30d6ce42636b1d5dd095e98b0885b77e807feb1226e01cb362d7ee5` | 待核 | 仅本地（不进公开包） |
| 31 | `src/FtcSwitcher/Assets/AnimePortraits/makima.jpg` | 13709 | `42dd51fb6a2fe0522951dbef1a127036306746be8e543c73f3d23b030e0c26ff` | 待核 | 仅本地（不进公开包） |
| 32 | `src/FtcSwitcher/Assets/AnimePortraits/mikasa.jpg` | 15073 | `aeab08a1887a704231cb43a875eddba36e263240c8758c90c9379ec024683684` | 待核 | 仅本地（不进公开包） |
| 33 | `src/FtcSwitcher/Assets/AnimePortraits/miku.jpg` | 20215 | `bc31f43ad31dde21dde14857f0aa674ef78dcec3a4a38c6afacee4fea7649953` | 待核 | 仅本地（不进公开包） |
| 34 | `src/FtcSwitcher/Assets/AnimePortraits/misaka.jpg` | 19552 | `4ec927b61a506c5d3a99d3a754f21bec46fc5b8da5a4a0e00d583db9f364b83b` | 待核 | 仅本地（不进公开包） |
| 35 | `src/FtcSwitcher/Assets/AnimePortraits/nami.jpg` | 27501 | `2008b978887333c78823b609c12c21257455811adbd1000a2a5ff6a06e6e114c` | 待核 | 仅本地（不进公开包） |
| 36 | `src/FtcSwitcher/Assets/AnimePortraits/naruto.jpg` | 17065 | `02acbe70916cc1f25775327db8d04c35bdd20ead95453ce62681b7284edbff37` | 待核 | 仅本地（不进公开包） |
| 37 | `src/FtcSwitcher/Assets/AnimePortraits/nezha.jpg` | 10392 | `26d4e6ce8ebb07a8701621b4edd312760e745c4e7398c0daa068dbe60eec4699` | 待核 | 仅本地（不进公开包） |
| 38 | `src/FtcSwitcher/Assets/AnimePortraits/nezha2.jpg` | 22647 | `956f80d8316618acca8cad92f5db4c415ea8c3376473c3d7e0ae4d2573d531aa` | 待核 | 仅本地（不进公开包） |
| 39 | `src/FtcSwitcher/Assets/AnimePortraits/nezuko.jpg` | 24749 | `0b36ebdb09f9cc8091d3018bf8f6db6162da1ba0959860c18f1bc87ec2a7408f` | 待核 | 仅本地（不进公开包） |
| 40 | `src/FtcSwitcher/Assets/AnimePortraits/rei.jpg` | 16829 | `c1269f7743e4f5c35f61f95be281eb81a6cf065d62037974d4f2121ef3b2e2c7` | 待核 | 仅本地（不进公开包） |
| 41 | `src/FtcSwitcher/Assets/AnimePortraits/rem.jpg` | 16396 | `8681cf5417d910c2dbc7c94e894812f3d850efa1c0774d4006cbda2486702463` | 待核 | 仅本地（不进公开包） |
| 42 | `src/FtcSwitcher/Assets/AnimePortraits/rengoku.jpg` | 21959 | `5052d707795b9917f372906ea3afa2accfec7bc32a266df56ab3cfc763e12e68` | 待核 | 仅本地（不进公开包） |
| 43 | `src/FtcSwitcher/Assets/AnimePortraits/sasuke.jpg` | 12689 | `325d6639f3bc5d0538c082e9055fbe329dff92b52456cbce31c6d27cdd3f3a62` | 待核 | 仅本地（不进公开包） |
| 44 | `src/FtcSwitcher/Assets/AnimePortraits/sesshomaru.jpg` | 18387 | `d4f039fcdcd59cc40b06cb5702a93cb0f557092f8f4cdb31dde9ed3493a89e68` | 待核 | 仅本地（不进公开包） |
| 45 | `src/FtcSwitcher/Assets/AnimePortraits/sukuna.jpg` | 16254 | `b05c989be709ed4e32b833926f22b85e8389063178a1031b21932d87561a9e00` | 待核 | 仅本地（不进公开包） |
| 46 | `src/FtcSwitcher/Assets/AnimePortraits/tanjiro.jpg` | 26928 | `296f770b1c350cb062331ab049e75a766b6c6a06f8ec53bf390725f7987a515c` | 待核 | 仅本地（不进公开包） |
| 47 | `src/FtcSwitcher/Assets/AnimePortraits/tushanhonghong.jpg` | 20234 | `dfefb8f3bcb0e78eee8beed99e72ff3ec03aa6d75b042272c05d75d67ba164f3` | 待核 | 仅本地（不进公开包） |
| 48 | `src/FtcSwitcher/Assets/AnimePortraits/wangji.jpg` | 13832 | `fd0bb0b3283abc2d57e82c55fdfb2eb9b68dd89901918167d8049c9fbac7ab46` | 待核 | 仅本地（不进公开包） |
| 49 | `src/FtcSwitcher/Assets/AnimePortraits/wangye.jpg` | 11365 | `2579913712b96c4a52042f83f458e0d31b9342e00317f9d63672e05db6b43aec` | 待核 | 仅本地（不进公开包） |
| 50 | `src/FtcSwitcher/Assets/AnimePortraits/wu567.jpg` | 9298 | `07471d38d939b4dc57185b0ff847c7f98a840b5a83e365a031ba29312e3aabd5` | 待核 | 仅本地（不进公开包） |
| 51 | `src/FtcSwitcher/Assets/AnimePortraits/wuxian.jpg` | 15572 | `f70f916af8cd7c5148ae234d5b5163b866e3b9769ba0c5d06e816447c29bcafb` | 待核 | 仅本地（不进公开包） |
| 52 | `src/FtcSwitcher/Assets/AnimePortraits/yor.jpg` | 14759 | `a67b4da7c3a5f5f146c47e98638179807785436a3a22eb5a87e55f6a6bebf959` | 待核 | 仅本地（不进公开包） |
| 53 | `src/FtcSwitcher/Assets/AnimePortraits/yuji.jpg` | 15688 | `3d1f35a62e7c1d156d5690047ff0ba52053db28169b32376d943bfd5bc2f7277` | 待核 | 仅本地（不进公开包） |
| 54 | `src/FtcSwitcher/Assets/AnimePortraits/zenitsu.jpg` | 19056 | `6605a36629f025e48ae3cd2d59630f5907bf07a8776d3fd5c4caaee035a77b8d` | 待核 | 仅本地（不进公开包） |
| 55 | `src/FtcSwitcher/Assets/AnimePortraits/zerotwo.jpg` | 12367 | `f0b484ec697c2cf812308218c82f53f6aa260497debc67669e4bb1660511e4b6` | 待核 | 仅本地（不进公开包） |
| 56 | `src/FtcSwitcher/Assets/AnimePortraits/zoro.jpg` | 22795 | `ea8c517eb7a4188394b40d7ee65a76c7e5182002449e42b1cf1a37e91ce87079` | 待核 | 仅本地（不进公开包） |

## 5　首发 8 段基础动作清单（附表）

| # | 动作 ID（建议） | 动作名称 | 目标格式 | 候选来源 | 许可要求 | 当前状态 | 备注 |
|---:|---|---|---|---|---|---|---|
| 1 | `idle_base` | 待机 | VRMA | Quaternius / 自录 / 待补 | CC0 或自制原创 | 待采 | 含轻微呼吸与视线 |
| 2 | `sit_down` | 坐下 | VRMA | Quaternius / 自录 / 待补 | CC0 或自制原创 | 待采 | 窗口顶沿坐姿过渡 |
| 3 | `stand_up` | 起身 | VRMA | Quaternius / 自录 / 待补 | CC0 或自制原创 | 待采 | 含足部接触校验 |
| 4 | `walk_stop` | 走停 | VRMA | Quaternius / 自录 / 待补 | CC0 或自制原创 | 待采 | 桌面边缘巡航与停步 |
| 5 | `turn_around` | 转身 | VRMA | Quaternius / 自录 / 待补 | CC0 或自制原创 | 待采 | 左右朝向切换 |
| 6 | `hold_sign` | 举牌 | VRMA | 自录 / HY-Motion 1.0 / 待补 | CC0 或自制原创 | 待采 | 审批等待核心反馈 |
| 7 | `wave_hand` | 挥手 | VRMA | Quaternius / 自录 / 待补 | CC0 或自制原创 | 待采 | 唤醒与友好互动 |
| 8 | `draw_blade` | 拔刀 | VRMA | 自录 / HY-Motion 1.0 / 待补 | CC0 或自制原创 | 待采 | 衔接《一羽破晓》2.92s 命中与 5.20s 收势 |

> 注：严禁将 Mixamo / CC BY-NC 动捕资产直接纳入官方随包分发；P1 可在家用 `RTX 5070 Ti` 上以 `HY-Motion 1.0` 离线生成并导出 `.vrma`，或采用 CC0 / 自录动作经 Blender 清洗重定向后入库。
