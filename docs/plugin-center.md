# 插件中心

插件中心默认显示在主菜单。选择条目后可查看插件作者、仓库、简介和 README。目录语言默认跟随客户端，也可在页面内切换中文或英文。

## 安装、更新与卸载

1. 在详情中核对作者和 GitHub 来源，再点「下载并安装」。只想查看源码时，点「下载源码」可把仓库解压到本地缓存。
2. 若目录注明了预编译包，客户端优先安装该包。预编译包不需要 .NET SDK。预编译包下载失败或缺少有效插件描述时，允许构建的条目可以回退到源码。
3. 源码构建需要 PATH 中有对应版本的 .NET SDK，例如 `net10.0` 需要 .NET 10 SDK 或更新版本。自包含客户端提供运行时。源码构建还需要能访问 GitHub 以及插件声明的 NuGet 源。路径过长或文件被占用时，可将客户端安装在较短的目录并关闭其他正在使用插件的客户端。
4. 构建可取消。详情显示最近 200 行日志，可打开完整日志文件。安装或更新会登记插件，**重启客户端**后载入。
5. 「更新」重新获取条目当前配置的来源并保留旧目录备份。「卸载」经确认后移除启用条目及安装目录，重启客户端后生效。Windows 正在使用的插件文件会在重启时清理。

**请只安装你信任的插件。** 源码构建会以当前用户身份执行仓库中的 MSBuild 目标，插件本体会在客户端启动时运行。请在确认前核对仓库、作者和来源。README 禁用原始 HTML，图片以链接展示。

## 隐藏入口与配置

可以在 `Resources/ClientDefinitions.ini` 的 `[UI]` 节中把 `plugincenter` 加入现有的逗号分隔 `HiddenMenus` 列表。也可以在 `Resources/MainMenu.ini` 的 `[btnplugincenter]` 节中写入 `Visible=0`。重新启动客户端读取配置。

```ini
[PluginCenter]
ListPath=
AllowBuild=true
BuildTimeoutSeconds=600
ProxyUrl=
```

`ListPath` 可为绝对路径或相对于安装根的路径。插件中心按顺序读取第一份存在的本地目录文件：

1. 配置的 `ListPath`。
2. `ClientApp/PluginCenter/plugin-catalog.json`。
3. `Resources/PluginCenter/plugin-catalog.json`。

`AllowBuild=false` 禁用源码构建。预编译 Release 和源码下载仍可使用。`ProxyUrl` 可指定 HTTP(S) 代理供插件中心下载使用。NuGet 使用其自身的代理配置。

| 路径（相对于安装根） | 用途 |
| --- | --- |
| `ClientApp/PluginCenter/plugin-catalog.json` | 随包发布的目录 |
| `Client/plugin-center/cache/` | 按插件 ID 保存下载的源码 |
| `Client/plugin-center/logs/` | 安装与构建日志 |
| `Client/plugin-center/backup/` | 更新前的旧插件目录 |
| `Client/plugin-center/state.json` | 当前已安装版本的来源、时间及启用状态 |
| `Plugins/<id>/` | 安装后的插件文件 |

## 维护目录

通过 PR 修改 [plugin-catalog.json](../plugin-center/plugin-catalog.json)，按 [JSON Schema](../plugin-center/plugin-catalog.schema.json) 验证并人工审核插件来源。检查 ID 唯一，Release 资产与插件仓库一致，并确认下载及构建产物能在当前客户端加载。

| 字段 | 含义 |
| --- | --- |
| `id` | 稳定的唯一键，用于目录名与启用记录 |
| `name`、`summary` | 双语字段包含 `zh` 和 `en`，缺少当前语言时回退 |
| `repo`、`branch` | GitHub 仓库及分支，默认使用 `main` |
| `author`、`tags`、`license` | 作者、标签和许可证 |
| `minClientVersion`、`minApiVersion` | 客户端程序集版本与插件 API 的最低要求 |
| `readme.zh`、`readme.en` | README 的仓库相对路径，默认使用 `README.md` |
| `release.url` | 同仓库的 GitHub Release ZIP 资产直链，建议固定标签 |
| `build.project`、`build.targetFramework` | 源码构建入口与目标框架 |
| `build.configuration`、`build.output` | 默认使用 `Release`，可注明相对仓库或项目目录的备用产物路径 |
| `build.pluginId` | 描述文件使用不同 ID 时填写 |

ZIP 的根目录或其直接子目录应含唯一的 `plugin.ini`。其中 `Id` 必须匹配目录条目或 `build.pluginId`，`ApiVersion` 必须等于宿主当前版本。详细结构见[插件开发指南](plugin-dev.md)。
