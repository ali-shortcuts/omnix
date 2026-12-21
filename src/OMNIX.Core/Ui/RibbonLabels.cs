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

        /// <summary>Which drawn image (RibbonImage) a control gets;
        /// null for tab/groups. Both large buttons must have one — a
        /// large ribbon button with no image renders a blank icon area.</summary>
        public static string ImageKindFor(string controlId)
        {
            switch (controlId)
            {
                case "OmnixOpenWorkspace": return "workspace";
                case "OmnixSettingsButton": return "settings";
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

        /// <summary>Keytip (Alt-key shortcut) per control, resolved through
        /// the getKeytip callback like labels: Persian UI gets Persian
        /// keytip letters (م/ت) instead of the static Latin W/S the ribbon
        /// XML used to pin, and Invalidate() on a language switch re-queries
        /// them immediately. The tab keeps the brand keytip OX in both
        /// languages (its label is OMNIX in both). Groups get none —
        /// Office does not surface group keytips.</summary>
        public static string KeytipKeyFor(string controlId)
        {
            switch (controlId)
            {
                case "OmnixTab": return "S.Ribbon.TabKeytip";
                case "OmnixOpenWorkspace": return "S.Ribbon.OpenKeytip";
                case "OmnixSettingsButton": return "S.Ribbon.SettingsKeytip";
                default: return null;
            }
        }
    }
}
