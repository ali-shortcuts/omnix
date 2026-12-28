using System;
using System.IO;

// Lane UI/installer bug hunt 2026-12-24 16:07 Kabul: merge of the
// dirty ui1407 + ui1437 lanes (both base e26e8cc) plus merge-seam
// regressions. Source contracts for WPF surfaces that cannot run
// on Linux.
internal static class BughuntUi1607Tests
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
        check(root != null, "ui1607: repo root found");
        if (root == null) return;
        string md = Read(root,
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string chat = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");

        // Merge seam: ui1407 TryQuoteLine treated ">= 90%" at
        // line start as a quote; ui1437 had guarded comparisons.
        check(md.IndexOf("trimmed.StartsWith(\">=\")",
                  StringComparison.Ordinal) >= 0,
            "ui1607: >= comparison is not a quote");

        // Merge seam: both lanes registered the MessagesScroll
        // drag handlers; auto-merge kept both copies, so every
        // move/up fired twice.
        check(Count(chat,
                  "MessagesScroll.PreviewMouseMove += OnSelectionMouseMove;") == 1 &&
              Count(chat,
                  "MessagesScroll.PreviewMouseLeftButtonUp += OnSelectionMouseUp;") == 1 &&
              chat.IndexOf("LostMouseCapture",
                  StringComparison.Ordinal) >= 0,
            "ui1607: drag handlers registered once, capture loss kept");

        // Merge seam: UnderscoreBold was collected twice (once
        // per lane), doubling its match tokens.
        check(Count(md,
                  "CollectMatches(matches, UnderscoreBold.Matches(text)") == 1,
            "ui1607: underscore bold collected once");

        // Merged inline engine keeps both lanes: flanking
        // guards + escape protection + autolinks together.
        check(md.IndexOf(@"\*\*(?!\s)", StringComparison.Ordinal) >= 0 &&
              md.IndexOf("ProtectEscapedPunctuation(",
                  StringComparison.Ordinal) >= 0 &&
              md.IndexOf("CollectAutolinks(matches, text)",
                  StringComparison.Ordinal) >= 0 &&
              md.IndexOf("IsSetextUnderline(lines[i]",
                  StringComparison.Ordinal) >= 0 &&
              md.IndexOf("IsBlockStart(lines, i)",
                  StringComparison.Ordinal) >= 0,
            "ui1607: flanking, escapes, autolinks, setext coexist");
    }
}
