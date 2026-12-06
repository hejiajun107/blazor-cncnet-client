# MOD 配置迁移指南：旧 XNA 客户端 → Blazor 客户端

> **范围**：本文只讲新客户端**官方内置功能**相关的迁移做法——改哪些 INI、补哪些文件、加哪些资源和翻译。
> 通过插件（`Plugins/<id>/`）实现的定制功能属于各 MOD 自己的扩展，不在本文范围内；
> 插件机制见 `docs/plugin-dev.md`。
>
> 适用对象：把一个老 XNA 客户端的 MOD 目录（`Resources/`、`INI/`、`Client/`）迁移到
> `blazor-cncnet-client` 宿主上的 MOD 作者。

---

## 1. 迁移前准备

1. 备份旧的 `Launcher.exe` 与 `Client/` 用户数据目录。
2. 部署新客户端：`Launcher.exe` + `ClientApp/`（自包含发布产物），MOD 自己的
   `Resources/`、`INI/`、地图与游戏本体保持不变。
3. 记录当前客户端版本：上游 **v2.12+** 有一批 INI 行为变更（尤其是大厅选项），
   旧配置不能原样照搬。
4. 日志位置：`ClientApp/logs/client-*.log`（界面/加载），`ClientApp/logs/connection.log`
   （联机与更新）。排查时先看这两处。

### 目录职责

| 目录 | 用途 | 迁移时注意 |
|---|---|---|
| `ClientApp/` | 客户端程序与 `wwwroot` | 整体替换，不要往里放 MOD 配置 |
| `Resources/` | 客户端 INI、主题、翻译、随包资源 | 主要迁移对象 |
| `INI/` | 游戏规则/战役数据（`Battle.ini`、规则 INI） | 默认沿用，客户端只读 |
| `Client/` | 用户级数据（设置、缓存） | 保留用户数据，不要用旧版覆盖 |
| `Plugins/` | 插件（自定义扩展） | 不在本文范围 |

---

## 2. 配置对照总表（老 → 新）

| 旧客户端配置 | 新客户端做法 | 备注 |
|---|---|---|
| `GameOptions.ini` 的 `[MultiplayerGameLobby]` / `[SkirmishLobby]` 中的 `CheckBoxes` / `DropDowns` 列表 | 各 lobby INI 的 `[GameOptionsPanel]` 中 `$CC` 类型化控件声明 + 每个选项自己的节 | v2.12+ 不再读取旧列表，必须迁移 |
| 单一 `MultiplayerGameLobby.ini` | `GameLobbyBase.ini`（公共选项）+ `MultiplayerGameLobby.ini`（联机）+ `LANGameLobby.ini`（局域网）+ `SkirmishLobby.ini`（遭遇战），用 `BasedOn` 继承 | 旧 MOD 通常缺 `LANGameLobby.ini` |
| `ClientDefinitions.ini [Settings]` 无 `ClientGameType` | `ClientDefinitions.ini [Settings] ClientGameType=...` | 缺失会启动失败 |
| 无必需文件清单 | `ClientDefinitions.ini [Settings] RequiredFiles=...` | 缺失会拦截启动 |
| 主菜单入口由代码硬编码 | `MainMenu.ini` 各按钮节 `Visible=` | 新客户端独有入口默认隐藏 |
| 附加功能窗按钮由代码控制 | `GenericWindow.ini` / `ExtrasWindow.ini` 中 `[btnEx*] Visible=` | `ExtrasWindow.ini` 缺失时回退 `GenericWindow.ini` |
| 主菜单背景视频写死在客户端 | `ClientDefinitions.ini [MainMenu] Video=` | 支持内置视频或游戏内相对路径 |
| 启动闪屏品牌写死 | `ClientDefinitions.ini [LoadingScreen] BrandTitle=` / `BrandSubtitle=` | 见 §5.4 已知问题 |
| 自制翻译包 | `Resources/Translations/<locale>/Translation.ini` | 官方多语言机制，见 §6 |
| `INI/Battle.ini` 战役表 | 原样保留 | `Scenario` 为空的行是分组标题行 |

---

## 3. 首次启动必需项

### 3.1 `ClientDefinitions.ini [Settings]`

```ini
[Settings]
ClientGameType=Ares
RequiredFiles=BINKW32.DLL,Blowfish.dll,gamemd.exe,language.mix,ra2.mix,ra2md.mix,syringe.exe
WindowTitle=你的 MOD 名
```

- `ClientGameType`：声明游戏类型（如 `YR`、`Ares`）。**漏填会直接报**
  `It seems the client configuration was not migrated… ClientGameType` 并终止初始化。
- `RequiredFiles`：逗号分隔、相对游戏根。启动检测时缺失即拦截并提示缺少的文件；
  只列真正必需的运行文件，过场动画等可选 `*.mix` 不必列入（否则玩家缺文件就无法启动）。
- 若旧 `ClientDefinitions.ini` 没有这两个键，迁移时**必须补**。

### 3.2 常见首次启动错误

| 报错/现象 | 原因 | 处理 |
|---|---|---|
| `client configuration was not migrated… ClientGameType` | 缺 `ClientGameType` | 按 §3.1 补键 |
| 「缺少游戏运行文件（N 个）：xxx」 | `RequiredFiles` 与实际文件不符 | 校正清单，剔除可选文件 |
| 卡在环境检测页 | 资源或必需文件缺失 | 看 `client-*.log` 的缺失项，补齐后重启 |

---

## 4. 大厅选项迁移（`$CC` 声明）

### 4.1 为什么要迁移

v2.12+ 的客户端读取的是 lobby INI 里的 `[GameOptionsPanel] $CC` 声明，不再读
`GameOptions.ini` 的 `CheckBoxes` / `DropDowns` 列表。只改 `GameOptions.ini` 不会生效，
界面会显示上游默认选项集。

### 4.2 文件与继承关系

```
GenericWindow.ini                 ; 基础窗口布局
 └─ GameLobbyBase.ini             ; [GameOptionsPanel] 选项声明 + 各选项节
     └─ MultiplayerGameLobby.ini  ; 联机房间布局，BasedOn=GameLobbyBase.ini
         ├─ LANGameLobby.ini      ; 局域网，BasedOn=MultiplayerGameLobby.ini
         └─ SkirmishLobby.ini     ; 遭遇战（可做差异化）
```

- `GameLobbyBase.ini` 可直接从新客户端随包资源复制一份，再把选项声明替换成你自己的。
- 旧 MOD 若只有 `MultiplayerGameLobby.ini`，需要补 `LANGameLobby.ini`，否则 LAN 房间缺配置。
- `MultiplayerGameLobby.ini [INISystem] BasedOn` 必须指向 `GameLobbyBase.ini`（不能还是
  `GenericWindow.ini`）。

### 4.3 `[GameOptionsPanel]` 写法

```ini
[INISystem]
BasedOn=GenericWindow.ini

[GameOptionsPanel]
; 复选框：顺序 = 联机广播位序，不要随意调整
$CC-GO01=chkCrates:GameLobbyCheckBox
$CC-GO02=chkShortGame:GameLobbyCheckBox
; ……
; 下拉框：同样按广播顺序
$CC-GODD01=cmbCredits:GameLobbyDropDown
$CC-GODD02=cmbStartingUnits:GameLobbyDropDown
```

- 左侧 `$CC-GO01..NN` / `$CC-GODD01..NN` 是控件槽，右侧 `节名:类型`。
- 有几种控件就有几条声明；顺序决定联机房间里的排列与广播位序。
- 每个选项在下方单独成节，沿用旧 `GameOptions.ini` 的语义键：

```ini
[chkCrates]
Text=工具箱
ToolTip=是否开启工具箱
Checked=True
SpawnIniOption=Crates
```

| 键 | 作用 |
|---|---|
| `Text` / `ToolTip` | 显示文本（可被翻译包覆盖） |
| `Checked` | 默认勾选 |
| `SpawnIniOption` | 写进 `spawn.ini` 的选项键 |
| `CustomIniPath` | 映射到自定义游戏 INI 键（与 `SpawnIniOption` 二选一） |
| `Reversed` | 值取反（适用于「禁止 xxx」类开关） |
| `Items` / `DataWriteMode` | 下拉项与写盘方式 |

### 4.4 遭遇战差异化

`SkirmishLobby.ini` 以 `MultiplayerGameLobby.ini` 为基础，按需隐藏/新增：

- 隐藏联机专属项（例如 `chkIngameAllying`）；
- 把联机速度档换成遭遇战速度档（下拉位置要对应，例如第 3 个下拉）；
- 下拉框命名要与客户端广播名单一致（如联机用 `cmbGameSpeedCapMultiplayer`，
  遭遇战用 `cmbGameSpeedCapSkirmish`），否则不会被识别为广播项。

### 4.5 验证

- 进入联机 / 局域网 / 遭遇战三个界面，确认选项数量、顺序与旧客户端一致；
- 勾选/切换后开局，检查 `spawn.ini` 中对应键是否写入；
- 若选项没出现：先确认 `BasedOn` 链路，再确认是否还在依赖 `GameOptions.ini`。

---

## 5. 主菜单与窗口配置

### 5.1 `MainMenu.ini` 入口显隐

新客户端内置了旧版没有的入口（地图编辑器、附加功能），它们默认可能是隐藏的：

```ini
[btnMapEditor]
Visible=True

[btnExtras]
Visible=True
```

- 只改 `Visible`，不用改客户端。
- 新客户端没有对应页面的旧入口（例如「资料库」占位项）保持隐藏即可。

### 5.2 附加功能窗按钮显隐

`ExtrasWindow.ini` 缺失时客户端回退读 `GenericWindow.ini`：

```ini
[btnExStatistics]
Visible=False

[btnExMapEditor]
Visible=False

[btnExCredits]
Visible=False
```

需要恢复时改回 `True` 或删除对应行。

### 5.3 主菜单背景视频

```ini
[MainMenu]
Video=Resources/your_menu.mp4
```

| 值 | 含义 |
|---|---|
| 空 / 删除该行 | 使用客户端内置 YR 视频 |
| `yr` / `ra2` | 内置视频 |
| 其它 | 游戏根目录相对路径，由客户端内容服务器提供 |

### 5.4 启动闪屏品牌

```ini
[LoadingScreen]
BrandTitle=Your Mod
BrandSubtitle=COMMAND & CONQUER
```

在 `ClientDefinitions.ini` 中配置这两项即可替换启动闪屏的品牌标题与副标题；
保存后重启客户端生效。

### 5.5 隐藏内置菜单

`ClientDefinitions.ini` 的 `[UI] HiddenMenus` 可隐藏指定内置入口（默认含 `lore`）。
旧 MOD 不需要的入口在这里声明，比在布局里硬删更稳。

---

## 6. 多语言（官方翻译机制）

### 6.1 目录与文件

```
Resources/
  Translations/
    zh-Hans/Translation.ini
    en/Translation.ini
    <其它 locale>/Translation.ini
```

```ini
[General]
Name=简体中文
Author=Your Mod

[Values]
INI:ClientDefinitions:WindowTitle=你的 MOD 名
```

- 每个语言一个目录，目录名即 locale；有 `Translation.ini` 才会被识别。
- 缺键时**回退到 INI 原文**，不会报错，所以可以只翻译一部分。

### 6.2 键的约定

| 键形态 | 示例 | 用途 |
|---|---|---|
| `INI:<文件>:<节>:<键>` | `INI:ClientDefinitions:WindowTitle` | 游戏/客户端 INI 文本 |
| `INI:Sides:<原文>` | `INI:Sides:盟军=Allied` | 阵营名等按原文查表 |
| `INI:Maps:<相对路径>:<字段>` | `INI:Maps:Maps/Standard/xmp29u2:Description` | 地图名/简报；路径分隔符 `/`、`\` 均兼容 |
| `Client:UI:*` | — | 客户端自带 UI 文案（优先取翻译包） |

### 6.3 优先对齐官方翻译（建议）

迁移时先以客户端自带的官方语言包（`en` / `zh-Hans`）为基准，再补 MOD 自己的内容：

1. **官方已有的键直接沿用**：术语、阵营名、单位名、界面文案与官方保持一致，不要另起
   一套叫法（例如阵营名统一用官方译名），避免同一界面中英混排或前后不一致。
2. **以官方文件为底稿**：先把官方 `Translation.ini` 复制到自己的
   `Resources/Translations/<locale>/`，只修改需要改的条目。
3. **只给新增内容补键**：MOD 新增的界面/任务/单位才起新键，官方已收录的不要重复定义。
4. **中英键集合对齐**：`zh-Hans` 与 `en` 尽量保持相同的键集合，切换语言时不会出现
   一侧缺译、另一侧仍是原文的情况。
5. **改动尽量小**：官方词条能不改就不改，后续跟进上游翻译更新时冲突最少。

### 6.4 注意事项

- 值里**不要出现英文分号 `;`**：INI 解析会把 `;` 之后当行内注释，导致文本被截断。
- 战役文本的键以 `Battle.ini` 的节名为准：`INI:Missions:<节名>:Description`、
  `:LongDescription`、`:Tag`、`:TagAbbreviation`。
- 先补中文，再补英文；同一键在两边缺失时都以 INI 原文兜底。

---

## 7. 游戏数据 INI（`INI/`）

- `Battle.ini`：`[Battles]` 是「任务键 → 节名」映射；节里 `Scenario` 为空的行是
  **分组标题行**（如 `Description=-- 某阵营战役 --`），不是可点击任务。
- `Battle.ini` 解析不到任务时，客户端回退读 `BattleFS.ini`（文件名可在
  `ClientDefinitions.ini [Settings] BattleFSFileName` 配置）。
- 新客户端战役页是扁平任务列表，不按 `Group`（`btnSide1..6`）分组；旧客户端的分组
  语义不会自动继承。
- 规则类 INI（单位/武器/全局）由游戏本体读取，客户端只读不改；迁移时保持原文件与编码
  （常见为 ANSI/UTF-8 带 BOM），不要整表重写，以免丢注释和顺序。

---

## 8. 行为变化与兼容点

| 变化 | 影响 | 应对 |
|---|---|---|
| 启动检测页自动跳转主菜单 | 正常启动不再停留检测页；缺文件时才停 | 排查缺文件看检测页与日志 |
| 内容服务器端口每次启动动态分配 | 不要写死端口/绝对 URL | 资源用相对游戏根路径 |
| 内容服务器不解析 URL 查询串 | `xxx.png?v=1` 会被当成文件名 → 404 | 破缓存改文件名或目录，不要用 `?v=` |
| 客户端不再读 `GameOptions.ini` 的选项列表 | 旧配置改了没反应 | 按 §4 迁移到 `$CC` |
| 用户设置由客户端统管 | 不要手工改客户端会整表写回的设置 INI | 用户级设置走界面或 `Client/` 约定位置 |

---

## 9. 迁移检查清单

- [ ] `ClientDefinitions.ini` 已补 `ClientGameType`
- [ ] `RequiredFiles` 与实际安装文件一致，且未包含可选过场文件
- [ ] 已补 `GameLobbyBase.ini`，并把选项从 `GameOptions.ini` 迁到 `$CC` 声明
- [ ] `MultiplayerGameLobby.ini` 的 `BasedOn` 指向 `GameLobbyBase.ini`
- [ ] 已补 `LANGameLobby.ini`，局域网房间可创建
- [ ] 遭遇战差异项（隐藏/新增/下拉命名）已按 §4.4 处理
- [ ] 联机、局域网、遭遇战三个界面的选项数量与顺序与旧版一致
- [ ] 主菜单需要的新入口 `Visible=True`，不需要的保持隐藏
- [ ] 附加功能窗按钮显隐已确认（`ExtrasWindow.ini` 或 `GenericWindow.ini`）
- [ ] 主菜单视频按需配置（内置 / 游戏内相对路径）
- [ ] `Resources/Translations/<locale>/Translation.ini` 已建，`[General]` 与 `[Values]` 正常
- [ ] 翻译以官方语言包为底稿，术语/阵营名与官方一致，`zh-Hans` 与 `en` 键集合对齐
- [ ] 翻译值中没有英文分号
- [ ] 战役 `Battle.ini` 的分组标题行仍为 `Scenario` 空
- [ ] 资源路径不含查询串、不写死端口
- [ ] 启动日志无缺失文件告警，联机可正常连接

---

## 10. 常见问题

| 现象 | 排查顺序 |
|---|---|
| 启动报 `ClientGameType` 未迁移 | `[Settings] ClientGameType` 是否拼写正确、是否在正确文件 |
| 启动被「缺少运行文件」拦截 | `RequiredFiles` 是否多列了不存在/可选文件 |
| 大厅选项不是自己的 | 是否仍在改 `GameOptions.ini`；`$CC` 是否写在 `[GameOptionsPanel]` |
| 选项顺序不对/联机不同步 | `$CC-GO*` / `$CC-GODD*` 的声明顺序被调整过 |
| 遭遇战多了联机专属项 | `SkirmishLobby.ini` 未隐藏对应控件 |
| 主菜单看不到新入口 | `MainMenu.ini` 中该节 `Visible=False` |
| 附加功能窗按钮太多 | `GenericWindow.ini` / `ExtrasWindow.ini` 的 `btnEx*` 显隐 |
| 主菜单视频没换 | `[MainMenu] Video` 路径是否相对游戏根、文件是否存在 |
| 翻译不生效 | 目录名是否等于 locale、文件是否叫 `Translation.ini`、键是否 `INI:` 前缀 |
| 文本显示被截断 | 翻译值里是否含 `;` |
| 资源 404 | URL 是否带查询串、路径是否相对游戏根 |
