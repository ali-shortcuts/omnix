using System.Collections.Generic;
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
    }
}
