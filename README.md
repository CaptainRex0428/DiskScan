# DiskScan

Windows x64 本地文件索引、搜索、占用分析与游戏资产预览工具。用户操作、格式上限和选装组件见「使用说明.txt」。

## 版本管理

默认分支为 main。v1.1.0 是资产预览之前的基线，v1.2.0 引入预览。提交源码与测试，不提交二进制、扫描索引、用户资产或测试输出。可用 git log --oneline --decorate 查看历史，用 git diff v1.1.0..v1.2.0 比较版本。

## 构建

在安装了 .NET SDK 8 或更新版本、.NET Framework 4.8 Developer Pack 的 Windows 电脑上，使用 PowerShell 在源码目录中运行以下命令。

```powershell
.\build.ps1
```

脚本直接调用 SDK 的 Roslyn C# 编译器，生成 DiskScan.exe。WPF 窗口资源、应用图标和清单已嵌入，无需 NuGet 包。程序默认以当前用户权限运行。

## 文件

- Index.cs 通过 Windows 目录枚举按批读取文件元数据。按盘并发扫描，以分块数组记录树的先序序列。每个目录的后代在数组中连续，可直接跳过整个子树。以卷序列号和运行权限区分本地缓存。
- Query.cs 实现关键字与通配符匹配、分页堆排序、按分区并行查询、跳过后代重复计数及 UTF-8 CSV 导出。
- Charts.cs 实现矩形面积分割、类型圆环和表格行模型。
- Main.xaml 与 Main.cs 包含界面、交互、载入、扫描、取消和查询调度。
- Studio.cs 管理资产视图、切换取消、按需缩略图、贴图通道、网格交互和媒体播放。
- AssetReader.cs 解析包头与缩略图，按需调用本机的 FFmpeg。参考 [Unreal 包概要](https://dev.epicgames.com/documentation/unreal-engine/API/Runtime/CoreUObject/UObject/FPackageFileSummary?application_version=5.5) 与 [FObjectThumbnail](https://dev.epicgames.com/documentation/unreal-engine/API/Runtime/Core/FObjectThumbnail)。
- ModelReader.cs 读取静态三角网格，支持 [glTF 2.0](https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html) 的部分特性。UnitySummary.cs 解析 [Unity 文本序列化](https://docs.unity3d.com/ru/2020.2/Manual/FormatDescription.html) 的对象关系。
- Removal.cs 负责确认窗口、选中项检查、目录子树移除、路径重映射和缓存更新。
- Recycle.cs 在操作前核对文件身份，使用 Windows Shell 的 [IFileOperation](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperation-setoperationflags) 请求移入回收站。在 [PreDeleteItem](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperationprogresssink-predeleteitem) 阶段拒绝缺少回收标志的操作，并在 [PostDeleteItem](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperationprogresssink-postdeleteitem) 检查结果及回收站对象。
- Check.cs 是可选控制台校验程序。它会校验每个文件夹和全局汇总。

## 校验示例

资产测试会在 test-results 下生成独立的小型样本和界面截图。若已安装 FFmpeg，可用下面注释中的命令生成额外的静音视频，覆盖播放、暂停与首帧测试。

```powershell
.\build.ps1 -Test
New-Item -ItemType Directory -Path test-results -Force
# ffmpeg -n -f lavfi -i "testsrc=size=256x144:rate=10:duration=4" -c:v libx264 -pix_fmt yuv420p -an test-results\playback.mp4
.\AssetTests.exe
```

索引测试

```powershell
.\build.ps1 -Check
.\Check.exe test .
```

test 只统计指定目录，在内存中校验结果。使用 save 加盘根路径会更新本机本用户索引，使用 load 加盘根路径会从磁盘载入索引并验证。缓存和测试数据不随源码分发。

## 边界

当前采用按需扫描快照。文件系统在枚举期间仍可能变化。未使用常驻服务或 USN 日志监听。数据只在本地处理。目录重解析点和文件重解析点均会跳过，以避免循环和重复遍历。

