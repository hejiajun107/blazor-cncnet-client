# ThemeWasteland · 废土前线（F1 外部主题）

把界面做成一台在废土前线服役多年、经过多次维修的工业终端：深灰喷涂钢板面板、边框磨损后露出的冷银金属、
转角少量掉漆与氧化；用冲压凹槽、倒角、沉头螺丝和嵌入式指示灯表达结构。关键操作用琥珀黄，错误与紧急状态用暗红，
正文暖白、次级信息浅灰，数字与编号用等宽字体。

**免编译** —— 只有 `theme.css` + `theme.ini` 两个文本文件：不改宿主代码、不加插件槽位、不引用任何图片或外部资源
（金属表面全部用 CSS 渐变 + 内联 SVG 噪点 + 阴影实现）。

## 部署

1. 把本目录的两个文件复制到游戏根目录的 `Resources\Themes\wasteland\`：

```powershell
$root = "<游戏根目录>"
New-Item -ItemType Directory -Force "$root\Resources\Themes\wasteland" | Out-Null
Copy-Item "samples\ThemeWasteland\theme.css" "$root\Resources\Themes\wasteland\" -Force
Copy-Item "samples\ThemeWasteland\theme.ini" "$root\Resources\Themes\wasteland\" -Force
```

2. 在游戏根 `Resources\ClientDefinitions.ini` 末尾追加：

```ini
[Themes]
wasteland=Themes/wasteland
```

3. 重启客户端，在 HUD 顶栏的主题切换按钮里选「废土前线」。

> `[Themes]` 的值由 `Infrastructure/Theme/ThemeProvider.cs` 的 `LoadExternalThemes()` 解析成 `Resources/<值>`
> （`relativeDir = "Resources/" + dir`），所以主题目录必须放在 `Resources\` 下、值写 `Themes/wasteland`。
> `docs/mod-customization.md` F1 一节把该值写作「游戏根目录相对」，与代码不一致，以代码为准。
> 与内置主题重名（`menu` / `inner` / `ra`）的 key 会被忽略；`theme.ini` 的 `[Theme] Name` / `Hint` 决定切换按钮上显示的名称与提示。

## 覆盖范围

主题 `<link>` 追加在 `app.css` 之后，激活时宿主会移除 `data-theme`，因此只需覆盖 `:root`，不必处理
`:root[data-theme="inner"]` / `:root[data-theme="ra"]` 两档。

- **设计变量**：石墨灰 / 枪铁 / 低饱和卡其为主，琥珀黄作关键操作、暗红作错误与紧急状态，暖白正文、浅灰次级信息；
  色彩、间距、描边、阴影都整理成变量，并补齐宿主引用但未定义的 `--bg-2` / `--text-4` / `--ease` / `--accent` /
  `--danger` / `--ink` / `--ink-dim`。
- **组件表面**：面板与标题带（大面板四角沉头螺丝、横条两端螺丝、冲压凹槽）、按钮（次级枪铁键帽 / 琥珀倒角一级键帽 /
  危险操作悬停转暗红）、表单（凹槽输入、方形琥珀复选框、方形开关、钢槽滑块）、列表行与表格（选中 = 琥珀窄色条 + 描边）、
  编号与指示灯、顶栏与底栏。
- **页面**：主菜单、大厅、游戏房间、设置 / 统计 / 战役 / 读档、加载等待 / 环境检测 / 启动闪屏、对话框。
- **状态**：默认 / 悬停 / 按下 / 选中 / 禁用全部区分；重要状态同时用图标与文字表达。
- **字体**：中文沿用宿主自带的 Noto Sans SC；数字与编号走等宽栈 `--font-mono`，并把 `--font-orbitron` /
  `--font-rajdhani` 指向它。
- **不改编排**：不重声明宿主的 `--lay-*` 布局令牌。唯一例外是主菜单左栏宽度上限 `--lay-left-maxw` 按视口高度封顶
  （避免主菜单视频区把更新条压到底栏下），并在 `max-width:920px` 时回落到宿主的 `100%`。

## 已知取舍

- 「已就绪」是状态而非关键操作，主题把它改成选中态（枪铁键帽 + 琥珀窄色条 + 描边），琥珀键帽只留给「开始游戏」等关键操作；
  聊天发送按钮同样降为次级键帽。
- 磨损（掉漆、氧化、擦痕）只画在面板边缘、接缝和转角，文字、图标与数据区域保持干净；小面板不加螺丝，避免重复铆钉。
