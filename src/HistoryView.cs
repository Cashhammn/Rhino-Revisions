using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RhinoTimeMachine
{
    internal sealed class Row : INotifyPropertyChanged
    {
        public Revision Revision { get; set; }
        string prefix;
        public string DisplayCode { get { return prefix + Revision.Code; } }
        public event PropertyChangedEventHandler PropertyChanged;
        internal void Mark(string value)
        {
            if (prefix == value) return;
            prefix = value;
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs("DisplayCode"));
        }
        public string Newest { get; set; }
        public string Meta { get { return Revision.LocalTime + "   ·   " + Archive.Size(Revision.Bytes); } }
        public string Stats { get { return Revision.Label + "   ·   " + Archive.Size(Revision.Bytes); } }
        public BitmapImage Thumbnail { get { return ImageFor(Revision, 180); } }

        public static BitmapImage ImageFor(Revision revision, int width)
        {
            try
            {
                if (!File.Exists(revision.ImagePath)) return null;
                using (var stream = File.OpenRead(revision.ImagePath))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = stream;
                    bmp.DecodePixelWidth = width;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
            catch (Exception) { return null; }
        }
    }

    public class HistoryView : UserControl
    {
        protected readonly Grid root;
        internal readonly Button Save, Refresh, Open, Branch, Restore, Manage, SwitchBranch, CopyAs, Expand;
        internal readonly TextBox Note, Search;
        internal readonly ListBox Timeline;
        internal readonly CheckBox Automatic;
        internal readonly RevisionGraph Graph = new RevisionGraph();
        private readonly TextBlock status;
        private List<Row> rows = new List<Row>();
        private string file, summary, shortSummary, storage;
        private bool busy, listMode, wide;
        internal string ActiveLine { get; private set; }
        internal event Action<bool> ShowActions;
        internal event Action<Revision> DeleteRequested;
        internal event Action<Revision,Revision> CompareRequested;
        internal Revision Baseline { get; private set; }
        internal Revision Selected { get { return Timeline.SelectedItem == null ? null : ((Row)Timeline.SelectedItem).Revision; } }

        public HistoryView()
        {
            using (var input = typeof(HistoryView).Assembly.GetManifestResourceStream("History.xaml"))
                root = (Grid)XamlReader.Load(input);
            Content = root;
            AutomationProperties.SetName(this, Brand.Name);
            ((Image)Element("HeaderMark")).Source = ((Image)Element("EmptyMark")).Source = Brand.Mark;
            Save = Btn("Save");
            Open = Btn("Open");
            Restore = Btn("Restore");
            Branch = Btn("Branch");
            Manage = Btn("Manage");
            Refresh = Btn("Refresh");
            Expand = Btn("Expand");
            CopyAs = Btn("CopyAs");
            SwitchBranch = Btn("SwitchBranch");
            Note = (TextBox)Element("Note");
            Search = (TextBox)Element("Search");
            Timeline = (ListBox)Element("Timeline");
            Automatic = (CheckBox)Element("Automatic");
            status = Text("Status");
            var actions = Element("VersionActions");
            actions.SizeChanged += delegate { actions.Tag = actions.ActualWidth < 252 ? "Compact" : "Regular"; };
            Search.SizeChanged += delegate { UpdateSearch(); };
            Element("Board").SizeChanged += delegate { LayoutTools(); };
            Text("Summary").SizeChanged += delegate { UpdateSummary(); };
            SizeChanged += delegate { Responsive(); };
            ((Grid)Element("MapHost")).Children.Add(Graph);
            Graph.ZoomChanged += scale => Btn("Percent").Content = Math.Round(scale*100) + "%";
            Graph.Pick += number => {
                if (Keyboard.Modifiers == ModifierKeys.Control && Mouse.LeftButton == MouseButtonState.Pressed)
                    PinSelection();
                SelectNumber(number);
            };
            Btn("Compare").Click += delegate {
                if (Baseline == null) PinSelection();
                else ClearPair();
            };
            Btn("SwapPair").Click += delegate {
                if (Baseline == null || Selected == null || busy) return;
                int first = Baseline.Number;
                Baseline = Selected;
                SelectNumber(first);
                Graph.CenterOnSelection(false);
            };
            Btn("CancelCompare").Click += delegate { ClearPair(); };
            Btn("StartCompare").Click += delegate {
                if (!busy && Baseline != null && Selected != null && Selected != Baseline && CompareRequested != null)
                    CompareRequested(Baseline,Selected);
            };
            KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Escape && !busy && Baseline != null) { ClearPair(); e.Handled = true; }
                if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None &&
                    (Graph.IsKeyboardFocused || Timeline.IsKeyboardFocusWithin))
                {
                    e.Handled = true;
                    if (!busy && Baseline == null && Selected != null && DeleteRequested != null)
                        DeleteRequested(Selected);
                }
            };
            Graph.Context += keyboard => { if (!busy && ShowActions != null) ShowActions(keyboard); };
            Graph.Inspect += delegate { if (Selected != null) Inspect(Selected); };
            Btn("Minus").Click += delegate { Graph.Magnify(1/1.22); };
            Btn("Plus").Click += delegate { Graph.Magnify(1.22); };
            Btn("Percent").Click += delegate { Graph.Magnify(1/Graph.Zoom); Graph.CenterOnSelection(true); };
            Btn("Reset").Click += delegate { Graph.Reset(); };
            Btn("Fit").Click += delegate { Graph.Fit(true); };
            Btn("Locate").Click += delegate { SelectNumber(Graph.Current); Graph.LocateSelection(); };
            Btn("TreeTab").Click += delegate { DisplayList(false); };
            Btn("ListTab").Click += delegate { DisplayList(true); };
            Search.TextChanged += delegate { Filter(null); };
            CommandBindings.Add(new CommandBinding(ApplicationCommands.Find,
                delegate { Search.Focus(); Search.SelectAll(); },
                (sender, e) => { e.CanExecute = Search.IsEnabled; }));
            foreach (string name in new[] { "ClearSearch", "DismissFilter" })
                Btn(name).Click += delegate { Search.Clear(); Search.Focus(); };
            Btn("SearchCount").Click += delegate { NextMatch(1); Search.Focus(); };
            Note.TextChanged += delegate { Text("NoteHint").Visibility = Note.Text == "" ? Visibility.Visible : Visibility.Collapsed; };
            Note.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Enter && Save.IsEnabled)
                {
                    e.Handled = true;
                    Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            };
            Search.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { Search.Clear(); e.Handled = true; }
                if (e.Key == Key.Enter && Timeline.Items.Count > 0)
                {
                    NextMatch(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
                    e.Handled = true;
                }
            };
            Timeline.SelectionChanged += delegate { UpdateButtons(); };
            Timeline.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (Keyboard.Modifiers != ModifierKeys.Control || busy) return;
                var item = ItemsControl.ContainerFromElement(Timeline, e.OriginalSource as DependencyObject) as ListBoxItem;
                if (item == null) return;
                PinSelection();
                item.IsSelected = true;
                item.Focus();
                e.Handled = true;
            };
            Timeline.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (Selected == null) return;
                if (e.Key == Key.Enter) { e.Handled = true; Inspect(Selected); }
                else if ((e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift) &&
                         !busy && ShowActions != null) { e.Handled = true; ShowActions(true); }
            };
            Timeline.MouseDoubleClick += delegate(object sender, MouseButtonEventArgs e)
            {
                if (Selected != null && ItemsControl.ContainerFromElement(Timeline, e.OriginalSource as DependencyObject) != null)
                    Inspect(Selected);
            };
            Timeline.PreviewMouseRightButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                var item = ItemsControl.ContainerFromElement(Timeline, e.OriginalSource as DependencyObject) as ListBoxItem;
                if (item == null || busy) return;
                item.IsSelected = true;
                if (ShowActions != null) ShowActions(false);
                e.Handled = true;
            };
            foreach (var name in new [] { "SelectionStrip", "PreviewButton" })
                Btn(name).Click += delegate { if (Selected != null) Inspect(Selected); };
            Btn("ParentLink").Click += delegate {
                if (Selected == null) return;
                SelectNumber(Selected.Parent);
                if (!listMode) Graph.CenterOnSelection(false);
            };
            ShowProject(null, new List<Revision>(), false, false);
            DisplayList(false);
        }

        protected FrameworkElement Element(string name) { return (FrameworkElement)root.FindName(name); }
        protected TextBlock Text(string name) { return (TextBlock)Element(name); }
        protected Button Btn(string name) { return (Button)Element(name); }
        void Show(string name, bool show) { Element(name).Visibility = show ? Visibility.Visible : Visibility.Collapsed; }

        protected void PinSelection()
        {
            if (busy || Baseline != null || Selected == null || rows.Count < 2) return;
            Baseline = Selected;
            Message("");
            UpdateButtons();
        }

        protected void ClearPair()
        {
            Baseline = null;
            UpdateButtons();
        }

        void UpdatePair()
        {
            bool picking = Baseline != null;
            var target = Selected == Baseline ? null : Selected;
            Graph.CompareBase = picking ? Baseline.Number : 0;
            foreach (var row in rows)
                row.Mark(!picking ? null : row.Revision == Baseline ? "A  " : row.Revision == target ? "B  " : null);
            Show("Compare", rows.Count >= 2);
            Show("CompareTray", picking);
            Show("VersionActions", rows.Count > 0 && !picking);
            Btn("Compare").IsEnabled = !busy && (Selected != null || picking);
            Btn("Compare").ToolTip = picking ? "取消对比选择" : "以所选版本为基准，再选一个版本对比。也可按住 Ctrl 点选第二个版本。";
            Text("CompareLabel").Text = picking ? "取消" : "对比";
            if (!picking) return;
            Text("CompareA").Text = "A   " + Baseline.Code + "  " + Baseline.Branch;
            Text("CompareA").ToolTip = "基准   " + Baseline.Detail;
            Text("CompareB").Text = target == null ? "B   选另一版" : "B   " + target.Code + "  " + target.Branch;
            Text("CompareB").ToolTip = target == null ? "在版本树或列表中点选目标版本" : "目标   " + target.Detail;
            Btn("CancelCompare").IsEnabled = !busy;
            Btn("StartCompare").IsEnabled = Btn("SwapPair").IsEnabled = !busy && target != null;
        }

        internal ContextMenu MenuFor(FrameworkElement target, PlacementMode placement)
        {
            var menu = new ContextMenu { PlacementTarget = target, Placement = placement };
            menu.Resources.MergedDictionaries.Add(root.Resources);
            menu.Style = (Style)root.FindResource("ActionMenu");
            return menu;
        }

        protected ContextMenu VersionMenu(bool keyboard)
        {
            if (!keyboard) return MenuFor(this, PlacementMode.MousePoint);
            if (listMode)
            {
                var row = Timeline.ItemContainerGenerator.ContainerFromItem(Timeline.SelectedItem) as FrameworkElement;
                return MenuFor(row ?? Timeline, PlacementMode.Bottom);
            }
            var menu = MenuFor(Graph,PlacementMode.RelativePoint);
            var node = Graph.Nodes.FirstOrDefault(x => x.Item.Number == Graph.Selection);
            if (node != null)
            {
                var center = Graph.Screen(node.Center);
                menu.HorizontalOffset = center.X;
                menu.VerticalOffset = center.Y;
            }
            return menu;
        }

        internal void DisplayList(bool list)
        {
            listMode = list;
            Show("Timeline", list);
            Show("MapHost", !list && Timeline.Items.Count > 0);
            Show("Tools", !list && Timeline.Items.Count > 0);
            foreach (var b in new[] { Btn("TreeTab"), Btn("ListTab") })
            {
                bool on = b == (list ? Btn("ListTab") : Btn("TreeTab"));
                b.SetResourceReference(BackgroundProperty, on ? "Primary" : "Hover");
                b.SetResourceReference(ForegroundProperty, on ? "OnPrimary" : "Muted");
                b.SetResourceReference(BorderBrushProperty, on ? "Primary" : "Hover");
                b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                AutomationProperties.SetItemStatus(b, on ? "已选中" : "");
            }
            if (list && Selected != null) Timeline.ScrollIntoView(Timeline.SelectedItem);
            else Graph.CenterOnSelection(false);
        }

        void UpdateSummary()
        {
            var line = Text("Summary");
            var title = Text("Project");
            title.FontSize = file == null && line.ActualWidth < 120 ? 13 : 15;
            if (file == null) title.Text = Brand.Name;
            line.Text = line.ActualWidth < 110 ? shortSummary : summary + (line.ActualWidth >= 164 ? storage : "");
        }

        void NextMatch(int direction)
        {
            int count = Timeline.Items.Count;
            if (count < 1) return;
            Timeline.SelectedIndex = (Timeline.SelectedIndex + count + direction) % count;
            if (listMode) Timeline.ScrollIntoView(Timeline.SelectedItem);
            else Graph.CenterOnSelection(false);
        }

        void UpdateSearch()
        {
            bool active = Search.Text.Length > 0;
            int found = Timeline.Items.Count;
            bool count = active && Search.ActualWidth >= (found < 100 ? 128 : 172);
            bool tiny = Search.ActualWidth < 86;
            Show("SearchHint", !active);
            Show("ClearSearch", active);
            Show("SearchCount", count);
            Show("SearchIcon", !tiny || !active);
            Search.Padding = new Thickness(tiny && active ? 6 : 28, 0, count ? (found < 100 ? 68 : 90) : active ? 28 : 6, 0);
            Text("SearchHint").Text = Search.ActualWidth < 158 ? "搜索" : "搜索版本、分支、备注";
            var counter = Btn("SearchCount");
            counter.Content = found == 0 ? "0 项" : (Timeline.SelectedIndex + 1) + "/" + found;
            counter.IsHitTestVisible = counter.Focusable = found > 1;
            AutomationProperties.SetItemStatus(counter, counter.Content.ToString());
            AutomationProperties.SetItemStatus(Search, active ? "匹配 " + found + " 个版本" : "");
        }

        static void RoundCapsules(FrameworkElement row, double height, double stroke)
        {
            // Set the radii before the first render, even when Rhino opens a
            // previously collapsed pane without dispatching a SizeChanged event.
            // WPF draws a uniform border around the centre line of the stroke.
            var radius = new CornerRadius((height - stroke) / 2);
            if (radius.Equals(row.Resources["CapsuleRadius"])) return;
            row.Resources["CapsuleRadius"] = radius;
            row.Resources["FocusCapsuleRadius"] = new CornerRadius((height - 2) / 2);
        }

        void LayoutTools()
        {
            double w = Element("Board").ActualWidth;
            Timeline.Tag = w < 285 ? "Slim" : w >= 500 ? "Wide" : "Normal";
            bool tiny = w < 244, compact = w < 368, labels = w >= 326;
            double gap = tiny ? 3 : compact ? 5 : 6;
            double inset = ShortPanel ? 6 : tiny ? 7 : compact ? 10 : w >= 580 ? 16 : 12;
            var tools = Element("Tools");
            tools.Margin = new Thickness(inset, 0, inset, inset);
            tools.Height = compact || ShortPanel ? 28 : 30;
            RoundCapsules(tools,tools.Height,1);
            var segments = Element("ZoomSegments");
            var margin = segments.Margin;
            RoundCapsules(segments,tools.Height - margin.Top - margin.Bottom,0);
            Graph.ReserveTools(tools.Height + inset);
            Btn("Minus").Width = Btn("Plus").Width = tools.Height - 4;
            Btn("Percent").Width = compact ? 40 : 44;
            Btn("Fit").Margin = new Thickness(gap, 0, gap, 0);
            foreach (var name in new[] { "Reset", "Fit", "Locate" })
            {
                Btn(name).Width = labels ? (compact ? 58 : 62) : tools.Height;
                Show(name + "Label", labels);
            }
            Show("TreeMark", w >= 360);
            Show("ListMark", w >= 360);
            var group = Element("SearchGroup");
            group.HorizontalAlignment = w >= 580 ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
            group.Width = w >= 580 ? 300 : double.NaN;
            double x = w >= 550 ? 16 : 10, y = ShortPanel ? 3 : w >= 550 ? 10 : 8;
            ((Border)Element("ViewBar")).Padding = new Thickness(x,y,x,y);
        }

        // Rhino can reopen the floating pane at 269 x 363 DIP. Leave space
        // for the selected card above the pills even at that initial size.
        bool ShortPanel { get { return ActualHeight < 440 && rows.Count > 0; } }

        void UpdateHint()
        {
            var selected = Selected;
            bool slim = ActualWidth < 284;
            Text("NoteHint").Text = selected != null && selected.Number != Graph.Current
                ? "备注 · 保存到「" + ActiveLine + "」" : slim ? "版本备注" : "版本备注（可选）";
            if (selected != null) Text("SmallMeta").Text = selected.Branch + "   ·   " + selected.LocalTime +
                (slim ? "" : "   ·   " + Archive.Size(selected.Bytes));
        }

        void Responsive()
        {
            bool hasHistory = rows.Count != 0;
            wide = ActualWidth >= 690 && ActualHeight >= 450 && hasHistory;
            Show("Commit", file != null);
            Show("AutoBar", file != null);
            Show("SwitchBranch", hasHistory);
            Show("ViewBar", hasHistory);
            Show("VersionActions", hasHistory && Baseline == null);
            Show("CompareLabel", ActualWidth >= 306);
            Btn("StartCompare").Content = ActualWidth < 284 ? "开始对比" : "在 Rhino 中对比";
            Show("Footer", hasHistory || !string.IsNullOrEmpty(status.Text));
            Show("EmptyArt", wide || ActualHeight >= (hasHistory ? 560 : 320));
            Show("DismissFilter", hasHistory && (wide || ActualHeight >= 480));
            bool slim = !wide && ActualWidth < 284;
            double pad = wide ? 16 : slim ? 10 : 12;
            // Below the compact height no complete card fits above the tools.
            // Keep that space and allow the panel to scroll, leaving the
            // timeline bounded so it can still virtualize long histories.
            var layout = (Grid)Element("PaneLayout");
            var scroll = (ScrollViewer)Element("PaneScroll");
            // Rhino measures a floating panel to its preferred size. Keep its
            // minimum content height even once it fits, otherwise the next
            // measurement shrinks it again and the host resizes continuously.
            const double minimumHeight = 363;
            layout.MinHeight = hasHistory ? minimumHeight : 0;
            bool overflow = hasHistory && ActualHeight < minimumHeight;
            layout.Height = overflow ? minimumHeight : double.NaN;
            scroll.VerticalScrollBarVisibility = overflow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            layout.ColumnDefinitions[1].Width = new GridLength(wide ? Math.Min(350, Math.Max(290, ActualWidth*.30)) : 0);
            Grid.SetColumn(Element("Commit"), wide ? 1 : 0);
            Grid.SetColumn(Element("Footer"), wide ? 1 : 0);
            Grid.SetColumn(Element("AutoBar"), wide ? 1 : 0);
            Grid.SetRow(Element("Board"), wide ? 1 : 2);
            Grid.SetRowSpan(Element("Board"), wide ? 4 : 1);
            Grid.SetRow(SwitchBranch, wide ? 0 : 1);
            Grid.SetColumn(SwitchBranch, wide ? 1 : 0);
            Grid.SetColumnSpan(SwitchBranch, wide ? 1 : 3);
            SwitchBranch.Width = wide ? Math.Min(286, ActualWidth * .3) : double.NaN;
            SwitchBranch.Margin = wide ? new Thickness(16,0,6,0) : new Thickness(0,ShortPanel ? 4 : 10,0,0);
            SwitchBranch.Height = Note.Height = Save.Height = ShortPanel ? 28 : 34;
            ((Border)Element("Board")).BorderThickness = new Thickness(0,0,wide ? 1 : 0,0);
            var header = (Border)Element("Header");
            header.BorderThickness = new Thickness(0,0,0,wide || file == null ? 1 : 0);
            header.Padding = new Thickness(pad, ShortPanel ? 5 : wide ? 13 : 10, pad, wide || file == null ? 13 : 0);
            ((Border)Element("Commit")).Padding = ShortPanel ? new Thickness(pad,4,pad,4) :
                new Thickness(pad,wide ? 16 : 8,pad,wide ? 12 : 8);
            ((Border)Element("Footer")).Padding = ShortPanel ? new Thickness(pad,5,pad,5) :
                new Thickness(pad,wide ? 14 : 10,pad,wide ? 16 : 10);
            double autoPad = ShortPanel ? 2 : wide ? 9 : 6;
            ((Border)Element("AutoBar")).Padding = new Thickness(pad,autoPad,pad,autoPad);
            status.Margin = new Thickness(0,0,0,ShortPanel ? 3 : 8);
            Show("AddMark", !slim);
            Save.Width = slim ? 74 : 94;
            Element("SmallFrame").Width = slim ? 42 : 52;
            Show("ViewEye", !slim);
            UpdateHint();
            Text("BranchLabel").Text = slim ? "分支" : "工作分支";
            bool shortInspector = wide && ActualHeight < 540;
            var description = Element("Description");
            DockPanel.SetDock(description, shortInspector ? Dock.Left : Dock.Top);
            description.Width = shortInspector ? layout.ColumnDefinitions[1].Width.Value - 122 : double.NaN;
            Text("InspectTitle").MaxHeight = ActualHeight >= 600 ? 52 : 26;
            Text("InspectTitle").FontSize = shortInspector ? 15 : 18;
            Btn("PreviewButton").Margin = shortInspector ? new Thickness(8,7,0,0) : new Thickness(0);
            Btn("PreviewButton").MaxHeight = shortInspector ? 85 : double.PositiveInfinity;
            Show("PreviewMark", !shortInspector);
            LayoutTools();
            Show("Inspector", wide && Selected != null);
            Show("SelectionStrip", !wide && ActualHeight >= 555 && Selected != null);
        }

        internal void DarkTheme()
        {
            Graph.Theme(true);
            foreach (var pair in new [] {
                "Surface #15171B", "Paper #202226", "Line #393D46", "Edge #505661", "Ink #F7F8FA",
                "Muted #B7BDCA", "Tint #1B335B", "Accent #A4C6FF", "Hover #2D3037", "Focus #8AB6FF",
                "Warning #FF9DA7", "Badge #101216", "SwitchOff #737986", "Highlight #70A4FF"
            })
            {
                var parts = pair.Split(' ');
                root.Resources[parts[0]] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(parts[1]));
            }
        }

        public void Message(string message, bool warning = false)
        {
            status.Text = message;
            status.ToolTip = message;
            AutomationProperties.SetHelpText(Save, message ?? "");
            status.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Warning" : "Muted");
            Show("Status", !string.IsNullOrWhiteSpace(message));
            Show("Footer", rows.Count != 0 || !string.IsNullOrWhiteSpace(message));
        }

        internal void ShowProject(string path, IList<Revision> revisions, bool automatic, bool selectLatest,
            string activeLine = Archive.Main, string projectPath = null)
        {
            bool changed = !Archive.Same(file, path);
            Baseline = null;
            file = path;
            ActiveLine = activeLine;
            int? selected = changed || selectLatest || Selected == null || Selected.Number == Graph.Current
                ? (int?)null : Selected.Number;
            if (changed) Note.Clear();
            if (changed || selectLatest) Search.Clear();
            if (path != null) Text("Project").Text = Path.GetFileName(projectPath ?? path);
            Text("Project").ToolTip = path ?? Brand.Name;
            int count = revisions.Select(r=>r.Branch).Distinct().Count();
            summary = path == null ? "未保存模型" : revisions.Count + " 个版本  ·  " + Math.Max(count,1) + " 条分支";
            shortSummary = path == null ? summary : revisions.Count + " 版 · " + Math.Max(count,1) + " 分支";
            storage = path == null ? "" : "  ·  " + Archive.Size(revisions.Sum(r => r.Bytes));
            UpdateSummary();
            Text("Summary").ToolTip = summary + storage;
            Text("BranchName").Text = activeLine;
            var tip = Archive.Head(revisions,activeLine);
            Save.ToolTip = "保存当前模型，记录到「" + activeLine + "」" +
                (tip == null ? "" : "的 " + tip.Code + " 之后") + "（Enter）";
            SwitchBranch.ToolTip = activeLine + "  ·  点击切换工作分支\n" + path;
            Text("TipCode").Text = tip == null ? "" : tip.Code;
            Show("TipTag", tip != null);
            AutomationProperties.SetName(SwitchBranch, "切换工作分支，当前为 " + activeLine + " " + Text("TipCode").Text);
            rows = revisions.Select(r => new Row { Revision = r, Newest = r == tip ? "当前" : "" }).ToList();
            Automatic.IsChecked = automatic;
            Graph.Load(revisions, activeLine, changed);
            Filter(selected);
            Responsive();
            if (!busy) Message("");
        }

        internal void SelectNumber(int number)
        {
            if (number <= 0) return;
            var row = rows.FirstOrDefault(x => x.Revision.Number == number);
            if (row == null) return;
            if (!Timeline.Items.Contains(row)) Search.Clear();
            Timeline.SelectedItem = row;
            if (listMode) Timeline.ScrollIntoView(row);
        }

        void Filter(int? selected)
        {
            string term = Search.Text.Trim();
            var visible = rows.Where(r => (r.Revision.Code + " " + r.Revision.Branch + " " + r.Revision.Label + " " + r.Revision.Note)
                .IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            Timeline.ItemsSource = visible;
            Timeline.SelectedItem = visible.FirstOrDefault(x => x.Revision.Number == selected) ??
                (term == "" ? visible.FirstOrDefault(x => x.Revision.Number == Graph.Current) : null) ?? visible.FirstOrDefault();
            if (listMode && Timeline.SelectedItem != null) Timeline.ScrollIntoView(Timeline.SelectedItem);
            Graph.Highlights(term == "" ? null : visible.Select(r => r.Revision.Number));
            Show("MapHost", !listMode && visible.Count > 0);
            Show("Tools", !listMode && visible.Count > 0);
            Show("Empty", visible.Count == 0);
            Text("EmptyTitle").Text = file == null ? "先保存 Rhino 模型" : rows.Count == 0 ? "记录第一个版本" : "没有匹配的版本";
            Text("EmptyHint").Text = file == null ? "打开或保存一个 .3dm 文件，\n即可记录版本和创建分支。" :
                rows.Count == 0 ? "点击「保存版本」，之后就能从这里\n创建分支，探索不同的设计。" : "试试版本号、分支名或备注。";
            UpdateButtons();
            Graph.CenterOnSelection(false);
        }

        internal void SetBusy(bool value)
        {
            busy = value;
            Text("SaveLabel").Text = value ? "处理中…" : "保存版本";
            UpdateButtons();
        }

        void UpdateButtons()
        {
            var r = Selected;
            UpdatePair();
            Graph.Select(r == null ? 0 : r.Number, false);
            UpdateSearch();
            UpdateHint();
            Open.IsEnabled = CopyAs.IsEnabled = Restore.IsEnabled = Branch.IsEnabled = !busy && r != null;
            bool other = r != null && r.Branch != ActiveLine;
            Branch.Content = r == null ? "新建分支" : "从 " + r.Code + " 新建分支";
            Restore.Content = other ? "切换分支" : r == null ? "恢复" : "恢复 " + r.Code;
            Restore.ToolTip = other ? "打开「" + r.Branch + "」当前的工作文件" : "回到所选版本，保留后续版本，不新增节点";
            Manage.IsEnabled = Save.IsEnabled = Automatic.IsEnabled = Note.IsEnabled = !busy && file != null;
            SwitchBranch.IsEnabled = !busy && rows.Count != 0;
            Refresh.IsEnabled = Expand.IsEnabled = !busy;
            Search.IsEnabled = rows.Count > 0;
            Show("Inspector", wide && r != null);
            Show("SelectionStrip", !wide && ActualHeight >= 555 && r != null);
            if (r == null) { previewed = null; return; }
            if (previewed == r) return;
            previewed = r;
            Text("SmallTitle").Text = r.Code + "   " + r.Note;
            Text("InspectCode").Text = r.Code;
            Text("InspectCaption").Text = (r.Number == Graph.Current ? "当前版本" : "选中版本") + "  ·  " + r.Branch;
            Text("InspectKind").Text = r.Label;
            Text("InspectTitle").Text = r.Note;
            Text("InspectDate").Text = r.CreatedUtc.ToLocalTime().ToString("yyyy/MM/dd   HH:mm") + "   ·   " + Archive.Size(r.Bytes);
            var parent = rows.FirstOrDefault(v => v.Revision.Number == r.Parent);
            Text("ParentText").Text = parent == null ? (r.Parent == 0 ? "初始版本" : "上游版本暂不可用") :
                "来源   " + parent.Revision.Code + "   ·   " + parent.Revision.Note;
            Btn("ParentLink").IsEnabled = parent != null;
            Show("ParentArrow", parent != null);
            AutomationProperties.SetName(Btn("ParentLink"), Text("ParentText").Text);
            Text("InspectTitle").ToolTip = r.Detail;
            AutomationProperties.SetName(Btn("SelectionStrip"), "预览 " + r.Code + " " + r.Note);
            AutomationProperties.SetName(Btn("PreviewButton"), "预览 " + r.Code + " " + r.Note);
            var image = Row.ImageFor(r, 640);
            ((Image)Element("SmallPreview")).Source = image;
            ((Image)Element("LargePreview")).Source = image;
            Show("NoImage", image == null);
            Show("SmallFallback", image == null);
        }

        Revision previewed;

        private void Inspect(Revision revision)
        {
            var content = new StackPanel { Margin = new Thickness(20) };
            content.Resources.MergedDictionaries.Add(root.Resources);
            var muted = (Brush)root.FindResource("Muted");
            var head = new DockPanel();
            head.Children.Add(new Border {
                CornerRadius = new CornerRadius(5), Background = (Brush)root.FindResource("Primary"),
                Padding = new Thickness(7,3,7,3), Margin = new Thickness(0,0,9,0),
                Child = new TextBlock { Text = revision.Code, FontWeight = FontWeights.Bold,
                    Foreground = (Brush)root.FindResource("OnPrimary") }
            });
            head.Children.Add(new TextBlock { Text = revision.Branch + "   ·   " + revision.Label,
                Foreground = muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            content.Children.Add(head);
            content.Children.Add(new TextBlock { Text = revision.Note, FontSize = 17, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, LineHeight = 25, Margin = new Thickness(0,10,0,4) });
            content.Children.Add(new TextBlock { Text = revision.CreatedUtc.ToLocalTime().ToString("yyyy/MM/dd   HH:mm:ss") +
                "   ·   " + Archive.Size(revision.Bytes), Foreground = muted, Margin = new Thickness(0,0,0,16) });
            var preview = Row.ImageFor(revision, 1024);
            if (preview != null)
            {
                var image = new Image { Source = preview, Stretch = Stretch.Uniform, MaxHeight = Math.Min(440, SystemParameters.WorkArea.Height * .50) };
                AutomationProperties.SetName(image, revision.Code + " 模型预览");
                content.Children.Add(new Border { CornerRadius = new CornerRadius(8), Child = image,
                    Background = (Brush)root.FindResource("Surface") });
            }
            else content.Children.Add(new TextBlock { Text = "此版本没有缩略图，可使用「独立打开」查看模型。", TextWrapping = TextWrapping.Wrap });
            content.Children.Add(new Button { Content = "关闭", IsCancel = true, Width = 94,
                Margin = new Thickness(0,16,0,0), HorizontalAlignment = HorizontalAlignment.Right });
            var window = new Window {
                Title = Brand.Caption(revision.Code + "  ·  版本预览"), Icon = Brand.Mark, Width = Math.Min(576, SystemParameters.WorkArea.Width * .9),
                FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"),
                MaxHeight = SystemParameters.WorkArea.Height * .9,
                Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = (Brush)root.FindResource("Paper"), Foreground = (Brush)root.FindResource("Ink"),
                ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize
            };
            var owner = Window.GetWindow(this);
            if (owner != null) window.Owner = owner;
            window.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) window.Close(); };
            window.ShowDialog();
        }
    }
}
