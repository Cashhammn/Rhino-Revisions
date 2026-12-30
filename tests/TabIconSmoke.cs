using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rhino;
using Rhino.Runtime.InProcess;
using Rhino.UI;

// Run with the panel in its own floating container and image + text tabs.
// Only count pixels from the host's tab strip, excluding the larger mark inside the panel.
internal static class TabIconSmoke
{
    internal static Func<int> WatchSize(object panel)
    {
        var view=(UserControl)panel;
        int count=0;
        view.SizeChanged+=delegate { count++; };
        return ()=>count;
    }
    // WindowStyle.Hidden can also hide the top-level Rhino dock host. In
    // that case check every visual in the tab up to the host, plus the
    // layout sizes and the rendered pixels. A hidden tab still fails.
    static bool VisibleInHost(FrameworkElement item)
    {
        if (item == null || !item.IsLoaded) return false;
        if (item.IsVisible) return true;
        var host = Window.GetWindow(item);
        if (host == null || host.Visibility != Visibility.Hidden) return false;
        for (DependencyObject p = item; p != null; p = VisualTreeHelper.GetParent(p))
        {
            if (p == host) return true;
            var element = p as UIElement;
            if (element != null && element.Visibility != Visibility.Visible) return false;
        }
        return false;
    }

    internal static void Compare(RhinoCore core,object panel,string folder)
    {
        VerifyInstalledFaces(panel.GetType().Assembly);
        var view = (UserControl)panel;
        var root = (Grid)view.Content;
        var select = panel.GetType().BaseType.GetMethod("SelectNumber",BindingFlags.Instance|BindingFlags.NonPublic);
        var selected = panel.GetType().BaseType.GetProperty("Selected",BindingFlags.Instance|BindingFlags.NonPublic);
        var actions = panel.GetType().GetMethod("ActionsFor",BindingFlags.Instance|BindingFlags.NonPublic);
        foreach (var number in new[]{2,3,5,6,7})
        {
            select.Invoke(view,new object[]{number});
            var target=selected.GetValue(view,null);
            var menu=(ContextMenu)actions.Invoke(view,new object[]{target,true});
            var remove=menu.Items.OfType<MenuItem>().Single(x=>x.Header.ToString().StartsWith("删除版本"));
            if(remove.IsEnabled!=(number==2)) throw new Exception("Unexpected delete availability for V0"+number);
        }
        Console.WriteLine("PASS installed delete menu, both work bases, branch origin and fork point protected");
        var editor = Window.GetWindow(view);
        var doc = RhinoDoc.ActiveDoc;
        var modified = doc.Modified;
        var count = doc.Objects.Count;
        select.Invoke(view,new object[]{5});
        Click(root,"Compare");
        select.Invoke(view,new object[]{7});
        view.UpdateLayout();
        var shot = new RenderTargetBitmap((int)view.ActualWidth,(int)view.ActualHeight,96,96,PixelFormats.Pbgra32);
        shot.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(shot));
        using (var file = File.Create(Path.Combine(folder,"InstalledPair.png"))) png.Save(file);
        Click(root,"StartCompare");
        Window window = null;
        for (int i=0; i<320 && window==null; i++)
        {
            Settle(core);
            System.Threading.Thread.Sleep(15);
            window = PresentationSource.CurrentSources.Cast<PresentationSource>().Select(x=>x.RootVisual)
                .OfType<Window>().FirstOrDefault(w=>w.Title.Contains("版本对比"));
        }
        if (window == null) throw new Exception("No comparison window");
        try
        {
            if (window.Title != "版本对比  ·  Rhino Revisions" || window.Icon == null) throw new Exception("Comparison title: " + window.Title);
            var controls = (StackPanel)window.Content;
            if (((TextBlock)controls.FindName("From")).Text != "A   V05" ||
                ((TextBlock)controls.FindName("To")).Text != "B   V07" || editor.WindowState != WindowState.Minimized)
                throw new Exception("Incorrect pair or editor not minimized");
            foreach (var key in new[] {"Added","Removed","Modified","Unchanged"})
            {
                var filter = (CheckBox)controls.FindName(key);
                Console.WriteLine(key + " " + filter.Tag);
                if (!filter.IsEnabled || (string)filter.Tag == "0") throw new Exception("No " + key + " in branch sample");
            }
            Click(controls,"Reverse");
            if (((TextBlock)controls.FindName("To")).Text != "B   V05") throw new Exception("Cannot reverse");
            Click(controls,"Exit");
        }
        finally { if (window.IsVisible) window.Close(); }
        Settle(core);
        if (editor.WindowState == WindowState.Minimized || modified != doc.Modified || doc.Objects.Count != count)
            throw new Exception("Changed document or failed to restore editor");
        Console.WriteLine("PASS installed cross-branch comparison and return to editor, original model unchanged");
    }

    static void VerifyInstalledFaces(Assembly assembly)
    {
        var type = assembly.GetType("RhinoTimeMachine.FaceComparison",true);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        using (var a = Rhino.Geometry.Brep.CreateFromBox(new Rhino.Geometry.BoundingBox(0,0,0,100,80,40)))
        using (var b = Rhino.Geometry.Brep.CreateFromBox(new Rhino.Geometry.BoundingBox(0,0,0,100,80,65)))
        {
            var diff = Activator.CreateInstance(type,flags,null,new object[]{a,b,.001},null);
            foreach (var key in new[]{"Before","After"})
            {
                var faces = (Array)type.GetField(key,flags).GetValue(diff);
                var kinds = faces.Cast<object>().Select(x=>x.ToString()).ToArray();
                if (kinds.Count(k=>k=="Modified") != 1 || kinds.Count(k=>k=="Unchanged") != 5)
                    throw new Exception("Installed face comparison failed for " + key);
            }
            Console.WriteLine("PASS installed face comparison: raised cap, one modified face and five unchanged faces");
        }
    }

    static void Click(FrameworkElement root,string key)
    {
        var button = (Button)root.FindName(key);
        if (!button.IsEnabled || !button.IsVisible) throw new Exception("Unavailable " + key);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    internal static void VerifyCompanion(object panel)
    {
        var view = (UserControl)panel;
        var host=Window.GetWindow(view);
        var root = (Grid)view.Content;
        var button = (Button)root.FindName("Branch");
        Console.WriteLine("Sidebar alongside tree: window {0}, panel {1}, content {2}, button {3}, own visibility {4}, size {5}",
            host == null ? "detached" : host.Visibility.ToString(),view.IsVisible,root.IsVisible,button.IsVisible,
            button.Visibility,button.RenderSize);
        if (VisibleInHost(view) && !VisibleInHost(button)) throw new Exception("Sidebar hid its branch action");
    }

    internal static void Capture(RhinoCore core, object panel, string path)
    {
        var view = (UserControl)panel;
        var root = (Grid)view.Content;
        if (!ApplicationCommands.Find.CanExecute(null,view)) throw new Exception("Find command not available");
        // Let the installed assembly present its asynchronous node previews.
        var graph=view.GetType().BaseType.GetField("Graph",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(view);
        var loading=graph.GetType().GetProperty("LoadingPhotos",BindingFlags.Instance|BindingFlags.NonPublic);
        // A live Rhino host may never reach DispatcherPriority.ApplicationIdle.
        // Pump its own events and allow a render after the final thumbnail arrives.
        var wait=System.Diagnostics.Stopwatch.StartNew();
        int ready=0;
        while (wait.ElapsedMilliseconds<3500 && ready<3)
        {
            core.DoEvents(); core.DoIdle();
            view.UpdateLayout();
            ready=(bool)loading.GetValue(graph,null) ? 0 : ready+1;
            System.Threading.Thread.Sleep(12);
        }
        view.UpdateLayout();
        Console.WriteLine("Viewport {0}, visible {1}, loaded {2}",view.RenderSize,view.IsVisible,view.IsLoaded);
        if (view.ActualWidth > 0 && view.ActualHeight > 0)
        {
            var frame = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth * 2), (int)Math.Ceiling(view.ActualHeight * 2),
                192, 192, PixelFormats.Pbgra32);
            frame.Render(view);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using (var file = File.Create(path)) encoder.Save(file);
        }
        var first = (Button)root.FindName("Branch");
        foreach (var name in new[] {"Branch","Restore","Open","CopyAs"})
        {
            var action = (Button)root.FindName(name);
            if (!VisibleInHost(action) || action.ActualWidth < 60 || action.RenderSize != first.RenderSize)
                throw new Exception("Installed action size: " + name + " " + action.RenderSize + " visible " + action.IsVisible +
                    " parent " + ((FrameworkElement)action.Parent).Visibility + " footer " + ((Border)root.FindName("Footer")).Visibility);
        }
        VerifyCanvas(view,root);
        Console.WriteLine("PASS installed {0} with four equal buttons {1}", view.RenderSize, first.RenderSize);
    }

    static void VerifyCanvas(UserControl view, Grid root)
    {
        var auto=(Border)root.FindName("AutoBar");
        var mark=(Image)root.FindName("HeaderMark");
        var tools=(Grid)root.FindName("Tools");
        var canvas=(Grid)root.FindName("MapHost");
        var scroll=(ScrollViewer)root.FindName("PaneScroll");
        if (scroll.ScrollableHeight>0)
        {
            scroll.ScrollToBottom();
            view.UpdateLayout();
            Console.WriteLine("Short pane scroll range: "+scroll.ScrollableHeight);
        }
        if (!VisibleInHost(auto) || Math.Abs(auto.TranslatePoint(new Point(0,auto.ActualHeight),view).Y-view.ActualHeight)>1 ||
            !VisibleInHost(mark) || mark.Source==null || ((SolidColorBrush)root.FindResource("Primary")).Color!=Color.FromRgb(32,108,254))
            throw new Exception("Incorrect auto-save footer, brand mark or accent");
        var toolTop=tools.TranslatePoint(new Point(),canvas).Y;
        if (!VisibleInHost(tools) || toolTop<40 || toolTop+tools.ActualHeight>canvas.ActualHeight-5)
            throw new Exception("Toolbar outside graph. Tool top "+toolTop+", height "+tools.ActualHeight+", canvas height "+canvas.ActualHeight+", scroll mode "+scroll.VerticalScrollBarVisibility);
        if (scroll.ScrollableHeight>0)
        {
            var center=tools.TranslatePoint(new Point(0,tools.ActualHeight/2),view);
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset+center.Y-view.ActualHeight/2);
            view.UpdateLayout();
        }
        var zoom=(Grid)root.FindName("ZoomCapsule");
        var plate=(Border)VisualTreeHelper.GetChild(zoom,0);
        var shadow=plate.Effect as System.Windows.Media.Effects.DropShadowEffect;
        Console.WriteLine("Capsule check: row {0}, zoom {1}, radius {2}, stroke {3}, resource {4}, shadow {5}",
            tools.RenderSize,plate.RenderSize,plate.CornerRadius.TopLeft,plate.BorderThickness.Top,plate.TryFindResource("CapsuleRadius"),
            shadow==null ? "none" : shadow.Opacity.ToString());
        if (shadow==null || Math.Abs(shadow.Opacity-.07)>.001 || shadow.ShadowDepth!=1 || tools.ActualHeight>30 ||
            Math.Abs(plate.CornerRadius.TopLeft*2+plate.BorderThickness.Top-plate.ActualHeight)>.001)
            throw new Exception("Incorrect zoom capsule radius, size or shadow");
        Console.WriteLine("PASS zoom capsule {0}, outer radius {1}, shadow {2:P0}",zoom.RenderSize,plate.ActualHeight/2,shadow.Opacity);
        if (view.IsVisible)
        {
            var reset=(Button)root.FindName("Reset");
            double left=zoom.TranslatePoint(new Point(zoom.ActualWidth,0),tools).X;
            double right=reset.TranslatePoint(new Point(),tools).X;
            var middle=tools.TranslatePoint(new Point((left+right)/2,tools.ActualHeight/2),view);
            if (!Object.ReferenceEquals(view.InputHitTest(middle),canvas.Children[0]))
                throw new Exception("Actual input hit test failed at toolbar gap");
            var previousFocus=Keyboard.FocusedElement;
            foreach (var key in new[]{"Minus","Percent","Plus","Reset","Fit","Locate"})
            {
                var button=(Button)root.FindName(key);
                var center=button.TranslatePoint(new Point(button.ActualWidth/2,button.ActualHeight/2),view);
                var hit=view.InputHitTest(center) as DependencyObject;
                if (hit==null || (hit!=button && !button.IsAncestorOf(hit))) throw new Exception("Hit test failed for "+key);
                if (!button.Focus()) throw new Exception("Cannot focus "+key);
                view.UpdateLayout();
                var line=(Border)button.Template.FindName("Plate",button);
                if (!button.IsKeyboardFocused || line.BorderThickness.Top!=2 ||
                    Math.Abs(2*line.CornerRadius.TopLeft+line.BorderThickness.Top-line.ActualHeight)>.001)
                    throw new Exception("Focus radius failed for "+key);
            }
            if (previousFocus!=null) Keyboard.Focus(previousFocus);
            else Keyboard.ClearFocus();
            Console.WriteLine("PASS semicircular focus outlines on all six canvas buttons");
            Console.WriteLine("PASS Rhino input reaches all six floating tools and the graph between them");
        }
        if (scroll.ScrollableHeight>0) { scroll.ScrollToTop(); view.UpdateLayout(); }
        Console.WriteLine("PASS installed blue branch mark, canvas tools and automatic archive at bottom");
    }

    internal static void Verify(RhinoCore core, Guid panelId, string folder)
    {
        foreach (string state in new[] { "first", "reopened" })
        {
            if (state == "reopened")
            {
                var before=Panels.GetPanel(panelId,RhinoDoc.ActiveDoc) as FrameworkElement;
                Panels.ClosePanel(panelId);
                // In the hidden host IsPanelVisible can be false even before
                // the old floating window's deferred detach has completed.
                var closing=System.Diagnostics.Stopwatch.StartNew();
                do
                {
                    Settle(core);
                    if (before==null || !before.IsLoaded) break;
                    System.Threading.Thread.Sleep(15);
                } while (closing.ElapsedMilliseconds<1500);
                if (Panels.IsPanelVisible(panelId)) throw new Exception("Panel did not close");
                if (!RhinoApp.RunScript("_RhinoRevisions", false)) throw new Exception("Could not reopen panel");
            }
            // Rhino posts creation and layout of a floating host to the dispatcher.
            // Wait for that exact panel to be attached, visible and measured.
            var wait=System.Diagnostics.Stopwatch.StartNew();
            FrameworkElement view;
            do
            {
                Settle(core);
                var candidates=Panels.GetPanels(panelId,RhinoDoc.ActiveDoc);
                view=candidates==null ? null : candidates.OfType<FrameworkElement>().FirstOrDefault(VisibleInHost);
                if(view==null) view=Panels.GetPanel(panelId,RhinoDoc.ActiveDoc) as FrameworkElement;
                if (VisibleInHost(view) && view.ActualHeight>0 && view.ActualWidth>0) break;
                if (wait.ElapsedMilliseconds>6500)
                {
                    var owner=view==null ? null : Window.GetWindow(view);
                    throw new Exception(state+" panel not ready, "+(view==null ? "no instance" :
                        "loaded "+view.IsLoaded+" visibility "+view.Visibility+" host "+
                        (owner==null ? "none" : owner.Visibility.ToString())+" size "+view.RenderSize));
                }
                System.Threading.Thread.Sleep(15);
            } while(true);
            Console.WriteLine("Ready: {0} panel after {1} ms",state,wait.ElapsedMilliseconds);
            var header = view;
            while (header != null && header.ActualHeight < view.ActualHeight + 10)
                header = VisualTreeHelper.GetParent(header) as FrameworkElement;
            if (header == null) throw new Exception("No host tab strip");
            header.UpdateLayout();
            int height = (int)Math.Floor(view.TranslatePoint(new Point(), header).Y * 2);
            if (height < 20 || height > 180) throw new Exception("Expected a floating panel with its tab above it");
            int width = (int)(Math.Min(header.ActualWidth, 210) * 2);
            var bitmap = new RenderTargetBitmap(width, height, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(header);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(Path.Combine(folder, "tab-" + state + ".png"))) png.Save(file);
            if (state == "first")
            {
                var full = new RenderTargetBitmap((int)Math.Ceiling(header.ActualWidth),
                    (int)Math.Ceiling(header.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                full.Render(header);
                var preview = new PngBitmapEncoder();
                preview.Frames.Add(BitmapFrame.Create(full));
                using (var file = File.Create(Path.Combine(folder, "BrandedPanel.png"))) preview.Save(file);
            }

            byte[] pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            int blue = 0;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < Math.Min(width, 100); x++)
            {
                int i = (y*width+x)*4;
                int b = pixels[i], g = pixels[i+1], r = pixels[i+2];
                if (b > 205 && g > 65 && b-g > 75 && g-r > 36) blue++;
            }
            if (blue < 100) throw new Exception("Missing blue branch mark on " + state + " Rhino tab");
            Console.WriteLine("PASS {0} Rhino tab contains {1} blue icon pixels", state, blue);
        }
    }

    static void Settle(RhinoCore core)
    {
        for (int i = 0; i < 10; i++) { core.DoEvents(); core.DoIdle(); }
    }
}
