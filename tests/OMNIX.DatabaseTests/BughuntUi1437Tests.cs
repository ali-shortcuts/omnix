using System;
using System.IO;

// Lane UI/installer bug hunt 2026-12-24 14:37 Kabul (base e26e8cc
// ui1307): fresh particles. Source contracts for WPF/installer
// surfaces that cannot run on Linux.
internal static class BughuntUi1437Tests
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
        check(root != null, "ui1437: repo root found");
        if (root == null) return;
        string md = Read(root,
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string iss = Read(root, "installer/installer.iss");
        string trace = Read(root,
            "docs/REQUIREMENTS-TRACEABILITY.md");
        string harness = Read(root,
            "build/check-harness-preflight.py");
        string chatView = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");

        // Double-backtick code spans (what models emit when the
        // code itself contains a backtick) paired the closing
        // run of one span with the opening run of the next:
        // "Use ``code`` and ``a ` b`` done" rendered " and " as
        // code and split the intended spans.
        check(Has(md, @"(?<!\\)(?<!`)(`+)([\s\S]+?)(?<!`)\1(?!`)") &&
              Has(md, "int codeRun = 0;"),
            "ui1437: double-backtick code spans keep run length");

        // A table or formula directly after a paragraph line (no
        // blank line) was swallowed into the paragraph: the
        // merge loop's IsBlockStart had no header+separator
        // lookahead and no formula prefix, so raw pipes/dashes
        // showed. Same for ">quoted", "+ item" continuations.
        check(Has(md, "IsBlockStart(lines, i)") &&
              Has(md, "IsTableSeparatorRow(lines[index + 1]"),
            "ui1437: table/formula after paragraph line breaks out");

        // Spaced multiplication became emphasis and the
        // operators vanished: "2 * 3 * 4" rendered italic " 3 ",
        // "x ** 2 ** y" bold. Delimiters need flanking guards.
        check(Has(md, @"\*\*\*(?!\s)") && Has(md, @"(?<!\s)\*\*\*") &&
              Has(md, @"\*\*(?!\s)") && Has(md, @"(?<!\s)\*\*") &&
              Has(md, @"\*(?!\s)") && Has(md, @"(?<!\s)\*(?!\*)") &&
              Has(md, @"~~(?!\s)") && Has(md, @"(?<!\s)~~"),
            "ui1437: spaced asterisks stay multiplication");

        // __bold__ / ___both___ rendered literally: only
        // underscore italic existed and \w includes '_', so the
        // italic pattern could not match inside __...__ either.
        check(Has(md, "UnderscoreBoldItalic") &&
              Has(md, "UnderscoreBold") &&
              Has(md, "CollectMatches(matches, UnderscoreBold.Matches(text)"),
            "ui1437: underscore bold renders");

        // Link colour was overwritten by the per-line tint:
        // TintInlines recursed into the Hyperlink span and set
        // the body foreground as a local value on its runs,
        // beating the inherited B.Link.
        check(Has(bubble, "preserveForeground") &&
              Has(bubble, "inline is Hyperlink"),
            "ui1437: line tint preserves link foreground");

        // Backslash-escaped markdown formatted anyway and the
        // backslashes leaked: \*literal\* became "\" + italic,
        // \[x](url) a live link. Escapes must mean literal.
        check(Has(md, "ProtectEscapedPunctuation(") &&
              Has(md, @"(?<!\\)!?\["),
            "ui1437: backslash escapes render literally");

        // Block particles: ">quoted" (no space), "+ item"
        // bullets and "## Title ##" closing hashes rendered
        // literally.
        check(Has(md, "TryQuoteLine(") &&
              Has(md, "TryBulletItem(") &&
              Has(md, "TrimHeadingClosingHashes("),
            "ui1437: quote/plus-bullet/closing-hash blocks render");

        // Dev-certificate rotation stranded the old certificate
        // forever: only the current marker thumbprint was ever
        // removed/verified, so a rotated or production upgrade
        // left the previous dev cert trusted after a "clean"
        // uninstall.
        check(Has(iss, "PreviousDevCertThumbprint") &&
              Has(iss, "dev-cert-thumbprint.pending.txt"),
            "ui1437: rotated dev certificate still removed");

        // Silent uninstall always exited 0 even with residue
        // (locked settings.dat with API keys): the only reports
        // were a suppressed message box and a Desktop file, so
        // automation believed OMNIX and its secrets were gone.
        check(Has(iss, "function GetCustomUninstallExitCode") &&
              Has(iss, "UninstallResidueFound"),
            "ui1437: silent uninstall residue exits nonzero");

        // Broken VSTO Runtime misdiagnosed as trust-pending:
        // presence was registry-only, so a surviving Version
        // key with VSTOInstaller.exe deleted skipped the
        // prerequisite and Setup exited 11 forever.
        check(Has(iss, "VstoInstallerExeExists") &&
              Has(iss, "Microsoft Shared\\VSTO\\10.0\\VSTOInstaller.exe"),
            "ui1437: VSTO runtime presence needs the installer exe");

        // ui1307 added the 369th localization key but left the
        // traceability doc claiming 362: docs-counts gate red.
        check(Has(trace, "412 keys") && !Has(trace, "362 keys"),
            "ui1437: traceability doc counts 412 keys");

        // The harness-preflight link-pattern needle still named
        // the pre-balanced-paren pattern, so the gate failed on
        // a pattern that is bounded and nest-free (red on base).
        check(Has(harness, @"\[([^\[\]]{0,500})\]\(([^()\s]{1,2048}"),
            "ui1437: harness gate tracks bounded link pattern");

        // All-chats Delete/overflow submenus destroyed
        // themselves on open: SubmenuOpened is a routed event,
        // so opening a child submenu bubbled to
        // OnAllChatsOpened, which cleared and rebuilt the whole
        // menu under the user's cursor.
        check(Has(chatView, "e.OriginalSource as MenuItem") &&
              Has(chatView, "source.Name != \"AllChatsMenuItem\""),
            "ui1437: all-chats child submenus survive opening");

        // Drag-selection starting on a bubble header/time/image
        // never extended: mouse capture went to MessagesScroll
        // but Move/Up handlers lived only on MessagesPanel, a
        // descendant outside the captured route.
        check(Has(chatView,
                "MessagesScroll.PreviewMouseMove += OnSelectionMouseMove;") &&
              Has(chatView,
                "MessagesScroll.PreviewMouseLeftButtonUp += OnSelectionMouseUp;"),
            "ui1437: header drag selection extends and releases");

        // Inline-confirm completion collapsed the border holding
        // the focused Apply/Cancel with no focus transfer, so
        // keyboard interaction restarted from a collapsed
        // element after every Apply/Cancel/Esc.
        check(Has(chatView, "InlineConfirmBorder.IsKeyboardFocusWithin"),
            "ui1437: inline confirm re-homes keyboard focus");
    }
}
