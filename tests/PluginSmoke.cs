using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rhino;
using Rhino.Geometry;
using Rhino.FileIO;
using RhinoTimeMachine;

public static class PluginSmoke
{
    public static void Run(RhinoDoc doc, string workDir)
    {
        var path = Path.Combine(workDir, "试验 模型.3dm");
        var store = new Archive(path, workDir);
        doc.Objects.AddSphere(new Sphere(Point3d.Origin, 12));
        if (!doc.Write3dmFile(path, new FileWriteOptions())) throw new Exception("Write3dmFile failed");
        ModelOps.Validate(path);
        Revision first;
        using (var f = Archive.OpenSaved(path))
            first = store.Save(f, Kind.Manual, "球体", null);
        doc.Objects.AddLine(new Point3d(1, 2, 3), new Point3d(10, 20, 30));
        if (!doc.Write3dmFile(path, new FileWriteOptions())) throw new Exception("Write3dmFile failed for V2");
        string copy = Path.Combine(workDir, "方案 B.3dm");
        Archive.Extract(first, copy);
        AssertCount(copy, 1);
        AssertCount(path, 2);
        Console.WriteLine("PASS real 3dm round trip, open and verify, separate branch");
        string live = Path.Combine(workDir, "测试工作文件.3dm");
        File.Copy(path, live);
        store = new Archive(live, workDir);
        using (var f = Archive.OpenSaved(first.FilePath)) first = store.Save(f, Kind.Manual, "球体", null);
        Revision second;
        using (var f = Archive.OpenSaved(live)) second = store.Save(f,Kind.Manual,"添加直线", null);
        path = live;
        bool already;
        var current = RhinoDoc.Open(path, out already);
        Console.WriteLine("Open: already={0} current={1} headless={2} active={3} source={4}", already,
            current == null ? "null" : current.Path, current != null && current.IsHeadless,
            RhinoDoc.ActiveDoc == null ? "null" : RhinoDoc.ActiveDoc.Path, doc.Path);
        if (current == null || already || current.IsHeadless) throw new Exception("No interactive doc in host");
        current.Objects.AddPoint(new Point3d(23, 41, 12));
        current.Modified = true;
        Revision back = ModelOps.Restore(current, store, first);
        AssertCount(path, 1);
        var list = store.Read();
        if (list.Count != 2 || list.Any(x=>x.Type!=Kind.Manual) || store.Tip(list).Number!=1 ||
            !Archive.Same(path, RhinoDoc.ActiveDoc.Path)) throw new Exception("Archive or active doc mismatch");
        var backup=store.RecoveryCopy();
        AssertCount(backup.FilePath, 3);
        AssertCount(back.FilePath, 1);
        var view=new TimePanel();
        view.ShowProject(path,list,false,true);
        if (view.Selected.Number!=1 || view.Graph.Current!=1 ||
            ((TextBlock)((Grid)view.Content).FindName("TipCode")).Text!="V01" ||
            ((Row)view.Timeline.SelectedItem).Newest!="当前") throw new Exception("Wrong return marker");
        view.SelectNumber(2);
        if (!view.ActionsFor(view.Selected,true).Items.OfType<MenuItem>().Any(x=>x.Header.ToString().Contains("删除版本 V02") && x.IsEnabled))
            throw new Exception("Delete missing from selected node");
        view.DisplayList(true);
        view.SelectNumber(1);
        if (!view.ActionsFor(view.Selected,true).Items.OfType<MenuItem>().Any(x=>x.Header.ToString().Contains("当前版本") && !x.IsEnabled))
            throw new Exception("Current version not protected in list");
        Console.WriteLine("PASS V02 to V01 without new nodes, current marker, protected edits and context actions");
        ModelOps.Restore(RhinoDoc.ActiveDoc, store, second);
        AssertCount(path,2);
        ModelOps.Restore(RhinoDoc.ActiveDoc,store,first);
        AssertCount(path,1);
        store=new Archive(path,workDir);
        if (store.Read().Count!=2 || store.Tip(store.Read()).Number!=1 ||
            !Archive.Same(backup.FilePath,store.RecoveryCopy().FilePath)) throw new Exception("Repeated restore lost state");
        store.Trash(second);
        try { ModelOps.Restore(RhinoDoc.ActiveDoc,store,second); throw new Exception("Allowed deleted revision"); }
        catch(IOException) {}
        AssertCount(path,1);
        store.Undelete(store.Recycled().Single());
        if(store.Tip(store.Read()).Number!=1) throw new Exception("Undelete changed the base");
        string recovered=Path.Combine(workDir,"找回恢复前的进度.3dm");
        Archive.Extract(backup,recovered);
        AssertCount(recovered,3);
        if (!ModelOps.SaveAsActive(RhinoDoc.Open(recovered,out already),path)) throw new Exception("Could not reopen backup copy");
        AssertCount(path, 3);
        using (var f=Archive.OpenSaved(path)) store.Save(f,Kind.Manual,"找回进度",null);
        if (store.Read().First().Parent!=1 || store.Read().First().Number!=3) throw new Exception("New version did not continue from V01");
        Console.WriteLine("PASS repeated restore, recover unarchived design, delete/undelete and V01 to V03 with V02 retained");
        Console.WriteLine("Rhino.exe folder: " + RhinoApp.GetExecutableDirectory().FullName);
        using (var ico = Brand.MakeIcon()) Console.WriteLine("Icon: " + ico.Size);
        var panel = new TimePanel();
        if (panel.Content == null) throw new Exception("No dock panel content.");
        var saved = RhinoDoc.ActiveDoc;
        var autos = new Archive(path, Path.Combine(workDir, "auto"));
        autos.SetAuto(true);
        using (var watcher = new SaveWatcher(Path.Combine(workDir, "auto")))
        {
            RhinoDoc.BeginSaveDocument += (s,e) => Console.WriteLine("Begin modified=" + e.Document.Modified + " pathOK=" + Archive.Same(path, e.FileName));
            RhinoDoc.EndSaveDocument += (s,e) => Console.WriteLine("End modified=" + e.Document.Modified + " pathOK=" + Archive.Same(path, e.FileName));
            watcher.Start();
            saved.Objects.AddPoint(new Point3d(32, 14, 9));
            saved.Modified = true;
            if (!saved.Save()) throw new Exception("Auto test save failed");
            watcher.AfterSave(null, EventArgs.Empty);
            for (int j=0; j<80 && autos.Read().Count == 0; j++) System.Threading.Thread.Sleep(30);
            var snap = autos.Read();
            if (snap.Count != 1 || snap[0].Type != Kind.Auto) throw new Exception("Auto not triggered");
            AssertCount(snap[0].FilePath, 4);
            Console.WriteLine("PASS Rhino save events triggered automatic archive");
        }
        saved.Objects.AddPoint(new Point3d(50, 30, 15));
        saved.Modified = true;
        var branch = ModelOps.ChangeBranch(saved, store, "方案 B", first);
        AssertCount(branch.Model, 1);
        AssertCount(store.Model, 5);
        var check = branch.Read();
        if (check[0].Type != Kind.Fork || check[0].Parent != first.Number || check[1].Type != Kind.Protection)
            throw new Exception("Branch or protection missing");
        AssertCount(check[1].FilePath, 5);
        var work = RhinoDoc.ActiveDoc;
        work.Objects.AddSphere(new Sphere(new Point3d(50,0,0),8));
        work.Modified = true;
        ModelOps.EnsureSaved(work, branch.Model);
        Revision edit;
        using (var stream = Archive.OpenSaved(branch.Model)) edit = branch.Save(stream,Kind.Manual,"第二个球",null);
        if (edit.Parent != check[0].Number) throw new Exception("Branch parent incorrect");
        try { ModelOps.Restore(work, branch, first); throw new Exception("Allowed cross-branch restore"); }
        catch (IOException) { }
        var main = ModelOps.ChangeBranch(work, branch, Archive.Main, null);
        AssertCount(RhinoDoc.ActiveDoc.Path,5);
        branch = ModelOps.ChangeBranch(RhinoDoc.ActiveDoc, main, "方案 B", null);
        AssertCount(RhinoDoc.ActiveDoc.Path,2);
        ModelOps.Restore(RhinoDoc.ActiveDoc, branch, check[0]);
        AssertCount(branch.Model, 1);
        AssertCount(main.Model, 5);
        if (main.Tip(main.Read()).Number != check[1].Number) throw new Exception("Branch writes leaked to main");
        int beforeSwitch=main.Read().Count;
        main=ModelOps.ChangeBranch(RhinoDoc.ActiveDoc,branch,Archive.Main,null);
        branch=ModelOps.ChangeBranch(RhinoDoc.ActiveDoc,main,"方案 B",null);
        if (branch.Tip(branch.Read()).Number!=check[0].Number || main.Read().Count!=beforeSwitch)
            throw new Exception("Switch after restore made an extra node or reset the marker");
        Console.WriteLine("PASS fork from V01, checkpoint unsaved progress, independent edits, two checkouts and isolated branch restore");
        var sample = new Archive(Path.Combine(workDir, "折臂台灯.3dm"), workDir);
        sample.SetAuto(true);
        for (int i = 1; i <= 4; i++)
        {
            var part = RhinoDoc.Create(null);
            SampleDesign.Make(part, i);
            foreach(var obj in part.Objects) obj.CreateMeshes(MeshType.Render, MeshingParameters.Default, false);
            part.Views.Redraw();
            if (!ModelOps.SaveAsActive(part, sample.Model))
                throw new Exception("Sample save failed");
            var preview = ModelOps.Preview(part, sample.Model);
            Console.WriteLine("Mode " + part.Views.ActiveView.ActiveViewport.DisplayMode.EnglishName + " View " + part.Views.ActiveView.Size);
            Console.WriteLine("Stage {0} preview {1} bytes", i, preview == null ? 0 : preview.Length);
            using (var stream = Archive.OpenSaved(sample.Model))
                sample.Save(stream, i == 2 ? Kind.Auto : Kind.Manual, SampleDesign.Title(i), preview,
                    DateTime.UtcNow.AddMinutes((i-5)*24));
        }
        ViewSmoke.Render(sample, workDir);
        var lamp = RhinoDoc.ActiveDoc;
        SampleDesign.Tray(lamp);
        lamp.Modified = true;
        ModelOps.EnsureSaved(lamp, sample.Model);
        using (var f = Archive.OpenSaved(sample.Model))
            sample.Save(f, Kind.Manual, "底座增加收纳盘", ModelOps.Preview(lamp,sample.Model));
        var fork = sample.Read().Single(r => r.Number == 3);
        var clip = ModelOps.ChangeBranch(lamp, sample, "桌夹款", fork);
        var changed = RhinoDoc.ActiveDoc;
        SampleDesign.Clamp(changed);
        changed.Modified = true;
        ModelOps.EnsureSaved(changed, clip.Model);
        using (var f = Archive.OpenSaved(clip.Model))
            clip.Save(f, Kind.Manual, "底座改为桌边夹具", ModelOps.Preview(changed,clip.Model));
        ModelOps.ChangeBranch(changed,clip,Archive.Main,null);
        ViewSmoke.RenderTree(sample,workDir);
        CheckHistoryReview(panel,sample,workDir);
        CheckPreview(panel, fork, workDir);
        CheckPrompt(panel, sample, fork,workDir);
        ComparisonTests.Run(sample,workDir);
    }

    static void CheckHistoryReview(TimePanel panel,Archive sample,string workDir)
    {
        var test=new Archive(Path.Combine(workDir,"清理演示.3dm"),workDir);
        var originals=sample.Read().OrderBy(r=>r.Number).ToArray();
        for(int i=0;i<8;i++)
        {
            var original=originals[new[]{0,1,2,3,3,0,0,3}[i]];
            Kind kind=i<4?Kind.Manual:(i%2==0?Kind.Protection:Kind.Restore);
            var note=i<4?original.Note:new[]{"恢复 V01 前的进度","已恢复至 V01","恢复 V05 前的进度","已恢复至 V05"}[i-4];
            using(var input=Archive.OpenSaved(original.FilePath))
                test.Save(input,kind,note,File.ReadAllBytes(original.ImagePath));
        }
        if(test.RestoreRecords(test.Read()).Count!=3) throw new Exception("Current legacy restore not protected");
        var target=test.Read().Single(r=>r.Number==4);
        Archive.Extract(target,test.Model);
        using(test.Lock()) test.RecordPositionLocked(target);
        panel.ShowProject(test.Model,test.Read(),false,true);
        foreach(bool recycled in new[]{false,true})
        {
            var entries=recycled?test.Recycled().ToArray():test.RestoreRecords(test.Read()).ToArray();
            if(entries.Length!=4) throw new Exception("Missing records for review");
            bool shown=false;
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(delegate {
                var window=PresentationSource.CurrentSources.Cast<PresentationSource>().Select(x=>x.RootVisual)
                    .OfType<Window>().FirstOrDefault(w=>w.Title.StartsWith(recycled?"版本回收站":"清理旧恢复记录"));
                if(window==null) return;
                try
                {
                    var root=(DockPanel)window.Content;
                    var list=root.Children.OfType<ListBox>().Single();
                    var buttons=root.Children.OfType<DockPanel>().Single().Children.OfType<Button>().ToList();
                    var ok=buttons.Single(b=>b.IsDefault);
                    if(list.SelectedItems.Count!=(recycled?0:4) || buttons.Count(b=>b.IsVisible)!=(recycled?3:2)) return;
                    if(recycled) list.SelectedIndex=0;
                    CaptureDialog(window,Path.Combine(workDir,recycled?"Recycle.png":"Review.png"));
                    var toggle=root.Children.OfType<StackPanel>().Single().Children.OfType<DockPanel>().Single()
                        .Children.OfType<Button>().Single();
                    if(recycled) toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(list.SelectedItems.Count!=4) return;
                    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(ok.IsEnabled) return;
                    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    shown=true;
                    ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally { if(window.IsVisible) window.Close(); }
            }));
            bool purge;
            var chosen=panel.ReviewDialog(entries,recycled,out purge);
            if(purge || !shown || chosen.Length!=4) throw new Exception("Incorrect history review action");
            if(recycled) test.Undelete(chosen);
            else test.Trash(chosen);
            if(test.Read().Count!=(recycled?8:4) || test.Tip(test.Read()).Number!=4 || !Archive.Matches(test.Model,target))
                throw new Exception("Cleanup changed restored design");
        }
        Console.WriteLine("PASS V05-V08 cleanup preview, selection and recycling without changing V04");
        // Only the disposable test work file is changed here.
        test.Trash(test.RestoreRecords(test.Read()).ToArray());
        var basis=test.Read().Single(r=>r.Number==2);
        File.Copy(basis.FilePath,test.Model,true);
        using(test.Lock()) test.RecordPositionLocked(basis);
        var graph=new HistoryView();
        graph.ShowProject(test.Model,test.Read(),false,true);
        if (graph.Graph.Current!=2 || graph.Selected.Number!=2 || graph.Graph.Nodes.Count!=4)
            throw new Exception("Current node did not move to V02");
        ViewSmoke.Shot(graph,workDir,"Returned",532,832);
        File.Copy(originals[4].FilePath,test.Model,true);
        using(var input=Archive.OpenSaved(test.Model))
            test.Save(input,Kind.Manual,"另一种底座",File.ReadAllBytes(originals[4].ImagePath));
        graph.ShowProject(test.Model,test.Read(),false,true);
        var node=graph.Graph.Nodes.Single(n=>n.Item.Number==9);
        if(graph.Graph.Current!=9 || node.Parent.Item.Number!=2 || node.Parent.Children.Count!=2 ||
           graph.Graph.Nodes.Count!=5 || graph.Selected.Number!=9)
            throw new Exception("New work was attached to the wrong path");
        ViewSmoke.Shot(graph,workDir,"Continued",532,832);
        Console.WriteLine("PASS retained original V03-V04 alongside V02 to V09 after cleanup");
    }

    internal static void CaptureDialog(Window window, string file)
    {
        var content = (FrameworkElement)window.Content;
        content.UpdateLayout();
        var margin = content.Margin;
        var outer = new Rect(0,0,content.ActualWidth + margin.Left + margin.Right, content.ActualHeight + margin.Top + margin.Bottom);
        var frame = new RenderTargetBitmap((int)Math.Ceiling(outer.Width * 2), (int)Math.Ceiling(outer.Height * 2),
            192, 192, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var rect = new Rect(new System.Windows.Point(margin.Left,margin.Top),content.RenderSize);
            dc.DrawRectangle(window.Background,null,outer);
            dc.DrawRectangle(new VisualBrush(content),null,rect);
        }
        frame.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(frame));
        using(var f=File.Create(file)) png.Save(f);
    }

    static void CheckPreview(TimePanel panel, Revision from, string workDir)
    {
        bool shown=false;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate {
            var window = PresentationSource.CurrentSources.Cast<PresentationSource>().Select(x=>x.RootVisual)
                .OfType<Window>().FirstOrDefault(w=>w.Title.Contains("版本预览"));
            if (window == null) return;
            try {
                var content=(StackPanel)((ScrollViewer)window.Content).Content;
                shown=window.Title.Contains(from.Code) && window.Title.EndsWith(Brand.Name) &&
                    content.Children.OfType<TextBlock>().Any(x=>x.Text==from.Note);
                CaptureDialog(window,Path.Combine(workDir,"PreviewDialog.png"));
            }
            finally { window.Close(); }
        }));
        typeof(HistoryView).GetMethod("Inspect",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(panel,new object[]{from});
        if(!shown) throw new Exception("Missing revision in preview");
        Console.WriteLine("PASS model preview and note");
    }

    // Exercise the actual modal input without touching any project or confirming
    // a change in the user's own Rhino session. This host is a separate process.
    static void CheckPrompt(TimePanel panel, Archive sample, Revision from, string workDir)
    {
        bool accepted = false;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate {
            var window = PresentationSource.CurrentSources.Cast<PresentationSource>().Select(x=>x.RootVisual)
                .OfType<Window>().FirstOrDefault(w => w.Title.StartsWith("新建分支"));
            if (window == null) return;
            if (!window.Title.EndsWith(Brand.Name)) { window.Close(); return; }
            var stack = (StackPanel)window.Content;
            var name = stack.Children.OfType<TextBox>().Single();
            var ok = stack.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(x => x.IsDefault);
            CaptureDialog(window,Path.Combine(workDir,"BranchDialog.png"));
            name.Text = "桌夹款";
            if (ok.IsEnabled) { window.Close(); return; }
            name.Text = "新方案";
            if (!ok.IsEnabled) { window.Close(); return; }
            accepted = true;
            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
        var result = typeof(TimePanel).GetMethod("PromptName", BindingFlags.Instance|BindingFlags.NonPublic)
            .Invoke(panel, new object[] {sample,from});
        if (!accepted || (string)result != "新方案") throw new Exception("Branch naming dialog");
        Console.WriteLine("PASS branch dialog, existing name guard and confirm");
    }

    static void AssertCount(string path, int count)
    {
        using (var model = File3dm.Read(path))
            if (model == null || model.Objects.Count != count)
                throw new Exception("Unexpected object count in " + path);
    }
}
