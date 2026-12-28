using System;
using System.IO;
using OMNIX.Core.Localization;

// Lane UI/installer bug hunt 2026-12-24 20:37 Kabul.
// Pure-logic checks where the logic is pure (BidiText), source
// contracts for WPF/PowerShell surfaces that cannot run on Linux.
internal static class BughuntUi2037Tests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "OMNIX.sln")) ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    private static bool Has(string text, string needle)
    {
        return text.IndexOf(needle, StringComparison.Ordinal) >= 0;
    }

    private static int Count(string text, string needle)
    {
        int n = 0, at = 0;
        while ((at = text.IndexOf(needle, at,
                   StringComparison.Ordinal)) >= 0)
        {
            n++;
            at += needle.Length;
        }
        return n;
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui2037: repo root found");
        if (root == null) return;
        string md = Read(root,
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string chat = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string controls = Read(root,
            "src/OMNIX.Core/Ui/Resources/Controls.xaml");
        string dialogs = Read(root,
            "src/OMNIX.Core/Ui/Dialogs/OmnixDialogs.cs");
        string about = Read(root,
            "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        string utils = Read(root, "src/OMNIX.Core/Util/Utils.cs");
        string removeCert = Read(root, "build/remove-dev-cert.ps1");

        // --- Deceptive-link disclosure bypasses (visible label
        // reads google.com, no host was disclosed) ---
        check(BidiText.DeceptiveLinkHost(
                  "google\u200C.com", "https://evil.example/") ==
              "evil.example",
            "ui2037: ZWNJ in claimed host still discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google**.**com", "https://evil.example/") ==
              "evil.example",
            "ui2037: emphasis around dot still discloses");
        check(BidiText.DeceptiveLinkHost(
                  "v0.2 google.com", "https://evil.example/") ==
              "evil.example",
            "ui2037: version token does not mask later host claim");
        check(BidiText.DeceptiveLinkHost(
                  "google.com", "mailto:attacker@evil.example") ==
              "attacker@evil.example",
            "ui2037: domain label on mailto discloses address");
        check(BidiText.DeceptiveLinkHost(
                  "v0.2 notes", "https://evil.example/") == null,
            "ui2037: plain version label stays undisclosed");
        check(BidiText.DeceptiveLinkHost(
                  "google.com", "https://google.com/") == null,
            "ui2037: honest host stays undisclosed");
        check(BidiText.DeceptiveLinkHost(
                  "google.com", "https:evil.example") == null,
            "ui2037: hostless URL never discloses empty host");

        // --- LTR phrase split at spaced operators / quoted word
        // in Persian text scrambled isolate order ---
        string fa1 = BidiText.IsolateLtr("شرط x = y است");
        check(Count(fa1, "\u2066") == 1 &&
              fa1.IndexOf("x = y", StringComparison.Ordinal) >= 0,
            "ui2037: spaced equals keeps one LTR isolate");
        string fa2 = BidiText.IsolateLtr("مدل input / output است");
        check(Count(fa2, "\u2066") == 1,
            "ui2037: spaced slash keeps one LTR isolate");
        string fa3 = BidiText.IsolateLtr("مسیر File -> Open است");
        check(Count(fa3, "\u2066") == 1,
            "ui2037: arrow path keeps one LTR isolate");
        string fa4 = BidiText.IsolateLtr("بگو click \"Save\" now لطفا");
        check(Count(fa4, "\u2066") == 1,
            "ui2037: quoted word keeps one LTR isolate");
        string fa5 = BidiText.IsolateLtr("GPT و Claude");
        check(Count(fa5, "\u2066") == 2,
            "ui2037: Persian conjunction still splits isolates");

        // --- Fenced/formula code kept bidi spoofing controls ---
        int codeAt = md.IndexOf("Block BuildCodeBlock",
            StringComparison.Ordinal);
        string codeRegion = codeAt >= 0
            ? md.Substring(codeAt, Math.Min(900, md.Length - codeAt))
            : string.Empty;
        check(Has(codeRegion, "StripSpoofingControls(code ??"),
            "ui2037: fenced code strips bidi spoofing controls");

        // --- Nested hyperlink inside hyperlink label ---
        check(Has(md, "suppressLinks") &&
              Has(md, "label, depth + 1, true"),
            "ui2037: link label cannot nest another hyperlink");

        // --- Clickable links the launcher refuses (dead clicks,
        // credentials in tooltip) share one validation ---
        check(Has(utils, "public static bool IsOpenable") &&
              Has(md, "ProcessLauncher.IsOpenable"),
            "ui2037: renderer and launcher share link validation");

        // --- Link destination entities (&amp; query) ---
        check(Has(md, "DecodeLinkDestination"),
            "ui2037: link destination entities decoded safely");

        // --- Bare autolink swallows Persian punctuation ---
        check(Has(md, "\\u060C") && Has(md, "TrimAutolinkTail"),
            "ui2037: autolink trims Persian sentence punctuation");

        // --- Elapsed clock reset on float/dock mid-request ---
        check(Has(chat, "StopElapsedTimer(clearWatch: false);\n                CompleteInlineConfirm") ||
              Has(chat, "_selectionDragging = false;\n                StopElapsedTimer(clearWatch: false)"),
            "ui2037: Unloaded keeps elapsed watch");
        check(Has(chat, "if (_busy) StartElapsedTimer();"),
            "ui2037: Loaded restarts elapsed timer while busy");

        // --- Long tooltips clipped instead of wrapped ---
        int tipAt = controls.IndexOf("TargetType=\"ToolTip\"",
            StringComparison.Ordinal);
        string tipRegion = tipAt >= 0
            ? controls.Substring(tipAt,
                Math.Min(1400, controls.Length - tipAt))
            : string.Empty;
        check(Has(tipRegion, "ContentTemplate") &&
              Has(tipRegion, "TextWrapping=\"Wrap\""),
            "ui2037: tooltip content wraps within max width");

        // --- Text import exact-boundary separator overflow ---
        check(Has(chat, "needsSeparator") &&
              Has(chat, "Environment.NewLine.Length"),
            "ui2037: import cap includes separator length");

        // --- Residual 11px dim text (ui1937 raised XAML only) ---
        check(!Has(bubble, "FontSize = 11,\n                FontWeight") &&
              Count(bubble, "FontSize = 12,") >= 5,
            "ui2037: code-built dim labels raised to 12px");

        // --- Minor bundle ---
        check(!Has(dialogs, "Math.Max(320,"),
            "ui2037: dialog height floor cannot exceed work area");
        check(!Has(about, "ToString(\"yyyyMMdd-HHmmss\")"),
            "ui2037: export filename uses invariant calendar");
        check(Has(chat, "bool wasExpanded"),
            "ui2037: inline-confirm expansion survives re-render");

        // --- Dev cert stranded when marker missing but cer present ---
        check(Has(removeCert, "marker-missing") &&
              Has(removeCert, "deriving thumbprint"),
            "ui2037: dev cert removed via cer when marker missing");

        // --- Payload helpers split-brain LOCALAPPDATA env tree ---
        foreach (string helper in new[]
                 {
                     "build/install-vsto-trust.ps1",
                     "build/install-maintenance-task.ps1",
                     "build/office-registration-maintenance.ps1",
                     "build/remove-dev-cert.ps1",
                     "build/post-install-verify.ps1"
                 })
        {
            string text = Read(root, helper);
            check(Has(text, "GetFolderPath('LocalApplicationData')"),
                "ui2037: helper uses known folder: " + helper);
        }

        // --- Empty GetFolderPath created relative OMNIX tree ---
        check(OMNIX.Core.Util.AppDataPaths.ResolveBase(
                  "C:\\Users\\u\\AppData\\Local", "C:\\Users\\u",
                  false, "C:\\Temp") ==
              "C:\\Users\\u\\AppData\\Local",
            "ui2037: rooted known folder wins");
        check(OMNIX.Core.Util.AppDataPaths.ResolveBase(
                  "", "C:\\Users\\u", true, "C:\\Temp") ==
              Path.Combine("C:\\Users\\u", "AppData", "Roaming"),
            "ui2037: empty known folder falls back to profile");
        check(OMNIX.Core.Util.AppDataPaths.ResolveBase(
                  "relative", "also-relative", false,
                  "C:\\Temp") == "C:\\Temp",
            "ui2037: relative bases never used");
        string appPaths = Read(root,
            "src/OMNIX.Core/Util/AppDataPaths.cs");
        check(appPaths.Length > 0 && Has(appPaths, "Fully qualified"),
            "ui2037: rooted app-data resolver exists");
        foreach (string site in new[]
                 {
                     "src/OMNIX.Core/Logging/Logger.cs",
                     "src/OMNIX.Core/Logging/BugMonitor.cs",
                     "src/OMNIX.Core/Agent/Database/LearningService.cs",
                     "src/OMNIX.Core/Agent/Database/RecipeMemory.cs",
                     "src/OMNIX.Core/Agent/SkillsPack.cs",
                     "src/OMNIX.Core/Context/CrossAppHandoff.cs",
                     "src/OMNIX.Core/Tools/ChangeJournal.cs"
                 })
        {
            string text = Read(root, site);
            check(Has(text, "AppDataPaths."),
                "ui2037: rooted resolver used: " + site);
        }
    }
}
