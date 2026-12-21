namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Pure control-id -> localization-key mapping for the Office ribbon.
    /// The three VSTO hosts share it so Excel/Word/PowerPoint can never
    /// drift apart; each host resolves the key through
    /// Localization.Strings.T(key, language) in its getLabel /
    /// getScreentip / getSupertip callbacks. No WPF dependency, so the
    /// mapping is unit-tested on Linux with the pure-logic suite.
    /// Ribbon direction itself follows the Office UI language (RibbonX
    /// has no per-tab direction switch); Persian labels render RTL
    /// inside the ribbon the host provides.
    /// </summary>
    public static class RibbonLabels
    {
        public static string LabelKeyFor(string controlId)
        {
            switch (controlId)
            {
                case "OmnixTab": return "S.Ribbon.TabLabel";
                case "OmnixGroupAssistant": return "S.Ribbon.GroupAssistant";
                case "OmnixGroupTools": return "S.Ribbon.GroupTools";
                case "OmnixOpenWorkspace": return "S.Ribbon.OpenWorkspace";
                case "OmnixSettingsButton": return "S.Ribbon.Settings";
                default: return null;
            }
        }

        public static string ScreentipKeyFor(string controlId)
        {
            switch (controlId)
            {
                case "OmnixOpenWorkspace": return "S.Ribbon.OpenScreentip";
                case "OmnixSettingsButton": return "S.Ribbon.SettingsScreentip";
                default: return null;
            }
        }

        public static string SupertipKeyFor(string controlId)
        {
            switch (controlId)
            {
                case "OmnixOpenWorkspace": return "S.Ribbon.OpenSupertip";
                case "OmnixSettingsButton": return "S.Ribbon.SettingsSupertip";
                default: return null;
            }
        }
    }
}
