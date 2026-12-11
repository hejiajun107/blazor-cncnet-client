# 插件中心（Plugin Center）设计规格

> 状态：草案（待评审）
> 适用范围：Blazor Hybrid 客户端（`BlazorCncnetClient`）
> 关联代码：`Infrastructure/Plugins/PluginCatalog.cs`、`Components/Pages/MainMenu.razor`、`Infrastructure/UiDefinitionService.cs`、`CnCNetClient.Core/ProgramConstants.cs`
> 关联文档：`docs/plugin-plan.md`、`docs/plugin-dev.md`、`docs/mod-customization.md`

---

## 1. 背景与目标

现有插件机制已经支持“把编译好的插件目录放到 `Plugins/<id>/`，并在 `Resources/ClientDefinitions.ini [Plugins]` 中登记启用”。但对普通用户来说：

- 不知道有哪些插件、去哪找；
- 需要自己找仓库、拉代码、装 SDK、编译、摆放到正确目录；
- 插件作者也缺少一个统一的“上架/展示”入口。

本功能新增一个「插件中心」页面，作为**主菜单常规入口**：

1. 从随仓库发放的 `plugin-catalog.json` 读取插件 Catalog；
2. 展示插件名称、中英文简介、GitHub 地址；
3. 详情页直接渲染插件仓库的 README；
4. 支持一键下载仓库源码到本地、检测编译环境、本地编译，并把产物安装到客户端插件目录；
5. 入口复用现有主菜单显隐机制（`ClientDefinitions.ini [UI] HiddenMenus` / `Resources\MainMenu.ini`），不新增开关；
6. 完成后补齐使用说明（如何隐藏/显示、目录如何维护、编译环境要求、安全提示）。

### 非目标（本期不做）

- 不做插件商店式的账号/评分/评论体系；
- 不做插件自动更新（可作为后续增强）；
- 不改变现有插件加载协议（`plugin.ini`、`[Plugins]`、`PluginApi.CurrentVersion`）；
- 不做运行时热加载（插件仍在客户端启动时加载，安装后需重启）。

---

## 2. 可行性结论

总体判断：**可行**，属于“中等复杂度 + 中高风险”。拆分如下：

| 能力 | 可行性 | 说明 |
|---|---|---|
| Catalog 展示（名称/简介/GitHub 地址，中英双语） | 高 | 纯数据驱动，无外部依赖 |
| README 详情渲染 | 中 | Blazor/ASP.NET Core **本身不带 Markdown 渲染器**（全仓搜索也无相关库）；已确定引入 **Markdig**（MIT），禁用原始 HTML 并限制 URL 协议 |
| 下载 GitHub 仓库源码 | 高 | 用 `https://codeload.github.com/{owner}/{repo}/zip/refs/heads/{branch}`，不依赖 API 限额；BCL 自带 `System.IO.Compression` |
| 检测编译环境 | 中 | 客户端只带运行时、不带 SDK；需执行 `dotnet --list-sdks` 解析版本，缺失时引导安装 |
| 本地编译 | 中 | `dotnet publish` 子进程 + 超时 + 日志流；构建本身会执行第三方 MSBuild 目标，属于任意代码执行 |
| 安装到插件目录 | 高 | 复制到 `Plugins/<id>/`，校验 `plugin.ini` 与 `ApiVersion`；再写 `[Plugins]` 条目 |
| 主菜单入口与显隐 | 高 | 复用现有 `HiddenMenus` / `MainMenu.ini` 机制，无需新增配置 |

### 主要风险

1. **安全**：下载第三方源码并在本机编译 = 任意代码执行（MSBuild 自定义 Target 即可执行命令）。必须“明确二次确认 + 目录人工审核 + 来源展示”。
2. **环境**：用户机器可能没装 .NET SDK、没网络、被代理/杀软拦截；构建失败原因需要可见。
3. **仓库结构不统一**：插件仓库未必能直接 `dotnet publish` 出 `plugin.ini` 结构，需要目录里声明构建入口与产物路径，并在失败时给出明确提示。
4. **ABI 版本**：插件 `ApiVersion` 与 `PluginApi.CurrentVersion` 不一致时，现有加载器会禁用；安装前应提前校验并提示。

---

## 3. 用户流程

### 3.1 入口与显隐

插件中心作为**主菜单常规入口**，默认显示，不新增开关：

1. 默认：主菜单显示「插件中心」；
2. 隐藏：在 `Resources\ClientDefinitions.ini` 的 `[UI] HiddenMenus` 加入 `plugincenter`，或在 `Resources\MainMenu.ini` 的 `[btnplugincenter]` 设置 `Visible=0`；
3. `[PluginCenter]` 下的配置只影响行为（如 `ListPath`、`AllowBuild`），不影响入口。

### 3.2 浏览与查看

1. 进入 `/plugin-center`，左侧为插件列表（名称、简介、标签、状态），右侧为详情；
2. 详情显示：中英文名称/简介、作者、GitHub 链接、README 渲染；
3. 右上角可切换「中文 / English」（默认跟随当前 UI 语言）。

### 3.3 安装

1. 点击「下载并安装」→ 弹出确认框，明确展示：仓库地址、作者、将执行“下载 + 本机编译 + 写入插件目录”；
2. 检测 `dotnet` SDK：
   - 未安装/版本不足 → 中止并给出下载链接与所需版本；
3. 下载源码 zip → 安全解压到缓存目录；
4. `dotnet publish` 构建（日志实时显示，可取消）；
5. 校验产物：必须包含 `plugin.ini`，且 `[Plugin] Id` 与目录条目一致；`ApiVersion` 与当前客户端匹配；
6. 备份旧版本（若存在）→ 复制到 `Plugins/<id>/`；
7. 写入/更新 `Resources/ClientDefinitions.ini` 的 `[Plugins]` 条目；
8. 提示「需要重启客户端生效」。

### 3.4 更新 / 卸载

- 更新：重新下载并构建，覆盖前先备份到 `Client\plugin-center\backup\<id>-<timestamp>`；
- 卸载：二次确认后，从 `[Plugins]` 移除条目并**彻底删除** `Plugins/<id>/`（不保留备份；提示不可恢复）。

---

## 4. 配置设计

### 4.1 ClientDefinitions.ini

新增独立节，避免污染 `[UI]`：

```ini
[PluginCenter]
; 入口显隐由 [UI] HiddenMenus 与 Resources\MainMenu.ini 控制
; Catalog 文件路径：相对 InstallPath 或绝对路径；留空走默认解析顺序
ListPath=
; 是否允许在客户端内编译（false 时只提供下载源码/打开仓库）
AllowBuild=true
; 构建超时（秒）
BuildTimeoutSeconds=600
```

读取实现：复用 `UiDefinitionService` 的“懒读 + 缓存”模式，新增 `PluginCenterDefinitionService`，在 `[PluginCenter]` 节读取上述键。

### 4.2 Catalog 文件解析顺序（仅本地）

插件中心**只读本地文件**，不做联网拉取：

1. `[PluginCenter] ListPath`（若配置，相对 InstallPath 或绝对路径）；
2. `InstallPath\ClientApp\PluginCenter\plugin-catalog.json`；
3. `Resources\PluginCenter\plugin-catalog.json`（随客户端打包）。

> 仓库内的源文件放在 `plugin-center/plugin-catalog.json`，随仓库/发布包一起发放；发布脚本复制到 `Resources\PluginCenter\` 和/或 `ClientApp\PluginCenter\`。

### 4.3 Catalog Schema（plugin-catalog.json）

```json
{
  "schemaVersion": 1,
  "updatedAt": "2026-12-10",
  "plugins": [
    {
      "id": "cw-ui",
      "name": { "zh": "战场指挥 UI", "en": "Command UI" },
      "summary": {
        "zh": "为客户端提供战场指挥风格的界面与主题。",
        "en": "Command-style UI and themes for the client."
      },
      "repo": "https://github.com/owner/repo",
      "branch": "main",
      "author": "owner",
      "tags": ["ui", "theme"],
      "license": "MIT",
      "minClientVersion": "1.0.0",
      "minApiVersion": 1,
      "readme": { "zh": "README.zh-CN.md", "en": "README.md" },
      "release": {
        "url": "https://github.com/owner/repo/releases/download/v1.2.0/plugin-win-x64.zip"
      },
      "build": {
        "project": "src/MyPlugin/MyPlugin.csproj",
        "configuration": "Release",
        "targetFramework": "net10.0",
        "output": "bin/Release/net10.0",
        "pluginId": "my-plugin"
      }
    }
  ]
}
```

字段约定：

- `id`：稳定唯一键，用于状态、目录、`[Plugins]` 条目；
- `repo`：必须是 `https://github.com/...`；
- `branch`：默认 `main`；
- `readme`：仓库内相对路径，可分语言；缺省时尝试 `README.md`；
- `release`：可省略；存在时优先走“预编译包安装”，不要求用户装 SDK。
  - 只支持显式 `url`（GitHub Release 资产的**完整直链**，建议带 tag），运行时**不调用 GitHub Releases API**，避免限流与匹配歧义；
  - 下载后要求 zip 内包含 `plugin.ini`（根目录或一层子目录）；不满足则回退源码构建；
  - 不做 hash 校验：第三方仓库可能随时更新，避免 Catalog 频繁过期。
- `build`：可省略；省略时只展示与下载源码，不提供“构建安装”；
- `build.pluginId`：允许仓库目录名与插件 `[Plugin] Id` 不同；
- `asset`：设为 `true` 表示仓库根目录就是插件产物（纯资源插件：`plugin.ini` + CSS/JS/主题声明），安装时直接下载仓库并登记，不需要 .NET SDK；不能与 `release` / `build` 同时出现。

本地状态文件（不随仓库分发）：

`InstallPath\Client\plugin-center\state.json`

```json
{
  "schemaVersion": 1,
  "plugins": {
    "cw-ui": {
      "installedPath": "Plugins/cw-ui",
      "sourceUrl": "https://github.com/owner/repo/releases/download/v1.2.0/plugin-win-x64.zip",
      "builtAt": "2026-12-10T12:00:00Z",
      "enabled": true
    }
  }
}
```

> `ProgramConstants.ClientUserFilesPath` 已指向 `InstallPath\Client`，直接在其下建 `plugin-center` 子目录即可。

---

## 5. 技术设计

### 5.1 新增服务

| 服务 | 职责 |
|---|---|
| `PluginCenterDefinitionService` | 读取 `[PluginCenter]` 配置（懒加载 + 缓存） |
| `PluginCenterCatalogService` | 解析/校验 plugin-catalog.json，合并本地状态 |
| `GitHubSourceService` | 下载仓库 zip / Release 资产、获取 README 原文、校验主机与路径、解压 |
| `DotNetBuildService` | 检测 `dotnet --list-sdks`、执行 `dotnet publish`、流式日志、超时/取消 |
| `PluginInstallService` | 校验产物、备份、复制到 `Plugins/<id>`、写 `[Plugins]` 条目 |
| `PluginCenterStateStore` | 读写 `state.json`、日志、缓存目录 |
| `MarkdownRenderer` | README 渲染（Markdig，禁用原始 HTML） |

DI 注册位置：`Infrastructure/Composition/ServiceCollectionExtensions.cs`，全部 Singleton。

### 5.2 下载与解压

- URL：`https://codeload.github.com/{owner}/{repo}/zip/refs/heads/{branch}`；
- Release 资产：仅使用 Catalog 里配置的 `release.url` 完整直链，不调用 GitHub Releases API；
- 允许主机：`github.com`、`codeload.github.com`、`raw.githubusercontent.com`（README）；
- 解压到：`InstallPath\Client\plugin-center\cache\{id}\`；
- 安全校验：
  - 拒绝绝对路径、`..`、符号链接；
  - 限制解压后总大小（建议 200 MB）与文件数（建议 20,000）；
  - 使用临时目录，成功后原子替换。

### 5.3 安装策略与编译

**安装策略：预编译优先，源码构建兜底。**

1. 若 Catalog 配置了 `release.url`：
   - 下载该直链 → 解压 → 查找 `plugin.ini` → 进入 5.4 安装流程；
   - **不需要** .NET SDK。
2. 若 `asset=true`：下载仓库 zip → 校验根目录 `plugin.ini`（仅允许纯资源插件）→ 进入 5.4 安装流程；
   - **不需要** .NET SDK。
3. 若没有 `release`，或下载/结构不合法（缺 `plugin.ini`），且 `build` 存在：
   - 走下面的源码构建流程（需要 SDK）。
4. 两者都不可用：展示“该插件暂不支持一键安装”，提供“打开仓库/下载源码”按钮。

源码构建流程：

1. 检测：执行 `dotnet --list-sdks`，解析 `主版本.次版本.补丁 [路径]`；
2. 要求：存在 ≥ `build.targetFramework` 对应主版本的 SDK（如 `net10.0` → 10.x）；
3. 构建：`dotnet publish "<project>" -c Release -f <tfm> -o "<temp-out>" --nologo`；
4. 环境：`DOTNET_CLI_TELEMETRY_OPTOUT=1`、`DOTNET_NOLOGO=1`；
5. 超时：默认 600 秒，可取消（`CancellationToken` + 杀进程树）；
6. 日志：追加到 `Client\plugin-center\logs\{id}-{timestamp}.log`，UI 实时滚动；
7. 失败：把最后 200 行输出展示给用户，并提供“打开日志/打开仓库”按钮。

### 5.4 安装

1. 在产物目录查找 `plugin.ini`；
2. 解析 `[Plugin] Id` / `ApiVersion`：
   - `Id` 与 `pluginId` 不一致 → 拒绝；
   - `ApiVersion != PluginApi.CurrentVersion` → 拒绝并提示升级插件或客户端；
3. 备份旧目录到 `Client\plugin-center\backup\{id}-{timestamp}`；
4. 复制到 `Plugins\{id}\`；
5. 更新 `Resources/ClientDefinitions.ini [Plugins]`（保留其它内容，仅增改该键）；
6. 更新 `state.json`，提示重启。

### 5.5 README 渲染

Blazor/ASP.NET Core 没有内置 Markdown 组件，**已确定采用 Markdig**：

- NuGet 引入 `Markdig`（MIT）；
- 管线禁用原始 HTML：

  ```csharp
  var pipeline = new MarkdownPipelineBuilder()
      .DisableHtml()
      .Build();
  var html = Markdown.ToHtml(markdown, pipeline);
  ```

- 链接/图片仅允许 `http/https`（拒绝 `javascript:`、`data:`）；
- 如需纵深防御，可再加 `HtmlSanitizer`（Ganss.Xss）做白名单清洗；
- 渲染结果按 README 所选语言（`readme.zh` / `readme.en`）缓存，仓库 `branch` 变更时失效。

兜底：任何情况下失败都退化为 `<pre>` 纯文本展示 README 原文。

---

## 6. UI 设计

- 路由：`/plugin-center`；未启用时显示“插件中心未启用”的空页并返回按钮。
- 布局：左侧列表 + 右侧详情（复用 `gl-panel` / `gl-ph` 等既有样式与主题变量）。
- 列表项：名称、单行简介（按当前语言）、标签、状态徽标（未安装 / 已下载 / 已构建 / 已启用 / 有更新）。
- 详情：双语标题与简介、作者、GitHub 链接、README 渲染区、构建日志抽屉。
- 操作：打开仓库、下载源码、构建并安装、更新、卸载；`AllowBuild=false` 时隐藏构建按钮。
- 语言：跟随 `ITranslationService` 当前语言，支持页内切换中/英，仅影响目录文案与 README 选择。
- 主菜单：新增 `plugincenter` 条目（`MenuItems` 中 `extras` 与 `settings` 之间），默认显示；显隐复用 `HiddenMenus` 与 `MainMenu.ini` 的 `[btnplugincenter] Visible`。

---

## 7. 安全设计

1. **入口显隐**：作为常规主菜单项默认显示，可通过 `HiddenMenus`/`MainMenu.ini` 隐藏；危险操作仍需二次确认；
2. **人工审核 Catalog**：`plugin-catalog.json` 通过仓库 PR 维护，只收录审核过的仓库；
3. **二次确认**：安装前弹窗展示仓库 URL、作者、风险说明（下载并编译执行第三方代码）；
4. **不自动执行**：页面加载不触发下载/构建；所有动作需显式点击；
5. **网络限制**：仅 HTTPS + 主机白名单；禁止重定向到非白名单主机；
6. **路径安全**：zip 解压防目录穿越/符号链接，限制大小与数量；
7. **版本校验**：安装前比对 `ApiVersion` 与 `PluginApi.CurrentVersion`；
8. **不强制完整性校验**：第三方仓库可能随时更新，Catalog 不要求 `commit`/`sha256`；安装前展示来源并二次确认；
9. **日志脱敏**：不记录用户路径以外的敏感信息。

> 明确声明：构建步骤会执行仓库中的 MSBuild 目标，等同于执行第三方代码，无法完全沙箱化；UI 与文档必须写清楚。

---

## 8. 错误处理与日志

| 场景 | 处理 |
|---|---|
| Catalog 文件缺失/解析失败 | 页面提示 + 展示期望路径；不崩溃 |
| 无网络/代理失败 | 提示检查网络或配置代理；保留本地缓存 |
| 未安装 SDK | 弹窗说明所需版本 + 官方下载链接 |
| 构建失败 | 展示末尾日志 + 日志文件路径 |
| 产物缺少 `plugin.ini` | 提示仓库结构不符合插件规范，给出 `plugin-dev.md` 链接 |
| `ApiVersion` 不匹配 | 提示客户端/插件版本不兼容 |
| 安装时文件占用 | 提示关闭客户端/游戏后重试，或先备份再重试 |

日志：`Client\plugin-center\logs\`；状态：`Client\plugin-center\state.json`；缓存：`Client\plugin-center\cache\`；备份：`Client\plugin-center\backup\`。

---

## 9. 测试计划

单元测试（`CnCNetClient.Tests`）：

- Catalog 解析：缺字段、双语缺省、非法 URL、重复 id；
- 路径解析顺序：ListPath → ClientApp → Resources；
- zip 安全：`..`、绝对路径、超限大小/数量；
- SDK 版本解析与匹配；
- `plugin.ini` 校验与 `ApiVersion` 比对；
- INI 写入：仅增改 `[Plugins]` 条目，保留其它节与注释（若 IniFile 不支持保注释，则先读后写并保留原文本）；
- 卸载：确认后删除 `Plugins/<id>` 并移除 `[Plugins]` 条目；
- Markdown 清洗：`<script>`、`javascript:` 链接、`onerror` 属性被移除。

集成测试：本地假 HTTP 服务提供 zip/README，验证下载→解压→构建（可用最小样例工程）→安装。

手工验收：

1. 默认主菜单显示入口；
2. `HiddenMenus=plugincenter` 或 `[btnplugincenter] Visible=0` 时隐藏；
3. 断网、无 SDK、构建失败、ApiVersion 不匹配均有明确提示；
4. 安装成功后重启，插件被 `PluginCatalog` 正常加载；
5. 主题（含新主题）下页面样式正常。

---

## 10. 分阶段实施

- **P1（只读展示）**：`[PluginCenter]` 配置、plugin-catalog.json 解析、主菜单入口、列表/详情、README 渲染（兜底纯文本）。
- **P2（下载与安装）**：Release 预编译包优先、源码构建兜底、安全解压、SDK 检测、`dotnet publish`、产物校验、安装与 `[Plugins]` 写入、重启提示。
- **P3（增强）**：代理设置、卸载增强、安装历史记录。
- **P4（文档与验收）**：补齐文档、验收清单、示例插件仓库说明。

---

## 11. 文档更新要求（完成后必须执行）

实现落地后，必须同步完善以下内容，避免“功能有了但没人知道怎么开”：

1. 新增 `docs/plugin-center.md`：
   - 入口默认显示；如何通过 `[UI] HiddenMenus` 或 `MainMenu.ini` 隐藏；
   - plugin-catalog.json 的字段说明与提交方式（PR 到仓库）；
   - 客户端目录结构（plugin-catalog.json、缓存、日志、备份、`Plugins`）；
   - 编译环境要求（.NET SDK 版本、网络、杀软/长路径注意事项）；
   - 安装/更新/卸载步骤与“需重启生效”；
   - 安全警告（会下载并编译执行第三方代码）。
2. 更新 `docs/mod-customization.md`：补充 `[PluginCenter]` 配置项与入口显隐说明。
3. 更新 `docs/plugin-dev.md`：增加“如何让插件出现在插件中心”的仓库结构要求（`plugin.ini`、`build.project`、README 路径）。
4. 更新 `README.md` / `docs/client-intro.md`：功能入口一句话说明 + 链接到 `plugin-center.md`。
5. 在 `docs/` 的验收清单中增加插件中心相关项。

> 文档里必须明确：**插件中心默认显示在主菜单**，可通过 `HiddenMenus`/`MainMenu.ini` 隐藏；安装后**需要重启客户端**才能加载新插件。

---

## 12. 已确认的关键决策

1. Catalog **只读本地** `plugin-catalog.json`，随仓库/发布包发放；命名用 Catalog，避免和用户启用列表混淆；
2. Release 只在 Catalog 中写**完整直链** `release.url`，不调用 GitHub API、不做资产名匹配；
3. **不强制** `commit`/`sha256` 校验（第三方仓库可能随时更新）；
4. 卸载 = 二次确认后**彻底删除** `Plugins/<id>/` 并移除 `[Plugins]` 条目；
5. README 使用 **Markdig**（禁用原始 HTML + URL 协议白名单）；
6. Catalog 通过仓库 PR + JSON Schema 校验 + 人工审核维护；`plugin.ini` 作为安装硬门槛；
7. 插件中心作为主菜单常规入口**默认显示**，显隐复用 `HiddenMenus` / `MainMenu.ini`，不新增开关。
