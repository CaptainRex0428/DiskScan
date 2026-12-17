# DiskScan

Windows x64 本地文件索引、搜索与占用分析工具。用户操作与统计口径见「使用说明.txt」。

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
- Removal.cs 负责确认窗口、选中项检查、目录子树移除、路径重映射和缓存更新。
- Recycle.cs 在操作前核对文件身份，使用 Windows Shell 的 [IFileOperation](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperation-setoperationflags) 请求移入回收站。在 [PreDeleteItem](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperationprogresssink-predeleteitem) 阶段拒绝缺少回收标志的操作，并在 [PostDeleteItem](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperationprogresssink-postdeleteitem) 检查结果及回收站对象。
- Check.cs 是可选控制台校验程序。它会校验每个文件夹和全局汇总。

## 校验示例

```powershell
.\build.ps1 -Check
.\Check.exe test .
```

test 只统计指定目录，在内存中校验结果。使用 save 加盘根路径会更新本机本用户索引，使用 load 加盘根路径会从磁盘载入索引并验证。缓存和测试数据不随源码分发。

## 边界

当前采用按需扫描快照。文件系统在枚举期间仍可能变化。未使用常驻服务或 USN 日志监听。数据只在本地处理。目录重解析点和文件重解析点均会跳过，以避免循环和重复遍历。

