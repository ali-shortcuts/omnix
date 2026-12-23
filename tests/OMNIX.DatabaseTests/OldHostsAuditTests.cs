using System;
using System.IO;

// Old-code audit lane A (hosts, v0.2): structural gates for the three VSTO
// host projects (src/OMNIX.Excel|Word|PowerPoint), whose COM behaviour
// cannot execute on Linux. Pins the hardening fixes from the
// particle-by-particle old (1cec6c5) vs integrated (be606a7) audit so a
// silent revert fails here first. Real Office behaviour stays a
// real-machine gate; nothing here claims it.
internal static class OldHostsAuditTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")) &&
                Directory.Exists(Path.Combine(dir.FullName, "src", "OMNIX.Excel")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "OMNIX.sln")) ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    private static int At(string text, string needle)
    {
        return text.IndexOf(needle, StringComparison.Ordinal);
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;
        string root = RepoRoot();
        check(root != null, "old-hosts: repo root located");
        if (root == null) return;

        string[] hosts = { "Excel", "Word", "PowerPoint" };
        string[] ribbonIds =
        {
            "Microsoft.Excel.Workbook",
            "Microsoft.Word.Document",
            "Microsoft.PowerPoint.Presentation"
        };
        string[] paneFiles =
        {
            "ExcelTaskPaneService.cs",
            "WordTaskPaneService.cs",
            "PowerPointTaskPaneService.cs"
        };

        for (int i = 0; i < hosts.Length; i++)
        {
            string host = hosts[i];
            string dir = "src/OMNIX." + host + "/";
            string addin = Read(root, dir + "ThisAddIn.cs");
            string ribbon = Read(root, dir + "OmnixRibbon.cs");
            string ribbonXml = Read(root, dir + "OmnixRibbon.xml");
            string pane = Read(root, dir + paneFiles[i]);
            string csproj = Read(root, dir + "OMNIX." + host + ".csproj");
            string assemblyInfo = Read(root, dir + "Properties/AssemblyInfo.cs");
            string designer = Read(root, dir + "ThisAddIn.Designer.cs");
            string tag = "old-hosts " + host + ": ";

            // Every old host file is still present and compiled.
            check(addin.Length > 0 && ribbon.Length > 0 && ribbonXml.Length > 0 &&
                  pane.Length > 0 && csproj.Length > 0 && designer.Length > 0,
                tag + "all old host files present");
            check(csproj.Contains("<Compile Include=\"" + paneFiles[i] + "\" />") &&
                  csproj.Contains("<Compile Include=\"OmnixRibbon.cs\" />") &&
                  csproj.Contains("<Compile Include=\"ThisAddIn.cs\" />") &&
                  csproj.Contains("<Compile Include=\"ThisAddIn.Designer.cs\">"),
                tag + "csproj compiles pane/ribbon/addin/designer");
            check(csproj.Contains("<LoadBehavior>3</LoadBehavior>") &&
                  csproj.Contains("<LogicalName>OMNIX." + host + ".OmnixRibbon.xml</LogicalName>") &&
                  csproj.Contains("<OfficeApplication>" + host + "</OfficeApplication>"),
                tag + "LoadBehavior 3 + ribbon resource logical name");
            check(assemblyInfo.Contains("AssemblyVersion(\"0.2.0.0\")") &&
                  assemblyInfo.Contains("[assembly: ComVisible(false)]"),
                tag + "assembly v0.2 internal, ComVisible false");
            check(ribbon.Contains("\"" + ribbonIds[i] + "\"") &&
                  ribbon.Contains("\"OMNIX." + host + ".OmnixRibbon.xml\""),
                tag + "GetCustomUI ribbonID + resource name match csproj");
            check(ribbonXml.Contains("id=\"OmnixTab\"") &&
                  ribbonXml.Contains("insertAfterMso=\"TabHome\"") &&
                  ribbonXml.Contains("onLoad=\"Ribbon_Load\""),
                tag + "ribbon XML tab after Home with onLoad");

            // Startup/shutdown hardening.
            // One call site + the method definition = 2 occurrences.
            check(addin.Split(new[] { "SafeVersion()" }, StringSplitOptions.None).Length == 3,
                tag + "SafeVersion read once at startup");
            check(addin.Contains("orphan the previous pane service") &&
                  At(addin, "Panes.DisposeAll();") < At(addin, "Adapter = new " + host + "HostAdapter"),
                tag + "startup re-entry disposes previous pane service first");
            // Startup lane removed the unused shared gateway (each pane
            // builds its own); the old-hosts invariant that survives is
            // publish-after-construct for the shared history store.
            check(addin.Contains("if (SharedHistory != null) return;") &&
                  addin.Contains("var history = new ChatHistoryStore();") &&
                  !addin.Contains("SharedGateway"),
                tag + "shared history published only when constructed, no shared gateway");
            check(addin.Contains("!object.ReferenceEquals(_dispatcher, dispatcher)"),
                tag + "dispatcher handler unregistered from previous dispatcher");
            int shutdownAt = At(addin, "ThisAddIn_Shutdown begin");
            int disposeAt = addin.IndexOf("Panes.DisposeAll();", shutdownAt, StringComparison.Ordinal);
            int flushAt = addin.IndexOf("FlushPendingSave();", shutdownAt, StringComparison.Ordinal);
            int bugFlushAt = addin.IndexOf("BugMonitor.FlushPending();", shutdownAt, StringComparison.Ordinal);
            check(shutdownAt >= 0 && disposeAt > shutdownAt &&
                  flushAt > disposeAt && bugFlushAt > disposeAt,
                tag + "shutdown disposes panes before flushing settings/bugs");
            // Reused ribbon must also re-subscribe: Shutdown detached
            // its language/settings handlers, so reuse without
            // EnsureSubscriptions left a reloaded ribbon unlabelled.
            // All three hosts fixed (Word/PowerPoint lane C 0037,
            // Excel ported after; pinned strictly per host in
            // BughuntWordPpt0037Tests) — no either/or relaxation.
            check(!addin.Contains("if (Ribbon != null) return Ribbon;") &&
                  addin.Contains("Ribbon.EnsureSubscriptions();") &&
                  addin.Contains("return Ribbon;"),
                tag + "ribbon object reused and re-subscribed, no stacking");

            // Ribbon callback hardening.
            check(ribbon.Contains("only live relabel is lost") &&
                  ribbon.Contains("string.IsNullOrWhiteSpace(xml)"),
                tag + "language subscription guarded, empty ribbon XML rejected");
            check(!ribbon.Contains("using OMNIX.Core;"),
                tag + "dead using OMNIX.Core removed from ribbon");

            // Pane service hardening.
            check(pane.Contains("Partial attach") && pane.Contains("DetachEvents();\n                throw;"),
                tag + "partial AttachEvents rolls back subscriptions");
            check(pane.Contains("DetachEvents must never throw"),
                tag + "DetachEvents timer teardown cannot throw");
            check(pane.Contains("Stop only once the pane exists") &&
                  pane.Contains("if (_panes.ContainsKey(key)"),
                tag + "startup tick retries transient pane failure");
            check(pane.Contains("if (hostControl.IsDisposed)") &&
                  pane.Contains("do not resurrect a"),
                tag + "host disposed during Add does not resurrect dead pane");
            check(pane.Contains("WorkspaceController closing = null;") &&
                  At(pane, "closing.OnPaneClosing();") > At(pane, "foreach (var kv in _panes)"),
                tag + "OnPaneClosing called after _panes iteration");
            check(pane.Contains("Detach during DisposeAll failed"),
                tag + "DisposeAll survives a DetachEvents failure");
        }

        // Excel-only dead code: empty handlers removed with proof (no
        // other references in src/tests), rationale kept as a comment.
        string excelPane = Read(root, "src/OMNIX.Excel/ExcelTaskPaneService.cs");
        check(!excelPane.Contains("OnWindowDeactivate") &&
              !excelPane.Contains("WorkbookBeforeClose +=") &&
              !excelPane.Contains("WorkbookBeforeClose -=") &&
              excelPane.Contains("WorkbookBeforeClose is deliberately NOT subscribed"),
            "old-hosts Excel: dead empty WindowDeactivate/WorkbookBeforeClose removed");
        check(!excelPane.Contains("using System.Windows.Forms;"),
            "old-hosts Excel: dead WinForms using removed (Timer fully qualified)");

        // Designer shape: SmartTags exist for Excel/Word only.
        check(Read(root, "src/OMNIX.Excel/ThisAddIn.Designer.cs").Contains("VstoSmartTags") &&
              Read(root, "src/OMNIX.Word/ThisAddIn.Designer.cs").Contains("VstoSmartTags") &&
              !Read(root, "src/OMNIX.PowerPoint/ThisAddIn.Designer.cs").Contains("VstoSmartTags"),
            "old-hosts: Designer SmartTag shape per host unchanged");
    }
}
