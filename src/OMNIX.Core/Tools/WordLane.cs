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
            "document.template_cv",
            "document.template_inquiry",
            "document.template_proposal",
            "document.template_certificate",
            "document.template_contract",
            "document.template_petition",
            "document.template_introduction",
            "document.template_leave",
            "document.template_invitation",
            "document.template_notice",
            "document.template_resignation",
            "document.template_job_application",
            "document.template_commitment",
            "document.template_receipt",
            "document.template_guarantee",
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
                case "document.template_cv":
                case "document.template_inquiry":
                case "document.template_proposal":
                case "document.template_certificate":
                case "document.template_contract":
                case "document.template_petition":
                case "document.template_introduction":
                case "document.template_leave":
                case "document.template_invitation":
                case "document.template_notice":
                case "document.template_resignation":
                case "document.template_job_application":
                case "document.template_commitment":
                case "document.template_receipt":
                case "document.template_guarantee":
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
            var seen = new System.Collections.Generic.HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var prop in a.Properties())
            {
                // Case-duplicates (name+Name) silently dropped one
                // value; refuse instead of guessing which wins.
                if (!seen.Add(prop.Name))
                    throw new ArgumentException(at +
                        ": duplicate key \"" + prop.Name +
                        "\" (case variant). Fix: send it once.");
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

        private static JToken TokenCI(JObject a, string key)
        {
            if (a == null) return null;
            foreach (var prop in a.Properties())
                if (string.Equals(prop.Name, key,
                        StringComparison.OrdinalIgnoreCase))
                    return prop.Value;
            return null;
        }

        private static string S(JObject a, string key)
        {
            // RequireKnownKeys is case-insensitive; lookup must
            // be too or {"Name":"علی"} passed validation then
            // silently became a placeholder.
            var token = TokenCI(a, key);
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
            var token = TokenCI(a, key);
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
            var token = TokenCI(a, "decisions");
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


        /// <summary>خلص سوانح / CV: name + profession + contact header,
        /// then only the sections the user actually supplied (summary,
        /// experience, education, skills, languages). Experience and
        /// education are never invented: a CV with no supplied section
        /// refuses, and missing name/contact stay listed placeholders.
        /// Entries are strings or {role,organization,dates,details}
        /// (education: {degree,school,dates,details}).</summary>
        public static WordTemplatePlan PlanCv(JObject a)
        {
            RequireKnownKeys(a, "document.template_cv",
                "language", "name", "profession", "phone", "email",
                "city", "summary", "experience", "education",
                "skills", "languages");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_cv", Persian = fa };
            string summary = CleanField(S(a, "summary"), "summary",
                2000, false);
            var experience = CvEntries(a, "experience", fa,
                "role", "organization");
            var education = CvEntries(a, "education", fa,
                "degree", "school");
            var skills = StringList(a, "skills", MaxFieldChars);
            var languages = StringList(a, "languages", MaxFieldChars);
            if (summary.Length == 0 && experience.Count == 0 &&
                education.Count == 0 && skills.Count == 0 &&
                languages.Count == 0)
                throw new ArgumentException(
                    "summary, experience, education, skills or " +
                    "languages must contain the user's real details; " +
                    "a CV is never invented. Ask the user first.");
            string name = OrPlaceholder(plan,
                CleanField(S(a, "name"), "name", MaxFieldChars, false),
                fa ? "[نام و تخلص]" : "[Full name]");
            string profession = CleanField(S(a, "profession"),
                "profession", MaxFieldChars, false);
            string phone = CleanField(S(a, "phone"), "phone", 40, false);
            if (phone.Length > 0 && phone.Count(char.IsDigit) < 7)
                throw new ArgumentException(
                    "phone must be a real phone number; got '" +
                    phone + "'. Omit it to leave a placeholder.");
            string email = CleanField(S(a, "email"), "email", 200, false);
            if (email.Length > 0 &&
                (email.IndexOf('@') < 1 ||
                 email.IndexOf('.', email.IndexOf('@')) < 0 ||
                 email.Any(char.IsWhiteSpace)))
                throw new ArgumentException(
                    "email must be a real email address; got '" +
                    email + "'. Omit it to leave a placeholder.");
            string city = CleanField(S(a, "city"), "city",
                MaxFieldChars, false);
            var contact = new List<string>();
            contact.Add((fa ? "تلفون: " : "Phone: ") + OrPlaceholder(
                plan, phone, fa ? "[نمبر تلفون]" : "[Phone]"));
            contact.Add((fa ? "ایمیل: " : "Email: ") + OrPlaceholder(
                plan, email, fa ? "[ایمیل]" : "[Email]"));
            if (city.Length > 0)
                contact.Add((fa ? "شهر: " : "City: ") + city);

            Add(plan, fa ? "خلص سوانح" : "Curriculum Vitae",
                "title", true);
            Add(plan, name, "heading", true);
            if (profession.Length > 0)
                Add(plan, profession, "body", true);
            Add(plan, string.Join(fa ? " | " : " | ",
                contact.ToArray()), "body", false);
            CvSection(plan, fa, "خلاصه", "Summary",
                summary.Length == 0
                    ? new List<string>()
                    : new List<string> { summary }, false);
            CvSection(plan, fa, "تجربه کاری", "Work experience",
                experience, true);
            CvSection(plan, fa, "تحصیلات", "Education",
                education, true);
            CvSection(plan, fa, "مهارت‌ها", "Skills", skills, true);
            CvSection(plan, fa, "زبان‌ها", "Languages", languages, true);
            CheckParagraphBudget(plan);
            return plan;
        }

        private static void CvSection(WordTemplatePlan plan, bool fa,
            string headingFa, string headingEn, List<string> items,
            bool numbered)
        {
            if (items.Count == 0) return;
            Add(plan, (fa ? headingFa : headingEn) + ":",
                "heading", true);
            for (int i = 0; i < items.Count; i++)
                Add(plan, numbered
                    ? Number(i + 1, fa) + ". " + items[i]
                    : items[i], "body", false);
        }

        private static List<string> CvEntries(JObject a, string key,
            bool fa, string roleKey, string orgKey)
        {
            var result = new List<string>();
            var token = TokenCI(a, key);
            if (token == null || token.Type == JTokenType.Null)
                return result;
            var array = token as JArray;
            if (array == null)
            {
                string single = CleanField(S(a, key), key, 2000, false);
                if (single.Length > 0) result.Add(single);
                return result;
            }
            if (array.Count > MaxListItems)
                throw new ArgumentException(key + " must have at most " +
                    MaxListItems + " items.");
            foreach (var item in array)
            {
                if (item.Type == JTokenType.String)
                {
                    result.Add(CleanField((string)item, key, 2000, true));
                    continue;
                }
                var obj = item as JObject;
                if (obj == null)
                    throw new ArgumentException(key +
                        " items must be strings or objects.");
                RequireKnownKeys(obj, key,
                    roleKey, orgKey, "dates", "details");
                string role = CleanField(S(obj, roleKey),
                    key + "." + roleKey, MaxFieldChars, true);
                string org = CleanField(S(obj, orgKey),
                    key + "." + orgKey, MaxFieldChars, false);
                string dates = CleanField(S(obj, "dates"),
                    key + ".dates", 100, false);
                string details = CleanField(S(obj, "details"),
                    key + ".details", 2000, false);
                string text = role;
                if (org.Length > 0)
                    text += (fa ? " — " : " - ") + org;
                if (dates.Length > 0)
                    text += " (" + dates + ")";
                if (details.Length > 0)
                    text += (fa ? ": " : ": ") + details;
                result.Add(text);
            }
            return result;
        }

        // --------------------------------------- inquiry / proposal
        /// <summary>Shared official-document head for استعلام / پیشنهاد:
        /// سربرگ, kind heading, نمبر, تاریخ, مرسل‌الیه, موضوع. Number,
        /// date and names are never invented — missing values become
        /// listed placeholders, exactly as the letter path.</summary>
        private static void OfficialHead(WordTemplatePlan plan, JObject a,
            bool fa, string kindFa, string kindEn, string toPlaceholderFa,
            string toPlaceholderEn, string toLabelFa, string toLabelEn)
        {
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
                fa ? toPlaceholderFa : toPlaceholderEn);
            string subject = CleanField(S(a, "subject"), "subject",
                MaxFieldChars, true);
            Add(plan, organization, "title", true);
            Add(plan, fa ? kindFa : kindEn, "heading", true);
            Add(plan, (fa ? "نمبر مکتوب: " : "Letter number: ") +
                letterNumber, "body", false);
            Add(plan, (fa ? "تاریخ: " : "Date: ") + date, "body", false);
            Add(plan, (fa ? toLabelFa : toLabelEn) + to, "body", false);
            Add(plan, (fa ? "موضوع: " : "Subject: ") + subject,
                "body", true);
        }

        private static void OfficialFoot(WordTemplatePlan plan, JObject a,
            bool fa, string fromPlaceholderFa, string fromPlaceholderEn)
        {
            string from = OrPlaceholder(plan,
                CleanField(S(a, "from"), "from", MaxFieldChars, false),
                fa ? fromPlaceholderFa : fromPlaceholderEn);
            Add(plan, fa ? "با احترام" : "Respectfully,", "body", false);
            Add(plan, from, "body", false);
            Add(plan, fa ? "[امضا و مهر]" : "[Signature and stamp]",
                "body", false);
            if (!plan.Placeholders.Contains(fa ? "[امضا و مهر]" :
                    "[Signature and stamp]"))
                plan.Placeholders.Add(fa ? "[امضا و مهر]" :
                    "[Signature and stamp]");
            var attachments = StringList(a, "attachments", MaxFieldChars);
            if (attachments.Count > 0)
            {
                Add(plan, fa ? "ضمایم:" : "Attachments:", "heading", true);
                for (int i = 0; i < attachments.Count; i++)
                    Add(plan, Number(i + 1, fa) + ". " + attachments[i],
                        "body", false);
            }
        }

        /// <summary>Multi-paragraph free text (body/background): interior
        /// blank lines stay, leading/trailing blanks trim — same rule
        /// as the letter body.</summary>
        private static List<string> TextParagraphs(JObject a, string key)
        {
            string text = S(a, key);
            if (text.Length > MaxBodyChars)
                throw new ArgumentException(
                    key + " must be at most " + MaxBodyChars +
                    " characters.");
            var lines = text
                .Replace("\r\n", "\n").Replace('\r', '\n')
                .Split('\n')
                .Select(p => CleanField(p, key, MaxBodyChars, false))
                .ToList();
            int first = lines.FindIndex(HasVisibleText);
            if (first < 0) return new List<string>();
            int last = lines.FindLastIndex(HasVisibleText);
            return lines.GetRange(first, last - first + 1);
        }

        /// <summary>Comparable key for a validated template date, or
        /// null: Jalali and Gregorian keys never compare against each
        /// other (the calendar prefix differs).</summary>
        private static string TemplateDateKey(string value)
        {
            string normalized = Agent.Database.JalaliCalendar
                .NormalizeDigits((value ?? "").Trim());
            int y, m, d;
            if (Agent.Database.JalaliCalendar.TryParse(
                    normalized, out y, out m, out d) &&
                y >= 1200 && y <= 1600)
                return "J" + y.ToString("D4") + m.ToString("D2") +
                    d.ToString("D2");
            DateTime parsed;
            if (DateTime.TryParseExact(normalized, "yyyy-MM-dd",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out parsed))
                return "G" + parsed.ToString("yyyyMMdd",
                    System.Globalization.CultureInfo.InvariantCulture);
            return null;
        }

        /// <summary>استعلام (official inquiry, incl. استعلام قیمت /
        /// price inquiry): سربرگ, نمبر/تاریخ, مرسل‌الیه, موضوع, متن,
        /// پرسش‌ها, اجناس/خدمات مورد استعلام (each مقدار + مشخصات when
        /// supplied), مهلت جواب, امضا و مهر, ضمایم. Questions, items
        /// and the reply deadline are never invented: an inquiry with
        /// no body, question or item refuses, and a missing deadline
        /// stays a listed placeholder.</summary>
        public static WordTemplatePlan PlanInquiry(JObject a)
        {
            RequireKnownKeys(a, "document.template_inquiry",
                "language", "organization", "letterNumber", "date",
                "to", "subject", "body", "questions", "items",
                "replyBy", "from", "attachments");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_inquiry", Persian = fa };
            var body = TextParagraphs(a, "body");
            var questions = StringList(a, "questions", 2000);
            var items = InquiryItems(a, fa);
            if (body.Count == 0 && questions.Count == 0 &&
                items.Count == 0)
                throw new ArgumentException(
                    "body, questions or items must contain what is " +
                    "being asked; an inquiry is never invented. " +
                    "Ask the user first.");
            string replyBy = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "replyBy"), "replyBy"),
                fa ? "[مهلت جواب]" : "[Reply-by date]");
            string dateKey = TemplateDateKey(S(a, "date"));
            string replyKey = TemplateDateKey(S(a, "replyBy"));
            if (dateKey != null && replyKey != null &&
                dateKey[0] == replyKey[0] &&
                string.CompareOrdinal(replyKey, dateKey) < 0)
                throw new ArgumentException(
                    "replyBy must not be before date; got replyBy '" +
                    S(a, "replyBy").Trim() + "' and date '" +
                    S(a, "date").Trim() + "'.");
            OfficialHead(plan, a, fa, "استعلام", "Inquiry",
                "[مرسل‌الیه]", "[Recipient]", "به: ", "To: ");
            foreach (string paragraph in body)
                Add(plan, paragraph, "body", false);
            if (questions.Count > 0)
            {
                Add(plan, fa ? "پرسش‌ها:" : "Questions:",
                    "heading", true);
                for (int i = 0; i < questions.Count; i++)
                    Add(plan, Number(i + 1, fa) + ". " + questions[i],
                        "body", false);
            }
            if (items.Count > 0)
            {
                Add(plan, fa ? "اجناس/خدمات مورد استعلام:"
                        : "Goods/services inquired:",
                    "heading", true);
                for (int i = 0; i < items.Count; i++)
                    Add(plan, Number(i + 1, fa) + ". " + items[i],
                        "body", false);
            }
            Add(plan, (fa ? "مهلت جواب: " : "Reply by: ") + replyBy,
                "body", false);
            Add(plan, fa
                ? "خواهشمندیم جواب استعلام را تا مهلت معین ارسال فرمایید."
                : "Please send the reply to this inquiry by the " +
                  "stated deadline.", "body", false);
            OfficialFoot(plan, a, fa,
                "[نام و وظیفهٔ مرسل]", "[Sender name and title]");
            CheckParagraphBudget(plan);
            return plan;
        }

        private static List<string> InquiryItems(JObject a, bool fa)
        {
            var result = new List<string>();
            var token = TokenCI(a, "items");
            if (token == null || token.Type == JTokenType.Null)
                return result;
            var array = token as JArray;
            if (array == null)
            {
                string single = CleanField(S(a, "items"), "items",
                    2000, false);
                if (single.Length > 0) result.Add(single);
                return result;
            }
            if (array.Count > MaxListItems)
                throw new ArgumentException("items must have at most " +
                    MaxListItems + " items.");
            foreach (var item in array)
            {
                if (item.Type == JTokenType.String)
                {
                    result.Add(CleanField((string)item, "items",
                        2000, true));
                    continue;
                }
                var obj = item as JObject;
                if (obj == null)
                    throw new ArgumentException(
                        "items items must be strings or objects.");
                RequireKnownKeys(obj, "items",
                    "name", "quantity", "specification");
                string name = CleanField(S(obj, "name"), "items.name",
                    MaxFieldChars, true);
                string quantity = CleanField(S(obj, "quantity"),
                    "items.quantity", 100, false);
                string specification = CleanField(
                    S(obj, "specification"), "items.specification",
                    2000, false);
                string text = name;
                if (quantity.Length > 0)
                    text += (fa ? " — مقدار: " : " - quantity: ") +
                        quantity;
                if (specification.Length > 0)
                    text += (fa ? "، مشخصات: " : ", specification: ") +
                        specification;
                result.Add(text);
            }
            return result;
        }

        /// <summary>پیشنهاد (official proposal seeking منظوری):
        /// سربرگ, نمبر/تاریخ, به مقام, موضوع, شرح موضوع, پیشنهاد
        /// (text or numbered points), دلیل و فایده, مبلغ مورد نیاز
        /// (only when the user supplied it), درخواست منظوری, امضا و
        /// مهر, منظوری مقام block, ضمایم. The proposal itself is
        /// never invented: no proposal text refuses, and missing
        /// مقام/پیشنهاددهنده/منظوری stay listed placeholders.</summary>
        public static WordTemplatePlan PlanProposal(JObject a)
        {
            RequireKnownKeys(a, "document.template_proposal",
                "language", "organization", "letterNumber", "date",
                "to", "subject", "background", "proposal",
                "justification", "cost", "from", "attachments");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_proposal", Persian = fa };
            var proposal = ProposalPoints(a);
            if (proposal.Count == 0)
                throw new ArgumentException(
                    "proposal must contain what is being proposed; " +
                    "a پیشنهاد is never invented. Ask the user first.");
            var background = TextParagraphs(a, "background");
            string justification = CleanField(S(a, "justification"),
                "justification", 2000, false);
            string cost = CleanField(S(a, "cost"), "cost", 200, false);
            OfficialHead(plan, a, fa, "پیشنهاد", "Proposal",
                "[مقام منظوری‌دهنده]", "[Approving authority]",
                "به مقام: ", "To: ");
            if (background.Count > 0)
            {
                Add(plan, fa ? "شرح موضوع:" : "Background:",
                    "heading", true);
                foreach (string paragraph in background)
                    Add(plan, paragraph, "body", false);
            }
            Add(plan, fa ? "پیشنهاد:" : "Proposal:", "heading", true);
            if (proposal.Count == 1)
                Add(plan, proposal[0], "body", false);
            else
                for (int i = 0; i < proposal.Count; i++)
                    Add(plan, Number(i + 1, fa) + ". " + proposal[i],
                        "body", false);
            if (justification.Length > 0)
            {
                Add(plan, fa ? "دلیل و فایده:" : "Justification:",
                    "heading", true);
                Add(plan, justification, "body", false);
            }
            if (cost.Length > 0)
                Add(plan, (fa ? "مبلغ مورد نیاز: "
                        : "Amount required: ") + cost, "body", false);
            Add(plan, fa
                ? "خواهشمندیم در صورت موافقه، منظوری آن را صادر فرمایید."
                : "Approval of the above is respectfully requested.",
                "body", false);
            OfficialFoot(plan, a, fa,
                "[نام و وظیفهٔ پیشنهاددهنده]",
                "[Proposer name and title]");
            Add(plan, (fa ? "منظوری مقام: " : "Approval: ") +
                (fa ? "[منظوری و امضا]" : "[Approval and signature]"),
                "body", false);
            if (!plan.Placeholders.Contains(fa ? "[منظوری و امضا]" :
                    "[Approval and signature]"))
                plan.Placeholders.Add(fa ? "[منظوری و امضا]" :
                    "[Approval and signature]");
            CheckParagraphBudget(plan);
            return plan;
        }

        private static List<string> ProposalPoints(JObject a)
        {
            var token = TokenCI(a, "proposal");
            if (token == null || token.Type == JTokenType.Null)
                return new List<string>();
            if (token.Type == JTokenType.String)
                return TextParagraphs(a, "proposal")
                    .Where(HasVisibleText).ToList();
            return StringList(a, "proposal", 2000);
        }


        /// <summary>تقدیرنامه / تصدیق‌نامه (certificate of appreciation):
        /// سربرگ, kind heading, نمبر/تاریخ, گیرنده, دلیل تقدیر (the
        /// achievement text, only from the user), اعطاکننده, امضا و
        /// مهر, ضمایم. A certificate with no stated achievement
        /// refuses — praise is never invented — and missing
        /// نمبر/تاریخ/گیرنده/اعطاکننده stay listed placeholders.
        /// title overrides the kind (تصدیق‌نامه فراغت).</summary>
        public static WordTemplatePlan PlanCertificate(JObject a)
        {
            RequireKnownKeys(a, "document.template_certificate",
                "language", "organization", "certificateNumber", "date",
                "recipient", "title", "achievement", "from",
                "attachments");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_certificate",
              Persian = fa };
            var achievement = TextParagraphs(a, "achievement");
            if (achievement.Count == 0)
                throw new ArgumentException(
                    "achievement must state what the certificate is " +
                    "for; a تقدیرنامه is never invented. " +
                    "Ask the user first.");
            string organization = OrPlaceholder(plan,
                CleanField(S(a, "organization"), "organization",
                    MaxFieldChars, false),
                fa ? "[نام اداره]" : "[Organization]");
            string number = OrPlaceholder(plan,
                CleanField(S(a, "certificateNumber"),
                    "certificateNumber", 100, false),
                fa ? "[نمبر تقدیرنامه]" : "[Certificate number]");
            string date = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "date"), "date"),
                fa ? "[تاریخ جلالی]" : "[Date]");
            string recipient = OrPlaceholder(plan,
                CleanField(S(a, "recipient"), "recipient",
                    MaxFieldChars, false),
                fa ? "[نام گیرنده]" : "[Recipient name]");
            string title = CleanField(S(a, "title"), "title",
                MaxFieldChars, false);
            if (title.Length == 0)
                title = fa ? "تقدیرنامه"
                    : "Certificate of Appreciation";
            string from = OrPlaceholder(plan,
                CleanField(S(a, "from"), "from", MaxFieldChars, false),
                fa ? "[نام و وظیفهٔ اعطاکننده]"
                    : "[Awarded by name and title]");

            Add(plan, organization, "title", true);
            Add(plan, title, "heading", true);
            Add(plan, (fa ? "نمبر: " : "Number: ") + number,
                "body", false);
            Add(plan, (fa ? "تاریخ: " : "Date: ") + date,
                "body", false);
            Add(plan, (fa ? "به: " : "Awarded to: ") + recipient,
                "body", true);
            foreach (string paragraph in achievement)
                Add(plan, paragraph, "body", false);
            Add(plan, fa ? "با آرزوی موفقیت‌های بیشتر"
                    : "With best wishes for continued success.",
                "body", false);
            Add(plan, from, "body", false);
            Add(plan, fa ? "[امضا و مهر]" : "[Signature and stamp]",
                "body", false);
            if (!plan.Placeholders.Contains(fa ? "[امضا و مهر]" :
                    "[Signature and stamp]"))
                plan.Placeholders.Add(fa ? "[امضا و مهر]" :
                    "[Signature and stamp]");
            var attachments = StringList(a, "attachments",
                MaxFieldChars);
            if (attachments.Count > 0)
            {
                Add(plan, fa ? "ضمایم:" : "Attachments:",
                    "heading", true);
                for (int i = 0; i < attachments.Count; i++)
                    Add(plan, Number(i + 1, fa) + ". " +
                        attachments[i], "body", false);
            }
            CheckParagraphBudget(plan);
            return plan;
        }

        /// <summary>قرارداد / توافق‌نامه (contract): عنوان, نمبر/تاریخ/
        /// مکان, طرف اول و طرف دوم, موضوع, مبلغ و مدت (only when the
        /// user supplied them), تاریخ شروع و ختم (ختم never before
        /// شروع), شرایط و تعهدات numbered, امضای طرفین, شاهدان.
        /// Parties, amount and clauses are never invented: a
        /// contract with neither موضوع nor شرایط refuses, and
        /// missing parties/dates/witnesses stay listed
        /// placeholders. This is a draft for the parties to review,
        /// never presented as legal advice.</summary>
        public static WordTemplatePlan PlanContract(JObject a)
        {
            RequireKnownKeys(a, "document.template_contract",
                "language", "title", "contractNumber", "date", "place",
                "partyOne", "partyTwo", "subject", "amount",
                "duration", "startDate", "endDate", "terms",
                "witnesses");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_contract",
              Persian = fa };
            string subject = CleanField(S(a, "subject"), "subject",
                2000, false);
            var terms = StringList(a, "terms", 2000);
            if (subject.Length == 0 && terms.Count == 0)
                throw new ArgumentException(
                    "subject or terms must state what is being " +
                    "agreed; a قرارداد is never invented. " +
                    "Ask the user first.");
            string startDate = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "startDate"), "startDate"),
                fa ? "[تاریخ شروع]" : "[Start date]");
            string endDate = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "endDate"), "endDate"),
                fa ? "[تاریخ ختم]" : "[End date]");
            string startKey = TemplateDateKey(S(a, "startDate"));
            string endKey = TemplateDateKey(S(a, "endDate"));
            if (startKey != null && endKey != null &&
                startKey[0] == endKey[0] &&
                string.CompareOrdinal(endKey, startKey) < 0)
                throw new ArgumentException(
                    "endDate must not be before startDate; got " +
                    "endDate '" + S(a, "endDate").Trim() +
                    "' and startDate '" +
                    S(a, "startDate").Trim() + "'.");
            string title = CleanField(S(a, "title"), "title",
                MaxFieldChars, false);
            if (title.Length == 0)
                title = fa ? "قرارداد" : "Contract";
            string number = OrPlaceholder(plan,
                CleanField(S(a, "contractNumber"), "contractNumber",
                    100, false),
                fa ? "[نمبر قرارداد]" : "[Contract number]");
            string date = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "date"), "date"),
                fa ? "[تاریخ جلالی]" : "[Date]");
            string place = OrPlaceholder(plan,
                CleanField(S(a, "place"), "place", MaxFieldChars,
                    false),
                fa ? "[مکان]" : "[Place]");
            string partyOne = OrPlaceholder(plan,
                CleanField(S(a, "partyOne"), "partyOne",
                    MaxFieldChars, false),
                fa ? "[نام و مشخصات طرف اول]"
                    : "[First party name and details]");
            string partyTwo = OrPlaceholder(plan,
                CleanField(S(a, "partyTwo"), "partyTwo",
                    MaxFieldChars, false),
                fa ? "[نام و مشخصات طرف دوم]"
                    : "[Second party name and details]");
            string amount = CleanField(S(a, "amount"), "amount",
                200, false);
            string duration = CleanField(S(a, "duration"),
                "duration", 200, false);
            var witnesses = StringList(a, "witnesses",
                MaxFieldChars);

            Add(plan, title, "title", true);
            Add(plan, (fa ? "نمبر قرارداد: " : "Contract number: ") +
                number, "body", false);
            Add(plan, (fa ? "تاریخ: " : "Date: ") + date +
                (fa ? "، مکان: " : ", place: ") + place,
                "body", false);
            Add(plan, (fa ? "طرف اول: " : "First party: ") +
                partyOne, "body", false);
            Add(plan, (fa ? "طرف دوم: " : "Second party: ") +
                partyTwo, "body", false);
            Add(plan, (fa ? "موضوع قرارداد: " : "Subject: ") +
                OrPlaceholder(plan, subject,
                    fa ? "[موضوع قرارداد]" : "[Contract subject]"),
                "body", true);
            if (amount.Length > 0)
                Add(plan, (fa ? "مبلغ قرارداد: "
                        : "Contract amount: ") + amount,
                    "body", false);
            if (duration.Length > 0)
                Add(plan, (fa ? "مدت قرارداد: " : "Duration: ") +
                    duration, "body", false);
            Add(plan, (fa ? "تاریخ شروع: " : "Start date: ") +
                startDate, "body", false);
            Add(plan, (fa ? "تاریخ ختم: " : "End date: ") + endDate,
                "body", false);
            Add(plan, fa ? "شرایط و تعهدات:" : "Terms:",
                "heading", true);
            if (terms.Count == 0)
                Add(plan, OrPlaceholder(plan, "",
                    fa ? "[شرایط قرارداد]" : "[Contract terms]"),
                    "body", false);
            for (int i = 0; i < terms.Count; i++)
                Add(plan, Number(i + 1, fa) + ". " + terms[i],
                    "body", false);
            Add(plan, (fa ? "امضای طرف اول: " : "First party: ") +
                (fa ? "[امضا]" : "[Signature]"), "body", false);
            Add(plan, (fa ? "امضای طرف دوم: " : "Second party: ") +
                (fa ? "[امضا]" : "[Signature]"), "body", false);
            if (!plan.Placeholders.Contains(fa ? "[امضا]" :
                    "[Signature]"))
                plan.Placeholders.Add(fa ? "[امضا]" : "[Signature]");
            Add(plan, fa ? "شاهدان:" : "Witnesses:", "heading",
                true);
            if (witnesses.Count == 0)
                Add(plan, OrPlaceholder(plan, "",
                    fa ? "[نام شاهدان]" : "[Witness names]"),
                    "body", false);
            for (int i = 0; i < witnesses.Count; i++)
                Add(plan, Number(i + 1, fa) + ". " + witnesses[i] +
                    (fa ? " — امضا: [امضا]"
                        : " - signature: [Signature]"),
                    "body", false);
            CheckParagraphBudget(plan);
            return plan;
        }

        /// <summary>عریضه (formal petition to an authority): به مقام,
        /// موضوع, مشخصات عریضه‌دهنده (نام/ولد/سکونت/تلفون), شرح,
        /// درخواست/استدعا, با احترام, امضا, تاریخ, اجراات space for
        /// the office. Distinct from مکتوب/درخواستی: the petitioner
        /// is a citizen, not an office, so there is no سربرگ/نمبر
        /// مکتوب. Subject plus شرح or درخواست come only from the
        /// user; نام/تلفون/تاریخ/اجراات stay listed placeholders.</summary>
        public static WordTemplatePlan PlanPetition(JObject a)
        {
            RequireKnownKeys(a, "document.template_petition",
                "language", "to", "subject", "body", "request",
                "petitioner", "fatherName", "residence", "phone",
                "date", "attachments");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_petition",
              Persian = fa };
            string subject = CleanField(S(a, "subject"), "subject",
                MaxFieldChars, true);
            var body = TextParagraphs(a, "body");
            var request = TextParagraphs(a, "request");
            if (body.Count == 0 && request.Count == 0)
                throw new ArgumentException(
                    "body or request must state the petitioner's " +
                    "case; an عریضه is never invented. " +
                    "Ask the user first.");
            string to = OrPlaceholder(plan,
                CleanField(S(a, "to"), "to", MaxFieldChars, false),
                fa ? "[مقام مربوطه]" : "[Authority addressed]");
            string petitioner = OrPlaceholder(plan,
                CleanField(S(a, "petitioner"), "petitioner",
                    MaxFieldChars, false),
                fa ? "[نام عریضه‌دهنده]" : "[Petitioner name]");
            string fatherName = CleanField(S(a, "fatherName"),
                "fatherName", MaxFieldChars, false);
            string residence = CleanField(S(a, "residence"),
                "residence", MaxFieldChars, false);
            string phone = CleanField(S(a, "phone"), "phone", 40,
                false);
            if (phone.Length > 0 && phone.Count(char.IsDigit) < 7)
                throw new ArgumentException(
                    "phone must be a real phone number; got '" +
                    phone + "'. Omit it to leave a placeholder.");
            string date = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "date"), "date"),
                fa ? "[تاریخ جلالی]" : "[Date]");

            Add(plan, fa ? "عریضه" : "Petition", "title", true);
            Add(plan, (fa ? "به مقام: " : "To: ") + to, "body",
                false);
            Add(plan, (fa ? "موضوع: " : "Subject: ") + subject,
                "body", true);
            Add(plan, fa ? "مشخصات عریضه‌دهنده:"
                    : "Petitioner details:", "heading", true);
            Add(plan, (fa ? "نام: " : "Name: ") + petitioner,
                "body", false);
            if (fatherName.Length > 0)
                Add(plan, (fa ? "ولد: " : "Father's name: ") +
                    fatherName, "body", false);
            if (residence.Length > 0)
                Add(plan, (fa ? "سکونت: " : "Residence: ") +
                    residence, "body", false);
            Add(plan, (fa ? "تلفون: " : "Phone: ") +
                OrPlaceholder(plan, phone,
                    fa ? "[نمبر تلفون]" : "[Phone]"), "body", false);
            if (body.Count > 0)
            {
                Add(plan, fa ? "شرح:" : "Statement:", "heading",
                    true);
                foreach (string paragraph in body)
                    Add(plan, paragraph, "body", false);
            }
            Add(plan, fa ? "درخواست:" : "Request:", "heading",
                true);
            if (request.Count == 0)
                Add(plan, OrPlaceholder(plan, "",
                    fa ? "[درخواست مشخص]" : "[Specific request]"),
                    "body", false);
            foreach (string paragraph in request)
                Add(plan, paragraph, "body", false);
            Add(plan, fa ? "با احترام" : "Respectfully,", "body",
                false);
            Add(plan, petitioner, "body", false);
            Add(plan, (fa ? "امضا: [امضا]، تاریخ: "
                    : "Signature: [Signature], date: ") + date,
                "body", false);
            if (!plan.Placeholders.Contains(fa ? "[امضا]" :
                    "[Signature]"))
                plan.Placeholders.Add(fa ? "[امضا]" : "[Signature]");
            Add(plan, (fa ? "اجراات: " : "Office action: ") +
                OrPlaceholder(plan, "",
                    fa ? "[اجراات اداره]" : "[Office action]"),
                "body", false);
            var attachments = StringList(a, "attachments",
                MaxFieldChars);
            if (attachments.Count > 0)
            {
                Add(plan, fa ? "ضمایم:" : "Attachments:",
                    "heading", true);
                for (int i = 0; i < attachments.Count; i++)
                    Add(plan, Number(i + 1, fa) + ". " +
                        attachments[i], "body", false);
            }
            CheckParagraphBudget(plan);
            return plan;
        }

        /// <summary>معرفی‌نامه (introduction/referral letter): سربرگ,
        /// نمبر/تاریخ, به اداره مقصد, معرفی‌شونده + وظیفه, هدف
        /// مراجعه (only from the user), مدت اعتبار (ختم never
        /// before شروع or before تاریخ صدور), معرفی‌کننده, امضا و
        /// مهر, ضمایم. The person and the purpose are never
        /// invented: no purpose refuses, missing person/validity
        /// stay listed placeholders.</summary>
        public static WordTemplatePlan PlanIntroduction(JObject a)
        {
            RequireKnownKeys(a, "document.template_introduction",
                "language", "organization", "letterNumber", "date",
                "to", "person", "role", "purpose", "validFrom",
                "validUntil", "from", "attachments");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_introduction",
              Persian = fa };
            var purpose = TextParagraphs(a, "purpose");
            if (purpose.Count == 0)
                throw new ArgumentException(
                    "purpose must state why the person is being " +
                    "introduced; a معرفی‌نامه is never invented. " +
                    "Ask the user first.");
            string validFrom = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "validFrom"),
                    "validFrom"),
                fa ? "[تاریخ شروع اعتبار]" : "[Valid from]");
            string validUntil = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "validUntil"),
                    "validUntil"),
                fa ? "[تاریخ ختم اعتبار]" : "[Valid until]");
            string fromKey = TemplateDateKey(S(a, "validFrom"));
            string untilKey = TemplateDateKey(S(a, "validUntil"));
            string dateKey = TemplateDateKey(S(a, "date"));
            if (fromKey != null && untilKey != null &&
                fromKey[0] == untilKey[0] &&
                string.CompareOrdinal(untilKey, fromKey) < 0)
                throw new ArgumentException(
                    "validUntil must not be before validFrom; got " +
                    "validUntil '" + S(a, "validUntil").Trim() +
                    "' and validFrom '" +
                    S(a, "validFrom").Trim() + "'.");
            if (dateKey != null && untilKey != null &&
                dateKey[0] == untilKey[0] &&
                string.CompareOrdinal(untilKey, dateKey) < 0)
                throw new ArgumentException(
                    "validUntil must not be before date (an " +
                    "already-expired معرفی‌نامه); got validUntil '" +
                    S(a, "validUntil").Trim() + "' and date '" +
                    S(a, "date").Trim() + "'.");
            string organization = OrPlaceholder(plan,
                CleanField(S(a, "organization"), "organization",
                    MaxFieldChars, false),
                fa ? "[نام اداره]" : "[Organization]");
            string letterNumber = OrPlaceholder(plan,
                CleanField(S(a, "letterNumber"), "letterNumber",
                    100, false),
                fa ? "[نمبر مکتوب]" : "[Letter number]");
            string date = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "date"), "date"),
                fa ? "[تاریخ جلالی]" : "[Date]");
            string to = OrPlaceholder(plan,
                CleanField(S(a, "to"), "to", MaxFieldChars, false),
                fa ? "[اداره مقصد]" : "[Destination office]");
            string person = OrPlaceholder(plan,
                CleanField(S(a, "person"), "person",
                    MaxFieldChars, false),
                fa ? "[نام معرفی‌شونده]" : "[Person introduced]");
            string role = CleanField(S(a, "role"), "role",
                MaxFieldChars, false);

            Add(plan, organization, "title", true);
            Add(plan, fa ? "معرفی‌نامه" : "Introduction Letter",
                "heading", true);
            Add(plan, (fa ? "نمبر مکتوب: " : "Letter number: ") +
                letterNumber, "body", false);
            Add(plan, (fa ? "تاریخ: " : "Date: ") + date, "body",
                false);
            Add(plan, (fa ? "به: " : "To: ") + to, "body", false);
            Add(plan, fa
                ? "بدین‌وسیله " + person +
                  (role.Length > 0 ? "، " + role + "،" : "") +
                  " به آن اداره معرفی می‌گردد."
                : "This is to introduce " + person +
                  (role.Length > 0 ? ", " + role + "," : "") +
                  " to your office.", "body", false);
            Add(plan, fa ? "هدف مراجعه:" : "Purpose of visit:",
                "heading", true);
            foreach (string paragraph in purpose)
                Add(plan, paragraph, "body", false);
            Add(plan, (fa ? "مدت اعتبار: از " : "Valid from ") +
                validFrom + (fa ? " تا " : " until ") + validUntil,
                "body", false);
            Add(plan, fa
                ? "خواهشمندیم در حدود مقررات همکاری فرمایید."
                : "Your cooperation within the regulations is " +
                  "respectfully requested.", "body", false);
            OfficialFoot(plan, a, fa,
                "[نام و وظیفهٔ معرفی‌کننده]",
                "[Introduced by name and title]");
            CheckParagraphBudget(plan);
            return plan;
        }


        /// <summary>Calendar-day span between two validated template
        /// dates in the SAME calendar (end - start), or null when a
        /// date is absent or the calendars differ (Jalali vs
        /// Gregorian never compare).</summary>
        private static int? TemplateDateSpanDays(string start,
            string end)
        {
            string s = Agent.Database.JalaliCalendar
                .NormalizeDigits((start ?? "").Trim());
            string e = Agent.Database.JalaliCalendar
                .NormalizeDigits((end ?? "").Trim());
            int sy, sm, sd, ey, em, ed;
            if (Agent.Database.JalaliCalendar.TryParse(
                    s, out sy, out sm, out sd) &&
                Agent.Database.JalaliCalendar.TryParse(
                    e, out ey, out em, out ed) &&
                sy >= 1200 && sy <= 1600 &&
                ey >= 1200 && ey <= 1600)
                return Agent.Database.JalaliCalendar.DaysBetween(
                    sy, sm, sd, ey, em, ed);
            DateTime gs, ge;
            if (DateTime.TryParseExact(s, "yyyy-MM-dd",
                    System.Globalization.CultureInfo
                        .InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out gs) &&
                DateTime.TryParseExact(e, "yyyy-MM-dd",
                    System.Globalization.CultureInfo
                        .InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out ge))
                return (ge - gs).Days;
            return null;
        }

        /// <summary>Leave length: an integer day count the user
        /// supplied (JSON number or Dari-digit string, 1-366), or
        /// null when absent. Free text ("یک هفته") refuses instead
        /// of landing on the form as a مدت nobody can verify.</summary>
        private static int? LeaveDays(JObject a)
        {
            var token = TokenCI(a, "days");
            if (token == null || token.Type == JTokenType.Null)
                return null;
            string raw = Agent.Database.JalaliCalendar
                .NormalizeDigits(token.ToString().Trim());
            int days;
            if ((token.Type != JTokenType.Integer &&
                 token.Type != JTokenType.String) ||
                !int.TryParse(raw,
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo
                        .InvariantCulture, out days) ||
                days < 1 || days > 366)
                throw new ArgumentException(
                    "days must be a whole number of leave days " +
                    "between 1 and 366; got '" +
                    token.ToString().Trim() +
                    "'. Omit it to leave the مدت unstated.");
            return days;
        }

        /// <summary>درخواست رخصتی (leave request): سربرگ, به مقام,
        /// موضوع, مشخصات کارمند (نام/وظیفه), نوع رخصتی, از تاریخ تا
        /// تاریخ, مدت به روز, دلیل رخصتی, جانشین/تسلیم وظایف,
        /// تلفون, با احترام, امضا و تاریخ, منظوری مقام space.
        /// The دلیل comes only from the user; ختم never before
        /// شروع and مدت never longer than the calendar span
        /// (working-day counts inside the span stay legal — the
        /// inclusive span is never derived as the مدت). Missing
        /// کارمند/نوع/تاریخ/منظوری stay listed placeholders.</summary>
        public static WordTemplatePlan PlanLeave(JObject a)
        {
            RequireKnownKeys(a, "document.template_leave",
                "language", "organization", "to", "employee",
                "role", "leaveType", "startDate", "endDate",
                "days", "reason", "substitute", "phone", "date",
                "attachments");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_leave",
              Persian = fa };
            var reason = TextParagraphs(a, "reason");
            if (reason.Count == 0)
                throw new ArgumentException(
                    "reason must state why leave is requested; " +
                    "a درخواست رخصتی is never invented. " +
                    "Ask the user first.");
            string startDate = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "startDate"),
                    "startDate"),
                fa ? "[تاریخ شروع رخصتی]" : "[Leave start date]");
            string endDate = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "endDate"), "endDate"),
                fa ? "[تاریخ ختم رخصتی]" : "[Leave end date]");
            int? span = TemplateDateSpanDays(
                S(a, "startDate"), S(a, "endDate"));
            if (span.HasValue && span.Value < 0)
                throw new ArgumentException(
                    "endDate must not be before startDate; got " +
                    "endDate '" + S(a, "endDate").Trim() +
                    "' and startDate '" +
                    S(a, "startDate").Trim() + "'.");
            int? days = LeaveDays(a);
            if (days.HasValue && span.HasValue &&
                days.Value > span.Value + 1)
                throw new ArgumentException(
                    "days (" + days.Value + ") is longer than " +
                    "the startDate-endDate span (" +
                    (span.Value + 1) + " calendar days); fix " +
                    "the dates or the مدت.");
            string organization = OrPlaceholder(plan,
                CleanField(S(a, "organization"), "organization",
                    MaxFieldChars, false),
                fa ? "[نام اداره]" : "[Organization]");
            string to = OrPlaceholder(plan,
                CleanField(S(a, "to"), "to", MaxFieldChars, false),
                fa ? "[مقام مربوطه]" : "[Authority addressed]");
            string employee = OrPlaceholder(plan,
                CleanField(S(a, "employee"), "employee",
                    MaxFieldChars, false),
                fa ? "[نام کارمند]" : "[Employee name]");
            string role = CleanField(S(a, "role"), "role",
                MaxFieldChars, false);
            string leaveType = OrPlaceholder(plan,
                CleanField(S(a, "leaveType"), "leaveType",
                    MaxFieldChars, false),
                fa ? "[نوع رخصتی]" : "[Leave type]");
            string substitute = CleanField(S(a, "substitute"),
                "substitute", MaxFieldChars, false);
            string phone = CleanField(S(a, "phone"), "phone", 40,
                false);
            if (phone.Length > 0 && phone.Count(char.IsDigit) < 7)
                throw new ArgumentException(
                    "phone must be a real phone number; got '" +
                    phone + "'. Omit it to leave a placeholder.");
            string date = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "date"), "date"),
                fa ? "[تاریخ جلالی]" : "[Date]");

            Add(plan, organization, "title", true);
            Add(plan, fa ? "درخواست رخصتی" : "Leave Request",
                "heading", true);
            Add(plan, (fa ? "به مقام: " : "To: ") + to, "body",
                false);
            Add(plan, fa ? "موضوع: درخواست رخصتی"
                    : "Subject: Leave request", "body", true);
            Add(plan, fa ? "مشخصات کارمند:"
                    : "Employee details:", "heading", true);
            Add(plan, (fa ? "نام: " : "Name: ") + employee,
                "body", false);
            if (role.Length > 0)
                Add(plan, (fa ? "وظیفه: " : "Role: ") + role,
                    "body", false);
            Add(plan, (fa ? "نوع رخصتی: " : "Leave type: ") +
                leaveType, "body", false);
            Add(plan, (fa ? "از تاریخ: " : "From: ") + startDate +
                (fa ? " تا تاریخ: " : " until: ") + endDate,
                "body", false);
            if (days.HasValue)
                Add(plan, (fa ? "مدت رخصتی: " : "Duration: ") +
                    Number(days.Value, fa) +
                    (fa ? " روز" : " day(s)"), "body", false);
            Add(plan, fa ? "دلیل رخصتی:" : "Reason:",
                "heading", true);
            foreach (string paragraph in reason)
                Add(plan, paragraph, "body", false);
            if (substitute.Length > 0)
                Add(plan, (fa ? "جانشین / تسلیم وظایف: "
                        : "Substitute / handover: ") + substitute,
                    "body", false);
            Add(plan, (fa ? "تلفون: " : "Phone: ") +
                OrPlaceholder(plan, phone,
                    fa ? "[نمبر تلفون]" : "[Phone]"), "body", false);
            Add(plan, fa ? "با احترام" : "Respectfully,", "body",
                false);
            Add(plan, employee, "body", false);
            Add(plan, (fa ? "امضا: [امضا]، تاریخ: "
                    : "Signature: [Signature], date: ") + date,
                "body", false);
            if (!plan.Placeholders.Contains(fa ? "[امضا]" :
                    "[Signature]"))
                plan.Placeholders.Add(fa ? "[امضا]" :
                    "[Signature]");
            Add(plan, (fa ? "منظوری مقام: " : "Approval: ") +
                OrPlaceholder(plan, "",
                    fa ? "[منظوری و امضا]" : "[Approval and signature]"),
                "body", false);
            var attachments = StringList(a, "attachments",
                MaxFieldChars);
            if (attachments.Count > 0)
            {
                Add(plan, fa ? "ضمایم:" : "Attachments:",
                    "heading", true);
                for (int i = 0; i < attachments.Count; i++)
                    Add(plan, Number(i + 1, fa) + ". " +
                        attachments[i], "body", false);
            }
            CheckParagraphBudget(plan);
            return plan;
        }

        /// <summary>دعوت‌نامه (invitation): دعوت‌کننده, مهمان,
        /// محفل/مناسبت, متن دعوت, تاریخ و ساعت, مکان, تأیید حضور
        /// (مهلت تأیید never after the محفل date, تلفون واقعی),
        /// با احترام, امضا و مهر. The event comes only from the
        /// user; missing مهمان/تاریخ/ساعت/مکان/تماس stay listed
        /// placeholders — an invitation nobody can answer or
        /// locate is never silently completed.</summary>
        public static WordTemplatePlan PlanInvitation(JObject a)
        {
            RequireKnownKeys(a, "document.template_invitation",
                "language", "host", "guest", "event", "body",
                "date", "time", "venue", "rsvpBy", "phone",
                "from");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_invitation",
              Persian = fa };
            string eventName = CleanField(S(a, "event"), "event",
                MaxFieldChars, true);
            var body = TextParagraphs(a, "body");
            string date = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "date"), "date"),
                fa ? "[تاریخ محفل]" : "[Event date]");
            string time = OrPlaceholder(plan,
                ValidateTemplateTime(S(a, "time"), "time"),
                fa ? "[ساعت محفل]" : "[Event time]");
            string rsvpBy = ValidateTemplateDate(
                S(a, "rsvpBy"), "rsvpBy");
            int? rsvpSpan = TemplateDateSpanDays(
                S(a, "rsvpBy"), S(a, "date"));
            if (rsvpSpan.HasValue && rsvpSpan.Value < 0)
                throw new ArgumentException(
                    "rsvpBy must not be after date (the event); " +
                    "got rsvpBy '" + S(a, "rsvpBy").Trim() +
                    "' and date '" + S(a, "date").Trim() + "'.");
            string host = OrPlaceholder(plan,
                CleanField(S(a, "host"), "host",
                    MaxFieldChars, false),
                fa ? "[نام دعوت‌کننده]" : "[Host]");
            string guest = OrPlaceholder(plan,
                CleanField(S(a, "guest"), "guest",
                    MaxFieldChars, false),
                fa ? "[نام مهمان]" : "[Guest name]");
            string venue = OrPlaceholder(plan,
                CleanField(S(a, "venue"), "venue",
                    MaxFieldChars, false),
                fa ? "[مکان محفل]" : "[Venue]");
            string phone = CleanField(S(a, "phone"), "phone", 40,
                false);
            if (phone.Length > 0 && phone.Count(char.IsDigit) < 7)
                throw new ArgumentException(
                    "phone must be a real phone number; got '" +
                    phone + "'. Omit it to leave a placeholder.");

            Add(plan, host, "title", true);
            Add(plan, fa ? "دعوت‌نامه" : "Invitation",
                "heading", true);
            Add(plan, (fa ? "به: " : "To: ") + guest, "body",
                false);
            Add(plan, (fa ? "محفل: " : "Event: ") + eventName,
                "body", true);
            if (body.Count == 0)
                Add(plan, fa
                    ? "از شما دعوت می‌گردد تا در محفل «" +
                      eventName + "» اشتراک فرمایید."
                    : "You are invited to attend \"" +
                      eventName + "\".", "body", false);
            foreach (string paragraph in body)
                Add(plan, paragraph, "body", false);
            Add(plan, (fa ? "تاریخ: " : "Date: ") + date +
                (fa ? "، ساعت: " : ", time: ") + time,
                "body", false);
            Add(plan, (fa ? "مکان: " : "Venue: ") + venue,
                "body", false);
            if (rsvpBy.Length > 0 || phone.Length > 0)
            {
                string rsvp = fa ? "تأیید حضور: "
                    : "Please confirm attendance";
                if (rsvpBy.Length > 0)
                    rsvp += (fa ? "الی " : " by ") + rsvpBy;
                if (phone.Length > 0)
                    rsvp += (fa ? "، شماره تماس: "
                            : ", phone: ") + phone;
                Add(plan, rsvp, "body", false);
            }
            else
                Add(plan, (fa ? "تأیید حضور: " : "RSVP: ") +
                    OrPlaceholder(plan, "",
                        fa ? "[شماره تماس برای تأیید حضور]"
                           : "[RSVP contact]"), "body", false);
            OfficialFoot(plan, a, fa,
                "[نام و وظیفهٔ دعوت‌کننده]",
                "[Host name and title]");
            CheckParagraphBudget(plan);
            return plan;
        }

        /// <summary>اطلاعیه / اعلان (official notice): سربرگ,
        /// نمبر اطلاعیه, تاریخ نشر, عنوان, مخاطبین, متن اطلاعیه,
        /// تاریخ تطبیق, مهلت/تاریخ ختم اعتبار, شماره تماس, امضا
        /// و مهر. Title and body come only from the user (an
        /// اطلاعیه announcing nothing is never invented);
        /// مهلت never before the نشر date and تطبیق never
        /// before نشر either (a notice cannot take effect or
        /// expire before it is issued), fake phone refused.
        /// Missing نمبر/مخاطبین/مهلت/تماس stay listed
        /// placeholders.</summary>
        public static WordTemplatePlan PlanNotice(JObject a)
        {
            RequireKnownKeys(a, "document.template_notice",
                "language", "organization", "noticeNumber", "date",
                "title", "audience", "body", "effectiveDate",
                "deadline", "phone", "from", "attachments");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_notice",
              Persian = fa };
            string title = CleanField(S(a, "title"), "title",
                MaxFieldChars, true);
            var body = TextParagraphs(a, "body");
            if (body.Count == 0)
                throw new ArgumentException(
                    "body must state what is announced; an " +
                    "اطلاعیه is never invented. Ask the user first.");
            string date = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "date"), "date"),
                fa ? "[تاریخ نشر]" : "[Issue date]");
            string effectiveDate = ValidateTemplateDate(
                S(a, "effectiveDate"), "effectiveDate");
            int? effectiveSpan = TemplateDateSpanDays(
                S(a, "date"), S(a, "effectiveDate"));
            if (effectiveSpan.HasValue && effectiveSpan.Value < 0)
                throw new ArgumentException(
                    "effectiveDate must not be before date " +
                    "(the نشر date); got effectiveDate '" +
                    S(a, "effectiveDate").Trim() + "' and date '" +
                    S(a, "date").Trim() + "'.");
            string deadline = ValidateTemplateDate(
                S(a, "deadline"), "deadline");
            int? deadlineSpan = TemplateDateSpanDays(
                S(a, "date"), S(a, "deadline"));
            if (deadlineSpan.HasValue && deadlineSpan.Value < 0)
                throw new ArgumentException(
                    "deadline must not be before date (the نشر " +
                    "date); got deadline '" +
                    S(a, "deadline").Trim() + "' and date '" +
                    S(a, "date").Trim() + "'.");
            if (effectiveDate.Length > 0 && deadline.Length > 0)
            {
                int? window = TemplateDateSpanDays(
                    S(a, "effectiveDate"), S(a, "deadline"));
                if (window.HasValue && window.Value < 0)
                    throw new ArgumentException(
                        "deadline must not be before " +
                        "effectiveDate; got deadline '" +
                        S(a, "deadline").Trim() +
                        "' and effectiveDate '" +
                        S(a, "effectiveDate").Trim() + "'.");
            }
            string organization = OrPlaceholder(plan,
                CleanField(S(a, "organization"), "organization",
                    MaxFieldChars, false),
                fa ? "[نام اداره]" : "[Organization]");
            string noticeNumber = OrPlaceholder(plan,
                CleanField(S(a, "noticeNumber"), "noticeNumber",
                    MaxFieldChars, false),
                fa ? "[نمبر اطلاعیه]" : "[Notice number]");
            string audience = OrPlaceholder(plan,
                CleanField(S(a, "audience"), "audience",
                    MaxFieldChars, false),
                fa ? "[مخاطبین]" : "[Audience]");
            string phone = CleanField(S(a, "phone"), "phone", 40,
                false);
            if (phone.Length > 0 && phone.Count(char.IsDigit) < 7)
                throw new ArgumentException(
                    "phone must be a real phone number; got '" +
                    phone + "'. Omit it to leave a placeholder.");

            Add(plan, organization, "title", true);
            Add(plan, fa ? "اطلاعیه" : "Notice", "heading", true);
            Add(plan, (fa ? "نمبر اطلاعیه: " : "Notice number: ") +
                noticeNumber, "body", false);
            Add(plan, (fa ? "تاریخ نشر: " : "Issue date: ") + date,
                "body", false);
            Add(plan, (fa ? "عنوان: " : "Title: ") + title, "body",
                true);
            Add(plan, (fa ? "مخاطبین: " : "Audience: ") + audience,
                "body", false);
            foreach (string paragraph in body)
                Add(plan, paragraph, "body", false);
            if (effectiveDate.Length > 0)
                Add(plan, (fa ? "تاریخ تطبیق: " : "Effective: ") +
                    effectiveDate, "body", false);
            Add(plan, (fa ? "مهلت / ختم اعتبار: "
                    : "Deadline / expiry: ") +
                OrPlaceholder(plan, deadline,
                    fa ? "[مهلت یا تاریخ ختم اعتبار]"
                       : "[Deadline or expiry date]"),
                "body", false);
            Add(plan, (fa ? "شماره تماس: " : "Contact: ") +
                OrPlaceholder(plan, phone,
                    fa ? "[شماره تماس]" : "[Phone]"), "body", false);
            OfficialFoot(plan, a, fa,
                "[نام و وظیفهٔ صادرکننده]",
                "[Issued by name and title]");
            CheckParagraphBudget(plan);
            return plan;
        }

        /// <summary>استعفانامه (resignation letter): سربرگ,
        /// به مقام, موضوع, مشخصات کارمند (نام/وظیفه), دلیل
        /// استعفا, متن تشکری (optional), تاریخ آخرین روز کاری,
        /// تسلیم وظایف/اسناد, تلفون, با احترام, امضا و تاریخ,
        /// منظوری مقام space. The دلیل comes only from the
        /// user; آخرین روز کاری never before the نامه date
        /// (resigning into the past is a model error, not a
        /// letter), fake phone refused. Missing
        /// کارمند/وظیفه/آخرین روز/منظوری stay listed
        /// placeholders.</summary>
        public static WordTemplatePlan PlanResignation(JObject a)
        {
            RequireKnownKeys(a, "document.template_resignation",
                "language", "organization", "to", "employee",
                "role", "reason", "body", "date", "effectiveDate",
                "handover", "phone", "attachments");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_resignation",
              Persian = fa };
            var reason = TextParagraphs(a, "reason");
            if (reason.Count == 0)
                throw new ArgumentException(
                    "reason must state why the employee " +
                    "resigns; an استعفانامه is never invented. " +
                    "Ask the user first.");
            var body = TextParagraphs(a, "body");
            string date = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "date"), "date"),
                fa ? "[تاریخ جلالی]" : "[Date]");
            string effectiveDate = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "effectiveDate"),
                    "effectiveDate"),
                fa ? "[تاریخ آخرین روز کاری]"
                   : "[Last working day]");
            int? span = TemplateDateSpanDays(
                S(a, "date"), S(a, "effectiveDate"));
            if (span.HasValue && span.Value < 0)
                throw new ArgumentException(
                    "effectiveDate (آخرین روز کاری) must not " +
                    "be before date; got effectiveDate '" +
                    S(a, "effectiveDate").Trim() + "' and date '" +
                    S(a, "date").Trim() + "'.");
            string organization = OrPlaceholder(plan,
                CleanField(S(a, "organization"), "organization",
                    MaxFieldChars, false),
                fa ? "[نام اداره]" : "[Organization]");
            string to = OrPlaceholder(plan,
                CleanField(S(a, "to"), "to", MaxFieldChars, false),
                fa ? "[مقام مربوطه]" : "[Authority addressed]");
            string employee = OrPlaceholder(plan,
                CleanField(S(a, "employee"), "employee",
                    MaxFieldChars, false),
                fa ? "[نام کارمند]" : "[Employee name]");
            string role = OrPlaceholder(plan,
                CleanField(S(a, "role"), "role",
                    MaxFieldChars, false),
                fa ? "[وظیفه]" : "[Role]");
            string handover = CleanField(S(a, "handover"),
                "handover", MaxFieldChars, false);
            string phone = CleanField(S(a, "phone"), "phone", 40,
                false);
            if (phone.Length > 0 && phone.Count(char.IsDigit) < 7)
                throw new ArgumentException(
                    "phone must be a real phone number; got '" +
                    phone + "'. Omit it to leave a placeholder.");

            Add(plan, organization, "title", true);
            Add(plan, fa ? "استعفانامه" : "Resignation Letter",
                "heading", true);
            Add(plan, (fa ? "به مقام: " : "To: ") + to, "body",
                false);
            Add(plan, fa ? "موضوع: استعفا از وظیفه"
                    : "Subject: Resignation", "body", true);
            Add(plan, fa ? "مشخصات کارمند:"
                    : "Employee details:", "heading", true);
            Add(plan, (fa ? "نام: " : "Name: ") + employee,
                "body", false);
            Add(plan, (fa ? "وظیفه: " : "Role: ") + role,
                "body", false);
            Add(plan, fa ? "دلیل استعفا:" : "Reason:",
                "heading", true);
            foreach (string paragraph in reason)
                Add(plan, paragraph, "body", false);
            foreach (string paragraph in body)
                Add(plan, paragraph, "body", false);
            Add(plan, (fa ? "تاریخ آخرین روز کاری: "
                    : "Last working day: ") + effectiveDate,
                "body", false);
            if (handover.Length > 0)
                Add(plan, (fa ? "تسلیم وظایف و اسناد: "
                        : "Handover of duties and documents: ") +
                    handover, "body", false);
            Add(plan, (fa ? "تلفون: " : "Phone: ") +
                OrPlaceholder(plan, phone,
                    fa ? "[نمبر تلفون]" : "[Phone]"), "body", false);
            Add(plan, fa ? "با احترام" : "Respectfully,", "body",
                false);
            Add(plan, employee, "body", false);
            Add(plan, (fa ? "امضا: [امضا]، تاریخ: "
                    : "Signature: [Signature], date: ") + date,
                "body", false);
            if (!plan.Placeholders.Contains(fa ? "[امضا]" :
                    "[Signature]"))
                plan.Placeholders.Add(fa ? "[امضا]" :
                    "[Signature]");
            Add(plan, (fa ? "منظوری مقام: " : "Approval: ") +
                OrPlaceholder(plan, "",
                    fa ? "[منظوری و امضا]"
                       : "[Approval and signature]"),
                "body", false);
            var attachments = StringList(a, "attachments",
                MaxFieldChars);
            if (attachments.Count > 0)
            {
                Add(plan, fa ? "ضمایم:" : "Attachments:",
                    "heading", true);
                for (int i = 0; i < attachments.Count; i++)
                    Add(plan, Number(i + 1, fa) + ". " +
                        attachments[i], "body", false);
            }
            CheckParagraphBudget(plan);
            return plan;
        }

        /// <summary>درخواست وظیفه / عریضه استخدام (job
        /// application / cover letter): به مقام, موضوع احراز
        /// بست, مشخصات درخواست‌دهنده (نام/ولد/تحصیلات/تلفون/
        /// ایمیل), متن درخواست, مهلت تسلیم درخواست, با احترام,
        /// امضا و تاریخ, اجراات space, ضمایم. The بست comes
        /// only from the user (an application for no post is
        /// never invented); the formulaic request sentence
        /// makes no claim about the applicant, and any
        /// تحصیلات/تجربه text is the user's own. مهلت تسلیم
        /// never before the نامه date, fake phone/e-mail
        /// refused. Missing نام/تحصیلات/مهلت/ضمایم stay listed
        /// placeholders. Distinct from عریضه (citizen's general
        /// petition) and خلص سوانح (the CV itself, listed
        /// under ضمایم).</summary>
        public static WordTemplatePlan PlanJobApplication(JObject a)
        {
            RequireKnownKeys(a, "document.template_job_application",
                "language", "organization", "to", "position",
                "applicant", "fatherName", "education", "body",
                "phone", "email", "date", "deadline",
                "attachments");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_job_application",
              Persian = fa };
            string position = CleanField(S(a, "position"),
                "position", MaxFieldChars, true);
            var body = TextParagraphs(a, "body");
            string date = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "date"), "date"),
                fa ? "[تاریخ جلالی]" : "[Date]");
            string deadline = ValidateTemplateDate(
                S(a, "deadline"), "deadline");
            int? span = TemplateDateSpanDays(
                S(a, "date"), S(a, "deadline"));
            if (span.HasValue && span.Value < 0)
                throw new ArgumentException(
                    "deadline (مهلت تسلیم درخواست) must not be " +
                    "before date; got deadline '" +
                    S(a, "deadline").Trim() + "' and date '" +
                    S(a, "date").Trim() + "'.");
            string organization = CleanField(
                S(a, "organization"), "organization",
                MaxFieldChars, false);
            string to = OrPlaceholder(plan,
                CleanField(S(a, "to"), "to", MaxFieldChars, false),
                fa ? "[مقام مربوطه]" : "[Authority addressed]");
            string applicant = OrPlaceholder(plan,
                CleanField(S(a, "applicant"), "applicant",
                    MaxFieldChars, false),
                fa ? "[نام درخواست‌دهنده]" : "[Applicant name]");
            string fatherName = CleanField(S(a, "fatherName"),
                "fatherName", MaxFieldChars, false);
            string education = OrPlaceholder(plan,
                CleanField(S(a, "education"), "education",
                    MaxFieldChars, false),
                fa ? "[تحصیلات]" : "[Education]");
            string phone = CleanField(S(a, "phone"), "phone", 40,
                false);
            if (phone.Length > 0 && phone.Count(char.IsDigit) < 7)
                throw new ArgumentException(
                    "phone must be a real phone number; got '" +
                    phone + "'. Omit it to leave a placeholder.");
            string email = CleanField(S(a, "email"), "email", 100,
                false);
            if (email.Length > 0 &&
                (email.IndexOf('@') <= 0 ||
                 email.IndexOf('@') != email.LastIndexOf('@') ||
                 email.IndexOf('.', email.IndexOf('@')) < 0 ||
                 email.Any(char.IsWhiteSpace)))
                throw new ArgumentException(
                    "email must be a real e-mail address; got '" +
                    email + "'. Omit it to leave it out.");

            Add(plan, fa ? "درخواست وظیفه" : "Job Application",
                "title", true);
            Add(plan, (fa ? "به مقام: " : "To: ") + to, "body",
                false);
            if (organization.Length > 0)
                Add(plan, (fa ? "اداره: " : "Organization: ") +
                    organization, "body", false);
            Add(plan, fa
                    ? "موضوع: درخواست احراز بست «" + position + "»"
                    : "Subject: Application for the position of " +
                      position, "body", true);
            Add(plan, fa ? "مشخصات درخواست‌دهنده:"
                    : "Applicant details:", "heading", true);
            Add(plan, (fa ? "نام: " : "Name: ") + applicant,
                "body", false);
            if (fatherName.Length > 0)
                Add(plan, (fa ? "ولد: " : "Father's name: ") +
                    fatherName, "body", false);
            Add(plan, (fa ? "تحصیلات: " : "Education: ") +
                education, "body", false);
            Add(plan, (fa ? "تلفون: " : "Phone: ") +
                OrPlaceholder(plan, phone,
                    fa ? "[نمبر تلفون]" : "[Phone]"), "body", false);
            if (email.Length > 0)
                Add(plan, (fa ? "ایمیل: " : "Email: ") + email,
                    "body", false);
            if (body.Count == 0)
                Add(plan, fa
                    ? "احتراماً خواهشمندم در بست «" + position +
                      "» استخدام گردم. خلص سوانح و اسناد مربوطه " +
                      "ضمیمهٔ این درخواست است."
                    : "I respectfully apply for the position of " +
                      position + ". My CV and supporting " +
                      "documents are attached.", "body", false);
            foreach (string paragraph in body)
                Add(plan, paragraph, "body", false);
            Add(plan, (fa ? "مهلت تسلیم درخواست: "
                    : "Application deadline: ") +
                OrPlaceholder(plan, deadline,
                    fa ? "[مهلت تسلیم درخواست]"
                       : "[Application deadline]"),
                "body", false);
            Add(plan, fa ? "با احترام" : "Respectfully,", "body",
                false);
            Add(plan, applicant, "body", false);
            Add(plan, (fa ? "امضا: [امضا]، تاریخ: "
                    : "Signature: [Signature], date: ") + date,
                "body", false);
            if (!plan.Placeholders.Contains(fa ? "[امضا]" :
                    "[Signature]"))
                plan.Placeholders.Add(fa ? "[امضا]" :
                    "[Signature]");
            Add(plan, (fa ? "اجراات: " : "Office action: ") +
                OrPlaceholder(plan, "",
                    fa ? "[اجراات اداره]" : "[Office action]"),
                "body", false);
            var attachments = StringList(a, "attachments",
                MaxFieldChars);
            Add(plan, fa ? "ضمایم:" : "Attachments:", "heading",
                true);
            if (attachments.Count == 0)
                Add(plan, OrPlaceholder(plan, "",
                    fa ? "[ضمایم — خلص سوانح و اسناد]"
                       : "[Attachments — CV and documents]"),
                    "body", false);
            for (int i = 0; i < attachments.Count; i++)
                Add(plan, Number(i + 1, fa) + ". " +
                    attachments[i], "body", false);
            CheckParagraphBudget(plan);
            return plan;
        }

        /// <summary>تعهدنامه (commitment letter / undertaking):
        /// سربرگ اداره/مکتب, تاریخ, موضوع تعهد, مشخصات
        /// تعهددهنده (نام/ولد/وظیفه یا صنف), متن تعهد as a
        /// numbered list, در صورت تخلف only when the user
        /// states it, مدت اعتبار, تلفون, امضا و اثر انگشت,
        /// شاهدان. The commitments themselves come only from
        /// the user (an undertaking to nothing is never
        /// invented, and no penalty clause is added by OMNIX);
        /// ختم اعتبار never before the نامه date, fake phone
        /// refused. Missing تعهددهنده/موضوع/اعتبار/شاهدان stay
        /// listed placeholders.</summary>
        public static WordTemplatePlan PlanCommitment(JObject a)
        {
            RequireKnownKeys(a, "document.template_commitment",
                "language", "organization", "person",
                "fatherName", "role", "subject", "commitments",
                "body", "date", "validUntil", "consequence",
                "witnesses", "phone", "attachments");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_commitment",
              Persian = fa };
            var commitments = StringList(a, "commitments", 2000);
            if (commitments.Count == 0)
                throw new ArgumentException(
                    "commitments must state what is undertaken; " +
                    "a تعهدنامه is never invented. " +
                    "Ask the user first.");
            var body = TextParagraphs(a, "body");
            string date = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "date"), "date"),
                fa ? "[تاریخ جلالی]" : "[Date]");
            string validUntil = ValidateTemplateDate(
                S(a, "validUntil"), "validUntil");
            int? span = TemplateDateSpanDays(
                S(a, "date"), S(a, "validUntil"));
            if (span.HasValue && span.Value < 0)
                throw new ArgumentException(
                    "validUntil (ختم اعتبار تعهد) must not be " +
                    "before date; got validUntil '" +
                    S(a, "validUntil").Trim() + "' and date '" +
                    S(a, "date").Trim() + "'.");
            string organization = OrPlaceholder(plan,
                CleanField(S(a, "organization"), "organization",
                    MaxFieldChars, false),
                fa ? "[نام اداره/مکتب]" : "[Organization]");
            string person = OrPlaceholder(plan,
                CleanField(S(a, "person"), "person",
                    MaxFieldChars, false),
                fa ? "[نام تعهددهنده]" : "[Name of the person]");
            string fatherName = CleanField(S(a, "fatherName"),
                "fatherName", MaxFieldChars, false);
            string role = CleanField(S(a, "role"), "role",
                MaxFieldChars, false);
            string subject = OrPlaceholder(plan,
                CleanField(S(a, "subject"), "subject",
                    MaxFieldChars, false),
                fa ? "[موضوع تعهد]" : "[Subject of commitment]");
            string consequence = CleanField(
                S(a, "consequence"), "consequence",
                MaxFieldChars, false);
            string phone = CleanField(S(a, "phone"), "phone", 40,
                false);
            if (phone.Length > 0 && phone.Count(char.IsDigit) < 7)
                throw new ArgumentException(
                    "phone must be a real phone number; got '" +
                    phone + "'. Omit it to leave a placeholder.");
            var witnesses = StringList(a, "witnesses",
                MaxFieldChars);

            Add(plan, organization, "title", true);
            Add(plan, fa ? "تعهدنامه" : "Commitment Letter",
                "heading", true);
            Add(plan, (fa ? "تاریخ: " : "Date: ") + date, "body",
                false);
            Add(plan, (fa ? "موضوع: " : "Subject: ") + subject,
                "body", true);
            Add(plan, fa ? "مشخصات تعهددهنده:"
                    : "Person undertaking:", "heading", true);
            Add(plan, (fa ? "نام: " : "Name: ") + person,
                "body", false);
            if (fatherName.Length > 0)
                Add(plan, (fa ? "ولد: " : "Father's name: ") +
                    fatherName, "body", false);
            if (role.Length > 0)
                Add(plan, (fa ? "وظیفه/صنف: " : "Role/class: ") +
                    role, "body", false);
            Add(plan, (fa ? "تلفون: " : "Phone: ") +
                OrPlaceholder(plan, phone,
                    fa ? "[نمبر تلفون]" : "[Phone]"), "body", false);
            foreach (string paragraph in body)
                Add(plan, paragraph, "body", false);
            Add(plan, fa
                    ? "اینجانب " + person +
                      " تعهد می‌نمایم که:"
                    : "I, " + person + ", undertake as follows:",
                "body", false);
            for (int i = 0; i < commitments.Count; i++)
                Add(plan, Number(i + 1, fa) + ". " +
                    commitments[i], "body", false);
            if (consequence.Length > 0)
                Add(plan, (fa ? "در صورت تخلف: "
                        : "In case of breach: ") + consequence,
                    "body", false);
            Add(plan, (fa ? "مدت اعتبار تعهد تا: "
                    : "This commitment is valid until: ") +
                OrPlaceholder(plan, validUntil,
                    fa ? "[تاریخ ختم اعتبار]"
                       : "[Valid until]"), "body", false);
            Add(plan, person, "body", false);
            Add(plan, fa
                    ? "امضا و اثر انگشت: [امضا و اثر انگشت]، " +
                      "تاریخ: " + date
                    : "Signature and fingerprint: " +
                      "[Signature and fingerprint], date: " + date,
                "body", false);
            if (!plan.Placeholders.Contains(fa
                    ? "[امضا و اثر انگشت]"
                    : "[Signature and fingerprint]"))
                plan.Placeholders.Add(fa
                    ? "[امضا و اثر انگشت]"
                    : "[Signature and fingerprint]");
            Add(plan, fa ? "شاهدان:" : "Witnesses:", "heading",
                true);
            if (witnesses.Count == 0)
                Add(plan, OrPlaceholder(plan, "",
                    fa ? "[نام و امضای شاهدان]"
                       : "[Witness names and signatures]"),
                    "body", false);
            for (int i = 0; i < witnesses.Count; i++)
                Add(plan, Number(i + 1, fa) + ". " + witnesses[i],
                    "body", false);
            var attachments = StringList(a, "attachments",
                MaxFieldChars);
            if (attachments.Count > 0)
            {
                Add(plan, fa ? "ضمایم:" : "Attachments:",
                    "heading", true);
                for (int i = 0; i < attachments.Count; i++)
                    Add(plan, Number(i + 1, fa) + ". " +
                        attachments[i], "body", false);
            }
            CheckParagraphBudget(plan);
            return plan;
        }

        // Money on a رسید/ضمانت‌نامه is never invented and
        // never ambiguous: the amount comes only from the
        // user (figures, Dari digits and grouping commas
        // accepted; a JSON number too), must be positive and
        // below the amount-in-words bound, and the currency
        // must be stated AFN/افغانی or USD/دالر — a bare
        // number on a receipt is exactly how افغانی/دالر
        // disputes start. AFN is whole (words would round a
        // fraction away from the figures), USD holds cents.
        private static decimal TemplateAmount(JObject a,
            string key, bool required, out bool present,
            bool allowZero = false)
        {
            present = false;
            var token = TokenCI(a, key);
            if (token == null || token.Type == JTokenType.Null)
            {
                if (required)
                    throw new ArgumentException(key +
                        " must state the amount; a رسید/ضمانت‌نامه " +
                        "amount is never invented. Ask the user first.");
                return 0m;
            }
            present = true;
            decimal value;
            if (token.Type == JTokenType.Integer ||
                token.Type == JTokenType.Float)
            {
                try { value = (decimal)token; }
                catch (OverflowException)
                {
                    throw new ArgumentException(key +
                        " is too large for a receipt amount.");
                }
            }
            else if (token.Type == JTokenType.String)
            {
                string text = Agent.Database.JalaliCalendar
                    .NormalizeDigits(((string)token).Trim())
                    .Replace(",", "").Replace("٬", "")
                    .Replace(" ", "");
                if (!decimal.TryParse(text,
                        System.Globalization.NumberStyles
                            .AllowDecimalPoint |
                        System.Globalization.NumberStyles
                            .AllowLeadingSign,
                        System.Globalization.CultureInfo
                            .InvariantCulture, out value))
                    throw new ArgumentException(key +
                        " must be a plain amount in figures " +
                        "(5000 or ۱۲٬۵۰۰); got '" +
                        ((string)token).Trim() + "'.");
            }
            else
                throw new ArgumentException(key +
                    " must be a number or an amount in figures.");
            if (value < 0m || (value == 0m && !allowZero))
                throw new ArgumentException(key +
                    " must be more than zero; got " +
                    value.ToString(System.Globalization
                        .CultureInfo.InvariantCulture) + ".");
            if (value >= 1000000000000000m)
                throw new ArgumentException(key +
                    " must be below 10^15 so the amount in " +
                    "words stays exact.");
            return value;
        }

        // Returns "AFN" or "USD"; empty when not supplied
        // (caller decides whether that refuses).
        private static string TemplateCurrency(JObject a)
        {
            string currency = CleanField(S(a, "currency"),
                "currency", 40, false).Trim().ToLowerInvariant();
            if (currency.Length == 0) return "";
            if (currency == "afn" || currency == "افغانی" ||
                currency == "افغاني" || currency == "؋")
                return "AFN";
            if (currency == "usd" || currency == "دالر" ||
                currency == "دلار" || currency == "dollar" ||
                currency == "dollars" || currency == "$")
                return "USD";
            throw new ArgumentException(
                "currency must be AFN (افغانی) or USD (دالر); " +
                "got '" + currency + "'.");
        }

        private static void RequireAmountShape(decimal amount,
            string currency, string key)
        {
            if (currency == "AFN" &&
                amount != Math.Truncate(amount))
                throw new ArgumentException(key +
                    " in افغانی must be a whole amount so the " +
                    "figures and the amount in words match.");
            if (currency == "USD" &&
                Math.Round(amount, 2) != amount)
                throw new ArgumentException(key +
                    " in دالر holds at most cents (two " +
                    "decimals) so the figures and the amount " +
                    "in words match.");
        }

        private static string AmountFigures(decimal amount,
            string currency, bool fa)
        {
            string figures = amount.ToString(
                currency == "USD" ? "#,##0.00" : "#,##0",
                System.Globalization.CultureInfo
                    .InvariantCulture);
            return figures + " " + (currency == "USD"
                ? fa ? "دالر (USD)" : "USD"
                : fa ? "افغانی (AFN)" : "AFN");
        }

        private static string AmountWords(decimal amount,
            string currency, bool fa)
        {
            return currency == "USD"
                ? Agent.Database.NumberToWords.Money(amount, fa,
                    fa ? "دالر" : "dollars",
                    fa ? "سنت" : "cents")
                : Agent.Database.NumberToWords.Money(amount, fa,
                    fa ? "افغانی" : "afghani", null);
        }

        private static string TemplatePhone(JObject a)
        {
            string phone = CleanField(S(a, "phone"), "phone",
                40, false);
            if (phone.Length > 0 &&
                phone.Count(char.IsDigit) < 7)
                throw new ArgumentException(
                    "phone must be a real phone number; got '" +
                    phone + "'. Omit it to leave a placeholder.");
            return phone;
        }

        /// <summary>رسید پول (money receipt): سربرگ دکان/اداره,
        /// نمبر رسید, تاریخ, از (پرداخت‌کننده), مبلغ به عدد و
        /// به حروف (code-spelled, always equal), بابت, طریقهٔ
        /// پرداخت only when stated, باقی‌مانده only when
        /// stated, گیرنده و امضا و مهر. The amount, currency
        /// and بابت come only from the user — a receipt for
        /// no stated amount/purpose is never invented, and a
        /// bare amount without افغانی/دالر refuses. Missing
        /// نمبر/تاریخ/نام‌ها stay listed placeholders; the
        /// Excel receipt-design skill had no Word counterpart.
        /// </summary>
        public static WordTemplatePlan PlanReceipt(JObject a)
        {
            RequireKnownKeys(a, "document.template_receipt",
                "language", "organization", "receiptNumber",
                "date", "receivedFrom", "amount", "currency",
                "purpose", "paymentMethod", "balance",
                "receivedBy", "phone", "body");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_receipt",
              Persian = fa };
            bool amountPresent;
            decimal amount = TemplateAmount(a, "amount", true,
                out amountPresent);
            string currency = TemplateCurrency(a);
            if (currency.Length == 0)
                throw new ArgumentException(
                    "currency must state AFN (افغانی) or USD " +
                    "(دالر); a bare amount on a رسید is " +
                    "ambiguous. Ask the user first.");
            RequireAmountShape(amount, currency, "amount");
            string purpose = CleanField(S(a, "purpose"),
                "purpose", 2000, true);
            bool balancePresent;
            // باقی‌مانده صفر is a settled account, not an
            // error: zero is allowed here, never for amount.
            decimal balance = TemplateAmount(a, "balance",
                false, out balancePresent, true);
            if (balancePresent)
                RequireAmountShape(balance, currency,
                    "balance");
            var body = TextParagraphs(a, "body");
            string organization = CleanField(
                S(a, "organization"), "organization",
                MaxFieldChars, false);
            string number = OrPlaceholder(plan,
                CleanField(S(a, "receiptNumber"),
                    "receiptNumber", 100, false),
                fa ? "[نمبر رسید]" : "[Receipt number]");
            string date = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "date"), "date"),
                fa ? "[تاریخ جلالی]" : "[Date]");
            string receivedFrom = OrPlaceholder(plan,
                CleanField(S(a, "receivedFrom"),
                    "receivedFrom", MaxFieldChars, false),
                fa ? "[نام پرداخت‌کننده]" : "[Received from]");
            string receivedBy = OrPlaceholder(plan,
                CleanField(S(a, "receivedBy"), "receivedBy",
                    MaxFieldChars, false),
                fa ? "[نام گیرنده]" : "[Received by]");
            string paymentMethod = CleanField(
                S(a, "paymentMethod"), "paymentMethod", 200,
                false);
            string phone = TemplatePhone(a);

            if (organization.Length > 0)
                Add(plan, organization, "title", true);
            Add(plan, fa ? "رسید پول" : "Money Receipt",
                organization.Length > 0 ? "heading" : "title",
                true);
            Add(plan, (fa ? "نمبر رسید: " : "Receipt number: ") +
                number + (fa ? "، تاریخ: " : ", date: ") + date,
                "body", false);
            Add(plan, (fa ? "از: " : "Received from: ") +
                receivedFrom, "body", false);
            Add(plan, (fa ? "مبلغ: " : "Amount: ") +
                AmountFigures(amount, currency, fa), "body",
                true);
            Add(plan, (fa ? "مبلغ به حروف: "
                    : "Amount in words: ") +
                AmountWords(amount, currency, fa), "body",
                false);
            Add(plan, (fa ? "بابت: " : "For: ") + purpose,
                "body", false);
            if (paymentMethod.Length > 0)
                Add(plan, (fa ? "طریقهٔ پرداخت: "
                        : "Payment method: ") + paymentMethod,
                    "body", false);
            if (balancePresent)
                Add(plan, (fa ? "باقی‌مانده: " : "Balance: ") +
                    AmountFigures(balance, currency, fa),
                    "body", false);
            foreach (string paragraph in body)
                Add(plan, paragraph, "body", false);
            if (phone.Length > 0)
                Add(plan, (fa ? "تلفون: " : "Phone: ") + phone,
                    "body", false);
            Add(plan, (fa ? "گیرنده: " : "Received by: ") +
                receivedBy, "body", false);
            Add(plan, fa
                    ? "امضا و مهر: [امضا و مهر]"
                    : "Signature and stamp: " +
                      "[Signature and stamp]", "body", false);
            if (!plan.Placeholders.Contains(fa
                    ? "[امضا و مهر]" : "[Signature and stamp]"))
                plan.Placeholders.Add(fa ? "[امضا و مهر]"
                    : "[Signature and stamp]");
            CheckParagraphBudget(plan);
            return plan;
        }

        /// <summary>ضمانت‌نامه (guarantee letter): سربرگ,
        /// تاریخ, به مقام/اداره, مشخصات ضامن (نام/ولد/تلفون),
        /// مشخصات شخص مورد ضمانت, موضوع, متن ضمانت exactly
        /// as the user states it, مبلغ ضمانت only with its
        /// currency, مدت اعتبار, امضا و اثر انگشت ضامن,
        /// شاهدان. The obligation comes only from the user —
        /// OMNIX adds no liability of its own; ختم اعتبار
        /// never before the نامه date, an amount without
        /// افغانی/دالر and a fake phone refuse. Missing
        /// ضامن/شخص/اعتبار/شاهدان stay listed placeholders.
        /// Distinct from تعهدنامه (one's own undertaking) and
        /// قرارداد (a two-party agreement).</summary>
        public static WordTemplatePlan PlanGuarantee(JObject a)
        {
            RequireKnownKeys(a, "document.template_guarantee",
                "language", "organization", "to", "guarantor",
                "guarantorFather", "person", "personFather",
                "subject", "obligation", "amount", "currency",
                "body", "date", "validUntil", "witnesses",
                "phone", "attachments");
            bool fa = Persian(a);
            var plan = new WordTemplatePlan
            { CapabilityId = "document.template_guarantee",
              Persian = fa };
            string obligation = CleanField(S(a, "obligation"),
                "obligation", 2000, true);
            bool amountPresent;
            decimal amount = TemplateAmount(a, "amount",
                false, out amountPresent);
            string currency = TemplateCurrency(a);
            if (amountPresent && currency.Length == 0)
                throw new ArgumentException(
                    "currency must state AFN (افغانی) or USD " +
                    "(دالر) beside the guarantee amount; a " +
                    "bare amount is ambiguous.");
            if (!amountPresent && currency.Length > 0)
                throw new ArgumentException(
                    "amount must state the guarantee amount " +
                    "beside its currency, or omit both.");
            if (amountPresent)
                RequireAmountShape(amount, currency, "amount");
            var body = TextParagraphs(a, "body");
            string date = OrPlaceholder(plan,
                ValidateTemplateDate(S(a, "date"), "date"),
                fa ? "[تاریخ جلالی]" : "[Date]");
            string validUntil = ValidateTemplateDate(
                S(a, "validUntil"), "validUntil");
            int? span = TemplateDateSpanDays(
                S(a, "date"), S(a, "validUntil"));
            if (span.HasValue && span.Value < 0)
                throw new ArgumentException(
                    "validUntil (ختم اعتبار ضمانت) must not be " +
                    "before date; got validUntil '" +
                    S(a, "validUntil").Trim() + "' and date '" +
                    S(a, "date").Trim() + "'.");
            string organization = CleanField(
                S(a, "organization"), "organization",
                MaxFieldChars, false);
            string to = CleanField(S(a, "to"), "to",
                MaxFieldChars, false);
            string guarantor = OrPlaceholder(plan,
                CleanField(S(a, "guarantor"), "guarantor",
                    MaxFieldChars, false),
                fa ? "[نام ضامن]" : "[Guarantor name]");
            string guarantorFather = CleanField(
                S(a, "guarantorFather"), "guarantorFather",
                MaxFieldChars, false);
            string person = OrPlaceholder(plan,
                CleanField(S(a, "person"), "person",
                    MaxFieldChars, false),
                fa ? "[نام شخص مورد ضمانت]"
                   : "[Person guaranteed]");
            string personFather = CleanField(
                S(a, "personFather"), "personFather",
                MaxFieldChars, false);
            string subject = OrPlaceholder(plan,
                CleanField(S(a, "subject"), "subject",
                    MaxFieldChars, false),
                fa ? "[موضوع ضمانت]" : "[Subject of guarantee]");
            string phone = TemplatePhone(a);
            var witnesses = StringList(a, "witnesses",
                MaxFieldChars);

            if (organization.Length > 0)
                Add(plan, organization, "title", true);
            Add(plan, fa ? "ضمانت‌نامه" : "Guarantee Letter",
                organization.Length > 0 ? "heading" : "title",
                true);
            Add(plan, (fa ? "تاریخ: " : "Date: ") + date,
                "body", false);
            if (to.Length > 0)
                Add(plan, (fa ? "به مقام: " : "To: ") + to,
                    "body", false);
            Add(plan, (fa ? "موضوع: " : "Subject: ") + subject,
                "body", true);
            Add(plan, fa ? "مشخصات ضامن:"
                    : "Guarantor details:", "heading", true);
            Add(plan, (fa ? "نام ضامن: " : "Guarantor: ") +
                guarantor, "body", false);
            if (guarantorFather.Length > 0)
                Add(plan, (fa ? "ولد: " : "Father's name: ") +
                    guarantorFather, "body", false);
            Add(plan, (fa ? "تلفون ضامن: "
                    : "Guarantor phone: ") +
                OrPlaceholder(plan, phone,
                    fa ? "[نمبر تلفون ضامن]"
                       : "[Guarantor phone]"), "body", false);
            Add(plan, fa ? "شخص مورد ضمانت:"
                    : "Person guaranteed:", "heading", true);
            Add(plan, (fa ? "نام: " : "Name: ") + person,
                "body", false);
            if (personFather.Length > 0)
                Add(plan, (fa ? "ولد: " : "Father's name: ") +
                    personFather, "body", false);
            foreach (string paragraph in body)
                Add(plan, paragraph, "body", false);
            Add(plan, fa
                    ? "اینجانب " + guarantor +
                      " ضمانت می‌نمایم که: " + obligation
                    : "I, " + guarantor +
                      ", guarantee as follows: " + obligation,
                "body", false);
            if (amountPresent)
            {
                Add(plan, (fa ? "مبلغ ضمانت: "
                        : "Guaranteed amount: ") +
                    AmountFigures(amount, currency, fa),
                    "body", true);
                Add(plan, (fa ? "مبلغ به حروف: "
                        : "Amount in words: ") +
                    AmountWords(amount, currency, fa),
                    "body", false);
            }
            Add(plan, (fa ? "مدت اعتبار ضمانت تا: "
                    : "This guarantee is valid until: ") +
                OrPlaceholder(plan, validUntil,
                    fa ? "[تاریخ ختم اعتبار]"
                       : "[Valid until]"), "body", false);
            Add(plan, guarantor, "body", false);
            Add(plan, fa
                    ? "امضا و اثر انگشت ضامن: " +
                      "[امضا و اثر انگشت]، تاریخ: " + date
                    : "Guarantor signature and fingerprint: " +
                      "[Signature and fingerprint], date: " +
                      date, "body", false);
            if (!plan.Placeholders.Contains(fa
                    ? "[امضا و اثر انگشت]"
                    : "[Signature and fingerprint]"))
                plan.Placeholders.Add(fa
                    ? "[امضا و اثر انگشت]"
                    : "[Signature and fingerprint]");
            Add(plan, fa ? "شاهدان:" : "Witnesses:", "heading",
                true);
            if (witnesses.Count == 0)
                Add(plan, OrPlaceholder(plan, "",
                    fa ? "[نام و امضای شاهدان]"
                       : "[Witness names and signatures]"),
                    "body", false);
            for (int i = 0; i < witnesses.Count; i++)
                Add(plan, Number(i + 1, fa) + ". " +
                    witnesses[i], "body", false);
            var attachments = StringList(a, "attachments",
                MaxFieldChars);
            if (attachments.Count > 0)
            {
                Add(plan, fa ? "ضمایم:" : "Attachments:",
                    "heading", true);
                for (int i = 0; i < attachments.Count; i++)
                    Add(plan, Number(i + 1, fa) + ". " +
                        attachments[i], "body", false);
            }
            CheckParagraphBudget(plan);
            return plan;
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
                case "document.template_cv": return PlanCv(a);
                case "document.template_inquiry": return PlanInquiry(a);
                case "document.template_proposal": return PlanProposal(a);
                case "document.template_certificate": return PlanCertificate(a);
                case "document.template_contract": return PlanContract(a);
                case "document.template_petition": return PlanPetition(a);
                case "document.template_introduction":
                    return PlanIntroduction(a);
                case "document.template_leave":
                    return PlanLeave(a);
                case "document.template_invitation":
                    return PlanInvitation(a);
                case "document.template_notice":
                    return PlanNotice(a);
                case "document.template_resignation":
                    return PlanResignation(a);
                case "document.template_job_application":
                    return PlanJobApplication(a);
                case "document.template_commitment":
                    return PlanCommitment(a);
                case "document.template_receipt":
                    return PlanReceipt(a);
                case "document.template_guarantee":
                    return PlanGuarantee(a);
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
            var token = TokenCI(a, key);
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
                case "document.template_cv":
                case "document.template_inquiry":
                case "document.template_proposal":
                case "document.template_certificate":
                case "document.template_contract":
                case "document.template_petition":
                case "document.template_introduction":
                case "document.template_leave":
                case "document.template_invitation":
                case "document.template_notice":
                case "document.template_resignation":
                case "document.template_job_application":
                case "document.template_commitment":
                case "document.template_receipt":
                case "document.template_guarantee":
                {
                    var plan = PlanTemplate(id, a);
                    string preview = "Append a " +
                        (plan.Persian ? "Dari/Persian RTL" : "English LTR") +
                        (id.EndsWith("letter", StringComparison.Ordinal)
                            ? " Afghan official letter (مکتوب رسمی)"
                            : id.EndsWith("cv", StringComparison.Ordinal)
                                ? " CV (خلص سوانح)"
                                : id.EndsWith("inquiry",
                                        StringComparison.Ordinal)
                                    ? " official inquiry (استعلام)"
                                    : id.EndsWith("proposal",
                                            StringComparison.Ordinal)
                                        ? " official proposal (پیشنهاد)"
                                        : id.EndsWith("certificate",
                                                StringComparison.Ordinal)
                                            ? " certificate of appreciation (تقدیرنامه)"
                                            : id.EndsWith("contract",
                                                    StringComparison.Ordinal)
                                                ? " contract (قرارداد)"
                                                : id.EndsWith("petition",
                                                        StringComparison.Ordinal)
                                                    ? " petition (عریضه)"
                                                    : id.EndsWith(
                                                            "introduction",
                                                            StringComparison.Ordinal)
                                                        ? " introduction letter (معرفی‌نامه)"
                                                        : id.EndsWith(
                                                                "leave",
                                                                StringComparison.Ordinal)
                                                            ? " leave request (درخواست رخصتی)"
                                                            : id.EndsWith(
                                                                    "invitation",
                                                                    StringComparison.Ordinal)
                                                                ? " invitation (دعوت‌نامه)"
                                                                : id.EndsWith(
                                                                        "notice",
                                                                        StringComparison.Ordinal)
                                                                    ? " official notice (اطلاعیه)"
                                                                    : id.EndsWith(
                                                                            "resignation",
                                                                            StringComparison.Ordinal)
                                                                        ? " resignation letter (استعفانامه)"
                                                                        : id.EndsWith(
                                                                                "job_application",
                                                                                StringComparison.Ordinal)
                                                                            ? " job application (درخواست وظیفه)"
                                                                            : id.EndsWith(
                                                                                    "commitment",
                                                                                    StringComparison.Ordinal)
                                                                                ? " commitment letter (تعهدنامه)"
                                                                                : id.EndsWith(
                                                                                        "receipt",
                                                                                        StringComparison.Ordinal)
                                                                                    ? " money receipt (رسید پول)"
                                                                                    : id.EndsWith(
                                                                                            "guarantee",
                                                                                            StringComparison.Ordinal)
                                                                                        ? " guarantee letter (ضمانت‌نامه)"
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
