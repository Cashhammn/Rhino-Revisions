using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;
using Rhino;
using Rhino.Commands;
using Rhino.PlugIns;
using Rhino.UI;

[assembly: AssemblyTitle(RhinoTimeMachine.Brand.Name)]
[assembly: AssemblyDescription(RhinoTimeMachine.Brand.Name + " · Rhino 9 本地模型版本管理与对比")]
[assembly: AssemblyCompany("RhinoTimeMachine")]
[assembly: AssemblyProduct(RhinoTimeMachine.Brand.Name)]
[assembly: AssemblyVersion("1.0.1.0")]
[assembly: AssemblyFileVersion("1.0.1.0")]
[assembly: AssemblyInformationalVersion("1.0.1")]
[assembly: ComVisible(false)]
[assembly: Guid("43eb1dd0-1447-48be-9d53-b6839c8ea22c")]

namespace RhinoTimeMachine
{
    public sealed class TimeMachinePlugin : PlugIn
    {
        private Icon icon;
        private SaveWatcher watcher;

        public override PlugInLoadTime LoadTime { get { return PlugInLoadTime.AtStartup; } }

        protected override LoadReturnCode OnLoad(ref string errorMessage)
        {
            if (RhinoApp.ExeVersion != 9)
            {
                errorMessage = "此版本仅适用于 Windows 版 Rhino 9。";
                return LoadReturnCode.ErrorShowDialog;
            }
            // Rhino 9.2 invalidates the HICON passed to RegisterPanel. Assign it
            // after registration and keep it alive for every instance of the tab.
            Panels.RegisterPanel(this, typeof(TimePanel), Brand.Name, null);
            icon = Brand.MakeIcon();
            Panels.ChangePanelIcon(typeof(TimePanel), icon);
            watcher = new SaveWatcher(null);
            watcher.Start();
            return LoadReturnCode.Success;
        }

        protected override void OnShutdown()
        {
            ComparisonSession.Stop();
            if (watcher != null) watcher.Dispose();
            if (icon != null) icon.Dispose();
            base.OnShutdown();
        }
    }

    [Guid("9543e5b3-4257-4b0f-858d-9c4a22264cf8")]
    public sealed class RhinoRevisionsCommand : Command
    {
        public override string EnglishName { get { return "RhinoRevisions"; } }
        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            Panels.OpenPanel(typeof(TimePanel));
            return Result.Success;
        }
    }

    internal sealed class SaveWatcher : IDisposable
    {
        internal static event Action<string, string, bool> Changed;
        readonly string home;
        uint modified, waiting;
        string savedPath;
        bool disposed;
        internal SaveWatcher(string archiveHome) { home = archiveHome; }

        internal void Start()
        {
            RhinoDoc.BeginSaveDocument += Saving;
            RhinoDoc.EndSaveDocument += Saved;
            RhinoDoc.ActiveDocumentChanged += OnDocument;
            RhinoDoc.EndOpenDocument += OnDocument;
            RhinoDoc.NewDocument += OnDocument;
        }

        public void Dispose()
        {
            disposed = true;
            RhinoApp.Idle -= AfterSave;
            RhinoDoc.BeginSaveDocument -= Saving;
            RhinoDoc.EndSaveDocument -= Saved;
            RhinoDoc.ActiveDocumentChanged -= OnDocument;
            RhinoDoc.EndOpenDocument -= OnDocument;
            RhinoDoc.NewDocument -= OnDocument;
        }

        internal static void Notify(string path, string status, bool error)
        {
            var handler = Changed;
            if (handler != null) handler(path, status, error);
            if (error) RhinoApp.WriteLine(Brand.Name + " | " + status);
        }

        static void OnDocument(object sender, DocumentEventArgs e)
        {
            Notify(null, null, false);
        }

        void Saving(object sender, DocumentSaveEventArgs e)
        {
            var doc = e.Document;
            if (ModelOps.Writing || e.ExportSelected || doc == null || doc.IsHeadless) return;
            modified = doc.Modified ? doc.RuntimeSerialNumber : 0;
        }

        void Saved(object sender, DocumentSaveEventArgs e)
        {
            var doc = e.Document;
            if (ModelOps.Writing || e.ExportSelected || doc == null || doc.IsHeadless) return;
            Notify(null, null, false);
            if (modified != doc.RuntimeSerialNumber) return;
            modified = 0;
            waiting = doc.RuntimeSerialNumber;
            savedPath = e.FileName;
            // EndSaveDocument can fire before Rhino finishes renaming its temporary file.
            RhinoApp.Idle -= AfterSave;
            RhinoApp.Idle += AfterSave;
        }

        internal void AfterSave(object sender, EventArgs e)
        {
            RhinoApp.Idle -= AfterSave;
            if (waiting == 0 || disposed) return;
            var serial = waiting;
            waiting = 0;
            try
            {
                var doc = RhinoDoc.ActiveDoc;
                if (doc == null || doc.RuntimeSerialNumber != serial || doc.Modified) return;
                string path = ModelOps.ProjectPath(doc);
                if (path == null || !Archive.Same(path, savedPath) || !File.Exists(path)) return;
                var arc = new Archive(path, home);
                if (!arc.Automatic || !Archive.Due(arc.Tip(arc.Read()), DateTime.UtcNow)) return;
                byte[] preview = ModelOps.Preview(doc, path);
                var ui = Dispatcher.CurrentDispatcher;
                var input = Archive.OpenSaved(path);
                Task.Run(delegate {
                    using (input) return arc.Save(input, Kind.Auto, "", preview);
                }).ContinueWith(task => {
                    var error = task.Exception;
                    if (disposed || ui.HasShutdownStarted) return;
                    ui.BeginInvoke(new Action(delegate {
                        if (disposed) return;
                        if (error != null) Notify(path, "自动存档失败 · " + error.GetBaseException().Message, true);
                        else if (task.Result != null) Notify(path, "自动存档完成 · " + task.Result.Code, false);
                    }));
                });
            }
            catch (Exception ex) { Notify(null, "自动存档失败 · " + ex.Message, true); }
        }
    }
}
