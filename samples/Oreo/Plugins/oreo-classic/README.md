# Oreo 经典菜单

在客户端显示设置的主题下拉框中选择「红色警戒 2」或「尤里的复仇」。两版共用游戏的金属侧栏、动态监视器和按钮，分别播放 language.mix 和 langmd.mix 中的 ra2ts_l.bik。保留客户端的菜单项、更新入口、声音和快捷键。

「尤里的复仇」使用紫色雷达和紫底白字按钮，悬停时亮橙。WebView 在播放时对偏红区域转色，对肤色和金属高光保留原色。动画自带的红光与肤色重叠时，局部仍可能有轻微色差。「红色警戒 2」继续显示原色。更换配色无需重新生成缓存。

## 本机安装或刷新

在客户端仓库根目录运行下列命令。三个路径依次指向 [Oreo 引擎源码](https://github.com/ppap11404/Oreo)、个人游戏数据目录和已安装的客户端根目录（含 Resources 文件夹）。请先确认客户端的 `Resources/ClientDefinitions.ini` 存在独立的 `[Plugins]` 段，缺少时在文件末尾添加该段。需要 Python 3.10 或以上版本、NumPy、Pillow 和带 Bink 解码及 libx264 的 FFmpeg，可通过 --ffmpeg 指定程序路径。

```powershell
python samples/Oreo/classic_media.py ../Oreo ../vera20k-game-data ../Oreo-CnCNet
```

脚本调用引擎现有的 MIX 和 SHP 读取器。它将个人安装中的菜单影片转成无声 MP4，并按游戏的 SHELL、SHELL2 和 SDBTNANM 色盘解码界面，在本机生成 WebView 缓存。所有素材就绪后，脚本将插件登记到 Resources/ClientDefinitions.ini，保留原有主题选择。重新启动客户端即可在主题下拉框中看到这两个选项。

缓存位于已安装的客户端根目录（含 Resources 文件夹）的 Plugins/oreo-classic/cache 下。源仓库只维护读取脚本和主题代码，常规发行包不带游戏素材缓存。请使用自己的游戏数据在目标电脑准备缓存。
