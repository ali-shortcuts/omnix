using System;
using System.IO;
using OMNIX.Core.Localization;

// Lane UI/installer bug hunt 2026-12-24 19:37 Kabul (re-dispatch).
// Pure-logic checks where the logic is pure (BidiText), source
// contracts for WPF surfaces that cannot run on Linux.
internal static class BughuntUi1937Tests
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
        check(root != null, "ui1937: repo root found");
        if (root == null) return;
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string chatXaml = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string settings = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string md = Read(root,
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");

        // >32k streaming answers showed RAW text: a model-supplied
        // U+202E visually reversed the bubble (bidi spoofing), and
        // the markdown-failure fallback did the same at any length.
        // The linear strip must run even when isolation is skipped
        // for performance; transcript streaming too.
        check(!Has(bubble, "? _rawText\n") &&
              Has(bubble, "StripSpoofingControls(_rawText)") &&
              Has(bubble, "new Run(Localization.BidiText.ForUi("),
            "ui1937: long streaming + markdown fallback strip bidi spoofing");
        check(Has(chat, "StripSpoofingControls(added)") &&
              Has(chat, "new Run(Localization.BidiText" +
                  ".StripSpoofingControls(text))"),
            "ui1937: transcript streaming strips bidi spoofing");

        // Deceptive link labels: [google.com](https://evil.example)
        // opened with no visible host (tooltip only, never seen on
        // touch/keyboard). Pure disclosure decision, unit-tested.
        check(BidiText.DeceptiveLinkHost("google.com",
                  "https://evil.example/login") == "evil.example",
            "ui1937: deceptive domain label discloses real host");
        check(BidiText.DeceptiveLinkHost("google.com",
                  "https://www.google.com/search") == null,
            "ui1937: honest domain label needs no disclosure");
        check(BidiText.DeceptiveLinkHost("google.com",
                  "https://google.com.evil.example/") ==
                  "google.com.evil.example",
            "ui1937: subdomain spoof discloses real host");
        check(BidiText.DeceptiveLinkHost("Click here",
                  "https://evil.example/") == null,
            "ui1937: plain label link unchanged");
        check(BidiText.DeceptiveLinkHost("support@google.com",
                  "mailto:attacker@evil.example") ==
                  "attacker@evil.example",
            "ui1937: deceptive mail label discloses real address");
        check(BidiText.DeceptiveLinkHost("https://google.com/login",
                  "https://evil.example/login") == "evil.example",
            "ui1937: deceptive URL label discloses real host");
        check(Has(md, "DeceptiveLinkHost(") &&
              Has(md, "\" (\" + disclose + \")\""),
            "ui1937: markdown link shows disclosed host visibly");

        check(!Has(md, "inlines.Add(href);\n            break;"),
            "ui1937: no stray break in AddLink (WPF compile)");

        // Remote model/provider names reached the UI raw: U+202E,
        // newlines and unbounded length in rows, menus, tooltips.
        check(BidiText.SafeDisplayName("gpt\u202Eevil\nname") ==
                  "gptevil name",
            "ui1937: remote name strips bidi/newline spoofing");
        check(BidiText.SafeDisplayName(new string('a', 500)).Length <= 121,
            "ui1937: remote name display length bounded");
        check(BidiText.SafeDisplayName("  model-x  ") == "model-x" &&
              BidiText.SafeDisplayName(null) == "",
            "ui1937: remote name trimmed, null-safe");
        check(Has(settings, "SafeDisplayName(result.ModelId)") &&
              Has(chat, "SafeDisplayName(current)") &&
              Has(chat, "SafeDisplayName(provider)") &&
              Has(chat, "SafeDisplayName(model)") &&
              Has(chat, "SafeDisplayName(captured)"),
            "ui1937: model/provider names sanitized at display sites");

        // U+E100 escape placeholders: a literal U+E100.. in model
        // text was restored into punctuation (corruption), even
        // with no backslash in the text at all.
        check(Has(md, "LiteralPlaceholderMarker") &&
              Has(md, "HasPlaceholderChar(text)"),
            "ui1937: literal U+E100 chars survive escape round-trip");

        // Oversized paste: warning ignored the selection being
        // replaced (false alarm), missed plain-Text clipboard
        // format, and never said how much was cut.
        check(Has(chat, "InputBox.SelectionLength") &&
              Has(chat, "DataFormats.Text") &&
              Has(chat, "S.Chat.PasteTruncated"),
            "ui1937: paste truncation warning exact + counted");
        check(Has(en, "x:Key=\"S.Chat.PasteTruncated\"") &&
              Has(fa, "x:Key=\"S.Chat.PasteTruncated\""),
            "ui1937: paste warning key in both languages");

        // Small dim text: 11px dim labels raised to 12, light-theme
        // dim strengthened (was 5.63:1 on white at 11px).
        check(Has(chatXaml,
                  "x:Name=\"ExecutionElapsed\" Grid.Column=\"0\" FontSize=\"12\"") &&
              Has(chatXaml,
                  "x:Name=\"ContextText\" Grid.Column=\"1\" Text=\"—\" FontSize=\"12\""),
            "ui1937: small dim status text raised to 12");
        string light = Read(root, "src/OMNIX.Core/Theming/Themes/Light.xaml");
        check(Has(light, "C.ForegroundDim\">#4E5464<"),
            "ui1937: light dim foreground contrast strengthened");
    }
}
