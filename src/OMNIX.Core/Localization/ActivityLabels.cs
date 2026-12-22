using System;

namespace OMNIX.Core.Localization
{
    /// <summary>
    /// Localizes the canonical live-activity label for display. The
    /// gateway/executor emit stable English tokens (context, load_skill,
    /// waiting for model, tool=, ribbon=, action=) so the bug monitor
    /// kind stays language-independent; the pane shows the selected
    /// fa/en wording only — never both languages mixed. Exact tool
    /// names, sheet/range targets and template ids pass through.
    /// </summary>
    public static class ActivityLabels
    {
        public static string Localize(string label, string language,
            Func<string, string> lookup = null)
        {
            if (string.IsNullOrEmpty(label)) return label ?? "";
            bool fa = language != null &&
                (language.StartsWith("fa", StringComparison.OrdinalIgnoreCase) ||
                 language.StartsWith("prs", StringComparison.OrdinalIgnoreCase) ||
                 language.StartsWith("per", StringComparison.OrdinalIgnoreCase));
            // Phase-suffix keys live in BuiltIn only (no XML key-count
            // churn); a lookup that returns the raw key means missing,
            // so fall back to the built-in fa/en wording.
            Func<string, string> T = key =>
            {
                string value = lookup == null ? null : lookup(key);
                return string.IsNullOrEmpty(value) || value == key
                    ? BuiltIn(key, fa) : value;
            };
            string text = label;

            text = ReplacePrefix(text, "waiting for model",
                T("S.Execution.Phase.Waiting"));
            text = ReplacePrefix(text, "context",
                T("S.Activity.Context"));
            text = ReplacePrefix(text, "load_skill",
                T("S.Activity.Skill"));
            text = ReplacePrefix(text, "skill loaded",
                T("S.Activity.Skill"));
            text = ReplacePrefix(text, "provider",
                T("S.Activity.Provider"));
            text = ReplacePrefix(text, "thinking",
                T("S.Activity.Thinking"));
            text = ReplacePrefix(text, "tool",
                T("S.Activity.Tool"));
            text = ReplacePrefix(text, "plan",
                T("S.Activity.Plan"));

            text = text.Replace(" · round ",
                " · " + T("S.Activity.Round") + " ");
            text = text.Replace(" · next ",
                " · " + T("S.Activity.Next") + " ");
            text = text.Replace(" · building database",
                " · " + T("S.Activity.BuildingDatabase"));
            text = text.Replace(" stages",
                " " + T("S.Activity.Stages"));
            text = text.Replace(" · tool=",
                " · " + T("S.Activity.Tool") + "=");
            text = text.Replace(" · ribbon=",
                " · " + T("S.Activity.Ribbon") + "=");
            text = text.Replace(" · action=apply",
                " · " + T("S.Activity.Action") + "=" +
                T("S.Activity.Apply"));
            text = text.Replace(" · action=verify",
                " · " + T("S.Activity.Action") + "=" +
                T("S.Activity.Verify"));
            text = text.Replace(" · action=repair",
                " · " + T("S.Activity.Action") + "=" +
                T("S.Activity.Repair"));
            // Tool lifecycle phase suffix (ChatView appends it so
            // inspect/preview/complete of the same tool are distinct
            // chronological lines, not one deduped label).
            text = text.Replace(" · inspect",
                " · " + T("S.Activity.Inspect"));
            text = text.Replace(" · preview",
                " · " + T("S.Activity.Preview"));
            text = text.Replace(" · complete",
                " · " + T("S.Activity.Complete"));
            text = text.Replace(" · failed",
                " · " + T("S.Activity.Failed"));
            text = text.Replace(" · cancelled",
                " · " + T("S.Activity.Cancelled"));
            text = text.Replace(" · visual",
                " · " + T("S.Activity.Visual"));
            return text;
        }

        // Built-in mirror of S.Activity.* / S.Execution.Phase.Waiting
        // for non-WPF callers/tests; the pane passes Strings.T lookup.
        private static string BuiltIn(string key, bool fa)
        {
            switch (key)
            {
                case "S.Execution.Phase.Waiting": return fa ? "انتظار مدل" : "Waiting for model";
                case "S.Activity.Context": return fa ? "زمینه" : "Context";
                case "S.Activity.Skill": return fa ? "مهارت" : "Skill";
                case "S.Activity.Provider": return fa ? "ارائه‌دهنده" : "Provider";
                case "S.Activity.Round": return fa ? "دور" : "Round";
                case "S.Activity.Thinking": return fa ? "فکر کردن" : "Thinking";
                case "S.Activity.Tool": return fa ? "ابزار" : "Tool";
                case "S.Activity.Plan": return fa ? "برنامه" : "Plan";
                case "S.Activity.Stages": return fa ? "مرحله" : "stages";
                case "S.Activity.Ribbon": return fa ? "روبان" : "ribbon";
                case "S.Activity.Action": return fa ? "عمل" : "action";
                case "S.Activity.Apply": return fa ? "اجرا" : "apply";
                case "S.Activity.Verify": return fa ? "بررسی" : "verify";
                case "S.Activity.Repair": return fa ? "اصلاح" : "repair";
                case "S.Activity.BuildingDatabase": return fa ? "ساخت دیتابیس" : "building database";
                case "S.Activity.Next": return fa ? "بعدی" : "next";
                case "S.Activity.Inspect": return fa ? "بررسی مقصد" : "inspect";
                case "S.Activity.Preview": return fa ? "پیش‌نمایش" : "preview";
                case "S.Activity.Complete": return fa ? "تمام شد" : "complete";
                case "S.Activity.Failed": return fa ? "ناموفق" : "failed";
                case "S.Activity.Cancelled": return fa ? "لغو شد" : "cancelled";
                case "S.Activity.Visual": return fa ? "بررسی دیداری" : "visual check";
                default: return key;
            }
        }

        private static string ReplacePrefix(string text, string token,
            string replacement)
        {
            if (text.Equals(token, StringComparison.Ordinal))
                return replacement;
            if (text.StartsWith(token + " · ", StringComparison.Ordinal) ||
                text.StartsWith(token + " ✓", StringComparison.Ordinal))
                return replacement + text.Substring(token.Length);
            return text;
        }
    }
}
