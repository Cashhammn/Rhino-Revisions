using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RhinoTimeMachine;

internal static class ViewSmoke
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            string path = Path.GetFullPath(args[0]);
            var sample = new Archive(Path.Combine(path, "折臂台灯.3dm"), path);
            if(sample.Read().Count > 4) RenderTree(sample, Path.GetFullPath(args[1]));
            else Render(sample, Path.GetFullPath(args[1]));
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine("View test failed: " + ex.Message);
            return 1;
        }
    }

    internal static void RenderTree(Archive sample, string workDir)
    {
        var panel = new HistoryView();
        var rows = sample.Read();
        CheckFloatingSize(sample,rows);
        // A docked panel initially has an empty graph. The document can arrive
        // after the outer control has already received its final dimensions.
        Layout(panel,269,363);
        panel.ShowProject(sample.Model, rows, false, true);
        var controls=(Grid)((Grid)panel.Content).FindName("Tools");
        if (!controls.Resources.Contains("CapsuleRadius")) throw new Exception("Missing first-frame radius");
        Shot(panel,workDir,"FirstUse",269,363);
        if (panel.Graph.Zoom>=1 || panel.Graph.Hit(panel.Graph.Screen(panel.Graph.Nodes[4].Center))==null)
            throw new Exception("Unframed first view");
        if (panel.Selected.Number != 5 || panel.Graph.Current != 5 || panel.Graph.Nodes.Count != 7) throw new Exception("Wrong current branch");
        Shot(panel,workDir,"TreePanel",340,800);
        Shot(panel,workDir,"Reopened",269,363);
        panel.Message("已保存 · V05");
        Shot(panel,workDir,"ReopenedStatus",269,363);
        if (panel.Graph.ViewHeight < 40 || panel.Graph.Screen(panel.Graph.Nodes[4].Rect.BottomRight).Y>panel.Graph.ViewHeight)
            throw new Exception("Current card hidden behind toolbar in a short floating pane");
        panel.Message("");
        CheckTinyPane(panel,workDir,269,299);
        CheckTinyPane(panel,workDir,232,266);
        CheckTinyPane(panel,workDir,532,310);
        Shot(panel,workDir,"Floating",531,728);
        CheckNavigation(panel);
        foreach (var node in panel.Graph.Nodes)
        {
            var graphView = panel.Graph;
            var top = graphView.Screen(node.Rect.TopLeft);
            var bottom = graphView.Screen(node.Rect.BottomRight);
            if (top.X < 4 || top.Y < 4 || bottom.X > graphView.ActualWidth-4 || bottom.Y > graphView.ViewHeight-4)
                throw new Exception("Clipped node in floating panel: " + node.Item.Code);
        }
        CheckTheme(panel);
        // Exercise both sides of the icon-only, labelled and two-column layouts.
        foreach (int width in new[] { 220,243,244,325,326,367,368,689,690,856 })
        {
            Layout(panel,width,728);
            CheckTools(panel);
        }
        Layout(panel,531,728);
        Console.WriteLine("PASS canvas breakpoints and footer from 220 to 856 DIP");
        Click(panel,"Compare");
        var start = (Button)((Grid)panel.Content).FindName("StartCompare");
        if (start.IsEnabled || panel.Baseline.Number != 5) throw new Exception("Same version compare enabled");
        panel.SelectNumber(7);
        Shot(panel,workDir,"CompareTree",531,728);
        panel.DisplayList(true);
        Shot(panel,workDir,"CompareList",340,800);
        panel.Search.Text = "桌夹";
        if (panel.Baseline.Number != 5 || panel.Selected.Number != 7) throw new Exception("Lost pinned baseline");
        Click(panel,"SwapPair");
        bool pair = false;
        panel.CompareRequested += (a,b) => pair = a.Number == 7 && b.Number == 5;
        Click(panel,"StartCompare");
        Click(panel,"CancelCompare");
        if (!pair || panel.Baseline != null || panel.Graph.CompareBase != 0) throw new Exception("Pair swap / cancel");
        panel.DisplayList(false);
        Console.WriteLine("PASS cross-branch pair selection, filter, swap and cancel");
        if (!ApplicationCommands.Find.CanExecute(null,panel.Graph)) throw new Exception("Search command not available");
        panel.SelectNumber(3);
        if (panel.Restore.Content.ToString() != "恢复 V03") throw new Exception("Wrong same branch controls");
        Shot(panel,workDir,"Compact",233,456);
        CheckNavigation(panel);
        panel.SelectNumber(3);
        Shot(panel,workDir,"Buttons",470,520);
        panel.SelectNumber(6);
        if (panel.Restore.Content.ToString() != "切换分支" || panel.Graph.Selection != 6) throw new Exception("Wrong other branch controls");
        panel.DisplayList(true);
        Shot(panel,workDir,"List",350,800);
        panel.DisplayList(false);
        var branch = sample.Resolve("桌夹款");
        panel.ShowProject(branch.Model,rows,false,true,branch.Branch,branch.Project);
        panel.Search.Text = "桌夹";
        if (panel.Timeline.Items.Count != 2 || panel.Selected.Number != 7) throw new Exception("Branch search");
        Shot(panel,workDir,"Search",305,560);
        Click(panel,"SearchCount");
        if (panel.Selected.Number != 6 || panel.Graph.Current != 7) throw new Exception("Next match changed current tip");
        Click(panel,"ClearSearch");
        if (panel.Search.Text != "" || panel.Timeline.Items.Count != 7) throw new Exception("Clear search");
        Shot(panel,workDir,"TreeLight",1024,740);
        Click(panel,"ParentLink");
        Click(panel,"ParentLink");
        if (panel.Selected.Number != 3 || panel.ActiveLine != branch.Branch || panel.Graph.Current != 7 ||
            panel.Restore.Content.ToString() != "切换分支") throw new Exception("Parent navigation changed working branch");
        Shot(panel,workDir,"FromV03",1120,790);
        panel.SelectNumber(7);
        CheckMenu(panel);
        panel.DarkTheme();
        panel.Expand.Visibility = Visibility.Collapsed;
        panel.DisplayList(true);
        Shot(panel,workDir,"ListWide",1080,748);
        Shot(panel,workDir,"ListNarrow",236,692);
        panel.DisplayList(false);
        Shot(panel,workDir,"Tree",1024,740);
        CheckTheme(panel);
        Shot(panel,workDir,"Desktop",1120,790);
        panel.SelectNumber(5);
        Click(panel,"Compare");
        panel.SelectNumber(7);
        Shot(panel,workDir,"DesktopPair",1120,790);
        Click(panel,"CancelCompare");
        CheckNavigation(panel);
        CheckMenu(panel);
        var graph = panel.Graph;
        foreach (var node in graph.Nodes)
        {
            if (node.Item.Number == 6 && (node.Parent.Item.Number != 3 || node.Depth != 3)) throw new Exception("Lost branch edge");
            if (graph.Hit(graph.Screen(node.Center)) != node) throw new Exception("Graph hit test");
            foreach (var other in graph.Nodes)
                if (node != other && node.Rect.IntersectsWith(other.Rect)) throw new Exception("Overlapping version nodes");
        }
        var anchor = graph.Nodes[4];
        var center = graph.Screen(anchor.Center);
        graph.Magnify(1.3, center);
        if(graph.Hit(center) != anchor) throw new Exception("Zoom hit test");
        graph.Reset();
        Click(panel,"Locate");
        if (panel.Selected.Number != 7) throw new Exception("Locate working branch");
        panel.Message("正在保存…");
        panel.SetBusy(true);
        if (panel.Save.IsEnabled || panel.Restore.IsEnabled || panel.Branch.IsEnabled) throw new Exception("Busy actions");
        Shot(panel,workDir,"Short",706,465);
        panel.SetBusy(false);
        panel.Message("");
        var example = new Revision { Number=1234, FilePath=Path.Combine(workDir,"missing","test.3dm"),
            Note=new string('长',160), Branch="长名称的分支"+new string('例',28), CreatedUtc=DateTime.UtcNow };
        panel.ShowProject(Path.Combine(workDir,new string('设',45)+".3dm"),new[] {example},false,true,example.Branch);
        Shot(panel,workDir,"Long",1440,900);
        Shot(panel,workDir,"CompactLong",232,615);
        Console.WriteLine("PASS branch graph, active vs selected, hit testing, search, zoom and list");
    }

    static void Click(HistoryView view,string name)
    {
        var action=(Button)((Grid)view.Content).FindName(name);
        if(!action.IsEnabled || action.Visibility!=Visibility.Visible) throw new Exception("Unavailable "+name);
        action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static void CheckTheme(HistoryView view)
    {
        var root=(Grid)view.Content;
        var blue=((SolidColorBrush)root.FindResource("Primary")).Color;
        if(blue!=Color.FromRgb(32,108,254) || ((Image)root.FindName("HeaderMark")).Source!=Brand.Mark ||
            ((Image)root.FindName("EmptyMark")).Source!=Brand.Mark) throw new Exception("Wrong accent or branch mark");
        foreach (var name in new[] {"Refresh","Manage","Note","Search","Automatic","Reset","Fit","Locate","Expand","Plus","Minus","PreviewButton"})
            if(String.IsNullOrWhiteSpace(AutomationProperties.GetName((UIElement)root.FindName(name))))
                throw new Exception("Missing accessible label: "+name);
        foreach (var pair in new[]{"Ink Paper","Muted Paper","Muted Surface","Muted Hover","Accent Tint","OnPrimary Primary","Warning Paper"})
        {
            var roles=pair.Split(' ');
            double a=Luminance(((SolidColorBrush)root.FindResource(roles[0])).Color);
            double b=Luminance(((SolidColorBrush)root.FindResource(roles[1])).Color);
            if ((Math.Max(a,b)+.05)/(Math.Min(a,b)+.05) < 4.5) throw new Exception("Insufficient contrast: "+pair);
        }
        Console.WriteLine("PASS action names and text contrast at least 4.5");
    }

    static void CheckNavigation(HistoryView panel)
    {
        var graph=panel.Graph;
        Click(panel,"Fit");
        foreach(var node in graph.Nodes)
        {
            var end=graph.Screen(node.Rect.BottomRight);
            if(graph.Screen(node.Rect.TopLeft).Y < 4 || end.Y > graph.ViewHeight-4)
                throw new Exception("Fit covered by floating controls");
        }
        double fit=graph.Zoom;
        Click(panel,"Plus");
        if(graph.Zoom<=fit) throw new Exception("Zoom in failed");
        Click(panel,"Minus");
        if(Math.Abs(graph.Zoom-fit)>.001) throw new Exception("Zoom out failed");
        Click(panel,"Percent");
        if(Math.Abs(graph.Zoom-1)>.001) throw new Exception("1:1 failed");
        Click(panel,"Locate");
        if(graph.Selection!=graph.Current) throw new Exception("Locate selected wrong node");
        var current=graph.Hit(new Point(graph.ActualWidth/2,graph.ViewHeight/2));
        if(current==null || current.Item.Number!=graph.Current || graph.Screen(current.Rect.TopLeft).X < 4 ||
            graph.Screen(current.Rect.BottomRight).Y > graph.ViewHeight-4) throw new Exception("Locate clipped at "+panel.RenderSize);
        Click(panel,"Reset");
        if(Math.Abs(graph.Zoom-fit)>.001) throw new Exception("Reset did not fit");
        Console.WriteLine("PASS Fit, zoom, 1:1, Locate and Reset at "+panel.RenderSize);
    }

    static Rect Bounds(FrameworkElement element, FrameworkElement host)
    {
        return new Rect(element.TranslatePoint(new Point(),host),element.RenderSize);
    }

    // Unlike normal mouse dispatch, raw visual hit tests visit the retained
    // visuals of a collapsed ListBox. Filter those even in an off-screen host.
    static DependencyObject Hit(HistoryView view, Point point)
    {
        DependencyObject target=null;
        VisualTreeHelper.HitTest(view, visual => {
            var ui=visual as UIElement;
            return ui!=null && (ui.Visibility!=Visibility.Visible || !ui.IsHitTestVisible) ?
                HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue;
        }, hit => {
            target=hit.VisualHit;
            return HitTestResultBehavior.Stop;
        },new PointHitTestParameters(point));
        return target;
    }

    static void CheckTools(HistoryView view)
    {
        var root=(Grid)view.Content;
        var bar=(Border)root.FindName("AutoBar");
        var tools=(Grid)root.FindName("Tools");
        if (view.Note.IsEnabled && bar.Visibility!=Visibility.Visible) throw new Exception("Auto bar missing");
        if (bar.Visibility==Visibility.Visible)
        {
            var bounds=Bounds(bar,view);
            var footer=(Border)root.FindName("Footer");
            if(Math.Abs(bounds.Bottom-view.ActualHeight)>1 || !bounds.Contains(Bounds(view.Automatic,view)) ||
                (footer.Visibility==Visibility.Visible && Bounds(footer,view).Bottom > bounds.Top+1))
                throw new Exception("Automatic archive not at bottom of "+view.RenderSize);
        }
        if(view.Timeline.Visibility==Visibility.Visible || view.Timeline.Items.Count==0)
        {
            if(tools.Visibility!=Visibility.Collapsed) throw new Exception("Canvas tools shown outside graph");
            return;
        }
        var graph=view.Graph;
        var row=Bounds(tools,graph);
        if (tools.Visibility!=Visibility.Visible || Math.Abs(row.Top-graph.ViewHeight)>1 ||
            row.Bottom>graph.ActualHeight-5 || row.Top<0 || row.Left<5 || row.Right>graph.ActualWidth-5)
            throw new Exception("Tool placement at "+view.RenderSize+" "+row);
        double previous=0;
        foreach (var name in new[]{"ZoomCapsule","Reset","Fit","Locate"})
        {
            var item=(FrameworkElement)root.FindName(name);
            var pill=Bounds(item,graph);
            if (pill.Left<previous+2 || pill.Right>row.Right+1 || Math.Abs(pill.Height-row.Height)>1)
                throw new Exception("Capsules overlap at "+view.RenderSize+" "+name);
            if(name=="Reset")
            {
                var gap=graph.TranslatePoint(new Point((pill.Left+previous)/2,row.Top+row.Height/2),view);
                if(Hit(view,gap)!=graph) throw new Exception("Pan blocked at "+gap+" in "+view.RenderSize);
            }
            previous=pill.Right;
        }
        foreach (var name in new[]{"Minus","Percent","Plus","Reset","Fit","Locate"})
        {
            var item=(Button)root.FindName(name);
            var hit=Hit(view,item.TranslatePoint(new Point(item.ActualWidth/2,item.ActualHeight/2),view));
            if(hit==null || (hit!=item && !item.IsAncestorOf(hit)))
                throw new Exception("Unable to hit "+name+" at "+view.RenderSize);
        }
    }

    static double Luminance(Color c)
    {
        Func<double,double> linear = n => n <= .04045 ? n/12.92 : Math.Pow((n+.055)/1.055,2.4);
        return .2126*linear(c.R/255.0)+.7152*linear(c.G/255.0)+.0722*linear(c.B/255.0);
    }

    internal static void Render(Archive sample, string workDir)
    {
        var panel = new HistoryView();
        var rows = sample.Read();
        panel.ShowProject(sample.Model, rows, true, true);
        if (rows.Count != 4 || panel.Selected.Number != 4) throw new Exception("Selection");
        panel.Search.Text = "V03";
        if (panel.Selected.Number != 3 || panel.Timeline.Items.Count != 1) throw new Exception("Version search");
        panel.Search.Text = "直臂";
        if (panel.Selected.Number != 1) throw new Exception("Note search");
        panel.Search.Text = "不存在";
        if (panel.Restore.IsEnabled || panel.Branch.IsEnabled || panel.Open.IsEnabled) throw new Exception("Empty results");
        Shot(panel, workDir, "NoResults", 375, 624);
        panel.Search.Clear();
        Shot(panel, workDir, "Reference", 532, 832);
        Shot(panel, workDir, "Panel", 323, 582);
        Shot(panel, workDir, "Narrow", 232, 450);
        panel.DarkTheme();
        Shot(panel, workDir, "Dark", 323, 582);
        Shot(panel, workDir, "DarkReference", 532, 832);
        panel.ShowProject(sample.Model, new Revision[0], false, false);
        Shot(panel, workDir, "First", 374, 516);
        panel.ShowProject(null, new Revision[0], false, false);
        if (panel.Save.IsEnabled || panel.Automatic.IsEnabled) throw new Exception("No project");
        Shot(panel, workDir, "Empty", 255, 480);
        var title = (TextBlock)((Grid)panel.Content).FindName("Project");
        if ((string)title.ToolTip != "Rhino Revisions" ||
            AutomationProperties.GetName(panel) != (string)title.ToolTip) throw new Exception("Missing plugin name");
        Shot(panel, workDir, "EmptySlim", 232, 450);
        if (title.Text != "Rhino Revisions" || ((TextBlock)((Grid)panel.Content).FindName("Summary")).Text != "未保存模型")
            throw new Exception("Narrow plugin name");
        Shot(panel, workDir, "EmptyMid", 320, 500);
        if (title.Text != "Rhino Revisions") throw new Exception("Compact plugin name");
        Shot(panel, workDir, "EmptyWide", 531, 480);
        if (title.Text != (string)title.ToolTip) throw new Exception("Wide plugin name");
        panel.ShowProject(sample.Model,rows,false,true);
        if (title.Text != Path.GetFileName(sample.Model)) throw new Exception("Document title lost after opening");
        Console.WriteLine("PASS responsive product name and model title");
        Console.WriteLine("PASS WPF panel, selection, version and note search, disabled states, themes");
    }

    static void CheckMenu(HistoryView view)
    {
        var menu = view.MenuFor(view.SwitchBranch, PlacementMode.Bottom);
        var action = new MenuItem { Header = "从所选版本新建分支…" };
        menu.Items.Add(new MenuItem { Header = "当前   主线", IsEnabled = false });
        menu.Items.Add(new Separator());
        menu.Items.Add(action);
        menu.Measure(new Size(350, 300));
        menu.Arrange(new Rect(menu.DesiredSize));
        menu.UpdateLayout();
        if (action.ActualHeight <= 0 || action.Foreground != view.SwitchBranch.FindResource("Ink"))
            throw new Exception("Branch menu layout or theme");
    }

    static void CheckActions(HistoryView view)
    {
        if (view.Baseline != null)
        {
            var start = (Button)((Grid)view.Content).FindName("StartCompare");
            if (!start.IsEnabled || start.ActualWidth < 88 || start.TranslatePoint(new Point(0,start.ActualHeight),view).Y > view.Height)
                throw new Exception("Comparison tray layout");
            return;
        }
        if (view.Graph.Nodes.Count == 0) {
            if (view.Branch.IsEnabled || view.Restore.IsEnabled || view.CopyAs.IsEnabled || view.Open.IsEnabled)
                throw new Exception("Empty history actions enabled");
            return;
        }
        var buttons = new[] { view.Branch, view.Restore, view.Open, view.CopyAs };
        Point origin = view.Branch.TranslatePoint(new Point(), view);
        double width = view.Branch.ActualWidth;
        for (int i = 0; i < buttons.Length; i++)
        {
            var button = buttons[i];
            Point p = button.TranslatePoint(new Point(), view);
            if (button.Visibility != Visibility.Visible || width <= 0 ||
                Math.Abs(button.ActualWidth - width) > .01 || Math.Abs(button.ActualHeight - 34) > .01 ||
                Math.Abs(p.X - origin.X - (i % 2) * (width + 8)) > .01 ||
                Math.Abs(p.Y - origin.Y - (i / 2) * 42) > .01 ||
                p.X < 0 || p.Y < 0 || p.X + width > view.ActualWidth || p.Y + button.ActualHeight > view.ActualHeight)
                throw new Exception("Invalid action layout at " + view.RenderSize + " for " + button.Name + " at " + p + " size " + button.RenderSize);
        }
        Console.WriteLine("PASS {0} four equal buttons {1}, 8 DIP gaps", view.RenderSize, view.Branch.RenderSize);
    }

    static void Layout(HistoryView view, int w, int h)
    {
        view.Width = w;
        view.Height = h;
        view.Measure(new Size(w,h));
        view.Arrange(new Rect(0,0,w,h));
        view.UpdateLayout();
    }

    static void CheckFloatingSize(Archive sample,System.Collections.Generic.IList<Revision> rows)
    {
        var view=new HistoryView();
        view.ShowProject(sample.Model,rows,false,true);
        // The Rhino floating host can adopt the pane's desired height after
        // every measure. Check convergence without fixing the control height.
        var constraint=new Size(269,double.PositiveInfinity);
        double previous=0;
        for (int i=0;i<8;i++)
        {
            view.Measure(constraint);
            double height=view.DesiredSize.Height;
            view.Arrange(new Rect(0,0,269,height));
            view.UpdateLayout();
            // The 363 DIP minimum rounds to the nearest screen pixel.
            if (i>=3 && (height<362.5 || Math.Abs(height-previous)>.1))
                throw new Exception("Unstable floating panel height "+previous+" -> "+height);
            previous=height;
        }
        if (view.Graph.ViewHeight<50) throw new Exception("Floating host collapsed the canvas");
        Console.WriteLine("PASS floating host converges at "+view.RenderSize);
    }

    static void CheckTinyPane(HistoryView view,string folder,int w,int h)
    {
        Layout(view,w,h);
        var scroll=(ScrollViewer)((Grid)view.Content).FindName("PaneScroll");
        if (view.Graph.ViewHeight<50 || scroll.ScrollableHeight<=0) throw new Exception("No space for graph in "+view.RenderSize);
        foreach(bool down in new[]{false,true})
        {
            if (down) scroll.ScrollToBottom(); else scroll.ScrollToTop();
            view.UpdateLayout();
            var frame=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
            frame.Render(view);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(frame));
            using(var f=File.Create(Path.Combine(folder,"Tiny-"+w+(down?"-bottom":"-top")+".png"))) png.Save(f);
            if (down) { CheckTools(view); CheckActions(view); }
        }
        Console.WriteLine("PASS very short pane keeps a visible card and scrolls to all actions at "+view.RenderSize);
    }

    static void CheckCapsule(Border plate, bool raised)
    {
        var shadow=plate.Effect as System.Windows.Media.Effects.DropShadowEffect;
        if (raised && (shadow==null || shadow.Opacity>.08 || shadow.ShadowDepth>1))
            throw new Exception("Unexpected canvas shadow");
        if (!raised && shadow!=null) throw new Exception("Separate shadow on a zoom segment");
        if (plate.ActualHeight>30 || plate.ActualHeight<24 || plate.ActualWidth<plate.ActualHeight)
            throw new Exception("Invalid capsule size "+plate.RenderSize);
        // Check the paths actually drawn by WPF. An oversized CornerRadius
        // can silently produce an ellipse when only one axis is clamped.
        int paths=0;
        var drawing=VisualTreeHelper.GetDrawing(plate);
        foreach (var child in drawing.Children)
        {
            var gd=child as GeometryDrawing;
            var shape=gd==null?null:gd.Geometry as RectangleGeometry;
            if (shape==null || Math.Abs(shape.RadiusX-shape.RadiusY)>.001 ||
                Math.Abs(shape.RadiusX*2-shape.Rect.Height)>.001)
                throw new Exception("Non-circular end cap in "+plate.RenderSize);
            paths++;
        }
        if(paths==0) throw new Exception("No pill geometry");
    }

    static void CaptureTools(HistoryView view, string folder, string name)
    {
        var root=(Grid)view.Content;
        var tool=(Grid)root.FindName("Tools");
        var zoom=(Grid)root.FindName("ZoomCapsule");
        CheckCapsule((Border)VisualTreeHelper.GetChild(zoom,0),true);
        foreach(var key in new[]{"Minus","Percent","Plus","Reset","Fit","Locate"})
        {
            var button=(Button)root.FindName(key);
            CheckCapsule((Border)button.Template.FindName("Plate",button),!zoom.IsAncestorOf(button));
        }
        Console.WriteLine("PASS circular end caps, lighter shadow and button sizes at "+view.RenderSize);
        const double scale=1.25;
        var frame = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth*scale),
            (int)Math.Ceiling(view.ActualHeight*scale),96*scale,96*scale,PixelFormats.Pbgra32);
        frame.Render(view);
        double pad=Math.Min(10,tool.Margin.Bottom);
        int bottom=(int)Math.Ceiling((Bounds(tool,view).Bottom+pad)*scale);
        int top=(int)Math.Floor((Bounds(tool,view).Top-pad)*scale);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(new CroppedBitmap(frame,new Int32Rect(0,top,frame.PixelWidth,bottom-top))));
        using (var stream=File.Create(Path.Combine(folder,name+"-tools.png"))) png.Save(stream);
    }

    internal static void Shot(HistoryView view, string folder, string name, int w, int h)
    {
        Layout(view,w,h);
        // Allow background preview decodes to finish before recording the board.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (view.Graph.LoadingPhotos && watch.ElapsedMilliseconds < 6000)
        {
            System.Threading.Thread.Sleep(10);
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {}));
            view.UpdateLayout();
        }
        if (view.Graph.LoadingPhotos) throw new Exception("Thumbnails failed to finish");
        CheckActions(view);
        var screen = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        screen.Render(view);
        CheckTools(view);
        if (name=="Reference" || name=="DarkReference" || name=="Narrow" || name=="TreePanel" || name=="FirstUse")
            CaptureTools(view,folder,name);
        var low = new PngBitmapEncoder();
        low.Frames.Add(BitmapFrame.Create(screen));
        using (var stream = File.Create(Path.Combine(folder, name + "-1x.png"))) low.Save(stream);
        var bmp = new RenderTargetBitmap(w * 2, h * 2, 192, 192, PixelFormats.Pbgra32);
        bmp.Render(view);
        BitmapSource output = bmp;
        if (name == "Buttons")
        {
            int top = (int)Math.Round(view.Branch.TranslatePoint(new Point(),view).Y * 2) - 18;
            output = new CroppedBitmap(bmp, new Int32Rect(0, top, bmp.PixelWidth, bmp.PixelHeight - top));
        }
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(output));
        using (var stream = File.Create(Path.Combine(folder, name + ".png"))) png.Save(stream);
    }
}
