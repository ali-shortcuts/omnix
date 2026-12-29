using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Afghan database template pack. Templates are DatabaseSpec JSON data files;
    /// the model only picks a template and fills parameters (organization name,
    /// title, sample data on/off) — code builds the whole system deterministically.
    /// </summary>
    public static class DatabaseTemplates
    {
        public static readonly string[] Names =
        {
            "school", "clinic", "attendance_payroll", "shop",
            // Afghan domain pack (AfghanTemplates.cs, code-embedded):
            "fuel_station", "gold_shop", "grocery", "pharmacy",
            "mobile_shop", "restaurant",
            // Government office family (compose-based):
            "gov_payroll", "correspondence", "warehouse"
        };

        public static bool IsTemplate(string name)
        {
            return name != null && Names.Contains(name.Trim().ToLowerInvariant());
        }

        /// <summary>
        /// Loads a template spec and applies model-supplied parameters:
        /// {organization, title, sampleData, capacity, language}.
        /// reader is injectable for tests; default reads embedded resources.
        /// </summary>
        public static DatabaseSpec Load(string name, JObject parameters, out List<string> errors,
            Func<string, string> reader = null)
        {
            errors = new List<string>();
            // Weak-model-proof: Dari terms, transliterations and English
            // synonyms resolve deterministically (تانگ تیل / tang_tel /
            // "fuel station" -> fuel_station) before any error is returned.
            string key = AfghanIntent.ResolveTemplateName(name);
            if (key == null)
            {
                var detected = AfghanIntent.Detect(name);
                string hint = detected.IsKnownDomain
                    ? " \"" + name + "\" is " + detected.DomainFa +
                      ", which has no template yet; use template \"" +
                      (detected.FallbackTemplate ?? "shop") +
                      "\" or a custom spec with Dari headings."
                    : "";
                errors.Add("unknown template \"" + name + "\". Available templates: " +
                           string.Join(", ", Names) + "." + hint +
                           " Or send a custom {\"spec\":{...}}.");
                return null;
            }
            string json;
            if (!AfghanTemplates.TryGet(key, out json))
            {
                try { json = (reader ?? ReadEmbedded)("db_" + key + ".json"); }
                catch (Exception ex)
                {
                    errors.Add("template '" + key + "' could not be loaded: " + ex.Message);
                    return null;
                }
            }

            JObject root;
            try { root = JObject.Parse(json ?? ""); }
            catch (Exception ex)
            {
                errors.Add("template '" + key + "' could not be loaded: " + ex.Message);
                return null;
            }
            parameters = parameters ?? new JObject();
            // A mistyped parameter was silently dropped ("organzation"
            // lost the org name, "sampledata" kept sample rows).
            // "template" rides along in the tool args and is known.
            foreach (var prop in parameters.Properties())
            {
                if (prop.Name == "template" ||
                    prop.Name == "organization" ||
                    prop.Name == "title" ||
                    prop.Name == "sampleData" ||
                    prop.Name == "capacity" ||
                    prop.Name == "language") continue;
                errors.Add("unknown template parameter \"" + prop.Name +
                    "\" (it would be ignored). Fix: use one of: " +
                    "organization, title, sampleData, capacity, language.");
            }
            if (errors.Count > 0) return null;
            if (parameters["organization"] != null &&
                parameters["organization"].Type != JTokenType.String &&
                parameters["organization"].Type != JTokenType.Null)
            {
                errors.Add("organization must be a JSON string. Fix: e.g. \"organization\":\"مکتب نور\".");
                return null;
            }
            // Overrides first, so a model-supplied title carrying the
            // {organization} placeholder is substituted (or blanked)
            // exactly like the template's own title below.
            foreach (string overrideKey in new[] { "title", "sampleData", "capacity" })
                if (parameters[overrideKey] != null &&
                    parameters[overrideKey].Type != JTokenType.Null)
                    root[overrideKey] = parameters[overrideKey].DeepClone();
            string organization = (string)parameters["organization"];
            if (!string.IsNullOrWhiteSpace(organization))
            {
                // Bidi overrides/isolates and lone surrogates are
                // format characters, not control chars: they passed
                // here and surfaced as a "title" spec error the
                // model could not act on (it never sent a title).
                // An organization literally containing the
                // placeholder left "{organization}" visible in the
                // built title. Name organization in both errors.
                if (organization.Length > 80 ||
                    DatabaseSpecParser.HasUnsafeText(organization))
                {
                    errors.Add("organization must be at most 80 characters of plain text (no control or bidi-override characters). Fix: e.g. \"organization\":\"مکتب نور\".");
                    return null;
                }
                if (organization.Contains("{organization}"))
                {
                    errors.Add("organization must be the organization's name, not the {organization} placeholder. Fix: e.g. \"organization\":\"مکتب نور\".");
                    return null;
                }
                foreach (var value in root.Descendants().OfType<JValue>()
                             .Where(v => v.Type == JTokenType.String).ToList())
                    value.Value = ((string)value).Replace("{organization}", organization.Trim());
            }
            else
            {
                foreach (var value in root.Descendants().OfType<JValue>()
                             .Where(v => v.Type == JTokenType.String && ((string)v).Contains("{organization}")).ToList())
                {
                    // Collapse every run of spaces the removed
                    // placeholder leaves ("گزارش  {organization}  سالانه"
                    // kept a double space after one Replace pass).
                    string cleaned = ((string)value)
                        .Replace("{organization}", "");
                    while (cleaned.Contains("  "))
                        cleaned = cleaned.Replace("  ", " ");
                    value.Value = cleaned.Trim(' ', '—', '-');
                }
            }
            // Templates are Dari systems; language:"en" only flipped the
            // province drop-down to English and failed sample validation
            // with confusing errors. Name the real fix instead. The fa
            // spellings the spec parser accepts for a custom spec
            // (fa-IR, Persian, Dari, دری, فارسی) are the same language
            // here, not an error; a non-string language (weak models
            // send objects/arrays) must be a repair error, never a throw
            // from the (string) cast.
            var languageToken = parameters["language"];
            if (languageToken != null &&
                languageToken.Type != JTokenType.String &&
                languageToken.Type != JTokenType.Null)
            {
                errors.Add("language must be a JSON string. Fix: omit " +
                           "language or use \"fa\" for templates.");
                return null;
            }
            string language = languageToken == null
                ? null : (string)languageToken;
            if (language != null && !IsDariLanguage(language))
            {
                errors.Add("template '" + key + "' is a Dari (fa) system; " +
                           "language \"" + language + "\" is not supported for " +
                           "templates. Fix: omit language or use \"fa\"; for an " +
                           "English system send a custom spec with language \"en\".");
                return null;
            }

            return DatabaseSpecParser.Parse(root, errors);
        }

        // Same fa spellings LanguageTag (UI) and
        // DatabaseSpecParser.NormalizeLanguage accept: prs/per/farsi
        // were Persian in the UI but rejected here.
        private static bool IsDariLanguage(string value)
        {
            string v = (value ?? "").Trim().ToLowerInvariant();
            return Localization.LanguageTag.IsPersian(v) ||
                   v == "دری" || v == "فارسی";
        }

        private static string ReadEmbedded(string fileName)
        {
            using (var stream = typeof(DatabaseTemplates).Assembly
                       .GetManifestResourceStream("OMNIX.Agent." + fileName))
            {
                if (stream == null) throw new InvalidOperationException("Missing template resource: " + fileName);
                using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
            }
        }

        /// <summary>
        /// Short, strict model-facing contract for build_database. Replaces the
        /// hand-computed create_data_table instructions for database requests.
        /// </summary>
        private static string _promptSection;
        private static readonly object PromptSectionGate = new object();

        public static string PromptSection()
        {
            // Static contract text; rebuilt (with the Afghan
            // template list) on every gateway round before round 16.
            lock (PromptSectionGate)
            {
                if (_promptSection != null) return _promptSection;
                _promptSection = BuildPromptSection();
                return _promptSection;
            }
        }

        private static string BuildPromptSection()
        {
            return
"DATABASE BUILDS (Excel): when the user asks to build a database/system (دیتابیس بساز, school/clinic/shop/payroll/attendance records, multi-sheet system), call build_database ONCE. Do NOT submit_execution_plan first and do NOT hand-build sheets with create_data_table; OMNIX validates, compiles and executes the whole build in visible stages after one user confirmation.\n" +
"COMPOSE ANY DATABASE: OMNIX is not limited to templates. For ANY domain the user asks (library, workshop, clinic appointments, beekeeping, anything), decompose it into primitives — actors, things, transactions, money, time, status — and send Option B spec with entities/fields/relations (lookup), formula fields, totals and summary; code validates deterministically and generates every sheet, reference, formula and total. Never force a request into a shop/fuel/school template it does not match, and never invent columns the user did not imply.\n" +
"Option A, template (exact match only, no custom columns/relations): {\"template\":\"<name>\",\"organization\":\"<name if the user gave one>\",\"sampleData\":true}. Templates are starting hints that already contain correct Dari sheets, fields, units, formulas, drop-downs, قرض/باقی‌مانده tracking and a summary; use one only when the user's words name exactly that domain: " + AfghanIntent.TemplatePromptList() + ". Dari or transliterated names (تانگ تیل, tang tel) are also accepted and resolved by code. If the user adds custom columns, entities or relations, send a spec (Option B) instead — the spec drives, the template only fills gaps.\n" +
"AFGHAN TERMS (mandatory): fuel station is تانگ تیل, NEVER بنزین فروشی or پمپ بنزین; petrol is پترول, pharmacy is دواخانه (not داروخانه), restaurant is رستورانت (not رستوران). Money is افغانی (AFN), dates Jalali (1403/07/15), phones 07xx, units in headings (لیتر، گرام، کیلو، سیر). Never invent prices/rates: sample amounts are labelled نمونه placeholders the user replaces; if the user gave real prices use exactly those. Gold: price = net weight (گرام, after وزن سنگ) x rate for that عیار + اجرت ساخت; never multiply by purity again.\n" +
"Option B, composed spec (any domain): {\"spec\":{\"title\":\"دیتابیس ...\",\"language\":\"fa\",\"capacity\":200,\"entities\":[{\"key\":\"students\",\"sheet\":\"شاگردان\",\"title\":\"فهرست شاگردان\",\"fields\":[{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true},{\"key\":\"fee\",\"label\":\"فیس (افغانی)\",\"type\":\"money\",\"total\":true},{\"key\":\"paid\",\"label\":\"پرداخت‌شده (افغانی)\",\"type\":\"money\",\"total\":true},{\"key\":\"balance\",\"label\":\"باقی‌مانده (افغانی)\",\"type\":\"formula\",\"formula\":\"{fee}-{paid}\",\"total\":true}],\"rows\":[{\"name\":\"احمد (نمونه)\",\"fee\":12000,\"paid\":8000}]}]}}\n" +
"Field types: id (auto, may omit), text, number, money (AFN), date (yyyy-mm-dd), jalali-date (1403/07/15), phone, choice ({\"choices\":[\"حاضر\",\"غایب\"]} or {\"choices\":\"provinces\"} for the 34 Afghan provinces), lookup ({\"lookup\":{\"entity\":\"classes\",\"field\":\"name\"}} = drop-down from another table), formula (arithmetic over {fieldKey} placeholders ONLY — never Excel functions or cell addresses; code generates references). A number/money/text field may add {\"autoFrom\":{\"entity\":\"products\",\"matchField\":\"name\",\"valueField\":\"sell_price\"}} to auto-pull a LIVE display value via the entity's lookup field — but a live money pull must never feed a total/balance/summary (code rejects it: changing the catalogue price would rewrite past sales). For a sale/purchase/fee/payroll rate use {\"snapshotFrom\":{\"entity\":\"products\",\"matchField\":\"name\",\"valueField\":\"sell_price\"}} on the money field labelled نرخ ثابت هر فروش (افغانی) (English: Fixed rate for this sale (AFN)): each row stores its own rate, totals read that snapshot, and code inserts a نرخ فعلی / Current rate helper column defaulting new rows to today's price. AFN/USD stay separated: a sheet mixing افغانی/دالر heads typed نرخ ثابت columns (افغانی/دالر) / (AFN/USD) and totals split per currency; snapshotFrom belongs on a single-currency sheet (one catalogue price cannot default both currencies). When the same item exists in several units (برنج سیر/کیلو), add \"alsoMatchField\":\"unit\",\"alsoSelfField\":\"unit\" to snapshotFrom/autoFrom so the rate matches name AND unit. When a third dimension separates catalogue rows (pharmacy batch: same medicine+unit, different batch/price/expiry), also add \"also2MatchField\":\"batch\",\"also2SelfField\":\"batch\" so the rate matches name AND unit AND batch. Stock (موجودی) is NEVER typed: use opening_stock plus a formula field with {\"aggregate\":{\"baseField\":\"opening_stock\",\"selfMatchField\":\"name\",\"terms\":[{\"entity\":\"purchases\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":1,\"excludeField\":\"status\",\"excludeValues\":[\"لغو\",\"برگشتی\"]},{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1,\"excludeField\":\"status\",\"excludeValues\":[\"لغو\",\"برگشتی\"]}]}} so sales/purchases move stock and cancelled/returned sale AND purchase rows (حالت = لغو/برگشتی; give purchases a status choice too) never count. A sheet mixing افغانی/دالر (واحد پول choice) heads money columns (افغانی/دالر), never (افغانی) alone. Keys are lowercase ASCII snake_case; sheet names and labels are Persian (or English when language:\"en\"). Sample rows are objects keyed by field key, 3-5 per entity, clearly examples; omit computed fields from rows. Summary metrics are automatic (counts + total:true sums) unless you send \"summary\":{\"metrics\":[{\"label\":\"...\",\"entity\":\"students\",\"field\":\"fee\",\"aggregate\":\"sum|count|average\"}]}.\n" +
"If build_database returns SPEC ERRORS, fix exactly what each error says and call it again (at most 3 attempts). Never fall back to hand-built create_data_table sheets for a database request. After success, report the sheets created from the tool result and quote its exact sheet/range citations (e.g. «شاگردان» A4:G5) so the user can find everything; never invent a cell address, and do not claim values you did not read back.";
        }
    }
}
