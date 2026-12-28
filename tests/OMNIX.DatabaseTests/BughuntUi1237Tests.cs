using System;
using System.IO;

// Lane UI/installer/localization bug hunt 2026-12-24 12:37 Kabul
// (base 444bc39 ui1207): fresh particles. Source contracts for
// WPF/installer surfaces that cannot run on Linux.
internal static class BughuntUi1237Tests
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
        check(root != null, "ui1237: repo root found");
        if (root == null) return;
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string md = Read(root,
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string chat = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string about = Read(root,
            "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        string dialogs = Read(root,
            "src/OMNIX.Core/Ui/Dialogs/OmnixDialogs.cs");

        // Past 32k chars the streaming paint throttle skipped a
        // chunk and only re-checked the 1s flush when the NEXT
        // chunk arrived: a provider/tool pause left up to ~4k
        // received chars invisible indefinitely (copy showed more
        // than the pane). A timer must flush the dirty tail.
        check(Has(bubble, "_streamingFlushTimer") &&
              Has(bubble, "ScheduleStreamingFlush();"),
            "ui1237: throttled streaming tail flushes on a timer");

        // Link regex stopped at the first ')': Wikipedia-style
        // URLs with balanced parens opened a truncated wrong
        // page plus a stray literal ')', and [x](url "title")
        // never became a link at all.
        check(Has(md, @"(?:\([^()\s]{0,512}\)") &&
              Has(md, "\\s+(?:\"\"[^\"\""),
            "ui1237: markdown links keep balanced parens and title");

        // Any second pipe line containing "--" was eaten as the
        // table separator, silently dropping a data row such as
        // | a--b | x |; separator cells must be dashes/colons
        // only and match the header column count.
        check(Has(md, "IsTableSeparatorRow(lines[i + 1], headerCells.Length)"),
            "ui1237: table separator row validated per cell");

        // Columns past 32 were silently dropped while rows past
        // 40 got a "more" note; the user could not tell data was
        // hidden (copy still carries the full text).
        check(Has(md, "widest > cols") &&
              Has(md, "\"S.Review.More\""),
            "ui1237: hidden table columns announced");

        // Opening the model overflow submenu built a MenuItem for
        // EVERY omitted model (500 x 100 providers): the freeze
        // the 200 cap exists to prevent, one click later. Chunk
        // it lazily like All-chats already does.
        check(Has(chat, "AddModelOverflowChunks("),
            "ui1237: model overflow submenu chunked lazily");

        // Sub-11px text survived outside the files ui0137
        // scanned (table note 10, transcript header 10.5,
        // write-preview undo line 10.5) against Ali's larger
        // fa/en letters rule.
        check(!Has(md, "FontSize = 10 }") &&
              !Has(chat, "FontSize = 10.5") &&
              !Has(dialogs, ", 10.5, dim: true"),
            "ui1237: no sub-11px text in lane surfaces");

        // Click-to-copy failure was silent (log only) in the
        // bubble and in About copy/open: the click looked
        // successful while the clipboard/folder never changed.
        check(Has(bubble, "\"S.Chat.CopyFailed\"") &&
              Has(about, "DiagnosticsStatus.Text =\n                    Localization.Strings.T(\"S.Chat.CopyFailed\")") &&
              Has(about, "DiagnosticsStatus.Text =\n                    Localization.Strings.T(\"S.About.LinkFailed\", Lang)"),
            "ui1237: copy/open failures visible, not silent");
    }
}
