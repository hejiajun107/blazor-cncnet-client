# 原版 INI 布局兼容插件 · 可行性与方案

> 目标：新增一个样例插件，读取**原版 CnCNet（XNA 客户端）风格的 INI**，
> 用其中的 `Location` / `Size` / 字体 / 颜色 / 贴图等设置来影响移植版界面的
> 元素位置、尺寸与样式，让已有 MOD 主题包尽量"不改文件即可复用"。
>
> 关联文档：[mod-customization.md](./mod-customization.md)（F1-F4）、
> [plugin-dev.md](./plugin-dev.md)（插件 API / §2.6 tokens / §2.7 脚本）、
> [options-ini-plan.md](./options-ini-plan.md)（§3 纯几何豁免的既有决策）。
> 原始素材实证来源：`bak/Resources/*.ini`、`bak/Resources/ThemeDefault/`。

---

## 1. 结论

**可行，但必须分级**。原版布局是"固定 1280×800 画布 + 绝对像素坐标"的 WinForms/XNA 模型，
移植版是"1280×720 起、可拉伸到 4K"的响应式 grid/flex 模型。二者不是一一映射，
因此不存在"全量照搬即 100% 还原"的方案。

可行域拆成三档，建议样例同时演示前两档，并按 ini 键做**逐键分级**：

| 档位 | 做法 | 保真度 | 风险 | 建议 |
|---|---|---|---|---|
| **T1 值映射**（兜底档） | 只取可表达的属性：颜色、字体、可见/可用、按钮贴图与描边、控件宽高与间距 → 写进 CSS 变量 / 规则 | 中（视觉风格接近，排版仍是宿主的） | 低 | ✅ 其它页面默认 |
| **T2 虚拟画布**（主档） | 读 `[MainMenu] Size`，把容器内的元素改为 `position:fixed` 绝对定位，整体按 `scale` 适配窗口 | 高（主菜单按钮排布接近原版） | 中（小窗口/缩放、SPA 重渲染需处理） | ✅ 仅 `MainMenu.ini` 启用 |
| **T3 整页仿原版** | 插件 `ReplaceSlot("page.mainmenu")`，完全按 ini 自绘 | 最高 | 高（等于重写页面，失去宿主响应式与后续维护） | ❌ 不在样例范围 |

### 1.1 推荐组合：按 ini 文件分级（T2 主 + T1 兜底）

"全站 T2"不成立，只适用于**主菜单**这一份"固定画布 + 全绝对坐标"的 ini：

| ini 文件 | 采用档位 | 原因 |
|---|---|---|
| `MainMenu.ini` | **T2** | 唯一"整页固定 `Size=1280,800` + 每控件 `Location`"的文件，收益最大 |
| `GlobalThemeSettings.ini` / `DTACnCNetClient.ini` | T1 | 只有颜色/字体/间距常量，无可定位控件 |
| `GenericWindow.ini` / `OptionsWindow.ini` / `GameLobbyBase.ini` | T1 | 排版靠 `$CCxx` + `BasedOn` + `ParserConstants` 的相对排布，宿主结构与原版差异大，硬套绝对坐标只会更糟 |

`Mode` 因此按文件配置（`MainMenu.ini=pixel`，其余 `layout`）；pixel 模式失败
（映射到的按钮 < 3 个、`[MainMenu] Size` 缺失）时**自动回退 T1**，不出现半套布局。

> 注意 T2 的还原上限：它只管**按钮坐标/尺寸**。宿主的视频列、顶栏、页头页脚、
> 背景（原版是 `mainmenubg.png`）不在其范围内——要 1:1 整页像素级还原仍需 T3。

> 与 `options-ini-plan.md` §3 不冲突：那里的结论是**宿主内置控件不读绝对坐标**
> （避免"能改=改了就坏"），本插件是**外部可选扩展**，由用户显式启用、可整包丢弃，
> 因此把 `Location/Size` 交给插件承接是合理的职责划分。

---

## 2. 原版 INI 格式事实（实测）

### 2.1 文件组织

| 文件（游戏根 `Resources/`） | 作用 |
|---|---|
| `GlobalThemeSettings.ini` | `[General]` 全局颜色/字体/音乐、`[ParserConstants]` 自动布局间距常量 |
| `ThemeDefault/DTACnCNetClient.ini` | 主题差异层，`[INISystem] BasedOn=..\GlobalThemeSettings.ini` |
| `MainMenu.ini` | 主菜单 `[MainMenu] Size=1280,800` + 每个控件一节（`[btnNewCampaign]` …） |
| `GenericWindow.ini` | 通用窗口/边框/控件皮肤（`DrawMode`、`BackgroundTexture`、9 宫格边框） |
| `OptionsWindow.ini` | `BasedOn=GenericWindow.ini`，设置页控件（`[chkMEDDraw] Location=285,180 …`） |
| `GameLobbyBase.ini` | 房间页：`PlayerOptionLocationX/Y`、`SideWidth`、`ColorWidth`…（表格几何常量） |

### 2.2 键语义

**控件节通用键**

| 键 | 取值示例 | 语义 |
|---|---|---|
| `Location` | `885,299` | 画布内左上角绝对像素 |
| `Size` | `142,23` / `0,9` | 宽高；`0` 常与 `FillWidth/FillHeight` 配合表示"拉伸填满" |
| `Visible` / `Enabled` | `false` | 隐藏 / 置灰 |
| `Text` | `Campaign` | 文案 |
| `FontIndex` | `1` | 字体表索引（`[General] CommonFont= 字体,样式,磅值`） |
| `IdleTexture` / `HoverTexture` | `MainMenu/button.png` | 常态/悬停贴图（可缺） |
| `BackgroundTexture` + `DrawMode` | `genbg.png` + `Tiled`/`Stretched` | 背景贴图与铺法 |
| `DrawBorders` | `true` | 是否画 9 宫格边框（配套 `panelBorderTop/Left/…` 节） |
| `AnchorPoint` / `TextAnchor` | `957,687` / `2` | 锚点坐标与文本对齐（0 左 / 1 中 / 2 右） |
| `FillWidth` / `FillHeight` | `0` | 拉伸填充 |
| `DistanceFromRightBorder` / `DistanceFromBottomBorder` | `-8` | 相对右/下边界偏移 |

**结构类语法**

| 语法 | 示例 | 含义 |
|---|---|---|
| `[INISystem] BasedOn` | `BasedOn=GenericWindow.ini` | 文件级继承（先读基文件，再被本文件覆盖） |
| `$BaseSection=` | `[ddPlayerStart0] $BaseSection=ddPlayerStartBase` | 节级继承 |
| `$CCxx=Name:Type` | `$CC00=btnLaunchGame:GameLaunchButton` | 控件清单：id → 类型（顺序即绘制顺序） |
| `[XxxExtraControls] 0=name:Type` | `0=chkMEDDraw:FileSettingCheckBox` | 追加控件声明 |

**全局外观**

| 类别 | 键 | 换算 |
|---|---|---|
| 颜色 | `UILabelColor=255,255,0`、`AltUIBackgroundColor=20,20,20,255` | `rgb()` / `rgba()` |
| 字体 | `CommonFont=Microsoft Sans Serif,Regular,8.25` | `font-family` + `font-weight` + `8.25pt ≈ 11px` |
| 音乐 | `MainMenuTheme=MainMenuTheme` | 宿主已支持（`DTACnCNetClient.ini [General]`） |
| 间距常量 | `[ParserConstants] BUTTON_SPACING=12` 等 | 映射到布局令牌（见 §4.4） |

### 2.3 已存在的宿主兼容层（可复用，不重复造）

- `CnCNetClient.Core/MainMenuConfiguration.cs`：`menuKey → [btnNewCampaign]/[btnCnCNet]/…` 映射表，
  已供 `UiDefinitionService.IsMainMenuEntryVisible/Enabled` 使用。
  → 插件可直接沿用这张映射表，无需另起一套。
- `CnCNetClient.Core/WindowIniAttributes.cs`：只覆盖 `Visible` / `Enabled`（缺省 true）。
  → `Location` / `Size` / 样式属性是**明确的缺口**，正是本插件要补的部分。
- `MainMenu.razor` 实际菜单项 key：`campaign / multiplayer / skirmish / lan / load / lore /
  stats / settings / mapeditor / credits / extras / exit`；`plugin:*` 为插件项。

---

## 3. 技术可行性核查

| 关注点 | 结论 | 依据 |
|---|---|---|
| 插件能否读到 `Resources/*.ini` | ✅ | `IPluginContext.GameRoot`；脚本路径可推导插件目录，再拼 `Resources/xxx.ini` |
| 纯资源插件（不编译）能否实现 | ✅ | `EntryType` 留空即纯资源插件，`Style`/`Script` 注入；免 `ApiVersion` 校验 |
| 脚本能否 `fetch` `.ini` | ✅ | 内容伺服对 `.ini` 返回 `application/octet-stream`，但 `fetch().text()` 不受 MIME 限制 |
| 跨源限制 | ✅ | 响应带 `Access-Control-Allow-Origin: *`；页面 `app://localhost` 可跨源 fetch |
| 插件目录定位 | ✅ | `new URL('.', document.currentScript.src)`（`Cnc3Home` 已验证该写法） |
| 注入 CSS 是否持久 | ✅ | `document.head.appendChild(<style>)` 与 Blazor 路由重渲染无关，跨页面保持 |
| 覆盖宿主样式的优先级 | ⚠️ | 插件 CSS 后加载但特异性可能不足；几何类必须 `!important`，颜色类走三档选择器（见 §4.4） |
| Blazor 重渲染导致内联样式丢失 | ⚠️ | 不要写 `element.style`，一律生成**规则**写入 `<style>`；元素重建后规则自动重新命中 |
| SPA 页面切换 | ⚠️ | 用 `MutationObserver` + 首次渲染后重放；生成规则是幂等的，重复应用无副作用 |
| 主题切换（`data-theme`） | ⚠️ | 颜色规则需同时覆盖 `:root` / `:root[data-theme="inner"]` / `:root[data-theme="ra"]` |
| 绝对坐标与响应式冲突 | ⚠️ | 只能靠 T2 虚拟画布（`position:fixed` + `scale`）局部还原；默认档不启用 |
| 控件身份定位 | ⚠️ | 现有稳定钩子只有 `data-option` / `data-setting`；主菜单按钮与顶栏按钮缺钩子（见 §5） |
| 9 宫格边框 | ✅ | `border-image-source/slice/width/repeat` 可承接 `DrawBorders` + 四边/四角贴图 |
| 原版字体缺失 | ✅ | `font-family` 回退链；缺字体时视觉降级但不报错 |

---

## 4. 推荐方案（样例：`samples/IniLayoutCompat/`）

### 4.1 形态选择

**纯资源插件**（免编译）：INI 解析与 CSS 生成放在 JS，C# 侧零改动、零 ABI 风险，
部署即"拷目录 + 注册 `[Plugins]`"。这也最贴近"MOD 作者改 ini 就能生效"的原版体验。

> 需要 C# 的理由只有一条：想用宿主的 `IniFile` 解析器（支持反引号注释等）。
> 但那会把样例绑进仓库编译；JS 侧写 ~80 行解析器即可覆盖本场景，
> 且 `BasedOn` / `$BaseSection` 语义更好控制。故选 JS。

### 4.2 文件清单

```
samples/IniLayoutCompat/
├── plugin.ini           ; Id/Name/Style/Script（EntryType 留空）
├── plugin.css           ; 静态兜底样式（无 JS 时也不破坏原界面）
├── ini-layout.js        ; 读取 → 解析 → 映射 → 注入 <style>
├── layout.ini           ; 插件侧配置：源 ini 路径、模式、缩放策略、控件映射覆盖
└── example-theme/       ; 可直接改的示例 INI（原版格式，含注释）
    ├── MainMenu.ini
    └── GlobalThemeSettings.ini
```

`plugin.ini`：

```ini
[Plugin]
Id=ini-layout-compat
Name=示例：原版 INI 布局兼容
Style=plugin.css
Script=ini-layout.js
```

`layout.ini`（插件自有配置，非原版文件）：

```ini
[Source]
; 原版格式的 ini 根目录（游戏根相对路径）；留空 = 直接用 Resources
Root=Plugins/ini-layout-compat/example-theme
; 依次读取（缺文件即跳过，不影响启动）
Files=GlobalThemeSettings.ini,MainMenu.ini,GenericWindow.ini
; 主菜单画布文件名（读取 [MainMenu] Size）
CanvasFile=MainMenu.ini

[Mode]
; layout = T1 值映射（默认）；pixel = T2 虚拟画布
Mode=layout
; pixel 模式下的目标容器（宿主主菜单右列）
PixelTarget=.panel
; 适配策略：fit=等比缩放到完整可见；width=铺满宽度（高度可溢出）
Scale=fit
MinScale=0.6

[Mapping]
; 原版控件节 → 宿主定位；左侧键为原版节名
btnNewCampaign=[data-menu-key="campaign"]
btnCnCNet=[data-menu-key="multiplayer"]
btnSkirmish=[data-menu-key="skirmish"]
btnLan=[data-menu-key="lan"]
btnLoadGame=[data-menu-key="load"]
btnOptions=[data-menu-key="settings"]
btnStatistics=[data-menu-key="stats"]
btnMapEditor=[data-menu-key="mapeditor"]
btnCredits=[data-menu-key="credits"]
btnExtras=[data-menu-key="extras"]
btnExit=[data-menu-key="exit"]
lblVersion=.us-ver
```

### 4.3 处理流程

1. **定位**：`baseUrl = new URL('.', document.currentScript.src).href`；
   `plugin.ini` 的 `Style/Script` 已由宿主以游戏根为根伺服，故 `baseUrl` 即插件目录。
2. **读取**：`fetch(baseUrl + 'layout.ini')` → 得到配置；再按 `[Source] Files` 逐个
   `fetch(游戏根 + 相对路径)`，读不到（404）只 `console.warn`。
3. **解析**：INI 解析器（~80 行）：
   - 行首 `;` 注释、行尾 ` ; 注释`（注意原版 `Size=142,23 ; comment` 写法）；
   - `[节]`、`键=值`；
   - `[INISystem] BasedOn` 递归（相对当前文件目录，防环）；
   - `$BaseSection=` 子节继承；
   - 值保留原样（颜色/坐标在应用阶段才换算）。
4. **归一**：得到 `Map<节名, Map<键, 值>>`；缺节/缺键 = "未设置"，绝不默认覆盖宿主。
5. **生成 CSS**：
   - 全局外观 → CSS 变量（三档选择器，见 §4.4）；
   - 每个控件节 → 一条高特异性规则（`映射选择器` + `!important`）；
   - 一次性写入 `<style data-plugin="ini-layout-compat">`（重复应用时覆盖同一元素）。
6. **时序**：脚本 `defer` 注入晚于 `DOMContentLoaded`，且 Blazor 首帧更晚 →
   用 `requestAnimationFrame` + `MutationObserver(document.body, {childList:true,subtree:true})`
   在目标元素出现后再应用；应用逻辑幂等，`prefers-reduced-motion` 无关（纯静态样式）。
7. **降级**：任一步失败只 `console.warn`（样例可再挂一个右上角调试角标，默认关闭），
   不抛出、不影响宿主启动（符合插件隔离约定）。

### 4.4 属性映射表（T1 默认档）

| 原版键 | 目标 CSS | 说明 |
|---|---|---|
| `[General] UILabelColor` | `--text` / 三档选择器 | RGB → `rgb()` |
| `AltUIColor` | `--cyan` / `--cyan-soft` | 主交互色 |
| `AltUIBackgroundColor` | `--panel` | RGBA → `rgba()` |
| `ButtonHoverColor` | `--gold` | 悬停高亮 |
| `PanelBorderColor` / `WindowBorderColor` / `DropDownBorderColor` | `--line` | 描边 |
| `CommonFont` | `--font-cn` | `字体,样式,磅值` → `font-family` + `font-weight` + `pt*1.333px` |
| `[ParserConstants] BUTTON_SPACING` | `--ini-btn-gap` → 插件 CSS 消费 | 新增布局令牌，映射到 `.mbtn` 间距 |
| `DEFAULT_BUTTON_HEIGHT` | `--ini-btn-h` | 按钮高度 |
| `GAME_OPTION_DD_WIDTH/HEIGHT` | `--ini-dd-w/h` | 下拉尺寸 |
| `Location` + `Size` | `left/top/width/height` | **仅 T2 启用**；T1 忽略并记 debug 日志 |
| `Visible=false` | `display:none!important` | 与宿主已有 `[btn*] Visible` 逻辑不冲突（宿主已过滤菜单项） |
| `Enabled=false` | `opacity/pointer-events` | 置灰不可点 |
| `Text` | 不覆盖 | 文案走宿主多语言，避免把英文写死（可选开关 `ApplyText=false`） |
| `FontIndex` | `font-size` | 由 `[General]` 字体表推导；缺失回退 `--font-cn` |
| `IdleTexture` | `background-image` | 走内容伺服，`url(游戏根相对路径)` |
| `HoverTexture` | `:hover` 的 `background-image` | 同上 |
| `BackgroundTexture` + `DrawMode=Tiled` | `background-repeat:repeat;background-size:auto` | 平铺 |
| `DrawMode=Stretched` | `background-size:100% 100%` | 拉伸 |
| `DrawBorders=true` + `panelBorder*` 节 | `border-image-*` | 9 宫格；四边/四角贴图拼接 |
| `Padding` | `padding` | `16,8,16,8` → `上 右 下 左` |
| `TextAnchor=2` + `AnchorPoint` | `text-align:right` + 位置 | **仅 T2**；T1 只取 `text-align` |
| `FillWidth/FillHeight` | `width/height:100%` | 拉伸填满父容器 |

颜色换算：`R,G,B` → `rgb(r,g,b)`；`R,G,B,A` → `rgba(r,g,b,a/255)`。
坐标换算（T2）：`scale = clamp(scaleByMode(viewport), MinScale, ∞)`，
`left = X*scale + offsetX`，`top = Y*scale + offsetY`，`width = W*scale`，`height = H*scale`。

### 4.5 T2 虚拟画布的实现要点

- 目标容器（默认 `.panel`）加 `position:fixed; left/top:0; width/height:画布尺寸; transform:scale(s); transform-origin:0 0`；
  容器内被映射的控件 `position:absolute!important; left:…; top:…`；
- 原版画布 `1280×800` 高于窗口最小高度 `720` → `Scale=fit` 时留上下留白，符合"完整可见"；
- 仅对"有 `Location` 且被映射"的控件启用，其余仍按宿主布局，避免整页塌陷；
- 宿主窗口不可小于 `1280×720`（既有约束），`MinScale` 兜底下限即可；
- 与 `HiddenMenus` 交互：**只映射实际渲染的按钮**，未渲染的节直接跳过（不做补偿布局）。

---

## 5. 需要宿主配合的钩子（最小改动，建议做）

纯靠 CSS 结构选择器（`nth-child`）定位在原版 ini 场景下**太脆**（菜单项可被隐藏/插件追加）。
建议宿主补 2 个稳定钩子（只增不减，与 `data-option`/`data-setting` 同级）：

| 位置 | 钩子 | 改动 |
|---|---|---|
| `MainMenu.razor` 的 `.mbtn` 按钮 | `data-menu-key="@m.Key"` | 1 行 |
| `TopBar.razor` 的 `.hm` 按钮 | `data-control="skirmish/lobby/pm/settings/..."` | 每按钮 1 个属性 |

- 这两处都是"身份属性"，不影响现有样式与行为；
- 不加也可以：样例提供 `[Mapping]` 覆盖表 + 按文本匹配兜底，但需在文档中明示脆弱性；
- 若不想动宿主，可把 `[Mapping]` 全部指向自定义选择器，由用户按自己主题适配。

---

## 6. 验收标准（"一眼可验证"）

1. 启用插件后启动日志出现 `纯资源插件已启用：ini-layout-compat`；
2. 改 `example-theme/GlobalThemeSettings.ini` 的 `UILabelColor=0,255,0` → 重启后主菜单文字变绿，
   且进设置页（内页）仍为绿（证明三档选择器写对）；
3. 改 `MainMenu.ini` 的 `[btnExit] Visible=false` → 重启后「退出」入口消失（与宿主既有逻辑一致）；
4. `[btnExit] IdleTexture=MainMenu/button.png` → 按钮出现原版贴图（证明内容伺服路径与跨源正常）；
5. 切 `Mode=pixel` → 主菜单按钮按 `Location=` 坐标排布并按窗口等比缩放；把窗口拉大/缩小，
   布局整体缩放不错位（证明 T2 生效）；
6. 把 `layout.ini` 写坏（乱填键名/非法颜色）→ 只出现 `console.warn`，界面正常，客户端不崩；
7. `prefers-reduced-motion: reduce` 下无差异（纯静态样式，不引入动画）。

---

## 7. 风险与规避

| 风险 | 影响 | 规避 |
|---|---|---|
| 绝对坐标在响应式布局下失真 | 视觉错位 | 默认 T1；T2 显式开关 + `MinScale` + 仅局部容器 |
| 宿主结构变化导致映射失效 | 控件定位不到 | 优先补 `data-*` 钩子；映射表可配置；失效只 warn |
| 插件 CSS 特异性不足被压掉 | 改了没效果 | 几何 `!important`；颜色三档选择器；文档明示 |
| 原版贴图缺失（MOD 未带全素材） | 背景/按钮空白 | 逐个探测，404 时回退宿主样式 |
| 字体缺失（`Microsoft Sans Serif` 等） | 字宽变化 | `font-family` 回退链，不强制字体文件 |
| 用户同时装 F1 主题与插件 | 双份覆盖冲突 | 文档说明：插件后加载、优先级更高；建议二选一 |
| 解析器与宿主 `IniFile` 行为差异（反引号注释等） | 个别键解析错 | 样例解析器覆盖 `;` 与行尾注释；`BasedOn` 环检测；未知键 warn |

---

## 8. 实施步骤（按阶段验收）

| 阶段 | 内容 | 产出 |
|---|---|---|
| P1 | 解析器 + 全局外观映射（颜色/字体 → 三档 CSS 变量） | 验收项 2 |
| P2 | 控件节映射（Visible/Enabled/贴图/尺寸/间距） | 验收项 3、4 |
| P3 | T2 虚拟画布（`Location/Size` + `scale` 适配） | 验收项 5 |
| P4 | 降级与调试（角标开关、日志、非法值容错） | 验收项 6 |
| P5 | 文档：`samples/README.md` 增补"样例 4"、`plugin-dev.md` 补一节交叉引用、本方案文档定稿 | 文档 |

宿主钩子（§5）作为 P2 的可选项并行做；若先不动宿主，P2 用 `[Mapping]` 文本匹配兜底。

---

## 9. 与其他扩展面的边界

- **F1 `[Themes]` / 纯 CSS 换肤**：做"整体色板/皮肤"更省事，本插件针对"要复用原版 ini 布局"的场景；
  两者叠加时插件后注入、优先级更高，文档需明示。
- **F3 `[UI] HiddenMenus` 与 `MainMenu.ini Visible`**：宿主已处理，本插件**不重复接管**，
  只在需要 `Location/Size` 时才参与主菜单。
- **F4 槽位/整页替换**：T3（整页仿原版）走 `ReplaceSlot("page.mainmenu")`，
  本样例不实现，但方案里保留该出口，供"必须 1:1 还原"的 MOD 自建。
- **多语言**：`Text=` 默认不覆盖（避免写死英文）；宿主负责文案与翻译，插件只管几何与皮肤。
