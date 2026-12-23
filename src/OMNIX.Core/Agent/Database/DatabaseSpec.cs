using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Compact database specification the model fills in instead of hand-emitting
    /// huge create_data_table JSON with self-computed formula references.
    /// Deterministic code validates it (with repair hints the model can act on)
    /// and DatabaseCompiler turns it into an ordered, verified execution plan.
    /// Pure logic: no Office dependency, unit-testable on any platform.
    /// </summary>
    public sealed class DatabaseSpec
    {
        public string Kind = "custom";
        public string Title = "";
        public string Language = "fa";          // "fa" | "en" (English + Persian only)
        public bool Rtl = true;
        public int Capacity = 200;              // formatted/validated blank rows per sheet
        public bool SampleData = true;
        public List<DbEntity> Entities = new List<DbEntity>();
        public DbSummary Summary;

        public bool IsPersian { get { return Language != "en"; } }
        public DbEntity Entity(string key)
        {
            if (Entities == null) return null;
            return Entities.FirstOrDefault(e => e != null &&
                string.Equals(e.Key, key, StringComparison.Ordinal));
        }
    }

    public sealed class DbEntity
    {
        public string Key = "";
        public string Sheet = "";
        public string Title = "";
        public string Primitive;       // composition digit this entity came from
        public List<DbField> Fields = new List<DbField>();
        public List<JObject> Rows = new List<JObject>();

        public DbField Field(string key)
        {
            if (Fields == null) return null;
            return Fields.FirstOrDefault(f => f != null &&
                string.Equals(f.Key, key, StringComparison.Ordinal));
        }
        public int FieldIndex(string key)
        {
            if (Fields == null) return -1;
            for (int i = 0; i < Fields.Count; i++)
                if (Fields[i] != null && string.Equals(Fields[i].Key, key, StringComparison.Ordinal)) return i;
            return -1;
        }
    }

    public sealed class DbField
    {
        public string Key = "";
        public string Label = "";
        public string Type = "text";   // id|text|number|money|date|jalali-date|phone|choice|lookup|formula
        public bool Required;
        public bool Total;
        public List<string> Choices;   // null unless choice; "provinces" resolved at parse time
        public bool ChoicesAreProvinces;
        public string LookupEntity;    // lookup: target entity key
        public string LookupPrimitive; // lookup: target primitive id (resolved in Normalize)
        public string[] LookupPrimitiveAlternatives; // fallback digits, e.g. attendance -> employee|gov_employee
        public string LookupField;     // lookup: target field key whose values are offered
        public string Formula;         // formula: arithmetic over {fieldKey} placeholders
        public string AutoFromEntity;  // autoFrom: live INDEX/MATCH pull (display only for money)
        public string AutoFromMatchField;
        public string AutoFromValueField;
        // snapshotFrom (نرخ ثابت هر فروش): this field is a stored per-row
        // input, never a formula. Code inserts a live "<key>_current"
        // helper column (نرخ فعلی) beside it so a NEW row defaults to the
        // catalogue's current price, while totals read only this stored
        // snapshot — changing the item price later can never rewrite a
        // past sale's total/balance. Sample rows that omit the snapshot
        // are filled once, at build time, from the current catalogue value.
        public string SnapshotFromEntity;
        public string SnapshotFromMatchField;
        public string SnapshotFromValueField;
        public string SnapshotCurrentLabel; // helper heading; derived when omitted
        public string SnapshotPrimitive;    // primitive target id (resolved in Normalize)
        public bool IsSnapshotHelper;       // the inserted live نرخ فعلی column
        // aggregate: derived cross-sheet total, e.g. stock =
        // opening_stock + SUMIF(purchases) - SUMIF(sales). Code generates
        // SUMIFS/COUNTIFS; the model never writes references. This is how
        // موجودی stays derived (Odoo/QuickBooks stock-move pattern)
        // instead of a typed number that sales never decrement.
        public string AggregateBaseField;   // same-row base, e.g. opening_stock
        public string AggregateSelfMatchField; // same-row key matched in terms
        public List<AggregateTerm> AggregateTerms;
        public bool AggregateOptional; // primitive-sourced: downgrade if movements absent

        public bool IsNumeric
        {
            get { return Type == "number" || Type == "money" || Type == "formula" || Type == "id"; }
        }
        public bool IsComputed
        {
            get { return Type == "id" || Type == "formula" || AutoFromEntity != null; }
        }
        /// <summary>Stored نرخ ثابت هر فروش input (not computed).</summary>
        public bool IsSnapshot
        {
            get { return SnapshotFromEntity != null || SnapshotPrimitive != null; }
        }
        public bool IsAggregate
        {
            get { return AggregateTerms != null && AggregateTerms.Count > 0; }
        }
    }

    /// <summary>One signed SUMIFS/COUNTIFS term of an aggregate field.</summary>
    public sealed class AggregateTerm
    {
        public string Entity;        // movement entity, e.g. sales
        public string MatchField;    // field there matching the self key
        public string ValueField;    // numeric field to sum; null = count rows
        public int Sign = -1;        // +1 in, -1 out
        public string ExcludeField;  // e.g. status
        public string[] ExcludeValues; // e.g. لغو / برگشتی never move stock
        // Resolved by AccountingSemantics.ResolveAggregateMoney from
        // the target field's real type; null until resolved (manual
        // specs), when name tokens are only a fallback guess.
        public bool? ValueIsMoney;
    }

    /// <summary>
    /// Accounting semantics shared by totals rows and summary metrics:
    /// cancelled/returned/rejected rows never enter money totals, and
    /// افغانی/دالر amounts are never summed together (payment primitive
    /// rule). Detection is structural: a status/state choice containing
    /// a cancelled-like value, a currency choice with currency values.
    /// </summary>
    public static class AccountingSemantics
    {
        private static readonly string[] ExcludedValues =
        {
            "لغو", "لغوشده", "لغو‌شده", "برگشتی", "رد", "رد‌شده",
            "فسخ‌شده", "مرجوعی", "حذف‌شده",
            "cancelled", "canceled", "returned", "rejected", "void", "deleted"
        };
        private static readonly string[] CurrencyValues =
            { "افغانی", "دالر", "کلدار", "afn", "usd", "pkr" };
        private static readonly HashSet<string> MoneyValueTokens =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "amount", "paid", "payment", "payments", "total",
                "balance", "price", "cost", "fee", "salary", "debt",
                "credit", "advance", "rent", "wage", "wages",
                "received", "cash", "income", "due", "collected"
            };

        // Quantity tokens veto the name guess: total_qty/total_weight
        // are stock, not money, whatever "total" suggests.
        private static readonly HashSet<string> QuantityValueTokens =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "qty", "quantity", "weight", "count", "litre", "liter",
                "litres", "liters", "gram", "grams", "unit", "units"
            };

        // Folded comparison (Arabic ي/ك, ZWNJ vs space, tatweel):
        // exact matching let افغاني+دالر escape currency detection
        // (AFN+USD summed together) and برگشتي / لغو شده rows enter
        // every total, while the rest of the parser canonicalises
        // those spellings via FoldKey.
        private static string Fold(string text)
        {
            return DatabaseSpecParser.FoldKey(text ?? "");
        }

        private static bool FoldEquals(string a, string b)
        {
            return DatabaseSpecParser.FoldKey(a ?? "") ==
                   DatabaseSpecParser.FoldKey(b ?? "");
        }

        /// <summary>Excluded (cancelled-like) choices of one field, or empty.</summary>
        public static string[] ExcludedValuesFor(DbField field)
        {
            if (field == null || field.Type != "choice" || field.Choices == null)
                return new string[0];
            return field.Choices
                .Where(c => ExcludedValues.Any(v => FoldEquals(c, v)))
                .ToArray();
        }

        private static bool IsStatusLike(DbField field)
        {
            return field.Key == "status" || field.Key == "state" ||
                field.Key == "approved" ||
                Fold(field.Label ?? "").Contains("حالت") ||
                Fold(field.Label ?? "").Contains("وضعیت") ||
                Fold(field.Label ?? "").Contains("اجراات");
        }

        /// <summary>ALL status fields + their excluded values. An entity can
        /// carry two (حالت فروش لغو + حالت ثبت حذف‌شده soft-delete); honouring
        /// only the first let soft-deleted rows back into every total.</summary>
        public static List<KeyValuePair<DbField, string[]>> ExcludedStatusFields(
            DbEntity entity)
        {
            var result = new List<KeyValuePair<DbField, string[]>>();
            if (entity == null || entity.Fields == null) return result;
            foreach (var field in entity.Fields)
            {
                if (!IsStatusLike(field)) continue;
                var found = ExcludedValuesFor(field);
                if (found.Length > 0)
                    result.Add(new KeyValuePair<DbField, string[]>(field, found));
            }
            return result;
        }

        /// <summary>First status field + its excluded values, or null.</summary>
        public static DbField ExcludedStatusField(DbEntity entity, out string[] values)
        {
            var all = ExcludedStatusFields(entity);
            if (all.Count == 0) { values = null; return null; }
            values = all[0].Value;
            return all[0].Key;
        }

        public static bool IsExcludedRow(DbEntity entity, JObject row)
        {
            if (row == null) return false;
            foreach (var pair in ExcludedStatusFields(entity))
            {
                var token = row[pair.Key.Key];
                if (token != null && pair.Value.Any(v =>
                        FoldEquals(token.ToString(), v)))
                    return true;
            }
            return false;
        }

        /// <summary>Currency choice field, or null when single-currency.</summary>
        public static DbField CurrencyField(DbEntity entity)
        {
            if (entity == null || entity.Fields == null) return null;
            foreach (var field in entity.Fields)
            {
                if (field.Type != "choice" || field.Choices == null) continue;
                // Two currency choices ARE a currency field whatever
                // a weak model keyed/labelled it (unit / نوع پول / ارز
                // escaped the old key+label gate and AFN+USD summed).
                // Contained, not whole-string: دالر امریکایی / USD $
                // are still دالر/USD rows.
                int known = field.Choices.Count(c =>
                    CurrencyValues.Any(v =>
                        Fold(c).Contains(Fold(v))));
                if (known >= 2) return field;
            }
            return null;
        }

        public static bool IsMoneyLike(DbField field)
        {
            if (field == null) return false;
            if (field.Type == "money") return true;
            // Folded: «مبلغ (افغاني)» with Arabic ي is still money;
            // exact matching summed it across افغانی/دالر rows.
            string label = Fold(field.Label ?? "");
            return field.IsNumeric &&
                   (label.Contains("افغانی") || label.Contains("دالر") ||
                    label.Contains("کلدار") ||
                    label.IndexOf("AFN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    label.IndexOf("USD", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    label.IndexOf("PKR", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>
        /// Entity-aware money detection: a formula derived from money
        /// fields is money even when its heading names no currency
        /// (باقی‌مانده = {amount_due}-{paid} in a mixed افغانی/دالر sheet
        /// was summed across currencies because the label-only check
        /// missed it). Division formulas are excluded — a ratio/percent/
        /// per-unit rate derived from money is not itself a money total —
        /// as are percent-labelled fields.
        /// </summary>
        public static bool IsMoneyLike(DbEntity entity, DbField field)
        {
            return IsMoneyLike(entity, field,
                new HashSet<string>(StringComparer.Ordinal));
        }

        private static bool IsMoneyLike(DbEntity entity, DbField field,
            HashSet<string> visiting)
        {
            if (field == null) return false;
            // Explicit money is money even when its label mentions a
            // percent discount (مبلغ با 10% تخفیف was summed across
            // افغانی/دالر); the percent guard below is for derived
            // ratio/percent formulas only.
            if (field.Type == "money") return true;
            string label = Fold(field.Label ?? "");
            // Currency-labelled number/formula stays money even when
            // it mentions a percent discount (مبلغ (افغانی) با 10%
            // تخفیف); the percent veto below is for ratio fields.
            if (IsMoneyLike(field)) return true;
            bool percentLabel = label.Contains("فیصد") ||
                label.Contains("درصد") || label.Contains("%") ||
                label.Contains("\u066A") ||
                label.IndexOf("percent", StringComparison.OrdinalIgnoreCase) >= 0;
            bool moneyWord = label.Contains("مبلغ") ||
                label.Contains("باقی") || label.Contains("قرض") ||
                label.Contains("مجموع") || label.Contains("قیمت");
            if (percentLabel && !moneyWord) return false;
            if (entity == null || field.Type != "formula" ||
                !visiting.Add(field.Key))
                return false;
            // Aggregate money (باقی‌مانده over payments.amount) has no
            // {placeholder} formula to traverse: a money base field or
            // a money-named movement value field makes it money, so
            // totals split per currency like {due}-{paid} does.
            // Stock over qty/count terms stays non-money.
            if (field.IsAggregate)
            {
                try
                {
                    if (field.AggregateBaseField != null &&
                        IsMoneyLike(entity,
                            entity.Field(field.AggregateBaseField), visiting))
                        return true;
                    // Real target type wins over name guessing:
                    // total_qty stock was money (split + ROUNDed),
                    // payments.received money was not (AFN+USD summed).
                    if (field.AggregateTerms.Any(t =>
                            t.ValueIsMoney == true))
                        return true;
                    var valueTerms = field.AggregateTerms
                        .Where(t => t.ValueField != null).ToList();
                    if (valueTerms.Count > 0 && valueTerms.All(t =>
                            t.ValueIsMoney.HasValue))
                        return false;
                    return valueTerms.Any(t =>
                        !t.ValueField.Split('_')
                            .Any(QuantityValueTokens.Contains) &&
                        t.ValueField.Split('_')
                            .Any(MoneyValueTokens.Contains));
                }
                finally { visiting.Remove(field.Key); }
            }
            // Division by a field is a ratio/rate ({profit}/{sales},
            // {total}/{qty}) unless the label says money amount
            // (سهم هر نفر); division by a constant ({total}/3) is a
            // money share and stays money.
            if (string.IsNullOrWhiteSpace(field.Formula) ||
                (field.Formula.Contains("/{") && !moneyWord &&
                 !label.Contains("سهم")))
            {
                visiting.Remove(field.Key);
                return false;
            }
            try
            {
                return Regex.Matches(field.Formula, @"\{([a-z][a-z0-9_]*)\}")
                    .Cast<Match>().Select(m => m.Groups[1].Value).Distinct()
                    .Any(key => IsMoneyLike(entity, entity.Field(key), visiting));
            }
            finally { visiting.Remove(field.Key); }
        }

        /// <summary>Resolve each aggregate term's money-ness from the
        /// target field's real type (fixpoint for chained aggregates),
        /// so IsMoneyLike never has to guess from the field name when
        /// the spec is known. Idempotent; called by parser + compiler.</summary>
        public static void ResolveAggregateMoney(DatabaseSpec spec)
        {
            if (spec == null || spec.Entities == null) return;
            for (int pass = 0; pass < 4; pass++)
                foreach (var entity in spec.Entities)
                {
                    if (entity == null || entity.Fields == null) continue;
                    foreach (var field in entity.Fields)
                    {
                        if (field == null || !field.IsAggregate ||
                            field.AggregateTerms == null) continue;
                        foreach (var term in field.AggregateTerms)
                        {
                            if (term.ValueField == null) continue;
                            var target = spec.Entity(term.Entity ?? "");
                            var targetField = target == null ? null
                                : target.Field(term.ValueField);
                            term.ValueIsMoney = targetField != null &&
                                IsMoneyLike(target, targetField);
                        }
                    }
                }
        }

        /// <summary>
        /// Stored-value rounding for a computed money field, matching its
        /// display format (AFN/PKR whole units, USD cents, mixed-currency
        /// cents so دالر survives). Display formatting alone does not
        /// round: qty 2.5 × rate 333 stored 832.5, displayed 833, and two
        /// such lines displayed 833+833 over a 1665 total. Null when the
        /// field is not computed money, or divides (unit rates/ratios
        /// keep full precision).
        /// </summary>
        public static int? MoneyDecimals(DbEntity entity, DbField field)
        {
            if (field == null || field.Type != "formula" ||
                !IsMoneyLike(entity, field)) return null;
            string label = Fold(field.Label ?? "");
            if (field.Type == "formula" && !field.IsAggregate &&
                (field.Formula ?? "").Contains("/") &&
                (label.Contains("فیصد") || label.Contains("درصد") ||
                 label.Contains("%") || label.Contains("نرخ") ||
                 label.Contains("rate") || label.Contains("ratio") ||
                 label.Contains("فی واحد") || label.Contains("per ")))
                // Rate/ratio/percent division keeps full precision;
                // a money share ({total}/3, سهم (افغانی)) is a money
                // amount and rounds like any other money formula.
                return null;
            bool afn = label.Contains("افغانی") ||
                label.IndexOf("AFN", StringComparison.OrdinalIgnoreCase) >= 0;
            bool usd = label.Contains("دالر") ||
                label.IndexOf("USD", StringComparison.OrdinalIgnoreCase) >= 0;
            if (usd && !afn) return 2;
            if (afn && usd) return 2;
            if (CurrencyField(entity) != null) return 2;
            return 0;
        }

        /// <summary>Excel ROUND (half away from zero) for expected values.</summary>
        public static double RoundMoney(DbEntity entity, DbField field, double value)
        {
            int? decimals = MoneyDecimals(entity, field);
            return decimals == null ? value
                : Math.Round(value, decimals.Value, MidpointRounding.AwayFromZero);
        }
    }

    public sealed class DbSummary
    {
        public string Sheet;
        public string Title;
        public List<DbMetric> Metrics = new List<DbMetric>();
    }

    public sealed class DbMetric
    {
        public string Label = "";
        public string Entity = "";
        public string Field;           // null for count; criteria field for countif/sumif
        public string SumField;        // sumif only: field to sum
        public string Criteria;        // countif/sumif literal, e.g. حاضر
        public string Aggregate = "count"; // count|sum|average|countif|sumif
    }

    public static class DatabaseSpecParser
    {
        public const int MaxEntities = 8;
        public const int MaxFields = 16;
        public const int MaxSampleRows = 20;
        public const int MaxSpecChars = 60000;
        // Robustness caps (fuzz round): every unbounded collection/string a
        // weak or hostile model can emit is bounded before it is walked, so
        // validation cost and the repair-hint reply stay small and a spec
        // that passes here cannot die mid-build on an Excel cell limit.
        public const int MaxMetrics = 40;
        public const int MaxChoices = 60;
        public const int MaxFormulaChars = 500;
        public const int MaxSampleTextChars = 500; // ExcelTableBuilder cell cap
        public const int MaxErrors = 50;

        private static readonly string[] Types =
            { "id", "text", "number", "money", "date", "jalali-date", "phone", "choice", "lookup", "formula" };
        private static readonly Regex KeyRegex = new Regex(@"^[a-z][a-z0-9_]{0,39}$", RegexOptions.Compiled);
        private static readonly Regex PlaceholderRegex = new Regex(@"\{([a-z][a-z0-9_]*)\}", RegexOptions.Compiled);

        /// <summary>
        /// Parses and validates. Returns null spec when errors exist; every error is a
        /// precise repair hint ("entities[1].fields[2]: ... fix: ...") so a weak model
        /// can correct the spec in one retry instead of guessing.
        /// </summary>
        public static DatabaseSpec Parse(string json, out List<string> errors)
        {
            errors = new List<string>();
            if (string.IsNullOrWhiteSpace(json)) { errors.Add("spec is empty. Fix: send {\"spec\":{...}} or {\"template\":\"school\"}."); return null; }
            if (json.Length > MaxSpecChars) { errors.Add("spec exceeds " + MaxSpecChars + " characters. Fix: fewer sample rows."); return null; }

            JObject root;
            try
            {
                using (var reader = new JsonTextReader(new System.IO.StringReader(json)))
                {
                    reader.DateParseHandling = DateParseHandling.None;
                    // A spec nests ~6 deep. Cap depth so a hostile payload
                    // cannot drive the JSON parser (or later walkers) into
                    // deep recursion, reject duplicate keys instead of
                    // silently keeping the last one, and reject trailing
                    // content after the root object (truncated/concatenated
                    // model output must be a repair hint, not a half-spec).
                    reader.MaxDepth = 32;
                    root = JObject.Load(reader, new JsonLoadSettings
                    {
                        DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
                    });
                    if (reader.Read())
                    {
                        errors.Add("spec has extra content after the JSON object. Fix: return one JSON object only.");
                        return null;
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Add("spec is not valid JSON (" + Short(ex.Message) + "). Fix: return one JSON object only.");
                return null;
            }
            return Parse(root, errors);
        }

        public static DatabaseSpec Parse(JObject root, List<string> errors)
        {
            if (errors == null) errors = new List<string>();
            if (root == null)
            {
                errors.Add("spec is empty. Fix: send {\"spec\":{...}} or {\"template\":\"school\"}.");
                return null;
            }
            var spec = new DatabaseSpec();
            spec.Kind = Str(root, "kind", "custom", errors, "kind");
            spec.Title = Str(root, "title", "", errors, "title");
            spec.Language = NormalizeLanguage(
                Str(root, "language", "fa", errors, "language"));
            if (spec.Language == null)
            {
                errors.Add("language must be \"fa\" or \"en\". Fix: use \"fa\" for Persian.");
                spec.Language = "fa";
            }
            spec.Rtl = root["rtl"] == null ? spec.IsPersian : Bool(root, "rtl", spec.IsPersian, errors, "rtl");
            spec.Capacity = Int(root, "capacity", 200, errors, "capacity");
            if (spec.Capacity < 20 || spec.Capacity > 500)
                errors.Add("capacity must be 20..500 (got " + spec.Capacity + "). Fix: use 200.");
            spec.SampleData = Bool(root, "sampleData", true, errors, "sampleData");
            if (string.IsNullOrWhiteSpace(spec.Title) || spec.Title.Length > 120)
                errors.Add("title is required, at most 120 characters. Fix: e.g. \"title\":\"دیتابیس مکتب\".");

            // Compositional spec: "compose":["customer","rental","payment"]
            // lists the digits; code expands each primitive into an entity.
            // Entries may also be objects {primitive,key,sheet,title,fields,rows}
            // to rename or extend a digit. summary_metrics adds no sheet
            // (the گزارش summary is generated from totals automatically).
            var entities = root["entities"] as JArray;
            // Weak-model forms accepted: "compose":["customer","rental"],
            // "compose":"customer,rental", "primitives":[...] — the
            // digits are the same, only the wrapper wobbles.
            JToken composeToken = root["compose"];
            if (composeToken == null ||
                composeToken.Type == JTokenType.Null)
                composeToken = root["primitives"];
            var compose = composeToken as JArray;
            if (compose == null && composeToken != null &&
                composeToken.Type == JTokenType.String)
            {
                compose = new JArray();
                foreach (string part in ((string)composeToken)
                             .Split(new[] { ',', '+', ';' },
                                    StringSplitOptions.RemoveEmptyEntries))
                    compose.Add(part.Trim());
                if (compose.Count == 0) compose = null;
            }
            if (composeToken != null &&
                composeToken.Type != JTokenType.Null && compose == null)
                errors.Add("compose must be an array of primitive ids. Fix: e.g. \"compose\":[\"customer\",\"sale\"].");
            if (root["entities"] != null && root["entities"].Type != JTokenType.Null &&
                entities == null)
                errors.Add("entities must be an array of tables. Fix: one object per sheet.");
            if (compose != null && compose.Count > 64)
            {
                // JObject path has no MaxSpecChars cap: never
                // materialise thousands of compose entries first.
                errors.Add("compose has " + compose.Count +
                           " entries; at most 64 primitive ids. Fix: list only the digits this database needs.");
                return null;
            }
            if (compose != null)
            {
                if (entities == null) entities = new JArray();
                foreach (var token in compose)
                {
                    if (token.Type == JTokenType.String)
                    {
                        string id = (string)token;
                        var primitive = CompositionPrimitives.ById(id);
                        if (primitive != null && !primitive.IsEntity) continue;
                        entities.Add(new JObject { ["primitive"] = id });
                    }
                    else if (token is JObject) entities.Add(token);
                    else errors.Add("compose entries must be primitive ids or objects. Known primitives: " +
                                    CompositionPrimitives.KnownIds + ".");
                }
            }
            // Composition completion in the parser too (not only in the
            // skill slice), via the shared companion rules: purchase
            // pulls supplier+product+payment, sale pulls
            // customer+product+payment, gov-only registers pull neither
            // customer nor payment. Companions are added while there is
            // room; a payment digit that cannot fit is named precisely
            // instead of silently dropping قرض tracking, other
            // companions downgrade their lookups to text.
            if (compose != null && entities != null && entities.Count >= 1)
            {
                var composedIds = new List<string>();
                foreach (var token in entities)
                {
                    var obj = token as JObject;
                    // Non-string primitive (object/array) must reach
                    // ParseEntity's repair hint, not crash this scan.
                    string pid = obj == null || obj["primitive"] == null ||
                                 obj["primitive"].Type != JTokenType.String
                        ? null : (string)obj["primitive"];
                    var prim = pid == null ? null : CompositionPrimitives.ById(pid);
                    if (prim != null) composedIds.Add(prim.Id);
                }
                foreach (string companionId in
                         CompositionPrimitives.CompanionIds(composedIds, full: false))
                {
                    if (entities.Count < MaxEntities)
                        entities.Add(new JObject
                            { ["primitive"] = companionId });
                    else if (companionId == "payment")
                        errors.Add("compose: transaction digits need the \"payment\" digit " +
                                   "for قرض/باقی‌مانده tracking, but the spec already has " +
                                   MaxEntities + " tables. Fix: drop a less important digit " +
                                   "and add \"payment\".");
                }
            }
            if (entities == null || entities.Count < 1 || entities.Count > MaxEntities)
            {
                errors.Add("entities must be an array of 1.." + MaxEntities + " tables. Fix: one object per sheet.");
                return null;
            }

            for (int i = 0; i < entities.Count; i++)
                spec.Entities.Add(ParseEntity(entities[i] as JObject, i, errors, spec.IsPersian));

            var summary = root["summary"] as JObject;
            if (summary != null)
            {
                spec.Summary = new DbSummary
                {
                    Sheet = Str(summary, "sheet", null, errors, "summary.sheet"),
                    Title = Str(summary, "title", null, errors, "summary.title")
                };
                var metrics = summary["metrics"] as JArray;
                if (metrics != null && metrics.Count > MaxMetrics)
                    errors.Add("summary.metrics has " + metrics.Count + " metrics; at most " +
                               MaxMetrics + ". Fix: keep the important totals only.");
                if (metrics != null)
                    foreach (var token in metrics.Take(MaxMetrics))
                    {
                        var m = token as JObject;
                        if (m == null) { errors.Add("summary.metrics entries must be objects."); continue; }
                        spec.Summary.Metrics.Add(new DbMetric
                        {
                            Label = Str(m, "label", "", errors, "summary.metrics.label"),
                            Entity = Str(m, "entity", "", errors, "summary.metrics.entity"),
                            Field = Str(m, "field", null, errors, "summary.metrics.field"),
                            SumField = Str(m, "sumField", null, errors, "summary.metrics.sumField"),
                            // Criteria may legitimately be a JSON number
                            // (countif status = 5); scalars are stringified,
                            // objects/arrays are not.
                            Criteria = StrScalar(m, "criteria", errors, "summary.metrics.criteria"),
                            Aggregate = Str(m, "aggregate", "count", errors, "summary.metrics.aggregate").ToLowerInvariant()
                        });
                    }
            }

            Normalize(spec);
            Validate(spec, errors);
            if (errors.Count > MaxErrors)
            {
                // Bounded repair reply: a pathological spec must not turn
                // into a megabyte of hints fed back to the model.
                errors.RemoveRange(MaxErrors, errors.Count - MaxErrors);
                errors.Add("...and more spec errors (list truncated at " + MaxErrors +
                           "). Fix the errors above first, then resend.");
            }
            return errors.Count == 0 ? spec : null;
        }

        /// <summary>Weak-model language spellings -> "fa"/"en"/null:
        /// fa-IR, Persian, دری, Dari, en-US, English all land.</summary>
        private static string NormalizeLanguage(string value)
        {
            string v = (value ?? "").Trim().ToLowerInvariant();
            if (v == "fa" || v.StartsWith("fa-") || v.StartsWith("fa_") ||
                v == "persian" || v == "dari" || v == "دری" ||
                v == "فارسی")
                return "fa";
            if (v == "en" || v.StartsWith("en-") || v.StartsWith("en_") ||
                v == "english")
                return "en";
            return null;
        }

        private static DbEntity ParseEntity(JObject obj, int index, List<string> errors, bool persian)
        {
            string at = "entities[" + index + "]";
            var entity = new DbEntity();
            if (obj == null) { errors.Add(at + " must be an object."); return entity; }
            entity.Key = Str(obj, "key", "", errors, at + ".key");
            entity.Sheet = Str(obj, "sheet", "", errors, at + ".sheet");
            entity.Title = Str(obj, "title", entity.Sheet, errors, at + ".title");

            // Composition digit: {"primitive":"rental"} expands canonical
            // Dari/English headings, types, formulas and lookups from the
            // catalogue; model fields override by key or append.
            SkillPrimitive primitive = null;
            string primitiveId = Str(obj, "primitive", null, errors, at + ".primitive");
            if (!string.IsNullOrWhiteSpace(primitiveId))
            {
                primitive = CompositionPrimitives.ById(primitiveId);
                if (primitive == null)
                {
                    string suggestion =
                        CompositionPrimitives.SuggestId(primitiveId);
                    errors.Add(at + ".primitive \"" + primitiveId + "\" is not a known digit. " +
                               (suggestion != null
                                   ? "Fix: did you mean \"" + suggestion + "\"? "
                                   : "Fix: pick from " +
                                     CompositionPrimitives.KnownIds + "."));
                }
                else if (!primitive.IsEntity)
                    errors.Add(at + ".primitive \"" + primitiveId + "\" is the summary digit; " +
                               "it adds no sheet. Fix: remove it from entities (گزارش is automatic).");
                else
                {
                    entity.Primitive = primitive.Id;
                    if (entity.Key.Length == 0) entity.Key = primitive.Id;
                    if (entity.Sheet.Length == 0)
                        entity.Sheet = persian ? primitive.SheetFa : primitive.SheetEn;
                    if (string.IsNullOrWhiteSpace(entity.Title) ||
                        entity.Title == Str(obj, "sheet", "", errors, at + ".sheet"))
                        entity.Title = persian ? primitive.TitleFa : primitive.TitleEn;
                    foreach (var pf in primitive.Fields)
                        entity.Fields.Add(pf.ToDbField(persian));
                }
            }

            var fields = obj["fields"] as JArray;
            if (fields != null && fields.Count > MaxFields)
                errors.Add(at + ".fields must be an array of 1.." + MaxFields + " fields.");
            else if (fields != null)
                for (int i = 0; i < fields.Count; i++)
                {
                    var parsed = ParseField(fields[i] as JObject,
                        at + ".fields[" + i + "]", errors, persian);
                    int existing = entity.FieldIndex(parsed.Key);
                    if (existing >= 0 && primitive != null)
                        entity.Fields[existing] = parsed; // override the digit's field
                    else
                        entity.Fields.Add(parsed);
                }
            if (entity.Fields.Count < 1 || entity.Fields.Count > MaxFields)
                errors.Add(at + ".fields must be an array of 1.." + MaxFields +
                           " fields (or use \"primitive\":\"<digit>\" / root \"compose\").");

            var rows = obj["rows"] as JArray;
            if (rows == null && primitive != null && primitive.Sample != null)
            {
                var sample = new JObject();
                foreach (var pair in primitive.Sample)
                {
                    object value = pair.Value;
                    // English composition: sample choice/province values
                    // must match the English drop-downs, not Dari ones.
                    if (!persian && value is string)
                    {
                        var pf = primitive.Fields.FirstOrDefault(f => f.Key == pair.Key);
                        if (pf != null && pf.ChoicesFa != null && pf.ChoicesEn != null)
                        {
                            int ix = Array.IndexOf(pf.ChoicesFa, (string)value);
                            if (ix >= 0 && ix < pf.ChoicesEn.Length)
                                value = pf.ChoicesEn[ix];
                        }
                        else if (pair.Key == "province")
                        {
                            int ix = AfghanReference.ProvinceNamesFa.ToList().IndexOf((string)value);
                            if (ix >= 0) value = AfghanReference.ProvinceNamesEn[ix];
                        }
                    }
                    sample[pair.Key] = JToken.FromObject(value);
                }
                entity.Rows.Add(sample);
            }
            if (rows != null)
            {
                if (rows.Count > MaxSampleRows)
                    errors.Add(at + ".rows has " + rows.Count + " sample rows; at most " + MaxSampleRows + ". Fix: keep 3-5 examples.");
                foreach (var token in rows.Take(MaxSampleRows))
                {
                    var row = token as JObject;
                    if (row == null) errors.Add(at + ".rows entries must be objects keyed by field key.");
                    else entity.Rows.Add(row);
                }
            }
            return entity;
        }

        private static DbField ParseField(JObject obj, string at, List<string> errors, bool persian)
        {
            var field = new DbField();
            if (obj == null) { errors.Add(at + " must be an object."); return field; }
            field.Key = Str(obj, "key", "", errors, at + ".key");
            field.Label = Str(obj, "label", "", errors, at + ".label");
            field.Type = Str(obj, "type", "text", errors, at + ".type").ToLowerInvariant();
            field.Required = Bool(obj, "required", false, errors, at + ".required");
            field.Total = Bool(obj, "total", false, errors, at + ".total");
            field.Formula = Str(obj, "formula", null, errors, at + ".formula");

            var choices = obj["choices"];
            if (choices != null && choices.Type == JTokenType.String && (string)choices == "provinces")
            {
                field.ChoicesAreProvinces = true;
                // Province names follow the spec language: an English spec
                // must not get a Persian drop-down (and vice versa).
                field.Choices = new List<string>(persian
                    ? AfghanReference.ProvinceNamesFa
                    : AfghanReference.ProvinceNamesEn);
            }
            else if (choices is JArray)
            {
                var choiceArray = (JArray)choices;
                if (choiceArray.Count > MaxChoices)
                    errors.Add(at + ".choices has " + choiceArray.Count + " entries; at most " +
                               MaxChoices + ". Fix: shorten the list.");
                field.Choices = choiceArray.Take(MaxChoices).Select(t =>
                {
                    if (t.Type != JTokenType.String)
                        errors.Add(at + ".choices entries must be text strings.");
                    return t.Type == JTokenType.String ? (string)t : "";
                }).ToList();
            }
            else if (choices != null && choices.Type != JTokenType.Null)
            {
                errors.Add(at + ".choices must be an array of strings or \"provinces\".");
            }

            var lookup = obj["lookup"] as JObject;
            if (obj["lookup"] != null && obj["lookup"].Type != JTokenType.Null && lookup == null)
                errors.Add(at + ".lookup must be an object {\"entity\":\"<entity key>\",\"field\":\"<field key>\"}.");
            if (lookup != null)
            {
                field.LookupEntity = Str(lookup, "entity", null, errors, at + ".lookup.entity");
                field.LookupField = Str(lookup, "field", null, errors, at + ".lookup.field");
            }
            var autoFrom = obj["autoFrom"] as JObject;
            if (obj["autoFrom"] != null && obj["autoFrom"].Type != JTokenType.Null && autoFrom == null)
                errors.Add(at + ".autoFrom must be an object {\"entity\":\"...\",\"matchField\":\"...\",\"valueField\":\"...\"}; it was not applied.");
            if (autoFrom != null)
            {
                field.AutoFromEntity = Str(autoFrom, "entity", null, errors, at + ".autoFrom.entity");
                field.AutoFromMatchField = Str(autoFrom, "matchField", null, errors, at + ".autoFrom.matchField");
                field.AutoFromValueField = Str(autoFrom, "valueField", null, errors, at + ".autoFrom.valueField");
            }
            var snapshotFrom = obj["snapshotFrom"] as JObject;
            if (obj["snapshotFrom"] != null && obj["snapshotFrom"].Type != JTokenType.Null &&
                snapshotFrom == null)
                errors.Add(at + ".snapshotFrom must be an object {\"entity\":\"...\",\"matchField\":\"...\",\"valueField\":\"...\"}; it was not applied.");
            if (snapshotFrom != null)
            {
                field.SnapshotFromEntity = Str(snapshotFrom, "entity", null, errors, at + ".snapshotFrom.entity");
                field.SnapshotFromMatchField = Str(snapshotFrom, "matchField", null, errors, at + ".snapshotFrom.matchField");
                field.SnapshotFromValueField = Str(snapshotFrom, "valueField", null, errors, at + ".snapshotFrom.valueField");
                field.SnapshotCurrentLabel = Str(snapshotFrom, "currentLabel", null, errors, at + ".snapshotFrom.currentLabel");
            }
            var aggregate = obj["aggregate"] as JObject;
            if (obj["aggregate"] != null && obj["aggregate"].Type != JTokenType.Null &&
                aggregate == null)
                errors.Add(at + ".aggregate must be an object {\"baseField\":\"opening_stock\"," +
                           "\"selfMatchField\":\"name\",\"terms\":[{\"entity\":\"sales\"," +
                           "\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1}]}; it was not applied.");
            if (aggregate != null)
            {
                field.AggregateBaseField = Str(aggregate, "baseField", null, errors, at + ".aggregate.baseField");
                field.AggregateSelfMatchField = Str(aggregate, "selfMatchField", null, errors, at + ".aggregate.selfMatchField");
                field.AggregateTerms = new List<AggregateTerm>();
                var terms = aggregate["terms"] as JArray;
                if (terms == null && aggregate["entity"] != null)
                    terms = new JArray(aggregate); // single-term shorthand
                if (terms == null || terms.Count < 1 || terms.Count > 4)
                    errors.Add(at + ".aggregate.terms must list 1..4 movement terms. " +
                               "Fix: e.g. purchases sign 1, sales sign -1.");
                else
                    foreach (var token in terms)
                    {
                        var term = token as JObject;
                        if (term == null)
                        {
                            errors.Add(at + ".aggregate.terms entries must be objects.");
                            continue;
                        }
                        var parsed = new AggregateTerm
                        {
                            Entity = Str(term, "entity", null, errors, at + ".aggregate.entity"),
                            MatchField = Str(term, "matchField", null, errors, at + ".aggregate.matchField"),
                            ValueField = Str(term, "valueField", null, errors, at + ".aggregate.valueField"),
                            ExcludeField = Str(term, "excludeField", null, errors, at + ".aggregate.excludeField")
                        };
                        parsed.Sign = Int(term, "sign", -1, errors, at + ".aggregate.sign");
                        var exclude = term["excludeValues"] as JArray;
                        if (exclude != null)
                        {
                            if (exclude.Count > 8 ||
                                exclude.Any(t => t.Type != JTokenType.String))
                                errors.Add(at + ".aggregate.excludeValues must be at most 8 text values. Fix: e.g. [\"لغو\",\"برگشتی\"].");
                            parsed.ExcludeValues = exclude.Take(8)
                                .Where(t => t.Type == JTokenType.String)
                                .Select(t => (string)t).ToArray();
                            // Empty value compiles to "<>" (excludes
                            // blank-status rows in Excel, includes
                            // them in expected values); oversized
                            // values blow the formula-length cap
                            // mid-build. Plain bounded text only.
                            if (parsed.ExcludeValues.Any(v =>
                                    string.IsNullOrWhiteSpace(v) ||
                                    v.Length > 500 || HasUnsafeText(v)))
                                errors.Add(at + ".aggregate.excludeValues values must be plain text of 1-500 characters, none blank.");
                        }
                        field.AggregateTerms.Add(parsed);
                    }
            }
            return field;
        }

        /// <summary>Deterministic defaults so the model may omit boilerplate.</summary>
        private static void Normalize(DatabaseSpec spec)
        {
            // employee + gov_employee share the کارمندان sheet by design;
            // composing both used to fail duplicate-sheet even though the
            // model only listed valid digits. The later primitive entity
            // takes its distinct title as sheet (کارمندان دولتی /
            // Government employees). When gov_employee comes first the
            // later employee title equals the shared sheet, so instead
            // the earlier entity takes its distinct title and the later
            // one keeps the shared name: the pair builds in either
            // order. Custom entities keep the precise duplicate-sheet
            // error.
            var usedSheets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entity in spec.Entities)
            {
                if (entity.Sheet != null && usedSheets.Contains(entity.Sheet) &&
                    entity.Primitive != null &&
                    !string.IsNullOrWhiteSpace(entity.Title) &&
                    !usedSheets.Contains(entity.Title))
                    entity.Sheet = entity.Title;
                else if (entity.Sheet != null &&
                    usedSheets.Contains(entity.Sheet) &&
                    entity.Primitive != null)
                {
                    var earlier = spec.Entities.FirstOrDefault(e =>
                        e != entity && e.Primitive != null &&
                        string.Equals(e.Sheet, entity.Sheet,
                            StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(e.Title) &&
                        !usedSheets.Contains(e.Title));
                    if (earlier != null)
                    {
                        earlier.Sheet = earlier.Title;
                        usedSheets.Add(earlier.Sheet);
                    }
                }
                if (entity.Sheet != null) usedSheets.Add(entity.Sheet);
            }

            // Resolve primitive lookups (sale.customer -> the customer
            // entity). If that digit was not composed in, the field stays
            // a plain text column with the same heading — a partial
            // composition still builds instead of failing.
            var byPrimitive = new Dictionary<string, DbEntity>(StringComparer.OrdinalIgnoreCase);
            foreach (var entity in spec.Entities)
                if (entity.Primitive != null && !byPrimitive.ContainsKey(entity.Primitive))
                    byPrimitive[entity.Primitive] = entity;
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields)
                {
                    if (field.LookupPrimitive == null) continue;
                    // Primary digit first, then alternatives: gov attendance
                    // composes gov_employee (not employee), so a single
                    // target silently downgraded حاضری to free text.
                    DbEntity target = null;
                    foreach (string candidate in new[] { field.LookupPrimitive }
                                 .Concat(field.LookupPrimitiveAlternatives ?? new string[0]))
                    {
                        DbEntity found;
                        if (candidate != null &&
                            byPrimitive.TryGetValue(candidate, out found) &&
                            found.Key != entity.Key &&
                            found.Field(field.LookupField ?? "") != null)
                        {
                            target = found;
                            break;
                        }
                    }
                    if (target != null)
                    {
                        field.Type = "lookup";
                        field.LookupEntity = target.Key;
                    }
                    else if (field.Type == "lookup")
                    {
                        field.Type = "text";
                        field.LookupEntity = null;
                    }
                }
            // Self-aggregates (leave/warehouse cumulative fields) name their
            // own primitive id; a renamed entity key must not downgrade them.
            foreach (var entity in spec.Entities)
                if (entity.Primitive != null)
                    foreach (var field in entity.Fields)
                        if (field.IsAggregate)
                            foreach (var term in field.AggregateTerms)
                                if (term.Entity == entity.Primitive)
                                    term.Entity = entity.Key;
            // Optional (primitive) aggregates whose movement digits were
            // not composed in downgrade to a typed number instead of
            // failing validation: product alone still builds, product +
            // sale/purchase gets derived stock.
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields)
                    if (field.IsAggregate && field.AggregateOptional &&
                        field.AggregateTerms.Any(t => spec.Entity(t.Entity ?? "") == null))
                    {
                        field.AggregateTerms = null;
                        field.Type = "number";
                    }
            ExpandSnapshots(spec, byPrimitive);
            foreach (var entity in spec.Entities)
            {
                // A model-defined code column keyed "id" (text/number)
                // already fills the id role; inserting a second "id"
                // stripped its sample codes and failed duplicate-key.
                if (!entity.Fields.Any(f => f.Type == "id" || f.Key == "id"))
                {
                    // A model code column (key code, label کد) must not
                    // collide with the inserted id's own heading, or
                    // code-created duplicate labels fail validation.
                    string idLabel = spec.IsPersian ? "کد" : "ID";
                    if (entity.Fields.Any(f =>
                            FoldKey(f.Label ?? "") == FoldKey(idLabel)))
                        idLabel = spec.IsPersian ? "شماره" : "No.";
                    if (entity.Fields.Any(f =>
                            FoldKey(f.Label ?? "") == FoldKey(idLabel)))
                        idLabel = spec.IsPersian ? "شماره ردیف" : "Row";
                    entity.Fields.Insert(0, new DbField
                    {
                        Key = "id",
                        Label = idLabel,
                        Type = "id"
                    });
                }
                if (!spec.SampleData) entity.Rows.Clear();
                // Computed values in sample rows are dropped, not an error:
                // code generates them, and weak models often include them.
                foreach (var row in entity.Rows)
                    foreach (var field in entity.Fields.Where(f => f.IsComputed))
                        row.Remove(field.Key);
            }
            AccountingSemantics.ResolveAggregateMoney(spec);
            if (spec.Summary == null)
            {
                spec.Summary = new DbSummary();
                foreach (var entity in spec.Entities)
                {
                    spec.Summary.Metrics.Add(new DbMetric
                    {
                        Label = (spec.IsPersian ? "تعداد " : "Count: ") + entity.Sheet,
                        Entity = entity.Key,
                        Aggregate = "count"
                    });
                    var currency = AccountingSemantics.CurrencyField(entity);
                    foreach (var field in entity.Fields.Where(
                             f => f.Total && f.IsNumeric && f.Type != "id" && f.Key != "id"))
                    {
                        // Mixed currency: one metric per currency, never a
                        // combined افغانی+دالر sum.
                        if (currency != null && AccountingSemantics.IsMoneyLike(entity, field))
                        {
                            foreach (string choice in currency.Choices)
                                spec.Summary.Metrics.Add(new DbMetric
                                {
                                    Label = field.Label + " [" + choice + "] (" + entity.Sheet + ")",
                                    Entity = entity.Key,
                                    Field = currency.Key,
                                    SumField = field.Key,
                                    Criteria = choice,
                                    Aggregate = "sumif"
                                });
                        }
                        else
                            spec.Summary.Metrics.Add(new DbMetric
                            {
                                Label = field.Label + " (" + entity.Sheet + ")",
                                Entity = entity.Key,
                                Field = field.Key,
                                Aggregate = "sum"
                            });
                    }
                }
            }
            if (string.IsNullOrWhiteSpace(spec.Summary.Sheet))
                spec.Summary.Sheet = spec.IsPersian ? "گزارش" : "Summary";
            if (string.IsNullOrWhiteSpace(spec.Summary.Title))
                spec.Summary.Title = spec.IsPersian ? "گزارش کلی" : "Summary";
        }

        /// <summary>
        /// نرخ ثابت هر فروش expansion. Each snapshotFrom field keeps its
        /// own stored value; code inserts the live نرخ فعلی helper column
        /// immediately before it (INDEX/MATCH via autoFrom machinery, pale
        /// yellow, never totalled, never referenced by totals) so a new
        /// sale defaults to today's catalogue price by copying that
        /// column, and fills sample rows that omit the snapshot from the
        /// current catalogue value once at build time. A primitive
        /// snapshot whose catalogue digit was not composed downgrades to
        /// a plain typed rate, exactly like primitive lookups/aggregates.
        /// </summary>
        private static void ExpandSnapshots(DatabaseSpec spec,
            Dictionary<string, DbEntity> byPrimitive)
        {
            foreach (var entity in spec.Entities)
            {
                foreach (var field in entity.Fields)
                {
                    if (field.SnapshotPrimitive == null) continue;
                    DbEntity target;
                    if (byPrimitive.TryGetValue(field.SnapshotPrimitive, out target) &&
                        target.Key != entity.Key &&
                        target.Field(field.SnapshotFromValueField ?? "") != null)
                        field.SnapshotFromEntity = target.Key;
                    else
                    {
                        field.SnapshotFromEntity = null;
                        field.SnapshotFromMatchField = null;
                        field.SnapshotFromValueField = null;
                        field.SnapshotCurrentLabel = null;
                    }
                    field.SnapshotPrimitive = null;
                }
                for (int i = 0; i < entity.Fields.Count; i++)
                {
                    var field = entity.Fields[i];
                    if (field.SnapshotFromEntity == null || field.IsSnapshotHelper)
                        continue;
                    string baseKey = field.Key.Length > 32
                        ? field.Key.Substring(0, 32) : field.Key;
                    string helperKey = baseKey + "_current";
                    int n = 2;
                    while (entity.Field(helperKey) != null)
                    {
                        string suffix = "_current" + (n++);
                        string stem = baseKey.Length > 40 - suffix.Length
                            ? baseKey.Substring(0, 40 - suffix.Length) : baseKey;
                        helperKey = stem + suffix;
                    }
                    string label = SnapshotCurrentLabelFor(spec, field);
                    string uniqueLabel = label;
                    int m = 2;
                    while (entity.Fields.Any(f =>
                               FoldKey(f.Label ?? "") ==
                               FoldKey(uniqueLabel)))
                        uniqueLabel = label + " " + (m++);
                    entity.Fields.Insert(i, new DbField
                    {
                        Key = helperKey,
                        Label = uniqueLabel,
                        Type = field.Type,
                        AutoFromEntity = field.SnapshotFromEntity,
                        AutoFromMatchField = field.SnapshotFromMatchField,
                        AutoFromValueField = field.SnapshotFromValueField,
                        IsSnapshotHelper = true
                    });
                    i++; // skip the snapshot field itself
                }
                // Sample rows that omit the snapshot default to the
                // catalogue price at build time and then stay fixed.
                foreach (var field in entity.Fields)
                {
                    if (field.SnapshotFromEntity == null || field.IsSnapshotHelper)
                        continue;
                    var target = spec.Entity(field.SnapshotFromEntity);
                    if (target == null) continue;
                    var lookupField = entity.Fields.FirstOrDefault(f =>
                            f.Type == "lookup" && f.LookupEntity == target.Key &&
                            f.LookupField == field.SnapshotFromMatchField)
                        ?? entity.Fields.FirstOrDefault(f =>
                            f.Type == "lookup" && f.LookupEntity == target.Key);
                    if (lookupField == null) continue;
                    foreach (var row in entity.Rows)
                    {
                        var existing = row[field.Key];
                        if (existing != null &&
                            existing.Type != JTokenType.Null) continue;
                        var keyToken = row[lookupField.Key];
                        if (keyToken == null) continue;
                        foreach (var targetRow in target.Rows)
                        {
                            if (!SnapshotKeyEquals(
                                    targetRow[field.SnapshotFromMatchField], keyToken))
                                continue;
                            var value = targetRow[field.SnapshotFromValueField];
                            if (value != null &&
                                (value.Type == JTokenType.Integer ||
                                 value.Type == JTokenType.Float))
                                row[field.Key] = value.DeepClone();
                            break;
                        }
                    }
                }
            }
        }

        private static bool SnapshotKeyEquals(JToken a, JToken b)
        {
            if (a == null || b == null) return false;
            bool aNum = a.Type == JTokenType.Integer || a.Type == JTokenType.Float;
            bool bNum = b.Type == JTokenType.Integer || b.Type == JTokenType.Float;
            if (aNum && bNum)
                return Convert.ToDouble(a, CultureInfo.InvariantCulture) ==
                       Convert.ToDouble(b, CultureInfo.InvariantCulture);
            return string.Equals(a.ToString(), b.ToString(),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>نرخ فعلی helper heading: explicit currentLabel, else
        /// derived preserving the snapshot heading's currency suffix so
        /// AFN/USD (افغانی/دالر) separation survives into the helper.</summary>
        private static string SnapshotCurrentLabelFor(DatabaseSpec spec, DbField field)
        {
            if (!string.IsNullOrWhiteSpace(field.SnapshotCurrentLabel))
                return field.SnapshotCurrentLabel.Trim();
            string label = (field.Label ?? "").Trim();
            string suffix = "";
            int open = label.LastIndexOf('(');
            if (open >= 0 && label.EndsWith(")", StringComparison.Ordinal))
                suffix = " " + label.Substring(open);
            else if (field.Type == "money")
                suffix = spec.IsPersian ? " (افغانی)" : " (AFN)";
            return (spec.IsPersian ? "نرخ فعلی" : "Current rate") + suffix;
        }

        private static void Validate(DatabaseSpec spec, List<string> errors)
        {
            if ((spec.Kind ?? "").Length > 40 || HasUnsafeText(spec.Kind))
                errors.Add("kind must be a short plain identifier. Fix: e.g. \"custom\".");
            if (HasUnsafeText(spec.Title) || FormulaLikeText(spec.Title))
                errors.Add("title must be plain text (no control/bidi-override characters, " +
                           "and not starting with '=' — Excel would read it as a formula).");
            string titleReplacement;
            string titleForbidden = AfghanIntent.ForbiddenTermIn(spec.Title, out titleReplacement);
            if (titleForbidden != null)
                errors.Add("title: \"" + titleForbidden + "\" is not the Afghan Dari term. Fix: use \"" +
                           titleReplacement + "\" (afghan-business skill rule).");
            var entityKeys = new HashSet<string>(StringComparer.Ordinal);
            var sheetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entity in spec.Entities)
            {
                string at = "entity '" + entity.Key + "'";
                if (!KeyRegex.IsMatch(entity.Key ?? ""))
                    errors.Add(at + ": key must be lowercase ASCII snake_case. Fix: e.g. \"students\".");
                else if (!entityKeys.Add(entity.Key))
                    errors.Add(at + ": duplicate entity key. Fix: rename one entity.");
                if (!IsValidSheetName(entity.Sheet))
                    errors.Add(at + ": sheet name \"" + Short(entity.Sheet) + "\" is invalid (1-31 chars, none of : \\ / ? * [ ], none of : \\ / ? * [ ]).");
                else if (!sheetNames.Add(entity.Sheet))
                    errors.Add(at + ": duplicate sheet name \"" + Short(entity.Sheet) + "\". Fix: give each table its own sheet.");
                if (IsReservedSheetName(entity.Sheet))
                    errors.Add(at + ": sheet name \"" + Short(entity.Sheet) + "\" is reserved by Excel. Fix: rename the sheet.");
                if (string.Equals(entity.Sheet, ListsSheetName(spec), StringComparison.OrdinalIgnoreCase))
                    errors.Add(at + ": sheet name \"" + Short(entity.Sheet) + "\" collides with the reference-lists sheet " +
                               "OMNIX creates for long drop-downs. Fix: rename the entity sheet.");
                if (HasUnsafeText(entity.Title) || FormulaLikeText(entity.Title))
                    errors.Add(at + ": title must be plain text, not starting with '=' (Excel formula).");
                if (string.IsNullOrWhiteSpace(entity.Title) || entity.Title.Length > 120)
                    errors.Add(at + ": title is required, at most 120 characters.");
                // Afghan skill rules as repair hints (docs/AFGHAN-SKILL.md):
                // wrong local terms never reach a sheet; code names the fix.
                foreach (string text in new[] { entity.Sheet, entity.Title })
                {
                    string replacement;
                    string forbidden = AfghanIntent.ForbiddenTermIn(text, out replacement);
                    if (forbidden != null)
                        errors.Add(at + ": \"" + forbidden + "\" is not the Afghan Dari term. Fix: use \"" +
                                   replacement + "\" (afghan-business skill rule).");
                }

                var fieldKeys = new HashSet<string>(StringComparer.Ordinal);
                // Folded, not raw: "قیمت" and "قيمت" (Arabic ي) are
                // distinct strings to Excel but the same header to the
                // reader, and a table with both is unusable.
                var labels = new HashSet<string>(StringComparer.Ordinal);
                int idCount = 0;
                foreach (var field in entity.Fields)
                {
                    string fat = at + " field '" + field.Key + "'";
                    if (!KeyRegex.IsMatch(field.Key ?? ""))
                        errors.Add(fat + ": key must be lowercase ASCII snake_case.");
                    else if (!fieldKeys.Add(field.Key))
                        errors.Add(fat + ": duplicate field key in this entity.");
                    if (string.IsNullOrWhiteSpace(field.Label) || field.Label.Length > 60)
                        errors.Add(fat + ": label is required, at most 60 characters.");
                    if (HasUnsafeText(field.Label) || FormulaLikeText(field.Label))
                        errors.Add(fat + ": label must be plain heading text, not starting with '=' (Excel formula).");
                    else if (!labels.Add(FoldKey(field.Label)))
                        errors.Add(fat + ": duplicate label \"" + Short(field.Label) + "\" in this entity (Excel table headers must be unique).");
                    if (!Types.Contains(field.Type))
                        errors.Add(fat + ": unknown type \"" + field.Type + "\". Fix: use one of " + string.Join(", ", Types) + ".");
                    if (field.Type == "id" && ++idCount > 1)
                        errors.Add(fat + ": only one id field per entity.");
                    if (field.Type == "choice" && (field.Choices == null || field.Choices.Count < 2 || field.Choices.Count > 60))
                        errors.Add(fat + ": choice needs \"choices\":[\"...\",\"...\"] or \"choices\":\"provinces\".");
                    if (field.Choices != null)
                    {
                        if (field.Choices.Any(c => string.IsNullOrWhiteSpace(c) || c.Length > 80))
                            errors.Add(fat + ": every choice must be 1-80 characters, none blank.");
                        if (field.Choices.Any(c => HasUnsafeText(c) || FormulaLikeText(c)))
                            errors.Add(fat + ": choices must be plain text, none starting with '=' (Excel formula).");
                        if (field.Choices.Select(c => FoldKey(c))
                                .Distinct(StringComparer.Ordinal).Count() != field.Choices.Count)
                            errors.Add(fat + ": duplicate choice values. Fix: list each choice once.");
                        foreach (string choice in field.Choices)
                        {
                            string choiceReplacement;
                            string choiceForbidden = AfghanIntent.ForbiddenTermIn(choice, out choiceReplacement);
                            if (choiceForbidden != null)
                                errors.Add(fat + ": choice \"" + Short(choice) + "\" uses \"" + choiceForbidden +
                                           "\", not the Afghan Dari term. Fix: use \"" + choiceReplacement + "\".");
                        }
                    }
                    if (field.Type == "lookup" && (string.IsNullOrEmpty(field.LookupEntity) || string.IsNullOrEmpty(field.LookupField)))
                        errors.Add(fat + ": lookup needs {\"lookup\":{\"entity\":\"<entity key>\",\"field\":\"<field key>\"}}.");
                    if (field.Type == "formula" && string.IsNullOrWhiteSpace(field.Formula) &&
                        !field.IsAggregate)
                        errors.Add(fat + ": formula needs e.g. \"formula\":\"{fee}-{paid}\".");
                    if (field.IsAggregate && field.Type != "formula")
                        errors.Add(fat + ": aggregate derived fields use type \"formula\" " +
                                   "(code generates the SUMIFS). Fix: set type formula and keep aggregate.");
                    if (field.IsAggregate && !string.IsNullOrWhiteSpace(field.Formula))
                        errors.Add(fat + ": aggregate and formula are alternatives. " +
                                   "Fix: keep aggregate for cross-sheet stock, or formula for same-row arithmetic.");
                    if (field.AutoFromEntity != null && field.Type != "number" && field.Type != "money" && field.Type != "text")
                        errors.Add(fat + ": autoFrom is only for number/money/text fields.");
                    if (field.SnapshotFromEntity != null && field.Type != "number" && field.Type != "money")
                        errors.Add(fat + ": snapshotFrom (نرخ ثابت هر فروش) is only for number/money fields. Fix: keep the rate money and snapshot it.");
                    if (field.AutoFromEntity != null && field.SnapshotFromEntity != null &&
                        !field.IsSnapshotHelper)
                        errors.Add(fat + ": autoFrom and snapshotFrom are alternatives. Fix: snapshotFrom for a stored per-row rate (نرخ ثابت هر فروش), autoFrom only for a live display pull.");
                    string labelReplacement;
                    string labelForbidden = AfghanIntent.ForbiddenTermIn(field.Label, out labelReplacement);
                    if (labelForbidden != null)
                        errors.Add(fat + ": label uses \"" + labelForbidden + "\", not the Afghan Dari term. Fix: use \"" +
                                   labelReplacement + "\" (afghan-business skill rule).");
                    if (spec.IsPersian && field.Type == "date" &&
                        !(field.Label ?? "").Contains("میلادی"))
                        errors.Add(fat + ": Persian specs use Jalali dates. Fix: type \"jalali-date\" " +
                                   "(1403/07/15), or label the field میلادی if it is a printed Gregorian date.");
                    if (field.Type == "formula" && !string.IsNullOrWhiteSpace(field.Formula) &&
                        Regex.IsMatch(field.Formula, @"\{(purity|karat|ayar)[a-z0-9_]*\}"))
                        errors.Add(fat + ": formula multiplies by purity/karat. Fix: rate is already per gram " +
                                   "for that عیار; use {net_weight}*{rate_per_gram}+{making_total} and keep عیار a choice field.");
                }
            }

            // Mixed-currency headings: a sheet whose واحد پول choice offers
            // افغانی and دالر must not head its money columns "(افغانی)"
            // alone — every دالر row would be mislabelled. Name both
            // currencies (or neither; the currency column carries it).
            foreach (var entity in spec.Entities)
            {
                var currencyField = AccountingSemantics.CurrencyField(entity);
                if (currencyField == null) continue;
                foreach (var field in entity.Fields.Where(
                             f => AccountingSemantics.IsMoneyLike(entity, f)))
                {
                    string label = FoldKey(field.Label ?? "");
                    // Every currency the choice offers must be named, or
                    // none: "(افغانی/دالر)" on a sheet that also takes
                    // کلدار rows mislabels every کلدار amount.
                    var named = currencyField.Choices.Where(c =>
                    {
                        string choice = FoldKey(c);
                        if (label.Contains(choice)) return true;
                        // Same currency, other spelling/code either way:
                        // choice USD $ vs heading (دالر), choice دالر
                        // امریکایی vs heading (USD).
                        if ((choice.Contains("افغانی") || choice.Contains("afn")) &&
                            (label.Contains("افغانی") || label.Contains("afn")))
                            return true;
                        if ((choice.Contains("دالر") || choice.Contains("usd")) &&
                            (label.Contains("دالر") || label.Contains("usd")))
                            return true;
                        return (choice.Contains("کلدار") || choice.Contains("pkr")) &&
                               (label.Contains("کلدار") || label.Contains("pkr"));
                    }).ToList();
                    if (named.Count > 0 && named.Count < currencyField.Choices.Count)
                        errors.Add("entity '" + entity.Key + "' field '" + field.Key +
                                   "': label \"" + field.Label + "\" names only " +
                                   string.Join("/", named) + " but '" + entity.Key +
                                   "' mixes " + string.Join("/", currencyField.Choices) +
                                   " (واحد پول choice). Fix: head it \"(" +
                                   string.Join("/", currencyField.Choices) +
                                   ")\" so no row is mislabelled; totals stay " +
                                   "split per currency.");
                }
            }

            // Key fields must be unique in the sample rows: autoFrom pulls
            // (INDEX/MATCH) and derived stock (SUMIFS on the self-match
            // key) match by that value, so two sample اجناس with the same
            // name silently share one price/stock and double-count in
            // totals. Duplicate names need a distinguishing key (کد/ولد).
            var keyFields = new Dictionary<string, HashSet<string>>(
                StringComparer.Ordinal);
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields)
                {
                    if (field.AutoFromEntity != null &&
                        !string.IsNullOrEmpty(field.AutoFromMatchField))
                    {
                        HashSet<string> set;
                        if (!keyFields.TryGetValue(field.AutoFromEntity, out set))
                            keyFields[field.AutoFromEntity] =
                                set = new HashSet<string>(StringComparer.Ordinal);
                        set.Add(field.AutoFromMatchField);
                    }
                    if (field.SnapshotFromEntity != null &&
                        !string.IsNullOrEmpty(field.SnapshotFromMatchField))
                    {
                        HashSet<string> set;
                        if (!keyFields.TryGetValue(field.SnapshotFromEntity, out set))
                            keyFields[field.SnapshotFromEntity] =
                                set = new HashSet<string>(StringComparer.Ordinal);
                        set.Add(field.SnapshotFromMatchField);
                    }
                    if (field.IsAggregate &&
                        !string.IsNullOrEmpty(field.AggregateSelfMatchField))
                    {
                        HashSet<string> set;
                        if (!keyFields.TryGetValue(entity.Key, out set))
                            keyFields[entity.Key] =
                                set = new HashSet<string>(StringComparer.Ordinal);
                        set.Add(field.AggregateSelfMatchField);
                    }
                }
            foreach (var pair in keyFields)
            {
                var entity = spec.Entity(pair.Key);
                if (entity == null) continue;
                foreach (string keyField in pair.Value)
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var row in entity.Rows)
                    {
                        var token = row[keyField];
                        if (token == null || token.Type == JTokenType.Null) continue;
                        string value = token.ToString().Trim();
                        if (value.Length == 0) continue;
                        if (!seen.Add(FoldKey(value)))
                            errors.Add("entity '" + entity.Key + "': duplicate sample " +
                                       keyField + " \"" + Short(value) + "\". Fix: key " +
                                       "values that autoFrom/stock match on must be " +
                                       "unique — distinguish them (کد، ولد، مدل) or " +
                                       "match on a code field instead of the name.");
                    }
                }
            }

            // Cross-entity references, formulas, sample values.
            foreach (var entity in spec.Entities)
            {
                foreach (var field in entity.Fields)
                {
                    string fat = "entity '" + entity.Key + "' field '" + field.Key + "'";
                    if (field.Type == "lookup")
                    {
                        var target = spec.Entity(field.LookupEntity ?? "");
                        if (target == null)
                            errors.Add(fat + ": lookup entity \"" + field.LookupEntity + "\" does not exist. Known entities: " +
                                       string.Join(", ", spec.Entities.Select(e => e.Key)) + ".");
                        else if (target.Key == entity.Key)
                            errors.Add(fat + ": lookup cannot target its own entity.");
                        else if (target.Field(field.LookupField ?? "") == null)
                            errors.Add(fat + ": lookup field \"" + field.LookupField + "\" does not exist in entity '" + target.Key +
                                       "'. Its fields: " + string.Join(", ", target.Fields.Select(f => f.Key)) + ".");
                    }
                    if (field.AutoFromEntity != null)
                    {
                        var target = spec.Entity(field.AutoFromEntity);
                        if (target == null)
                            errors.Add(fat + ": autoFrom entity \"" + field.AutoFromEntity + "\" does not exist.");
                        else
                        {
                            if (target.Field(field.AutoFromMatchField ?? "") == null)
                                errors.Add(fat + ": autoFrom matchField \"" + field.AutoFromMatchField + "\" does not exist in '" + target.Key + "'.");
                            if (target.Field(field.AutoFromValueField ?? "") == null)
                                errors.Add(fat + ": autoFrom valueField \"" + field.AutoFromValueField + "\" does not exist in '" + target.Key + "'.");
                            if (!entity.Fields.Any(f => f.Type == "lookup" && f.LookupEntity == target.Key))
                                errors.Add(fat + ": autoFrom needs a lookup field in this entity pointing to '" + target.Key + "' first.");
                            else if (!entity.Fields.Any(f => f.Type == "lookup" &&
                                         f.LookupEntity == target.Key &&
                                         f.LookupField == field.AutoFromMatchField))
                                // The compiler matches the lookup cell's value
                                // against matchField; if the drop-down offers a
                                // different field (name vs code) every pull
                                // silently comes back blank in Excel.
                                errors.Add(fat + ": autoFrom matchField \"" + field.AutoFromMatchField +
                                           "\" must be the field the lookup to '" + target.Key +
                                           "' offers. Fix: set matchField to that lookup's field.");
                        }
                    }
                    if (field.SnapshotFromEntity != null)
                    {
                        // AFN/USD separation: one catalogue price cannot
                        // default rows in two currencies — the نرخ فعلی
                        // helper would present an افغانی price on a دالر
                        // row. Typed per-row نرخ ثابت stays legal there.
                        var currencyField = AccountingSemantics.CurrencyField(entity);
                        if (currencyField != null)
                            errors.Add(fat + ": snapshotFrom in '" + entity.Key +
                                       "', which mixes " +
                                       string.Join("/", currencyField.Choices) +
                                       " — one catalogue price cannot default both currencies. " +
                                       "Fix: one sales sheet per currency, each with its own snapshotFrom, " +
                                       "or a typed نرخ ثابت هر فروش per row with واحد پول (totals stay split per currency).");
                        var target = spec.Entity(field.SnapshotFromEntity);
                        if (target == null)
                            errors.Add(fat + ": snapshotFrom entity \"" + field.SnapshotFromEntity + "\" does not exist.");
                        else
                        {
                            if (target.Key == entity.Key)
                                errors.Add(fat + ": snapshotFrom cannot target its own entity. Fix: snapshot the catalogue entity's price (e.g. products.sell_price).");
                            if (target.Field(field.SnapshotFromMatchField ?? "") == null)
                                errors.Add(fat + ": snapshotFrom matchField \"" + field.SnapshotFromMatchField + "\" does not exist in '" + target.Key + "'.");
                            var valueField = target.Field(field.SnapshotFromValueField ?? "");
                            if (valueField == null)
                                errors.Add(fat + ": snapshotFrom valueField \"" + field.SnapshotFromValueField + "\" does not exist in '" + target.Key + "'.");
                            else if (!valueField.IsNumeric || valueField.IsComputed)
                                errors.Add(fat + ": snapshotFrom valueField \"" + field.SnapshotFromValueField +
                                           "\" must be a typed numeric catalogue price in '" + target.Key +
                                           "' (e.g. sell_price), not a formula/live pull.");
                            if (!entity.Fields.Any(f => f.Type == "lookup" && f.LookupEntity == target.Key))
                                errors.Add(fat + ": snapshotFrom needs a lookup field in this entity pointing to '" + target.Key + "' first.");
                            else if (!entity.Fields.Any(f => f.Type == "lookup" &&
                                         f.LookupEntity == target.Key &&
                                         f.LookupField == field.SnapshotFromMatchField))
                                errors.Add(fat + ": snapshotFrom matchField \"" + field.SnapshotFromMatchField +
                                           "\" must be the field the lookup to '" + target.Key +
                                           "' offers. Fix: set matchField to that lookup's field.");
                        }
                    }
                    if (field.IsAggregate)
                    {
                        if (field.AggregateBaseField != null &&
                            (entity.Field(field.AggregateBaseField) == null ||
                             !entity.Field(field.AggregateBaseField).IsNumeric ||
                             entity.Field(field.AggregateBaseField).IsComputed))
                            errors.Add(fat + ": aggregate baseField \"" + field.AggregateBaseField +
                                       "\" must be a typed numeric field here (e.g. opening_stock).");
                        if (string.IsNullOrWhiteSpace(field.AggregateSelfMatchField) ||
                            entity.Field(field.AggregateSelfMatchField) == null)
                            errors.Add(fat + ": aggregate selfMatchField must name the key field here " +
                                       "(e.g. \"name\") that movement rows match.");
                        foreach (var term in field.AggregateTerms)
                        {
                            if (term.Sign != 1 && term.Sign != -1)
                                errors.Add(fat + ": aggregate sign must be 1 (in) or -1 (out).");
                            var target = spec.Entity(term.Entity ?? "");
                            if (target == null)
                            {
                                errors.Add(fat + ": aggregate entity \"" + term.Entity + "\" does not exist.");
                                continue;
                            }
                            if (target.Key == entity.Key &&
                                (term.ValueField == null ||
                                 target.Field(term.ValueField) == null ||
                                 target.Field(term.ValueField).IsComputed ||
                                 term.MatchField == field.Key))
                                // Self-aggregate over a TYPED movement column
                                // is the cumulative-register shape (مانده
                                // رخصتی per employee, تحویلخانه موجودی per
                                // جنس) and is not circular; summing a
                                // computed column of the same sheet would be.
                                errors.Add(fat + ": aggregate cannot sum a computed field of its own entity (circular). Fix: sum a typed movement field, or aggregate another entity.");
                            if (target.Field(term.MatchField ?? "") == null)
                                errors.Add(fat + ": aggregate matchField \"" + term.MatchField +
                                           "\" does not exist in '" + target.Key + "'.");
                            // Key-family mismatch (selfMatch id numeric
                            // vs movement lookup of names) makes SUMIFS
                            // match nothing forever: stock never moves
                            // and no expected value can be computed.
                            var selfKey = entity.Field(
                                field.AggregateSelfMatchField ?? "");
                            var matchKey = target.Field(
                                term.MatchField ?? "");
                            if (selfKey != null && matchKey != null &&
                                KeyFamily(selfKey) != null &&
                                KeyFamily(matchKey) != null &&
                                KeyFamily(selfKey) != KeyFamily(matchKey))
                                errors.Add(fat + ": aggregate selfMatchField \"" +
                                    field.AggregateSelfMatchField + "\" (" +
                                    selfKey.Type + ") cannot match matchField \"" +
                                    term.MatchField + "\" (" + matchKey.Type +
                                    ") in '" + target.Key + "' — SUMIFS would " +
                                    "match nothing. Fix: match on the same key " +
                                    "both sides (e.g. selfMatchField \"name\", " +
                                    "matchField the lookup of that name).");
                            if (term.ValueField != null &&
                                (target.Field(term.ValueField) == null ||
                                 !target.Field(term.ValueField).IsNumeric))
                                errors.Add(fat + ": aggregate valueField \"" + term.ValueField +
                                           "\" must be a numeric field in '" + target.Key +
                                           "' (omit it to count rows).");
                            // An aggregate SUMIFS has no currency criteria:
                            // summing a money field of a mixed افغانی/دالر
                            // movement sheet would add currencies together
                            // into one derived balance.
                            if (term.ValueField != null &&
                                target.Field(term.ValueField) != null &&
                                AccountingSemantics.CurrencyField(target) != null &&
                                AccountingSemantics.IsMoneyLike(
                                    target, target.Field(term.ValueField)))
                                errors.Add(fat + ": aggregate sums money field \"" +
                                           term.ValueField + "\" of '" + target.Key +
                                           "', which mixes افغانی/دالر — one derived " +
                                           "total would add currencies together. Fix: " +
                                           "one aggregate field per currency over " +
                                           "single-currency movement sheets, or sum a " +
                                           "quantity field instead.");
                            if (term.ExcludeField != null &&
                                target.Field(term.ExcludeField) == null)
                                errors.Add(fat + ": aggregate excludeField \"" + term.ExcludeField +
                                           "\" does not exist in '" + target.Key + "'.");
                        }
                    }
                    if (field.Type == "formula" && !string.IsNullOrWhiteSpace(field.Formula))
                        ValidateFormula(entity, field, fat, errors);
                }
                // Formula chains are fine ({total} inside {balance}); cycles
                // are not: a={b}+1, b={a}+1 compiles to circular Excel
                // references and every postcondition fails on Windows.
                var acyclic = new HashSet<string>(StringComparer.Ordinal);
                foreach (var field in entity.Fields.Where(f => f.Type == "formula"))
                {
                    var visiting = new HashSet<string>(StringComparer.Ordinal);
                    if (FormulaCycle(entity, field.Key, visiting, acyclic))
                        errors.Add("entity '" + entity.Key + "' field '" + field.Key +
                                   "': formula references form a cycle (" +
                                   string.Join(" -> ", visiting) + "). Fix: compute one of them from typed inputs.");
                }
                ValidateRows(spec, entity, errors);
            }

            // نرخ ثابت هر فروش guard: a live money pull (autoFrom) may be
            // displayed, but it must never feed a total/balance/summary/
            // aggregate — editing the catalogue price would silently
            // rewrite every past sale. Transaction rates snapshot instead.
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields)
                {
                    if (field.AutoFromEntity == null || field.Type != "money")
                        continue;
                    bool feedsTotals = field.Total ||
                        entity.Fields.Any(f => f.Type == "formula" &&
                            (f.Formula ?? "").Contains("{" + field.Key + "}")) ||
                        spec.Entities.Any(e => e.Fields.Any(f => f.IsAggregate &&
                            f.AggregateTerms.Any(t => t.Entity == entity.Key &&
                                                      t.ValueField == field.Key))) ||
                        (spec.Summary != null && spec.Summary.Metrics.Any(m =>
                            m.Entity == entity.Key &&
                            (m.Field == field.Key || m.SumField == field.Key) &&
                            (m.Aggregate == "sum" || m.Aggregate == "average" ||
                             m.Aggregate == "sumif")));
                    if (feedsTotals)
                        errors.Add("entity '" + entity.Key + "' field '" + field.Key +
                                   "': live autoFrom money pull feeds a total — changing the catalogue price would rewrite past rows. " +
                                   "Fix: use \"snapshotFrom\":{\"entity\":\"" + field.AutoFromEntity +
                                   "\",\"matchField\":\"" + field.AutoFromMatchField +
                                   "\",\"valueField\":\"" + field.AutoFromValueField +
                                   "\"} (نرخ ثابت هر فروش) so each row stores its own rate, totals read the snapshot, " +
                                   "and the inserted نرخ فعلی column defaults new rows; autoFrom stays for live display only.");
                }

            if (spec.Summary != null)
            {
                if (!IsValidSheetName(spec.Summary.Sheet))
                    errors.Add("summary.sheet \"" + Short(spec.Summary.Sheet) + "\" is invalid.");
                else if (sheetNames.Contains(spec.Summary.Sheet))
                    errors.Add("summary.sheet \"" + Short(spec.Summary.Sheet) + "\" collides with an entity sheet. Fix: rename one.");
                if (IsReservedSheetName(spec.Summary.Sheet) ||
                    string.Equals(spec.Summary.Sheet, ListsSheetName(spec), StringComparison.OrdinalIgnoreCase))
                    errors.Add("summary.sheet \"" + Short(spec.Summary.Sheet) + "\" is reserved or collides with the " +
                               "reference-lists sheet. Fix: rename the summary sheet.");
                if ((spec.Summary.Title ?? "").Length > 120 || HasUnsafeText(spec.Summary.Title) ||
                    FormulaLikeText(spec.Summary.Title))
                    errors.Add("summary.title must be plain text of at most 120 characters.");
                foreach (var metric in spec.Summary.Metrics)
                {
                    if (string.IsNullOrWhiteSpace(metric.Label) || metric.Label.Length > 120 ||
                        HasUnsafeText(metric.Label) ||
                        FormulaLikeText(metric.Label))
                        errors.Add("summary metric label must be plain text of 1-120 characters.");
                    if ((metric.Criteria ?? "").Length > 200 || HasUnsafeText(metric.Criteria))
                        errors.Add("summary metric \"" + Short(metric.Label) +
                                   "\": criteria must be plain text of at most 200 characters.");
                    foreach (string text in new[] { metric.Label, metric.Criteria })
                    {
                        string metricReplacement;
                        string metricForbidden = AfghanIntent.ForbiddenTermIn(text, out metricReplacement);
                        if (metricForbidden != null)
                            errors.Add("summary metric \"" + metric.Label + "\": \"" + metricForbidden +
                                       "\" is not the Afghan Dari term. Fix: use \"" + metricReplacement + "\".");
                    }
                    var entity = spec.Entity(metric.Entity ?? "");
                    if (entity == null) { errors.Add("summary metric \"" + metric.Label + "\": unknown entity \"" + metric.Entity + "\"."); continue; }
                    if (!new[] { "count", "sum", "average", "countif", "sumif" }.Contains(metric.Aggregate))
                        errors.Add("summary metric \"" + metric.Label + "\": aggregate must be count|sum|average|countif|sumif.");
                    if ((metric.Aggregate == "countif" || metric.Aggregate == "sumif") &&
                        (string.IsNullOrWhiteSpace(metric.Criteria) || entity.Field(metric.Field ?? "") == null))
                        errors.Add("summary metric \"" + metric.Label + "\": countif/sumif need field (criteria column) and criteria text.");
                    // Fold-canonicalise criteria like sample choice
                    // values: «لغو شده»/«برگشتي»/«افغانى» criteria
                    // matched zero rows in Excel (codepoint compare)
                    // and the summary silently showed 0.
                    if ((metric.Aggregate == "countif" ||
                         metric.Aggregate == "sumif") &&
                        entity.Field(metric.Field ?? "") != null &&
                        !string.IsNullOrWhiteSpace(metric.Criteria))
                    {
                        var criteriaField = entity.Field(metric.Field);
                        string canonical = criteriaField.Choices == null
                            ? null
                            : criteriaField.Choices.FirstOrDefault(c =>
                                FoldKey(c) == FoldKey(metric.Criteria));
                        // Text/lookup criteria have no choice list:
                        // canonicalise against the sample spellings
                        // actually in the column (لغو شده criteria vs
                        // لغو‌شده cells matched zero rows), then known
                        // currency names (افغاني -> افغانی).
                        if (canonical == null)
                            canonical = entity.Rows
                                .Select(r => r[metric.Field])
                                .Where(t => t != null &&
                                    t.Type == JTokenType.String)
                                .Select(t => (string)t)
                                .FirstOrDefault(v =>
                                    FoldKey(v) == FoldKey(metric.Criteria));
                        if (canonical == null)
                            canonical = new[] { "افغانی", "دالر", "کلدار" }
                                .FirstOrDefault(v =>
                                    FoldKey(v) == FoldKey(metric.Criteria));
                        metric.Criteria = canonical ??
                            JalaliCalendar.NormalizeDigits(
                                metric.Criteria.Trim());
                    }
                    if (metric.Aggregate == "sumif" &&
                        (entity.Field(metric.SumField ?? "") == null || !entity.Field(metric.SumField).IsNumeric))
                        errors.Add("summary metric \"" + metric.Label + "\": sumif needs a numeric sumField.");
                    // A sumif on any field other than واحد پول itself
                    // (e.g. status=تکمیل) still sums every currency in a
                    // mixed sheet together.
                    if (metric.Aggregate == "sumif" &&
                        entity.Field(metric.SumField ?? "") != null)
                    {
                        var currencyField = AccountingSemantics.CurrencyField(entity);
                        if (currencyField != null &&
                            metric.Field != currencyField.Key &&
                            AccountingSemantics.IsMoneyLike(
                                entity, entity.Field(metric.SumField)))
                            errors.Add("summary metric \"" + metric.Label + "\": '" +
                                       entity.Key + "' mixes currencies; this sumif " +
                                       "would add افغانی and دالر together. Fix: one " +
                                       "sumif metric per currency (field \"" +
                                       currencyField.Key + "\", criteria the " +
                                       "currency, sumField \"" + metric.SumField + "\").");
                    }
                    if (metric.Aggregate == "sum" || metric.Aggregate == "average")
                    {
                        var field = entity.Field(metric.Field ?? "");
                        var currencyField = AccountingSemantics.CurrencyField(entity);
                        if (field != null && currencyField != null &&
                            AccountingSemantics.IsMoneyLike(entity, field))
                            errors.Add("summary metric \"" + metric.Label + "\": '" + entity.Key +
                                       "' mixes currencies; a plain " + metric.Aggregate +
                                       " would add افغانی and دالر together. Fix: one sumif " +
                                       "metric per currency (field \"" + currencyField.Key +
                                       "\", criteria the currency, sumField \"" + field.Key + "\").");
                        if (field == null)
                            errors.Add("summary metric \"" + metric.Label + "\": field \"" + metric.Field + "\" does not exist in '" + entity.Key + "'.");
                        else if (!field.IsNumeric)
                            errors.Add("summary metric \"" + metric.Label + "\": field '" + field.Key + "' is not numeric, cannot " + metric.Aggregate + ".");
                    }
                }
            }

            // Dependency cycles would make sheet creation order impossible.
            var order = DependencyOrder(spec);
            if (order == null)
                errors.Add("lookup/autoFrom/snapshotFrom references form a cycle. Fix: make one direction a plain text/choice field.");
        }

        private static void ValidateFormula(DbEntity entity, DbField field, string fat, List<string> errors)
        {
            string formula = field.Formula.Trim();
            if (formula.Length > MaxFormulaChars)
            {
                errors.Add(fat + ": formula is " + formula.Length + " characters; at most " +
                           MaxFormulaChars + ". Fix: split it into chained formula fields.");
                return;
            }
            // Nesting/unary depth drives recursive evaluation of the sample
            // value; an unbounded "((((...{fee}...))))" would overflow the
            // stack inside Office instead of returning a repair hint.
            int depth = 0, maxDepth = 0, unaryRun = 0, maxUnary = 0;
            foreach (char ch in formula)
            {
                if (ch == '(') { depth++; if (depth > maxDepth) maxDepth = depth; }
                else if (ch == ')') depth--;
                if (ch == '-' || ch == '+') { unaryRun++; if (unaryRun > maxUnary) maxUnary = unaryRun; }
                else if (!char.IsWhiteSpace(ch)) unaryRun = 0;
            }
            if (maxDepth > 32 || maxUnary > 32)
            {
                errors.Add(fat + ": formula nesting is too deep. Fix: split it into chained formula fields.");
                return;
            }
            foreach (Match literal in Regex.Matches(formula, @"[0-9][0-9.]*"))
                if (literal.Value.Length > 20)
                {
                    errors.Add(fat + ": numeric literal \"" + Short(literal.Value) +
                               "\" is too large. Fix: use realistic amounts (at most 15 significant digits).");
                    return;
                }
            var placeholders = PlaceholderRegex.Matches(formula).Cast<Match>()
                .Select(m => m.Groups[1].Value).Distinct().ToList();
            if (placeholders.Count == 0)
                errors.Add(fat + ": formula must reference fields like {fee}-{paid}; code computes cell addresses.");
            foreach (string key in placeholders)
            {
                var target = entity.Field(key);
                if (target == null)
                    errors.Add(fat + ": formula references unknown field {" + key + "}. Fields here: " +
                               string.Join(", ", entity.Fields.Select(f => f.Key)) + ".");
                else if (!target.IsNumeric)
                    errors.Add(fat + ": formula field {" + key + "} is type " + target.Type + ", not numeric.");
                else if (key == field.Key)
                    errors.Add(fat + ": formula cannot reference itself.");
            }
            string stripped = PlaceholderRegex.Replace(formula, "0");
            if (!Regex.IsMatch(stripped, @"^[0-9\.\+\-\*/\(\)\s]+$"))
                errors.Add(fat + ": formula may only use {field} placeholders, numbers and + - * / ( ). " +
                           "Do not write Excel functions or cell addresses; code generates them.");
            else if (!IsWellFormedArithmetic(formula))
                // Character whitelist alone let "{fee}+", "{fee} {paid}",
                // "({fee}" and "1.2.3*{fee}" compile into invalid Excel
                // formulas that only failed inside Office.
                errors.Add(fat + ": formula is not well-formed arithmetic. Fix: e.g. \"{fee}-{paid}\" " +
                           "or \"{qty}*{rate}\" (balanced parentheses, an operator between values).");
        }

        /// <summary>Grammar check: operands (placeholder/number) joined by
        /// binary + - * /, unary +/-, balanced parentheses. No evaluation.</summary>
        private static bool IsWellFormedArithmetic(string formula)
        {
            int i = 0, depth = 0;
            bool expectOperand = true;
            while (i < formula.Length)
            {
                char c = formula[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (expectOperand)
                {
                    if (c == '+' || c == '-') { i++; continue; }
                    if (c == '(') { depth++; i++; continue; }
                    if (c == '{')
                    {
                        var match = PlaceholderRegex.Match(formula, i);
                        if (!match.Success || match.Index != i) return false;
                        i += match.Length;
                        expectOperand = false;
                        continue;
                    }
                    if (char.IsDigit(c) || c == '.')
                    {
                        int dots = 0, digits = 0;
                        while (i < formula.Length &&
                               (char.IsDigit(formula[i]) || formula[i] == '.'))
                        {
                            if (formula[i] == '.') dots++; else digits++;
                            i++;
                        }
                        if (dots > 1 || digits == 0) return false;
                        expectOperand = false;
                        continue;
                    }
                    return false;
                }
                if (c == '+' || c == '-' || c == '*' || c == '/')
                { i++; expectOperand = true; continue; }
                if (c == ')')
                {
                    if (--depth < 0) return false;
                    i++;
                    continue;
                }
                return false;
            }
            return !expectOperand && depth == 0;
        }

        private static bool FormulaCycle(DbEntity entity, string key,
            HashSet<string> visiting, HashSet<string> acyclic)
        {
            if (acyclic.Contains(key)) return false;
            if (!visiting.Add(key)) return true;
            var field = entity.Field(key);
            if (field != null && field.Type == "formula" && !string.IsNullOrWhiteSpace(field.Formula))
                // Distinct placeholders + memoized acyclic fields: a formula
                // repeating {b} 80 times chained over 15 fields otherwise
                // recurses exponentially and hangs validation.
                foreach (string dep in PlaceholderRegex.Matches(field.Formula)
                             .Cast<Match>().Select(m => m.Groups[1].Value).Distinct())
                    if (FormulaCycle(entity, dep, visiting, acyclic)) return true;
            visiting.Remove(key);
            acyclic.Add(key);
            return false;
        }

        /// <summary>Comparison fold for headers/choices/keys: Arabic
        /// ي ك ة ى to Dari ی ک ه ی, ZWNJ to space, tatweel dropped,
        /// Persian/Arabic digits to ASCII, whitespace collapsed,
        /// Latin lowercased. Punctuation is kept — "روغن 10*40" and
        /// "روغن 10 40" are different goods.</summary>
        internal static string FoldKey(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string folded = JalaliCalendar.NormalizeDigits(text.Trim());
            var sb = new System.Text.StringBuilder(folded.Length);
            bool pendingSpace = false;
            foreach (char raw in folded)
            {
                char c = raw;
                switch (c)
                {
                    case 'ي': case 'ى': case 'ئ': c = 'ی'; break;
                    case 'ك': c = 'ک'; break;
                    case 'ة': c = 'ه'; break;
                    case 'ؤ': c = 'و'; break;
                    case 'ـ': continue; // tatweel
                }
                if (c == '\u200C' || char.IsWhiteSpace(c))
                {
                    pendingSpace = sb.Length > 0;
                    continue;
                }
                if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        /// <summary>Sample amount written as text by a weak model:
        /// Persian/Arabic digits, thousands separators (comma, ٬,
        /// space), Arabic decimal ٫, and a currency word/symbol at
        /// either end. Strict shape otherwise — a percent, a range or
        /// words do not coerce.</summary>
        internal static bool TryCoerceSampleNumber(string text, out double amount)
        {
            amount = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string v = text.Trim();
            string[] units = { "افغانی", "افغاني", "افغانى", "دالر",
                               "کلدار", "\u0643لدار",
                               "AFN", "USD", "PKR", "؋", "$" };
            bool stripped = true;
            while (stripped)
            {
                stripped = false;
                foreach (string unit in units)
                {
                    if (v.StartsWith(unit, StringComparison.OrdinalIgnoreCase))
                    { v = v.Substring(unit.Length).Trim(); stripped = true; }
                    if (v.EndsWith(unit, StringComparison.OrdinalIgnoreCase))
                    { v = v.Substring(0, v.Length - unit.Length).Trim(); stripped = true; }
                }
            }
            v = JalaliCalendar.NormalizeDigits(v)
                .Replace('٫', '.').Replace("٬", "").Replace(",", "")
                .Replace(" ", "").Replace("\u00A0", "")
                .Replace('−', '-');
            if (!Regex.IsMatch(v, @"^[+-]?(\d+(\.\d*)?|\.\d+)([eE][+-]?\d+)?$"))
                return false;
            return double.TryParse(v, NumberStyles.Float,
                       CultureInfo.InvariantCulture, out amount) &&
                   !double.IsNaN(amount) && !double.IsInfinity(amount) &&
                   Math.Abs(amount) <= 999999999999999d;
        }

        /// <summary>One stored phone shape: 07xx xxx xxx, whatever
        /// form (+93, 0093, Persian digits) the sample arrived in.
        /// Caller has already validated with AfghanReference.IsPhone.</summary>
        internal static string CanonicalPhone(string value)
        {
            string compact = JalaliCalendar.NormalizeDigits(value ?? "")
                .Replace(" ", "").Replace("-", "")
                .Replace("(", "").Replace(")", "");
            if (compact.StartsWith("+93")) compact = compact.Substring(3);
            else if (compact.StartsWith("0093")) compact = compact.Substring(4);
            if (!compact.StartsWith("0")) compact = "0" + compact;
            return compact.Substring(0, 4) + " " +
                   compact.Substring(4, 3) + " " + compact.Substring(7);
        }

        private static void ValidateRows(DatabaseSpec spec, DbEntity entity, List<string> errors)
        {
            // Field index once per entity: entity.Field() is a linear
            // scan, so rows x properties x fields was cubic-ish on the
            // largest valid specs (20 rows x 16 fields). First field
            // wins a duplicate key, exactly as Field() returns it.
            var fieldByKey = new Dictionary<string, DbField>(StringComparer.Ordinal);
            foreach (var f in entity.Fields)
                if (f != null && f.Key != null && !fieldByKey.ContainsKey(f.Key))
                    fieldByKey[f.Key] = f;
            string fieldList = null; // built lazily, only for error text
            for (int r = 0; r < entity.Rows.Count; r++)
            {
                var row = entity.Rows[r];
                if (row.Count > 64)
                {
                    errors.Add("entity '" + entity.Key + "' rows[" + r + "] has " + row.Count +
                               " properties; a row is keyed by field key (at most " + MaxFields + " fields).");
                    continue;
                }
                foreach (var property in row.Properties())
                {
                    DbField field;
                    fieldByKey.TryGetValue(property.Name, out field);
                    string at = "entity '" + entity.Key + "' rows[" + r + "]." + property.Name;
                    if (field == null)
                    {
                        if (fieldList == null)
                            fieldList = string.Join(", ",
                                entity.Fields.Select(f => f.Key));
                        errors.Add(at + ": unknown field key. Fields here: " +
                                   fieldList + ".");
                        continue;
                    }
                    if (field.IsComputed)
                    {
                        errors.Add(at + ": computed field (" + field.Type + ") must not appear in sample rows; code generates it.");
                        continue;
                    }
                    var value = property.Value;
                    if (value.Type == JTokenType.Null) continue;
                    if (value.Type == JTokenType.Object || value.Type == JTokenType.Array)
                    {
                        errors.Add(at + ": value must be a scalar (text or number), not an object/array.");
                        continue;
                    }
                    if (value.Type == JTokenType.String)
                    {
                        string text = (string)value;
                        if (text.Length > MaxSampleTextChars)
                            errors.Add(at + ": sample text is " + text.Length + " characters; at most " +
                                       MaxSampleTextChars + ". Fix: short example values only.");
                        if (HasUnsafeText(text))
                            errors.Add(at + ": sample text contains control or bidi-override characters. Fix: plain text only.");
                        // Sample data is data, never a formula: a leading '='
                        // would otherwise fail (or worse, calculate) in Excel.
                        if (text.TrimStart().StartsWith("=", StringComparison.Ordinal))
                            errors.Add(at + ": sample text must not start with '=' (it would be read as a formula). " +
                                       "Fix: write the value without the '='.");
                    }
                    switch (field.Type)
                    {
                        case "number":
                        case "money":
                            // Weak models emit amounts as text —
                            // "۱۲۵۰", "1,250", "۱۲٫۵", "1250 افغانی" —
                            // and a repair round for that alone burns
                            // the retry budget. Coerce what parses
                            // unambiguously; anything else still errors.
                            if (value.Type == JTokenType.String)
                            {
                                double coerced;
                                if (TryCoerceSampleNumber((string)value, out coerced))
                                {
                                    property.Value = coerced == Math.Truncate(coerced) &&
                                                     Math.Abs(coerced) < 9e15
                                        ? new JValue((long)coerced)
                                        : new JValue(coerced);
                                    value = property.Value;
                                }
                            }
                            if (value.Type != JTokenType.Integer && value.Type != JTokenType.Float)
                                errors.Add(at + ": must be a JSON number, not text.");
                            else
                            {
                                double amount;
                                try { amount = Convert.ToDouble(value, CultureInfo.InvariantCulture); }
                                catch { amount = double.NaN; }
                                if (double.IsNaN(amount) || double.IsInfinity(amount) ||
                                    Math.Abs(amount) > 999999999999999d)
                                    errors.Add(at + ": number is not finite or exceeds Excel's 15-digit precision. " +
                                               "Fix: use a realistic amount.");
                            }
                            break;
                        case "text":
                            if (value.Type != JTokenType.String)
                                errors.Add(at + ": must be a JSON string.");
                            break;
                        case "jalali-date":
                            int y, m, d;
                            if (value.Type != JTokenType.String || !JalaliCalendar.TryParse((string)value, out y, out m, out d))
                                errors.Add(at + ": must be a Jalali date string like \"1403/07/15\".");
                            break;
                        case "date":
                            DateTime parsed;
                            if (value.Type != JTokenType.String ||
                                !DateTime.TryParseExact((string)value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                                errors.Add(at + ": must be an ISO date string \"yyyy-MM-dd\".");
                            else if (parsed < new DateTime(1900, 1, 1))
                                // Excel serial dates start 1900-01-01; an
                                // earlier date would land as a negative
                                // serial showing ####, not the typed date.
                                errors.Add(at + ": Gregorian date must be on or after " +
                                           "1900-01-01 (Excel cannot store earlier dates). " +
                                           "Fix: use a jalali-date field for historical dates.");
                            break;
                        case "choice":
                            if (value.Type != JTokenType.String)
                                errors.Add(at + ": must be one of the choice strings.");
                            else if (field.Choices != null &&
                                     !field.Choices.Contains((string)value))
                            {
                                // "افغانى" (Arabic ي) or "پرداخت شده"
                                // (space for ZWNJ) is the same choice
                                // to the model but a different string
                                // to Excel: SUMIFS on "افغانی" would
                                // never count the row. Canonicalise
                                // to the choice spelling instead of
                                // rejecting the whole spec.
                                string canonical = field.Choices.FirstOrDefault(
                                    c => FoldKey(c) == FoldKey((string)value));
                                if (canonical != null) property.Value = canonical;
                                else
                                    errors.Add(at + ": \"" + Short((string)value) + "\" is not one of the choices for this field.");
                            }
                            break;
                        case "phone":
                            // Afghan mobile shape only (07xx / +93 7xx); the
                            // reference validator existed but was never wired
                            // into spec validation, so bad sample phones
                            // reached sheets unchecked.
                            if (value.Type != JTokenType.String || !AfghanReference.IsPhone((string)value))
                                errors.Add(at + ": must be an Afghan mobile like \"0700 123 456\" or \"+93 700 123 456\".");
                            else
                                // Store one canonical shape: Persian
                                // digits / +93 / bare 7xx samples sat
                                // next to typed 07xx rows as different
                                // text, breaking search and dedupe.
                                property.Value = CanonicalPhone((string)value);
                            break;
                        case "lookup":
                            if (value.Type != JTokenType.String)
                                errors.Add(at + ": must be a JSON string matching the lookup list.");
                            var target = spec.Entity(field.LookupEntity ?? "");
                            if (target != null && target.Rows.Count > 0)
                            {
                                var known = target.Rows
                                    .Select(tr => tr[field.LookupField] == null ? null : tr[field.LookupField].ToString())
                                    .Where(v => v != null).ToList();
                                // Excel MATCH is case-insensitive for
                                // text but ي/ی are different strings:
                                // canonicalise the sample to the known
                                // spelling so the pull actually matches.
                                string canonical = known.FirstOrDefault(
                                    v => FoldKey(v) == FoldKey(value.ToString()));
                                if (canonical != null &&
                                    value.Type == JTokenType.String)
                                    property.Value = canonical;
                                if (known.Count > 0 && canonical == null)
                                    errors.Add(at + ": lookup value \"" + Short(value.ToString()) + "\" does not match any sample " +
                                               field.LookupField + " in entity '" + target.Key + "' (" + string.Join(", ", known.Take(5)) + ").");
                            }
                            break;
                    }
                }
            }
        }

        // Aggregate match-key family: numeric keys (id/number/money)
        // never SUMIFS-match text keys (text/lookup/choice/phone/
        // dates) in Excel. Formula keys are unknown — skip.
        private static string KeyFamily(DbField field)
        {
            switch (field.Type)
            {
                // Gregorian date cells are Excel serials (numeric);
                // jalali-date cells are canonical text. Mixing them
                // in SUMIFS matches nothing either way round.
                case "id": case "number": case "money":
                case "date": return "numeric";
                case "text": case "lookup": case "choice":
                case "phone": case "jalali-date":
                    return "text";
                default: return null;
            }
        }

        /// <summary>Entities ordered so lookup/autoFrom/snapshotFrom targets are created first; null on cycle.</summary>
        public static List<DbEntity> DependencyOrder(DatabaseSpec spec)
        {
            var result = new List<DbEntity>();
            var state = new Dictionary<string, int>(StringComparer.Ordinal); // 1=visiting 2=done
            foreach (var entity in spec.Entities)
                if (!Visit(spec, entity, state, result)) return null;
            return result;
        }

        private static bool Visit(DatabaseSpec spec, DbEntity entity, Dictionary<string, int> state, List<DbEntity> result)
        {
            int mark;
            if (state.TryGetValue(entity.Key, out mark)) return mark == 2;
            state[entity.Key] = 1;
            foreach (var field in entity.Fields)
            {
                foreach (string dep in new[]
                         {
                             field.Type == "lookup" ? field.LookupEntity : null,
                             field.AutoFromEntity, field.SnapshotFromEntity
                         })
                {
                    if (string.IsNullOrEmpty(dep) || dep == entity.Key) continue;
                    var target = spec.Entity(dep);
                    if (target != null && !Visit(spec, target, state, result)) return false;
                }
            }
            state[entity.Key] = 2;
            result.Add(entity);
            return true;
        }

        // Text Excel/the table builder would read as a formula when
        // written as a literal cell (labels, titles, choices, metric
        // labels): rejected at parse time with a repair hint instead
        // of failing mid-build after earlier sheets exist.
        internal static bool FormulaLikeText(string text)
        {
            return text != null &&
                text.TrimStart().StartsWith("=", StringComparison.Ordinal);
        }

        public static bool IsValidSheetName(string name)
        {
            // Excel silently trims padded names, which would turn two
            // distinct spec sheets into one real sheet; bidi-override and
            // other format characters spoof the visible name. ZWNJ/ZWJ are
            // legitimate Persian orthography and stay allowed.
            return !string.IsNullOrWhiteSpace(name) && name.Length <= 31 &&
                   name == name.Trim() &&
                   name.IndexOfAny(new[] { ':', '\\', '/', '?', '*', '[', ']' }) < 0 &&
                   !name.StartsWith("'") && !name.EndsWith("'") && !HasUnsafeText(name);
        }

        private static string ListsSheetName(DatabaseSpec spec)
        {
            return spec.IsPersian ? "فهرست‌ها" : "Lists";
        }

        private static bool IsReservedSheetName(string name)
        {
            // The one worksheet name Excel itself reserves (change tracking).
            return string.Equals(name, "History", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Control characters, bidi overrides/isolates/marks, BOM/soft-hyphen
        /// and lone surrogates: none of these may reach a sheet name, heading
        /// or sample cell, where they spoof visible text or break COM string
        /// conversion. ZWNJ (U+200C) and ZWJ (U+200D) are required for
        /// correct Persian spelling and are deliberately allowed.
        /// </summary>
        public static bool HasUnsafeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsControl(c)) return true;
                if (c >= '\u202A' && c <= '\u202E') return true;   // bidi embeddings/overrides
                if (c >= '\u2066' && c <= '\u2069') return true;   // bidi isolates
                if (c == '\u200E' || c == '\u200F' || c == '\u061C') return true; // directional marks
                if (c == '\uFEFF' || c == '\u00AD') return true;   // BOM / soft hyphen
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1])) return true;
                    i++;
                }
                else if (char.IsLowSurrogate(c)) return true;
            }
            return false;
        }

        /// <summary>Bounded echo of model-supplied text inside repair hints.</summary>
        private static string Short(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string flat = text.Replace('\r', ' ').Replace('\n', ' ');
            return flat.Length <= 60 ? flat : flat.Substring(0, 60) + "…";
        }

        private static string Str(JObject obj, string key, string fallback,
            List<string> errors, string at)
        {
            var token = obj == null ? null : obj[key];
            if (token == null || token.Type == JTokenType.Null) return fallback;
            if (token.Type != JTokenType.String)
            {
                // Never stringify an object/array/number into a title, label
                // or key: that silently builds a sheet the model did not ask
                // for. Name the mistake so the model can repair it.
                errors.Add(at + " must be a JSON string.");
                return fallback;
            }
            return (string)token;
        }

        private static string StrScalar(JObject obj, string key,
            List<string> errors, string at)
        {
            var token = obj == null ? null : obj[key];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type == JTokenType.String) return (string)token;
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
                return token.ToString();
            errors.Add(at + " must be text or a number.");
            return null;
        }

        private static bool Bool(JObject obj, string key, bool fallback, List<string> errors, string at)
        {
            var token = obj[key];
            if (token == null || token.Type == JTokenType.Null) return fallback;
            if (token.Type == JTokenType.Boolean) return (bool)token;
            // Weak models emit "true"/1/yes (Ali bug file: sampleData
            // rejected twice, burning slow rounds). Coerce, don't reject.
            string text = token.Type == JTokenType.String ? ((string)token ?? "").Trim().ToLowerInvariant() : null;
            if (text == "true" || text == "yes" || text == "1" || text == "on" || text == "بلی" || text == "بله") return true;
            if (text == "false" || text == "no" || text == "0" || text == "off" || text == "نخیر" || text == "نه") return false;
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float) return (double)token != 0;
            errors.Add(at + " must be true or false."); return fallback;
        }

        private static int Int(JObject obj, string key, int fallback, List<string> errors, string at)
        {
            var token = obj[key];
            if (token == null || token.Type == JTokenType.Null)
                return fallback;
            if (token.Type == JTokenType.String || token.Type == JTokenType.Float)
            {
                double parsed;
                // Persian AND Arabic-Indic digits (٢٠٠), like every
                // other numeric path via NormalizeDigits.
                string digits = JalaliCalendar.NormalizeDigits(
                    token.ToString());
                if (double.TryParse(digits, System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture, out parsed) &&
                    parsed == Math.Floor(parsed) && Math.Abs(parsed) < 2147483647)
                    return (int)parsed;
            }
            if (token.Type != JTokenType.Integer) { errors.Add(at + " must be an integer."); return fallback; }
            long value;
            try { value = (long)token; }
            catch { errors.Add(at + " is out of range."); return fallback; }
            if (value < int.MinValue || value > int.MaxValue)
            {
                errors.Add(at + " is out of range (got " + value + ").");
                return fallback;
            }
            return (int)value;
        }
    }

    /// <summary>
    /// Bounded spec-repair budget, enforced in code (not only in the prompt):
    /// a weak model gets at most MaxAttempts build_database spec submissions
    /// per request. Each SPEC ERRORS reply names the attempt left; when the
    /// budget is exhausted the tool tells the model to stop and report
    /// instead of looping. Reset per request by the tool executor.
    /// </summary>
    public sealed class SpecRetryBudget
    {
        public const int MaxAttempts = 3;
        private int _used;

        public int Used { get { return _used; } }
        public int Remaining { get { return Math.Max(0, MaxAttempts - _used); } }
        public bool Exhausted { get { return _used >= MaxAttempts; } }

        /// <summary>Records one spec submission; false when over budget.</summary>
        public bool TryConsume()
        {
            if (Exhausted) return false;
            _used++;
            return true;
        }

        public void Reset() { _used = 0; }

        public string ExhaustedText()
        {
            return "SPEC RETRY BUDGET EXHAUSTED (" + MaxAttempts +
                   " build_database attempts this request). Stop: do not call build_database again. " +
                   "Tell the user the database was not built, quote the last spec errors, and ask them to " +
                   "simplify the request or pick a template (school, clinic, attendance_payroll, shop, " +
                   "fuel_station, gold_shop, grocery, pharmacy, mobile_shop, restaurant).";
        }
    }
}
