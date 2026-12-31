# Rhino Revisions

**Rhino 9.x · Windows · v1.0.1**　[下载安装包](https://github.com/Cashhammn/Rhino-Revisions/releases/download/v1.0.1/Rhino-Revisions-1.0.1-rh9_0-win.zip) · [使用指南](docs/guide.md) · [开发与测试](docs/development.md)

在 Rhino 里管理 `.3dm` 模型的设计历史，保留不同方案，直接在视图里比较改动。模型和版本都保存在本机，日常使用无需安装 Git。

![折臂台灯的版本树，主线和桌夹款从 V03 分开，当前为 V07](示例/分支演示/版本树.png)

## 快速开始

1. 下载并完整解压安装包，在包含 `install.ps1` 和 `dist` 的文件夹中用 PowerShell 7 运行 `./install.ps1`，然后启动或重启 Rhino 9。
2. 打开一个已保存的 `.3dm` 文件，在命令行输入 **`RhinoRevisions`** 打开侧栏。
3. 点击「保存版本」创建第一个版本，备注可选。

最低目标为 Windows 版 Rhino 9.0 正式版。9.0 和 9.1 已通过 SDK 接口检查，9.2 已在默认 .NET 环境完成实机测试。[查看兼容性说明](docs/development.md#兼容性)

## 主要功能

- **可视化版本树**　通过缩略图和连线回看方案的演变，也能按时间浏览版本列表。
- **分支设计**　从任意版本分出新方案，每条分支都有独立的 `.3dm` 工作文件。
- **版本差异对比**　跨分支比较模型，用颜色区分新增、删除和修改。多重曲面可只高亮变化的面。
- **恢复与回收站**　恢复旧版时保留后续版本，不增加节点。手动删除的版本可以找回。
- **本地存档**　支持手动和自动存档，也可将版本历史[导出为本地 Git LFS 仓库](docs/guide.md#可选的-git-导出)。

## 面板使用说明

在侧栏中，单击节点查看详情，双击预览，右键可删除版本。**选中节点不会切换模型。** 下次存档仍从标有「当前」的节点继续。

<table>
  <tr>
    <td rowspan="12" align="center" valign="middle" width="276">
      <a href="示例/分支演示/侧栏预览.png">
        <img src="示例/分支演示/侧栏预览.png" width="276" align="middle" alt="Rhino Revisions 侧栏，显示主线与桌夹款两条分支、当前版本 V05 和底部操作按钮">
      </a>
    </td>
    <th width="128">面板工具</th>
    <th>使用方法</th>
  </tr>
  <tr><td>对比</td><td>选中一个版本，点「对比」，再选另一个版本，点「在 Rhino 中对比」。按 <code>Esc</code> 退出。</td></tr>
  <tr><td>刷新与更多</td><td>点圆形箭头刷新历史。点「…」打开版本回收站、查看存档文件夹或导出历史。</td></tr>
  <tr><td>工作分支</td><td>点分支名切换方案，打开该分支的工作文件。</td></tr>
  <tr><td>保存版本</td><td>输入备注后按 <code>Enter</code>，或直接点「保存版本」。</td></tr>
  <tr><td>版本树与列表</td><td>切换浏览方式，按 <code>Ctrl+F</code> 搜索版本号、分支或备注。点搜索框右侧的展开按钮查看独立版本树。</td></tr>
  <tr><td>画布工具</td><td>滚轮缩放，拖动空白处平移。「重排」整理节点，「全图」显示所有分支，「当前」定位工作版本。</td></tr>
  <tr><td>新建分支</td><td>选中起点，点「新建分支」，命名后点「创建并切换」。</td></tr>
  <tr><td>恢复</td><td>选中当前分支的旧版本，点「恢复」并确认。此操作会改写工作文件并清空 Rhino 撤销记录。</td></tr>
  <tr><td>独立打开</td><td>在新的 Rhino 窗口中查看所选版本的临时副本。</td></tr>
  <tr><td>另存方案</td><td>将所选版本另存为独立的 <code>.3dm</code> 文件，不关联原版本树。</td></tr>
  <tr><td>自动存档</td><td>打开底部开关。保存有改动的模型时，距本分支上次存档满 15 分钟才会自动记录。</td></tr>
</table>

详细步骤见[使用指南](docs/guide.md)，包括[分支示例](docs/guide.md#从任意版本分出新方案)、[按面对比](docs/guide.md#只看发生变化的面)和[存档备份](docs/guide.md#存档和空间)。
