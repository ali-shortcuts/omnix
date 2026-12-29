using System;
using System.IO;
using OMNIX.Core.Localization;
using OMNIX.Core.Ui;

// Lane UI/pane/installer bug hunt 2026-12-25 00:07 Kabul
// (base 103369d; BughuntUi0007Tests.cs is the 2026-12-24 cycle).
// Pure-logic checks where pure, source contracts for WPF surfaces.
internal static class BughuntUi0007Dec25Tests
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

    private static int CountKeys(string xml)
    {
        int count = 0, at = 0;
        while ((at = xml.IndexOf("x:Key=\"", at,
                    StringComparison.Ordinal)) >= 0)
        {
            count++;
            at += 7;
        }
        return count;
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui0007d25: repo root found");
        if (root == null) return;
        string md = Read(root,
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string direction = Read(root,
            "src/OMNIX.Core/Localization/TextDirection.cs");
        string settings = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string about = Read(root,
            "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        string dialogs = Read(root,
            "src/OMNIX.Core/Ui/Dialogs/OmnixDialogs.cs");
        string officeUi = Read(root, "src/OMNIX.Core/Ui/OfficeUi.cs");
        string chat = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string controls = Read(root,
            "src/OMNIX.Core/Ui/Resources/Controls.xaml");
        string installer = Read(root, "installer/installer.iss");
        string package = Read(root, "build/package.ps1");
        string en = Read(root,
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root,
            "src/OMNIX.Core/Localization/Strings-fa.xml");

        // --- Cypriot/Lydian/Meroitic are bidi-R, not LTR ---
        check(TextDirection.FirstStrongIsRtl("\U00010800") == true &&
              TextDirection.FirstStrongIsRtl("\U00010920") == true &&
              TextDirection.FirstStrongIsRtl("\U00010980") == true,
            "ui0007d25: Cypriot/Lydian/Meroitic vote RTL");
        string cypriot = BidiText.IsolateRtl(
            "word \U00010800\U00010801 word");
        check(cypriot.Contains("\u2067\U00010800"),
            "ui0007d25: Cypriot isolated in English text");

        // --- BMP LTR blocks that fell back to the fa UI ---
        check(TextDirection.FirstStrongIsRtl("\uAB70\uAB71") == false &&
              TextDirection.FirstStrongIsRtl("\u2D00\u2D01") == false &&
              TextDirection.FirstStrongIsRtl("\u1C90") == false &&
              TextDirection.FirstStrongIsRtl("\u2C60") == false &&
              TextDirection.FirstStrongIsRtl("\u1900") == false &&
              TextDirection.FirstStrongIsRtl("\u1950") == false &&
              TextDirection.FirstStrongIsRtl("\u1980") == false &&
              TextDirection.FirstStrongIsRtl("\uAB00") == false &&
              TextDirection.FirstStrongIsRtl("\uA4D0") == false &&
              TextDirection.FirstStrongIsRtl("\uAA60") == false &&
              TextDirection.FirstStrongIsRtl("\u3131") == false &&
              TextDirection.FirstStrongIsRtl("\u00B5") == false,
            "ui0007d25: Cherokee-lower/Georgian/Latin-C/etc vote LTR");

        // --- net48 Unicode-8.0 Cn gate (source contract: the
        // Linux harness has modern tables, so pin the code) ---
        check(Has(direction, "OtherNotAssigned"),
            "ui0007d25: curated ranges vote despite net48 Cn");

        // --- IsolateLtr synced with direction table ---
        string ogham = BidiText.IsolateLtr(
            "سلام \u1681\u1682 \u1683\u1684 دنیا");
        check(ogham.Contains("\u2066\u1681") &&
              ogham.IndexOf('\u2066') ==
                  ogham.LastIndexOf('\u2066'),
            "ui0007d25: Ogham phrase is one LTR isolate");
        string latinD = BidiText.IsolateLtr(
            "سلام \uA720\uA721 \uA722 دنیا");
        check(latinD.Contains("\u2066\uA720") &&
              latinD.IndexOf('\u2066') ==
                  latinD.LastIndexOf('\u2066'),
            "ui0007d25: Latin Ext-D phrase is one LTR isolate");
        string math = BidiText.IsolateLtr(
            "سلام \U0001D407\U0001D41E \U0001D430 دنیا");
        check(math.Contains("\u2066\U0001D407") &&
              math.IndexOf('\u2066') == math.LastIndexOf('\u2066'),
            "ui0007d25: math-alphanumeric phrase one LTR isolate");
        string deseret = BidiText.IsolateLtr(
            "سلام \U00010400\U00010401 \U00010402 دنیا");
        check(deseret.Contains("\u2066\U00010400") &&
              deseret.IndexOf('\u2066') ==
                  deseret.LastIndexOf('\u2066'),
            "ui0007d25: Deseret phrase is one LTR isolate");

        // --- RtlRun inner: quotes/brackets/! and one Latin token ---
        string quoted = BidiText.IsolateRtl(
            "say سلام «دنیا» خداحافظ now");
        check(quoted.IndexOf('\u2067') ==
                  quoted.LastIndexOf('\u2067') &&
              quoted.Contains("سلام «دنیا» خداحافظ"),
            "ui0007d25: «»-quoted Persian phrase is one isolate");
        string bang = BidiText.IsolateRtl(
            "say سلام، دنیا! خداحافظ now");
        check(bang.IndexOf('\u2067') == bang.LastIndexOf('\u2067'),
            "ui0007d25: Persian phrase with ! is one isolate");
        string embedded = BidiText.IsolateRtl(
            "say سلام GPT دنیا now");
        check(embedded.IndexOf('\u2067') ==
                  embedded.LastIndexOf('\u2067') &&
              embedded.Contains("سلام GPT دنیا"),
            "ui0007d25: one Latin token inside Persian phrase");
        string clause = BidiText.IsolateRtl(
            "سلام means peace دنیا");
        check(clause.IndexOf('\u2067') !=
                  clause.LastIndexOf('\u2067'),
            "ui0007d25: English clause not swallowed into isolate");

        // --- StripSpoofingControls non-Format invisibles ---
        check(BidiText.StripSpoofingControls(
                  "a\u034Fb\u3164c\u2800d\uFFFCe\u115Ff") == "abcdef",
            "ui0007d25: CGJ/filler/braille-blank stripped");
        check(BidiText.StripSpoofingControls(
                  "a\U000E0100b") == "ab",
            "ui0007d25: supplementary variation selector stripped");
        check(BidiText.StripSpoofingControls(
                  "❤️") == "❤️",
            "ui0007d25: emoji VS16 survives strip");

        // --- Deceptive-link TLD allowlist (.ai etc.) ---
        check(BidiText.DeceptiveLinkHost("google . ai",
                  "https://evil.example/") == "evil.example" &&
              BidiText.DeceptiveLinkHost("google dot ai",
                  "https://evil.example/") == "evil.example" &&
              BidiText.DeceptiveLinkHost("openai . chat",
                  "https://evil.example/") == "evil.example",
            "ui0007d25: spaced .ai/.chat host spoofs disclose");
        check(BidiText.DeceptiveLinkHost("Hello . World",
                  "https://evil.example/") == null,
            "ui0007d25: sentence dot still not a host claim");

        // --- LocalizeDigits Arabic-Indic -> Persian ---
        check(BidiText.LocalizeDigits("١٢٣", true) == "۱۲۳" &&
              BidiText.LocalizeDigits("123", true) == "۱۲۳" &&
              BidiText.LocalizeDigits("١٢٣", false) == "١٢٣",
            "ui0007d25: Arabic-Indic digits become Persian in fa");

        // --- LanguageTag Arabic-keyboard spellings ---
        check(LanguageTag.IsPersian("فارسي") &&
              LanguageTag.IsPersian("دري") &&
              LanguageTag.IsPersian("فارسى") &&
              !LanguageTag.IsPersian("دريچه"),
            "ui0007d25: Arabic-yeh Persian/Dari spellings");

        // --- SettingsInput: fullwidth digits, NNBSP grouping,
        // pasted API key never recorded in the monitor ---
        int parsed;
        check(SettingsInput.TryParseLocalizedInt("５００", out parsed) &&
              parsed == 500,
            "ui0007d25: fullwidth-digit limit parses");
        check(SettingsInput.TryParseLocalizedInt(
                  "1\u202F000", out parsed) && parsed == 1000,
            "ui0007d25: narrow-NBSP grouped limit parses");
        check(SettingsInput.SafeMonitorToken(
                  "sk-" + "proj-abcdefghijklmnopqrstuvwxyz0123456789") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "AI" + "zaSyABCDEFGHIJKLMNOPQRSTUVWXYZ0123456") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken("gpt-4o-mini") ==
                  "gpt-4o-mini",
            "ui0007d25: pasted API key not a monitor token");

        // --- Markdown source contracts ---
        check(Has(md, "Math.Min(nest, 4)"),
            "ui0007d25: quote nest indent capped");
        check(Has(md, "hashLevel <= 6") &&
              !Has(md, "t.StartsWith(\"|\") || IsHorizontalRule"),
            "ui0007d25: hashtag/pipe prose does not split paragraph");
        check(Has(md, @"[\u0660-\u0669]{1,9}"),
            "ui0007d25: Arabic-Indic numbered items");
        check(Has(md, "marker != '–'"),
            "ui0007d25: en-dash bullet marker");
        check(Has(md, "bool closes = false"),
            "ui0007d25: unterminated quote not a string opener");

        // --- String rewords + parity ---
        check(Has(fa, "مورد دیگر فهرست نشده") &&
              !Has(fa, "تغییر دیگر فهرست نشده"),
            "ui0007d25: fa More note neutral for table columns");
        check(Has(en, "earlier activity lines trimmed: {0}") &&
              !Has(en, "{0} earlier activity lines"),
            "ui0007d25: en activity-trimmed plural-neutral");
        // --- Batch 2: pane/settings/dialog source contracts ---
        check(Has(settings, "wiped the summary") ||
              Has(settings, "Braced: unbraced"),
            "ui0007d25: language-switch summary clear is braced");
        check(Has(settings, "manual &&") ||
              Has(settings, "!_loading && !_syncingModel)\n                    ManualModelBox.Focus()") ||
              Has(settings, "Programmatic sync"),
            "ui0007d25: programmatic model sync does not steal focus");
        check(Has(settings, "if (busy && _providerBusy) CancelProviderOperation();"),
            "ui0007d25: chat start cancels provider test/load");
        check(Has(settings, "bool keySaved = busy || SaveProviderFields(false);"),
            "ui0007d25: tab-leave save skips provider fields while busy");
        check(Has(settings, "if (rehomeFocus) CancelTestButton.Focus();"),
            "ui0007d25: focus re-homes to Cancel when test starts");
        check(Has(settings,
                  "OfficeUi.AttachScrollChaining(ModelVerificationScroll)"),
            "ui0007d25: model list wheel chaining");
        check(Has(about, "if (_aboutBusy) return;"),
            "ui0007d25: About status load gated while busy");
        check(Has(dialogs, "dialog_ctrl_c_cancel") &&
              Has(dialogs, "PreviewKeyDown"),
            "ui0007d25: dialog Ctrl+C safe-cancel");
        check(Has(officeUi, "AttachScrollChaining") &&
              Has(chat, "AttachScrollChaining(InlineConfirmDetails)"),
            "ui0007d25: scroll chaining helper + chat registration");
        check(Has(controls, "TargetType=\"ScrollViewer\"") &&
              Has(controls, "TargetType=\"TextBox\""),
            "ui0007d25: focus visual for read-only text surfaces");
        check(SettingsInput.SafeMonitorToken(
                  "sk-" + "live-abcdef123456") ==
                  "<invalid>",
            "ui0007d25: short sk- key shape never recorded (ui0737)");

        // --- Batch 2: installer/package source contracts ---
        check(Has(installer, "Seg[Length(Seg)] = '.'") &&
              Has(installer, "Pos(' \\', S) > 0"),
            "ui0007d25: trailing dot/space path components rejected");
        check(Has(installer, "An explicit false ANYWHERE wins"),
            "ui0007d25: consent withholding beats bare switch");
        check(Has(installer, "Search advances past each replacement"),
            "ui0007d25: ReplaceCI cannot loop on its replacement");
        check(Has(installer, "PercentEncodedPathForm") &&
              Has(installer, "AppendRedactPercentUtf8"),
            "ui0007d25: percent-encoded profile path redacted");
        check(Has(installer, "Merge, never overwrite") &&
              Has(installer, "RemovePendingCertThumbprint") &&
              Has(installer, "LoadLinesWithBak(ExpandConstant('{app}') +") &&
              Has(installer, "Lines.LoadFromFile(Path)"),
            "ui0007d25: pending dev-cert list merged and iterated");
        check(installer.IndexOf(
                  "function AncestorIsReparsePoint") <
                  installer.IndexOf("procedure CurStepChanged") &&
              Has(installer, "junctioned folder kept"),
            "ui0007d25: orphan sweep skips junctioned subdir");
        check(Has(package,
                  "Get-ChildItem -LiteralPath $pfxDir") &&
              Has(package, "Set-Content -LiteralPath") &&
              !Has(package, "SilentlyContinue)"),
            "ui0007d25: package.ps1 literal paths, fail-closed PFX");
        check(CountKeys(en) == 410 && CountKeys(fa) == 410,
            "ui0007d25: fa/en key parity 410=410");
    }
}
