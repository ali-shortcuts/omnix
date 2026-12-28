using System;
using System.IO;

// Lane UI/installer bug hunt 2026-12-24 17:07 Kabul (re-dispatch).
// Source contracts for WPF surfaces that cannot run on Linux,
// following the ui1607 harness shape.
internal static class BughuntUi1707Tests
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
        check(root != null, "ui1707: repo root found");
        if (root == null) return;
        string md = Read(root,
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");

        // Entity decoding ran AFTER the bidi-spoofing strip, so
        // "&#x202E;" in model prose decoded into a live RLO in
        // the bubble (and &#x2066; an unbalanced isolate, &#0;
        // a NUL). Entities must decode segment-wise and any
        // entity resolving to a format/control/surrogate char
        // stays literal text.
        check(md.IndexOf("EntityPattern", StringComparison.Ordinal) >= 0 &&
              md.IndexOf("IsUnsafeDecodedEntity",
                  StringComparison.Ordinal) >= 0,
            "ui1707: entity decode cannot reintroduce bidi controls");

        // SplitRow toggled code state per backtick char, so a
        // double-backtick cell (``a|b``) split at the pipe and
        // an unmatched backtick merged every later cell. Code
        // spans are run-length aware with a closing-run lookup.
        check(md.IndexOf("FindCodeSpanClose",
                  StringComparison.Ordinal) >= 0 &&
              md.IndexOf("inCodeSpan = !inCodeSpan",
                  StringComparison.Ordinal) < 0,
            "ui1707: table split is code-span run-length aware");

        // A data row wider than the header widened the table
        // but the header row kept fewer cells than columns
        // (misaligned/empty header), and separator alignment
        // (:---:) was parsed then thrown away.
        check(md.IndexOf("ParseTableAlignments",
                  StringComparison.Ordinal) >= 0 &&
              md.IndexOf("for (int c = header.Length; c < cols; c++)",
                  StringComparison.Ordinal) >= 0,
            "ui1707: table header padded, separator alignment kept");

        // Hard line breaks (trailing backslash or two spaces)
        // were trimmed away in paragraph merging, showing a
        // literal "\" and joining lines the model split.
        check(md.IndexOf("JoinParagraphLines",
                  StringComparison.Ordinal) >= 0 &&
              md.IndexOf("new LineBreak()",
                  StringComparison.Ordinal) >= 0,
            "ui1707: markdown hard line breaks render as breaks");

        // "- [ ]" (empty task) showed a bullet plus raw "[ ]",
        // and numbered tasks "1. [x] done" got no checkbox.
        // One shared task-marker helper for both list kinds.
        check(Count(md, "TryTaskMarker(") >= 3,
            "ui1707: empty and numbered task items get checkboxes");

        // Tab-separated rules ("-\t-\t-") are horizontal rules
        // in CommonMark; only spaces were allowed between the
        // rule characters, so they rendered as raw text.
        check(md.IndexOf("ch != ' ' && ch != '\\t'",
                  StringComparison.Ordinal) >= 0,
            "ui1707: tab-separated horizontal rule recognised");

        // Link titles in single quotes or parentheses
        // ([t](url 'title')) rendered as raw markdown, and an
        // empty-label image ![](url) never matched the link
        // pattern at all. Empty labels fall back to the URL so
        // the target is visible and clickable, never invisible.
        check(md.IndexOf("'[^'\\n]{0,200}'",
                  StringComparison.Ordinal) >= 0 &&
              md.IndexOf("if (label.Length == 0) label = url;",
                  StringComparison.Ordinal) >= 0,
            "ui1707: link title forms and empty-label links work");

        // Code highlighter: SQL "--" comments were treated as
        // code (default "//"), SQL/VBA keywords matched
        // case-sensitively ("select"/"dim" unhighlighted), and
        // the VBA apostrophe comment was swallowed by the
        // string-quote scanner.
        check(md.IndexOf("langNorm == \"sql\") ? \"--\"",
                  StringComparison.Ordinal) >= 0 &&
              md.IndexOf("ignoreCase", StringComparison.Ordinal) >= 0 &&
              md.IndexOf("IndexOfComment(line, commentToken, quoteChars)",
                  StringComparison.Ordinal) >= 0,
            "ui1707: SQL/VBA comments and keyword case handled");
    }
}
