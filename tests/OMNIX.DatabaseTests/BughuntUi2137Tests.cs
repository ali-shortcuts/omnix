using System;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Localization;

// Lane UI/installer bug hunt 2026-12-24 21:37 Kabul.
// Pure-logic checks where the logic is pure (BidiText), source
// contracts for WPF/Pascal surfaces that cannot run on Linux.
internal static class BughuntUi2137Tests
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
        check(root != null, "ui2137: repo root found");
        if (root == null) return;
        string md = Read(root,
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string installer = Read(root, "installer/installer.iss");
        string en = Read(root,
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root,
            "src/OMNIX.Core/Localization/Strings-fa.xml");

        // --- Deceptive-link label analysed raw while it renders
        // entity-decoded: no host was disclosed ---
        check(BidiText.DeceptiveLinkHost(
                  "google&#46;com", "https://evil.example/") ==
              "evil.example",
            "ui2137: entity dot in claimed host discloses");
        check(BidiText.DeceptiveLinkHost(
                  "&#103;oogle.com", "https://evil.example/") ==
              "evil.example",
            "ui2137: entity letter in claimed host discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google&#x2E;com", "https://evil.example/") ==
              "evil.example",
            "ui2137: hex entity dot discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google&#46;com", "https://google.com/") == null,
            "ui2137: honest entity host stays undisclosed");
        check(BidiText.DeceptiveLinkHost(
                  "support&#64;google.com",
                  "mailto:attacker@evil.example") ==
              "attacker@evil.example",
            "ui2137: entity at-sign in claimed mail discloses");

        // --- Look-alike / defanged dots read as a domain ---
        check(BidiText.DeceptiveLinkHost(
                  "google\u3002com", "https://evil.example/") ==
              "evil.example",
            "ui2137: ideographic dot host discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google\uFF0Ecom", "https://evil.example/") ==
              "evil.example",
            "ui2137: fullwidth dot host discloses");
        check(BidiText.DeceptiveLinkHost(
                  "\uFF47\uFF4F\uFF4F\uFF47\uFF4C\uFF45" +
                  "\uFF0E\uFF43\uFF4F\uFF4D",
                  "https://evil.example/") == "evil.example",
            "ui2137: fullwidth letters host discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google[.]com", "https://evil.example/") ==
              "evil.example",
            "ui2137: defanged bracket dot discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google(.)com", "https://evil.example/") ==
              "evil.example",
            "ui2137: defanged paren dot discloses");
        check(BidiText.DeceptiveLinkHost(
                  "Read more", "https://evil.example/") == null,
            "ui2137: plain label still undisclosed");

        // --- Remote display name of only invisible non-format
        // characters rendered as a blank menu row ---
        check(BidiText.SafeDisplayName("\uFE0F\uFE0F") == "",
            "ui2137: variation-selector-only name is empty");
        check(BidiText.SafeDisplayName("\u2800\u2800") == "",
            "ui2137: braille-blank-only name is empty");
        check(BidiText.SafeDisplayName("\u200C\u200D") == "",
            "ui2137: joiner-only name is empty");
        check(BidiText.SafeDisplayName("gpt\uFE0F-4o") == "gpt-4o",
            "ui2137: variation selector stripped from name");
        check(BidiText.SafeDisplayName(
                  "\u0645\u06CC\u200C\u0634\u0648\u062F") ==
              "\u0645\u06CC\u200C\u0634\u0648\u062F",
            "ui2137: inner ZWNJ in Persian name survives");

        // --- Bare autolink query kept literal &amp; ---
        check(Has(md, "DecodeLinkDestination(autoText)") &&
              Has(md, "AddLink(inlines, autoDecoded, autoUrl"),
            "ui2137: autolink entity-decoded like link destination");

        // --- Table borders / rule invisible on user bubble tint
        // (B.Border on B.BubbleUser = 1.56:1 Light, 1.22:1 Dark) ---
        check(Has(bubble, "_doc.Resources[\"B.Border\"] = userFg;"),
            "ui2137: user bubble remaps border to user foreground");

        // --- Stale residue report that cannot be deleted read
        // as a clean uninstall (exit 0, no message) ---
        check(Has(installer,
                  "not DeleteFile(ReportPath)") &&
              Has(installer, "stale uninstall residue report"),
            "ui2137: undeletable stale residue report is residue");

        // --- Localization parity stays exact ---
        int enKeys = Regex.Matches(en, "x:Key=\"").Count;
        int faKeys = Regex.Matches(fa, "x:Key=\"").Count;
        check(enKeys == 412 && faKeys == 412,
            "ui2137: fa/en key parity 412=412");
    }
}
