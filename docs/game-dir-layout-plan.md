# 可选布局：游戏内容放入子目录（GameDir）完整方案

> 状态：已实施（M1–M4）；布局迁移按 §7.1 的 Agent 迁移手册执行
> 目标读者：后续实施者
> 结论：**可行**。客户端运行期改动集中在路径解析；真正的工作量与风险在**更新器**和**打包/迁移**。
> 约束：**不引入编译期开关**。目录名运行时配置；没有配置文件时行为与当前版本完全一致（逐路径等价）。

---

## 1. 目标

支持两种安装布局，且可随时切换：

### 1.1 旧布局（当前，默认）

```
<安装根>\
  Launcher.exe
  ClientApp\
  Resources\
  ClientSettings.ini
  gamemd.exe
  Syringe.exe
  INI\  Maps\  *.mix  *.ini
  ...
```

### 1.2 新布局（可选）

```
<安装根>\
  Launcher.exe
  ClientApp\
  Resources\           ← 仍是客户端资源，留在根
  launcher.ini         ← 布局配置（可缺省）
  ClientSettings.ini   ← 客户端设置，留在根
  Client\              ← 客户端用户数据，留在根
  Plugins\             ← 客户端插件，留在根
  game\                ← 游戏内容目录，名字任意
    gamemd.exe
    Syringe.exe
    INI\  Maps\  *.mix
    RA2MD.ini
    spawn.ini / spawnmap.ini
    ...
```

要点：

- `Resources` **不跟着**游戏目录走，仍在安装根。
- `ClientApp`、`Launcher.exe`、`ClientSettings.ini`、`Client\`、`Plugins\`、更新元数据都不跟着走。
- 只有**游戏本体及其数据**放进可配置子目录。
- 目录名不限定 `game`，可以是 `Game`、`WD`、`RA2` 等任意相对目录或绝对路径。
- 不修改任何游戏文件格式，不修改 Syringe/gamemd 的调用方式（工作目录仍然指向游戏内容目录）。

---

## 2. 现状与问题

当前实现把三个概念压成同一个 `ProgramConstants.GamePath`：

- 安装根（Launcher / ClientApp / 更新文件）
- 客户端资源根（Resources）
- 游戏内容根（gamemd / INI / Maps / mix）

并且 [ProgramConstants.FindGamePath](../../src/BlazorCncnetClient/CnCNetClient.Core/ProgramConstants.cs#L141-L162) 通过"向上找 `Resources`"来反推游戏根。新布局下 `Resources` 在安装根、游戏内容在子目录，这个反推方式失效，必须改为：

1. 安装根：由文件系统事实确定性推导（**不依赖启动器文件名**，见 §3.2）。
2. 资源根：固定 `InstallPath\Resources`（不可配置，理由见 §4.2）。
3. 游戏根：显式配置 > 自动探测（按游戏 exe）> 回退安装根（旧行为）。

---

## 3. 路径模型（三根）

新增/明确的运行时路径：

| 名称 | 含义 | 默认值 | 是否可配置 |
|---|---|---|---|
| `InstallPath` | 安装根 | 见 §3.2（确定性推导，不依赖启动器文件名） | 否（仅支持显式覆盖） |
| `ResourcesPath` | 客户端资源根 | `InstallPath\Resources`（固定，见 §4.2） | 否 |
| `GamePath` | 游戏内容根 | 解析见 §4；旧布局下等于 `InstallPath` | 是（`launcher.ini` / 参数 / 环境变量） |

### 3.1 目录归属表

**InstallRoot 归属（不跟着 GamePath 走）**

| 路径 | 说明 |
|---|---|
| `Launcher.exe`、`Launcher.pdb` | 外壳 |
| `ClientApp\**` | 客户端程序 |
| `Resources\**` | ClientDefinitions、主题、音效、图标、UpdaterConfig、SecondStageUpdater、`QRes.License.txt`（仅许可证；二进制跟游戏走） |
| `launcher.ini` | 布局配置 |
| `ClientSettings.ini` | 客户端设置（现状即根目录，迁移成本为零） |
| `Client\**` | 客户端用户数据（tunnel_cache、地图缓存、预设、崩溃日志） |
| `Plugins\**` | 客户端插件 |
| `version`、`version_u` | 更新版本元数据 |
| `updateconfig.ini`、`updateexec`、`preupdateexec` | 更新配置/脚本 |
| `Updater\**` | 更新暂存（第二阶段入口） |
| `*.log`（客户端自身） | 仅客户端日志；游戏日志 `DTA.LOG` / `TI.LOG` / `TS.LOG` 不在此列 |

**GameRoot 归属（跟着 GamePath 走）**

| 路径 | 说明 |
|---|---|
| `gamemd.exe`、`game.exe` 等游戏可执行 | 由 ClientDefinitions `[Settings] GameExecutableNames` 的第一项决定 |
| `Syringe.exe` / `GameLauncherExecutable` | 启动链 |
| `INI\**` | 规则/预处理 ini |
| `Maps\**`、`*.map`、`*.yrm` | 地图 |
| `*.mix`、`*.mmx`、`*.dat` 等游戏资源 | 游戏数据 |
| `RA2MD.ini`（`SettingsFile`） | 游戏侧设置 |
| `spawn.ini`、`spawnmap.ini`、`Saved Games\**` | 联机/存档 |
| `Screenshots\**`、`debug\**`、`EXCEPT.TXT`、`SYNC*.TXT`、`DTA.LOG` / `TI.LOG` / `TS.LOG` | 游戏运行产物与游戏日志 |
| `dxwnd.ini` 等渲染器配置 | 与游戏目录绑定 |
| 统计数据文件 | 与对局绑定 |
| `Theme_c.ini`（更新临时文件） | 更新产物，最终并入 `INI\Theme.ini` |
| `qres.dat` + 伴随文件（如 `qres32.dll`） | 窗口化用的第三方工具，与 `syringe.exe` 同性质：**随游戏内容走**，由更新包放在内容根；伴随文件必须与 `qres.dat` 同目录 |
| `FinalSun\**`（地图编辑器 + `FinalSun.ini`） | 游戏工具，与 `gamemd.exe` 同源；由 `[Settings] MapEditorExePath` 指定 |

> 说明：`ClientSettings.ini` 留在安装根是有意的——旧布局中它本来就在根（`GamePath == InstallPath`），这样切换布局时**无需迁移客户端设置**。

### 3.2 InstallPath 推导（不依赖启动器文件名）

启动器**可以被改名**：用户、整合包、外部 MOD 管理器都可能把 `Launcher.exe` 改成任意名字，
甚至换成自己的 loader。因此以下做法都不可靠，一律不用：

- ❌ `File.Exists(<父目录>\Launcher.exe)`（现 `GetExpectedResourcesPath` 有此判断，需删除）
- ❌ 读取/匹配父进程映像名（`Process.GetProcesses` / WMI，慢且同样可改名）
- ❌ 依赖 `Environment.CurrentDirectory`（启动器设的 CWD，可被任意改动）

InstallPath 只按"文件系统事实"推导，优先级：

```
A. 显式覆盖    --install-root / CNCNET_INSTALL_ROOT
              （不含 launcher.ini [Layout] InstallRoot：该文件就在安装根内，用它反推安装根属于循环依赖）
B. 启动器注入  CNCNET_INSTALL_ROOT = 启动器自身的 AppContext.BaseDirectory
              （可选，1 行代码；这是"报告事实"而非"解析配置"，不引入双解析分歧）
C. 资源锚点    从 StartupPath 向上 ≤3 层，找"直接子目录含 Resources"的那一级 → 该级即安装根
D. 目录名       StartupPath 的目录名 == ClientApp → 取其父目录
E. 兜底        InstallPath = StartupPath（开发环境 dotnet run / 非常规解包）
```

设计要点：

- **C 是主力**：`Resources` 是安装根必定存在的锚点（本方案约束：Resources 不跟着 GameDir 走），
  以它为锚可以把"启动器叫什么""客户端目录叫什么"全部从等式里消掉。
  直接复用现有 `FindGamePath` 的扫描逻辑（向上 ≤3 层找 `Resources` 子目录），
  因此**开发环境行为与当前版本逐路径一致**。
- **D 是兜底**：`ClientApp` 是 [publish.ps1](../../tools/publish.ps1) 产出的固定目录名，正常流程中用户不会改；
  仅在 `Resources` 缺失（用户误删 / 首次安装未完成）时生效，保证仍能定位到安装根。
- **B 是可选的加固项**：针对"连 `ClientApp` 也被改名/搬运"的极端整合包场景。
  启动器只传自己的目录，不解释 `GameDir`，因此不与客户端争夺"解析权"（§4.6 仍然成立）。
- 全部逻辑只用 `DirectoryInfo.Parent` / `Directory.Exists` / `Path.Combine`，
  **AOT 友好、无反射、无序列化**——但注意 InstallPath 由客户端计算，启动器即便不注入也不影响正确性。

---

## 4. 配置：`launcher.ini`

### 4.1 文件位置与示例

`<InstallPath>\launcher.ini`：

```ini
[Layout]
; 游戏内容目录：相对安装根，或绝对路径。
; 留空 / 文件不存在 / 该键不存在 → 旧行为（游戏内容与安装根同一目录）。
GameDir=

; 可选：自动探测用的游戏可执行文件名；不填则读取
; Resources\ClientDefinitions.ini [Settings] GameExecutableNames 的第一项（再缺省为 gamemd.exe）。
; GameExecutable=gamemd.exe

[Updater]
; 可选：追加"安装根归属"前缀（逗号分隔）。默认集合见 §6.2。
; InstallPrefixes=
```

### 4.2 解析优先级

```
0) 安装根：--install-root / CNCNET_INSTALL_ROOT /（缺省）按 §3.2 从启动目录确定性推导
   （注意：不含 launcher.ini —— 该文件就在安装根里，用它反推安装根是循环依赖）
1) 命令行参数        --game-dir=<path>
2) 环境变量          CNCNET_GAME_DIR
3) launcher.ini      [Layout] GameDir
4) 自动探测
5) 回退             GamePath = InstallPath（旧行为）
```

`ResourcesPath` **不可配置**：

```
ResourcesPath = InstallPath\Resources   // 固定
```

**为什么 Resources 不能改名/搬家：**

1. **先有鸡还是先有蛋**：`launcher.ini` 位于 InstallPath，读它必须先知道 InstallPath；
   而 InstallPath 的推导（§3.2 的 C）依赖「`Resources` 是安装根的直接子目录」这个锚点。
   若 Resources 的位置本身由配置决定，配置的定位就依赖配置自身 —— 循环依赖，无解。
2. **Resources 是客户端配置的根**：`ClientDefinitions.ini` 在 `Resources\` 下，
   它决定了游戏可执行名、必备文件清单等。把它的位置做成可配置，等于让"配置的位置"依赖配置。
3. **开发环境无兜底**：`dotnet run` 时既没有 `ClientApp` 目录名、也没有启动器注入，
   `Resources` 是唯一可用的锚点（现状 `FindGamePath` 正是靠它）。
4. **更新器收益为零**：`Resources` 本来就属于安装根归属前缀（§6.2），改名只增加一条需要回归的路径。

> 结论：**`GameDir` 是唯一可变项**，`Resources` 永远在 `InstallPath\Resources`。
> 这反而让 §3.2 的 C 分支从"启发式"升级为"强保证"。
> 确实需要非标准布局的极端场景，用 `--install-root` 指定整个安装根即可，不单独开放资源目录。

### 4.3 自动探测（GameDir 未配置时）

用于"没有 launcher.ini 也能自动识别新布局"：

```
gameExe = GameExecutableNames[0]（ClientDefinitions） ?? "gamemd.exe"

if File.Exists(InstallPath\gameExe)
    => GamePath = InstallPath                       // 旧布局
else
    candidates = InstallPath 的直接子目录中"包含 gameExe"的目录
    if candidates.Count == 1
        => GamePath = candidates[0]                 // 新布局，无需配置
    else
        => GamePath = InstallPath                   // 回退旧行为
           并记录警告日志（多个候选时提示写 launcher.ini）
```

说明：

- 探测标记从"Resources"改为**游戏可执行文件**，因为 Resources 已不随游戏目录移动。
- 只在安装根的直接子目录探测，不递归，避免误把 `Client\`、`Resources\` 里的内容当候选。
- 探测结果写入日志（`GamePath=... (auto-detected)`），便于排障。

### 4.4 校验与失败行为

| 情况 | 行为 |
|---|---|
| `GameDir` 指向不存在目录 | 启动时明确报错（不是静默回退），提示期望路径 |
| `GameDir` 存在但缺 `gameExe` | 同上，提示"该目录不是游戏目录" |
| `Resources` 缺失 | 保持现状：环境检测软提示，不崩溃 |
| `launcher.ini` 语法错误 | 忽略该键并按自动探测处理，记录日志，不阻断启动 |
| 多个候选且未配置 | 回退旧布局 + 日志警告 |

### 4.5 默认行为等价性（关键要求）

| launcher.ini | GameDir | 结果 |
|---|---|---|
| 不存在 | — | `GamePath = InstallPath`，`ResourcesPath = InstallPath\Resources`，**所有文件路径与当前版本完全相同** |
| 存在，GameDir 空 | — | 同上 |
| 存在，GameDir=game | `InstallPath\game` | 游戏内容进入子目录，客户端路径不变 |
| 存在，GameDir 绝对路径 | 绝对 | 同新布局 |

即：**没有 launcher.ini 时，行为逐路径等价于现状**，且不需要任何迁移。

### 4.6 配置由谁读取（唯一读取方）

**所有路径配置只由客户端读取**，位置固定在 Core 的 `ProgramConstants` 启动解析（§5.1）。

| 配置来源 | 读取方 | 说明 |
|---|---|---|
| `launcher.ini` | 客户端 | `ProgramConstants` 启动时读 `InstallPath\launcher.ini` |
| 命令行 `--game-dir` / `--install-root` | 客户端 | 读 `Environment.GetCommandLineArgs()`；Launcher 只透传，不解析 |
| 环境变量 `CNCNET_GAME_DIR` / `CNCNET_INSTALL_ROOT` | 客户端 | 读 `Environment.GetEnvironmentVariable` |
| `Resources\ClientDefinitions.ini [Settings] GameExecutableNames`（第一项） | 客户端 | 仅用于自动探测时的"游戏 exe 名" |

**Launcher 不读取任何布局配置**：

- 它的职责只有"拉起 `ClientApp\BlazorCncnetClient.exe` + 全量转发参数 + 透传退出码"。
- 这样避免 Launcher（NativeAOT）与客户端各解析一份而导致行为不一致；也避免 Launcher 引入 Core/Tools 依赖。
- 若将来确实需要 Launcher 做启动前预检，按 §5.8 的手写解析实现，且只能作为"预检/提示"，**权威解析仍在客户端**。

由此保证：同一份配置在任何入口（Launcher、桌面快捷方式、直接运行 exe）下解析结果一致。

---

## 5. 客户端改动清单

### 5.1 Core：`ProgramConstants`

文件：`src/BlazorCncnetClient/CnCNetClient.Core/ProgramConstants.cs`

新增/调整：

```csharp
public static readonly string StartupPath;     // 现状保留
public static readonly string InstallPath;     // 新增：确定性推导
public static readonly string ResourcesPath;   // 新增：固定 = InstallPath\Resources（不可配置）
public static string GamePath { get; }         // 改为解析结果（默认 InstallPath）

public static string ClientUserFilesPath => Combine(InstallPath, "Client"); // 原 GamePath\Client
public static string PluginsPath        => Combine(InstallPath, "Plugins"); // 新增
public static string GetResourcePath()     => ResourcesPath;                // 原 GamePath\Resources
public static string GetBaseResourcePath() => ResourcesPath;                // 原 GamePath\Resources
```

新增内部解析器（可放同文件或 `LayoutResolver.cs`）：

- `ResolveInstallPath(startupPath)`
- `ReadLayoutIni(installPath)`（用 `CnCNetClient.Tools.IniFile`）
- `ResolveGamePath(installPath, gameExeName, config)`（§4.3 算法）
- `GetExpectedGamePath(...)`：缺失提示用
- `FindGamePath(string)`：保留为兼容包装，返回解析后的 `GamePath`（`IAssetPathProvider` 仍可用）

注意：

- 这些是 `static readonly` 字段，初始化顺序要保证 `ResourcesPath` 先于 `GamePath` 计算（`GamePath` 探测需要读 `ClientDefinitions`）。
- `ClientConfiguration` 的构造发生在 `GamePath` 之后，不能反向依赖。
- `CLIENT_APP_DIRECTORY_NAME` 已有，InstallPath 推导的兜底分支（§3.2 的 D）复用；
  `LAUNCHER_EXECUTABLE_NAME` 不再参与推导（启动器可改名），保留常量仅供重启时取默认文件名。

### 5.2 Core：`ClientConfiguration`

- `GetBaseResourcePath()` / `GetResourcePath()` 改为指向 `ResourcesPath` 后，本文件逻辑无需改。
- 错误提示里 `GetExpectedResourcesPath` 改为指向 `ResourcesPath`。

### 5.3 Core：`UserINISettings`（客户端设置与游戏 INI 分离）

文件：`src/BlazorCncnetClient/CnCNetClient.Core/Settings/UserINISettings.cs`

现状：`Initialize(userIniFileName)` 同时从 `GamePath` 读 `ClientSettings.ini` 与 `RA2MD.ini`。

改为：

```csharp
public static void Initialize(string clientSettingsPath, string gameSettingsPath, string userIniFileName)
```

- 客户端设置：`InstallPath\ClientSettings.ini`（**位置不变**）
- 游戏设置：`GamePath\<SettingsFile>`（旧布局下仍为根目录，位置不变）
- `UserDefaults.ini`：`ResourcesPath\UserDefaults.ini`
- `MigrateGameSettingsToGameIni`、`SyncGameSettingsIni`、`SaveSettings` 全部使用上述两个路径

可选的一次性容错（推荐做，成本低）：

- 若 `GamePath != InstallPath` 且 `GamePath\RA2MD.ini` 不存在、而 `InstallPath\RA2MD.ini` 存在：
  - 首次启动时把根目录的 `RA2MD.ini` 复制（不删除，备份原文件）到 `GamePath`，并记日志。
  - 这样手动搬运游戏内容时漏了 `RA2MD.ini` 也能正常工作。

调用点：`Program.cs` 启动处改为传入两个路径。

### 5.4 UI/服务：资源根与安装根

需要把"用 `GamePath` 拼 `Resources` 或作为内容服务器根"的地方改为 `ResourcesPath` / `InstallPath`：

| 文件 | 现状 | 改为 |
|---|---|---|
| `Infrastructure/EnvironmentCheck.cs` | `GamePath = FindGamePath(StartupPath)` | 暴露 `InstallPath`、`ResourcesPath`、`GamePath` |
| `Program.cs`（`contentServer.Start`） | `Start(ProgramConstants.GamePath)` | `Start(ProgramConstants.InstallPath)`（URL 仍是 `Resources/...`） |
| `Components/Pages/Skirmish.razor`、`GameLobby.razor`、`LanGame.razor` | `ContentServer.Start(GamePath)` | `Start(InstallPath)` |
| `Components/Shared/SplashScreen.razor` | `Start(root)`（root 来自 GamePath） | `InstallPath` |
| `Infrastructure/MainMenuVideoService.cs` | `GameRoot => _env.GamePath` | 资源根（`ResourcesPath` 的父目录 = `InstallPath`） |
| `Infrastructure/LoadingScreenService.cs` | `_env.GamePath + BASE_RESOURCE_PATH` | `ProgramConstants.ResourcesPath` |
| `Infrastructure/UiDefinitionService.cs` | 同上 | 同上 |
| `Infrastructure/UiSoundService.cs` | `GamePath\Resources` | `ResourcesPath` |
| `Infrastructure/Theme/ThemeProvider.cs` | 相对 `Resources/...` | 根改为 `InstallPath`（内容服务器根） |
| `Program.cs`（插件发现） | `PluginCatalog.Discover(GamePath)` | `ProgramConstants.PluginsPath`（`InstallPath\Plugins`） |
| `Program.cs`（创建用户目录） | `ClientUserFilesPath` | 自动变为 `InstallPath\Client`，无需改调用 |
| `Infrastructure/GameFileSetupService.cs` | `_env.GamePath ?? StartupPath` | 保持（目标就是游戏内容目录） |

### 5.5 需要审计的"相对路径入口"

以下代码用相对路径拼 `GamePath`，其中若引用的是**客户端资源**（`Resources\...`），要改用资源根；若是游戏内容，保持 `GamePath`：

- `CnCNetClient.Domain/FileHashCalculator.cs`：`Resources\GameOptions.ini` → `ResourcesPath`；游戏 exe → `GamePath`。
- `CnCNetClient.Core/I18N/Translation.cs`（`TranslateFile` 目标路径）：确认目标属于游戏内容还是资源；按相对路径首段判断。
- `BlazorCncnetClient/Infrastructure/Options/OptionsWindowIni.cs`（`Source`/`Target`）：同上。
- `CnCNetClient.Core/INIProcessing/*`（`INI\...`）：游戏根，保持。
- `CnCNetClient.Domain/Multiplayer/*`（地图、spawn、规则）：游戏根，保持。
- `CnCNetClient.Online/TunnelHandler.cs`（`Client\`）：`ClientUserFilesPath` 已改，自动正确。
- `StatisticsService` / `LoadGameService` / `GameLogCollector` / `ReplayLaunchService` / `SkirmishService`：游戏根，保持。
- `ProgramConstants.GetResourcePath()` 的所有调用方：自动变为 `ResourcesPath`。

> 审计方法：全仓搜索 `ProgramConstants.GamePath` 与 `BASE_RESOURCE_PATH`，逐个标注"安装根 / 资源根 / 游戏根"。

### 5.6 `Program.cs` 启动顺序

建议顺序（避免静态初始化顺序坑）：

```
1. ProgramConstants 静态解析（InstallPath / ResourcesPath / GamePath）
2. UserINISettings.Initialize(InstallPath\ClientSettings.ini, GamePath\RA2MD.ini, "ClientSettings.ini")
3. Directory.CreateDirectory(ClientUserFilesPath)   // InstallPath\Client
4. PluginCatalog.Discover(PluginsPath)              // InstallPath\Plugins
5. 其余服务照旧
```

### 5.7 游戏启动链路（启动项 / 工作目录 / 关联进程）

启动游戏不止一条路径，需全部按"游戏内容根 = `GamePath`"复核：

| 位置 | 现状 | 新布局下 |
|---|---|---|
| `CnCNetClient.Integration/GameProcessLogic.cs` 主启动 | `FileName = GamePath\gameExecutable`，`WorkingDirectory = GamePath`，参数 `-SPAWN` | **无需改**，GamePath 指向 game\ 即正确 |
| Syringe 链路（`GameLauncherExecutableName`） | `FileName = GamePath\Syringe.exe`，参数带 `"gamemd.exe"` | **无需改**（两者都在 GamePath） |
| `ExtraExeCommandLineParameters`（MOD 附加参数） | 原样拼到命令行，相对路径以 CWD 解析 | **无需改**：CWD 仍是 GamePath |
| `DTA.LOG` / `TI.LOG` / `TS.LOG` 清理 | `GamePath\*.LOG` | **无需改**（游戏在 CWD 写日志） |
| QRes 窗口化启动 | `FileName = "qres.dat"`（裸文件名），`WorkingDirectory = GamePath`，参数里用 `GamePath\gameExecutable` | **已定：`qres.dat` 归 GameRoot，与 `syringe.exe` 同性质**。`FileName` 改绝对路径 `GamePath\qres.dat`；伴随文件（如 `qres32.dll`）必须与它同目录（原生 exe 的依赖按 exe 所在目录加载，不看 CWD）。`ResourcesPath\qres.dat` 仅作旧安装的迁移回退，两者都没有则跳过 QRes、照常启动 |
| 录像回放 | 写 `GamePath\spawn.ini` / `spawnmap.ini` 后走同一启动链 | **无需改** |
| 局域网开战 | 同上 | **无需改** |
| 地图编辑器（`ExtrasService.LaunchMapEditor` / `FinalSunSettings`） | `GamePath + MapEditorExePath`（默认 `FinalSun\FinalSun.exe`） | **已定：属于游戏工具，跟 `GamePath`，代码无需改**。编辑器与 `gamemd.exe` 同源（mod 包提供），且依赖游戏目录下的 INI/mix，放客户端侧反而跑不起来 |
| 客户端重启（`ClientRestart`） | 重启 `ClientApp\BlazorCncnetClient.exe`，CWD=ClientApp，透传参数 | **无需改**（不涉及 GamePath）；确保透传的 `--game-dir` 仍在参数里 |
| 更新后重启（`Updater` 第二阶段） | 通过 `InstallPath\Launcher.exe` | 见 §6.3，始终用 InstallPath |

结论：**主启动链已经全部走 `ProgramConstants.GamePath`，新布局下不需要改启动参数**。唯二需要动的是两处"工具归属"：`qres.dat` 改绝对路径（已确认随游戏走）、地图编辑器无需改（已确认随游戏走）。

### 5.8 Launcher 与 AOT 兼容的配置读取

Launcher 是 `PublishAot=true` + `InvariantGlobalization=true` 的独立 NativeAOT 工程（不引用 Core/Tools），因此：

**约束**

- 不能引用 `CnCNetClient.Tools.IniFile`（无项目引用；且不要为了配置给 Launcher 引入依赖）。
- 不能用反射型配置方案：`System.Configuration.ConfigurationManager`、`XmlSerializer`、`DataContractSerializer`、反射版 `System.Text.Json`/Newtonsoft。
- 避免文化相关 API（`ToUpper()` 等），一律 `StringComparison.OrdinalIgnoreCase`。
- 若将来改用 JSON，必须使用 `JsonSerializerContext` 源生成，而不是反射序列化。

**推荐方案（二选一）**

1. **Launcher 不读配置（首选，零风险）**
   - `launcher.ini` 只由客户端读取（客户端是普通自包含 JIT，`IniFile` 可用）。
   - Launcher 继续只做：拉起 `ClientApp\BlazorCncnetClient.exe`、透传全部参数、透传退出码。
   - 用户在命令行传 `--game-dir=...` 时，Launcher 原样转发即可（现有实现已经 `ArgumentList` 全量转发）。
   - 可选加固（不属于"读配置"）：`psi.Environment["CNCNET_INSTALL_ROOT"] = AppContext.BaseDirectory;`
     让客户端在 `ClientApp` 目录名也被改掉时仍能定位安装根（§3.2 的 B）。不写也不影响正确性。
   - 唯一的限制：Launcher 无法在启动前校验布局并弹错误框；由客户端报错（可接受）。

2. **Launcher 需要读配置时（预检/写环境变量）**
   - 在 Launcher 工程内写一个约 40 行的手写解析器，不使用任何反射：
     ```csharp
     // 仅解析 [Layout] 的键值；大小写不敏感；忽略 ; # 注释与空行。
     static string? ReadLayoutValue(string iniPath, string section, string key)
     {
         if (!File.Exists(iniPath)) return null;
         string? current = null;
         foreach (string raw in File.ReadLines(iniPath))
         {
             string line = raw.Trim();
             if (line.Length == 0 || line[0] is ';' or '#') continue;
             if (line[0] == '[' && line[^1] == ']') { current = line[1..^1].Trim(); continue; }
             if (!string.Equals(current, section, StringComparison.OrdinalIgnoreCase)) continue;
             int eq = line.IndexOf('=');
             if (eq <= 0) continue;
             if (!string.Equals(line[..eq].Trim(), key, StringComparison.OrdinalIgnoreCase)) continue;
             return line[(eq + 1)..].Trim();
         }
         return null;
     }
     ```
   - 读取结果只用于：
     - 传给客户端前设置环境变量 `CNCNET_GAME_DIR`（客户端解析优先级第 2 档）；
     - 或做一次存在性预检（失败时用 Win32 `MessageBox` P/Invoke 提示，AOT 可正常使用）。
   - 解析失败/文件缺失 → 返回 null，保持"未配置"语义（旧行为）。

**启动参数透传**

Launcher 已经全量转发 `args`，因此以下方式都可用，且不需要 Launcher 参与：

```
Launcher.exe --game-dir=game
Launcher.exe --game-dir=D:\Games\RA2
```

客户端在 §4.2 的第 1 档读取它。

---

## 6. 更新器方案（重点）

### 6.1 现状

`UpdateService` 目前把 `_env.GamePath` 整个交给 `Updater.Initialize(gamePath, gamePath\Resources, ...)`。`Updater` 内部所有文件操作都基于单一 `GamePath`：

- 版本检查 / 文件指纹：`SafePath.GetFile(GamePath, filename)`
- 下载落盘与 `_u` 暂存
- `updateexec` / `preupdateexec` 脚本的文件移动、合并、删除
- 自定义组件 `LocalPath`
- `version` / `version_u` / `updateconfig.ini` / `Updater\` 暂存目录
- 第二阶段（SecondStageUpdater）参数：`<callingExe> "<gamePath>"`

新布局下如果仍传 `GamePath = 游戏目录`，会把 `ClientApp\*`、`Launcher.exe` 写到游戏目录里，并向 `game\Launcher.exe` 找重启入口 → 直接损坏安装。

### 6.2 归属规则

给 `Updater` 增加"内容根"概念，保留 `InstallPath` 作为更新主根：

```csharp
Updater.Initialize(
    installPath:     ProgramConstants.InstallPath,
    resourcePath:    ProgramConstants.ResourcesPath,
    settingsIniName: "ClientSettings.ini",
    localGame:       ...,
    callingExeName:  "Launcher.exe",
    contentPath:     ProgramConstants.GamePath);   // 新增参数
```

内部解析函数：

```csharp
public static string ResolvePath(string relative)
{
    if (contentPath equals installPath)                 // 旧布局：直接拼，完全不变
        return Combine(installPath, relative);

    string top = FirstSegment(relative);
    if (InstallOwnedPrefixes.Contains(top))             // 客户端侧
        return Combine(installPath, relative);

    return Combine(contentPath, relative);              // 游戏内容
}
```

默认 `InstallOwnedPrefixes`（不区分大小写）：

```
ClientApp
Resources
Updater
Plugins
Client
Launcher.exe
launcher.ini
ClientSettings.ini
version
version_u
updateconfig.ini
updateexec
preupdateexec
```

可通过 `launcher.ini [Updater] InstallPrefixes` 追加（例如未来新增的客户端目录）。

判定原则：

- **客户端侧文件**：随客户端发布、位于安装根、更新后需重启客户端/更新器。
- **游戏内容**：由 MOD 仓库提供、位于 GamePath、更新后由客户端落盘。
- 未知首段默认按**游戏内容**处理（更符合"根目录干净"的意图），并在日志中打印分类结果，便于排障。

### 6.3 替换点（`Updater.cs`）

把下列位置的 `GamePath` 拼接替换为 `ResolvePath(...)`（保持方法签名不变，内部换根）：

| 行（当前参考） | 用途 |
|---|---|
| ~471 `TryGetUniqueId` | 文件指纹 |
| ~730 / ~788 | 自定义组件本地路径 |
| ~803 / ~835 | `updateexec` / `preupdateexec` 下载路径 |
| ~866–1070 | 脚本解析：`GetFile` / `GetDirectory` / `MoveTo` / `CombineFilePath` / `CombineDirectoryPath`（移动、合并、删除、建目录） |
| ~1109 / ~1179 | 版本检查与文件存在性 |
| ~1300–1302 | `Updater\` 暂存目录与 `version` / `version_u`（**始终 InstallPath**） |
| ~1318–1323 | `Theme_c.ini` → `INI\Theme.ini`（内容根） |
| ~1332 | 旧版第二阶段目录（InstallPath） |
| ~1422 / ~1432 | 第二阶段参数：**传 InstallPath** |

`CustomComponent.cs`：

- `Updater.GamePath` 的所有拼接改为 `Updater.ResolvePath(LocalPath)`。
- 组件 `LocalPath` 为 `Resources\...` 时自动落安装根，为 `INI\...` 等自动落内容根。

关键点：

- `version` 文件内的条目是相对路径；解析器保证同一条目在旧/新布局下都能找到同一物理文件。
- **清单自带 GameDir 前缀时不二次映射**：`tools/update-e2e stage` 按发布目录扫描生成条目，发布时用了 `-GameDir game`，条目本身就是 `game/INI/...`。`ResolvePath` 先判断"按安装根拼接后的路径是否已位于内容根之下"，是则直接使用；归属表只用于"清单为旧格式（`INI/...`）、本地布局与发布布局不一致"的兼容兜底。
- `_u` 暂存：下载时写到 `ResolvePath(filename) + "_u"`，最终改名也在同目录完成。
- 第二阶段暂存目录固定 `InstallPath\Updater`；如果该次更新同时包含内容文件，暂存子树要按 `Path.GetRelativePath(InstallPath, resolvedPath)` 保留相对层级（例如 `Updater\game\INI\...`），使预编译的 SecondStageUpdater 按传入的 InstallPath 移动后仍落在正确位置。
- SecondStageUpdater 是随资源分发的预编译程序，**不改其协议**：参数仍然是"调用方 exe + 安装根"。重启入口 `Launcher.exe` 在安装根，天然成立。

### 6.4 `UpdateService` 调整

```csharp
Updater.Initialize(
    _env.InstallPath,
    SafePath.CombineDirectoryPath(_env.InstallPath, ProgramConstants.BASE_RESOURCE_PATH),
    ClientConfiguration.Instance.SettingsIniName,
    ClientConfiguration.Instance.LocalGame,
    LauncherExeName,
    _env.GamePath);
```

- `EnsureLauncherExeConfigured(_env.InstallPath)`：ClientDefinitions 在 `ResourcesPath`，Launcher 在 `InstallPath`，逻辑不变。
- `ReplayManager.UpdaterReplayGameVersion` 等只读属性不变。

### 6.5 失败与回退

- 任一解析结果落在安装根之外（相对路径 `/`、`..` 越界）：拒绝并记错误，更新中止（安全边界）。
- `ResolvePath` 打印分类日志（首次出现某前缀时），便于用户反馈问题。
- 旧布局（`contentPath == installPath`）走快速路径，完全不改变现有行为。

---

## 7. 布局切换与迁移

> **不提供迁移脚本**：迁移是一次性、需要逐文件判断归属的操作，交给 Agent 按本节执行；
> 人工操作也按同一清单核对。任何情况下都**不删除**文件，移动前先备份或先复制后校验再删源。

### 7.1 Agent 迁移手册：旧布局 → 新布局

#### 7.1.1 前置检查（只读，不做修改）

1. 确认客户端与游戏进程均已退出（文件被占用时移动必然失败）。
2. 确定 `InstallPath` = `Launcher.exe`、`ClientApp\`、`Resources\` 所在目录。
3. 从 `Resources\ClientDefinitions.ini` 读取：
   - `[Settings] GameExecutableNames`（取第一个；键缺失时回退 `gamemd.exe`）
   - `[Settings] GameLauncherExecutableName`（启动链，通常是 `Syringe.exe`）
   - `[Settings] SettingsFile`（游戏侧设置文件名；YR 通常为 `RA2MD.ini`）
   - `[Settings] MapEditorExePath`（默认 `FinalSun\FinalSun.exe`）
4. 读取 `InstallPath\launcher.ini`：`[Layout] GameDir` 已有有效值时说明已是新布局，停止并报告。
5. 确认当前是旧布局：`InstallPath\<GameExecutable>` 存在。若根下没有但子目录有，说明已是新布局或混合布局，先报告，不要移动。
6. 记录迁移前各顶层项列表到迁移报告（用于回滚核对）。

> 下文的 `<GameExecutable>` 均指 `GameExecutableNames` 的第一项。

#### 7.1.2 创建目标目录

在 `InstallPath` 下创建用户指定的 `game\`（名字任意，但不得与 `ClientApp` / `Resources` / `Client` / `Plugins` / `Updater` 重名）。

#### 7.1.3 必须移动（GameRoot 归属，存在才移动，保持相对结构）

- 游戏可执行：`<GameExecutableNames[0]>`、`<GameLauncherExecutableName>`（如 `Syringe.exe`）
- `INI\`
- `Maps\`，以及根目录下的 `*.map` / `*.yrm`
- 游戏数据：MOD 包提供的 `*.mix`、`*.mmx`、`*.dat`、`*.sdp`、`*.vxl`、`*.hva`、`*.shp`、`*.pal`
- `<SettingsFile>`（如 `RA2MD.ini`）
- `spawn.ini`、`spawnmap.ini`、`Saved Games\`
- 运行产物与游戏日志：`Screenshots\`、`debug\`、`EXCEPT.TXT`、`SYNC*.TXT`、`DTA.LOG` / `TI.LOG` / `TS.LOG`
- `Theme_c.ini`（更新临时文件，可一并移动；更新器会在下次更新时重新生成）
- 渲染器配置与 dll：`ddraw.ini`、`dxwnd.ini`、`ddraw.dll`、`libwine.dll`、`wined3d.dll` 等（若在根）
- 旧版统计/回放：`dscore.dat`、`*.yre` / `*.rep` 等
- `qres.dat` 及伴随文件（`qres32.dll` 等，**必须与 qres.dat 同目录**）
- `FinalSun\`（地图编辑器，含 `FinalSun.ini`）
- MOD 自带的其他游戏侧文件/目录（按 7.1.4 判定）

#### 7.1.4 判定规则（清单之外的文件）

- 路径含 `Resources` → 客户端资源，**永远不动**。
- 以下属安装根，**永远不动**：`ClientApp\`、`Plugins\`、`Client\`、`Updater\`、
  `Launcher.exe`、`launcher.ini`、`ClientSettings.ini`、`version`、`version_u`、
  `updateconfig.ini`、`updateexec`、`preupdateexec`。
- 其余按"谁维护、谁读写"判断：
  - MOD/游戏包提供、由游戏进程读取或写入 → 移动到 `GameDir`；
  - 客户端/更新器提供 → 留在根；
  - 无法判断 → **不要移动**，写入迁移报告的"待确认"清单。
- 不要移动 `Resources\` 内的任何东西（含 `ClientDefinitions.ini`、主题、翻译、`UpdaterConfig.ini`、`SecondStageUpdater`）。

#### 7.1.5 写 `launcher.ini`

```ini
[Layout]
GameDir=game
```

- 相对 `InstallPath` 或绝对路径均可；不要写 `[Layout] InstallRoot`（该键不存在）。
- 建议显式配置而不是依赖自动探测：安装根存在多个含游戏 exe 的子目录时，自动探测会回退旧布局。

#### 7.1.6 迁移后校验（全部通过才算完成）

1. `<InstallPath>\Resources\ClientDefinitions.ini` 仍存在。
2. `<InstallPath>\ClientApp\BlazorCncnetClient.exe` 仍存在。
3. `<InstallPath>\launcher.ini` 存在且 `GameDir` 指向已存在目录。
4. `<InstallPath>\game\<GameExecutable>` 存在。
5. `<InstallPath>\game\<SettingsFile>` 存在（客户端虽有一次性复制容错，但迁移时应主动移动）。
6. `qres.dat` 若原本在根，现在位于 `game\` 且伴随 dll 同目录。
7. `Client\`、`Plugins\`、`version`、`version_u`、`ClientApp\`、`Resources\` 未被移动。
8. 启动客户端，日志出现
   `安装布局：InstallPath=...；ResourcesPath=...；GamePath=...\game`；
   首页、闪屏、主菜单主题、音效正常；进入一次遭遇战，确认 `game\spawn.ini` 生成、游戏能启动。

#### 7.1.7 回滚（新 → 旧）

1. 清空 `launcher.ini` 的 `GameDir`（或删除 `launcher.ini`）。
2. 把 `game\` 下内容移回 `InstallPath`（保持结构；目标已存在则停下报告，不覆盖）。
3. 重启客户端；根下重新出现 `<GameExecutable>` 即恢复旧布局。

> 移动实现建议：同盘用 `Move-Item`；跨盘用 `Copy-Item -Recurse`，校验文件数与大小后再删除源。
> 任何目标已存在一律停止并报告，不要覆盖。

### 7.2 新 → 旧

按 §7.1.7 执行；完成后确认 `Resources\`、`ClientApp\`、`Client\`、`Plugins\`、更新元数据未被触碰。

### 7.3 客户端容错（已实现）

- `GamePath != InstallPath` 且 `GamePath\<SettingsFile>` 缺失、`InstallPath\<SettingsFile>` 存在时：
  启动时复制到游戏目录（保留原文件）并记日志。
- 显式配置了 `GameDir`、但安装根下仍存在游戏可执行文件时：日志警告"请确认游戏文件已移动"。
- 未配置 `GameDir` 且安装根下有多个含游戏 exe 的子目录时：回退旧布局并日志提示写 `launcher.ini`。

### 7.4 打包脚本

`tools/publish.ps1` 增加参数（仅影响打包布局，不是编译期绑定）：

```powershell
.\tools\publish.ps1 -GameDir game           # 生成新布局
.\tools\publish.ps1                         # 默认旧布局，行为不变
```

行为：

- 发布客户端到 `ClientApp\`、Launcher 到根（现状不变）。
- 若指定 `-GameDir`：
  - 把游戏内容（`Resources` 以外的游戏文件）放入 `<publish>\<GameDir>\`；
  - 在 `<publish>\launcher.ini` 写入 `[Layout] GameDir=<GameDir>`；
  - 校验报告记录布局类型与关键路径。
- 由于发布产物本身不含游戏文件，脚本主要处理"已有的游戏文件目录"场景（例如给测试根 `dist\gametest` 打布局）；无游戏文件时只写 `launcher.ini`。

**不提供 `migrate-layout.ps1`**：布局迁移按 §7.1 的 Agent 迁移手册执行（需要逐文件判断归属，不适合固定脚本）。

---

## 8. 兼容性保证（必须满足）

1. **没有 `launcher.ini`**：`GamePath == InstallPath`、`ResourcesPath == InstallPath\Resources`，所有路径与当前版本一致；不产生任何新文件、不需要迁移。
2. **`GameDir` 留空**：同上。
3. **旧布局下更新器快速路径**：`contentPath == installPath` 时 `ResolvePath` 直接拼接，行为等同现状。
4. **配置文件损坏**：不阻断启动，按自动探测/旧行为处理，并记日志。
5. **客户端侧文件永不移动**：`ClientApp`、`Resources`、`ClientSettings.ini`、`Client\`、`Plugins\`、更新元数据。
6. **游戏进程调用不变**：工作目录始终为 `GamePath`；`spawn.ini`、`Syringe.exe` 均在该目录下解析。

---

## 9. 测试矩阵

| 场景 | 旧布局 | 新布局（GameDir=game） |
|---|---|---|
| 环境检测 / 首页信息 | 通过 | 显示 GamePath=...\game |
| 启动遭遇战 | 通过 | 通过（spawn.ini 落在 game\） |
| Syringe 启动链 | 通过 | 通过（Syringe/gamemd 均在 game\） |
| QRes 窗口化启动 | 通过 | `GamePath\qres.dat` 绝对路径；缺失时跳过 QRes |
| 地图编辑器 | 通过 | 跟 `GamePath`，代码不改（§5.7） |
| 联机建房/加入/开战 | 通过 | 通过 |
| 局域网 | 通过 | 通过 |
| 读档 / 录像回放 | 通过 | 通过（Saved Games 在 game\） |
| 设置保存 | ClientSettings.ini 根、RA2MD.ini 根 | ClientSettings.ini 根、RA2MD.ini game\ |
| 主题 / 音效 / 图标 / 视频 | 通过 | 通过（Resources 仍在根） |
| 插件加载 | 通过 | 通过（Plugins 仍在根） |
| 自定义地图缓存 / 预设 | 通过 | 通过（Client\ 仍在根） |
| 更新检查（无需下载） | 通过 | 版本文件识别正确，不误判缺失 |
| 更新下载（内容文件） | 落根 | 落 game\ |
| 更新下载（ClientApp/Resources） | 落根 | 落安装根 |
| 自更新 + 第二阶段重启 | 通过 | Launcher 在根，重启正常 |
| 自定义组件下载 | 通过 | 按归属正确落盘 |
| 统计 / 崩溃日志收集 | 通过 | 统计在 game\、日志按现有逻辑 |
| `--game-dir` 指定子目录 | — | 以该目录为 GamePath 启动，存档/游戏设置随之隔离 |
| `--install-root` 显式指定 | — | 客户端目录不在默认位置时仍能定位 Resources/Game |
| 缺失配置/错误配置 | — | 明确报错或回退旧行为 |

补充负向测试：

- `GameDir` 指向不存在目录 / 空目录。
- 安装根同时存在 `gamemd.exe` 和 `game\gamemd.exe`（应优先旧布局并警告）。
- 两个子目录都含 `gamemd.exe`（应回退旧布局并提示配置）。
- `launcher.ini` 只读 / 编码为 UTF-16 / 含 BOM。

---

## 10. 风险与缓解

| 风险 | 级别 | 缓解 |
|---|---|---|
| 更新器文件归属判断错误，写错目录 | 高 | 默认前缀表 + 配置追加 + 首现日志 + 试运行（dry-run 日志） |
| SecondStageUpdater 为预编译二进制，行为不可改 | 中 | 不改协议，始终传 InstallPath；用"同时更新 ClientApp 与 game 内容"的假包实测 |
| 相对路径含 `..` 或绝对路径导致越界 | 中 | 统一 `ResolvePath` 做规范化 + 越界拒绝 |
| 用户手动搬目录漏文件（尤其 RA2MD.ini） | 中 | §7.3 容错 + §7.1 Agent 迁移手册（含校验清单） |
| 第三方 MOD 的 updateconfig 路径不规范 | 中 | 归一化（反斜杠、大小写、前导 `.\`）；未知前缀按内容根并记录 |
| Launcher 为 NativeAOT，不能用反射型配置/序列化 | 中 | 首选 Launcher 不读配置；确需读取时使用 §5.8 的手写 INI 解析（无反射），JSON 只用源生成 |
| 切换游戏目录 vs 固定互斥锁/自更新等待 | 中 | 保持单实例；切换目录需先退出客户端 |
| 静态初始化顺序（GamePath 依赖 Resources 配置） | 低 | §5.6 固定顺序；解析器无循环依赖 |
| 多份相似路径逻辑漂移 | 低 | 只保留 `ProgramConstants` 一处权威解析，其他全部引用 |

---

## 11. 实施阶段与验收

### M1：路径模型与运行期（不改更新器）

改动：`ProgramConstants` 三根解析 + `launcher.ini` + `EnvironmentCheck` + 资源根调用点 + `PluginsPath` + `qres.dat` 改绝对路径（随游戏内容走）。Launcher 默认不改（只在选择方案 2 时加 §5.8 的手写解析）。

验收：

- 旧布局回归全绿，`launcher.ini` 缺失时路径与现状一致。
- 新布局能启动、进入遭遇战/联机、Resources 正常加载；Syringe、QRes（如启用）、录像回放正常。
- 无游戏文件时可给出明确提示。

### M2：设置与用户数据拆分

改动：`UserINISettings.Initialize` 双路径 + `RA2MD.ini` 容错迁移 + 统计/日志归属确认。

验收：

- 旧布局设置读写位置不变。
- 新布局：`ClientSettings.ini` 在根、`RA2MD.ini` 在 game\；双向切换不丢设置。

### M3：更新器

改动：`Updater` 增加 `contentPath` 与 `ResolvePath`；替换所有拼接点；`CustomComponent`；`UpdateService` 传参；`launcher.ini [Updater]` 可选前缀。

验收：

- 旧布局更新行为无变化。
- 新布局：内容文件落 game\，ClientApp/Resources/版本文件落根；更新后重启正常。
- 构造"同时更新两端"的测试包，验证第二阶段。

### M4：打包与迁移工具

改动：`publish.ps1 -GameDir`、§7.1 Agent 迁移手册（不提供迁移脚本）。

验收：一键生成新布局测试根并跑通 §9 全部场景。

---

## 12. 附：解析伪代码

```csharp
static void ResolveLayout(string startupPath)
{
    // ① 安装根：不依赖启动器文件名，也不读 launcher.ini（它就在安装根里，读了是循环依赖）
    InstallPath =
        CommandLine("--install-root")
        ?? Env("CNCNET_INSTALL_ROOT")                                  // 启动器可选注入其 BaseDirectory
        ?? FindResourcesAnchor(startupPath)                            // C：向上 ≤3 层找"含 Resources 子目录"的那一级
        ?? (IsClientAppDir(startupPath) ? Parent(startupPath) : null)  // D
        ?? startupPath;                                                // E：开发环境 / 非常规解包

    // ② 资源根：固定，不可配置（§4.2）
    ResourcesPath = Combine(InstallPath, "Resources");

    // ③ 布局配置（此刻才能定位到文件）
    var cfg = ReadLauncherIni(Combine(InstallPath, "launcher.ini")); // 缺失时返回空配置

    string gameExe = cfg.GameExecutable
        ?? First(ReadIniList(Combine(ResourcesPath, "ClientDefinitions.ini"), "Settings", "GameExecutableNames"))
        ?? "gamemd.exe";

    string gameDir = CommandLine("--game-dir")
        ?? Env("CNCNET_GAME_DIR")
        ?? cfg.GameDir;

    if (!string.IsNullOrWhiteSpace(gameDir))
    {
        GamePath = Path.IsPathRooted(gameDir) ? gameDir : Combine(InstallPath, gameDir);
        if (!File.Exists(Combine(GamePath, gameExe)))
            throw new LayoutException($"GameDir '{GamePath}' does not contain {gameExe}.");
        return;
    }

    if (File.Exists(Combine(InstallPath, gameExe)))
    {
        GamePath = InstallPath;                      // 旧布局
        return;
    }

    var candidates = Directories(InstallPath)
        .Where(d => !IsInstallOwned(d) && File.Exists(Combine(d, gameExe)))
        .ToList();

    if (candidates.Count == 1)
    {
        GamePath = candidates[0];                    // 新布局自动识别
        Log($"GamePath auto-detected: {GamePath}");
        return;
    }

    if (candidates.Count > 1)
        LogWarning("Multiple game folders found; specify [Layout] GameDir in launcher.ini.");

    GamePath = InstallPath;                          // 回退旧行为
}
```

---

## 13. 明确不做的事

- 不移动 `Resources`（用户明确要求留在根）。
- 不把 `ClientApp`、`Launcher.exe`、`ClientSettings.ini`、`Client\`、`Plugins\` 放进 GameDir。
- 不修改 Syringe/gamemd 的启动参数与工作目录语义。
- 不修改 SecondStageUpdater 的二进制/协议。
- 不引入编译期宏或不同构建产物；同一份程序同时支持两种布局。
- 不做**进程内运行时切换游戏目录**（静态路径/配置单例，切换必须重启进程）。
