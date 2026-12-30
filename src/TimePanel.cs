using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Rhino;
using Rhino.ApplicationSettings;

namespace RhinoTimeMachine
{
    [Guid("ff801df4-07fc-4424-b205-5b24b83db0ee")]
    public sealed class TimePanel : HistoryView
    {
        private Archive archive;
        private bool busy;
        private bool pending;
        static Window editor;
        static event Action<TimePanel> Edited;

        public TimePanel() : this(false) {}

        private TimePanel(bool large)
        {
            if (large || AppearanceSettings.UsingDefaultDarkModeColors()) DarkTheme();
            if (large) Expand.Visibility = Visibility.Collapsed;
            Loaded += delegate {
                SaveWatcher.Changed -= Changed;
                SaveWatcher.Changed += Changed;
                Edited -= EditedElsewhere;
                Edited += EditedElsewhere;
                Reload(false);
            };
            Unloaded += delegate { SaveWatcher.Changed -= Changed; Edited -= EditedElsewhere; };
            Refresh.Click += delegate { Reload(false); };
            Save.Click += delegate { Manual(); };
            Automatic.Click += delegate { Toggle(); };
            Branch.Click += delegate { NewBranch(); };
            CopyAs.Click += delegate { Extract(false); };
            Open.Click += delegate { Extract(true); };
            Restore.Click += delegate {
                if (Selected != null && Selected.Branch != ActiveLine) Switch(Selected.Branch);
                else RollBack();
            };
            Manage.Click += delegate { Menu(); };
            SwitchBranch.Click += delegate { BranchMenu(); };
            Expand.Click += delegate {
                try { ShowEditor(Selected); } catch (Exception ex) { Fail(ex); }
            };
            ShowActions += Actions;
            DeleteRequested += DeleteVersion;
            CompareRequested += Compare;
        }

        void EditedElsewhere(TimePanel sender)
        {
            if (sender == this) return;
            if (busy) pending = true;
            else Reload(false);
        }

        void Sync()
        {
            var handler = Edited;
            if (handler != null) handler(this);
        }

        void SetOwner(Window window)
        {
            var owner = Window.GetWindow(this);
            if (owner != null) window.Owner = owner;
            else new WindowInteropHelper(window).Owner = RhinoApp.MainWindowHandle();
        }

        static void ShowEditor(Revision selected)
        {
            if (editor == null)
            {
                var window = new Window {
                    Title = Brand.Caption("版本与分支"), Icon = Brand.Mark, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Width = Math.Min(1120, SystemParameters.WorkArea.Width * .94),
                    Height = Math.Min(790, SystemParameters.WorkArea.Height * .9),
                    MinWidth = 710, MinHeight = 510, ShowInTaskbar = false, Content = new TimePanel(true)
                };
                new WindowInteropHelper(window).Owner = RhinoApp.MainWindowHandle();
                window.Closed += delegate { editor = null; };
                window.Show();
                editor = window;
            }
            if (editor.WindowState == WindowState.Minimized) editor.WindowState = WindowState.Normal;
            editor.Activate();
            var panel = (TimePanel)editor.Content;
            if (panel.busy) return;
            panel.Reload(false);
            panel.Search.Clear();
            panel.DisplayList(false);
            if (selected != null) panel.SelectNumber(selected.Number);
            panel.Graph.CenterOnSelection(false);
        }

        void Changed(string path, string status, bool error)
        {
            if (Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate {
                if (!IsLoaded) return;
                if (busy) { pending = true; return; }
                Reload(false);
                if (status != null && (path == null || (archive != null && Archive.Same(path, archive.Model))))
                    Message(status, error);
            }));
        }

        void Reload(bool newest)
        {
            try
            {
                string path = ModelOps.ProjectPath(RhinoDoc.ActiveDoc);
                archive = path != null ? new Archive(path) : null;
                if (archive == null) ShowProject(null, new Revision[0], false, false);
                else ShowProject(path, archive.Read(), archive.Automatic, newest, archive.Branch, archive.Project);
                if (archive != null && archive.PositionWarning != null)
                    Message(archive.PositionWarning,true);
                else if (archive != null && archive.Unreadable > 0)
                    Message(archive.Unreadable + " 个版本无法读取，请检查存档目录。", true);
            }
            catch (Exception ex)
            {
                archive = null;
                ShowProject(null, new Revision[0], false, false);
                Message("读取历史失败 · " + ex.Message, true);
            }
        }

        Archive Current()
        {
            if (busy || archive == null || !Archive.Same(archive.Model, ModelOps.ProjectPath(RhinoDoc.ActiveDoc)))
                throw new InvalidOperationException("当前模型已改变，请刷新版本历史。");
            return archive;
        }

        void Begin(string text) { ComparisonSession.Stop(); busy = true; SetBusy(true); Message(text); }
        void End(bool refresh, bool newest, string status)
        {
            busy = false;
            SetBusy(false);
            if (refresh || pending) Reload(newest);
            pending = false;
            if (refresh) Sync();
            if (status != null) Message(status);
        }

        void Fail(Exception ex)
        {
            End(true, false, null);
            Message(ex.Message, true);
            RhinoApp.WriteLine(Brand.Name + " | " + ex.Message);
            Alert(ex.Message, false);
        }

        bool Alert(string text, bool confirm)
        {
            var owner = Window.GetWindow(this);
            var buttons = confirm ? MessageBoxButton.YesNo : MessageBoxButton.OK;
            var defaultAnswer = confirm ? MessageBoxResult.No : MessageBoxResult.OK;
            var result = owner == null
                ? MessageBox.Show(text, Brand.Name, buttons, MessageBoxImage.Warning, defaultAnswer)
                : MessageBox.Show(owner, text, Brand.Name, buttons, MessageBoxImage.Warning, defaultAnswer);
            return result == MessageBoxResult.Yes;
        }

        async void Compare(Revision a, Revision b)
        {
            ModelComparison result = null;
            try
            {
                var arc = Current();
                var doc = RhinoDoc.ActiveDoc;
                var serial = doc.RuntimeSerialNumber;
                var units = doc.ModelUnitSystem;
                Begin("正在校验并对比 " + a.Code + " → " + b.Code + "…");
                result = await Task.Run(() => new ModelComparison(a,b,units)).ConfigureAwait(false);
                // Rhino can host the WPF panel without installing a WPF sync context.
                Dispatcher.Invoke(delegate {
                    doc = RhinoDoc.ActiveDoc;
                    if (!IsLoaded || doc == null || doc.RuntimeSerialNumber != serial ||
                        !Archive.Same(arc.Model,ModelOps.ProjectPath(doc)) || doc.ModelUnitSystem != units)
                    {
                        End(true,false,"模型已改变，已取消对比。");
                        return;
                    }
                    if (RhinoApp.InCommand != 0 || doc.Views.ActiveView == null ||
                        doc.Views.ActiveView.ActiveViewport.ViewportType != Rhino.Display.ViewportType.StandardModelingViewport)
                        throw new InvalidOperationException("请先结束当前命令并切换到模型视图，再开始对比。");
                    ComparisonSession.Show(doc,result,root.Resources,editor);
                    result = null; // The window owns both files until the overlay is disabled.
                    ClearPair();
                    End(false,false,"");
                });
            }
            catch (Exception ex)
            {
                if (!Dispatcher.HasShutdownStarted) Dispatcher.Invoke(() => Fail(ex));
            }
            finally { if (result != null) result.Dispose(); }
        }

        async void Manual()
        {
            try
            {
                var arc = Current();
                var doc = RhinoDoc.ActiveDoc;
                var note = Note.Text;
                Begin("正在保存模型…");
                ModelOps.EnsureSaved(doc, arc.Model);
                byte[] preview = ModelOps.Preview(doc, arc.Model);
                Message("正在存档，请等完成后再关闭 Rhino…");
                Revision result;
                using (var input = Archive.OpenSaved(arc.Model))
                    result = await Task.Run(() => arc.Save(input, Kind.Manual, note, preview));
                Note.Clear();
                End(true, true, result.Code + " 已保存 · " + Path.GetFileName(arc.Model));
            }
            catch (Exception ex) { Fail(ex); }
        }

        void Toggle()
        {
            try
            {
                var arc = Current();
                var enable = Automatic.IsChecked == true;
                arc.SetAuto(enable);
                Sync();
                Message(enable ? "已开启 · 每条分支保留 30 个及分叉点" : "已关闭自动存档，原有历史不受影响");
            }
            catch (Exception ex) { Fail(ex); }
        }

        void Actions(bool keyboard)
        {
            var r = Selected;
            if (r == null || busy) return;
            ActionsFor(r,keyboard).IsOpen = true;
        }

        internal ContextMenu ActionsFor(Revision r, bool keyboard)
        {
            var menu = VersionMenu(keyboard);
            if (Graph.Nodes.Count > 1 && Baseline == null)
                menu.Items.Add(Item("以 " + r.Code + " 为基准对比…", true, PinSelection));
            menu.Items.Add(Item("从 " + r.Code + " 新建分支…", true, NewBranch));
            if (r.Branch != ActiveLine)
                menu.Items.Add(Item("切换到「" + r.Branch + "」", true, delegate { Switch(r.Branch); }));
            else menu.Items.Add(Item("恢复 " + r.Code + "…", true, RollBack));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("独立打开", true, delegate { Extract(true); }));
            menu.Items.Add(Item("另存方案…", true, delegate { Extract(false); }));
            menu.Items.Add(new Separator());
            var limit = Archive.DeleteLimit(r,Graph.Nodes.Select(n=>n.Item));
            var remove = Item("删除版本 " + r.Code + (limit == null ? "…" : "  ·  " + limit),
                limit == null, delegate { DeleteVersion(r); });
            remove.ToolTip = limit == null ? "移入项目回收站，可还原（Delete）" : LimitMessage(r,limit);
            ToolTipService.SetShowOnDisabled(remove,true);
            if (limit == null) remove.Foreground = (Brush)root.FindResource("Warning");
            menu.Items.Add(remove);
            return menu;
        }

        void BranchMenu()
        {
            try
            {
                var arc = Current();
                var menu = MenuFor(SwitchBranch, PlacementMode.Bottom);
                menu.MinWidth = SwitchBranch.ActualWidth;
                var lines = arc.Read().GroupBy(r => r.Branch).OrderBy(g => g.Min(r => r.Number));
                foreach (var line in lines)
                {
                    string name = line.Key;
                    string label = name == arc.Branch ? "当前   " : "";
                    var entry = Item(label + name.Replace("_","__") + "    ·    " + Archive.Head(line,name).Code,
                        name != arc.Branch, delegate { Switch(name); });
                    entry.ToolTip = arc.WorkingFile(name);
                    menu.Items.Add(entry);
                }
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("从所选版本新建分支…", Selected != null, NewBranch));
                menu.IsOpen = true;
            }
            catch (Exception ex) { Fail(ex); }
        }

        string PromptName(Archive arc, Revision source)
        {
            var names = arc.Read().Select(r => r.Branch).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            int i = 1;
            string suggestion;
            do
            {
                suggestion = "方案 " + (i < 26 ? ((char)('A'+i)).ToString() : (i+1).ToString());
                i++;
            } while (names.Contains(suggestion, StringComparer.OrdinalIgnoreCase) || File.Exists(arc.WorkingFile(suggestion)));
            var panel = new StackPanel { Margin = new Thickness(22,19,22,20) };
            panel.Resources.MergedDictionaries.Add(root.Resources);
            var dialog = new Window {
                Title = Brand.Caption("新建分支"), Icon = Brand.Mark, Width = 434, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FontFamily = new FontFamily("Microsoft YaHei UI"), Content = panel,
                Background = (Brush)root.FindResource("Paper"), Foreground = (Brush)root.FindResource("Ink")
            };
            SetOwner(dialog);
            var header = new DockPanel { Margin = new Thickness(0,0,0,18) };
            var photo = Row.ImageFor(source, 150);
            if (photo != null)
                header.Children.Add(new Border { Width = 60, Height = 54, Margin = new Thickness(0,0,12,0),
                    CornerRadius = new CornerRadius(7), Background = new ImageBrush(photo) { Stretch = Stretch.UniformToFill } });
            var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            details.Children.Add(new TextBlock { Text = "从 " + source.Code + " 创建新分支", FontSize = 18, FontWeight = FontWeights.SemiBold });
            details.Children.Add(new TextBlock { Text = source.Branch + "  ·  " + source.Note, TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0,4,0,0), Foreground = (Brush)root.FindResource("Muted") });
            header.Children.Add(details);
            panel.Children.Add(header);
            panel.Children.Add(new TextBlock { Text = "分支名称", Margin = new Thickness(0,0,0,6) });
            var name = new TextBox { Text = suggestion, MaxLength = 36, Height = 36 };
            AutomationProperties.SetName(name, "分支名称");
            panel.Children.Add(name);
            var path = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0,8,0,14) };
            panel.Children.Add(path);
            panel.Children.Add(new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(12,9,12,9),
                Background = (Brush)root.FindResource("Tint"), Child = new TextBlock {
                    Text = "切换前会保存当前文件，并为尚未存档的修改创建保护版本。切换后 Rhino 会清空撤销记录。",
                    TextWrapping = TextWrapping.Wrap, LineHeight = 20, Foreground = (Brush)root.FindResource("Accent") } });
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,18,0,0) };
            var cancel = new Button { Content = "取消", Width = 114, IsCancel = true };
            var ok = new Button { Content = "创建并切换", Width = 114, Margin = new Thickness(8,0,0,0), IsDefault = true,
                Foreground = (Brush)root.FindResource("OnPrimary"), Background = (Brush)root.FindResource("Primary"), BorderThickness = new Thickness(0) };
            bar.Children.Add(cancel);
            bar.Children.Add(ok);
            panel.Children.Add(bar);
            Action check = delegate {
                try
                {
                    string value = name.Text.Trim();
                    if (names.Contains(value,StringComparer.OrdinalIgnoreCase)) throw new ArgumentException("已有同名分支，请换一个名称。");
                    var dest = arc.WorkingFile(value);
                    if (File.Exists(dest) || Directory.Exists(dest)) throw new IOException("此名称已被文件占用，请换一个名称。");
                    path.Text = "在项目目录新建  " + Path.GetFileName(dest);
                    path.ToolTip = dest;
                    path.Foreground = (Brush)root.FindResource("Accent");
                    ok.IsEnabled = true;
                }
                catch (Exception ex)
                {
                    ok.IsEnabled = false;
                    path.Text = ex.Message;
                    path.ToolTip = ex.Message;
                    path.Foreground = (Brush)root.FindResource("Warning");
                }
                AutomationProperties.SetHelpText(name, path.Text);
            };
            name.TextChanged += delegate { check(); };
            dialog.Loaded += delegate { name.Focus(); name.SelectAll(); };
            ok.Click += delegate { dialog.DialogResult = true; };
            check();
            return dialog.ShowDialog() == true ? name.Text.Trim() : null;
        }

        void NewBranch()
        {
            try
            {
                var arc = Current();
                var doc = RhinoDoc.ActiveDoc;
                var from = Selected;
                if (from == null) return;
                ModelOps.CheckActive(doc, arc.Model);
                string name = PromptName(arc, from);
                if (name == null) return;
                Begin("正在保护当前进度并创建分支…");
                ModelOps.ChangeBranch(doc, arc, name, from);
                End(true, true, "正在编辑「" + name + "」 · 来自 " + from.Code);
            }
            catch (Exception ex) { Fail(ex); }
        }

        void Switch(string name)
        {
            try
            {
                var arc = Current();
                var doc = RhinoDoc.ActiveDoc;
                ModelOps.CheckActive(doc, arc.Model);
                var next = arc.Resolve(name);
                if (!Alert("切换到「" + name + "」？\n\n将打开 " + Path.GetFileName(next.Model) +
                    " 的最新工作进度。\n切换前会保存当前文件并保护未存档的修改，Rhino 的撤销记录会清空。", true)) return;
                Begin("正在保存当前修改并切换分支…");
                ModelOps.ChangeBranch(doc, arc, name, null);
                End(true, true, "正在编辑「" + name + "」");
            }
            catch (Exception ex) { Fail(ex); }
        }

        async void Extract(bool open, Revision backup = null)
        {
            try
            {
                var arc = Current();
                var revision = backup ?? Selected;
                if (revision == null) return;
                string name = Path.GetFileNameWithoutExtension(arc.Model) + "-" +
                    (backup == null ? revision.Code : "恢复前的进度");
                string dest;
                if (open)
                {
                    string folder = Path.Combine(Path.GetTempPath(), "RhinoTimeMachine", Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(folder);
                    dest = Path.Combine(folder, name + "-预览.3dm");
                }
                else
                {
                    var dialog = new SaveFileDialog {
                        Title = Brand.Caption(backup == null ? "将 " + revision.Code + " 另存为新方案（不覆盖已有文件）" : "另存恢复前的进度"),
                        InitialDirectory = Path.GetDirectoryName(arc.Model),
                        FileName = name + (backup == null ? "-新方案.3dm" : ".3dm"), DefaultExt = ".3dm", Filter = "Rhino 模型 (*.3dm)|*.3dm",
                        AddExtension = true, OverwritePrompt = false
                    };
                    if (dialog.ShowDialog() != true) return;
                    dest = dialog.FileName;
                    if (!String.Equals(Path.GetExtension(dest), ".3dm", StringComparison.OrdinalIgnoreCase))
                        throw new IOException("请使用 .3dm 文件名。");
                }
                Begin(backup == null ? "正在校验并提取 " + revision.Code + "…" : "正在校验并提取恢复前的进度…");
                await Task.Run(() => Archive.Extract(revision, dest));
                if (open)
                {
                    string exe = Path.Combine(RhinoApp.GetExecutableDirectory().FullName, "Rhino.exe");
                    Process.Start(new ProcessStartInfo(exe, "/nosplash \"" + dest + "\"") {
                        UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(dest)
                    });
                }
                End(false, false, open ? "已打开临时副本 · 编辑后请另存为" : "新方案已保存 · " + dest);
            }
            catch (Exception ex) { Fail(ex); }
        }

        void RollBack()
        {
            try
            {
                var arc = Current();
                var doc = RhinoDoc.ActiveDoc;
                var revision = Selected;
                if (revision == null) return;
                ModelOps.CheckActive(doc, arc.Model);
                if (!Alert("将「" + Path.GetFileName(arc.Model) + "」恢复到 " + revision.Code + " 吗？\n\n" +
                    revision.Detail + "\n\n这会写回工作文件并清空 Rhino 撤销记录。保留全部版本，下一次存档从 " +
                    revision.Code + " 接出。\n\n未存档的修改会单独备份。每条分支只留最近一份，可在「…」中另存。",true)) return;
                Begin("正在校验、保护当前进度并恢复…");
                ModelOps.Restore(doc, arc, revision);
                End(true, true, "已恢复 " + revision.Code + " · 下次存档从此处接出");
            }
            catch (Exception ex) { Fail(ex); }
        }

        static string LimitMessage(Revision revision,string limit)
        {
            if (limit == "当前版本") return revision.Code + " 是「" + revision.Branch + "」当前版本。请先恢复到同一分支的其他版本，或保存新版本。";
            return revision.Code + " 是" + limit + "，需要保留以维持分支关系。";
        }

        void DeleteVersion(Revision revision)
        {
            try
            {
                var arc = Current();
                var history = arc.Read();
                var target = arc.RequireVersion(revision,history);
                string limit = Archive.DeleteLimit(target,history);
                if (limit != null) { Message(LimitMessage(target,limit),true); return; }
                if (!Alert("将 " + target.Code + " 移到版本回收站吗？\n\n" + target.Detail +
                    "\n\n工作文件和其他版本保持不变。后续节点会自动接到上一个保留版本。可在「… → 版本回收站」中还原。",true)) return;
                if (!Archive.Same(Current().Model,arc.Model)) return;
                Begin("正在移入回收站…");
                arc.Trash(target);
                End(true,false,target.Code + " 已移入回收站");
            }
            catch (Exception ex) { Fail(ex); }
        }

        void Review(Archive arc, Revision[] entries, bool recycled)
        {
            try
            {
                if (entries.Length == 0 || !Archive.Same(Current().Model,arc.Model)) return;
                bool purge;
                var selected = ReviewDialog(entries,recycled,out purge);
                if (selected.Length == 0 || !Archive.Same(Current().Model,arc.Model)) return;
                Begin("正在整理版本…");
                string status;
                if (!recycled)
                {
                    arc.Trash(selected);
                    status = "已移入回收站 · " + selected.Length + " 个旧记录";
                }
                else if (purge)
                {
                    int count = arc.Purge(selected);
                    status = "已永久删除 " + count + " 个版本" +
                        (count == selected.Length ? "" : " · 其余文件被占用或受保护");
                }
                else
                {
                    arc.Undelete(selected);
                    status = "已还原 " + selected.Length + " 个版本 · 工作文件未改变";
                }
                End(true,false,status);
            }
            catch (Exception ex) { Fail(ex); }
        }

        internal Revision[] ReviewDialog(Revision[] entries,bool recycled,out bool purge)
        {
            var body = new DockPanel { Margin = new Thickness(20,16,20,18) };
            body.Resources.MergedDictionaries.Add(root.Resources);
            var title = recycled ? "版本回收站" : "清理旧恢复记录";
            var dialog = new Window {
                Title = Brand.Caption(title), Icon = Brand.Mark,
                Width = Math.Min(552,SystemParameters.WorkArea.Width*.9),
                Height = Math.Min(560,Math.Min(224 + entries.Length*82d, SystemParameters.WorkArea.Height*.85)),
                MinWidth = 380, MinHeight = 302, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = body, FontFamily = new FontFamily("Microsoft YaHei UI"), ShowInTaskbar = false,
                Background = (Brush)root.FindResource("Paper"), Foreground = (Brush)root.FindResource("Ink")
            };
            SetOwner(dialog);
            var header = new StackPanel { Margin = new Thickness(0,0,0,14) };
            DockPanel.SetDock(header,Dock.Top);
            var heading = new DockPanel();
            var all = new Button { Content = "全选", Width = 80, Height = 28 };
            DockPanel.SetDock(all,Dock.Right);
            heading.Children.Add(all);
            var summary = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            heading.Children.Add(summary);
            header.Children.Add(heading);
            header.Children.Add(new TextBlock {
                Text = recycled ? "还原会把所选版本放回原来的位置，当前工作文件保持不变。" :
                    "仅列出本分支的旧恢复记录与恢复前的进度，已排除当前版本和分叉点。",
                TextWrapping = TextWrapping.Wrap, LineHeight = 20, Margin = new Thickness(0,6,0,0),
                Foreground = (Brush)root.FindResource("Muted")
            });
            body.Children.Add(header);
            var list = new ListBox {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
                SelectionMode = SelectionMode.Multiple, ItemTemplate = Timeline.ItemTemplate, Tag = "Wide",
                ItemsSource = entries.Select(r=>new Row { Revision=r, Newest="" }).ToList()
            };
            AutomationProperties.SetName(list,title);
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            list.SizeChanged += delegate { list.Tag = list.ActualWidth < 470 ? "Normal" : "Wide"; };
            var bar = new DockPanel { Margin = new Thickness(0,14,0,0) };
            DockPanel.SetDock(bar,Dock.Bottom);
            body.Children.Add(bar);
            body.Children.Add(list);
            var ok = new Button { Content = recycled ? "还原所选" : "移入回收站", Width = 108, IsDefault = true,
                Foreground = (Brush)root.FindResource("OnPrimary"), Background = (Brush)root.FindResource("Primary"), BorderThickness = new Thickness(0) };
            var cancel = new Button { Content = "取消", Width = 88, IsCancel = true, Margin = new Thickness(0,0,8,0) };
            var destroy = new Button { Content = "永久删除…", Width = 96, HorizontalAlignment = HorizontalAlignment.Left,
                Foreground = (Brush)root.FindResource("Warning"), Visibility = recycled ? Visibility.Visible : Visibility.Collapsed };
            DockPanel.SetDock(ok,Dock.Right);
            DockPanel.SetDock(cancel,Dock.Right);
            bar.Children.Add(ok);
            bar.Children.Add(cancel);
            bar.Children.Add(destroy);
            Func<Revision[]> chosen = () => list.SelectedItems.Cast<Row>().Select(row=>row.Revision).ToArray();
            all.Click += delegate {
                if (list.SelectedItems.Count == entries.Length) list.UnselectAll(); else list.SelectAll();
            };
            list.SelectionChanged += delegate {
                var selected = chosen();
                all.Content = selected.Length == entries.Length ? "取消全选" : "全选";
                summary.Text = "已选 " + selected.Length + " / " + entries.Length + " 个版本   ·   " + Archive.Size(selected.Sum(x=>x.Bytes));
                ok.IsEnabled = destroy.IsEnabled = selected.Length > 0;
            };
            bool permanent = false;
            ok.Click += delegate { dialog.DialogResult = true; };
            destroy.Click += delegate {
                if (MessageBox.Show(dialog, "永久删除选中的 " + list.SelectedItems.Count +
                    " 个版本？\n\n这会移除存档模型与缩略图，无法撤销。不会删除工作文件。",
                    Brand.Name, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                permanent = true;
                dialog.DialogResult = true;
            };
            if (recycled)
            {
                summary.Text = entries.Length + " 个版本   ·   " + Archive.Size(entries.Sum(x=>x.Bytes));
                ok.IsEnabled = destroy.IsEnabled = false;
            }
            else list.SelectAll();
            bool accepted = dialog.ShowDialog() == true;
            purge = permanent;
            return accepted ? chosen() : new Revision[0];
        }

        static MenuItem Item(string title, bool enabled, Action action)
        {
            var item = new MenuItem { Header = title, IsEnabled = enabled };
            item.Click += delegate { action(); };
            return item;
        }

        void Menu()
        {
            try
            {
                var arc = Current();
                var versions = arc.Read();
                var old = arc.Removable(versions, 1);
                var records = arc.RestoreRecords(versions);
                var deleted = arc.Recycled();
                Revision backup = null;
                try { backup = arc.RecoveryCopy(); }
                catch (Exception ex) { Message("恢复备份无法读取 · " + ex.Message,true); }
                var menu = MenuFor(Manage, PlacementMode.Bottom);
                var recover = Item("另存恢复前的进度" + (backup == null ? "" : "  ·  " + backup.LocalTime + "…"),
                    backup != null,delegate { Extract(false,backup); });
                recover.ToolTip = "「" + arc.Branch + "」恢复前最近一份未存档的修改";
                ToolTipService.SetShowOnDisabled(recover,true);
                menu.Items.Add(recover);
                menu.Items.Add(Item("清理旧恢复记录  ·  " + records.Count, records.Count > 0,
                    delegate { Review(arc,records.ToArray(),false); }));
                menu.Items.Add(Item("版本回收站  ·  " + deleted.Count, deleted.Count > 0,
                    delegate { Review(arc,deleted.ToArray(),true); }));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("打开存档文件夹", Directory.Exists(arc.Root), delegate {
                    try { Folder(arc.Root); } catch (Exception ex) { Fail(ex); }
                }));
                menu.Items.Add(Item("导出本地 Git LFS 仓库…", versions.Count != 0, ExportGit));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("清理旧自动版本 · " + Archive.Size(old.Sum(x => x.Bytes)), old.Count > 0, delegate {
                    try
                    {
                        if (!Alert("清理「" + arc.Branch + "」的 " + old.Count + " 个旧自动版本？\n\n保留最近 1 个自动版本、所有分叉点和非自动版本。其他分支不变。此操作不可撤销。", true)) return;
                        if (!Archive.Same(Current().Model, arc.Model)) return;
                        int count = arc.PruneAuto();
                        End(true, false, "已清理 " + count + " 个旧自动版本");
                    }
                    catch (Exception ex) { Fail(ex); }
                }));
                menu.IsOpen = true;
            }
            catch (Exception ex) { Fail(ex); }
        }

        static void Folder(string path)
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
        }

        async void ExportGit()
        {
            try
            {
                var arc = Current();
                string dest;
                using (var dialog = new System.Windows.Forms.FolderBrowserDialog {
                    Description = "新建独立的本地 Git LFS 仓库，包含全部现有分支和版本，之后不会自动同步。",
                    SelectedPath = Path.GetDirectoryName(arc.Project)
                })
                {
                    if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                    dest = Path.Combine(dialog.SelectedPath, Path.GetFileNameWithoutExtension(arc.Project)
                        + "-Git-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                }
                Begin("准备导出 Git LFS…");
                await Task.Run(delegate {
                    using (arc.Lock())
                    {
                        var all = arc.Read();
                        if (arc.PositionWarning != null) throw new IOException(arc.PositionWarning);
                        if (arc.Unreadable != 0) throw new IOException("存在无法读取的版本，请先检查存档目录。");
                        all.Reverse();
                        GitExport.Export(dest, Path.GetFileName(arc.Project), all, (i,n) =>
                            Dispatcher.BeginInvoke(new Action(delegate { Message("导出本地 Git LFS 仓库 · " + i + " / " + n); })), arc.Branch);
                    }
                });
                End(false, false, "本地仓库已导出 · " + dest);
                Folder(dest);
            }
            catch (Exception ex) { Fail(ex); }
        }
    }
}
