using System;
using System.IO;
using OMNIX.Core.Localization;

// Lane UI/installer bug hunt 2026-12-24 22:37 Kabul.
// Pure-logic checks where the logic is pure (BidiText),
// source contracts for WPF/Pascal/PowerShell surfaces that
// cannot run on Linux.
internal static class BughuntUi2237Tests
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

    private static string Section(string text, string start, string end)
    {
        int a = text.IndexOf(start, StringComparison.Ordinal);
        if (a < 0) return string.Empty;
        int b = text.IndexOf(end, a + start.Length,
            StringComparison.Ordinal);
        return b < 0 ? text.Substring(a) : text.Substring(a, b - a);
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui2237: repo root found");
        if (root == null) return;
        string settings = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string installer = Read(root, "installer/installer.iss");
        string package = Read(root, "build/package.ps1");
        string markdown = Read(root,
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string workspaceXaml = Read(root,
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml");
        string en = Read(root,
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root,
            "src/OMNIX.Core/Localization/Strings-fa.xml");

        // --- ApiType case/whitespace: the engine's ParseMode trims
        // and ignores case, so a stored "anthropic"/" Gemini "
        // (hand-edited/imported config) works until Settings opens:
        // exact == showed OpenAI and the next save silently flipped
        // the protocol. Settings must use the same predicate. ---
        check(!Has(settings, "ApiType == \"Anthropic\"") &&
              !Has(settings, "ApiType == \"Gemini\""),
            "ui2237: Settings ApiType not exact-case compared");
        check(Has(settings, "ApiTypeIndex("),
            "ui2237: Settings ApiType via shared index helper");

        // --- HKLM all-users verify blind spot: post-install verify
        // and maintenance audit HKLM, but VerifyUninstallComplete
        // probed HKCU only, so an all-users OMNIX key (add-in still
        // loading for everyone) reported a clean uninstall. ---
        string verify = Section(installer,
            "procedure VerifyUninstallComplete",
            "function GetCustomUninstallExitCode");
        check(Has(verify, "HKLM64") && Has(verify, "HKLM32"),
            "ui2237: uninstall verify probes HKLM both views");
        check(Has(verify, "all-users"),
            "ui2237: uninstall verify names all-users residue");

        // --- Other-install maintenance residue false positive: the
        // helper deliberately keeps another installation's task
        // (Pass), but verify flagged any TaskCache name, so this
        // uninstall reported residue + exit 10 for a task that is
        // not its own. ---
        check(Has(installer, "MaintenanceTaskKeptForOtherInstall"),
            "ui2237: kept-other-install task outcome recorded");
        check(Has(verify, "MaintenanceTaskKeptForOtherInstall"),
            "ui2237: uninstall verify honours kept other task");

        // --- Trust-pending masking: verify exit 21 + any deployment
        // failure read as trust-pending, including a MISSING or
        // unlaunchable trust helper (packaging bug), masking a
        // broken install as "just open Office once". Only a helper
        // that actually ran and refused is trust-pending. ---
        check(Has(installer, "DeploymentHelperRan"),
            "ui2237: deployment helper ran state tracked");
        check(Has(installer,
                  "(VerifyResultCode = 21) and DeploymentHelperRan"),
            "ui2237: trust-pending only when helper ran");

        // --- Upgrade orphan sweep: the payload manifest listed
        // top-level files only while [Files] recurses subdirs, and
        // the sweep rejected any name with a separator, so a dropped
        // subdir payload file survived every upgrade forever. ---
        string manifestGen = Section(package,
            "$payloadManifest = Join-Path",
            "[System.IO.File]::WriteAllText($payloadManifest");
        check(Has(manifestGen, "-Recurse -File") &&
              Has(manifestGen, "Substring($payload.Length"),
            "ui2237: payload manifest lists relative subdir paths");
        check(Has(installer, "SafePayloadRelativePath"),
            "ui2237: orphan sweep validates relative subpaths");
        check(!Has(installer,
                  "(Pos('\\', OrphanName) > 0) or"),
            "ui2237: orphan sweep no longer rejects subpaths");

        // --- Inline code across a soft line break: .+? cannot cross
        // \n, so a wrapped `dotnet\nbuild` rendered raw backticks
        // and formatting inside the supposed code was applied. ---
        check(Has(markdown, @"(?<!\\)(?<!`)(`+)([\s\S]+?)(?<!`)\1(?!`)"),
            "ui2237: inline code spans soft line breaks");

        // --- Pane focus/Tab-stop: the discovered-model select
        // button was IsTabStop=false (mouse-only selection), and
        // the collapsed About/Learn radios kept default tab stops
        // while checked. ---
        check(!Has(settings, "IsTabStop = false"),
            "ui2237: model select button is a tab stop");
        check(Has(workspaceXaml,
                  "x:Name=\"TabAbout\" Visibility=\"Collapsed\" IsTabStop=\"False\"") &&
              Has(workspaceXaml,
                  "x:Name=\"TabLearn\" Visibility=\"Collapsed\" IsTabStop=\"False\""),
            "ui2237: collapsed tab radios are not tab stops");

        // --- Deceptive-link dot look-alikes not yet normalised:
        // small full stop, Armenian full stop, Ethiopic wordspace
        // and runic single punctuation read as the host dot. ---
        check(BidiText.DeceptiveLinkHost(
                  "google\uFE52com", "https://evil.example/") ==
              "evil.example",
            "ui2237: small full stop host discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google\u0589com", "https://evil.example/") ==
              "evil.example",
            "ui2237: Armenian full stop host discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google\u1361com", "https://evil.example/") ==
              "evil.example",
            "ui2237: Ethiopic wordspace host discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google\u16EBcom", "https://evil.example/") ==
              "evil.example",
            "ui2237: runic punctuation host discloses");

        // --- Mongolian vowel separator U+180E (now Zs, not Format,
        // not Char.IsWhiteSpace) survived as a blank display name.
        check(BidiText.SafeDisplayName("\u180E\u180E") == "",
            "ui2237: Mongolian vowel separator name is empty");
        check(BidiText.SafeDisplayName("gpt\u180E-4o") == "gpt-4o",
            "ui2237: Mongolian vowel separator stripped");

        // --- Localization parity stays 428/428. ---
        int enKeys = en.Split(new[] { "x:Key=" },
            StringSplitOptions.None).Length - 1;
        int faKeys = fa.Split(new[] { "x:Key=" },
            StringSplitOptions.None).Length - 1;
        check(enKeys == 428 && faKeys == 428,
            "ui2237: localization keys 428/428 (en=" + enKeys +
            " fa=" + faKeys + ")");
    }
}
