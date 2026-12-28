using System;
using System.IO;
using OMNIX.Core.Ui;

// Task-pane chrome contract tests (v0.2): the Office title-bar
// "Task Pane Options" dropdown (Move/Resize/Close) and the X button
// are host chrome. The supported VSTO/COM CustomTaskPane surface has
// no member to hide or merge them, so OMNIX must (a) never hack
// Office chrome windows (no Win32 subclassing / SetWindowLong /
// registry or policy writes for this), and (b) mirror Close + dock
// actions in its own in-pane menu, applied by all three hosts
// through the supported Visible / DockPosition properties only.
// Evidence and sources: docs/ENGINEERING-PLAYBOOK.md, "Task-pane
// chrome is Office-owned".
internal static class PaneChromeTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")) &&
                File.Exists(Path.Combine(dir.FullName, "README.md")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        if (File.Exists(Path.Combine(cwd, "OMNIX.sln")))
            return cwd;
        return null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;
        string root = RepoRoot();
        check(root != null, "pane-chrome: repo root located for contract tests");
        if (root == null) return;

        // Pure-logic contract: menu order and localization keys.
        check(PaneChrome.MenuActions.Length == 5,
            "pane-chrome: menu offers Close + 3 dock actions + Default");
        check(PaneChrome.MenuActions[0] == PaneChromeAction.Close,
            "pane-chrome: Close pane is the first pane-menu action");
        check(PaneChrome.MenuActions[1] == PaneChromeAction.DockRight &&
              PaneChrome.MenuActions[2] == PaneChromeAction.DockLeft &&
              PaneChrome.MenuActions[3] == PaneChromeAction.Float,
            "pane-chrome: dock actions are right, left, float in order");
        check(PaneChrome.MenuKey == "S.Pane.Menu",
            "pane-chrome: submenu label key is S.Pane.Menu");
        check(PaneChrome.LocalizationKey(PaneChromeAction.Close) == "S.Pane.Close" &&
              PaneChrome.LocalizationKey(PaneChromeAction.DockRight) == "S.Pane.DockRight" &&
              PaneChrome.LocalizationKey(PaneChromeAction.DockLeft) == "S.Pane.DockLeft" &&
              PaneChrome.LocalizationKey(PaneChromeAction.Float) == "S.Pane.Float",
            "pane-chrome: every action maps to its S.Pane.* label key");
        check(!PaneChrome.IsDockAction(PaneChromeAction.Close) &&
              PaneChrome.IsDockAction(PaneChromeAction.DockRight) &&
              PaneChrome.IsDockAction(PaneChromeAction.DockLeft) &&
              PaneChrome.IsDockAction(PaneChromeAction.Float),
            "pane-chrome: only dock actions change DockPosition");

        // fa/en parity for the new labels (the localization gate also
        // enforces this; pin the exact keys here so a rename fails).
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");
        foreach (string key in new[]
            { "S.Pane.Menu", "S.Pane.Close", "S.Pane.DockRight",
              "S.Pane.DockLeft", "S.Pane.Float" })
        {
            check(en.Contains("x:Key=\"" + key + "\""),
                "pane-chrome: en label exists for " + key);
            check(fa.Contains("x:Key=\"" + key + "\""),
                "pane-chrome: fa label exists for " + key);
        }
        check(en.Contains(">Close pane<"),
            "pane-chrome: en Close label is the plain 'Close pane'");

        // In-pane menu wiring: submenu + items + handlers.
        string view = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string handlers = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        check(view.Contains("Header=\"{DynamicResource S.Pane.Menu}\"") &&
              view.Contains("AutomationProperties.AutomationId=\"OMNIX.PaneMenu\""),
            "pane-chrome: pane submenu is in the in-pane menu");
        foreach (string[] item in new[]
            {
                new[] { "S.Pane.Close", "OnMenuClosePane", "OMNIX.ClosePaneButton" },
                new[] { "S.Pane.DockRight", "OnMenuDockRight", "OMNIX.DockRightButton" },
                new[] { "S.Pane.DockLeft", "OnMenuDockLeft", "OMNIX.DockLeftButton" },
                new[] { "S.Pane.Float", "OnMenuFloatPane", "OMNIX.FloatPaneButton" },
            })
        {
            check(view.Contains("Header=\"{DynamicResource " + item[0] + "}\"") &&
                  view.Contains("Click=\"" + item[1] + "\"") &&
                  view.Contains("AutomationProperties.AutomationId=\"" + item[2] + "\""),
                "pane-chrome: menu item wired for " + item[0]);
            check(handlers.Contains("private void " + item[1] + "(object sender,RoutedEventArgs e)"),
                "pane-chrome: handler exists for " + item[1]);
        }
        check(handlers.Contains("_controller.RequestPaneChromeAction(action)"),
            "pane-chrome: menu forwards actions to the controller");

        // Controller: event, guarded request, dispose clears handler.
        string controller = Read(root, "src/OMNIX.Core/Ui/WorkspaceController.cs");
        check(controller.Contains("public event Action<PaneChromeAction> PaneChromeActionRequested;"),
            "pane-chrome: controller exposes the pane-chrome event");
        check(controller.Contains("public bool RequestPaneChromeAction(PaneChromeAction action)"),
            "pane-chrome: controller request method exists");
        check(controller.Contains("PaneChromeActionRequested = null;"),
            "pane-chrome: controller dispose drops the host handler");

        // All three hosts: subscribe + apply via supported properties.
        foreach (string[] host in new[]
            {
                new[] { "Excel", "src/OMNIX.Excel/ExcelTaskPaneService.cs" },
                new[] { "Word", "src/OMNIX.Word/WordTaskPaneService.cs" },
                new[] { "PowerPoint", "src/OMNIX.PowerPoint/PowerPointTaskPaneService.cs" },
            })
        {
            string service = Read(root, host[1]);
            check(service.Contains("controller.PaneChromeActionRequested +="),
                "pane-chrome: " + host[0] + " host subscribes to pane actions");
            check(service.Contains("private void ApplyPaneChromeAction("),
                "pane-chrome: " + host[0] + " host applies pane actions");
            check(service.Contains("case PaneChromeAction.Close:") &&
                  service.Contains("pane.Visible = false;"),
                "pane-chrome: " + host[0] + " Close hides via Visible=false (same as Office X)");
            check(service.Contains("msoCTPDockPositionRight") &&
                  service.Contains("msoCTPDockPositionLeft") &&
                  service.Contains("msoCTPDockPositionFloating"),
                "pane-chrome: " + host[0] + " dock right/left/float use supported DockPosition");
            // No chrome hacking, no dock restriction that would break
            // Move/accessibility, in any host.
            check(!service.Contains("SetWindowLong") &&
                  !service.Contains("SetWindowSubclass") &&
                  !service.Contains("msoCTPDockPositionRestrictNoChange"),
                "pane-chrome: " + host[0] + " host does not hack/restrict Office chrome");
        }

        // Core contract file ships in the product project and the
        // playbook records the evidence, so the next lane does not
        // re-litigate hiding the Office dropdown.
        string coreProject = Read(root, "src/OMNIX.Core/OMNIX.Core.csproj");
        check(coreProject.Contains("<Compile Include=\"Ui\\PaneChrome.cs\" />"),
            "pane-chrome: PaneChrome.cs is compiled into OMNIX.Core");
        string playbook = Read(root, "docs/ENGINEERING-PLAYBOOK.md");
        check(playbook.Contains("Task-pane chrome is Office-owned") &&
              playbook.Contains("CustomTaskPane") &&
              playbook.Contains("no supported"),
            "pane-chrome: playbook documents the Office-owned chrome evidence");
    }
}
