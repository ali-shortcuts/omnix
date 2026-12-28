using System;
using System.IO;

// Lane UI/installer/localization bug hunt 2026-12-24 14:07 Kabul
// (base e26e8cc ui1307): fresh particles. Source contracts for
// WPF/installer surfaces that cannot run on Linux.
internal static class BughuntUi1407Tests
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
        check(root != null, "ui1407: repo root found");
        if (root == null) return;
        string md = Read(root,
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string trace = Read(root,
            "docs/REQUIREMENTS-TRACEABILITY.md");
        string gate = Read(root, "build/check-harness-preflight.py");
        string iss = Read(root, "installer/installer.iss");
        string chat = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");

        // Setext headings ("Title" over "===" / "---") rendered as
        // a paragraph with the underline showing, or title + HR.
        check(Has(md, "IsSetextUnderline(lines[i], out setextLevel)"),
            "ui1407: setext headings render as headings");

        // Only "> " opened a quote: ">text", ">> nested" and blank
        // ">" lines split the quote into raw paragraphs; inner
        // headings/lists/fences showed as literal markdown.
        check(Has(md, "TryQuoteLine(") && Has(md, "_quoteDepth"),
            "ui1407: quote forms and inner blocks render");

        // "+ item" bullets and tab-indented nesting were prose;
        // only "- "/"* " at space indent nested.
        check(Has(md,
              "TryBulletItem(line, out bulletIndent, out bulletItem)"),
            "ui1407: plus bullets and tab indent nest");

        // "1000. item" (4+ digit numbering) was a paragraph.
        check(Has(md, "[0-9]{1,9}"),
            "ui1407: numbered items beyond 999 render");

        // Bare URLs and <https://...> autolinks were dead text;
        // models emit them constantly.
        check(Has(md, "Autolink") && Has(md, "TrimAutolinkTail"),
            "ui1407: bare and angle autolinks clickable");

        // Double-backtick code spans (``a `b` c``) split at the
        // inner backtick; __bold__ showed literal underscores.
        check(Has(md, @"(?<!`)(`+)([\s\S]+?)(?<!`)\1(?!`)") &&
              Has(md, "UnderscoreBold"),
            "ui1407: multi-backtick spans and __bold__ render");

        // "## Title ##" showed the closing hashes.
        check(Has(md, "TrimHeadingClosingHashes"),
            "ui1407: heading closing hashes hidden");

        // A pipe inside an inline code cell (`a|b`) split the
        // table cell; single-column rows without pipes ended
        // the table early.
        check(Has(md, "FindCodeSpanClose") && Has(md, "int widest = header.Length;"),
            "ui1407: code pipes and one-column table rows");

        // Fence info "python title=x" / "{.python}" missed the
        // highlighter switch and rendered unhighlighted.
        check(Has(md, "info.Split") && Has(md, "language-"),
            "ui1407: fence language is first info token");

        // Every highlighted code block gained a trailing blank
        // line, and one giant fence was a single unbounded
        // paragraph (block cap counts it as one).
        check(Has(md, "isLastLine") && Has(md, "MaxCodeBlockChars"),
            "ui1407: code blocks bounded, no trailing blank line");

        // Escaped punctuation (\*not italic\*) formatted anyway
        // and showed backslashes; &amp;/&lt; entities showed raw.
        check(Has(md, "ProtectEscapedPunctuation") &&
              Has(md, "DecodePlainEntities"),
            "ui1407: escapes literal, entities decoded");

        // ui1307 added key 369 but traceability still claimed
        // 362: docs-count gate red since that commit.
        check(Has(trace, "428 keys") && !Has(trace, "362 keys"),
            "ui1407: traceability localization count current");

        // Harness gate still demanded the pre-ui1237 link regex
        // literal, so it failed on the current bounded pattern.
        check(!Has(gate, @"\[([^\[\]]{1,500})\]\(([^)]{1,2048})\)") &&
              Has(gate, "markdown link pattern bounded"),
            "ui1407: harness gate matches bounded link pattern");

        // Production upgrade deleted the dev-cert marker without
        // removing the cert it identifies: thumbprint lost, dev
        // cert trusted forever, uninstall reports clean.
        check(iss.IndexOf("remove-dev-cert.ps1",
                  StringComparison.Ordinal) >= 0 &&
              iss.IndexOf("remove-dev-cert.ps1",
                  StringComparison.Ordinal) <
              iss.IndexOf("Removed orphan dev-cert marker",
                  StringComparison.Ordinal),
            "ui1407: orphan dev cert removed before marker deleted");

        // RegisterHost deleted the working registration first and
        // discarded every RegWrite result: a failed write left
        // Office with no OMNIX tab and no rollback.
        check(Has(iss, "OldManifest") &&
              Has(iss, "restored previous registration") &&
              !Has(iss,
                "  RegWriteStringValue(HKCU, Key, 'Manifest', Manifest);"),
            "ui1407: registration writes checked, snapshot restored");

        // Empty/truncated new payload manifest made the orphan
        // sweep delete the just-installed payload; a failed
        // re-list append still deleted the pending manifest.
        check(Has(iss, "ManifestHasOmnixIdentity(CurrentPayloadFiles)") &&
              Has(iss, "KeepPendingManifest"),
            "ui1407: orphan sweep aborts on empty new manifest");

        // A surviving maintenance task passed as clean uninstall:
        // verify never probed it, and any schtasks query error
        // was logged as "absent".
        check(Has(iss, "maintenance task remains") &&
              Has(iss, "TaskCache"),
            "ui1407: maintenance task residue verified");

        // Helper PowerShell consoles were visible/closable even
        // in silent install/uninstall (only SW_SHOWNORMAL).
        check(!Has(iss, "SW_SHOWNORMAL"),
            "ui1407: helper consoles hidden in silent runs");

        // Office-running gate matched Excel in any session/user,
        // blocking install for a process that cannot lock files.
        check(Has(iss, "SESSIONNAME eq"),
            "ui1407: Office gate scoped to this session");

        // Drag selection captured the mouse on MessagesScroll
        // but move/up handlers lived on its descendants: capture
        // retargets mouse input to the capture element, so the
        // drag never updated and release was never seen.
        check(Has(chat, "MessagesScroll.PreviewMouseMove") &&
              Has(chat, "MessagesScroll.PreviewMouseLeftButtonUp"),
            "ui1407: drag handlers on the capture target");

        // Capture stolen mid-drag (dialog/Alt+Tab) left
        // _selectionDragging and the auto-scroll timer running.
        check(Has(chat, "LostMouseCapture"),
            "ui1407: lost capture ends drag selection");
    }
}
