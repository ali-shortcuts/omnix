using System.Collections.Generic;
using OMNIX.Core.Agent;
using OMNIX.Core.Context;
using OMNIX.Core.Localization;
using OMNIX.Core.Ui;

// Night-UI localization tests: the pure ribbon control-id -> string-key
// mapping shared by the Excel/Word/PowerPoint hosts. The fa/en values
// themselves (parity, placeholders, every key referenced, no hard-coded
// ribbon/a11y/ternary literals) are gated by build/check-localization.py;
// theme contrast by build/check-ui-contrast.py.
public static class LocalizationUiTests
{
    public static void Run(System.Action<bool, string> check)
    {
        if (check == null) return;

        // Every ribbon control resolves a label key (tab, both groups,
        // both buttons) — a missing one would render a blank ribbon.
        check(RibbonLabels.LabelKeyFor("OmnixTab") == "S.Ribbon.TabLabel",
            "night-ui: ribbon tab label key");
        check(RibbonLabels.LabelKeyFor("OmnixGroupAssistant") == "S.Ribbon.GroupAssistant",
            "night-ui: ribbon assistant group label key");
        check(RibbonLabels.LabelKeyFor("OmnixGroupTools") == "S.Ribbon.GroupTools",
            "night-ui: ribbon tools group label key");
        check(RibbonLabels.LabelKeyFor("OmnixOpenWorkspace") == "S.Ribbon.OpenWorkspace",
            "night-ui: ribbon open-workspace label key");
        check(RibbonLabels.LabelKeyFor("OmnixSettingsButton") == "S.Ribbon.Settings",
            "night-ui: ribbon settings label key");

        // Screentip/supertip exist for both buttons and only the buttons.
        check(RibbonLabels.ScreentipKeyFor("OmnixOpenWorkspace") == "S.Ribbon.OpenScreentip",
            "night-ui: ribbon open screentip key");
        check(RibbonLabels.SupertipKeyFor("OmnixOpenWorkspace") == "S.Ribbon.OpenSupertip",
            "night-ui: ribbon open supertip key");
        check(RibbonLabels.ScreentipKeyFor("OmnixSettingsButton") == "S.Ribbon.SettingsScreentip",
            "night-ui: ribbon settings screentip key");
        check(RibbonLabels.SupertipKeyFor("OmnixSettingsButton") == "S.Ribbon.SettingsSupertip",
            "night-ui: ribbon settings supertip key");
        check(RibbonLabels.ScreentipKeyFor("OmnixTab") == null &&
              RibbonLabels.SupertipKeyFor("OmnixGroupTools") == null,
            "night-ui: tab/groups have no screentip/supertip");

        // Unknown/null ids fail soft (host returns null to Office, which
        // shows no label) instead of throwing inside a ribbon callback.
        check(RibbonLabels.LabelKeyFor("NoSuchControl") == null &&
              RibbonLabels.LabelKeyFor(null) == null &&
              RibbonLabels.LabelKeyFor("") == null &&
              RibbonLabels.ScreentipKeyFor(null) == null &&
              RibbonLabels.SupertipKeyFor("OmnixOpenWorkspace ") == null,
            "night-ui: unknown ribbon id maps to null");

        // Label keys are distinct per control, so a copy-paste slip
        // cannot label Settings as Open Workspace in either language.
        var keys = new HashSet<string>();
        foreach (string id in new[]
                 { "OmnixTab", "OmnixGroupAssistant", "OmnixGroupTools",
                   "OmnixOpenWorkspace", "OmnixSettingsButton" })
            keys.Add(RibbonLabels.LabelKeyFor(id));
        check(keys.Count == 5, "night-ui: ribbon label keys are distinct");

        // Both large ribbon buttons have a drawn image; tab/groups none.
        check(RibbonLabels.ImageKindFor("OmnixOpenWorkspace") == "workspace" &&
              RibbonLabels.ImageKindFor("OmnixSettingsButton") == "settings" &&
              RibbonLabels.ImageKindFor("OmnixTab") == null &&
              RibbonLabels.ImageKindFor(null) == null,
            "focus2-ui: ribbon image kinds");

        // --- TextDirection: strong letters only ---
        check(TextDirection.FirstStrongIsRtl("سلام") == true &&
              TextDirection.FirstStrongIsRtl("Hello") == false,
            "focus2-ui: first strong fa/en");
        check(TextDirection.FirstStrongIsRtl("۱۲۳ ؟!") == null &&
              TextDirection.FirstStrongIsRtl("") == null &&
              TextDirection.FirstStrongIsRtl(null) == null,
            "focus2-ui: digits/punctuation alone have no direction");
        check(TextDirection.FirstStrongIsRtl("123 سلام") == true &&
              TextDirection.FirstStrongIsRtl("=SUM(A1) سلام") == false,
            "focus2-ui: first strong skips digits, formula is LTR");
        // Persian prose opening with a big English code block stays RTL.
        check(TextDirection.IsRtl(
                "```csharp\nvar database = BuildEverythingNow();\n```\n" +
                "دیتابیس فروشگاه با موفقیت ساخته شد و آماده استفاده است", false),
            "focus2-ui: fa prose with en code fence is RTL");
        check(!TextDirection.IsRtl(
                "The database was built successfully. جدول آماده است", true),
            "focus2-ui: en prose with fa fragment is LTR");
        check(TextDirection.IsRtl("۱۲۳", true) && !TextDirection.IsRtl("123", false),
            "focus2-ui: no strong letter falls back to UI language");
        check(TextDirection.IsRtl("https://example.com/some/long/path سلام دنیا", false),
            "focus2-ui: URL does not outvote fa prose");
        check(TextDirection.IsRtl("(https://example.com/some/long/path) سلام دنیا", false),
            "compactchat: parenthesized URL does not outvote fa prose");
        check(TextDirection.IsRtl("ali@example.com سلام دنیا", false),
            "compactchat: e-mail does not outvote fa prose");
        // Regression (PR209 CompactChatRegression timeout): IsRtl runs per
        // streaming chunk on the full growing text. The old UrlOrEmail
        // pattern backtracked quadratically on a long unbroken token, so
        // 100 chunks of 512 'x' froze the UI thread for minutes. The
        // linear pattern must answer the same direction in milliseconds.
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            string streamed = "Second message streamed";
            bool rtl = true;
            for (int n = 0; n < 100; n++)
            {
                streamed += new string('x', 512);
                rtl = TextDirection.IsRtl(streamed, true);
            }
            watch.Stop();
            check(!rtl && watch.ElapsedMilliseconds < 5000,
                "compactchat: streaming direction over 51,200-char token is linear ("
                + watch.ElapsedMilliseconds + "ms)");
            check(!TextDirection.IsRtl(
                    new string('x', 20000) + "@" + new string('y', 20000), true),
                "compactchat: long token with @ and no dot stays LTR prose");
            check(!TextDirection.IsRtl(new string('@', 20000) + " hello", true),
                "compactchat: many-@ token does not backtrack");
        }

        // --- BidiText: money / negative numbers stay in the isolate ---
        check(BidiText.IsolateLtr("قیمت $100 است").Contains("\u2066$100\u2069"),
            "focus2-ui: dollar amount isolated whole");
        check(BidiText.IsolateLtr("تفاوت -50 است").Contains("\u2066-50\u2069"),
            "focus2-ui: negative number isolated whole");

        // --- Lane-UI: ribbon keytips follow fa/en ---
        check(RibbonLabels.KeytipKeyFor("OmnixTab") == "S.Ribbon.TabKeytip" &&
              RibbonLabels.KeytipKeyFor("OmnixOpenWorkspace") == "S.Ribbon.OpenKeytip" &&
              RibbonLabels.KeytipKeyFor("OmnixSettingsButton") == "S.Ribbon.SettingsKeytip" &&
              RibbonLabels.KeytipKeyFor("OmnixGroupTools") == null &&
              RibbonLabels.KeytipKeyFor(null) == null,
            "lane-ui: ribbon keytip keys");

        // --- Lane-UI: bidi run boundaries ---
        // Grouped numbers and contractions are ONE isolate; the neutral
        // comma/apostrophe must not split them into reordering fragments.
        check(BidiText.IsolateLtr("مبلغ 1,000,000 افغانی").Contains("\u20661,000,000\u2069"),
            "lane-ui: grouped number isolated whole");
        check(BidiText.IsolateLtr("گفت don't است").Contains("\u2066don't\u2069"),
            "lane-ui: contraction isolated whole");
        check(BidiText.IsolateLtr("فرمول SUM(A1:A5) است").Contains("\u2066SUM(A1:A5)\u2069"),
            "lane-ui: formula isolated whole");
        // Trailing sentence punctuation stays outside the isolate.
        check(BidiText.IsolateLtr("مدل GPT-4o.").Contains("\u2066GPT-4o\u2069."),
            "lane-ui: sentence period outside isolate");
        // Lone weak RTL marks are not wrapped in English text; real
        // Persian words (with ZWNJ) are, as one run.
        check(BidiText.IsolateRtl("really؟ yes") == "really؟ yes" &&
              BidiText.IsolateRtl("count ۱۲۳ done") == "count ۱۲۳ done",
            "lane-ui: lone fa punctuation/digits not isolated");
        check(BidiText.IsolateRtl("say می‌شود now").Contains("\u2067می‌شود\u2069"),
            "lane-ui: ZWNJ word isolated whole");
        check(BidiText.IsolateRtl("say سلام، دنیا now").Contains("\u2067سلام، دنیا\u2069"),
            "lane-ui: fa phrase isolated as one run");
        // Idempotent, nesting-aware, unterminated isolate closed,
        // stray PDI dropped instead of popping the outer context.
        string once = BidiText.IsolateLtr("مدل GPT-4o و Excel");
        check(BidiText.IsolateLtr(once) == once,
            "lane-ui: bidi isolation idempotent");
        check(BidiText.IsolateLtr("\u2066GPT \u2067سلام\u2069 x\u2069 و Excel")
                .Contains("\u2066Excel\u2069"),
            "lane-ui: nested isolates copied, rest completed");
        check(BidiText.IsolateLtr("مدل \u2066GPT-4o").EndsWith("\u2069"),
            "lane-ui: unterminated isolate closed");
        check(!BidiText.IsolateLtr("مدل\u2069 GPT").Contains("مدل\u2069"),
            "lane-ui: stray PDI dropped");

        // --- Lane-UI: Persian digits for code-formatted counts/times ---
        check(BidiText.LocalizeDigits("14:30 (12)", true) == "۱۴:۳۰ (۱۲)" &&
              BidiText.LocalizeDigits("14:30", false) == "14:30" &&
              BidiText.LocalizeDigits(null, true) == "",
            "lane-ui: fa digits localized, en untouched");

        // --- Lane-UI: context bar slide word localizes ---
        var ppt = new OfficeContext
        {
            Host = HostType.PowerPoint,
            DocumentName = "deck.pptx",
            CurrentSlideIndex = 3
        };
        check(ppt.ContextBarTextFor("اسلاید {0}", true)
                == "PowerPoint: deck.pptx / اسلاید ۳" &&
              ppt.ContextBarTextFor("Slide {0}", false)
                == "PowerPoint: deck.pptx / Slide 3" &&
              ppt.ContextBarText == "PowerPoint: deck.pptx / Slide 3",
            "lane-ui: context bar slide fa/en");

        // --- Lane-UI round 2: bidi islands for paths/URLs/e-mail ---
        check(BidiText.IsolateLtr("فایل C:\\Users\\ali\\report.xlsx است")
                .Contains("\u2066C:\\Users\\ali\\report.xlsx\u2069"),
            "lane-ui2: windows path isolated whole");
        check(BidiText.IsolateLtr("نشانی https://example.com/a?b=1 را ببین")
                .Contains("\u2066https://example.com/a?b=1\u2069"),
            "lane-ui2: url isolated whole");
        check(BidiText.IsolateLtr("ایمیل ali@example.com است")
                .Contains("\u2066ali@example.com\u2069"),
            "lane-ui2: email isolated whole");
        check(BidiText.ForUi("Excel", true).Contains("\u2066Excel\u2069") &&
              BidiText.ForUi("سلام", false).Contains("\u2067سلام\u2069") &&
              BidiText.ForUi("Excel", false) == "Excel" &&
              BidiText.ForUi("سلام", true) == "سلام",
            "lane-ui2: ForUi isolates only the foreign direction");
        // Spoofing controls stripped, ZWNJ (Persian orthography) kept.
        check(BidiText.StripSpoofingControls("می\u200Cشود\u202Eevil\u2066x\u2069")
                == "می\u200Cشودevilx" &&
              BidiText.StripSpoofingControls(null) == "",
            "lane-ui2: spoofing controls stripped, ZWNJ kept");
        // Grouped counts localize digit-by-digit, separators untouched.
        check(BidiText.LocalizeDigits("65,536", true) == "۶۵,۵۳۶",
            "lane-ui2: grouped count digits localized");
        // Non-Latin LTR scripts are strong LTR; Hebrew is strong RTL.
        check(TextDirection.FirstStrongIsRtl("Привет") == false &&
              TextDirection.FirstStrongIsRtl("שלום") == true &&
              TextDirection.FirstStrongIsRtl("你好") == false,
            "lane-ui2: cyrillic/hebrew/cjk direction");
        check(!TextDirection.IsRtl("```\nسلام دنیا سلام\n``` hello world this is english", true),
            "lane-ui2: fa code fence does not outvote en prose");

        // --- Lane-UI: skill picker cap is exact (Auto + packs) ---
        var packs = new List<SkillPack>();
        for (int i = 0; i < 40; i++)
            packs.Add(new SkillPack
            {
                Id = "pack" + i, Version = "0.1", Host = SkillHost.Any,
                TitleEn = "Pack " + i, TitleFa = "بسته " + i,
                Triggers = new string[0], TaskTypes = new string[0],
                Instructions = "x", Checks = new string[0],
                Examples = new string[0], Source = "bundled"
            });
        check(SkillPicker.Options(packs, SkillHost.Excel, false, "Auto").Count
                == SkillPicker.MaxOptions,
            "lane-ui: skill picker capped at MaxOptions");
    }
}
