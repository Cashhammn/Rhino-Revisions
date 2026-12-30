# 构建与测试

[返回首页](../README.md) · [使用指南](guide.md)

## 在 Windows 上构建

在仓库根目录用 PowerShell 7 运行以下命令。构建使用本机 Rhino 9 的 RhinoCommon、Yak 和 Windows .NET Framework 4.8 编译器。Git 导出测试另需 Git 和 Git LFS。源码在 [src](../src/)，测试在 [tests](../tests/)。

```powershell
./build.ps1
```

产物在 [dist](../dist/) 中。为了支持原位升级，Yak 包名仍为 `RhinoTimeMachine`。打包时会提示包名与插件显示名 Rhino Revisions 不同。

## 自动化测试

```powershell
./tests/ArchiveTests.ps1
./tests/GitExportTest.ps1 -WithoutGitOnPath
./build.ps1 -TestHost
./tests/HostSmoke.ps1 -Plugin ./build/TimeMachineTests.rhp
```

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
