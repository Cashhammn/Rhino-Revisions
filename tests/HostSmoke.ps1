<#
Build a private x64 Rhino.Inside test host. The test-only .rhp must contain
public static void PluginSmoke.Run(Rhino.RhinoDoc doc, string workDir).
Throw on test failure. Never register the test assembly with Rhino's plug-in manager.
Only -Installed may load the production plugin from the current user's package folder.
Use -BuildOnly to check SDK references without starting Rhino or using a license.
#>
[CmdletBinding()]
param(
    [ValidateSet(9)][int]$RhinoVersion = 9,
    [string]$Plugin,
    [switch]$BuildOnly,
    [switch]$Installed,
    [switch]$CheckExample,
    [switch]$CheckBranchExample,
    [switch]$CheckTabIcon,
    [switch]$UseFramework,
    [ValidateRange(10, 900)][int]$TimeoutSeconds = 120
)

$ErrorActionPreference = 'Stop'
$rhinoSystem = Join-Path $env:ProgramFiles "Rhino $RhinoVersion\System"
$common = Join-Path $rhinoSystem 'RhinoCommon.dll'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $common)) { throw "Missing $common" }
if ($CheckTabIcon -and !$Installed) { throw '-CheckTabIcon requires -Installed.' }
if ($Installed) { $Plugin = "installed" }
elseif (-not $BuildOnly) {
    if (-not $Plugin) { throw 'Pass -Plugin with a test-only plugin build.' }
    $Plugin = (Resolve-Path -LiteralPath $Plugin).ProviderPath
}

$workDir = Join-Path ([IO.Path]::GetTempPath()) ("RhinoSmoke-$RhinoVersion-" + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($workDir)
Write-Host "Test files and logs: $workDir"
$source = Join-Path $workDir 'HostSmoke.cs'
$exe = Join-Path $workDir 'HostSmoke.exe'
@'
using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Rhino;
using Rhino.Runtime.InProcess;

internal static class HostSmoke
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetDllDirectory(string directory);

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            // Resolve the installed SDK before JIT compilation touches Rhino types.
            string system = args[0];
            if (!SetDllDirectory(system))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e) {
                string name = new AssemblyName(e.Name).Name + ".dll";
                string dll = Path.Combine(system, "netcore", name);
                if (Environment.Version.Major == 4 || !File.Exists(dll))
                    dll = Path.Combine(system, name);
                return File.Exists(dll) ? Assembly.LoadFrom(dll) : null;
            };
            string workDir = Directory.GetCurrentDirectory();
            Console.WriteLine("Starting " + system + ", CLR " + Environment.Version);
            Run(args[1], workDir, args.Length > 2 ? args[2] : null);
            File.WriteAllText(Path.Combine(workDir, "passed.txt"), "OK");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    static Window ExpandTree(RhinoCore core, object panel)
    {
        var root = (FrameworkElement)((UserControl)panel).Content;
        var expand = root.FindName("Expand") as Button;
        if (expand == null || !expand.IsEnabled || expand.Visibility != Visibility.Visible)
            throw new Exception("Missing or disabled tree button");
        expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int i=0; i<12; i++) { core.DoEvents(); core.DoIdle(); }
        var editor = (Window)panel.GetType().GetField("editor", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        if (editor == null || editor.WindowState == WindowState.Minimized) throw new Exception("Tree did not open");
        return editor;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run(string plugin, string workDir, string example)
    {
        using (var core = new RhinoCore(new[] { "/nosplash", "/notemplate" }, Rhino.Runtime.InProcess.WindowStyle.Hidden))
        {
            Console.WriteLine("Rhino " + RhinoApp.Version);
            if (plugin == "installed")
            {
                var id = new Guid("43eb1dd0-1447-48be-9d53-b6839c8ea22c");
                var panelId = new Guid("ff801df4-07fc-4424-b205-5b24b83db0ee");
                var loaded = Rhino.PlugIns.PlugIn.Find(id);
                Console.WriteLine("Loaded at startup: " + (loaded != null));
                if (loaded == null && Rhino.PlugIns.PlugIn.LoadPlugIn(id))
                    loaded = Rhino.PlugIns.PlugIn.Find(id);
                if (loaded == null)
                {
                    var package = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        @"McNeel\Rhinoceros\packages\9.0\RhinoTimeMachine\1.0.1\RhinoTimeMachine.rhp");
                    if (!File.Exists(package)) throw new FileNotFoundException(package);
                    Guid actual;
                    var result = Rhino.PlugIns.PlugIn.LoadPlugIn(package, out actual);
                    Console.WriteLine("Package load: " + result + " ID " + actual);
                    loaded = Rhino.PlugIns.PlugIn.Find(actual);
                }
                if (loaded == null) throw new Exception("Installed plugin not found. " + RhinoApp.CommandHistoryWindowText);
                Console.WriteLine("Assembly: " + loaded.GetType().Assembly.Location);
                if (loaded.GetType().Assembly.GetName().Version != new Version(1,0,1,0)) throw new Exception("Incorrect plugin version");
                int copies = 0;
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                    if (assembly.GetName().Name == loaded.GetType().Assembly.GetName().Name) copies++;
                if (copies != 1) throw new Exception("Loaded plug-in copies: " + copies);
                Console.WriteLine("PASS single loaded copy at startup");
                const string brand = "Rhino Revisions";
                if (loaded.Name != brand) throw new Exception("Unexpected plug-in name: " + loaded.Name);
                if (!Rhino.Commands.Command.IsCommand("RhinoRevisions") ||
                    Rhino.Commands.Command.LookupCommandId("RhinoRevisions", true) != new Guid("9543e5b3-4257-4b0f-858d-9c4a22264cf8"))
                    throw new Exception("RhinoRevisions missing or command ID changed");
                foreach (var name in new[]{"TimeMachine","TimeMachineTree","RhinoRevisionsTree"})
                    if (Rhino.Commands.Command.IsCommand(name)) throw new Exception("Retired command still registered: " + name);
                Console.WriteLine("PASS RhinoRevisions command ID preserved, all three retired commands absent");
                if (!String.IsNullOrEmpty(example))
                {
                    bool already;
                    if (RhinoDoc.Open(example, out already) == null) throw new Exception("Example failed to open");
                }
                else if (RhinoDoc.ActiveDoc == null) RhinoDoc.Create(null);
                // Finish startup and the RhinoCore window visibility transition
                // before invoking a panel command, just as in an interactive session.
                for (int i=0; i<15; i++) { core.DoEvents(); core.DoIdle(); }
                if (!RhinoApp.RunScript("_RhinoRevisions", false)) throw new Exception("Command failed");
                for (int i=0; i<15 && Rhino.UI.Panels.GetPanel(panelId, RhinoDoc.ActiveDoc) == null; i++)
                {
                    core.DoEvents();
                    core.DoIdle();
                }
                var view = Rhino.UI.Panels.GetPanel(panelId, RhinoDoc.ActiveDoc);
                if (view == null) throw new Exception("No panel. " + RhinoApp.CommandHistoryWindowText);
                Console.WriteLine("PASS installed command and panel: " + view.GetType().FullName);
                if (!String.IsNullOrEmpty(example))
                {
#if CHECK_TAB_ICON
                    var sizeChanges=TabIconSmoke.WatchSize(view);
#endif
                    for (int i=0; i<10; i++) { core.DoEvents(); core.DoIdle(); }
#if CHECK_TAB_ICON
                    if (sizeChanges()>12) throw new Exception("Unstable floating panel: "+sizeChanges()+" resizes");
                    Console.WriteLine("PASS stable panel size, "+sizeChanges()+" initial changes");
#endif
                    var field = view.GetType().BaseType.GetField("Timeline", BindingFlags.Instance | BindingFlags.NonPublic);
                    var list = field.GetValue(view);
                    var items = list.GetType().GetProperty("Items").GetValue(list, null);
                    int count = (int)items.GetType().GetProperty("Count").GetValue(items, null);
                    Console.WriteLine("Example versions: " + count);
                    if (count < 4) throw new Exception("Four example versions expected");
                    if (example.Contains(" - "))
                    {
                        var line = view.GetType().BaseType.GetProperty("ActiveLine", BindingFlags.Instance | BindingFlags.NonPublic);
                        if (count < 7 || (string)line.GetValue(view, null) != "桌夹款")
                            throw new Exception("Branch file did not reopen on the correct branch");
#if CHECK_TAB_ICON
                        TabIconSmoke.VerifyCompanion(view);
                        TabIconSmoke.Capture(core,view,Path.Combine(workDir,"InstalledSidebar.png"));
#endif
                        var window = ExpandTree(core, view);
                        if (window.Title != "版本与分支  ·  " + brand) throw new Exception("Wrong title: " + window.Title);
                        var expanded = window.Content;
                        if ((string)line.GetValue(expanded, null) != "桌夹款") throw new Exception("Editor on wrong branch");
                        var graph = view.GetType().BaseType.GetField("Graph",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(expanded);
                        var current = (int)graph.GetType().GetProperty("Current",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(graph,null);
                        if (current < 7) throw new Exception("Unexpected active branch tip.");
#if CHECK_TAB_ICON
                        TabIconSmoke.Capture(core,expanded,Path.Combine(workDir,"InstalledTree.png"));
                        TabIconSmoke.VerifyCompanion(view);
#endif
                        window.WindowState = WindowState.Minimized;
                        if (!Object.ReferenceEquals(ExpandTree(core,view),window)) throw new Exception("Button opened a second editor");
                        Console.WriteLine("PASS sidebar button opens and restores one tree with original branch history");
#if CHECK_TAB_ICON
                        TabIconSmoke.Compare(core,expanded,workDir);
                        Console.WriteLine("Verifying editor activation after returning from comparison");
                        if (!Object.ReferenceEquals(ExpandTree(core,view),window))
                            throw new Exception("Editor changed after comparison");
                        Console.WriteLine("PASS editor activation after comparison");
#endif
                        Console.WriteLine("Closing editor");
                        window.Close();
                        Console.WriteLine("PASS close editor");
                    }
                }
#if CHECK_TAB_ICON
                TabIconSmoke.Verify(core, panelId, workDir);
#endif
                Rhino.UI.Panels.ClosePanel(panelId);
                return;
            }
            var entry = Assembly.LoadFrom(plugin).GetType("PluginSmoke", true)
                .GetMethod("Run", BindingFlags.Static | BindingFlags.Public,
                           null, new[] { typeof(RhinoDoc), typeof(string) }, null);
            if (entry == null || entry.ReturnType != typeof(void))
                throw new MissingMethodException("Expected public static void PluginSmoke.Run(RhinoDoc, string).");
            using (var doc = RhinoDoc.CreateHeadless(null))
            {
                if (doc == null) throw new InvalidOperationException("Failed to create an empty Rhino document.");
                entry.Invoke(null, new object[] { doc, workDir });
            }
        }
    }
}
'@ | Set-Content -LiteralPath $source -Encoding UTF8
$wpf = Join-Path (Split-Path -Parent $csc) 'WPF'
$hostRefs = @('/reference:System.Xaml.dll', "/reference:$wpf\WindowsBase.dll",
    "/reference:$wpf\PresentationCore.dll", "/reference:$wpf\PresentationFramework.dll")
if ($CheckTabIcon) {
    $hostRefs += @('/define:CHECK_TAB_ICON', "$PSScriptRoot\TabIconSmoke.cs")
}
& $csc /nologo /codepage:65001 /target:exe /platform:x64 "/reference:$common" "/out:$exe" $source @hostRefs
if ($LASTEXITCODE -ne 0) { throw 'Could not build the test host.' }
if ($BuildOnly) { return }

$program = $exe
$arguments = ('"{0}" "{1}"' -f $rhinoSystem, $Plugin)
if ($CheckBranchExample) {
    $example = (Resolve-Path -LiteralPath "$PSScriptRoot\..\示例\分支演示\折臂台灯 - 桌夹款.3dm").ProviderPath
    $arguments += (' "{0}"' -f $example)
}
elseif ($CheckExample) {
    $example = (Resolve-Path -LiteralPath "$PSScriptRoot\..\示例\折臂台灯.3dm").ProviderPath
    $arguments += (' "{0}"' -f $example)
}
if (-not $UseFramework) {
    # Run the same IL under the installed Windows Desktop runtime.
    $program = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    $arguments = ('"{0}" ' -f $exe) + $arguments
    '{"runtimeOptions":{"tfm":"net8.0","rollForward":"LatestMajor","framework":{"name":"Microsoft.WindowsDesktop.App","version":"8.0.0"}}}' |
        Set-Content -LiteralPath (Join-Path $workDir 'HostSmoke.runtimeconfig.json') -Encoding ASCII
}
$stdout = Join-Path $workDir 'stdout.log'
$stderr = Join-Path $workDir 'stderr.log'
$process = Start-Process -FilePath $program -ArgumentList $arguments -WindowStyle Hidden `
    -WorkingDirectory $workDir -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
try {
    if (-not $process.WaitForExit(1000 * $TimeoutSeconds)) {
        $process.Kill()
        $process.WaitForExit()
        throw "Rhino test host timed out after $TimeoutSeconds seconds."
    }
    $process.WaitForExit()
    if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $workDir 'passed.txt'))) {
        throw "Rhino $RhinoVersion smoke test failed. Exit code $($process.ExitCode)."
    }
} finally {
    $process.Dispose()
    Get-Content -LiteralPath $stdout, $stderr | Write-Host
}
Write-Host "Rhino $RhinoVersion smoke test passed."
