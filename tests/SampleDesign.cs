using System;
using System.Drawing;
using System.Linq;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;

// Small test fixture for visually comparing versions. All dimensions are in mm.
public static class SampleDesign
{
    static readonly Color Ink = Color.FromArgb(48, 64, 74);
    static readonly Color Rubber = Color.FromArgb(32, 43, 52);
    static readonly Color Alloy = Color.FromArgb(179, 197, 203);
    static readonly Color Ivory = Color.FromArgb(255, 242, 207);
    static readonly Color Orange = Color.FromArgb(255, 125, 44);
    static readonly Vector3d Eye = new Vector3d(0.34, -1.0, 0.29);
    static readonly string[] Titles = {
        "初版 · 直臂台灯", "双节灯臂", "加宽灯罩", "暖橙配色与旋钮"
    };

    public static string Title(int stage) { return Titles[stage - 1]; }

    public static void Tray(RhinoDoc doc)
    {
        Turn(doc, "收纳盘", Ink, new Point3d(-89,0,0), Vector3d.ZAxis, 112,4, 145,3, 150,5, 151,12, 148,14, 146,10, 144,7, 112,8);
        doc.Views.ActiveView.ActiveViewport.ZoomExtents();
        doc.Views.Redraw();
    }

    public static void Clamp(RhinoDoc doc)
    {
        var remove = new [] { "防滑垫", "底座", "开关", "转台" };
        foreach (var part in doc.Objects.GetObjectList(ObjectType.Brep).Where(x => remove.Contains(x.Name)).ToArray())
            if (!doc.Objects.Delete(part, true)) throw new Exception("Failed to remove lamp base");
        var origin = new Point3d(-122,0,0);
        var z = Vector3d.ZAxis;
        Turn(doc, "夹具转轴", Ink, origin, z, 20,7, 20,30, 16,36, 16,68);
        Turn(doc, "夹具顶板", Orange, origin,z, 48,-3, 48,10);
        Turn(doc, "夹具背板", Orange, origin - 40*Vector3d.XAxis,z, 10,-72,10,6);
        Turn(doc, "夹具底板", Orange, origin,z, 46,-75,46,-65);
        Turn(doc, "螺杆", Alloy, origin,z, 7,-112,7,-38);
        Turn(doc, "压盘", Rubber, origin,z, 22,-42,22,-34);
        Turn(doc, "调节旋钮", Ink, origin,z, 28,-125,28,-110);
        doc.Views.ActiveView.ActiveViewport.ZoomExtents();
        doc.Views.Redraw();
    }

    public static void Make(RhinoDoc doc, int stage)
    {
        if (stage < 1 || stage > 4) throw new ArgumentOutOfRangeException("stage");
        var paint = stage == 4 ? Orange : stage == 1 ? Color.FromArgb(209, 221, 224)
                                                    : Color.FromArgb(74, 172, 163);
        var z = Vector3d.ZAxis;
        var foot = new Point3d(-89, 0, 0);
        var shoulder = new Point3d(-122, 0, 68);
        var elbow = new Point3d(-248, 0, stage < 3 ? 209 : 262);
        var head = new Point3d(81, 0, stage == 1 ? 331 : 362);
        var dial = foot + new Vector3d(46, -21, 0);

        Turn(doc, "防滑垫", Rubber, foot, z, 94, 0, 94, 9);
        Turn(doc, "底座", paint, foot, z, 98, 7, 105, 7, 105, 13, 103, 24, 96, 30, 84, 30);
        Turn(doc, "转台", Ink, shoulder, z, 28, -39, 28, -31, 16, -28, 16, 0);
        Turn(doc, "开关", Rubber, dial, z, 16, 29, 16, 34);
        if (stage == 4)
        {
            Turn(doc, "调光旋钮", Ink, dial, z, 15, 34, 15, 49, 14, 51, 12, 51);
            Turn(doc, "旋钮标记", Ivory, dial + 9 * Vector3d.XAxis, z, 2, 51, 2, 52);
        }

        if (stage == 1)
            Arm(doc, shoulder, head, 14);
        else
        {
            Arm(doc, shoulder, elbow, 14);
            if (stage == 2) Arm(doc, elbow, head, 13);
            else
            {
                var delta = Vector3d.CrossProduct(head - elbow, Vector3d.YAxis);
                delta.Unitize();
                Arm(doc, elbow + delta * 12, head + delta * 12, 7);
                Arm(doc, elbow - delta * 12, head - delta * 12, 7);
            }
            Hinge(doc, elbow, paint);
        }
        Hinge(doc, shoulder, paint);
        Hinge(doc, head, paint);

        var down = new Vector3d(0.53, -0.31, -0.86);
        down.Unitize();
        Turn(doc, "灯头连接件", Ink, head, down, 13, 0, 13, 39);
        Turn(doc, "灯头饰圈", Alloy, head, down, 21, 28, 21, 36);
        if (stage < 3)
            Turn(doc, "筒形灯罩", paint, head, down, 45, 35, 55, 35, 58, 44, 59, 87, 62, 123, 56, 124);
        else
            Turn(doc, "弧面灯罩", paint, head, down, 24, 35, 39, 35, 70, 47, 98, 76, 111, 104, 111, 119, 106, 119);
        double r = stage < 3 ? 55 : 105;
        double h = stage < 3 ? 124 : 119;
        Turn(doc, "压环", Ink, head, down, r, h, r, h + 4);
        Turn(doc, "柔光板", Ivory, head, down, r - 4, h + 4, r - 6, h + 9, r * .75, h + 10, r * .5, h + 10);

        var view = doc.Views.ActiveView;
        if (view == null) return;
        var vp = view.ActiveViewport;
        vp.ChangeToParallelProjection(true);
        var aim = new Point3d(0, 0, 175);
        vp.SetCameraLocations(aim, aim + Eye * 1200);
        vp.CameraUp = z;
        vp.ConstructionGridVisible = vp.ConstructionAxesVisible = vp.WorldAxesVisible = false;
        vp.DisplayMode = DisplayModeDescription.GetDisplayMode(DisplayModeDescription.ShadedId);
        vp.ZoomExtents();
        doc.Views.Redraw();
    }

    static void Hinge(RhinoDoc doc, Point3d center, Color paint)
    {
        var front = -Vector3d.YAxis;
        Turn(doc, "转轴", Ink, center, front, 20, -21, 24, -21, 24, -17, 24, 17, 24, 21, 20, 21);
        foreach (int sign in new[] { -1, 1 })
        {
            Turn(doc, "轴盖", paint, center, sign * front, 16, 21, 16, 24);
            Turn(doc, "固定螺栓", Alloy, center, sign * front, 6, 24, 6, 25);
        }
    }

    static void Arm(RhinoDoc doc, Point3d a, Point3d b, double radius)
    {
        Turn(doc, "灯臂", Ink, a, b - a, radius, 0, radius, a.DistanceTo(b));
    }

    // Pairs of radius and axial distance define a closed, capped turned part.
    // Place the revolution seam on the side facing away from the camera.
    static void Turn(RhinoDoc doc, string name, Color color, Point3d origin, Vector3d axis, params double[] rz)
    {
        axis.Unitize();
        var radial = axis * (Eye * axis) - Eye;
        radial.Unitize();
        var profile = new Point3d[rz.Length / 2];
        for (int i = 0; i < profile.Length; i++)
            profile[i] = origin + rz[2 * i] * radial + rz[2 * i + 1] * axis;
        using (var curve = NurbsCurve.Create(false, Math.Min(3, profile.Length - 1), profile))
        using (var surface = RevSurface.Create(curve, new Line(origin, origin + axis)))
        using (var part = Brep.CreateFromRevSurface(surface, true, true))
        using (var attributes = new ObjectAttributes {
            Name = name, WireDensity = 2, ObjectColor = color, ColorSource = ObjectColorSource.ColorFromObject
        })
        {
            if (part == null || !part.IsValid || !part.IsSolid || doc.Objects.AddBrep(part, attributes) == Guid.Empty)
                throw new InvalidOperationException("Unable to build sample part: " + name);
        }
    }
}
