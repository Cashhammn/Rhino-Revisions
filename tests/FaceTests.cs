using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Rhino;
using Rhino.Display;
using Rhino.Geometry;
using RhinoTimeMachine;

internal static class FaceTests
{
    static readonly BoundingBox First = new BoundingBox(-72,-48,0,72,48,52);
    static readonly BoundingBox Last = new BoundingBox(-72,-48,0,72,48,78);
    static readonly BoundingBox Frame = new BoundingBox(-88,-64,-10,88,64,92);

    internal static void Run(string folder)
    {
        var doc = RhinoDoc.Create(null);
        try
        {
            var archive = new Archive(Path.Combine(folder,"face-test.3dm"),folder);
            double tol = doc.ModelAbsoluteTolerance;
            var units = doc.ModelUnitSystem;
            using (var block = Brep.CreateFromBox(First))
            {
                var id = doc.Objects.AddBrep(block);
                var a = ComparisonTests.Snapshot(doc,archive);
                var top = block.Faces.Single(f=>f.GetBoundingBox(true).Min.Z > 51);
                var component = new ComponentIndex(ComponentIndexType.BrepFace,top.FaceIndex);
                if (!block.TransformComponent(new[]{component},Transform.Translation(0,0,26),tol,4,false)
                    || !doc.Objects.Replace(id,block)) throw new Exception("Failed to pull one top face");
                var b = ComparisonTests.Snapshot(doc,archive);
                var vp = doc.Views.ActiveView.ActiveViewport;
                vp.ChangeToParallelProjection(true);
                vp.SetCameraLocations(Last.Center,new Point3d(252,-390,324));
                vp.CameraUp = Vector3d.ZAxis;
                vp.DisplayMode = DisplayModeDescription.GetDisplayMode(DisplayModeDescription.ShadedId);
                vp.ZoomBoundingBox(Last);
                using (var model = Task.Run(()=>new ModelComparison(a,b,units)).GetAwaiter().GetResult())
                using (var display = new ComparisonDisplay(doc.RuntimeSerialNumber,model))
                {
                    Console.WriteLine("Pull face: {0} changed {1} unchanged fallback {2}",display.Total(Change.Modified),
                        display.Total(Change.Unchanged),model.FaceFallback);
                    if (model.Objects.Count != 1 || !model.HasFaceDetails || display.Total(Change.Modified) != "1面" ||
                        display.Total(Change.Unchanged) != "5面" || model.FaceFallback) throw new Exception("Expected one changed cap");
                    CheckHeight(display,78);
                    display.Enabled = true;
                    ComparisonTests.Capture(doc,folder,"FaceComparison",Frame,(v,image)=>CheckPixels(v,image,78,false));
                    display.Visible[(int)Change.Unchanged] = false;
                    display.Refresh();
                    ComparisonTests.Capture(doc,folder,"FaceOnly",Frame,(v,image)=>CheckPixels(v,image,78,true));
                    display.Visible[(int)Change.Unchanged] = true;
                    display.ShowBefore = true;
                    display.Refresh();
                    CheckHeight(display,52);
                    ComparisonTests.Capture(doc,folder,"FaceBefore",Frame,(v,image)=>CheckPixels(v,image,52,false));
                    model.Reverse();
                    display.ShowBefore = false;
                    display.Refresh();
                    CheckHeight(display,52);
                    display.FaceMode = false;
                    display.Refresh();
                    if (display.Count(Change.Unchanged) != 0 || display.Total(Change.Modified) != "1" ||
                        display.Changes.Min.Z > .01) throw new Exception("Object fallback");
                }
                CheckWindow(doc,a,b,folder);
                using (var original = Brep.CreateFromBox(First))
                using (var raised = Brep.CreateFromBox(Last))
                using (var shuffled = raised.DuplicateSubBrep(Enumerable.Range(0,6).Reverse().ToArray()))
                {
                    Expect(new FaceComparison(original,shuffled,tol),1,5,"reordered pull");
                    Expect(new FaceComparison(raised,shuffled,tol),0,6,"reordered identical");
                    shuffled.Faces[1].PerFaceColor = System.Drawing.Color.Blue;
                    Expect(new FaceComparison(raised,shuffled,tol),1,5,"per-face appearance");
                }
                using (var shortTube = Brep.CreateFromCylinder(new Cylinder(new Circle(20),40),true,true))
                using (var longTube = Brep.CreateFromCylinder(new Cylinder(new Circle(20),65),true,true))
                    Expect(new FaceComparison(shortTube,longTube,tol),1,2,"cylinder pull");
                using (var low = Cap(9,tol))
                using (var high = Cap(44,tol))
                {
                    Expect(new FaceComparison(low,high,tol),1,5,"freeform surface with fixed edges");
                    if (!doc.Objects.Replace(id,low)) throw new Exception("Create curved cap");
                    var c = ComparisonTests.Snapshot(doc,archive);
                    if (!doc.Objects.Replace(id,high)) throw new Exception("Edit curved cap");
                    var d = ComparisonTests.Snapshot(doc,archive);
                    using (var model = Task.Run(()=>new ModelComparison(c,d,units)).GetAwaiter().GetResult())
                    using (var display = new ComparisonDisplay(doc.RuntimeSerialNumber,model))
                    {
                        if (display.Total(Change.Modified) != "1面" || display.Total(Change.Unchanged) != "5面")
                            throw new Exception("NURBS face changes lost during file round trip");
                        display.Enabled = true;
                        ComparisonTests.Capture(doc,folder,"CurvedFace",Frame,(v,image)=>CheckPixels(v,image,65,false));
                        display.ShowBefore = true;
                        display.Refresh();
                        ComparisonTests.Capture(doc,folder,"CurvedBefore",Frame,(v,image)=>CheckPixels(v,image,56,false));
                    }
                }
                using (var box = Brep.CreateFromBox(First))
                using (var cutter = Brep.CreateFromCylinder(new Cylinder(new Circle(new Point3d(0,0,-8),18),80),true,true))
                using (var drilled = Brep.CreateBooleanDifference(box,cutter,tol).Single())
                {
                    var hole = new FaceComparison(box,drilled,tol);
                    Console.WriteLine("Drilling A "+string.Join(",",hole.Before)+" B "+string.Join(",",hole.After));
                    if (hole.After.Count(k=>k==Change.Modified)!=2 || hole.After.Count(k=>k==Change.Added)!=1 ||
                        hole.After.Count(k=>k==Change.Unchanged)!=4) throw new Exception("Trim and added face");
                    if (!doc.Objects.Replace(id,drilled)) throw new Exception("Failed to save drilled block");
                    var target = ComparisonTests.Snapshot(doc,archive);
                    using (var model = new ModelComparison(a,target,units))
                    using (var display = new ComparisonDisplay(doc.RuntimeSerialNumber,model))
                    {
                        display.Enabled = true;
                        if (display.Total(Change.Added) != "1面" || display.Total(Change.Modified) != "2面")
                            throw new Exception("Wrong counters after drilling");
                        ComparisonTests.Capture(doc,folder,"HoleAdded",Frame);
                        model.Reverse();
                        display.Refresh();
                        if (display.Total(Change.Removed) != "1面" || display.Count(Change.Added) != 0)
                            throw new Exception("Lost removed face after reverse");
                        ComparisonTests.Capture(doc,folder,"HoleRemoved",Frame);
                    }
                }
                Console.WriteLine("PASS single-face highlight, isolation, reverse, object mode, trims, reordered faces and cylinder");
            }
        }
        finally { doc.Modified = false; }
    }

    // Keep every boundary fixed and edit only the interior control points.
    static Brep Cap(double height,double tol)
    {
        var points = from u in Enumerable.Range(0,6) from v in Enumerable.Range(0,6)
            let rise = Math.Sin(Math.PI*u/5)*Math.Sin(Math.PI*v/5)
            select new Point3d(-72+144*u/5.0,-48+96*v/5.0,52+height*rise);
        using (var s = NurbsSurface.CreateFromPoints(points,6,6,3,3))
        using (var lid = Brep.CreateFromSurface(s))
        using (var solid = Brep.CreateFromBox(First))
        using (var sides = solid.DuplicateSubBrep(solid.Faces.Where(f=>f.GetBoundingBox(true).Min.Z<51).Select(f=>f.FaceIndex).ToArray()))
        {
            var joined = Brep.JoinBreps(new[]{sides,lid},tol).Single();
            if (!joined.IsSolid || joined.Faces.Count != 6) throw new Exception("Invalid curved test solid");
            return joined;
        }
    }

    static void Expect(FaceComparison result,int changed,int unchanged,string name)
    {
        Console.WriteLine(name+" A "+string.Join(",",result.Before)+" B "+string.Join(",",result.After));
        foreach (var side in new[]{result.Before,result.After})
            if (side.Count(k=>k==Change.Modified) != changed || side.Count(k=>k==Change.Unchanged) != unchanged)
                throw new Exception("Face mismatch: "+name);
    }

    static void CheckHeight(ComparisonDisplay display,double height)
    {
        var bounds = display.Changes;
        if (!bounds.IsValid || Math.Abs(bounds.Min.Z-height)>.01 || Math.Abs(bounds.Max.Z-height)>.01)
            throw new Exception("Locate should frame only the changed face: "+bounds);
    }

    static void CheckPixels(RhinoViewport vp,System.Drawing.Bitmap image,double z,bool isolated)
    {
        foreach (var spot in new[]{new Point3d(14,-8,z),new Point3d(10,-48,24),new Point3d(72,-11,21)})
        {
            var pixel = vp.WorldToClient(spot);
            var c = image.GetPixel((int)pixel.X,(int)pixel.Y);
            var background = image.GetPixel(5,60);
            bool orange = c.R > c.G+35 && c.G>c.B+45;
            bool cap = spot.Z == z;
            Console.WriteLine("Face pixel "+spot+" "+c+" cap "+cap);
            if (cap != orange || (!cap && (c == background) != isolated))
                throw new Exception("Unexpected face color "+c+" at "+spot);
        }
    }

    static void CheckWindow(RhinoDoc doc,Revision a,Revision b,string folder)
    {
        var panel = new HistoryView();
        panel.DarkTheme();
        using (var model = new ModelComparison(a,b,doc.ModelUnitSystem))
        {
            ComparisonSession.Show(doc,model,((Grid)panel.Content).Resources,null);
            try
            {
                var window = PresentationSource.CurrentSources.Cast<PresentationSource>().Select(x=>x.RootVisual)
                    .OfType<Window>().Single(w=>w.Title.Contains("版本对比"));
                var root = (StackPanel)window.Content;
                PluginSmoke.CaptureDialog(window,Path.Combine(folder,"FaceControls.png"));
                var toggle = (CheckBox)root.FindName("FaceMode");
                var changed = (CheckBox)root.FindName("Modified");
                var gray = (CheckBox)root.FindName("Unchanged");
                if (!toggle.IsVisible || toggle.IsChecked != true || !gray.IsEnabled ||
                    (string)changed.Tag != "1面" || (string)gray.Tag != "5面") throw new Exception("Face filters");
                toggle.IsChecked = false;
                toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                if ((string)changed.Tag != "1" || gray.IsEnabled) throw new Exception("Object filter count");
            }
            finally { ComparisonSession.Stop(); }
        }
    }
}
