using System;

namespace OMNIX.Core.Localization
{
    /// <summary>
    /// Pure fa/en language-tag normalization (no WPF), the single
    /// source of truth shared by Strings (WPF dictionaries) and
    /// ActivityLabels (pure, unit-tested on Linux) so every surface
    /// agrees on what counts as Persian: "dari", " fa" and "fa-AF"
    /// are Persian; "false" and "performance" are not.
    /// </summary>
    public static class LanguageTag
    {
        public const string English = "en";
        public const string Persian = "fa";

        public static string Normalize(string language)
        {
            // Accept culture forms ("fa-AF", "fa_IR") as well as the bare
            // "fa" the settings store, so a language tag coming from
            // Windows/Office culture info cannot silently fall to English.
            string tag = (language ?? "").Trim();
            if (string.Equals(tag, Persian, StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith(Persian + "-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith(Persian + "_", StringComparison.OrdinalIgnoreCase) ||
                // Dari (prs) and bibliographic Persian (per) are the same UI.
                string.Equals(tag, "prs", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("prs-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("prs_", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(tag, "farsi", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("farsi-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("farsi_", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(tag, "dari", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("dari-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("dari_", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(tag, "دری", StringComparison.Ordinal) ||
                string.Equals(tag, "فارسی", StringComparison.Ordinal) ||
                string.Equals(tag, "persian", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("persian-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("persian_", StringComparison.OrdinalIgnoreCase) ||
                // Native spellings a settings/import file may carry;
                // exact match only, so "دریچه" stays English.
                string.Equals(tag, "دری", StringComparison.Ordinal) ||
                tag.StartsWith("دری-", StringComparison.Ordinal) ||
                tag.StartsWith("دری_", StringComparison.Ordinal) ||
                string.Equals(tag, "فارسی", StringComparison.Ordinal) ||
                tag.StartsWith("فارسی-", StringComparison.Ordinal) ||
                tag.StartsWith("فارسی_", StringComparison.Ordinal) ||
                string.Equals(tag, "per", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("per-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("per_", StringComparison.OrdinalIgnoreCase) ||
                // ISO 639-2/3 Persian codes Windows/Office culture
                // data can carry ("fas", Iranian Persian "pes"):
                // without them a Persian culture fell to English.
                string.Equals(tag, "fas", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("fas-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("fas_", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(tag, "pes", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("pes-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("pes_", StringComparison.OrdinalIgnoreCase))
                return Persian;
            return English;
        }

        public static bool IsPersian(string language)
        {
            return Normalize(language) == Persian;
        }
    }
}
