using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Tools
{
    /// <summary>One paragraph of a generated Word template (Afghan official
    /// letter / meeting minutes). Role drives the native Word style the COM
    /// layer applies (title|heading|body); Bold is an explicit override for
    /// lines such as موضوع that are body-styled but emphasised.</summary>
    public sealed class WordTemplateParagraph
    {
        public string Text;
        public string Role;
        public bool Bold;
    }

    public sealed class WordTemplatePlan
    {
        public string CapabilityId;
        public bool Persian;
        public List<WordTemplateParagraph> Paragraphs =
            new List<WordTemplateParagraph>();
        /// <summary>Bracketed gaps the caller did not supply (letter number,
        /// date, names...). OMNIX never invents them; the preview and the
        /// reply must list every placeholder left in the document.</summary>
        public List<string> Placeholders = new List<string>();
        public string JoinedText
        {
            get
            {
                return string.Join("\r",
                    Paragraphs.Select(p => p.Text).ToArray());
            }
        }
    }

    public sealed class WordDirectionPlan
    {
        public bool Persian;          // fa => RTL, en => LTR
        public string Alignment;      // start|justify|center|keep
        public string FontName;       // null = keep current font
        public int LanguageId;        // 1065 fa-IR, 1033 en-US
    }

    /// <summary>
    /// Pure validation/planning for the Word-lane capabilities added on top
    /// of the original 69 (templates, direction, single-revision/comment
    /// review, even-page header/footer, table delete, style modify,
    /// bookmark hyperlink, footnote/endnote delete, content-control text).
    /// Everything here is deterministic and COM-free so it is proven by the
    /// database test suite on any OS; the COM layer
    /// (OfficeCapabilityWordLane) only executes a validated plan, reads the
    /// result back, and removes its own partial work on failure. Every
    /// capability stays behind the existing execute_office_capability
    /// whitelist + preview/confirmation + document-scope checks: an id not
    /// in <see cref="Ids"/> (and not in the older registry) never runs.
    /// </summary>
    public static class WordLane
    {
        public const int MaxFieldChars = 500;
        public const int MaxBodyChars = 20000;
        public const int MaxListItems = 100;
        public const int MaxTemplateParagraphs = 200;
        public const int MaxDirectionParagraphs = 500;

        public static readonly string[] Ids =
        {
            "document.template_letter",
            "document.template_minutes",
            "selection.direction",
            "comment.delete_one",
            "table.delete",
            "style.modify",
            "header.even_page",
            "footer.even_page",
            "hyperlink.bookmark",
            "footnote.delete",
            "endnote.delete",
            "content_control.set_text"
        };

        /// <summary>Resolve a requested dropdown/combo-box value to
        /// one entry index (0-based), matching display Text first,
        /// then the stored Value — a model naming the Value ("AF")
        /// when the display Text differs ("Afghanistan") previously
        /// wrote raw text into the control, and a value not in the
        /// list at all landed as free text in a dropdown. Duplicate
        /// matches refuse instead of picking the first.</summary>
        public static int ResolveDropdownEntry(
            IList<string> texts, IList<string> values, string requested)
        {
            string wanted = (requested ?? "").Trim();
            if (wanted.Length == 0)
                throw new ArgumentException(
                    "text must name one of the drop-down entries.");
            int count = Math.Max(texts == null ? 0 : texts.Count,
                                 values == null ? 0 : values.Count);
            foreach (bool byText in new[] { true, false })
            {
                int found = -1;
                for (int i = 0; i < count; i++)
                {
                    string candidate = byText
                        ? (texts != null && i < texts.Count ? texts[i] : null)
                        : (values != null && i < values.Count ? values[i] : null);
                    if (!string.Equals((candidate ?? "").Trim(), wanted,
                            StringComparison.OrdinalIgnoreCase)) continue;
                    if (found >= 0)
                        throw new InvalidOperationException(
                            "More than one drop-down entry matches '" +
                            wanted + "'; refusing an ambiguous selection.");
                    found = i;
                }
                if (found >= 0) return found;
            }
            throw new ArgumentException(
                "'" + wanted + "' is not one of the drop-down entries: " +
                string.Join(", ", (texts ?? new List<string>())
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Take(20)) + ".");
        }

        /// <summary>True when the arg is present AND not JSON null:
        /// {"fontSize":null} means "not supplied", exactly as
        /// validation reads it — apply used to write the fallback.
        /// </summary>
        public static bool HasArg(JObject a, string key)
        {
            var token = a == null ? null : a[key];
            return token != null && token.Type != JTokenType.Null;
        }

        /// <summary>Non-throwing ResolveDropdownEntry for combo
        /// boxes, which legally accept typed free text: false when
        /// no entry matches (caller writes the text); duplicate
        /// matches still refuse.</summary>
        public static bool TryResolveDropdownEntry(
            IList<string> texts, IList<string> values,
            string requested, out int index)
        {
            index = -1;
            if ((requested ?? "").Trim().Length == 0) return false;
            try
            {
                index = ResolveDropdownEntry(texts, values, requested);
                return true;
            }
            catch (ArgumentException) { index = -1; return false; }
        }

        /// <summary>Preview-time drop-down/combo validation, mirroring
        /// apply exactly: a drop-down list accepts only a listed
        /// entry (by display Text or stored Value) and preview must
        /// refuse an unlisted value BEFORE confirmation instead of
        /// showing it as settable and failing at apply; a combo box
        /// legally accepts typed text. Returns the display text
        /// that will land.</summary>
        public static string PreviewDropdownText(
            IList<string> texts, IList<string> values,
            string requested, bool combo)
        {
            int index;
            if (TryResolveDropdownEntry(texts, values, requested,
                    out index))
                return texts != null && index < texts.Count
                    ? texts[index] : (requested ?? "").Trim();
            if (combo) return requested ?? "";
            // Re-throw the precise refusal (unlisted / empty).
            ResolveDropdownEntry(texts, values, requested);
            return requested ?? "";
        }
        public static bool IsLaneCapability(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            string normalized = id.Trim().ToLowerInvariant();
            return Ids.Contains(normalized);
        }

        /// <summary>True when a faithful journal before-snapshot exists, so
        /// the preview may promise Journal Reject. Everything else must say
        /// plainly that only Word's own Undo can step back.</summary>
        public static bool JournalReversible(string id)
        {
            switch ((id ?? "").Trim().ToLowerInvariant())
            {
                case "document.template_letter":
                case "document.template_minutes":
                case "header.even_page":
                case "footer.even_page":
                    return true;
                default:
                    return false;
            }
        }

        // ------------------------------------------------------------ text
        /// <summary>Reject control characters and bidi override/isolate
        /// controls in template fields: an official letter must not carry
        /// invisible direction spoofing. ZWNJ/ZWJ (می‌شود) stay legal.</summary>
        public static string CleanField(string value, string key,
            int maxChars, bool required)
        {
            string text = (value ?? "").Trim();
            // Trim leaves ZWNJ/ZWSP/word-joiner: invisible-only
            // text is not a subject/body/name. Interior ZWNJ in
            // می‌شود stays legal; only emptiness is judged here.
            if (required && !HasVisibleText(text))
                throw new ArgumentException(key + " is required.");
            // Invisible-only OPTIONAL text is absent, not a
            // value: callers test Length > 0, so a lone ZWNJ
            // suppressed the [نام اداره] placeholder and titled
            // the letter with nothing a reader can see.
            if (!required && !HasVisibleText(text)) return "";
            if (text.Length > maxChars)
                throw new ArgumentException(
                    key + " must be at most " + maxChars + " characters.");
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if ((char.IsHighSurrogate(c) &&
                     (i + 1 >= text.Length ||
                      !char.IsLowSurrogate(text[i + 1]))) ||
                    (char.IsLowSurrogate(c) &&
                     (i == 0 || !char.IsHighSurrogate(text[i - 1]))))
                    throw new ArgumentException(key +
                        " must not contain unpaired surrogates.");
                // Tab is ordinary Word text (header alignment), as
                // the adapter's own injection guard already allows.
                if ((char.IsControl(c) && c != '\t') || IsBidiSpoof(c))
                    throw new ArgumentException(key +
                        " must not contain control or bidi-override characters.");
            }
            return text;
        }

        public static bool IsBidiSpoof(char c)
        {
            return (c >= '\u202A' && c <= '\u202E') ||
                   (c >= '\u2066' && c <= '\u2069') ||
                   c == '\u200E' || c == '\u200F' || c == '\uFEFF' ||
                   // Arabic letter mark is RLM's sibling; soft
                   // hyphen is invisible in the approved preview.
                   c == '\u061C' || c == '\u00AD';
        }

        /// <summary>Any character a reader can see: format and
        /// joiner characters alone do not count as content.</summary>
        public static bool HasVisibleText(string text)
        {
            // Category, not a short char list: U+2061 function
            // application, U+034F, variation selectors and kin
            // were in neither list and passed as a "subject".
            // Format (ZWNJ/ZWJ/ZWSP/marks), standalone combining
            // marks and whitespace alone are not content; a real
            // letter beside them still counts.
            foreach (char c in text ?? "")
            {
                if (char.IsWhiteSpace(c) || char.IsControl(c))
                    continue;
                var category =
                    System.Globalization.CharUnicodeInfo
                        .GetUnicodeCategory(c);
                if (category ==
                        System.Globalization.UnicodeCategory.Format ||
                    category ==
                        System.Globalization.UnicodeCategory
                            .NonSpacingMark ||
                    category ==
                        System.Globalization.UnicodeCategory
                            .EnclosingMark)
                    continue;
                return true;
            }
            return false;
        }

        /// <summary>Mistyped template keys were silently dropped
        /// ("lang":"en" built a Persian RTL letter, "ownr" lost the
        /// decision owner). Unknown keys refuse, naming the known
        /// vocabulary so the model can self-correct.</summary>
        private static void RequireKnownKeys(JObject a, string at,
            params string[] known)
        {
            if (a == null) return;
            foreach (var prop in a.Properties())
            {
                bool ok = false;
                foreach (string k in known)
                    if (string.Equals(k, prop.Name,
                            StringComparison.OrdinalIgnoreCase))
                    { ok = true; break; }
                if (!ok)
                    throw new ArgumentException(at + ": unknown key \"" +
                        prop.Name + "\" (it would be ignored). " +
                        "Fix: use one of: " + string.Join(", ", known) +
                        ".");
            }
        }

        private static string S(JObject a, string key)
        {
            var token = a == null ? null : a[key];
            if (token == null || token.Type == JTokenType.Null) return "";
            if (token.Type != JTokenType.String)
                throw new ArgumentException(key + " must be a string.");
            return (string)token;
        }

        // Present-string text: absent/null refuses instead of
        // silently clearing (explicit "" stays the clear).
        private static string RequiredText(JObject a)
        {
            var token = a == null ? null : a["text"];
            if (token == null || token.Type != JTokenType.String)
                throw new ArgumentException(
                    "text is required and must be a string " +
                    "(use \"\" to clear the text).");
            return (string)token;
        }

        private static List<string> StringList(JObject a, string key,
            int maxItemChars)
        {
            var result = new List<string>();
            var token = a == null ? null : a[key];
            if (token == null || token.Type == JTokenType.Null) return result;
            var array = token as JArray;
            if (array == null)
            {
                string single = CleanField(S(a, key), key, maxItemChars, false);
                if (single.Length > 0) result.Add(single);
                return result;
            }
            if (array.Count > MaxListItems)
                throw new ArgumentException(key + " must have at most " +
                    MaxListItems + " items.");
            foreach (var item in array)
            {
                if (item.Type != JTokenType.String)
                    throw new ArgumentException(
                        key + " items must be strings.");
                string text = CleanField((string)item, key, maxItemChars, true);
                result.Add(text);
            }
            return result;
        }

        private static bool Persian(JObject a)
        {
            string language = S(a, "language").Trim().ToLowerInvariant();
            // Same vocabulary the database spec accepts
            // (prs/per/farsi/fa_AF/دری, en_GB): the same model
            // answer built a sheet and failed the letter.
            if (language.Length == 0 ||
                OMNIX.Core.Localization.LanguageTag.IsPersian(language) ||
                language == "دری" || language == "فارسی")
                return true;
            if (language == "en" ||
                language.StartsWith("en-", StringComparison.Ordinal) ||
                language.StartsWith("en_", StringComparison.Ordinal) ||
                language == "english")
                return false;
            throw new ArgumentException(
                "language must be fa (Dari/Persian, RTL) or en (English, LTR).");
        }

        private static string Number(int index, bool persian)
        {
            string digits = index.ToString(
                System.Globalization.CultureInfo.InvariantCulture);
            if (!persian) return digits;
            const string fa = "۰۱۲۳۴۵۶۷۸۹";
            return new string(digits.Select(
                c => c >= '0' && c <= '9' ? fa[c - '0'] : c).ToArray());
        }

        private static void Add(WordTemplatePlan plan, string text,
            string role, bool bold)
        {
            plan.Paragraphs.Add(new WordTemplateParagraph
            { Text = text, Role = role, Bold = bold });
        }

        private static string OrPlaceholder(WordTemplatePlan plan,
            string value, string placeholder)
        {
            if (value.Length > 0) return value;
            if (!plan.Placeholders.Contains(placeholder))
                plan.Placeholders.Add(placeholder);
            return placeholder;
        }

        /// <summary>A supplied template date must be a real date:
        /// Jalali yyyy/mm/dd (1404/09/30, Persian digits allowed)
        /// or Gregorian yyyy-mm-dd. Free text ("tomorrow",
        /// 1404/13/40, 2026-02-30) used to land verbatim on an
        /// official letter. Empty stays a listed placeholder.</summary>
        public static string ValidateTemplateDate(string value, string key)
        {
            string text = CleanField(value, key, 100, false);
            if (text.Length == 0) return text;
            string normalized = Agent.Database.JalaliCalendar
                .NormalizeDigits(text).Trim();
            int y, m, d;
            if (Agent.Database.JalaliCalendar.TryParse(
                    normalized, out y, out m, out d) &&
                y >= 1200 && y <= 1600)
                return text;
            DateTime parsed;
            if (DateTime.TryParseExact(normalized, "yyyy-MM-dd",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out parsed) &&
                parsed.Year >= 1900 && parsed.Year <= 2200)
                return text;
            throw new ArgumentException(key +
                " must be a real Jalali date (1404/09/30) or Gregorian date (2026-12-23); got '" +
                text + "'. Omit it to leave a placeholder.");
        }

        /// <summary>Meeting time must be a real clock time
        /// (09:00, ۹:۰۰, 2:30 PM), not free text.</summary>
        public static string ValidateTemplateTime(string value, string key)
        {
            string text = CleanField(value, key, 100, false);
            if (text.Length == 0) return text;
            string normalized = Agent.Database.JalaliCalendar
                .NormalizeDigits(text).Trim();
            string upper = normalized.ToUpperInvariant();
            bool pm = upper.EndsWith("PM") || upper.EndsWith("ب.ظ");
            bool am = upper.EndsWith("AM") || upper.EndsWith("ق.ظ");
            if (pm || am)
                normalized = normalized.Substring(0,
                    normalized.Length - 2).Trim();
            string[] parts = normalized.Split(':');
            int hour, minute, second = 0;
            if ((parts.Length == 2 || parts.Length == 3) &&
                int.TryParse(parts[0], out hour) &&
                int.TryParse(parts[1], out minute) &&
                (parts.Length == 2 || int.TryParse(parts[2], out second)) &&
                minute >= 0 && minute <= 59 &&
                second >= 0 && second <= 59 &&
                ((pm || am) ? hour >= 1 && hour <= 12
                            : hour >= 0 && hour <= 23))
                return text;
            throw new ArgumentException(key +
                " must be a real time (09:00 or 2:30 PM); got '" +
                text + "'.");
        }

        // -------------------------------------------------------- templates
        /// <summary>Afghan official letter (مکتوب رسمی) or its English
        /// counterpart. Structure follows skills/word-document: سربرگ,
        /// نمبر مکتوب, تاریخ جلالی, مرسل‌الیه, موضوع, body, با احترام,
        /// نام/وظیفه, امضا و مهر, ضمایم. Letter number, date and names are
        /// never invented — missing values become listed placeholders.</summary>
        public static WordTemplatePlan PlanLetter(JObject a)
        {
            RequireKnownKeys(a, "document.template_letter",
                "language", "organization", "letterNumber", "date",
                "to", "subject", "body", "from", "attachments");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_letter", Persian = fa };
            string subject = CleanField(S(a, "subject"), "subject",
                MaxFieldChars, true);
            string body = S(a, "body");
            if (!HasVisibleText(body))
                throw new ArgumentException("body is required.");
            if (body.Length > MaxBodyChars)
                throw new ArgumentException(
                    "body must be at most " + MaxBodyChars + " characters.");
            // Interior blank lines are the author's paragraph
            // spacing and stay as empty paragraphs; only the
            // leading/trailing blanks trim. Dropping every blank
            // glued the letter's sections together.
            var bodyLines = body
                .Replace("\r\n", "\n").Replace('\r', '\n')
                .Split('\n')
                .Select(p => CleanField(p, "body", MaxBodyChars, false))
                .ToList();
            int firstLine = bodyLines.FindIndex(HasVisibleText);
            int lastLine = bodyLines.FindLastIndex(HasVisibleText);
            var bodyParagraphs = firstLine < 0
                ? new List<string>()
                : bodyLines.GetRange(firstLine,
                      lastLine - firstLine + 1);
            if (bodyParagraphs.Count == 0)
                throw new ArgumentException("body is required.");

            string organization = OrPlaceholder(plan,
                CleanField(S(a, "organization"), "organization",
                    MaxFieldChars, false),
                fa ? "[نام اداره]" : "[Organization]");
            string letterNumber = OrPlaceholder(plan,
                CleanField(S(a, "letterNumber"), "letterNumber", 100, false),
                fa ? "[نمبر مکتوب]" : "[Letter number]");
            string date = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "date"), "date"),
                fa ? "[تاریخ جلالی]" : "[Date]");
            string to = OrPlaceholder(plan,
                CleanField(S(a, "to"), "to", MaxFieldChars, false),
                fa ? "[مرسل‌الیه]" : "[Recipient]");
            string from = OrPlaceholder(plan,
                CleanField(S(a, "from"), "from", MaxFieldChars, false),
                fa ? "[نام و وظیفهٔ مرسل]" : "[Sender name and title]");
            var attachments = StringList(a, "attachments", MaxFieldChars);

            Add(plan, organization, "title", true);
            Add(plan, (fa ? "نمبر مکتوب: " : "Letter number: ") +
                letterNumber, "body", false);
            Add(plan, (fa ? "تاریخ: " : "Date: ") + date, "body", false);
            Add(plan, (fa ? "به: " : "To: ") + to, "body", false);
            Add(plan, (fa ? "موضوع: " : "Subject: ") + subject, "body", true);
            foreach (string paragraph in bodyParagraphs)
                Add(plan, paragraph, "body", false);
            Add(plan, fa ? "با احترام" : "Respectfully,", "body", false);
            Add(plan, from, "body", false);
            Add(plan, fa ? "[امضا و مهر]" : "[Signature and stamp]",
                "body", false);
            if (!plan.Placeholders.Contains(fa ? "[امضا و مهر]" :
                    "[Signature and stamp]"))
                plan.Placeholders.Add(fa ? "[امضا و مهر]" :
                    "[Signature and stamp]");
            if (attachments.Count > 0)
            {
                Add(plan, fa ? "ضمایم:" : "Attachments:", "heading", true);
                for (int i = 0; i < attachments.Count; i++)
                    Add(plan, Number(i + 1, fa) + ". " + attachments[i],
                        "body", false);
            }
            CheckParagraphBudget(plan);
            return plan;
        }

        /// <summary>Meeting minutes (صورت‌جلسه): تاریخ/ساعت/مکان, حاضرین,
        /// اجندا, فیصله‌ها (each مسئول + مهلت when supplied), ملاحظات,
        /// امضای رئیس و ثبت‌کننده. Attendees/decisions are never invented.</summary>
        public static WordTemplatePlan PlanMinutes(JObject a)
        {
            RequireKnownKeys(a, "document.template_minutes",
                "language", "title", "date", "time", "place",
                "attendees", "agenda", "decisions", "notes",
                "chair", "recorder");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_minutes", Persian = fa };
            string title = CleanField(S(a, "title"), "title",
                MaxFieldChars, false);
            if (title.Length == 0) title = fa ? "صورت‌جلسه" : "Meeting minutes";
            string date = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "date"), "date"),
                fa ? "[تاریخ جلالی]" : "[Date]");
            string time = ValidateTemplateTime(S(a, "time"), "time");
            string place = OrPlaceholder(plan,
                CleanField(S(a, "place"), "place", MaxFieldChars, false),
                fa ? "[مکان جلسه]" : "[Place]");
            var attendees = StringList(a, "attendees", MaxFieldChars);
            var agenda = StringList(a, "agenda", MaxFieldChars);
            var notes = StringList(a, "notes", 2000);
            var decisions = DecisionList(a, fa);
            if (agenda.Count == 0 && decisions.Count == 0)
                throw new ArgumentException(
                    "agenda or decisions must contain at least one item; " +
                    "minutes are never invented.");
            string chair = OrPlaceholder(plan,
                CleanField(S(a, "chair"), "chair", MaxFieldChars, false),
                fa ? "[رئیس جلسه]" : "[Chair]");
            string recorder = OrPlaceholder(plan,
                CleanField(S(a, "recorder"), "recorder", MaxFieldChars, false),
                fa ? "[ثبت‌کننده]" : "[Recorder]");

            Add(plan, title, "title", true);
            string when = (fa ? "تاریخ: " : "Date: ") + date;
            if (time.Length > 0)
                when += (fa ? "، ساعت: " : ", time: ") + time;
            when += (fa ? "، مکان: " : ", place: ") + place;
            Add(plan, when, "body", false);
            Add(plan, fa ? "حاضرین:" : "Attendees:", "heading", true);
            if (attendees.Count == 0)
                Add(plan, OrPlaceholder(plan, "",
                    fa ? "[حاضرین]" : "[Attendees]"), "body", false);
            for (int i = 0; i < attendees.Count; i++)
                Add(plan, Number(i + 1, fa) + ". " + attendees[i],
                    "body", false);
            if (agenda.Count > 0)
            {
                Add(plan, fa ? "اجندا:" : "Agenda:", "heading", true);
                for (int i = 0; i < agenda.Count; i++)
                    Add(plan, Number(i + 1, fa) + ". " + agenda[i],
                        "body", false);
            }
            if (decisions.Count > 0)
            {
                Add(plan, fa ? "فیصله‌ها:" : "Decisions:", "heading", true);
                for (int i = 0; i < decisions.Count; i++)
                    Add(plan, Number(i + 1, fa) + ". " + decisions[i],
                        "body", false);
            }
            if (notes.Count > 0)
            {
                Add(plan, fa ? "ملاحظات:" : "Notes:", "heading", true);
                foreach (string note in notes) Add(plan, note, "body", false);
            }
            Add(plan, (fa ? "رئیس جلسه: " : "Chair: ") + chair +
                (fa ? " — امضا: [امضا]" : " — signature: [Signature]"),
                "body", false);
            Add(plan, (fa ? "ثبت‌کننده: " : "Recorder: ") + recorder +
                (fa ? " — امضا: [امضا]" : " — signature: [Signature]"),
                "body", false);
            // Signature gaps written into the document must be listed,
            // like the letter path lists [امضا و مهر].
            if (!plan.Placeholders.Contains(fa ? "[امضا]" : "[Signature]"))
                plan.Placeholders.Add(fa ? "[امضا]" : "[Signature]");
            CheckParagraphBudget(plan);
            return plan;
        }

        private static List<string> DecisionList(JObject a, bool fa)
        {
            var result = new List<string>();
            var token = a == null ? null : a["decisions"];
            if (token == null || token.Type == JTokenType.Null) return result;
            var array = token as JArray;
            if (array == null)
                throw new ArgumentException(
                    "decisions must be an array of strings or " +
                    "{text,owner,due} objects.");
            if (array.Count > MaxListItems)
                throw new ArgumentException("decisions must have at most " +
                    MaxListItems + " items.");
            foreach (var item in array)
            {
                if (item.Type == JTokenType.String)
                {
                    result.Add(CleanField((string)item, "decisions",
                        2000, true));
                    continue;
                }
                var obj = item as JObject;
                if (obj == null)
                    throw new ArgumentException(
                        "decisions items must be strings or objects.");
                RequireKnownKeys(obj, "decisions",
                    "text", "owner", "due");
                string text = CleanField(S(obj, "text"), "decisions.text",
                    2000, true);
                string owner = CleanField(S(obj, "owner"),
                    "decisions.owner", MaxFieldChars, false);
                string due = ValidateTemplateDate(
                    S(obj, "due"), "decisions.due");
                if (owner.Length > 0)
                    text += (fa ? " مسئول: " : " Owner: ") + owner + ".";
                if (due.Length > 0)
                    text += (fa ? " مهلت: " : " Due: ") + due + ".";
                result.Add(text);
            }
            return result;
        }

        private static void CheckParagraphBudget(WordTemplatePlan plan)
        {
            // Caller-supplied bracket gaps ("[نام اداره]" passed as the
            // organization, "[تاریخ]" inside the body) are placeholders
            // left in the document too: the preview must list every
            // one, not only the gaps OMNIX inserted itself.
            foreach (var paragraph in plan.Paragraphs)
            {
                string text = paragraph.Text ?? "";
                int at = 0;
                while (at < text.Length)
                {
                    int open = text.IndexOf('[', at);
                    if (open < 0) break;
                    int close = text.IndexOf(']', open + 1);
                    if (close < 0) break;
                    string gap = text.Substring(open, close - open + 1);
                    if (gap.Length <= 80 &&
                        !plan.Placeholders.Contains(gap))
                        plan.Placeholders.Add(gap);
                    at = close + 1;
                }
            }
            if (plan.Paragraphs.Count > MaxTemplateParagraphs)
                throw new ArgumentException("Template exceeds " +
                    MaxTemplateParagraphs + " paragraphs.");
            if (plan.JoinedText.Length > MaxBodyChars + 10000)
                throw new ArgumentException("Template text is too large.");
        }

        public static WordTemplatePlan PlanTemplate(string id, JObject a)
        {
            switch ((id ?? "").Trim().ToLowerInvariant())
            {
                case "document.template_letter": return PlanLetter(a);
                case "document.template_minutes": return PlanMinutes(a);
                default:
                    throw new ArgumentException("Not a template capability: " + id);
            }
        }

        // -------------------------------------------------------- direction
        public static WordDirectionPlan PlanDirection(JObject a)
        {
            string direction = S(a, "direction").Trim().ToLowerInvariant();
            bool? rtl = null;
            if (direction.Length > 0)
            {
                if (direction == "rtl" || direction == "right-to-left")
                    rtl = true;
                else if (direction == "ltr" || direction == "left-to-right")
                    rtl = false;
                else
                    throw new ArgumentException(
                        "direction must be rtl or ltr.");
            }
            string language = S(a, "language").Trim().ToLowerInvariant();
            bool persian;
            if (language.Length > 0)
            {
                persian = Persian(a);
                if (rtl.HasValue && rtl.Value != persian)
                    throw new ArgumentException(
                        "language and direction disagree: fa is RTL, en is LTR.");
            }
            else if (rtl.HasValue) persian = rtl.Value;
            else
                throw new ArgumentException(
                    "language (fa|en) or direction (rtl|ltr) is required.");
            string alignment = S(a, "alignment").Trim().ToLowerInvariant();
            if (alignment.Length == 0) alignment = "start";
            if (alignment != "start" && alignment != "justify" &&
                alignment != "center" && alignment != "keep")
                throw new ArgumentException(
                    "alignment must be start, justify, center or keep.");
            string font = CleanField(S(a, "fontName"), "fontName", 100, false);
            // Tab is legal document text, never a font name: Word
            // silently kept the old font for "Calibri\tX".
            if (font.IndexOf('\t') >= 0)
                throw new ArgumentException(
                    "fontName must be a plain font name (no tab).");
            return new WordDirectionPlan
            {
                Persian = persian,
                Alignment = alignment,
                FontName = font.Length == 0 ? null : font,
                LanguageId = persian ? 1065 : 1033
            };
        }

        // --------------------------------------------------- review guards
        public static int GuardIndex(JObject a, string key)
        {
            var token = a == null ? null : a[key];
            int index;
            if (token == null ||
                (token.Type != JTokenType.Integer &&
                 token.Type != JTokenType.String) ||
                !int.TryParse(
                    Agent.Database.JalaliCalendar.NormalizeDigits(
                        token.ToString().Trim()),
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out index) || index < 1 || index > 10000)
                throw new ArgumentException(
                    key + " must be a one-based index between 1 and 10000 " +
                    "(from read_document_map).");
            return index;
        }

        /// <summary>Single-revision accept/reject must name the revision it
        /// consumes: the index from read_document_map plus, when supplied,
        /// the expected author/type/text. A mismatch refuses instead of
        /// consuming whatever revision shifted into that index.</summary>
        public static void CheckRevisionGuard(JObject a,
            WordRevisionInfo actual)
        {
            if (actual == null)
                throw new InvalidOperationException(
                    "That revision no longer exists; re-read the document map.");
            string author = CleanField(S(a, "expectedAuthor"),
                "expectedAuthor", MaxFieldChars, false);
            if (author.Length > 0 && !string.Equals(
                    (actual.Author ?? "").Trim(), author,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "Revision author changed since inspection (now '" +
                    (actual.Author ?? "") + "'); nothing was consumed.");
            string type = S(a, "expectedType").Trim().ToLowerInvariant();
            if (type.Length > 0 && !string.Equals(
                    actual.Type ?? "", type, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "Revision type changed since inspection (now '" +
                    (actual.Type ?? "") + "'); nothing was consumed.");
            string text = CleanField(S(a, "expectedText"), "expectedText",
                400, false);
            if (author.Length == 0 && type.Length == 0 &&
                text.Length == 0)
                throw new ArgumentException(
                    "expectedAuthor, expectedType or expectedText is " +
                    "required: an unguarded index consumes whatever " +
                    "revision shifted into it. Re-read the review list.");
            if (text.Length > 0 &&
                (actual.Text ?? "").IndexOf(text,
                    StringComparison.Ordinal) < 0)
                throw new InvalidOperationException(
                    "Revision text changed since inspection; " +
                    "nothing was consumed.");
        }

        /// <summary>Exact comment identity pin: preview stamps the
        /// author + full-text hash + comment count into the approved
        /// arguments (like the revision _expectedCount pin), so a
        /// different comment shifting into the index between preview
        /// and apply cannot pass an author-only/substring guard.</summary>
        /// <summary>Pin text for one comment: body plus anchor
        /// scope (start/end/story), initials and date. Author+
        /// body alone let a different comment with the same
        /// author and body on another anchor pass the pin when
        /// the count also matched (delete+add between preview
        /// and apply) (db0207d27). Body stays first so the
        /// expectedText substring guard still sees it.</summary>
        public static string CommentPinText(string body,
            int scopeStart, int scopeEnd, int storyType,
            string initials, string dateText)
        {
            return (body ?? "") + "\u0002" + scopeStart + ":" +
                scopeEnd + ":" + storyType + "\u0002" +
                (initials ?? "") + "\u0002" + (dateText ?? "");
        }

        public static string CommentPinHash(string author, string text)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(System.Text.Encoding.UTF8
                    .GetBytes((author ?? "").Trim() + "\u0001" +
                              (text ?? "")));
                return BitConverter.ToString(hash)
                    .Replace("-", "").ToLowerInvariant();
            }
        }

        public static void CheckCommentGuard(JObject a, string actualAuthor,
            string actualText)
        {
            string pinHash = S(a, "_expectedCommentHash");
            if (!string.IsNullOrEmpty(pinHash) &&
                !string.Equals(pinHash,
                    CommentPinHash(actualAuthor, actualText),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "Comment changed since preview; not deleting. " +
                    "Re-read the document map and try again.");
            string author = CleanField(S(a, "expectedAuthor"),
                "expectedAuthor", MaxFieldChars, false);
            if (author.Length > 0 && !string.Equals(
                    (actualAuthor ?? "").Trim(), author,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "Comment author changed since inspection; not deleting.");
            string text = CleanField(S(a, "expectedText"), "expectedText",
                400, false);
            if (author.Length == 0 && text.Length == 0)
                throw new ArgumentException(
                    "expectedAuthor or expectedText is required: an " +
                    "unguarded index deletes whatever comment shifted " +
                    "into it. Re-read the document map.");
            if (text.Length > 0 &&
                (actualText ?? "").IndexOf(text,
                    StringComparison.Ordinal) < 0)
                throw new InvalidOperationException(
                    "Comment text changed since inspection; not deleting.");
        }

        /// <summary>Canonical display text for a drop-down/combo
        /// content-control entry. Entries carry Text (shown) and
        /// Value (stored code, often different: Text "کابل",
        /// Value "KBL"). Validation accepted a Value match, then
        /// apply wrote the Value into Range.Text and read back the
        /// display Text, so a correct write false-failed and rolled
        /// back. Resolve Value -> Text here; an exact Text match
        /// always wins (a Value equal to another entry's Text is
        /// ambiguous and the visible text is what the user meant).
        /// Returns null when nothing matches.</summary>
        public static string ResolveDropdownEntryText(
            IList<KeyValuePair<string, string>> entries, string text)
        {
            if (entries == null || string.IsNullOrEmpty(text))
                return null;
            foreach (var entry in entries)
                if (string.Equals(entry.Key, text,
                        StringComparison.OrdinalIgnoreCase))
                    return entry.Key;
            foreach (var entry in entries)
                if (string.Equals(entry.Value, text,
                        StringComparison.OrdinalIgnoreCase))
                    return entry.Key;
            return null;
        }

        /// <summary>Word bookmark names: start with a letter, then letters,
        /// digits or underscores, at most 40 characters.</summary>
        public static string ValidateBookmarkName(string raw)
        {
            string name = (raw ?? "").Trim();
            if (name.Length == 0 || name.Length > 40 ||
                !char.IsLetter(name[0]) ||
                name.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
                throw new ArgumentException(
                    "bookmark must start with a letter and contain only " +
                    "letters, digits or underscores (max 40).");
            return name;
        }

        // --------------------------------------------------------- preview
        /// <summary>Concrete, argument-validated preview text for every
        /// lane capability. Throws before confirmation on bad input; the
        /// COM layer appends live document state (counts, current text).</summary>
        public static string PreviewText(string id, JObject a)
        {
            a = a ?? new JObject();
            // Render from the normalized id too: dispatch normalized but
            // the letter/header/footnote wording read the raw id, so a
            // padded or upper-case id previewed the wrong operation.
            id = (id ?? "").Trim().ToLowerInvariant();
            switch (id)
            {
                case "document.template_letter":
                case "document.template_minutes":
                {
                    var plan = PlanTemplate(id, a);
                    string preview = "Append a " +
                        (plan.Persian ? "Dari/Persian RTL" : "English LTR") +
                        (id.EndsWith("letter", StringComparison.Ordinal)
                            ? " Afghan official letter (مکتوب رسمی)"
                            : " meeting minutes (صورت‌جلسه)") +
                        " (" + plan.Paragraphs.Count +
                        " paragraphs) at the end of the document:\n" +
                        WordReview.OneLine(plan.JoinedText, 1200);
                    if (plan.Placeholders.Count > 0)
                        preview += "\nPlaceholders left for you (never " +
                            "invented): " +
                            string.Join(", ", plan.Placeholders.ToArray());
                    // The journal snapshot truncates above 20000 chars;
                    // never promise a Reject that will refuse.
                    return preview + (plan.JoinedText.Length + 2 > 20000
                        ? "\nJournal Reject is not available for a " +
                          "template this large; Word Undo steps back."
                        : "\nJournal Reject can remove the " +
                          "appended template while it is unchanged.");
                }
                case "selection.direction":
                {
                    var plan = PlanDirection(a);
                    return "Set the selected paragraphs to " +
                        (plan.Persian
                            ? "Persian/Dari right-to-left (reading order RTL, " +
                              "proofing fa-IR)"
                            : "English left-to-right (reading order LTR, " +
                              "proofing en-US)") +
                        ", alignment=" + plan.Alignment +
                        (plan.FontName == null ? ""
                            : ", font=" + plan.FontName) +
                        ". Text itself is not changed. Journal Reject is " +
                        "not available for formatting; Word Undo steps back.";
                }
                case "comment.delete_one":
                    return "Delete comment #" + GuardIndex(a, "index") +
                        " only. This cannot be journal-reverted.";
                case "table.delete":
                    return "Delete the whole table containing the selection, " +
                        "including its text. This cannot be journal-reverted.";
                case "style.modify":
                {
                    string name = CleanField(S(a, "name"), "name", 255, true);
                    ValidateStyleChanges(a);
                    // The approver must see the requested values,
                    // not only the style name and its current
                    // font: a fontSize 96 / spaceAfter 500 request
                    // previewed identically to a 1pt tweak.
                    var changes = new List<string>();
                    string newFont = CleanField(S(a, "fontName"),
                        "fontName", 100, false);
                    if (newFont.Length > 0)
                        changes.Add("font=" + newFont);
                    if (a["fontSize"] != null &&
                        a["fontSize"].Type != JTokenType.Null)
                        changes.Add("size=" + a["fontSize"].ToString().Trim());
                    if (a["bold"] != null &&
                        a["bold"].Type != JTokenType.Null)
                        changes.Add("bold=" + a["bold"].ToString().Trim());
                    string newColor = S(a, "color").Trim();
                    if (newColor.Length > 0)
                        changes.Add("color=" + newColor);
                    if (a["spaceAfter"] != null &&
                        a["spaceAfter"].Type != JTokenType.Null)
                        changes.Add("spaceAfter=" +
                            a["spaceAfter"].ToString().Trim());
                    return "Modify the existing custom paragraph style '" +
                        name + "' to " + string.Join(", ", changes.ToArray()) +
                        " (every paragraph using it changes). " +
                        "Requested: " + StyleChangeSummary(a) + ". " +
                        "Built-in styles are refused. Journal Reject is " +
                        "not available; Word Undo steps back.";
                }
                case "header.even_page":
                case "footer.even_page":
                {
                    // Absent/null must refuse like apply does; only
                    // explicit "" is the intentional clear.
                    string text = CleanField(RequiredText(a), "text",
                        2000, false);
                    return "Set the even-page " +
                        (id.StartsWith("header", StringComparison.Ordinal)
                            ? "header" : "footer") +
                        " of the current section to \"" +
                        WordReview.OneLine(text, 300) +
                        "\" (also enables different odd/even headers; that " +
                        "setting is not journal-reverted, the text is).";
                }
                case "hyperlink.bookmark":
                {
                    string bookmark = ValidateBookmarkName(S(a, "bookmark"));
                    return "Link the current selection to bookmark '" +
                        bookmark + "' inside this document (no external URL). " +
                        "Journal Reject is not available for this; Word Undo steps back.";
                }
                case "footnote.delete":
                case "endnote.delete":
                    return "Delete the first " +
                        (id.StartsWith("footnote", StringComparison.Ordinal)
                            ? "footnote" : "endnote") +
                        " in the current selection, including its text. " +
                        "This cannot be journal-reverted.";
                case "content_control.set_text":
                {
                    string key = CleanField(S(a, "titleOrTag"),
                        "titleOrTag", 255, true);
                    string text = CleanField(RequiredText(a), "text",
                        4000, false);
                    return "Set content control '" + key + "' text to \"" +
                        WordReview.OneLine(text, 300) +
                        "\". Journal Reject is not available for this; " +
                        "Word Undo steps back.";
                }
                default:
                    throw new ArgumentException(
                        "Unsupported Word lane capability: " + id);
            }
        }

        /// <summary>Requested style.modify values as the approver
        /// reads them, normalised exactly as apply reads them
        /// (Persian-digit numbers, cleaned font name, upper-case
        /// colour); unrequested fields are not listed.</summary>
        public static string StyleChangeSummary(JObject a)
        {
            var parts = new List<string>();
            string font = CleanField(S(a, "fontName"), "fontName",
                100, false);
            if (font.Length > 0) parts.Add("font=" + font);
            foreach (string key in new[] { "fontSize", "spaceAfter" })
            {
                if (!HasArg(a, key)) continue;
                double value;
                string raw = OMNIX.Core.Context.HostGuards
                    .NormalizeNumericText(a[key].ToString().Trim());
                if (double.TryParse(raw,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo
                            .InvariantCulture, out value))
                    parts.Add(key + "=" + value.ToString("0.##",
                        System.Globalization.CultureInfo
                            .InvariantCulture) + "pt");
            }
            if (HasArg(a, "bold"))
            {
                string raw = OMNIX.Core.Context.HostGuards
                    .NormalizeNumericText(a["bold"].ToString().Trim())
                    .ToLowerInvariant();
                parts.Add("bold=" +
                    (raw == "true" || raw == "1" ? "true" : "false"));
            }
            string color = S(a, "color").Trim();
            if (color.Length > 0)
                parts.Add("color=" + color.ToUpperInvariant());
            return string.Join(", ", parts.ToArray());
        }

        public static void ValidateStyleChanges(JObject a)
        {
            // Mistyped keys ("fontSzie") were silently dropped:
            // preview showed no change list, so the lost change
            // was invisible to the approver.
            RequireKnownKeys(a, "style.modify", "name", "fontName",
                "fontSize", "bold", "color", "spaceAfter");
            bool any = false;
            string font = CleanField(S(a, "fontName"), "fontName", 100, false);
            if (font.IndexOf('\t') >= 0)
                throw new ArgumentException(
                    "fontName must be a plain font name (no tab).");
            if (font.Length > 0) any = true;
            foreach (string key in new[] { "fontSize", "spaceAfter" })
            {
                var token = a == null ? null : a[key];
                if (token == null || token.Type == JTokenType.Null)
                    continue;
                double value;
                if (!double.TryParse(
                        Agent.Database.JalaliCalendar.NormalizeDigits(
                            token.ToString().Trim()),
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out value) || double.IsNaN(value) ||
                    double.IsInfinity(value))
                    throw new ArgumentException(key + " must be a number.");
                double max = key == "fontSize" ? 96 : 500;
                double min = key == "fontSize" ? 6 : 0;
                if (value < min || value > max)
                    throw new ArgumentException(key + " must be between " +
                        min + " and " + max + ".");
                if (key == "fontSize" &&
                    Math.Abs(value * 2 - Math.Round(value * 2)) > 0.001)
                    throw new ArgumentException(
                        "fontSize must be a multiple of 0.5pt (Word " +
                        "quantises font sizes); got " + value + ".");
                any = true;
            }
            if (a != null && a["bold"] != null &&
                a["bold"].Type != JTokenType.Null)
            {
                bool ignored;
                // Apply (CapabilityArgs.B) also accepts 1/0; preview
                // must not reject what apply would honour.
                string boldRaw = Agent.Database.JalaliCalendar
                    .NormalizeDigits(a["bold"].ToString().Trim());
                if (!bool.TryParse(boldRaw, out ignored) &&
                    boldRaw != "1" && boldRaw != "0")
                    throw new ArgumentException("bold must be true or false.");
                any = true;
            }
            string color = S(a, "color").Trim();
            if (color.Length > 0)
            {
                if (color.Length != 7 || color[0] != '#' ||
                    color.Substring(1).Any(c => !Uri.IsHexDigit(c)))
                    throw new ArgumentException("color must be #RRGGBB.");
                any = true;
            }
            if (!any)
                throw new ArgumentException(
                    "style.modify needs at least one of fontName, fontSize, " +
                    "bold, color, spaceAfter.");
        }
    }
}
