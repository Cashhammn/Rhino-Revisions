using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Threading.Tasks;
using Rhino;
using Rhino.Geometry;
using Rhino.DocObjects;
using Rhino.FileIO;
using RhinoTimeMachine;
using Color = System.Drawing.Color;

internal static class ComparisonTests
{
    internal static void Run(Archive sample, string folder)
    {
        CheckFileColors();
        CheckObjects(folder);
        FaceTests.Run(folder);
        var doc = RhinoDoc.Create(null);
        SampleDesign.Make(doc,4);
        doc.Modified = false;
        foreach (var obj in doc.Objects) obj.CreateMeshes(MeshType.Render, MeshingParameters.Default,false);
        doc.Views.Redraw();
        var units = doc.ModelUnitSystem;
        var versions = sample.Read().ToDictionary(r => r.Number);
        CheckSession(doc,versions[5],versions[7],folder);
        foreach (var i in new[] {3,6,5})
        {
            int j = i == 3 ? 6 : 7;
            using (var diff = Task.Run(() => new ModelComparison(versions[i],versions[j],units)).GetAwaiter().GetResult())
            {
                Console.WriteLine("Compare {0}->{1} +{2} -{3} ~{4} ={5} inferred {6}", i,j,
                    diff.Count(Change.Added), diff.Count(Change.Removed), diff.Count(Change.Modified), diff.Count(Change.Unchanged), diff.Inferred);
                if (i == 3 && diff.Count(Change.Unchanged) != diff.Objects.Count) throw new Exception("Invalid fork comparison");
                if (i == 6 && (diff.Count(Change.Added) != 7 || diff.Count(Change.Removed) != 4 || diff.Count(Change.Modified) != 0))
                    throw new Exception("Incorrect clamp changes");
                if (i == 5 && (!diff.Inferred || diff.Count(Change.Modified) == 0)) throw new Exception("No inferred matches");
                if (i == 5)
                {
                    var view = doc.Views.ActiveView;
                    using (var conduit = new ComparisonDisplay(doc.RuntimeSerialNumber,diff))
                    {
                        conduit.Enabled = true;
                        view.ActiveViewport.ZoomBoundingBox(conduit.All);
                        view.Redraw();
                        Capture(doc,folder,"Viewport");
                        Capture(doc,folder,"Wireframe");
                        for (int k = 0; k < 4; k++) conduit.Visible[k] = false;
                        conduit.Refresh();
                        Capture(doc,folder,"Isolated");
                    }
                    doc.Views.Redraw();
                    Capture(doc,folder,"After");
                }
            }
        }
    }

    static void CheckSession(RhinoDoc doc, Revision a, Revision b, string folder)
    {
        var panel = new HistoryView();
        panel.DarkTheme();
        var state = doc.Modified;
        var ids = doc.Objects.Select(p=>p.Id).ToArray();
        var vp = doc.Views.ActiveView.ActiveViewport;
        var eye = vp.CameraLocation;
        using (var diff = new ModelComparison(a,b,doc.ModelUnitSystem))
        {
            ComparisonSession.Show(doc,diff,((Grid)panel.Content).Resources,null);
            var window = PresentationSource.CurrentSources.Cast<PresentationSource>().Select(x=>x.RootVisual)
                .OfType<Window>().Single(w=>w.Title.Contains("版本对比"));
            try
            {
                var root = (StackPanel)window.Content;
                PluginSmoke.CaptureDialog(window,Path.Combine(folder,"CompareControls.png"));
                var filter = (CheckBox)root.FindName("Unchanged");
                filter.IsChecked = false;
                filter.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                ((Button)root.FindName("Reverse")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (diff.A != b || ((TextBlock)root.FindName("From")).Text != "A   V07")
                    throw new Exception("Live reversal failed");
                ((Button)root.FindName("LocateChanges")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ((Button)root.FindName("Exit")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally { ComparisonSession.Stop(); }
            if (window.IsVisible || diff.Objects.Count != 0 || doc.Modified != state ||
                !doc.Objects.Select(p=>p.Id).SequenceEqual(ids) || vp.CameraLocation.DistanceTo(eye)>1e-5)
                throw new Exception("Conduit did not restore original state");
            Console.WriteLine("PASS compare controls, reverse, fit, viewport and document restoration");
        }
    }

    static void CheckObjects(string folder)
    {
        using (var doc = RhinoDoc.CreateHeadless(null))
        {
            var store = new Archive(Path.Combine(folder,"diff.3dm"),folder);
            doc.Objects.AddSphere(new Sphere(Point3d.Origin,4));
            var line = doc.Objects.AddLine(Point3d.Origin, new Point3d(0,10,0));
            var point = doc.Objects.AddPoint(3,3,3);
            var remove = doc.Objects.AddPoint(-5,3,3);
            var color = doc.Objects.AddPoint(-10,-10,0);
            var block = doc.InstanceDefinitions.Add("TestBlock","",Point3d.Origin,
                new GeometryBase[] { new LineCurve(new Point3d(0,0,2),new Point3d(0,2,2)) });
            var instance = doc.Objects.AddInstanceObject(block,Transform.Translation(20,0,0));
            var a = Snapshot(doc,store);
            if (!doc.Objects.Replace(line,new LineCurve(Point3d.Origin,new Point3d(12,30,0))) ||
                doc.Objects.Transform(point,Transform.Translation(12,0,0),true) != point ||
                !doc.Objects.Delete(remove,true) || instance == Guid.Empty ||
                doc.Objects.Transform(instance,Transform.Translation(0,10,0),true) != instance)
                throw new Exception("Failed to edit test objects");
            var attrs = doc.Objects.FindId(color).Attributes.Duplicate();
            attrs.ColorSource = ObjectColorSource.ColorFromObject;
            attrs.ObjectColor = System.Drawing.Color.Blue;
            if (!doc.Objects.ModifyAttributes(color,attrs,true)) throw new Exception("Failed to change color");
            doc.Objects.AddPoint(-20,-15,0);
            doc.Objects.AddSphere(new Sphere(new Point3d(32,32,0),8));
            var b = Snapshot(doc,store);
            using (var compare = new ModelComparison(a,b,doc.ModelUnitSystem))
            {
                Console.WriteLine("Edited +{0} -{1} ~{2} ={3}",compare.Count(Change.Added),compare.Count(Change.Removed),
                    compare.Count(Change.Modified),compare.Count(Change.Unchanged));
                if (compare.Count(Change.Added) != 2 || compare.Count(Change.Removed) != 1 ||
                    compare.Count(Change.Modified) != 4 || compare.Count(Change.Unchanged) != 1 || compare.Inferred ||
                    compare.Objects.Single(p=>p.After != null && p.After.Id==instance).After.Members.Length != 1)
                    throw new Exception("Object, block or attribute comparison failed");
                compare.Reverse();
                if (compare.A != b || compare.Count(Change.Removed) != 2 || compare.Count(Change.Added) != 1)
                    throw new Exception("Swap failed");
            }
            b.Hash = "invalid";
            try { using (new ModelComparison(a,b,doc.ModelUnitSystem)) throw new Exception("Invalid snapshot accepted"); }
            catch (InvalidDataException) {}
            Console.WriteLine("PASS geometry, transform, color, block, swap and snapshot validation");
        }
    }

    // Exercise the 9.0 reader on every host, comparing it with the native reader on 9.1+.
    static void CheckFileColors()
    {
        using (var file = new File3dm())
        using (var material = new Material())
        using (var physical = new Material())
        using (var a = new ObjectAttributes())
        {
            a.LayerIndex = file.AllLayers.AddLayer("Color test",Color.CornflowerBlue);
            var layer = file.AllLayers.FindIndex(a.LayerIndex);
            material.DiffuseColor = Color.FromArgb(173,46,91);
            layer.RenderMaterialIndex = file.AllMaterials.AddMaterial(material);
            physical.ToPhysicallyBased();
            var baseColor = Color.FromArgb(21,152,64);
            physical.PhysicallyBased.BaseColor = new Rhino.Display.Color4f(baseColor);
            a.MaterialIndex = file.AllMaterials.AddMaterial(physical);
            a.ObjectColor = Color.Yellow;
            foreach (ObjectColorSource source in Enum.GetValues(typeof(ObjectColorSource)))
            foreach (ObjectMaterialSource parent in Enum.GetValues(typeof(ObjectMaterialSource)))
            {
                a.ColorSource = source;
                a.MaterialSource = parent;
                Color expected = Color.CornflowerBlue;
                if (source == ObjectColorSource.ColorFromObject) expected = a.ObjectColor;
                if (source == ObjectColorSource.ColorFromMaterial)
                    expected = parent == ObjectMaterialSource.MaterialFromLayer ? material.DiffuseColor : baseColor;
                AssertColor(a,file,expected);
            }
            a.ColorSource = ObjectColorSource.ColorFromMaterial;
            a.MaterialSource = ObjectMaterialSource.MaterialFromObject;
            a.MaterialIndex = -1;
            AssertColor(a,file,Material.DefaultMaterial.DiffuseColor);
            a.MaterialIndex = 100;
            AssertColor(a,file,Material.DefaultMaterial.DiffuseColor);
            a.ColorSource = ObjectColorSource.ColorFromLayer;
            a.LayerIndex = 100;
            AssertColor(a,file,Color.Black);
            Console.WriteLine("PASS 9.0 color reader and selected file color API: " + ModelComparison.FileColor.Method.Name);
        }
    }

    static void AssertColor(ObjectAttributes a, File3dm file, Color expected)
    {
        var legacy = ModelComparison.FileColor90(a,file);
        var actual = ModelComparison.FileColor(a,file);
        if (legacy.ToArgb() != expected.ToArgb() || actual.ToArgb() != expected.ToArgb())
            throw new Exception(String.Format("{0}/{1}: expected {2}, 9.0 {3}, selected {4}",
                a.ColorSource,a.MaterialSource,expected,legacy,actual));
    }

    internal static Revision Snapshot(RhinoDoc doc,Archive arc)
    {
        using (var options = new Rhino.FileIO.FileWriteOptions())
            if (!doc.Write3dmFile(arc.Model, options)) throw new Exception("Compare fixture save");
        using (var f = Archive.OpenSaved(arc.Model)) return arc.Save(f,Kind.Manual,"test",null);
    }

    internal static void Capture(RhinoDoc doc,string folder,string name, BoundingBox? frame = null,
        Action<Rhino.Display.RhinoViewport,System.Drawing.Bitmap> inspect = null)
    {
        var path = Path.Combine(folder,name+".png");
        // A hidden RhinoCore has no onscreen framebuffer. Create a native
        // Rhino viewport and read its actual rendered BGRA frame instead.
        using (var control = new RhinoWindows.Forms.Controls.ViewportControl())
        using (var image = new System.Drawing.Bitmap(872,704))
        {
            control.Size = image.Size;
            control.CreateControl();
            var vp = control.Viewport;
            using (var info = new ViewportInfo(doc.Views.ActiveView.ActiveViewport)) vp.SetViewProjection(info,true);
            vp.DisplayMode = name == "Wireframe" ?
                Rhino.Display.DisplayModeDescription.GetDisplayMode(Rhino.Display.DisplayModeDescription.WireframeId)
                : doc.Views.ActiveView.ActiveViewport.DisplayMode;
            vp.ConstructionGridVisible = vp.ConstructionAxesVisible = vp.WorldAxesVisible = false;
            vp.ZoomBoundingBox(frame ?? new BoundingBox(-271,-105,-132,240,111,407));
            byte[] pixels = new byte[image.Width*image.Height*4];
            bool copied = false;
            EventHandler<Rhino.Display.PostProcessFrameBufferEventArgs> read = (s,e) => {
                if (e.FrameBufferSize == image.Size) copied = e.TryCopyFrameBuffer(pixels,image.Width*4);
            };
            var region = new System.Drawing.Rectangle(0,0,image.Width,image.Height);
            Rhino.Display.DisplayPipeline.PostProcessFrameBuffer += read;
            try { control.DrawToBitmap(image,region); }
            finally { Rhino.Display.DisplayPipeline.PostProcessFrameBuffer -= read; }
            if (!copied) throw new Exception("No rendered frame");
            var bits = image.LockBits(region,System.Drawing.Imaging.ImageLockMode.WriteOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try { System.Runtime.InteropServices.Marshal.Copy(pixels,0,bits.Scan0,pixels.Length); }
            finally { image.UnlockBits(bits); }
            image.Save(path,System.Drawing.Imaging.ImageFormat.Png);
            if (inspect != null) inspect(vp,image);
            int green=0,red=0,orange=0,different=0;
            var background = image.GetPixel(8,64);
            for (var x=0;x<image.Width;x+=2)
                for (var y=52;y<image.Height;y+=2)
                {
                    var c=image.GetPixel(x,y);
                    if (c != background) different++;
                    if (c.G>c.R+45 && c.G>c.B+24) green++;
                    if (c.R>c.G+65 && c.B>c.G-12) red++;
                    if (c.R>c.G+45 && c.G>c.B+45) orange++;
                }
            Console.WriteLine(name + " colors " + green + " green " + red + " red " + orange + " orange");
            if ((name == "Viewport" || name == "Wireframe") && (green < 75 || red < 75 || orange < 75))
                throw new Exception("Missing category in " + name);
            if (name == "Isolated" && different > 20) throw new Exception("Active objects leaked into the overlay");
            if (name == "After" && (green > 0 || red > 0 || orange < 50)) throw new Exception("Comparison colors remained on exit");
            if (name == "HoleAdded" && (green < 50 || red > 0 || orange < 100)) throw new Exception("Missing new hole wall");
            if (name == "HoleRemoved" && (red < 50 || green > 0 || orange < 100)) throw new Exception("Missing removed hole wall");
        }
    }
}
