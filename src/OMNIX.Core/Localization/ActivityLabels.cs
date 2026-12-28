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
            // An emitter with an empty middle segment
            // ("repairing tool call ·  · at=...") rendered
            // a doubled separator in the pane; an empty
            // canonical segment is never exact target text.
            while (text.Contains(" ·  · "))
                text = text.Replace(" ·  · ", " · ");

            // Canonical value segments right after their
            // emitter prefix (load_skill auto/none/
            // composition, context none): scoped to the
            // prefix so a sheet/target named "none" or
            // "auto" elsewhere stays exact.
            text = ReplaceSegment(text, "load_skill · auto",
                T("S.Activity.Skill") + " · " +
                T("S.Activity.Auto"));
            text = ReplaceSegment(text, "load_skill · none",
                T("S.Activity.Skill") + " · " +
                T("S.Activity.None"));
            text = ReplaceSegment(text, "load_skill · composition",
                T("S.Activity.Skill") + " · " +
                T("S.Activity.Composition"));
            text = ReplaceSegment(text, "context · none",
                T("S.Activity.Context") + " · " +
                T("S.Activity.None"));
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
                "alignment \u00b7 execute now, no more listing",
                T("S.Activity.AlignmentExecute"));
            text = ReplacePrefix(text, "repairing tool call",
                T("S.Activity.RepairingToolCall"));
            text = ReplacePrefix(text, "reading model reply",
                T("S.Activity.ReadingModelReply"));
            text = ReplacePrefix(text, "plan required",
                T("S.Activity.PlanRequired"));
            text = ReplacePrefix(text, "alignment",
                T("S.Activity.Alignment"));
            text = text.Replace(" \u00b7 attempt ",
                " \u00b7 " + T("S.Activity.Attempt") + " ");
            text = ReplaceSegment(text,
                "execute now, no more listing",
                T("S.Activity.ExecuteNow"));
            text = ReplaceSegment(text, "raw XML",
                T("S.Activity.RawXml"));
            // Before the generic " · next " rule below,
            // which left the exact tool name behind.
            text = ReplaceSegment(text, "next build_database",
                T("S.Activity.NextBuild"));
            // Confirmation label puts the template fallback
            // BEFORE the stages segment ("build_database ·
            // custom · 5 stages · sheets"); the trailing
            // custom rule below never saw it. Scoped to the
            // canonical prefix + stages so a sheet named
            // "custom" elsewhere stays exact.
            text = System.Text.RegularExpressions.Regex.Replace(text,
                @"^build_database · custom(?= · \d+ stages(?: · |$))",
                "build_database · " + T("S.Activity.Custom"));
            // Canonical build label starts "build_database ·"
            // <template> · at=database / <n> stages (template
            // id stays exact); only the "building database"
            // wording localized before. A bare tool-phase
            // label ("build_database · preview") is the exact
            // tool name and must not be rewritten.
            if (text.StartsWith("build_database · ",
                    StringComparison.Ordinal) &&
                (text.Contains(" · at=database") ||
                 System.Text.RegularExpressions.Regex.IsMatch(
                     text, @" · \d+ stages( · |$)")))
                text = T("S.Activity.BuildingDatabase") +
                    text.Substring("build_database".Length);

            text = text.Replace(" · round ",
                " · " + T("S.Activity.Round") + " ");
            text = text.Replace(" · next ",
                " · " + T("S.Activity.Next") + " ");
            // Whole segment only: free-text stage/target
            // segments ("building databases") were corrupted
            // by the boundary-less replace, exactly the class
            // the phase-suffix code below already fixed.
            text = ReplaceSegment(text, "building database",
                T("S.Activity.BuildingDatabase"));
            text = System.Text.RegularExpressions.Regex.Replace(text,
                @"(?<=\d) stages(?=$| · )",
                " " + T("S.Activity.Stages"));
            // Plan label's trailing template fallback
            // ("plan · 5 stages · custom") stayed English;
            // scoped to the stages segment so a sheet or
            // target named "custom" stays exact.
            text = System.Text.RegularExpressions.Regex.Replace(text,
                @"(?<=\d+ (?:stages|مرحله) · )custom$",
                T("S.Activity.Custom"));
            // Leading canonical segment: a label that STARTS
            // with tool=/ribbon= stayed English in the fa pane
            // (only the mid-label " \u00b7 tool=" form localized).
            if (text.StartsWith("tool=", StringComparison.Ordinal))
                text = T("S.Activity.Tool") + "=" +
                    text.Substring("tool=".Length);
            else if (text.StartsWith("ribbon=",
                         StringComparison.Ordinal))
                text = T("S.Activity.Ribbon") + "=" +
                    text.Substring("ribbon=".Length);
            text = text.Replace(" · tool=",
                " · " + T("S.Activity.Tool") + "=");
            text = text.Replace(" · ribbon=",
                " · " + T("S.Activity.Ribbon") + "=");
            text = ReplaceSegment(text, "action=apply",
                T("S.Activity.Action") + "=" +
                T("S.Activity.Apply"));
            text = ReplaceSegment(text, "action=verify",
                T("S.Activity.Action") + "=" +
                T("S.Activity.Verify"));
            text = ReplaceSegment(text, "action=repair",
                T("S.Activity.Action") + "=" +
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
                        {
                            string rest = seg.Substring(eq);
                            // evidence=provider=x / evidence=
                            // error=CODE: the inner canonical
                            // key stayed English in fa.
                            if (seg.Substring(0, eq) == "evidence" &&
                                rest.Length > 1)
                            {
                                int innerEq = rest.IndexOf('=', 1);
                                if (innerEq > 1)
                                {
                                    string innerKey =
                                        rest.Substring(1, innerEq - 1);
                                    string inner = ScopeWord(
                                        innerKey, fa);
                                    if (inner != null)
                                        // The inner VALUE too:
                                        // evidence=finish=length
                                        // localized only the key
                                        // and left "length" (and
                                        // model=none, images=True,
                                        // detail=...) in English.
                                        // ScopeValue passes exact
                                        // tool/provider/error-code
                                        // values through untouched.
                                        rest = "=" + inner + "=" +
                                            ScopeValue(innerKey,
                                                rest.Substring(
                                                    innerEq + 1), fa);
                                }
                            }
                            // Canonical VALUES of detail=/
                            // category=/finish=/images=/
                            // model=none stayed English
                            // tokens in the fa pane.
                            string scopeKey = seg.Substring(0, eq);
                            if (rest.Length > 1 &&
                                scopeKey != "evidence")
                                rest = "=" + ScopeValue(scopeKey,
                                    rest.Substring(1), fa);
                            segments[i] = scoped + rest;
                        }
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
            // long, not int: a huge span overflowed the cast
            // and rendered a negative minute label.
            long totalSeconds = (long)span.TotalSeconds;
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
                case "user_decision": return fa ? "\u062a\u0635\u0645\u06cc\u0645 \u06a9\u0627\u0631\u0628\u0631" : "user decision";
                case "transient_failure": return fa ? "\u062e\u0637\u0627\u06cc \u06af\u0630\u0631\u0627\u06cc \u0627\u0631\u0627\u0626\u0647\u200c\u062f\u0647\u0646\u062f\u0647" : "transient provider failure";
                case "no_model_selected": return fa ? "\u0645\u062f\u0644\u06cc \u0627\u0646\u062a\u062e\u0627\u0628 \u0646\u0634\u062f\u0647" : "no model selected";
                case "raw_tool_xml_unparsed": return fa ? "\u0641\u0631\u0627\u062e\u0648\u0627\u0646 \u0645\u062a\u0646\u06cc \u0627\u0628\u0632\u0627\u0631 \u062e\u0648\u0627\u0646\u062f\u0647 \u0646\u0634\u062f" : "text tool call could not be read";
                case "discovery_loop": return fa ? "\u062d\u0644\u0642\u0647 \u06a9\u0634\u0641 \u0628\u062f\u0648\u0646 \u0627\u062c\u0631\u0627" : "discovery loop, nothing executed";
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
                case "model": return fa ? "مدل" : "model";
                case "provider": return fa ? "ارائه‌دهنده" : "provider";
                case "images": return fa ? "تصویر" : "images";
                case "retry_after_seconds": return fa ? "تلاش دوباره پس از (ثانیه)" : "retry after (seconds)";
                case "discovery": return fa ? "کشف" : "discovery";
                case "tool": return fa ? "ابزار" : "tool";
                case "category": return fa ? "دسته" : "category";
                case "boundSeconds":
                    return fa ? "سقف انتظار (ثانیه)" : "bound (seconds)";
                case "stallSeconds":
                    return fa ? "توقف جریان (ثانیه)" : "stall (seconds)";
                default: return null;
            }
        }

        // Canonical evidence values (detail/category/finish
        // tokens, booleans, model=none): fa wording for the
        // known tokens, readable spacing otherwise; exact
        // ids/codes (provider, tool, error) never reach here.
        private static string ScopeValue(string key, string value,
            bool fa)
        {
            if (!fa) return value;
            switch (key)
            {
                case "images":
                case "nativeTools":
                    if (value == "True") return "بله";
                    if (value == "False") return "خیر";
                    return value;
                case "model":
                    return value == "none" ? "هیچ‌کدام" : value;
                case "detail":
                    switch (value)
                    {
                        case "invalid_json":
                            return "JSON نامعتبر";
                        case "arguments_too_large":
                            return "آرگومان‌ها خیلی بزرگ";
                        case "arguments_not_json_object":
                            return "آرگومان‌ها شیء JSON نیست";
                        case "provider_native_arguments_malformed":
                            return "آرگومان بومی ارائه‌دهنده خراب";
                        default: return value.Replace('_', ' ');
                    }
                case "category":
                    switch (value)
                    {
                        case "circuit_open":
                            return "ارائه‌دهنده موقتاً بسته";
                        case "provider_unavailable":
                            return "ارائه‌دهنده در دسترس نیست";
                        case "provider_timeout":
                            return "مهلت ارائه‌دهنده تمام شد";
                        case "transport_failure":
                            return "خطای انتقال";
                        case "invalid_response":
                        case "embedded_error":
                            return "پاسخ نامعتبر";
                        case "empty_response":
                            return "پاسخ خالی";
                        case "stream_truncated":
                            return "جریان بریده شد";
                        case "unexpected_html_response":
                            return "پاسخ HTML غیرمنتظره";
                        case "invalid_api_key_format":
                            return "قالب کلید API نامعتبر";
                        case "native_tools_unsupported":
                            return "ابزار بومی پشتیبانی نمی‌شود";
                        default: return value.Replace('_', ' ');
                    }
                case "finish":
                    switch (value)
                    {
                        case "length": return "بریده شد (طول)";
                        case "stop": return "پایان عادی";
                        case "content_filter":
                            return "فیلتر محتوا";
                        case "tool_calls": return "فراخوان ابزار";
                        case "error": return "خطا";
                        case "eof_unverified":
                            return "پایان جریان تأیید نشد";
                        default: return value.Replace('_', ' ');
                    }
                default: return value;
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
                case "S.Activity.PlanRequired": return fa ? "برنامه اجرا لازم است" : "plan required";
                case "S.Activity.Settings": return fa ? "تنظیمات" : "Settings";
                case "S.Activity.Retrying": return fa ? "تلاش دوباره" : "Retrying";
                case "S.Activity.ReadingReply": return fa ? "خواندن پاسخ مدل" : "Reading model reply";
                case "S.Activity.Alignment": return fa ? "هم‌ترازی" : "Alignment";
                case "S.Activity.Attempt": return fa ? "تلاش" : "attempt";
                case "S.Activity.ExecuteNow": return fa ? "همین حالا اجرا کن، فهرست‌کردن بس است" : "execute now, no more listing";
                case "S.Activity.At": return fa ? "در" : "at";
                case "S.Activity.Why": return fa ? "برای" : "why";
                case "S.Activity.RawXml":
                    return fa ? "XML خام" : "raw XML";
                case "S.Activity.NextBuild":
                    return fa ? "بعدی: ساخت دیتابیس"
                        : "next: building database";
                case "S.Activity.Auto":
                    return fa ? "خودکار" : "auto";
                case "S.Activity.None":
                    return fa ? "هیچ‌کدام" : "none";
                case "S.Activity.Composition":
                    return fa ? "ترکیبی" : "composition";
                case "S.Activity.Custom":
                    return fa ? "سفارشی" : "custom";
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
            // Leading segment too: a label STARTING with
            // "building database"/"action=apply" stayed
            // English in the fa pane (only mid/last matched),
            // same class as leading tool=/ribbon=.
            if (text == token) return replacement;
            if (text.StartsWith(token + " · ",
                    StringComparison.Ordinal))
                return replacement + text.Substring(token.Length);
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
