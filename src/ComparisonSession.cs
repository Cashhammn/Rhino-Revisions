using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Rhino;
using Rhino.Commands;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.UI;
using Color = System.Windows.Media.Color;

namespace RhinoTimeMachine
{
    // Modeless controller, one session per Rhino process. A user can orbit,
    // pan and zoom, but cannot pick invisible live objects through the overlay.
    internal sealed class ComparisonSession : MouseCallback
    {
        static ComparisonSession active;
        readonly uint document;
        readonly ModelComparison model;
        readonly ComparisonDisplay display;
        readonly Window window;
        readonly StackPanel root;
        readonly Dictionary<Guid,ViewportInfo> projections = new Dictionary<Guid,ViewportInfo>();
        readonly Window editor;
        readonly WindowState editorState;
        bool closing, returnToEditor = true;

        ComparisonSession(RhinoDoc doc, ModelComparison comparison, ResourceDictionary theme, Window expanded)
        {
            document = doc.RuntimeSerialNumber;
            model = comparison;
            using (var input = typeof(ComparisonSession).Assembly.GetManifestResourceStream("CompareWindow.xaml"))
                root = (StackPanel)XamlReader.Load(input);
            root.Resources.MergedDictionaries.Add(theme);
            window = new Window {
                Title = Brand.Caption("版本对比"), Icon = Brand.Mark, Content = root, Width = 326, SizeToContent = SizeToContent.Height,
                Background = (Brush)root.FindResource("Paper"), ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            new WindowInteropHelper(window).Owner = RhinoApp.MainWindowHandle();
            if (expanded != null && expanded.IsVisible && expanded.WindowState != WindowState.Minimized)
            {
                editor = expanded;
                editorState = editor.WindowState;
            }
            foreach (Change category in Enum.GetValues(typeof(Change)))
            {
                var i = (int)category;
                var filter = Box(category.ToString());
                var c = ComparisonDisplay.Colors[i];
                filter.Background = new SolidColorBrush(Color.FromRgb(c.R,c.G,c.B));
                filter.Click += delegate { display.Visible[i] = filter.IsChecked == true; Update(); };
            }
            Box("Before").Click += delegate { display.ShowBefore = Box("Before").IsChecked == true; Update(); };
            Box("FaceMode").Visibility = model.HasFaceDetails ? Visibility.Visible : Visibility.Collapsed;
            Box("FaceMode").Click += delegate {
                display.FaceMode = Box("FaceMode").IsChecked == true;
                Update();
            };
            Button("Reverse").Click += delegate { model.Reverse(); Update(); };
            Button("LocateChanges").Click += delegate { Locate(); };
            Button("Exit").Click += delegate { Exit(); };
            window.PreviewKeyDown += delegate(object s,KeyEventArgs e) {
                if (e.Key == Key.Escape) { e.Handled = true; Exit(); }
            };
            window.Closed += delegate { Cleanup(); };
            display = new ComparisonDisplay(document,model);
        }

        CheckBox Box(string key) { return (CheckBox)root.FindName(key); }
        Button Button(string key) { return (Button)root.FindName(key); }
        TextBlock Text(string key) { return (TextBlock)root.FindName(key); }

        internal static void Show(RhinoDoc doc, ModelComparison comparison, ResourceDictionary theme, Window expanded)
        {
            Stop();
            var session = new ComparisonSession(doc,comparison,theme,expanded);
            active = session;
            try { session.Start(doc); }
            catch
            {
                if (session.window.IsVisible) session.window.Close();
                else session.Cleanup();
                throw;
            }
        }

        internal static void Stop()
        {
            if (active == null || active.closing) return;
            active.returnToEditor = false;
            active.window.Close();
        }

        internal static System.Drawing.Bitmap CapturePreview(RhinoView view)
        {
            var session = active;
            if (session != null) session.display.Suspended = true;
            try { return view.CaptureToBitmap(new System.Drawing.Size(480,320),false,false,false); }
            finally { if (session != null) session.display.Suspended = false; }
        }

        void Start(RhinoDoc doc)
        {
            Update();
            if (editor != null) editor.WindowState = WindowState.Minimized;
            window.Show();
            // Place controls along the edge of the Rhino workspace, clear of
            // the central model. Convert physical screen coords to WPF units.
            var source = PresentationSource.FromVisual(window);
            var view = doc.Views.ActiveView;
            if (view != null && source != null && source.CompositionTarget != null)
            {
                var rect = view.ScreenRectangle;
                var area = System.Windows.Forms.Screen.FromRectangle(rect).WorkingArea;
                var convert = source.CompositionTarget.TransformFromDevice;
                window.Left = Math.Max(area.Left*convert.M11, Math.Min((rect.Left+14)*convert.M11,area.Right*convert.M11-window.ActualWidth));
                window.Top = Math.Max(area.Top*convert.M22, Math.Min((rect.Top+48)*convert.M22,area.Bottom*convert.M22-window.ActualHeight));
            }
            RhinoApp.EscapeKeyPressed += Escape;
            RhinoDoc.BeginSaveDocument += Saving;
            RhinoDoc.CloseDocument += ClosingDocument;
            RhinoDoc.BeginOpenDocument += Opening;
            RhinoDoc.ActiveDocumentChanged += ChangedDocument;
            Command.BeginCommand += BeginCommand;
            Enabled = true;
            display.Enabled = true;
            doc.Views.Redraw();
        }

        void Update()
        {
            Text("From").Text = "A   " + model.A.Code;
            Text("To").Text = "B   " + model.B.Code;
            Text("FromLine").Text = model.A.Branch;
            Text("ToLine").Text = model.B.Branch;
            Text("From").ToolTip = Text("FromLine").ToolTip = model.A.Detail;
            Text("To").ToolTip = Text("ToLine").ToolTip = model.B.Detail;
            display.Refresh();
            int changes = 0;
            foreach (Change kind in Enum.GetValues(typeof(Change)))
            {
                var filter = Box(kind.ToString());
                int count = display.Count(kind);
                filter.Tag = display.Total(kind);
                filter.IsEnabled = count > 0;
                AutomationProperties.SetName(filter, filter.Content + " " + display.Description(kind));
                if (kind != Change.Unchanged) changes += count;
            }
            Box("Before").Visibility = display.Count(Change.Modified) == 0 ? Visibility.Collapsed : Visibility.Visible;
            Box("Before").IsEnabled = display.Visible[(int)Change.Modified];
            Button("LocateChanges").IsEnabled = display.Changes.IsValid;
            var notes = new List<string>();
            if (changes == 0) notes.Add("两个版本没有检测到对象差异。");
            else if (!display.All.IsValid) notes.Add("请勾选要显示的对象。");
            if (model.Inferred) notes.Add("无共同对象 ID，已按同名同形或唯一同名同类推断匹配。");
            if (model.FaceFallback) notes.Add("部分多重曲面无法可靠匹配，已按整个对象显示。");
            if (model.ProxyCount > 0) notes.Add("部分对象仅能显示包围盒。");
            Text("Hint").Text = string.Join("\n",notes);
            Text("Hint").Visibility = notes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            var doc = RhinoDoc.FromRuntimeSerialNumber(document);
            if (display.Enabled && doc != null) doc.Views.Redraw();
        }

        void Locate()
        {
            var doc = RhinoDoc.FromRuntimeSerialNumber(document);
            var view = doc == null ? null : doc.Views.ActiveView;
            if (view == null || !display.Changes.IsValid) return;
            var vp = view.ActiveViewport;
            if (vp.ViewportType != ViewportType.StandardModelingViewport || vp.LockedProjection) return;
            if (!projections.ContainsKey(vp.Id)) projections.Add(vp.Id,new ViewportInfo(vp));
            var bounds = display.Changes;
            bounds.Inflate(Math.Max(doc.ModelAbsoluteTolerance * 10, bounds.Diagonal.Length * .04));
            vp.ZoomBoundingBox(bounds);
            view.Redraw();
        }

        protected override void OnMouseDown(MouseCallbackEventArgs e)
        {
            if (e.MouseButton == Rhino.UI.MouseButton.Left && e.View != null && e.View.Document.RuntimeSerialNumber == document &&
                e.View.MainViewport.ViewportType == ViewportType.StandardModelingViewport) e.Cancel = true;
        }
        protected override void OnMouseDoubleClick(MouseCallbackEventArgs e) { OnMouseDown(e); }
        void Escape(object sender, EventArgs args) { window.Dispatcher.BeginInvoke(new Action(Exit)); }
        void Exit()
        {
            if (closing) return;
            window.Close();
        }
        void Saving(object sender, DocumentSaveEventArgs e)
        {
            if (e.Document != null && e.Document.RuntimeSerialNumber == document) Stop();
        }
        void Opening(object sender, DocumentOpenEventArgs e)
        {
            if (e.Document == null || !e.Document.IsHeadless) Stop();
        }
        void ClosingDocument(object sender, DocumentEventArgs e)
        {
            if (e.Document != null && e.Document.RuntimeSerialNumber == document) Stop();
        }
        void ChangedDocument(object sender, DocumentEventArgs e)
        {
            if (RhinoDoc.ActiveDoc == null || RhinoDoc.ActiveDoc.RuntimeSerialNumber != document) Stop();
        }
        void BeginCommand(object sender, CommandEventArgs e)
        {
            if (e.DocumentRuntimeSerialNumber != 0 && e.DocumentRuntimeSerialNumber != document) return;
            switch (e.CommandEnglishName)
            {
                case "Zoom": case "ZoomExtents": case "Pan": case "RotateView":
                case "MaxViewport": case "SetDisplayMode": case "ViewCaptureToFile": case "ViewCaptureToClipboard":
                    return;
                default: Stop(); return;
            }
        }

        void Cleanup()
        {
            if (closing) return;
            closing = true;
            if (active == this) active = null;
            RhinoApp.EscapeKeyPressed -= Escape;
            RhinoDoc.BeginSaveDocument -= Saving;
            RhinoDoc.CloseDocument -= ClosingDocument;
            RhinoDoc.BeginOpenDocument -= Opening;
            RhinoDoc.ActiveDocumentChanged -= ChangedDocument;
            Command.BeginCommand -= BeginCommand;
            Enabled = false;
            display.Dispose();
            model.Dispose();
            try
            {
                var doc = RhinoDoc.FromRuntimeSerialNumber(document);
                if (!RhinoApp.IsClosing && doc != null && doc.IsAvailable)
                {
                    foreach (var item in projections)
                    {
                        var view = doc.Views.Find(item.Key);
                        if (view != null && view.ActiveViewport.Id == item.Key)
                            view.ActiveViewport.SetViewProjection(item.Value,true);
                    }
                    doc.Views.Redraw();
                }
            }
            finally
            {
                foreach (var p in projections.Values) p.Dispose();
                if (returnToEditor && editor != null && editor.IsLoaded && !RhinoApp.IsClosing)
                    editor.WindowState = editorState;
            }
        }
    }
}
