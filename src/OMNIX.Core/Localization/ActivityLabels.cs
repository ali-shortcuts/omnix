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
            bool fa = LanguageTag.IsPersian(language);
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
            text = ReplacePrefix(text, "no valid answer",
                T("S.Activity.NoValidAnswer"));
            text = ReplacePrefix(text, "text tool protocol",
                T("S.Activity.TextToolProtocol"));
            // Gateway labels that leaked English into the fa pane.
            text = ReplacePrefix(text, "settings",
                T("S.Activity.Settings"));
            text = ReplacePrefix(text, "retrying",
                T("S.Activity.Retrying"));
            text = ReplacePrefix(text,
                "alignment · execute now, no more listing",
                T("S.Activity.AlignmentExecute"));
            text = ReplacePrefix(text, "repairing tool call",
                T("S.Activity.RepairingToolCall"));
            text = ReplacePrefix(text, "reading model reply",
                T("S.Activity.ReadingModelReply"));
            text = ReplacePrefix(text, "plan required",
                T("S.Activity.PlanRequired"));
            text = ReplacePrefix(text, "alignment",
                T("S.Activity.Alignment"));
            text = text.Replace(" · attempt ",
                " · " + T("S.Activity.Attempt") + " ");
            text = text.Replace(" · execute now, no more listing",
                " · " + T("S.Activity.ExecuteNow"));

            text = text.Replace(" · round ",
                " · " + T("S.Activity.Round") + " ");
            text = text.Replace(" · next ",
                " · " + T("S.Activity.Next") + " ");
            text = text.Replace(" · building database",
                " · " + T("S.Activity.BuildingDatabase"));
            text = System.Text.RegularExpressions.Regex.Replace(text,
                @"(?<=\d) stages(?=$| · )",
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
            // Whole-segment only: a boundary-less Replace corrupted
            // "failedWrites=2" into "ناموفقWrites=2" and rewrote sheet
            // names containing " · complete".
            // Phase is appended LAST by ChatView, so only the last
            // segment may be a phase: a sheet/target segment named
            // "complete" in the middle (before at=/why=) is exact
            // target text and must not be rewritten.
            text = ReplaceLastSegment(text, "inspect", T("S.Activity.Inspect"));
            text = ReplaceLastSegment(text, "preview", T("S.Activity.Preview"));
            text = ReplaceLastSegment(text, "complete", T("S.Activity.Complete"));
            text = ReplaceLastSegment(text, "failed", T("S.Activity.Failed"));
            text = ReplaceLastSegment(text, "cancelled", T("S.Activity.Cancelled"));
            text = ReplaceLastSegment(text, "visual", T("S.Activity.Visual"));
            // Where/why/scope segments (at=/why=/queryChars=/rows=…):
            // canonical tokens from WhereWhy + executor scope counts,
            // localized segment-wise so exact tool/target text in the
            // other segments is never rewritten. Counts only — the
            // executor never puts query/document values in a label.
            string[] segments = text.Split(
                new[] { " · " }, StringSplitOptions.None);
            bool seenWhereWhy = false;
            for (int i = 0; i < segments.Length; i++)
            {
                string seg = segments[i];
                if (seg.StartsWith("at=", StringComparison.Ordinal))
                {
                    seenWhereWhy = true;
                    segments[i] = T("S.Activity.At") + "=" +
                        Place(seg.Substring(3), fa);
                }
                else if (seg.StartsWith("why=", StringComparison.Ordinal))
                {
                    seenWhereWhy = true;
                    segments[i] = T("S.Activity.Why") + "=" +
                        Purpose(seg.Substring(4), fa);
                }
                else if (seg == "verify" && i == segments.Length - 1)
                    segments[i] = T("S.Activity.Verify");
                else if (seg == "apply" && i == segments.Length - 1)
                    segments[i] = T("S.Activity.Apply");
                else if (seg == "repair" && i == segments.Length - 1)
                    segments[i] = T("S.Activity.Repair");
                else
                {
                    // Scope counts follow at=/why=; a target segment
                    // like a sheet named "rows=5" before them is exact.
                    int eq = seg.IndexOf('=');
                    if (seenWhereWhy && eq > 0)
                    {
                        string scoped = ScopeWord(seg.Substring(0, eq), fa);
                        if (scoped != null)
                            segments[i] = scoped + seg.Substring(eq);
                    }
                }
            }
            return string.Join(" · ", segments);
        }

        /// <summary>Canonical where/why for a tool call: which section
        /// OMNIX/the model goes to and for what purpose, as stable
        /// tokens the monitor can record and Localize can translate.
        /// Unknown tools still get an honest generic pair.</summary>
        public static string WhereWhy(string toolName)
        {
            string at, why;
            switch (toolName ?? "")
            {
                case "search_document": at = "document"; why = "find_in_document"; break;
                case "read_document": case "read_document_map":
                case "read_document_section":
                    at = "document"; why = "inspect_document"; break;
                case "read_selection": at = "selection"; why = "inspect_selection"; break;
                case "read_presentation": at = "presentation"; why = "inspect_presentation"; break;
                case "search_conversation": at = "conversation"; why = "find_in_conversation"; break;
                case "search_office_reference": at = "office_reference"; why = "look_up_reference"; break;
                case "list_office_capabilities": at = "capabilities"; why = "list_capabilities"; break;
                case "execute_office_capability": at = "office"; why = "apply_change"; break;
                case "list_omnix_tools": at = "omnix_tools"; why = "list_tools"; break;
                case "read_omnix_settings": at = "omnix_settings"; why = "read_settings"; break;
                case "update_omnix_settings": at = "omnix_settings"; why = "change_settings"; break;
                case "read_office_access": at = "office_access"; why = "check_access"; break;
                case "load_skill": at = "skill_library"; why = "load_know_how"; break;
                case "get_office_template": at = "template_library"; why = "get_template"; break;
                case "submit_execution_plan": at = "plan"; why = "plan_steps"; break;
                case "verify_execution_plan": at = "plan"; why = "verify_result"; break;
                case "build_database": at = "database"; why = "build_database"; break;
                case "show_office_tool": at = "office"; why = "show_tool"; break;
                case "capture_chart_as_image": at = "chart"; why = "capture_view"; break;
                case "capture_slide_as_image": at = "slide"; why = "capture_view"; break;
                case "capture_current_view_as_image": at = "current_view"; why = "capture_view"; break;
                case "create_data_table": case "write_to_cell":
                case "insert_formula": case "rewrite_selected_text":
                case "insert_slide": case "add_speaker_notes":
                case "highlight_range": case "format_range":
                    at = "document"; why = "apply_change"; break;
                default: at = "office"; why = "run_tool"; break;
            }
            return "at=" + at + " · why=" + why;
        }

        /// <summary>Per-step speed for one chronological line: how long
        /// the previous step took (delta) and the request total so
        /// far. Latin digits; the pane localizes digits for fa.</summary>
        public static string FormatStepTiming(TimeSpan step,
            TimeSpan total, string language)
        {
            // Dense one-line prefix: "+3.2s/12s" = previous step /
            // request total. Words would push the actual activity
            // off the single line.
            return "+" + FormatDuration(step, language) + "/" +
                FormatDuration(total, language);
        }

        public static string FormatDuration(TimeSpan span, string language)
        {
            if (span < TimeSpan.Zero) span = TimeSpan.Zero;
            bool fa = IsFa(language);
            string sec = fa ? " ث" : "s";
            if (span.TotalMilliseconds < 999.5)
                return (int)Math.Round(span.TotalMilliseconds) +
                    (fa ? " میلی‌ثانیه" : "ms");
            if (span.TotalSeconds < 60)
            {
                if (span.TotalSeconds >= 59.95)
                    return "1:00" + (fa ? " دقیقه" : "m");
                string value = span.TotalSeconds.ToString("0.0",
                    System.Globalization.CultureInfo.InvariantCulture);
                if (value.EndsWith(".0", StringComparison.Ordinal))
                    value = value.Substring(0, value.Length - 2);
                // Persian decimal separator, not a Latin point left
                // behind after digit localization (۳٫۲, not ۳.۲).
                if (fa) value = value.Replace('.', '٫');
                return value + sec;
            }
            int totalSeconds = (int)span.TotalSeconds;
            if (totalSeconds >= 3600)
                return (totalSeconds / 3600) + ":" +
                    ((totalSeconds % 3600) / 60).ToString("00",
                        System.Globalization.CultureInfo.InvariantCulture) + ":" +
                    (totalSeconds % 60).ToString("00",
                        System.Globalization.CultureInfo.InvariantCulture) +
                    // h:mm:ss is HOURS: labelling it minutes ("m" /
                    // دقیقه) understated a long build 60x.
                    (fa ? " ساعت" : "h");
            return (totalSeconds / 60) + ":" +
                (totalSeconds % 60).ToString("00",
                    System.Globalization.CultureInfo.InvariantCulture) +
                (fa ? " دقیقه" : "m");
        }

        // Same spellings Strings.Normalize accepts (kept local: this
        // file stays WPF-free for the Linux test build). The old
        // StartsWith("fa"/"prs"/"per") missed "dari"/"دری"/"فارسی" and
        // padded tags — Persian pane, English activity lines — and
        // false-matched unrelated codes ("fao", "prsx").
        private static bool IsFa(string language)
        {
            // One source of truth: "dari", " fa" and "fa-AF" must agree
            // with the rest of the UI, and "false"/"performance" are
            // not Persian.
            return LanguageTag.IsPersian(language);
        }

        private static string Place(string token, bool fa)
        {
            switch (token)
            {
                case "document": return fa ? "سند" : "document";
                case "selection": return fa ? "انتخاب فعلی" : "selection";
                case "presentation": return fa ? "ارائه" : "presentation";
                case "conversation": return fa ? "گفت‌وگو" : "conversation";
                case "office_reference": return fa ? "مرجع آفیس" : "Office reference";
                case "capabilities": return fa ? "قابلیت‌های آفیس" : "Office capabilities";
                case "office": return fa ? "آفیس" : "Office";
                case "omnix_tools": return fa ? "ابزارهای OMNIX" : "OMNIX tools";
                case "omnix_settings": return fa ? "تنظیمات OMNIX" : "OMNIX settings";
                case "office_access": return fa ? "دسترسی آفیس" : "Office access";
                case "skill_library": return fa ? "کتابخانه مهارت" : "skill library";
                case "template_library": return fa ? "کتابخانه قالب" : "template library";
                case "plan": return fa ? "برنامه اجرا" : "execution plan";
                case "database": return fa ? "دیتابیس" : "database";
                case "chart": return fa ? "نمودار" : "chart";
                case "slide": return fa ? "اسلاید" : "slide";
                case "current_view": return fa ? "نمای فعلی" : "current view";
                case "provider": return fa ? "ارائه‌دهنده مدل" : "model provider";
                case "confirmation": return fa ? "تأیید کاربر" : "user confirmation";
                case "office_context": return fa ? "زمینه آفیس" : "Office context";
                default: return token.Replace('_', ' ');
            }
        }

        private static string Purpose(string token, bool fa)
        {
            switch (token)
            {
                case "find_in_document": return fa ? "یافتن در سند" : "find in document";
                case "inspect_document": return fa ? "بررسی سند" : "inspect document";
                case "inspect_selection": return fa ? "بررسی انتخاب" : "inspect selection";
                case "inspect_presentation": return fa ? "بررسی ارائه" : "inspect presentation";
                case "find_in_conversation": return fa ? "یافتن در گفت‌وگو" : "find in conversation";
                case "look_up_reference": return fa ? "جستجوی مرجع" : "look up reference";
                case "list_capabilities": return fa ? "دیدن قابلیت‌ها" : "list capabilities";
                case "apply_change": return fa ? "اعمال تغییر" : "apply change";
                case "list_tools": return fa ? "دیدن ابزارها" : "list tools";
                case "read_settings": return fa ? "خواندن تنظیمات" : "read settings";
                case "change_settings": return fa ? "تغییر تنظیمات" : "change settings";
                case "check_access": return fa ? "بررسی دسترسی" : "check access";
                case "load_know_how": return fa ? "بارگذاری روش کار" : "load know-how";
                case "get_template": return fa ? "گرفتن قالب" : "get template";
                case "plan_steps": return fa ? "چیدن گام‌ها" : "plan steps";
                case "verify_result": return fa ? "بررسی نتیجه" : "verify result";
                case "build_database": return fa ? "ساخت دیتابیس" : "build database";
                case "build_database_stage": return fa ? "ساخت این بخش دیتابیس" : "build this database part";
                case "build_locally": return fa ? "ساخت محلی بدون انتظار مدل" : "build locally, no model wait";
                case "capture_view": return fa ? "دیدن نما" : "capture view";
                case "run_tool": return fa ? "اجرای ابزار" : "run tool";
                case "read_context": return fa ? "خواندن زمینه برای پاسخ" : "read context before answering";
                case "resolve_model": return fa ? "انتخاب مدل" : "resolve model";
                case "await_reply": return fa ? "در انتظار پاسخ مدل" : "await model reply";
                case "streaming_reply": return fa ? "دریافت پاسخ مدل" : "receiving model reply";
                case "model_chose_tool": return fa ? "مدل این ابزار را خواست" : "model chose this tool";
                case "provider_error": return fa ? "ارائه‌دهنده خطا داد" : "provider returned an error";
                case "provider_refusal": return fa ? "مدل رد کرد (فیلتر محتوا)" : "model refused (content filter)";
                case "empty_response": return fa ? "پاسخ خالی آمد" : "empty response";
                case "text_without_tool": return fa ? "متن آمد ولی ابزار اجرا نشد" : "text only, no tool call";
                case "multiple_tool_calls": return fa ? "چند ابزار هم‌زمان خواست" : "multiple parallel tool calls";
                case "malformed_tool_args": return fa ? "آرگومان ابزار خراب بود" : "malformed tool arguments";
                case "tool_not_whitelisted": return fa ? "ابزار مجاز نبود" : "tool not in whitelist";
                case "output_truncated": return fa ? "خروجی مدل بریده شد" : "model output truncated";
                case "no_native_tool_calling": return fa ? "ابزار بومی ندارد؛ مسیر متنی" : "no native tool calling; text route";
                case "model_not_tool_verified": return fa ? "مدل آزمایش ابزار را نگذرانده" : "model not verified for tools";
                case "vision_not_supported": return fa ? "مدل بینایی ندارد" : "model has no vision";
                case "provider_circuit_open": return fa ? "ارائه‌دهنده موقتاً بسته است" : "provider temporarily circuit-open";
                case "provider_timeout": return fa ? "مدل به‌موقع پاسخ نداد" : "model did not answer in time";
                case "write_failed": return fa ? "نوشتن موفق نشد" : "write did not succeed";
                case "write_not_verified": return fa ? "نوشتن تأیید نشد" : "write could not be verified";
                case "known_intent": return fa ? "درخواست شناخته‌شده، اجرای مستقیم" : "known request, direct execution";
                case "text_protocol_call": return fa ? "فراخوان ابزار متنی" : "text tool call";
                case "malformed_arguments": return fa ? "آرگومان ابزار خراب بود" : "malformed tool arguments";
                case "show_tool": return fa ? "نمایش ابزار در روبان" : "show the ribbon tool";
                case "user_decision": return fa ? "تصمیم کاربر" : "user decision";
                case "transient_failure": return fa ? "خطای گذرای ارائه‌دهنده" : "transient provider failure";
                case "no_model_selected": return fa ? "مدلی انتخاب نشده" : "no model selected";
                case "raw_tool_xml_unparsed": return fa ? "فراخوان متنی ابزار خوانده نشد" : "text tool call could not be read";
                case "discovery_loop": return fa ? "حلقه جستجو بدون پیشرفت" : "discovery loop without progress";
                default: return token.Replace('_', ' ');
            }
        }

        private static string ScopeWord(string key, bool fa)
        {
            switch (key)
            {
                case "queryChars": return fa ? "نویسه جستجو" : "qChars";
                case "rows": return fa ? "ردیف" : "rows";
                case "cols": return fa ? "ستون" : "cols";
                case "items": return fa ? "مورد" : "items";
                case "chars": return fa ? "نویسه" : "chars";
                case "evidence": return fa ? "شاهد" : "evidence";
                case "detail": return fa ? "جزئیات" : "detail";
                case "error": return fa ? "خطا" : "error";
                case "finish": return fa ? "پایان" : "finish";
                case "toolCalls": return fa ? "فراخوان ابزار" : "tool calls";
                case "nativeTools": return fa ? "ابزار بومی" : "native tools";
                case "repairTurns": return fa ? "دور اصلاح" : "repair rounds";
                case "successfulWrites": return fa ? "نوشتن موفق" : "writes ok";
                case "failedWrites": return fa ? "نوشتن ناموفق" : "writes failed";
                default: return null;
            }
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
                case "S.Activity.TextToolProtocol": return fa ? "پروتکل متنی ابزار" : "Text tool protocol";
                case "S.Activity.NoValidAnswer": return fa ? "پاسخ معتبر نیامد" : "No valid answer";
                case "S.Activity.AlignmentExecute": return fa ? "هم‌راستایی · همین حالا اجرا کن، فهرست‌کردن بس است" : "alignment · execute now, no more listing";
                case "S.Activity.RepairingToolCall": return fa ? "اصلاح فراخوان ابزار" : "repairing tool call";
                case "S.Activity.ReadingModelReply": return fa ? "خواندن پاسخ مدل" : "reading model reply";
                case "S.Activity.PlanRequired": return fa ? "برنامه لازم است" : "plan required";
                case "S.Activity.Settings": return fa ? "تنظیمات" : "Settings";
                case "S.Activity.Retrying": return fa ? "تلاش دوباره" : "Retrying";
                case "S.Activity.ReadingReply": return fa ? "خواندن پاسخ مدل" : "Reading model reply";
                case "S.Activity.Alignment": return fa ? "هم‌ترازی" : "Alignment";
                case "S.Activity.Attempt": return fa ? "تلاش" : "attempt";
                case "S.Activity.ExecuteNow": return fa ? "همین حالا اجرا کن، فهرست‌کردن بس است" : "execute now, no more listing";
                case "S.Activity.At": return fa ? "در" : "at";
                case "S.Activity.Why": return fa ? "برای" : "why";
                default: return key;
            }
        }

        private static string ReplaceLastSegment(string text, string token,
            string replacement)
        {
            string needle = " · " + token;
            if (text.EndsWith(needle, StringComparison.Ordinal))
                return text.Substring(0, text.Length - needle.Length) +
                    " · " + replacement;
            if (text == token) return replacement;
            return text;
        }

        private static string ReplaceSegment(string text, string token,
            string replacement)
        {
            string needle = " · " + token;
            int at = 0;
            while ((at = text.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
            {
                int after = at + needle.Length;
                if (after == text.Length ||
                    text.Substring(after).StartsWith(" · ", StringComparison.Ordinal))
                {
                    text = text.Substring(0, at) + " · " + replacement +
                        text.Substring(after);
                    at += 3 + replacement.Length;
                }
                else at = after;
            }
            return text;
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
