# 构建与测试

[返回首页](../README.md) · [使用指南](guide.md)

## 兼容性

1.0.1 使用 Windows 版 Rhino 9.0 正式版 SDK 构建。同一安装包适用于 Rhino 9 系列。建议使用 Rhino 默认的 .NET 运行环境。

| Rhino 版本 | 1.0.1 验证结果 |
| --- | --- |
| 9.0.26300.9401 | SDK 编译、接口与颜色读取方法检查通过，未进行实机测试。 |
| 9.1.26315.13001 | 接口与颜色读取方法检查通过，未进行实机测试。 |
| 9.2.26342.13001 | 接口检查通过。在默认 .NET 10 环境中完成存档、分支、恢复、对比和界面测试，并验证了安装包内的插件程序集。 |

后续 9.x 版本尚未验证。在 9.2 备用 .NET Framework 4.8 环境中，独立测试宿主完成了功能检查，但进程退出时返回 `0xC000041D`。不加载 1.0.1 的空白对照也能复现，原因尚未确定。

## 在 Windows 上构建

在仓库根目录用 PowerShell 7 运行以下命令。构建使用本机 Rhino 9 的 Yak 和 Windows .NET Framework 4.8 编译器。首次编译时，[SDK 脚本](../tools/Get-RhinoSdk.ps1) 从 NuGet 下载 McNeel 的 RhinoCommon 9.0.26300.9401，校验 SHA-256 后缓存在 `build/sdk`。宿主测试还会获取同版本 RhinoWindows，兼容性测试会获取 RhinoCommon 9.1。Git 导出测试另需 Git 和 Git LFS。源码在 [src](../src/)，测试在 [tests](../tests/)。

```powershell
./build.ps1
```

产物在 [dist](../dist/) 中。用 9.0 正式版 SDK 编译，让 Yak 根据真实程序集引用生成 `rh9_0-win` 标签。为了支持原位升级，Yak 包名仍为 `RhinoTimeMachine`。打包时会提示包名与插件显示名 Rhino Revisions 不同。

## 自动化测试

```powershell
./tests/Compatibility.ps1
./tests/ArchiveTests.ps1
./tests/GitExportTest.ps1 -WithoutGitOnPath
./build.ps1 -TestHost
./tests/HostSmoke.ps1 -Plugin ./build/TimeMachineTests.rhp
```

`Compatibility.ps1` 核对安装包内容，使用 Rhino 自带的 Compat 检查 9.0、9.1 和本机 Rhino 9 两套运行时的 API 引用，并隔离加载各版本 RhinoCommon 验证颜色读取方法的选择。9.0 从存档的图层、对象和材质读取颜色，9.1 起使用原生 `DrawColor(File3dm)`。SDK 检查不包含对应版本的原生视口和文档操作，实机测试只覆盖运行 `HostSmoke.ps1` 的 Rhino 版本。

宿主测试会使用已授权的 Rhino 9 在独立的隐藏实例中运行。普通宿主测试用临时模型，检查分支、恢复、回收站、对比和视图还原。测试日志目录包含对比视图、关闭全部筛选和退出对比后的截图。不要将 `build` 目录内的测试程序集装进 Rhino。

## 验证已安装的插件

按[安装说明](guide.md#安装与卸载)安装正式包，再运行 `./tests/HostSmoke.ps1 -Installed`。测试会检查插件只加载一次，`RhinoRevisions` 沿用原有命令 ID，三条旧命令均已移除，且侧栏能正常打开。

仓库提供演示截图与[台灯模型生成代码](../tests/SampleDesign.cs)。工作模型、备份和本机存档不会随仓库分发。要在新电脑上生成七个版本的分支示例，先完成上方的普通宿主测试，再将测试输出中 `Test files and logs` 的目录填入下方命令。脚本会创建两个 .3dm 工作文件和对应的本机存档，已有同名模型或历史时会停止。

```powershell
./tests/SeedExample.ps1 -TestRun '<上一步测试输出的目录>'
./tests/HostSmoke.ps1 -Installed -CheckBranchExample
```

在 Rhino 9 中打开 `示例/分支演示/折臂台灯.3dm` 或 `示例/分支演示/折臂台灯 - 桌夹款.3dm` 即可查看。安装检查的 `-CheckExample` 参数仅用于本机另有四版本示例的情况。

使用 `-Installed -CheckBranchExample` 会打开台灯分支示例，检查侧栏的展开按钮能否打开和还原同一个版本树窗口。面板单独浮动且标签显示方式为「图像和文本」时，可加 `-CheckTabIcon` 验证标签、分支图标与两个版本的对比流程。
