# Rover 桌宠

一款受 Windows XP 搜索助手启发的小黄狗桌面宠物。可在 [Releases (v1.9.8)](https://github.com/Maj4716/Rover/releases/tag/v1.9.8) 下载 `Rover.exe`，双击即可运行，动画资源全部内嵌在单个可执行文件中，支持离线使用，适用于自带 .NET Framework 4.x 的 Windows 10 / 11。

首次启动时，Rover 会从远处跑进桌面并在右下角贴近任务栏坐下；再次运行会回到上次停留的屏幕与位置。系统托盘图标名为 **Rover**，若被折叠或隐藏，可在托盘双击图标或再次双击 `Rover.exe` 将它叫回。

## 演示

![Rover 桌宠演示](Rover-Demo.gif)

演示时长约 25 秒，包含跑进桌面、眼神跟随、抬爪问好、摇尾、翻书、叼骨头、留下爪印和转身走远。如需逐项查看两连眨、嗅闻、挠痒、斜向跑回和双向散步等动画，可打开 [逐项动作预览](Rover-Preview.gif)。

## 使用与功能

| 操作 | 效果 |
| --- | --- |
| 左键单击 | 待机时轻眨眼并抬爪问好；打盹或趴着时会醒来 |
| 左键双击 | 摇尾巴回应 |
| 左键拖动 | 移动桌宠位置，靠近任务栏时自动吸附贴地 |
| 移动鼠标 | 坐着或趴着时瞳孔跟随指针，眨眼、抖耳与歪头时延续当前视线 |
| 右键点击 Rover 或托盘图标 | 打开 XP 风格菜单，可点播动作、打开设置、调整外观、隐藏或退出 |
| 双击托盘图标 | 让 Rover 从远处斜向跑回桌面 |

- **动作与自动待机**：右键可点播打招呼、摇尾巴、东张西望、回头看看、贴地/站着嗅闻、挠挠痒、翻翻书、叼起骨头、汪一声（扩展动作）、舔一下、留下爪印、走几步，以及趴下和打盹。Rover 平时会自然眨眼，约三成会接一次短眨。
- **自然的过渡与打断**：表演中点击会显示「嗯？」并跳过余下循环，加速回到就近状态再响应点击；已排队的菜单动作会在之后继续播放。散步时会迈完当前步态再停下，空间不足时提示「这里有点挤。」。隐藏或退出时会先播放起身、转身和走远动画，离开中途也可折返或按相近景深跑回。
- **外观、多屏与配置**：默认开启「复古像素」（可选 `1× / 2× / 3×`，跨屏保留整数倍）；关闭后切至平滑显示（`100% / 135% / 180%`，随 DPI 缩放），两种模式各自记住尺寸。菜单另可开关置顶、眼神跟随与气泡。气泡、阴影和 `Zzz` 均支持直接点穿，窗口响应 [WM_DPICHANGED](https://learn.microsoft.com/en-us/windows/win32/hidpi/wm-dpichanged) 并在分辨率/DPI 变化时重建表面。配置与位置（按脚底中心与显示器记录，自动迁移旧版）保存在 `%LOCALAPPDATA%\RoverDesktopPet\settings.ini`。

### 自动行为设置

从 1.9.9 起，右键点击 Rover 或托盘图标，选择「设置…」。随机动作默认每 15 分钟播放一次，可改为 1–1440 分钟。开启自动散步后，散步共用此间隔。自动待机动作开启时，Rover 默认空闲 4 分钟后打盹，等待设为 0 可关闭自动打盹。点击「确定」即应用并保存，重启后继续使用。

## 动画与参考

精灵画布为 `112×96` 逻辑像素，散步与眨眼每帧 `50 ms`，其余帧 `100 ms`；瞳孔根据眼部遮罩锚点实时绘制并在动作结束时平滑接回鼠标方向，复古模式走远时先平滑缩小再按整数倍显示。动画参考 [《WinXP 黄色抽象狗Rover 全部待机动画》](https://www.bilibili.com/video/BV1cynzzEEz9/)：

| 原投稿停帧 | 对应细节 |
| --- | --- |
| [00:15 翻书](https://www.youtube.com/watch?v=rjy53IOsC4U&t=15s) | 低头转向书本，半垂眼睑，两眼看向左下方书页（循环保持约 7.1 秒） |
| [00:23 站着嗅闻](https://www.youtube.com/watch?v=rjy53IOsC4U&t=23s) | 四腿撑起躯干，低头至两前爪之间（约 2.9 秒） |
| [00:36 贴地嗅闻](https://www.youtube.com/watch?v=rjy53IOsC4U&t=36s) | 前爪撑地，后臀抬高，鼻尖贴近地面（约 3 秒） |
| [00:40 横叼骨头](https://www.bilibili.com/video/BV1cynzzEEz9/?t=40) | 俯身从脚边叼起骨头，坐直横叼后转到身后放下 |
| [01:01 张嘴伸舌](https://www.youtube.com/watch?v=rjy53IOsC4U&t=61s) | 站起转向观众，下颌张开伸舌舔鼻再收回 |
| [01:06 抬头](https://www.youtube.com/watch?v=rjy53IOsC4U&t=66s) | 瞳孔先抬起，下巴随后上扬，耳朵略晚摆回 |
| [01:11 转身走远](https://www.youtube.com/watch?v=rjy53IOsC4U&t=71s) | 转向画面深处，躯干保持水平，四腿交替迈步缩小收进托盘 |
| [02:23 眨眼](https://www.youtube.com/watch?v=rjy53IOsC4U&t=143s) | 上眼皮盖过眼白，短暂停顿后睁开（单次约 0.35 秒） |

## 从源码构建

`source/` 包含 C# 源码、动画图集与 Python 渲染脚本。退出正在运行的桌宠后，可在 PowerShell 中运行：

```powershell
./source/build.ps1                          # 仅使用系统自带 .NET 编译器重新生成 Rover.exe
./source/build.ps1 -RenderArtwork           # 需 Python / NumPy / Numba / Pillow，依次重绘图集、编译并生成预览 GIF
python ./source/art/make_preview.py --demo  # 重新生成 Rover-Demo.gif
```
