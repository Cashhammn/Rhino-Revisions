using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Bitmap = System.Drawing.Bitmap;
using Icon = System.Drawing.Icon;

namespace RhinoTimeMachine
{
    // Display text is independent of the package name, GUIDs and archive folder.
    internal static class Brand
    {
        internal const string Name = "Rhino Revisions";
        internal const string Blue = "#206CFE";
        internal static string Caption(string task) { return task + "  ·  " + Name; }

        // One vector drawing for the header, empty view, dialogs and Rhino tab.
        // A slightly heavier hairline survives reduction to a 16 px native tab.
        internal static readonly DrawingImage Mark = DrawMark(1.6);

        static DrawingImage DrawMark(double weight)
        {
            var drawing = new DrawingGroup();
            var blue = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Blue));
            var pen = new Pen(Brushes.White, weight) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            using (var dc = drawing.Open())
            {
                dc.DrawRoundedRectangle(blue, null, new Rect(0, 0, 36, 36), 9, 9);
                dc.DrawGeometry(null, pen, Geometry.Parse("M11,13 V23 M11,23 C11,15 26,21 26,13"));
                foreach (var center in new[] { new Point(11,10), new Point(11,26), new Point(26,10) })
                    dc.DrawEllipse(blue, pen, center, 3.2, 3.2);
            }
            var image = new DrawingImage(drawing);
            image.Freeze();
            return image;
        }

        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);
        internal static Icon MakeIcon()
        {
            const int size = 32;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) dc.DrawImage(DrawMark(2.2), new Rect(0,0,size,size));
            var pixels = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            pixels.Render(visual);
            using (var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
            {
                var data = bitmap.LockBits(new System.Drawing.Rectangle(0,0,size,size),
                    System.Drawing.Imaging.ImageLockMode.WriteOnly, bitmap.PixelFormat);
                try { pixels.CopyPixels(Int32Rect.Empty, data.Scan0, data.Stride * size, data.Stride); }
                finally { bitmap.UnlockBits(data); }
                var handle = bitmap.GetHicon();
                try { return (Icon)Icon.FromHandle(handle).Clone(); }
                finally { DestroyIcon(handle); }
            }
        }
    }
}
