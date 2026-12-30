using System;
using System.Collections.Generic;
using System.Drawing;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Point = Rhino.Geometry.Point;

namespace RhinoTimeMachine
{
    // Display the two archives even when neither corresponds to the active file.
    // Never hide, recolor, select, or insert Rhino document objects.
    internal sealed class ComparisonDisplay : DisplayConduit, IDisposable
    {
        internal static readonly Color[] Colors = {
            Color.FromArgb(16,184,119), Color.FromArgb(237,65,77),
            Color.FromArgb(255,157,30), Color.FromArgb(201,207,214)
        };
        static readonly string[] Labels = { "新增", "删除", "修改", "未变" };
        readonly uint document;
        readonly ModelComparison model;
        readonly DisplayMaterial[] materials = new DisplayMaterial[4];
        readonly int[] counts = new int[4];
        readonly int[] faceCounts = new int[4];
        readonly List<ModelComparison.Pair> items = new List<ModelComparison.Pair>();
        readonly string[] totals = new string[4];
        internal readonly bool[] Visible = { true, true, true, true };
        internal bool FaceMode = true;
        internal bool ShowBefore;
        internal bool Suspended;
        internal BoundingBox Changes, All;

        internal ComparisonDisplay(uint serial, ModelComparison comparison)
        {
            document = serial;
            model = comparison;
            SpaceFilter = ActiveSpace.ModelSpace;
            for (int i = 0; i < Colors.Length; i++)
            {
                var c = Colors[i];
                materials[i] = new DisplayMaterial(c) {
                    Emission = Color.FromArgb(c.R/5,c.G/5,c.B/5), Shine = 0
                };
            }
            Refresh();
        }

        ModelComparison.Part Displayed(ModelComparison.Pair p)
        {
            bool previous = ShowBefore && (p.Kind == Change.Modified || (p.Kind == Change.Unchanged && p.FaceCount > 0));
            return p.Kind == Change.Removed || previous ? p.Before : p.After;
        }

        internal int Count(Change kind) { return counts[(int)kind]+faceCounts[(int)kind]; }
        internal string Total(Change kind) { return totals[(int)kind]; }
        internal string Description(Change kind)
        {
            int i = (int)kind;
            string faces = faceCounts[i] + " 个面";
            string objects = counts[i] + " 个对象";
            return faceCounts[i] == 0 ? objects : counts[i] == 0 ? faces : objects + "和 " + faces;
        }

        internal void Refresh()
        {
            Changes = All = BoundingBox.Empty;
            Array.Clear(counts,0,counts.Length);
            Array.Clear(faceCounts,0,faceCounts.Length);
            items.Clear();
            foreach (var pair in model.Objects)
            {
                if (FaceMode && pair.Faces != null) items.AddRange(pair.Faces);
                else items.Add(pair);
            }
            foreach (var pair in items)
            {
                int i = (int)pair.Kind;
                if (pair.FaceCount > 0) faceCounts[i] += pair.FaceCount;
                else counts[i]++;
                if (!Visible[i]) continue;
                var box = Displayed(pair).Box;
                if (!box.IsValid) continue;
                All.Union(box);
                if (pair.Kind != Change.Unchanged) Changes.Union(box);
            }
            for (int i=0; i<4; i++)
                totals[i] = faceCounts[i] == 0 ? counts[i].ToString() :
                    (counts[i] == 0 ? "" : counts[i] + "项+") + faceCounts[i] + "面";
        }

        bool Matches(DrawEventArgs e)
        {
            return !Suspended && e.RhinoDoc != null && e.RhinoDoc.RuntimeSerialNumber == document &&
                !e.Display.IsPrinting && e.Viewport.ViewportType == ViewportType.StandardModelingViewport;
        }

        protected override void ObjectCulling(CullObjectEventArgs e)
        {
            if (Matches(e)) e.CullObject = true;
        }

        protected override void CalculateBoundingBox(CalculateBoundingBoxEventArgs e)
        {
            if (Matches(e) && All.IsValid) e.IncludeBoundingBox(All);
        }

        protected override void CalculateBoundingBoxZoomExtents(CalculateBoundingBoxEventArgs e)
        {
            CalculateBoundingBox(e);
        }

        protected override void PostDrawObjects(DrawEventArgs e)
        {
            if (!Matches(e)) return;
            var d = e.Display;
            foreach (var pair in items)
            {
                if (pair.Kind == Change.Removed || !Visible[(int)pair.Kind]) continue;
                Draw(d,Displayed(pair),pair.Kind,Transform.Identity);
            }
            // Deletions appear as red see-through contours at their former
            // locations. A new solid can occupy exactly the same volume.
            if (!Visible[(int)Change.Removed] || Count(Change.Removed) == 0) return;
            d.PushDepthTesting(false);
            d.PushDepthWriting(false);
            try
            {
                foreach (var pair in items)
                    if (pair.Kind == Change.Removed) Draw(d,pair.Before,pair.Kind,Transform.Identity);
            }
            finally { d.PopDepthWriting(); d.PopDepthTesting(); }
        }

        void Draw(DisplayPipeline d, ModelComparison.Part part, Change kind, Transform transform)
        {
            if (part.Members != null)
            {
                var placement = transform * part.Placement;
                foreach (var child in part.Members) Draw(d,child,kind,placement);
                return;
            }
            bool local = transform != Transform.Identity;
            if (local) d.PushModelTransform(transform);
            try
            {
                var g = part.Geometry;
                var c = Colors[(int)kind];
                var mat = materials[(int)kind];
                bool deleted = kind == Change.Removed, unchanged = kind == Change.Unchanged;
                int width = unchanged ? 1 : 3;
                if (g is Brep)
                {
                    var b = (Brep)g;
                    if (!deleted) d.DrawBrepShaded(b,mat);
                    d.DrawBrepWires(b,unchanged ? Color.FromArgb(109,118,127) : c,1);
                }
                else if (g is Mesh)
                {
                    if (!deleted) d.DrawMeshShaded((Mesh)g,mat);
                    else d.DrawMeshWires((Mesh)g,c,1);
                }
                else if (g is SubD)
                {
                    if (!deleted) d.DrawSubDShaded((SubD)g,mat);
                    else d.DrawSubDWires((SubD)g,c,2f);
                }
                else if (g is Curve) d.DrawCurve((Curve)g,c,width);
                else if (g is Point) d.DrawPoint(((Point)g).Location,PointStyle.SolidRound,unchanged ? 3f : 6f,c);
                else if (g is PointCloud) d.DrawPointCloud((PointCloud)g,unchanged ? 1f : 3f,c);
                else if (g is TextDot) d.DrawDot((TextDot)g,c,Color.Black,c);
                else if (g is Hatch) d.DrawHatch((Hatch)g,c,c);
                else if (g is AnnotationBase) d.DrawAnnotation((AnnotationBase)g,c);
                else if (part.Box.IsValid) d.DrawBox(part.Box,c,width);
            }
            finally { if (local) d.PopModelTransform(); }
        }

        protected override void DrawForeground(DrawEventArgs e)
        {
            if (!Matches(e)) return;
            var d = e.Display;
            int width = e.Viewport.Size.Width;
            string title = model.A.Code + " → " + model.B.Code;
            int span = 94;
            for (int i=0; i<3; i++) span += 64 + 8*totals[i].Length;
            bool compact = width < span + 126;
            if (compact) span = 94;
            if (width < 170) return;
            int x = width-span-12;
            var panel = Color.FromArgb(30,30,29);
            d.Draw2dRectangle(new Rectangle(x,12,span,30),panel,1,panel);
            d.Draw2dText(title,Color.White,new Point2d(x+47,27),true,13,"Segoe UI");
            if (compact) return;
            x += 94;
            for (int i=0; i<3; i++)
            {
                int w = 64 + 8*totals[i].Length;
                Color ink = Visible[i] ? Color.White : Color.Gray;
                var color = Visible[i] ? Colors[i] : Color.Gray;
                d.Draw2dRectangle(new Rectangle(x+5,23,8,8),color,1,color);
                string label = i == (int)Change.Modified && ShowBefore ? "原状" : Labels[i];
                d.Draw2dText(label + " " + totals[i],ink,new Point2d(x+(w+12)/2,27),true,12,"Microsoft YaHei UI");
                x += w;
            }
        }

        public void Dispose()
        {
            Enabled = false;
            items.Clear();
            foreach (var material in materials) material.Dispose();
        }
    }
}
