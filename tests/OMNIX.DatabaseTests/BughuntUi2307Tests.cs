using System;
using System.IO;
using OMNIX.Core.Localization;
using OMNIX.Core.Util;

// Lane UI/installer bug hunt 2026-12-24 23:07 Kabul (fresh hunt
// after salvaging the cancelled 22:37 cycle). Pure-logic checks
// where pure, source contracts for WPF/Pascal surfaces.
internal static class BughuntUi2307Tests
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

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui2307: repo root found");
        if (root == null) return;
        string md = Read(root,
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string chat = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string settings = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string settingsXaml = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml");
        string about = Read(root,
            "src/OMNIX.Core/Ui/Views/AboutView.xaml");
        string dialogs = Read(root,
            "src/OMNIX.Core/Ui/Dialogs/OmnixDialogs.cs");
        string installer = Read(root, "installer/installer.iss");
        string sizeAudit = Read(root, "docs/SIZE-AUDIT.md");
        string en = Read(root,
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root,
            "src/OMNIX.Core/Localization/Strings-fa.xml");

        // --- Deceptive host: invisible/combining/control chars
        // before the dot rendered as google.com but broke the
        // domain token, so no real host was disclosed. ---
        string[] spoofs =
        {
            "google\uFE0F.com", "google\u034F.com",
            "google\u180B.com", "google\u180F.com",
            "google\u0301.com", "google\u0000.com",
            "google\u001B.com", "google\u007F.com"
        };
        bool allDisclose = true;
        foreach (string label in spoofs)
            if (BidiText.DeceptiveLinkHost(label,
                    "https://evil.example/") != "evil.example")
                allDisclose = false;
        check(allDisclose,
            "ui2307: invisible/combining host spoofs disclose");
        check(BidiText.DeceptiveLinkHost("google\uFE0F.com",
                  "https://google.com/") == null,
            "ui2307: honest invisible-char host stays quiet");

        // --- More dot look-alikes + styled-letter hosts. ---
        string[] dots =
        {
            "google\u2022com", "google\u22C5com",
            "google\u2219com", "google\u02D9com",
            "google\u1362com", "google\u1803com",
            "google\u166Ecom", "google\u104Bcom",
            "google\u2E31com", "google\uFE12com"
        };
        bool dotsDisclose = true;
        foreach (string label in dots)
            if (BidiText.DeceptiveLinkHost(label,
                    "https://evil.example/") != "evil.example")
                dotsDisclose = false;
        check(dotsDisclose,
            "ui2307: bullet/operator/full-stop dots disclose");
        check(BidiText.DeceptiveLinkHost(
                  "\U0001D420\U0001D428\U0001D428\U0001D420\U0001D425\U0001D41E.com",
                  "https://evil.example/") == "evil.example",
            "ui2307: math-bold host discloses");
        check(BidiText.DeceptiveLinkHost(
                  "\u24D6\u24DE\u24DE\u24D6\u24DB\u24D4.com",
                  "https://evil.example/") == "evil.example",
            "ui2307: circled-letter host discloses");
        check(BidiText.DeceptiveLinkHost("google.c\u0585m",
                  "https://evil.example/") == "evil.example",
            "ui2307: Armenian-letter TLD host discloses");

        // --- StripSpoofingControls: raw ESC/NUL/DEL/C1 and
        // reserved Default-Ignorables survived into copyable
        // code/approval text. ---
        check(BidiText.StripSpoofingControls(
                  "\u001B[31mred\u001B[0m") == "[31mred[0m",
            "ui2307: terminal escapes stripped");
        check(BidiText.StripSpoofingControls(
                  "a\u0000b\u007Fc\u0085d") == "abcd",
            "ui2307: NUL/DEL/C1 stripped");
        check(BidiText.StripSpoofingControls(
                  "a\U000E0002b\u2065c\uFFF0d") == "abcd",
            "ui2307: reserved default-ignorables stripped");
        check(BidiText.StripSpoofingControls("a\tb\nc\u200Cd") ==
              "a\tb\nc\u200Cd",
            "ui2307: tab/newline/ZWNJ preserved");

        // --- SafeDisplayName blank via U+180F / reserved. ---
        check(BidiText.SafeDisplayName("\u180F\u180F") == "",
            "ui2307: FVS4-only name is empty");
        check(BidiText.SafeDisplayName("gpt\u180F-4o") == "gpt-4o",
            "ui2307: FVS4 stripped from name");
        check(BidiText.SafeDisplayName("\u2065\U000E0000") == "",
            "ui2307: reserved-ignorable name is empty");

        // --- LTR isolate split units/formulas in Persian text. ---
        string faText = BidiText.ForUi(
            "\u0645\u0633\u0627\u062D\u062A m\u00B2 \u0648 " +
            "\u00B5s \u0648 a\u00B7b \u0648 \u221A2 ChatGPT\u2122",
            true);
        check(faText.Contains("\u2066m\u00B2\u2069") &&
              faText.Contains("\u2066\u00B5s\u2069") &&
              faText.Contains("\u2066a\u00B7b\u2069"),
            "ui2307: m2/mus/a-dot-b one LTR isolate");
        check(faText.Contains("\u2066\u221A2") &&
              faText.Contains("ChatGPT\u2122\u2069"),
            "ui2307: sqrt prefix and TM suffix isolated");

        // --- Direction: IPA/small-caps/Glagolitic/Old Turkic. ---
        check(TextDirection.FirstStrongIsRtl("\u025A") == false &&
              TextDirection.FirstStrongIsRtl("\u1D0F") == false &&
              TextDirection.FirstStrongIsRtl("\u2C00") == false &&
              TextDirection.FirstStrongIsRtl("\u1C80") == false,
            "ui2307: IPA/smallcap/Glagolitic/CyrExtC are LTR");
        check(TextDirection.FirstStrongIsRtl(
                  "\U00010C00") == true &&
              TextDirection.FirstStrongIsRtl(
                  "\U00010350") == false,
            "ui2307: Old Turkic RTL, Old Permic LTR");

        // --- AppDataPaths: drive-relative base is not rooted. ---
        check(AppDataPaths.ResolveBase("", "\\Users\\x", false,
                  "C:\\Temp") == "C:\\Temp",
            "ui2307: drive-relative profile falls to temp");
        check(AppDataPaths.ResolveBase("\\Users\\x",
                  "C:\\Users\\x", false, "C:\\Temp") ==
              Path.Combine("C:\\Users\\x", "AppData", "Local"),
            "ui2307: drive-relative known folder rejected");
        check(AppDataPaths.ResolveBase("\\\\server\\share\\AppData",
                  "", false, "C:\\Temp") ==
              "\\\\server\\share\\AppData",
            "ui2307: UNC known folder accepted");

        // --- Blockquote: inner doc lost theme brushes (black on
        // black in Dark) and bypassed the block cap. ---
        check(Has(md, "inner.Resources[entry.Key] = entry.Value"),
            "ui2307: quote inner doc copies theme resources");
        check(Has(md, "_sharedQuoteBlocks += inner.Blocks.Count") &&
              Has(md, "doc.Blocks.Count + _sharedQuoteBlocks"),
            "ui2307: quote blocks count toward render cap");

        // --- Italic/strike across a hard line break; www
        // autolink port/query/fragment; angle www/email. ---
        check(Has(md, @"(?:[^*]|\*\*[^*]+?\*\*)+?") &&
              Has(md, @"~~(?!\s)([^~]+?)(?<!\s)~~"),
            "ui2307: italic/strike span hard breaks");
        check(Has(md, @"www\.[A-Za-z0-9.-]{1,255}\.[A-Za-z]{2,24}(?:[:/?#]"),
            "ui2307: www autolink keeps port/query/fragment");
        check(Has(md, @"<(https?://[^\s<>]{1,2048}|www\."),
            "ui2307: angle www/email autolinks consume brackets");

        // --- Escape closing a popup cancelled write confirm. ---
        check(Has(chat, "EscapeFromOpenPopup(e)") &&
              Has(chat, "combo.IsDropDownOpen"),
            "ui2307: popup Escape does not cancel confirm");

        // --- Composer Send clipped at minimum pane width. ---
        check(Has(chat, "ModelMenuButton.MaxWidth = Math.Max(48,"),
            "ui2307: model button absorbs narrow-pane squeeze");

        // --- Show-more unthemed; ModelCombo raw remote ids;
        // About font; dialog panel clip. ---
        check(Has(settings, "FlatButton.Apply(showMore)"),
            "ui2307: show-more button themed");
        check(Has(settingsXaml, "SafeDisplayName") &&
              Has(settings, "SafeDisplayNameConverter"),
            "ui2307: model dropdown rows sanitized");
        check(Has(about, "FontFamily=\"Arial, Tahoma\""),
            "ui2307: About view font matches other views");
        check(Has(dialogs, "WorkArea.Width * 0.9) - 32"),
            "ui2307: dialog panel MinWidth accounts for margin");

        // --- Installer: fallback trees, pending writes, manifest
        // cap, empty registration key, silent-consent docs. ---
        check(Has(installer, "fallback LocalAppData OMNIX remains") &&
              Has(installer, "fallback Roaming OMNIX remains"),
            "ui2307: uninstall verify probes fallback trees");
        check(Has(installer,
                  "RemoveTreeWithRetry(ProfileDir +"),
            "ui2307: uninstall sweeps fallback trees");
        check(Has(installer,
                  "pending payload manifest could not be persisted"),
            "ui2307: pending manifest write guarded");
        check(Has(installer, "ManifestSize > 1048576"),
            "ui2307: payload manifest size capped");
        check(Has(installer,
                  "pending dev-cert thumbprint could not be persisted"),
            "ui2307: cert pending write checked");
        check(Has(installer, "Empty/partial own key"),
            "ui2307: empty registration key deleted");
        check(Has(sizeAudit, "/ALLOWVSTODOWNLOAD") &&
              Has(sizeAudit, "/ALLOWVSTOINSTALL"),
            "ui2307: silent consent switches documented");

        // --- Localization parity stays 428/428. ---
        int enKeys = en.Split(new[] { "x:Key=" },
            StringSplitOptions.None).Length - 1;
        int faKeys = fa.Split(new[] { "x:Key=" },
            StringSplitOptions.None).Length - 1;
        check(enKeys == 428 && faKeys == 428,
            "ui2307: localization keys 428/428 (en=" + enKeys +
            " fa=" + faKeys + ")");
    }
}
