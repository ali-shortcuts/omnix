using System;
using System.IO;
using OMNIX.Core.Ui;

// Lane UI/installer bug hunt 2026-12-25 05:37 Kabul (base efe4a66).
// Backlog from ui0507 + fresh particle hunt:
//  1. ClickOnce cache manifest with a RELATIVE codebase (the
//     deployment manifest as shipped references
//     OMNIX.<Host>.dll.manifest relatively; no absolute install
//     path inside) was counted as another installation's and
//     skipped: own cache deployment reported clean. A UTF-16
//     manifest likewise matched nothing (NUL between chars).
//  2. Pending dev-cert line whose removal helper was missing /
//     failed at upgrade waited for uninstall or the next upgrade:
//     the logon maintenance task never retried it, so a rotated
//     dev certificate stayed trusted indefinitely.
//  3. Settings numeric fields: a Persian number pasted with bidi
//     marks (RLM/ALM/ZWNJ/BOM, routine from fa text) failed the
//     parse and silently reset the limit to the fallback;
//     business-locale text kept raw newlines/control chars that
//     are persisted and injected into prompts.
// Source-contract checks for the Inno/PowerShell surface.
internal static class BughuntUi0537Dec25Tests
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
        check(root != null, "ui0537dec25: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string maint = Read(root,
            "build/office-registration-maintenance.ps1");

        // 1. Relative-codebase cache manifest: identity match with
        // no absolute other-install reference counts as residue
        // (unknown is never absent); an explicit absolute path to
        // a different .vsto stays another installation's.
        check(Has(iss, "relative-codebase cache manifest"),
            "ui0537dec25: clickonce relative codebase counted");
        check(Has(iss, "Pos('OMNIX.' + Uppercase(Hosts[I]), Content)"),
            "ui0537dec25: clickonce identity from manifest name");
        check(Has(iss, "StringChange(Content, #0, '');"),
            "ui0537dec25: clickonce utf16 manifest nul-stripped");
        int scan = iss.IndexOf("function ClickOnceResidueInDir",
            StringComparison.Ordinal);
        int relative = scan < 0 ? -1 : iss.IndexOf(
            "relative-codebase cache manifest", scan,
            StringComparison.Ordinal);
        check(relative > scan &&
              Has(iss, "Pos('FILE://', Content) = 0"),
            "ui0537dec25: absolute other path still uncounted");

        // 2. Maintenance task retries pending dev-cert lines in
        // normal repair mode only, via the identity-checked
        // helper in a child process (helper exit must not kill
        // maintenance), dropping a line only on verified absence
        // and naming any remainder as a failure.
        check(Has(maint, "function Invoke-PendingDevCertRetry"),
            "ui0537dec25: maintenance pending cert retry exists");
        check(Has(maint, "dev-cert-thumbprint.pending.txt") &&
              Has(maint, "remove-dev-cert.ps1"),
            "ui0537dec25: retry bound to pending file and helper");
        check(Has(maint, "if (-not $AuditOnly -and -not $Remove)"),
            "ui0537dec25: retry never in audit/remove mode");
        check(Has(maint, "PendingDevCertRemainingCount") &&
              Has(maint, "pending rotated dev certificate"),
            "ui0537dec25: remaining pending cert named failure");
        check(Has(maint, "SystemCertificates") &&
              Has(maint, "verified absent"),
            "ui0537dec25: line dropped only on verified absence");

        // 3. Bidi/format marks around a pasted fa number parse;
        // business locale collapses newlines/control chars.
        int parsed;
        check(SettingsInput.TryParseLocalizedInt(
                  "\u200F۵۰۰\u200F", out parsed) && parsed == 500,
            "ui0537dec25: rlm-wrapped fa number parses");
        check(SettingsInput.TryParseLocalizedInt(
                  "\uFEFF1\u200C000", out parsed) && parsed == 1000,
            "ui0537dec25: bom/zwnj number parses");
        check(SettingsInput.TryParseLocalizedInt(
                  "\u061C٤٢\u2069", out parsed) && parsed == 42,
            "ui0537dec25: alm/isolate number parses");
        string locale = SettingsInput.NormalizeBusinessLocale(
            "Afghanistan;\r\nDari;\u0007 currency AFN");
        check(locale.IndexOf('\r') < 0 && locale.IndexOf('\n') < 0 &&
              locale.IndexOf('\u0007') < 0 &&
              locale.IndexOf("Dari") >= 0,
            "ui0537dec25: business locale single-line clean");

        // Guards: Ali pane rules still hold in this tree.
        string en = Read(root,
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root,
            "src/OMNIX.Core/Localization/Strings-fa.xml");
        check(!Has(en, "Still waiting") && !Has(fa, "Still waiting"),
            "ui0537dec25 guard: no still-waiting text");
        string ws = Read(root,
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml");
        int chat = ws.IndexOf("TabChat", StringComparison.Ordinal);
        int templates = ws.IndexOf("TemplatesButton",
            StringComparison.Ordinal);
        int settings = ws.IndexOf("TabSettings",
            StringComparison.Ordinal);
        int menu = ws.IndexOf("WorkspaceMenuButton",
            StringComparison.Ordinal);
        check(chat >= 0 && chat < templates && templates < settings &&
              settings < menu,
            "ui0537dec25 guard: top row chat templates settings menu");
    }
}
