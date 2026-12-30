using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace RhinoTimeMachine
{
    // All coordinates are in document space. Panning and repositioning are purely visual:
    // a wire is always derived from the stored parent, never from the closest rectangle.
    internal sealed class RevisionGraph : FrameworkElement
    {
        internal const double W = 248, H = 80, StepX = 286, StepY = 119;

        internal sealed class Node
        {
            internal Revision Item;
            internal Node Parent;
            internal List<Node> Children = new List<Node>();
            internal int Depth, Span, Start;
            internal Point Center;
            internal Rect Rect { get { return new Rect(Center.X - W / 2, Center.Y - H / 2, W, H); } }
        }

        readonly List<Node> nodes = new List<Node>();
        readonly Dictionary<int, Node> lookup = new Dictionary<int, Node>();
        readonly Dictionary<int, Vector> shifted = new Dictionary<int, Vector>();
        readonly HashSet<int> route = new HashSet<int>();
        readonly Dictionary<string, BitmapImage> photos = new Dictionary<string, BitmapImage>();
        readonly HashSet<string> loading = new HashSet<string>();
        internal bool LoadingPhotos { get { return loading.Count != 0; } }
        HashSet<int> matches;
        Node selected, hover, dragging;
        int current;
        Point offset, press, origin;
        double zoom = 1, toolsInset;
        bool moved, manualView, needsInitialFit;
        internal event Action<int> Pick, Inspect;
        internal event Action<bool> Context;
        internal event Action<double> ZoomChanged;
        internal double Zoom { get { return zoom; } }
        internal IList<Node> Nodes { get { return nodes.AsReadOnly(); } }
        internal int Selection { get { return selected == null ? 0 : selected.Item.Number; } }
        internal int Current { get { return current; } }
        internal int CompareBase { get; set; }

        // Branch names identify the different work files. Blue follows the
        // selected lineage. The current tip keeps its badge even on a different line.
        sealed class Paint
        {
            public readonly Brush Canvas, Dot, Tile, Border, Text, Secondary, Link, Route, Chip, Hover, Fade;
            public readonly Brush Selected = Solid(Brand.Blue), SelectedText = Brushes.White,
                SelectedDetail = Brushes.White, SelectedChip = Solid("#1553C5"),
                Badge = Solid("#15181E"), BadgeDot = Solid("#83B3FF"), Shadow = Solid("#0C000000");

            public Paint(bool dark)
            {
                var background = Solid(dark ? "#15171B" : "#F5F6F8");
                Canvas = background;
                var clear = background.Color;
                clear.A = 0;
                Fade = new LinearGradientBrush(clear, background.Color, new Point(0,0), new Point(0,1));
                Fade.Freeze();
                Dot = Solid(dark ? "#363A43" : "#D3D7DF");
                Tile = Solid(dark ? "#272A30" : "#FFFFFF");
                Border = Solid(dark ? "#555B68" : "#C9CDD5");
                Text = Solid(dark ? "#F7F8FA" : "#17191D");
                Secondary = Solid(dark ? "#B7BDCA" : "#5A606B");
                Chip = Solid(dark ? "#383D46" : "#EFF1F5");
                Link = Solid(dark ? "#858D9A" : "#838A97");
                Route = dark ? Solid("#6098FF") : Selected;
                Hover = Solid(dark ? "#A0BAE7" : "#659BFF");
            }

            static SolidColorBrush Solid(string hex)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                brush.Freeze();
                return brush;
            }
        }
        static readonly Paint Light = new Paint(false), Dark = new Paint(true);
        Paint paint = Light;
        static readonly Typeface Regular = new Typeface("Microsoft YaHei UI");
        static readonly Typeface Strong = new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-CN");

        internal RevisionGraph()
        {
            ClipToBounds = true;
            Focusable = true;
            Cursor = Cursors.Hand;
            SnapsToDevicePixels = false;
            AutomationProperties.SetName(this, "版本树");
            AutomationProperties.SetHelpText(this, "滚轮缩放，双击预览，右键管理。方向键选择版本，Enter 预览，Shift+F10 管理，Home 显示全部，End 回到当前版本");
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            IsKeyboardFocusWithinChanged += delegate { InvalidateVisual(); };
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            SizeChanged += delegate { Reframe(); };
        }

        // The grid and mouse surface extend behind the floating tools. Only
        // automatic framing and keyboard/toolbar zoom use the unobscured area.
        internal double ViewHeight { get { return Math.Max(0, ActualHeight - toolsInset); } }

        internal void ReserveTools(double inset)
        {
            if (toolsInset == inset) return;
            toolsInset = inset;
            Reframe();
        }

        void Reframe()
        {
            if (manualView) CenterOnSelection(false);
            else Fit(false);
        }

        internal void Theme(bool dark) { paint = dark ? Dark : Light; InvalidateVisual(); }

        internal void Load(IList<Revision> history, string branch, bool reset)
        {
            if (reset) { shifted.Clear(); manualView = false; photos.Clear(); }
            var head = Archive.Head(history,branch);
            current = head == null ? 0 : head.Number;
            hover = dragging = selected = null;
            matches = null;
            route.Clear();
            nodes.Clear();
            lookup.Clear();
            foreach (var r in history.OrderBy(x => x.Number))
            {
                var n = new Node { Item = r };
                if (lookup.TryGetValue(r.Parent, out n.Parent))
                {
                    n.Parent.Children.Add(n);
                    n.Depth = n.Parent.Depth + 1;
                }
                nodes.Add(n);
                lookup.Add(r.Number, n);
            }
            LayoutTree();
            Select(current, false);
            if (!manualView) Fit(false);
            else InvalidateVisual();
        }

        // Allocate a disjoint interval of leaf columns to every subtree. Process the
        // active continuation of each line first so a later main save stays on the left.
        void LayoutTree()
        {
            for (int i = nodes.Count - 1; i >= 0; i--)
            {
                var n = nodes[i];
                n.Span = Math.Max(1, n.Children.Sum(x => x.Span));
            }
            int start = 0;
            foreach (var n in nodes)
            {
                if (n.Parent == null) { n.Start = start; start += n.Span; }
                int first = n.Start;
                foreach (var child in n.Children.OrderBy(x => x.Item.Branch == n.Item.Branch ? 0 : 1))
                {
                    child.Start = first;
                    first += child.Span;
                }
                Vector delta;
                shifted.TryGetValue(n.Item.Number, out delta);
                n.Center = new Point((n.Start + (n.Span - 1) / 2.0) * StepX, n.Depth * StepY) + delta;
            }
        }

        internal void Reset()
        {
            shifted.Clear();
            LayoutTree();
            Fit(true);
        }

        internal void Select(int number, bool reveal)
        {
            lookup.TryGetValue(number, out selected);
            AutomationProperties.SetName(this, selected == null ? "版本树" : "版本树，已选 " + selected.Item.Detail);
            route.Clear();
            for (Node n = selected; n != null; n = n.Parent) route.Add(n.Item.Number);
            if (reveal) CenterOnSelection(false);
            InvalidateVisual();
        }

        internal void Highlights(IEnumerable<int> ids)
        {
            matches = ids == null ? null : new HashSet<int>(ids);
            InvalidateVisual();
        }

        internal Point Screen(Point world)
        {
            return new Point(world.X * zoom + offset.X, world.Y * zoom + offset.Y);
        }

        internal Node Hit(Point p)
        {
            if (p.Y >= ViewHeight) return null;
            var position = new Point((p.X-offset.X)/zoom, (p.Y-offset.Y)/zoom);
            if (selected != null && selected.Rect.Contains(position)) return selected;
            return nodes.LastOrDefault(n => n.Rect.Contains(position));
        }

        void RefreshScale()
        {
            if (ZoomChanged != null) ZoomChanged(zoom);
            InvalidateVisual();
        }

        internal void Fit(bool explicitFit)
        {
            manualView = false;
            needsInitialFit = nodes.Count > 0 && (ActualWidth < 5 || ViewHeight < 5);
            if (nodes.Count == 0 || needsInitialFit) { zoom = 1; RefreshScale(); return; }
            var bounds = Rect.Empty;
            foreach (var n in nodes) bounds.Union(n.Rect);
            var fit = Math.Min((ActualWidth - 26) / bounds.Width, (ViewHeight - 30) / bounds.Height);
            // Leave enough room around both the first and last card on typical
            // floating panels. For very long histories keep the current one legible.
            // A short floating pane can fit two adjacent tips at just under 50%.
            double minimum = ViewHeight < H ? Math.Max(.45, Math.Min(.50, (ActualWidth - 24)/bounds.Width)) : .50;
            zoom = Math.Max(explicitFit ? 0.035 : minimum, Math.Min(ActualWidth < 460 ? 1 : 1.2, fit));
            offset = new Point((ActualWidth - bounds.Width * zoom) / 2 - bounds.X * zoom,
                (ViewHeight - bounds.Height * zoom) / 2 - bounds.Y * zoom);
            if (!explicitFit) CenterOnSelection(false);
            RefreshScale();
        }

        internal void LocateSelection()
        {
            if (selected == null || ActualWidth <= 0 || ViewHeight <= 0) return;
            // A 100% card is wider than a narrow dock. Locate should still
            // bring the whole card into view. A click on the percentage is 1:1.
            var limit = Math.Min((ActualWidth - 24) / W, (ViewHeight - Math.Min(24,ViewHeight*.2)) / H);
            var next = Math.Max(.035, Math.Min(limit, zoom < .72 ? 1 : zoom));
            if (next != zoom) Magnify(next / zoom);
            CenterOnSelection(true);
        }

        internal void CenterOnSelection(bool force)
        {
            if (selected == null || ActualWidth <= 0 || ViewHeight <= 0) return;
            var p = Screen(selected.Center);
            double dx = W*zoom/2 + 12, dy = H*zoom/2 + 15;
            if (force || 2*dx >= ActualWidth) offset.X += ActualWidth / 2 - p.X;
            else offset.X += Math.Max(dx, Math.Min(p.X, ActualWidth - dx)) - p.X;
            if (force || 2*dy >= ViewHeight) offset.Y += ViewHeight / 2 - p.Y;
            else offset.Y += Math.Max(dy, Math.Min(p.Y, ViewHeight - dy)) - p.Y;
            InvalidateVisual();
        }

        internal void Magnify(double ratio, Point? center = null)
        {
            var pivot = center ?? new Point(ActualWidth / 2, ViewHeight / 2);
            var next = Math.Min(2.8, Math.Max(0.035, zoom * ratio));
            offset = pivot + (offset - pivot) * (next / zoom);
            manualView = true;
            zoom = next;
            RefreshScale();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            Magnify(Math.Pow(1.14, e.Delta / 120.0), e.GetPosition(this));
            e.Handled = true;
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            Focus();
            press = e.GetPosition(this);
            Node node = Hit(press);
            if (node != null && e.ChangedButton != MouseButton.Middle)
            {
                if (Pick != null) Pick(node.Item.Number);
                if (e.ChangedButton == MouseButton.Right)
                {
                    if (Context != null) Context(false);
                    e.Handled = true;
                    return;
                }
                if (e.ClickCount == 2)
                {
                    if (Inspect != null) Inspect(node.Item.Number);
                    e.Handled = true;
                    return;
                }
            }
            dragging = e.ChangedButton == MouseButton.Left ? node : null;
            origin = dragging == null ? offset : dragging.Center;
            moved = false;
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            if (IsMouseCaptured)
            {
                var diff = p - press;
                if (!moved && diff.Length < 4) return;
                moved = manualView = true;
                Cursor = Cursors.SizeAll;
                if (dragging == null) offset = origin + diff;
                else Move(dragging, origin + diff / zoom);
                InvalidateVisual();
                return;
            }
            var over = Hit(p);
            if (hover != over)
            {
                hover = over;
                ToolTip = over == null ? null : over.Item.Detail + "\n双击预览  ·  右键管理版本";
                InvalidateVisual();
            }
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (moved && dragging != null && Screen(dragging.Rect.BottomRight).Y >= ViewHeight)
                CenterOnSelection(false);
            dragging = null;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseLeave(MouseEventArgs e) { hover = null; ToolTip = null; InvalidateVisual(); }

        void Move(Node node, Point center)
        {
            node.Center = center;
            shifted[node.Item.Number] = center - new Point(
                (node.Start + (node.Span-1)/2.0) * StepX, node.Depth * StepY);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (selected != null && Keyboard.Modifiers == ModifierKeys.Control &&
                (e.Key == Key.Up || e.Key == Key.Down || e.Key == Key.Left || e.Key == Key.Right))
            {
                manualView = true;
                var delta = new Vector(e.Key == Key.Left ? -12 : e.Key == Key.Right ? 12 : 0,
                    e.Key == Key.Up ? -12 : e.Key == Key.Down ? 12 : 0);
                Move(selected, selected.Center + delta / zoom);
                CenterOnSelection(false);
            }
            else if (selected != null && Context != null && (e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
                Context(true);
            else if (e.Key == Key.Home) Fit(true);
            else if (e.Key == Key.Enter && selected != null && Inspect != null) Inspect(selected.Item.Number);
            else if (e.Key == Key.Add || e.Key == Key.OemPlus) Magnify(1.18);
            else if (e.Key == Key.Subtract || e.Key == Key.OemMinus) Magnify(1 / 1.18);
            else if (selected != null && Pick != null)
            {
                Node next = null;
                if (e.Key == Key.Up) next = selected.Parent;
                else if (e.Key == Key.Down) next = selected.Children.OrderBy(x=>x.Item.Branch == selected.Item.Branch ? 0 : 1).FirstOrDefault();
                else if (e.Key == Key.Left || e.Key == Key.Right)
                    next = nodes.Where(n => n.Depth == selected.Depth && (n.Center.X - selected.Center.X)*(e.Key == Key.Left ? -1 : 1) > 0)
                        .OrderBy(n => Math.Abs(n.Center.X - selected.Center.X)).FirstOrDefault();
                else if (e.Key == Key.End && lookup.ContainsKey(current)) next = lookup[current];
                else return;
                if (next != null)
                {
                    Pick(next.Item.Number);
                    if (e.Key == Key.End) LocateSelection();
                    else CenterOnSelection(false);
                }
            }
            else return;
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            // A docked panel can receive its model before the canvas has a size.
            if (needsInitialFit && !manualView && ActualWidth >= 5 && ViewHeight >= 5) Fit(false);
            dc.DrawRectangle(paint.Canvas, null, new Rect(RenderSize));
            if (ActualHeight <= 0 || ActualWidth <= 0) return;
            // Tile the grid using one frozen drawing rather than thousands of UI controls.
            double grid = Math.Max(12, 20 * zoom);
            var dots = new DrawingBrush(new GeometryDrawing(paint.Dot, null, new EllipseGeometry(new Point(1,1), .82, .82))) {
                TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, ViewboxUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(offset.X % grid, offset.Y % grid, grid, grid), Viewbox = new Rect(0,0,grid,grid)
            };
            dots.Freeze();
            dc.DrawRectangle(dots, null, new Rect(RenderSize));
            if (nodes.Count == 0 || ViewHeight <= 0) return;
            // Continue the dotted canvas behind the controls. Panned cards fade
            // out before their text can show through gaps between the pills.
            dc.PushClip(new RectangleGeometry(new Rect(0,0,ActualWidth,ViewHeight)));
            dc.PushTransform(new MatrixTransform(zoom,0,0,zoom,offset.X,offset.Y));
            var visible = new Rect(-offset.X/zoom, -offset.Y/zoom, ActualWidth/zoom, ViewHeight/zoom);
            visible.Inflate(10,10);
            // Draw the highlighted path last so a sibling cannot mask the shared stem.
            for (int pass=0; pass<2; pass++)
            foreach (var n in nodes)
            {
                if (n.Parent == null || route.Contains(n.Item.Number) != (pass == 1)) continue;
                if (Rect.Union(n.Parent.Rect, n.Rect).IntersectsWith(visible)) Wire(dc, n);
            }
            visiblePhotos.Clear();
            foreach (var n in nodes)
                if (n != selected && n.Rect.IntersectsWith(visible)) Card(dc,n);
            if (selected != null && selected.Rect.IntersectsWith(visible)) Card(dc,selected);
            dc.Pop();
            dc.DrawRectangle(paint.Fade, null, new Rect(0,ViewHeight - 9,ActualWidth,9));
            dc.Pop();
            if (photos.Count > Math.Max(64,visiblePhotos.Count))
                foreach (var key in photos.Keys.Where(k => !visiblePhotos.Contains(k)).ToArray()) photos.Remove(key);
        }

        void Wire(DrawingContext dc, Node child)
        {
            var a = child.Parent.Center + new Vector(0, H / 2 + 2);
            var b = child.Center - new Vector(0, H / 2 + (child == selected ? 7 : 3));
            bool highlighted = route.Contains(child.Item.Number);
            var pen = new Pen(highlighted ? paint.Route : paint.Link, Math.Max(1, Math.Min(1.45, 1 / zoom)) * (highlighted ? 2.1 : 1.4))
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin=PenLineJoin.Round };
            double mid = (a.Y + b.Y)/2;
            var line = new StreamGeometry();
            using (var g = line.Open())
            {
                g.BeginFigure(a, false, false);
                if (b.Y - a.Y < 17)
                {
                    var side = Math.Max(a.X, b.X) + W / 2 + 22;
                    g.BezierTo(a + new Vector(0,26), new Point(side, a.Y + 23), new Point(side,mid), true, true);
                    g.BezierTo(new Point(side,b.Y - 23), b - new Vector(0,26), b, true, true);
                }
                else if (Math.Abs(a.X - b.X) > 2)
                {
                    double rad = Math.Min(10, Math.Min((b.Y-a.Y)/3,Math.Abs(a.X-b.X)/2));
                    double k = Math.Sign(b.X-a.X)*rad;
                    g.LineTo(new Point(a.X,mid-rad),true,false);
                    g.QuadraticBezierTo(new Point(a.X,mid),new Point(a.X+k,mid),true,true);
                    g.LineTo(new Point(b.X-k,mid),true,false);
                    g.QuadraticBezierTo(new Point(b.X,mid),new Point(b.X,mid+rad),true,true);
                    g.LineTo(b,true,false);
                }
                else g.LineTo(b,true,false);
            }
            dc.DrawGeometry(null, pen, line);
            dc.DrawLine(pen, b-new Vector(4.2,5), b);
            dc.DrawLine(pen, b+new Vector(4.2,-5), b);
        }

        // A large history should not block the Rhino UI or decode every model preview.
        // Only visible cards ask for a thumbnail, with at most four reads in flight.
        readonly HashSet<string> visiblePhotos = new HashSet<string>();
        BitmapImage Thumbnail(Revision revision)
        {
            string key = revision.FilePath;
            if (String.IsNullOrEmpty(key)) return null;
            visiblePhotos.Add(key);
            BitmapImage found;
            if (photos.TryGetValue(key, out found)) return found;
            if (loading.Count >= 4 || !loading.Add(key)) return null;
            var dispatcher = Dispatcher;
            Task.Run(() => Row.ImageFor(revision, 144)).ContinueWith(task =>
            {
                var photo = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
                if (dispatcher.HasShutdownStarted) return;
                dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate {
                    loading.Remove(key);
                    photos[key] = photo;
                    InvalidateVisual();
                }));
            });
            return null;
        }

        void Card(DrawingContext dc, Node n)
        {
            var bounds = n.Rect;
            double x = bounds.Left, y = bounds.Top;
            bool active = current == n.Item.Number;
            bool hit = n == selected;
            Brush ink = hit ? paint.SelectedText : paint.Text;
            Brush detail = hit ? paint.SelectedDetail : paint.Secondary;
            bool pinned = n.Item.Number == CompareBase;
            bool dim = matches != null && !matches.Contains(n.Item.Number) && n != hover && !hit && !pinned;
            if (dim) dc.PushOpacity(.50);
            if (hit)
            {
                var ring = bounds;
                ring.Inflate(3.5,3.5);
                dc.DrawRoundedRectangle(null, new Pen(paint.Route, IsKeyboardFocusWithin ? 2.6 : 1.6), ring, 14,14);
            }
            else dc.DrawRoundedRectangle(paint.Shadow, null, new Rect(x,y+2,W,H),11,11);
            Brush outline = hit ? paint.Selected : n == hover ? paint.Hover : paint.Border;
            dc.DrawRoundedRectangle(hit ? paint.Selected : paint.Tile, new Pen(outline, 1.2), bounds, 11,11);

            // Keep labels legible as the canvas narrows. Never resize the node's hit
            // area when the picture arrives or the zoom crosses a detail threshold.
            bool showPicture = zoom >= .84 && !String.IsNullOrEmpty(n.Item.FilePath);
            double scale = Math.Max(1, Math.Min(showPicture ? 1.08 : 1.55, 1 / zoom));
            double left = x + 14, right = x + W - 14;
            if (showPicture)
            {
                var rect = new Rect(x+10, y+10, 62, 60);
                var photo = Thumbnail(n.Item);
                dc.DrawRoundedRectangle(hit ? paint.SelectedChip : paint.Chip, null, rect, 6,6);
                if (photo != null)
                    dc.DrawRoundedRectangle(new ImageBrush(photo) { Stretch = Stretch.UniformToFill }, null, rect, 6,6);
                else
                {
                    // Archive entries can legitimately have no preview.
                    var pen = new Pen(detail,1.45) { LineJoin = PenLineJoin.Round };
                    var c = new Point(rect.Left+31, rect.Top+30);
                    var poly = new StreamGeometry();
                    using(var path=poly.Open())
                    {
                        path.BeginFigure(c + new Vector(0,-13),false,true);
                        foreach(var v in new[] {new Vector(12,-6),new Vector(12,7),new Vector(0,13),new Vector(-12,7),new Vector(-12,-6)})
                            path.LineTo(c+v,true,false);
                        path.BeginFigure(c + new Vector(-12,-6),false,false);
                        path.LineTo(c,true,false);
                        path.LineTo(c + new Vector(12,-6),true,false);
                    }
                    dc.DrawGeometry(null,pen,poly);
                    dc.DrawLine(pen,c,c+new Vector(0,13));
                }
                left = rect.Right + 12;
            }
            double top = y + 40 - 24 * scale;
            double chip = (36 + 7 * (n.Item.Code.Length - 3)) * scale;
            double row = top + 2 * scale;
            dc.DrawRoundedRectangle(hit ? paint.SelectedChip : paint.Chip, null, new Rect(left,top,chip,21*scale),5,5);
            Label(dc,n.Item.Code, left+6*scale, row, chip-6*scale, 12*scale,ink,true);
            if (active)
            {
                double badge = right - 47*scale;
                dc.DrawRoundedRectangle(paint.Badge,null,new Rect(badge,top,47*scale,21*scale),11*scale,11*scale);
                dc.DrawEllipse(paint.BadgeDot,null,new Point(badge+10*scale,top+10.5*scale),2.7*scale,2.7*scale);
                Label(dc,"当前",badge+17*scale,row+.5*scale,28*scale,11*scale,Brushes.White,true);
            }
            double branchX = left + chip + 8*scale;
            double branchWidth = right - branchX - (active ? 53*scale : 0);
            if (branchWidth > 14*scale) Label(dc,n.Item.Branch,branchX,row,branchWidth,12*scale,detail,false);
            Label(dc,n.Item.Note.Replace('\n',' ').Replace('\r',' '),left,top+26*scale,right-left,15*scale,ink,true);
            if (n.Children.Count != 0)
                dc.DrawEllipse(paint.Tile, new Pen(route.Contains(n.Item.Number) ? paint.Route : paint.Link,1.8), new Point(n.Center.X,bounds.Bottom), 3.8,3.8);
            if (pinned || (hit && CompareBase != 0))
            {
                double r = Math.Min(19, Math.Max(12, 11/zoom));
                dc.DrawEllipse(paint.Badge, new Pen(paint.BadgeDot,1.6), new Point(x+4,y+4), r,r);
                Label(dc,pinned ? "A" : "B",x+4-r*.43,y+4-r*.82,2*r,1.12*r,paint.BadgeDot,true);
            }
            if (dim) dc.Pop();
        }

        void Label(DrawingContext dc, string text, double x, double y, double width, double size, Brush brush, bool bold)
        {
            var f = new FormattedText(text, Chinese, FlowDirection.LeftToRight, bold ? Strong : Regular, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
                { MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            dc.DrawText(f, new Point(x,y));
        }
    }
}
