using System;
using System.IO;
using OMNIX.Core.Localization;

// Lane UI/installer/localization bug hunt 2026-12-24 09:37 Kabul
// (base 51d0409 ui0837): behavioral direction/bidi checks plus
// source contracts for WPF/installer/PowerShell surfaces.
internal static class BughuntUi0937Tests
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
        check(root != null, "ui0937: repo root found");
        if (root == null) return;

        // Supplementary-plane LTR scripts were invisible to the
        // direction scan (only supplementary RTL was handled), so a
        // Deseret / Old Italic / CJK Ext-B answer fell back to the
        // Persian UI direction and rendered RTL.
        check(TextDirection.FirstStrongIsRtl("\U00010400\U00010401") == false &&
              TextDirection.FirstStrongIsRtl("\U00010300") == false &&
              TextDirection.FirstStrongIsRtl("\U00020000") == false,
            "ui0937: supplementary LTR scripts are strong LTR");
        check(!TextDirection.IsRtl("\U00010400\U00010401\U00010402", true),
            "ui0937: Deseret answer is LTR in a Persian UI");

        // BMP LTR scripts missing from IsStrongLtr: Canadian
        // Aboriginal, Runic, Hangul Jamo, Yi, Vai, Javanese,
        // Balinese, Tagalog, Mongolian.
        check(TextDirection.FirstStrongIsRtl("\u1401") == false &&
              TextDirection.FirstStrongIsRtl("\u16A0") == false &&
              TextDirection.FirstStrongIsRtl("\u1100") == false &&
              TextDirection.FirstStrongIsRtl("\uA000") == false &&
              TextDirection.FirstStrongIsRtl("\uA500") == false &&
              TextDirection.FirstStrongIsRtl("\uA984") == false &&
              TextDirection.FirstStrongIsRtl("\u1B05") == false &&
              TextDirection.FirstStrongIsRtl("\u1700") == false &&
              TextDirection.FirstStrongIsRtl("\u1820") == false,
            "ui0937: missing BMP LTR scripts are strong LTR");

        // Tilde fences are Markdown code too: a Persian answer
        // opening with a ~~~ code block flipped LTR because only
        // backtick fences were stripped before the majority vote.
        check(TextDirection.IsRtl(
                "~~~\nvar englishCode = ComputeSomethingLong();\n~~~\nسلام دنیا این پاسخ فارسی است",
                false),
            "ui0937: tilde-fenced code does not outvote Persian prose");

        // Non-http URL schemes are LTR islands too.
        check(TextDirection.IsRtl(
                "ftp://files.example.com/some/long/path سلام", false) &&
              TextDirection.IsRtl(
                "mailto:someone.long@example.com سلام", false),
            "ui0937: ftp/mailto URLs do not outvote Persian prose");

        // Bidi isolation: Greek/Cyrillic/CJK runs embedded in
        // Persian text were not isolated (only Latin/digits), so
        // they scrambled around neutrals exactly like Latin did.
        string greek = BidiText.IsolateLtr("مدل αλφα نسخه");
        check(Has(greek, "\u2066αλφα\u2069"),
            "ui0937: Greek run isolated in Persian text");
        string cyrillic = BidiText.IsolateLtr("مدل привет نسخه");
        check(Has(cyrillic, "\u2066привет\u2069"),
            "ui0937: Cyrillic run isolated in Persian text");
        string cjk = BidiText.IsolateLtr("مدل 你好世界 نسخه");
        check(Has(cjk, "\u2066你好世界\u2069"),
            "ui0937: CJK run isolated in Persian text");

        // Supplementary RTL (Adlam) embedded in English text was
        // not isolated: RtlRun only matched BMP ranges.
        string adlam = BidiText.IsolateRtl("model \U0001E900\U0001E901 end");
        check(Has(adlam, "\u2067\U0001E900\U0001E901\u2069"),
            "ui0937: Adlam run isolated in English text");


        // English phrase split at punctuation+space: two isolates
        // lay out right-to-left in a Persian paragraph.
        check(Has(BidiText.IsolateLtr("مدل Hello, world است"),
                "\u2066Hello, world\u2069") &&
              Has(BidiText.IsolateLtr("مدل Hello: world است"),
                "\u2066Hello: world\u2069") &&
              Has(BidiText.IsolateLtr("مدل Hello — world است"),
                "\u2066Hello — world\u2069"),
            "ui0937: punctuated English phrase is one isolate");
        // Russian phrase (multi-word) one isolate in fa text.
        check(Has(BidiText.IsolateLtr("این Привет мир است"),
                "\u2066Привет мир\u2069"),
            "ui0937: Russian phrase is one isolate in Persian text");
        // Adlam phrase one isolate in English text.
        check(Has(BidiText.IsolateRtl("x \U0001E900\U0001E901 \U0001E900\U0001E901 y"),
                "\u2067\U0001E900\U0001E901 \U0001E900\U0001E901\u2069"),
            "ui0937: Adlam phrase is one isolate in English text");
        // Four-backtick fence containing an inner triple fence,
        // and long inline code, must not outvote Persian prose.
        check(TextDirection.IsRtl(
                "````\n```\nvar englishCode = ComputeSomethingLong();\n```\n````\nسلام دنیا این پاسخ فارسی است",
                false),
            "ui0937: four-backtick fence does not outvote Persian");
        check(TextDirection.IsRtl(
                "`" + new string('a', 300) + "` سلام دنیا", false),
            "ui0937: long inline code does not outvote Persian");
        // Composer first-strong must skip code/URL islands like
        // the sent bubble does.
        check(TextDirection.FirstStrongIsRtlProse("`code` سلام") == true &&
              TextDirection.FirstStrongIsRtlProse(
                "https://example.com سلام") == true &&
              TextDirection.FirstStrongIsRtlProse("hello سلام") == false,
            "ui0937: composer direction skips code/URL islands");
        // Activity target segments that look like tokens stay exact:
        // phase is appended LAST, scope follows at=/why=.
        string act = ActivityLabels.Localize(
            "write_to_cell · complete · at=document · why=apply_change", "fa");
        check(Has(act, "· complete ·") && !Has(act, "تمام"),
            "ui0937: sheet named complete stays exact in activity");
        string act2 = ActivityLabels.Localize(
            "write_to_cell · rows=5 · at=document · why=apply_change", "fa");
        check(Has(act2, "rows=5"),
            "ui0937: sheet named rows=5 stays exact in activity");
        string act3 = ActivityLabels.Localize(
            "tool · Sales · complete", "fa");
        check(!Has(act3, "· complete"),
            "ui0937: trailing phase still localized");
        // Gate blind spots (source contracts).
        string locGate = Read(root, "build/check-localization.py");
        check(Has(locGate, "Watermark") && Has(locGate, "placeholder index gap") &&
              Has(locGate, "escaped"),
            "ui0937: localization gate covers Watermark/placeholder gaps/escapes");
        string noIssues = Read(root, "build/check-no-auto-issues.py");
        check(Has(noIssues, "rest.issues.create") &&
              Has(noIssues, "invoked"),
            "ui0937: no-auto-issues gate covers github-script + invoked scripts");
        string contrast = Read(root, "build/check-ui-contrast.py");
        check(Has(contrast, "duplicate") && Has(contrast, "Opacity"),
            "ui0937: contrast gate covers duplicate keys/direct opacity");

        // Installer: private key must never ship as OMNIX.cer.
        check(Has(Read(root, "build/classify-dev-cert.ps1"), "HasPrivateKey"),
            "ui0937: cert classifier refuses private-key material");
        // AuditOnly+Remove must not delete.
        check(Has(Read(root, "build/office-registration-maintenance.ps1"),
                "AuditOnly -and $Remove"),
            "ui0937: AuditOnly+Remove contradictory switches refused");
        // Pre-existing nuget.exe verified before execution.
        string bat = Read(root, "build/build.bat");
        check(bat.IndexOf("Get-AuthenticodeSignature", StringComparison.Ordinal) >= 0 &&
              bat.IndexOf("Get-AuthenticodeSignature", StringComparison.Ordinal) <
              bat.LastIndexOf("restore OMNIX.sln", StringComparison.Ordinal) &&
              Has(bat, "O=Microsoft Corporation(,|$)"),
            "ui0937: nuget.exe verified unconditionally, anchored signer");
        // Diagnose: own folder, qualified reg, both runtime views.
        string diag = Read(root, "tools/OMNIX-Diagnose.bat");
        check(Has(diag, "%~dp0") && Has(diag, "reg.exe") &&
              Has(diag, "WOW6432Node"),
            "ui0937: Diagnose uses %~dp0/qualified reg/both runtime views");
        // Unknown ExpectedHosts token fails, not silently dropped.
        check(Has(Read(root, "build/post-install-verify.ps1"),
                "unknown ExpectedHosts"),
            "ui0937: unknown ExpectedHosts token refused");
        // Expired dev cert not reused.
        check(Has(Read(root, "build/create-signing-cert.ps1"), "NotBefore"),
            "ui0937: dev cert reuse checks validity window");
        // Debug handoff must not package as release.
        check(Has(Read(root, "build/package.ps1"), "Configuration -ne 'Release'"),
            "ui0937: package refuses non-Release handoff");
        // UI: inline confirm surfaces Chat tab; menus forward Ctrl+C;
        // Settings gated while busy; drag capture;
        // API key not persisted on LostFocus.
        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string ws = Read(root, "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs");
        check(Has(chat, "ConfirmationRequested") && Has(ws, "ConfirmationRequested"),
            "ui0937: inline confirm switches to Chat tab");
        check(Has(chat, "menu.PreviewKeyDown") && Has(ws, "PreviewKeyDown +="),
            "ui0937: ContextMenus forward Ctrl+C stop");
        check(Has(Read(root, "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs"),
                "SetChatBusy") && Has(ws, "SetChatBusy"),
            "ui0937: Settings provider/model/Test gated while busy");
        check(Has(chat, "CaptureMouse"),
            "ui0937: drag selection captures mouse");
        string settings = Read(root, "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        int lost = settings.IndexOf("private void OnApiKeyLostFocus",
            StringComparison.Ordinal);
        check(lost >= 0 && settings.Substring(lost, 300)
                .IndexOf("PersistApiKey();", StringComparison.Ordinal) < 0,
            "ui0937: API key not persisted on LostFocus");
    }
}
