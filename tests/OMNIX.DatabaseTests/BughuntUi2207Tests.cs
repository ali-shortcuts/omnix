using System;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Localization;

// Lane UI/installer bug hunt 2026-12-24 22:07 Kabul.
// Pure-logic checks where the logic is pure (BidiText/TextDirection),
// source contracts for WPF/Pascal surfaces that cannot run on Linux.
internal static class BughuntUi2207Tests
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
        check(root != null, "ui2207: repo root found");
        if (root == null) return;
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string installer = Read(root, "installer/installer.iss");
        string en = Read(root,
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root,
            "src/OMNIX.Core/Localization/Strings-fa.xml");

        // --- Supplementary variation selectors / Hangul fillers:
        // invisible-only remote names rendered as blank rows ---
        check(BidiText.SafeDisplayName("\U000E0100\U000E0101") == "",
            "ui2207: supplementary VS-only name is empty");
        check(BidiText.SafeDisplayName("gpt\U000E0100-4o") == "gpt-4o",
            "ui2207: supplementary VS stripped from name");
        check(BidiText.SafeDisplayName("\u3164\u3164") == "",
            "ui2207: hangul-filler-only name is empty");
        check(BidiText.SafeDisplayName("\u115F\u1160") == "",
            "ui2207: choseong/jungseong filler name is empty");
        check(BidiText.SafeDisplayName("\uFFA0") == "",
            "ui2207: halfwidth filler name is empty");

        // --- Look-alike dot separators read as a domain ---
        check(BidiText.DeceptiveLinkHost(
                  "google\uFF61com", "https://evil.example/") ==
              "evil.example",
            "ui2207: halfwidth ideographic dot discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google\u00B7com", "https://evil.example/") ==
              "evil.example",
            "ui2207: middle dot host discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google\u30FBcom", "https://evil.example/") ==
              "evil.example",
            "ui2207: katakana middle dot discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google\u2027com", "https://evil.example/") ==
              "evil.example",
            "ui2207: hyphenation point dot discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google[dot]com", "https://evil.example/") ==
              "evil.example",
            "ui2207: defanged [dot] discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google(dot)com", "https://evil.example/") ==
              "evil.example",
            "ui2207: defanged (dot) discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google\u00B7com", "https://google.com/") == null,
            "ui2207: honest middle-dot host undisclosed");

        // --- Userinfo that itself looks like a host ---
        check(BidiText.DeceptiveLinkHost(
                  "https://google.com@evil.example",
                  "https://evil.example/") == "evil.example",
            "ui2207: host-like userinfo in URL label discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google.com@evil.example",
                  "https://evil.example/") == "evil.example",
            "ui2207: host-like userinfo label discloses");
        check(BidiText.DeceptiveLinkHost(
                  "support@google.com",
                  "https://google.com/") == null,
            "ui2207: honest support address undisclosed");

        // --- Dives Akuru / Marchen are RTL supplementary scripts
        // excluded from the LTR list but never counted as RTL ---
        check(TextDirection.FirstStrongIsRtl(
                  "\U00011900\U00011901") == true,
            "ui2207: Dives Akuru first strong is RTL");
        check(TextDirection.FirstStrongIsRtl(
                  "\U00011C72\U00011C73") == true,
            "ui2207: Marchen first strong is RTL");
        check(TextDirection.IsRtl(
                  "\U00011900\U00011901\U00011902", false),
            "ui2207: Dives Akuru answer is RTL");
        check(BidiText.IsolateRtl(
                  "see \U00011900\U00011901 end")
                  .IndexOf('\u2067') >= 0,
            "ui2207: Dives Akuru isolated in English text");

        // --- Indic / SE-Asian LTR phrases were not isolated in
        // Persian text (TextDirection knew them, BidiText did not) ---
        string hindi = "\u0928\u092E\u0938\u094D\u0924\u0947 " +
                       "\u0926\u0941\u0928\u093F\u092F\u093E";
        check(BidiText.IsolateLtr(hindi) ==
              "\u2066" + hindi + "\u2069",
            "ui2207: Hindi phrase one LTR isolate");
        string thai = "\u0E2A\u0E27\u0E31\u0E2A\u0E14\u0E35 " +
                      "\u0E0A\u0E32\u0E27\u0E42\u0E25\u0E01";
        check(BidiText.IsolateLtr(thai) ==
              "\u2066" + thai + "\u2069",
            "ui2207: Thai phrase one LTR isolate");

        // --- Persian phrase split at ASCII digits into two
        // isolates that lay out in the wrong order ---
        string faDigits = "\u0633\u0644\u0627\u0645 123 " +
                          "\u062F\u0646\u06CC\u0627";
        check(BidiText.IsolateRtl(faDigits) ==
              "\u2067" + faDigits + "\u2069",
            "ui2207: Persian phrase with ASCII digits one isolate");

        // --- Selection on the blue user tint: Light accent is
        // the same blue, so the selection extent was invisible ---
        check(Has(bubble,
                  "SelectionBrushProperty,\n                " +
                  "IsUser ? \"B.BubbleUserForeground\"") ||
              Has(bubble, "\"B.BubbleUserForeground\" : \"B.Accent\""),
            "ui2207: user bubble selection uses user foreground");

        // --- Events rotation that cannot delete/rename still
        // appended past the 1 MB cap forever ---
        check(Has(installer, "EventsRotationFailed"),
            "ui2207: failed events rotation stops appending");

        // --- Empty Start Menu group folder left behind was
        // never reported as residue ---
        check(Has(installer, "empty Start Menu group remains"),
            "ui2207: empty Start Menu group is residue");

        // --- UNC share-root install folder: uninstall would
        // recursively delete the whole share ---
        check(Has(installer, "component below the UNC share") &&
              Has(installer, "unsafe app folder root, not swept"),
            "ui2207: UNC share root refused and never swept");

        // --- VSTO inclusion entry of ANOTHER installation was
        // deleted by substring ownership ---
        check(Has(installer,
                  "preserved VSTO inclusion entry owned by ") &&
              Has(installer, "another installation: HKCU"),
            "ui2207: other install inclusion entry preserved");

        // --- Maintenance Click-to-Run: first stale major won
        // over a supported one in the other value/view ---
        string maintenance = Read(root,
            "build/office-registration-maintenance.ps1");
        check(Has(maintenance,
                  "Highest Click-to-Run major across both " +
                  "values and views"),
            "ui2207: highest ClickToRun major wins");

        // --- Other-session Office blocked trust/verify helpers
        // despite session-scoped installer checks ---
        string trust = Read(root, "build/install-vsto-trust.ps1");
        string verify = Read(root, "build/post-install-verify.ps1");
        string sessionNeedle =
            "SessionId -eq [Diagnostics.Process]::" +
            "GetCurrentProcess().SessionId";
        check(Has(trust, sessionNeedle) && Has(verify, sessionNeedle),
            "ui2207: Office process checks are session-scoped");

        // --- Operator/unit formulas split into isolates that
        // visually reverse in Persian text ---
        check(BidiText.IsolateLtr("25\u00B0C") ==
              "\u206625\u00B0C\u2069",
            "ui2207: degree unit one isolate");
        check(BidiText.IsolateLtr("CO\u2082") ==
              "\u2066CO\u2082\u2069",
            "ui2207: subscript formula one isolate");
        check(BidiText.IsolateLtr("5\u22123") ==
              "\u20665\u22123\u2069",
            "ui2207: infix minus one isolate");
        check(BidiText.IsolateLtr("A \u2192 B") ==
              "\u2066A \u2192 B\u2069",
            "ui2207: arrow formula one isolate");
        check(BidiText.IsolateLtr("x \u2265 5") ==
              "\u2066x \u2265 5\u2069",
            "ui2207: comparison one isolate");
        check(BidiText.IsolateLtr("50\u20AC") ==
              "\u206650\u20AC\u2069",
            "ui2207: suffix currency one isolate");

        // --- Persian after a >8000-char code fence detected LTR
        string fence = "```python\n";
        for (int i = 0; i < 300; i++)
            fence += "value = compute_total(items)  # code\n";
        fence += "```\n\u0633\u0644\u0627\u0645 " +
                 "\u062F\u0646\u06CC\u0627";
        check(TextDirection.IsRtl(fence, false),
            "ui2207: Persian after long fence is RTL");
        check(TextDirection.IsRtl(new string('1', 8000) +
                  " https://example.com " +
                  "\u0633\u0644\u0627\u0645", false),
            "ui2207: Persian after digits+URL is RTL");

        // --- Spaced/bare-dot deceptive labels; honest mailto
        // with sentence punctuation false-disclosed ---
        check(BidiText.DeceptiveLinkHost(
                  "google . com", "https://evil.example/") ==
              "evil.example",
            "ui2207: spaced dot host discloses");
        check(BidiText.DeceptiveLinkHost(
                  "google dot com", "https://evil.example/") ==
              "evil.example",
            "ui2207: dot-word host discloses");
        check(BidiText.DeceptiveLinkHost(
                  "write to ali@example.com.",
                  "mailto:ali@example.com") == null,
            "ui2207: honest mailto sentence undisclosed");

        // --- Source contracts: copied header, table, italic,
        // www autolink, disabled button, status trimming,
        // mode/model names, save status visibility ---
        string md = Read(root,
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string workspace = Read(root,
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml");
        string chatXaml = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string chatCode = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string settingsCode = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        int unloadAt = bubble.IndexOf("Unloaded +=",
            StringComparison.Ordinal);
        check(unloadAt >= 0 && bubble.Substring(unloadAt,
                  Math.Min(760, bubble.Length - unloadAt))
                  .IndexOf("_header.Text = HeaderText(UiLanguage);",
                      StringComparison.Ordinal) >= 0,
            "ui2207: copied header reset on unload");
        check(!Has(md, "header.Length == 1 &&"),
            "ui2207: pipe-less table row accepted");
        check(Has(md, "www\\."),
            "ui2207: www autolink recognised");
        check(Has(workspace, "IsEnabled") &&
              Has(workspace, "Value=\"False\""),
            "ui2207: OmnixButton disabled state visible");
        int statusAt = chatXaml.IndexOf("x:Name=\"StatusText\"",
            StringComparison.Ordinal);
        check(statusAt >= 0 && chatXaml.Substring(statusAt,
                  Math.Min(420, chatXaml.Length - statusAt))
                  .IndexOf("TextTrimming=\"CharacterEllipsis\"",
                      StringComparison.Ordinal) >= 0,
            "ui2207: status overlay trims with ellipsis");
        check(Has(chatCode, "AutomationProperties.SetName(ModeMenuButton") &&
              Has(chatCode, "AutomationProperties.SetName(ModelMenuButton"),
            "ui2207: mode/model buttons announce value");
        check(Has(settingsCode, "TestResultText.BringIntoView()"),
            "ui2207: save failure brought into view");

        // --- Localization parity stays exact ---
        int enKeys = Regex.Matches(en, "x:Key=\"").Count;
        int faKeys = Regex.Matches(fa, "x:Key=\"").Count;
        check(enKeys == 412 && faKeys == 412,
            "ui2207: fa/en key parity 412=412");
    }
}
