# DiskScan

面向游戏开发者的 Windows x64 本地磁盘分析与资产预览工具。在同一个窗口中定位大文件，查看真实资产内容，确认后移入回收站。操作步骤与兼容范围见[使用说明](使用说明.txt)。

## 使用

1. 启动 DiskScan.exe，扫描全部磁盘、单个分区或选定的项目文件夹。可在混合、仅文件、仅文件夹三种模式间切换，结合矩形图和类型圆环查看磁盘占用。
2. 在「资产预览」按类型、扩展名或关键词搜索，选中资产查看内容。预览不设置文件大小、文本长度、贴图边长、网格数量或播放时长阈值。实际处理能力受可用内存、临时空间、格式和解码器影响。
3. 可在「解码插件」更改 Blender 和 Unreal 的路径及启用状态。只选择可信程序，只预览可信的本机资产。切换文件会取消上一个解码任务。

| 功能 | 所需组件 | 可预览内容 |
| --- | --- | --- |
| 磁盘分析和内置预览 | Windows 10 / 11 x64 与 .NET Framework 4.8 | 常用图片、通道、部分静态网格、Unity 文本层级、着色器和配置文件 |
| 音视频及扩展贴图 | PATH 下同目录的 ffmpeg.exe 和 ffprobe.exe | WebM、MP4 等视频，音频波形、播放和跳转，部分 DDS、EXR 等贴图 |
| .blend | blender.exe | 当前帧的可见几何、实例和修改器计算结果，可旋转和缩放 |
| .uasset 与 .umap | 兼容的 UnrealEditor-Cmd.exe 和引擎的 PythonScriptPlugin、EditorScriptingUtilities | 引擎可导出的网格、纹理、音频、材质参数、序列化属性等 |

Unreal 解码在临时项目中加载目标包及同名配套文件的副本。未复制其余项目内容，依赖缺失、自定义类型、烘焙或加密可能导致无法加载。3D 视图显示静态几何，不运行游戏、蓝图或关卡。

播放器使用矢量图标按钮和可拖动进度条。空格播放或暂停，左右方向键跳转 5 秒，M 静音，F 或双击切换全屏，Esc 退出全屏。

## 预览性能

- 单次点击立即开始读取。连续快速切换时，新的选择优先。从空间分析进入预览时，文件读取和索引查询同时进行。
- 筛选 Unreal 包或 .blend 时提前启动相应的后台解码器。每个引擎独立处理任务，使用独立的任务编号和临时输出目录。引擎进程在空闲约 90 秒后退出。若引擎内存增长较多，下一次任务会重新启动进程。
- 解码结果按最近使用顺序保存在内存中，估算缓存预算为 384 MiB。超出预算的文件直接预览。缓存命中前核对源文件及 UE 同名配套文件的长度和时间。外部引用变化时可按 Ctrl+R 清除缓存并刷新当前预览。
- 长文本在后台建立分段索引，界面只为视口附近的段落创建控件。需要完整内容时使用「复制全部」。

## 版本管理

默认分支为 main。v1.1.0 提供磁盘分析，v1.2.0 引入资产预览，v1.3.0 增加引擎解码插件和流式播放器，移除原来的预览阈值。v1.4.0 优化连续预览和长文本显示。仓库包含源码与测试，不包含构建产物、扫描索引、用户资产或测试输出。

## 构建

在安装了 .NET SDK 8 或更新版本、.NET Framework 4.8 Developer Pack 的 Windows 电脑上，使用 PowerShell 在源码目录中运行以下命令。

```powershell
.\build.ps1
```

脚本直接调用 SDK 的 Roslyn C# 编译器，生成 DiskScan.exe。WPF 窗口资源、应用图标、清单和插件脚本均已嵌入，无需 NuGet 包。程序默认以当前用户权限运行。FFmpeg、Blender 和 Unreal Engine 由使用者在本机提供。

## 文件

- Index.cs 通过 Windows 目录枚举按批读取文件元数据。按盘并发扫描，以分块数组记录树的先序序列。每个目录的后代在数组中连续，可直接跳过整个子树。以卷序列号和运行权限区分本地缓存。
- Query.cs 实现关键字与通配符匹配、分页堆排序、按分区并行查询、跳过后代重复计数及 UTF-8 CSV 导出。
- Charts.cs 实现矩形面积分割、类型圆环和表格行模型。
- Main.xaml 与 Main.cs 包含界面、交互、载入、扫描、取消和查询调度。
- Studio.cs 管理资产视图、切换取消、按需缩略图、贴图通道和网格交互。AssetReader.cs 负责预览分派、图像和文本读取。
- PreviewCache.cs 提供内存缓存和变更检测。TextView.cs 管理文本分段与可见控件。Plugins/Worker.py 在引擎主线程依次分派预览请求。
- Media.cs 负责媒体探测、帧与波形提取、PCM 音频输出。Player.cs 实现播放时钟、图标控件、拖动定位、全屏和键盘操作。
- Plugins.cs 管理解码程序和独立的临时工作目录。Plugins/Blender.py 从场景计算后的对象提取世界坐标几何，Plugins/Unreal.py 使用编辑器 API 导出可显示的内容及对象属性。
- ModelReader.cs 读取静态三角网格，支持 [glTF 2.0](https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html) 的部分特性。UnitySummary.cs 解析 [Unity 文本序列化](https://docs.unity3d.com/ru/2020.2/Manual/FormatDescription.html) 的对象关系。
- Removal.cs 负责确认窗口、选中项检查、目录子树移除、路径重映射和缓存更新。
- Recycle.cs 在操作前核对文件身份，使用 Windows Shell 的 [IFileOperation](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperation-setoperationflags) 请求移入回收站。在 [PreDeleteItem](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperationprogresssink-predeleteitem) 阶段拒绝缺少回收标志的操作，并在 [PostDeleteItem](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperationprogresssink-postdeleteitem) 检查结果及回收站对象。
- Check.cs 是可选控制台校验程序。它会校验每个文件夹和全局汇总。

## 校验示例

基础测试会在 test-results 下生成测试样本和界面截图，验证切换取消、缓存命中、文件变更及大文本末尾显示。若已安装 FFmpeg，还会验证 42 秒音频的尾部波形和播放定位。带 --large 的测试会另写约 230 MiB 的 STL 和 GLB 样本。

```powershell
.\build.ps1 -Test
.\AssetTests.exe
.\AssetTests.exe test-results --large
```

要验证播放器，可在单独目录生成带静音音轨的 VP9 / Opus WebM 和一个没有标记总时长的副本。

```powershell
New-Item -ItemType Directory -Path test-results\samples -Force
ffmpeg -n -f lavfi -i "testsrc2=size=320x180:rate=24:duration=6" -f lavfi -i "anullsrc=r=48000:cl=stereo" -shortest -c:v libvpx-vp9 -c:a libopus test-results\samples\test.webm
ffmpeg -n -i test-results\samples\test.webm -map 0 -c copy -live 1 test-results\samples\stream.webm
.\AssetTests.exe test-results test-results\samples
```

第二个路径参数仅用于受信任的集成测试样本。可另放入当前帧含 1160 个顶点和 2316 个三角面的 PreviewTest.blend、Cube.fbx、UE 编辑器的 Cube.uasset、64 × 64 的 AICON-Green.uasset 和含 Roughness 参数的 BasicShapeMaterial.uasset。程序按文件名选择对应测试，实际调用配置的编辑器。这些资产不随源码分发。

索引测试

```powershell
.\build.ps1 -Check
.\Check.exe test .
```

test 只统计指定目录，在内存中校验结果。使用 save 加盘根路径会更新本机本用户索引，使用 load 加盘根路径会从磁盘载入索引并验证。缓存和测试数据不随源码分发。

## 边界

当前采用按需扫描快照。文件系统在枚举期间仍可能变化。未使用常驻服务或 USN 日志监听。数据只在本地处理。目录重解析点和文件重解析点均会跳过，以避免循环和重复遍历。

