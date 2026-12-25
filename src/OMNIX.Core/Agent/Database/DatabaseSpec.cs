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
        /// <summary>Blank reads as zero inside formulas (paid, discount,
        /// stone_weight…): leaving پرداخت‌شده blank is the natural way
        /// to write "nothing paid yet", and blanking the whole balance
        /// understated debt in every total. Explicit "optionalZero"
        /// in the spec, or a known optional key (see parser).</summary>
        public bool OptionalZero;
        /// <summary>Spec explicitly set optionalZero/unique: Normalize
        /// must not override an explicit false with the known-key
        /// default (paid optionalZero:false was silently re-enabled).</summary>
        public bool OptionalZeroSet;
        public bool UniqueSet;
        /// <summary>Values must be unique in the column (IMEI): the
        /// compiler adds a duplicate-highlight conditional format.</summary>
        public bool Unique;
        public List<string> Choices;   // null unless choice; "provinces" resolved at parse time
        public bool ChoicesAreProvinces;
        public string LookupEntity;    // lookup: target entity key
        public string LookupPrimitive; // lookup: target primitive id (resolved in Normalize)
        public string[] LookupPrimitiveAlternatives; // fallback digits, e.g. attendance -> employee|gov_employee
        public string LookupField;     // lookup: target field key whose values are offered
        public string Formula;         // formula: arithmetic over {fieldKey} placeholders
        public string AutoFromEntity;  // autoFrom: live INDEX/MATCH pull (display only for money)
        public string AutoFromPrimitive; // primitive target id (resolved in Normalize)
        public string AutoFromMatchField;
        public string AutoFromValueField;
        // Composite key second dimension (name+unit): AlsoMatchField
        // names the field on the catalogue entity, AlsoSelfField the
        // field here whose cell must also match — برنج in سیر and برنج
        // in کیلو are two catalogue rows with two rates.
        public string AutoFromAlsoMatchField;
        public string AutoFromAlsoSelfField;
        // Third dimension (batch): same medicine+unit in two batches
        // are two catalogue rows with two rates/expiries, exactly as
        // aggregate also2* already treats stock.
        public string AutoFromAlso2MatchField;
        public string AutoFromAlso2SelfField;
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
        public string SnapshotAlsoMatchField; // composite key, as AutoFromAlso*
        public string SnapshotAlsoSelfField;
        public string SnapshotAlso2MatchField; // third dimension (batch)
        public string SnapshotAlso2SelfField;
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
        // Extra equality matches beyond the main key, as
        // (movement field -> same-row field) pairs: leave balance
        // matches employee AND year AND leave_type (one annual
        // entitlement per type, never last year's days), warehouse
        // on-hand matches item AND unit (بسته never merges دانه).
        public List<KeyValuePair<string, string>> ExtraMatches;
        public string AlsoMatchField;
        public string AlsoSelfField;
        public string Also2MatchField;
        public string Also2SelfField;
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
            "لغو", "لغوشده", "لغو‌شده", "لغو شده", "برگشتی", "برگشت",
            "مسترد", "فسخ‌شده", "فسخ شده", "فسخ", "باطل", "نامعتبر", "کنسل", "رد",
            "ردشده", "رد شده", "رد‌شده", "تأیید نشده", "تأییدنشده", "منظور نشده",
            "مرجوعی", "حذف‌شده", "حذف شده", "حذف",
            // Departed staff / dead assets: منفک/تقاعدی/ترک وظیفه
            // salaries inflated مجموع معاش like لغو rows once did.
            "منفک", "تقاعدی", "ترک وظیفه", "از کار افتاده",
            "cancelled", "canceled", "returned", "refunded", "rejected", "void",
            "voided", "annulled", "deleted"
        };
        private static readonly string[] CurrencyValues =
            { "افغانی", "دالر", "دلار", "کلدار", "روپیه", "یورو", "درهم", "تومان",
              "ریال", "پوند", "afn", "usd", "pkr", "eur", "aed", "gbp",
              "euro", "dirham",
              "toman", "pound", "afghani", "dollar", "rupee", "؋", "$",
              "€", "£" };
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

        /// <summary>One status choice is cancelled-like: folded
        /// exact, or the cancelled word followed by a qualifier
        /// (لغو‌شده توسط مشتری, Cancelled by user). Word-boundary
        /// prefix only, so ردیف/مردود never match رد.</summary>
        private static bool IsExcludedChoice(string choice)
        {
            string f = Fold((choice ?? "").Trim());
            if (f.Length == 0) return false;
            foreach (string v in ExcludedValues)
            {
                string fv = Fold(v);
                if (f == fv) return true;
                if (f.StartsWith(fv) &&
                    f.Length > fv.Length &&
                    !char.IsLetterOrDigit(f[fv.Length]))
                {
                    // Negated qualifier = live row, not cancelled:
                    // لغو نشده / حذف نشده / رد نشده / "cancelled: no"
                    // matched the لغو/حذف/رد prefix and vanished from
                    // every total. Exact entries above (تأیید نشده,
                    // منظور نشده) stay excluded; only the qualifier
                    // form is negation-guarded.
                    string qualifier = f.Substring(fv.Length)
                        .Trim(' ', '-', '(', ')', ':', '：');
                    if (qualifier.StartsWith("نشده", StringComparison.Ordinal) ||
                        qualifier.StartsWith("نیست", StringComparison.Ordinal) ||
                        qualifier.StartsWith("نبود", StringComparison.Ordinal) ||
                        qualifier.StartsWith("not ", StringComparison.Ordinal) ||
                        qualifier == "not" || qualifier == "no")
                        continue;
                    return true;
                }
            }
            return false;
        }

        /// <summary>Excluded (cancelled-like) choices of one field, or empty.</summary>
        public static string[] ExcludedValuesFor(DbField field)
        {
            if (field == null || field.Type != "choice" || field.Choices == null)
                return new string[0];
            var found = field.Choices.Where(IsExcludedChoice).ToList();
            // Approval workflow (تأیید/منظور + رد + در انتظار): a pending
            // request is not yet money. Dari forms تأیید‌شده/ردشده/
            // در انتظار تأیید are the common spellings; تأیید نشده is
            // rejected, never the approval.
            bool approval = field.Choices.Any(c =>
                {
                    string t = (c ?? "").Trim();
                    return !t.Contains("نشده") &&
                        (t.Contains("تأیید") || t.Contains("منظور") ||
                         t.IndexOf("approved",
                             StringComparison.OrdinalIgnoreCase) >= 0);
                }) && field.Choices.Any(IsExcludedChoice);
            if (approval)
                foreach (string c in field.Choices)
                    if (((c ?? "").Trim().StartsWith("در انتظار",
                             StringComparison.Ordinal) ||
                         (c ?? "").Trim().StartsWith("pending",
                             StringComparison.OrdinalIgnoreCase)) &&
                        !found.Contains(c))
                        found.Add(c);
            return found.ToArray();
        }

        /// <summary>Known excluded/pending vocabulary in either
        /// language (exact list entry or pending form).</summary>
        public static bool IsKnownExcludedValue(string value)
        {
            string v = (value ?? "").Trim();
            if (v.Length == 0) return false;
            if (ExcludedValues.Any(e => string.Equals(e, v,
                    StringComparison.OrdinalIgnoreCase))) return true;
            return v.StartsWith("در انتظار", StringComparison.Ordinal) ||
                v.StartsWith("pending", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsStatusLike(DbField field)
        {
            return field.Key == "status" || field.Key == "state" ||
                field.Key.EndsWith("_status") ||
                field.Key.EndsWith("_state") ||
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
        public static bool IsCurrencyChoice(string choice)
        {
            string c = (choice ?? "").Trim();
            if (c.Length == 0) return false;
            return CurrencyValues.Any(v =>
                Fold(c).Contains(Fold(v)));
        }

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
                // Explicitly a currency field (ارز / واحد پول / key
                // currency) with 2+ distinct choices and at least one
                // recognised currency: the other choice is a currency
                // we do not list (AFN/EUR before EUR was known summed
                // together). نقد/قرضی payment-kind fields name no
                // known currency and stay non-dimensions.
                var distinct = field.Choices
                    .Select(c => (c ?? "").Trim())
                    .Where(c => c.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Count();
                if (known >= 1 && distinct >= 2) return field;
            }
            return null;
        }

        private static readonly string[] UnitValues =
        {
            "دانه", "کیلو", "سیر", "چارک", "پاو", "کارتن", "بوجی",
            "لیتر", "متر", "پته", "بوتل", "بسته", "گرام", "تن",
            "piece", "pieces", "kg", "seer", "charak", "carton",
            "sack", "litre", "liter", "metre", "meter", "pack",
            "bottle", "gram", "grams", "tonne", "box", "bag"
        };

        /// <summary>Unit choice field (واحد: دانه/کیلو/لیتر…), or null
        /// when quantities share one unit. CurrencyField's twin:
        /// templates already split stock totals per unit by hand,
        /// but composition product stock (total:true beside an
        /// 8-choice unit) summed دانه+کیلو+لیتر into one number in
        /// both the auto-summary and the totals row.</summary>
        public static DbField UnitField(DbEntity entity)
        {
            if (entity == null || entity.Fields == null) return null;
            foreach (var field in entity.Fields)
            {
                // Typed choice unit, or the computed unit helper
                // (autoFrom product.unit, choices carried for the
                // split): both name the row's unit exactly.
                bool helper = field.AutoFromEntity != null &&
                    field.Key == "unit";
                if ((field.Type != "choice" && !helper) ||
                    field.Choices == null)
                    continue;
                if (CurrencyField(entity) == field) continue;
                bool named = field.Key == "unit" ||
                    Fold(field.Label ?? "").Contains("واحد") ||
                    (field.Label ?? "").IndexOf("unit",
                        StringComparison.OrdinalIgnoreCase) >= 0;
                int known = field.Choices.Count(c =>
                    UnitValues.Any(v => FoldEquals(c, v)));
                if (named && known >= 2) return field;
                if (known >= 3) return field;
            }
            return null;
        }

        private static readonly HashSet<string> QuantityKeyTokens =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "qty", "quantity", "stock", "remaining", "weight",
                "litres", "liters", "litre", "liter", "grams",
                "count", "units", "opening", "in", "out"
            };

        /// <summary>Quantity that carries the row's unit (مقدار/
        /// موجودی/وزن…), as opposed to money (split by currency)
        /// or a unit-free number (days, percent, year).</summary>
        public static bool IsQuantityLike(DbEntity entity, DbField field)
        {
            if (field == null || !field.IsNumeric ||
                field.Type == "id" || IsMoneyLike(entity, field))
                return false;
            string label = Fold(field.Label ?? "");
            if (label.Contains("مقدار") || label.Contains("موجودی") ||
                label.Contains("وزن") || label.Contains("تعداد") ||
                label.Contains("لیتر") || label.Contains("کیلو") ||
                label.Contains("quantity") || label.Contains("stock") ||
                label.Contains("weight"))
                return true;
            return (field.Key ?? "").Split('_')
                .Any(QuantityKeyTokens.Contains);
        }

        /// <summary>Self-referential aggregate (مانده رخصتی per
        /// employee, مانده نقدی per صندوق, تحویلخانه موجودی per
        /// جنس): the SAME cumulative value repeats on every row of
        /// its key, so summing/averaging the column multiplies it
        /// by the row count. Cross-entity stock (per item row) is
        /// not cumulative in this sense and stays summable.</summary>
        public static bool IsCumulative(DbEntity entity, DbField field)
        {
            return entity != null && field != null &&
                   field.IsAggregate && field.AggregateTerms != null &&
                   field.AggregateTerms.Any(t => t.Entity == entity.Key);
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
                    label.Contains("دلار") || label.Contains("کلدار") ||
                    label.Contains("یورو") || label.Contains("درهم") ||
                    label.Contains("تومان") ||
                    label.IndexOf("AFN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    label.IndexOf("USD", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    label.IndexOf("PKR", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    label.IndexOf("EUR", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    label.IndexOf("AED", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    label.IndexOf("GBP", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>Currencies a heading itself names, as codes
        /// (نرخ (دالر) -> USD). Empty when the heading names none;
        /// two or more when it deliberately spans currencies.</summary>
        public static string[] CurrenciesNamedInLabel(string label)
        {
            string text = label ?? "";
            var found = new List<string>();
            Action<string, string[]> add = (code, words) =>
            {
                if (words.Any(w => text.IndexOf(w,
                        StringComparison.OrdinalIgnoreCase) >= 0))
                    found.Add(code);
            };
            add("AFN", new[] { "افغانی", "afn", "afghani" });
            add("USD", new[] { "دالر", "دلار", "usd", "dollar" });
            add("PKR", new[] { "کلدار", "روپیه", "pkr", "rupee" });
            add("EUR", new[] { "یورو", "eur", "euro", "€" });
            add("AED", new[] { "درهم", "aed", "dirham" });
            add("GBP", new[] { "پوند", "gbp", "pound", "£" });
            add("IRR", new[] { "تومان", "ریال", "toman" });
            return found.ToArray();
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
                (Regex.IsMatch(field.Formula, @"/\s*\(?\s*\{") &&
                 !moneyWord && !label.Contains("سهم")))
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
            // Fixpoint until stable, not a fixed 4 passes: a chain of
            // aggregates over aggregates deeper than four levels
            // (balance over balance over payments...) never resolved
            // its money-ness, so its totals mixed currencies. The
            // pass bound is the term count: each pass settles at
            // least one more link of the longest possible chain.
            int termCount = spec.Entities
                .Where(e => e != null && e.Fields != null)
                .SelectMany(e => e.Fields)
                .Where(f => f != null && f.IsAggregate &&
                            f.AggregateTerms != null)
                .Sum(f => f.AggregateTerms.Count);
            for (int pass = 0; pass <= termCount; pass++)
            {
                bool changed = false;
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
                            bool money = targetField != null &&
                                IsMoneyLike(target, targetField);
                            if (term.ValueIsMoney != money)
                            { term.ValueIsMoney = money; changed = true; }
                        }
                    }
                }
                if (!changed) break;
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
                 label.Contains("نسبت") ||
                 label.Contains("%") || label.Contains("نرخ") ||
                 label.Contains("rate") || label.Contains("ratio") ||
                 label.Contains("فی واحد") || label.Contains("per ")))
                // Rate/ratio/percent division keeps full precision;
                // a money share ({total}/3, سهم (افغانی)) is a money
                // amount and rounds like any other money formula.
                return null;
            bool afn = label.Contains("افغانی") ||
                label.IndexOf("AFN", StringComparison.OrdinalIgnoreCase) >= 0;
            bool usd = label.Contains("دالر") || label.Contains("دلار") ||
                label.ToLowerInvariant().Contains("dollar") ||
                label.IndexOf("USD", StringComparison.OrdinalIgnoreCase) >= 0;
            // EUR/AED/GBP have cents/fils/pence: rounding them to
            // whole units invented money on every line.
            bool cents = label.Contains("یورو") ||
                label.Contains("درهم") || label.Contains("پوند") ||
                Regex.IsMatch(label,
                    @"(?i)\b(eur|aed|gbp|euro|dirham|pound)\b");
            // Inherit currency from operand labels: a USD-only entity
            // whose total is labelled just «مجموع» rounded cents away
            // (ROUND(...,0)) because only the field's own label was
            // read. {qty}*{rate (دالر)} is a dollar amount.
            if (entity != null && field.Formula != null)
                foreach (Match m in Regex.Matches(field.Formula,
                             @"\{([a-z][a-z0-9_]*)\}"))
                {
                    var operand = entity.Field(m.Groups[1].Value);
                    string operandLabel = Fold(
                        operand == null ? "" : operand.Label ?? "");
                    if (operandLabel.Contains("افغانی") ||
                        operandLabel.IndexOf("AFN",
                            StringComparison.OrdinalIgnoreCase) >= 0)
                        afn = true;
                    if (operandLabel.Contains("دالر") ||
                        operandLabel.IndexOf("USD",
                            StringComparison.OrdinalIgnoreCase) >= 0)
                        usd = true;
                    if (operandLabel.Contains("یورو") ||
                        operandLabel.Contains("درهم") ||
                        operandLabel.Contains("پوند") ||
                        Regex.IsMatch(operandLabel,
                            @"(?i)\b(eur|aed|gbp|euro|dirham|pound)\b"))
                        cents = true;
                }
            if ((usd || cents) && !afn) return 2;
            if (afn && (usd || cents)) return 2;
            if (CurrencyField(entity) != null) return 2;
            return 0;
        }

        /// <summary>Excel ROUND (half away from zero) for expected
        /// values. Excel rounds from the 15-significant-digit decimal
        /// representation, so ROUND(2.675,2)=2.68 even though the
        /// binary double is 2.6749999…; Math.Round(double) gave 2.67
        /// and a correct USD build failed its own postcondition.
        /// Round through decimal at G15 to mirror Excel.</summary>
        public static double RoundMoney(DbEntity entity, DbField field, double value)
        {
            int? decimals = MoneyDecimals(entity, field);
            if (decimals == null || double.IsNaN(value) ||
                double.IsInfinity(value))
                return value;
            decimal exact;
            if (!decimal.TryParse(
                    value.ToString("G15",
                        System.Globalization.CultureInfo.InvariantCulture),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out exact))
                return Math.Round(value, decimals.Value,
                    MidpointRounding.AwayFromZero);
            return (double)Math.Round(exact, decimals.Value,
                MidpointRounding.AwayFromZero);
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
        public bool CriteriaBlank;     // sumif over blank dimension cells (واحد پول خالی)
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
                        string id = NormalizeKey((string)token);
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
                            Entity = NormalizeKey(Str(m, "entity", "", errors, "summary.metrics.entity")),
                            Field = NormKey(Str(m, "field", null, errors, "summary.metrics.field")),
                            SumField = NormKey(Str(m, "sumField", null, errors, "summary.metrics.sumField")),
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
            entity.Key = NormalizeKey(Str(obj, "key", "", errors, at + ".key"));
            entity.Sheet = Str(obj, "sheet", "", errors, at + ".sheet");
            entity.Title = Str(obj, "title", entity.Sheet, errors, at + ".title");

            // Composition digit: {"primitive":"rental"} expands canonical
            // Dari/English headings, types, formulas and lookups from the
            // catalogue; model fields override by key or append.
            SkillPrimitive primitive = null;
            string primitiveId = NormKey(Str(obj, "primitive", null, errors, at + ".primitive"));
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
                    else
                    {
                        // Row keys follow the same camelCase tolerance
                        // as field definitions; a collision after
                        // normalization keeps both spellings visible to
                        // validation instead of silently overwriting.
                        var renamed = new JObject();
                        foreach (var prop in row.Properties())
                        {
                            string nk = NormalizeKey(prop.Name);
                            renamed[renamed[nk] == null ? nk : prop.Name] =
                                prop.Value.DeepClone();
                        }
                        entity.Rows.Add(renamed);
                    }
                }
            }
            return entity;
        }

        /// <summary>Weak-model key spellings -> snake_case: camelCase
        /// (unitPrice), PascalCase, kebab-case and spaced keys all mean
        /// the same field. Applied to every definition AND reference
        /// (formula placeholders, lookup/autoFrom/snapshotFrom,
        /// aggregate terms, summary metrics, sample-row keys) so a
        /// normalized definition never orphans its references.
        /// Acronym runs stay one word: IMEIValue -> imei_value.
        /// Keys that still fail KeyRegex (leading digit, Persian)
        /// are returned normalized-but-invalid for the repair hint.</summary>
        public static string NormalizeKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return key;
            string k = key.Trim();
            var sb = new System.Text.StringBuilder(k.Length + 4);
            for (int i = 0; i < k.Length; i++)
            {
                char c = k[i];
                if (c == '-' || c == ' ' || c == '.')
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] != '_') sb.Append('_');
                    continue;
                }
                if (char.IsUpper(c))
                {
                    bool prevLowerOrDigit = i > 0 &&
                        (char.IsLower(k[i - 1]) || char.IsDigit(k[i - 1]));
                    bool nextLower = i + 1 < k.Length && char.IsLower(k[i + 1]);
                    bool prevUpper = i > 0 && char.IsUpper(k[i - 1]);
                    if (sb.Length > 0 && sb[sb.Length - 1] != '_' &&
                        (prevLowerOrDigit || (prevUpper && nextLower)))
                        sb.Append('_');
                    sb.Append(char.ToLowerInvariant(c));
                    continue;
                }
                sb.Append(c);
            }
            return sb.ToString().Trim('_');
        }

        private static string NormKey(string key)
        {
            return key == null ? null : NormalizeKey(key);
        }

        /// <summary>Weak-model type spellings -> canonical types, so one
        /// synonym does not burn a whole repair round.</summary>
        private static string NormalizeType(string type)
        {
            string t = (type ?? "text").Trim().ToLowerInvariant()
                .Replace('_', '-').Replace(' ', '-');
            switch (t)
            {
                case "decimal": case "float": case "double":
                case "integer": case "int": case "qty": case "quantity":
                    return "number";
                case "dropdown": case "select": case "enum":
                case "list": case "options":
                    return "choice";
                case "jalali": case "shamsi-date": case "solar-date":
                    return "jalali-date";
                case "gregorian-date": case "datetime":
                    return "date";
                case "currency": case "amount": case "price":
                    return "money";
                case "string": case "varchar":
                    return "text";
                case "calculated": case "computed":
                    return "formula";
                default:
                    return t;
            }
        }

        /// <summary>Keys whose blank naturally means zero in a formula:
        /// nothing paid/discounted yet, no stone, no overtime…</summary>
        public static bool IsOptionalZeroKey(string key)
        {
            switch (key ?? "")
            {
                case "paid": case "discount": case "stone_weight":
                case "overtime": case "deductions": case "deduction":
                case "tax": case "pension": case "allowances":
                case "advance": case "cash": case "received":
                case "paid_out": case "other": case "making_total":
                case "opening_stock": case "opening_balance":
                case "paid_amount": case "amount_paid": case "deposit":
                // Blank اجرت ساخت / labour / parts / travel legs mean
                // zero, not a blank total excluded from every sum.
                case "making_per_gram": case "labour": case "labor":
                case "parts": case "transport": case "lodging":
                case "food":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Weak-model formula spellings: a leading "=", "×"/"÷"
        /// operators and Persian/Arabic digits in literals all mean the
        /// same arithmetic; placeholders pass through untouched.</summary>
        private static string NormalizeFormula(string formula)
        {
            if (string.IsNullOrWhiteSpace(formula)) return formula;
            string f = formula.Trim();
            if (f.StartsWith("=", StringComparison.Ordinal))
                f = f.Substring(1).Trim();
            var sb = new System.Text.StringBuilder(f.Length);
            bool inPlaceholder = false;
            var placeholder = new System.Text.StringBuilder();
            foreach (char c in f)
            {
                if (c == '{') { inPlaceholder = true; placeholder.Length = 0; continue; }
                if (c == '}' && inPlaceholder)
                {
                    inPlaceholder = false;
                    // {unitPrice} references the unit_price field.
                    sb.Append('{').Append(NormalizeKey(placeholder.ToString())).Append('}');
                    continue;
                }
                if (inPlaceholder) { placeholder.Append(c); continue; }
                if (c == '\u00D7') sb.Append('*');       // ×
                else if (c == '\u00F7') sb.Append('/');  // ÷
                else if (c == '\u2212') sb.Append('-');  // − minus sign
                else if (c == '\u2013' || c == '\u2014') sb.Append('-'); // – —
                else if (c >= '\u06F0' && c <= '\u06F9')
                    sb.Append((char)('0' + (c - '\u06F0')));
                else if (c >= '\u0660' && c <= '\u0669')
                    sb.Append((char)('0' + (c - '\u0660')));
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static DbField ParseField(JObject obj, string at, List<string> errors, bool persian)
        {
            var field = new DbField();
            if (obj == null) { errors.Add(at + " must be an object."); return field; }
            field.Key = NormalizeKey(Str(obj, "key", "", errors, at + ".key"));
            field.Label = Str(obj, "label", "", errors, at + ".label");
            field.Type = NormalizeType(
                Str(obj, "type", "text", errors, at + ".type"));
            field.Required = Bool(obj, "required", false, errors, at + ".required");
            field.Total = Bool(obj, "total", false, errors, at + ".total");
            field.OptionalZeroSet = obj["optionalZero"] != null &&
                obj["optionalZero"].Type != JTokenType.Null;
            field.OptionalZero = Bool(obj, "optionalZero",
                IsOptionalZeroKey(field.Key), errors, at + ".optionalZero");
            field.UniqueSet = obj["unique"] != null &&
                obj["unique"].Type != JTokenType.Null;
            field.Unique = Bool(obj, "unique",
                field.Key == "imei", errors, at + ".unique");
            field.Formula = NormalizeFormula(
                Str(obj, "formula", null, errors, at + ".formula"));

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
                field.LookupEntity = NormKey(Str(lookup, "entity", null, errors, at + ".lookup.entity"));
                field.LookupField = NormKey(Str(lookup, "field", null, errors, at + ".lookup.field"));
            }
            var autoFrom = obj["autoFrom"] as JObject;
            if (obj["autoFrom"] != null && obj["autoFrom"].Type != JTokenType.Null && autoFrom == null)
                errors.Add(at + ".autoFrom must be an object {\"entity\":\"...\",\"matchField\":\"...\",\"valueField\":\"...\"}; it was not applied.");
            if (autoFrom != null)
            {
                field.AutoFromEntity = NormKey(Str(autoFrom, "entity", null, errors, at + ".autoFrom.entity"));
                field.AutoFromMatchField = NormKey(Str(autoFrom, "matchField", null, errors, at + ".autoFrom.matchField"));
                field.AutoFromValueField = NormKey(Str(autoFrom, "valueField", null, errors, at + ".autoFrom.valueField"));
                field.AutoFromAlsoMatchField = NormKey(Str(autoFrom, "alsoMatchField", null, errors, at + ".autoFrom.alsoMatchField"));
                field.AutoFromAlsoSelfField = NormKey(Str(autoFrom, "alsoSelfField", null, errors, at + ".autoFrom.alsoSelfField"));
                field.AutoFromAlso2MatchField = NormKey(Str(autoFrom, "also2MatchField", null, errors, at + ".autoFrom.also2MatchField"));
                field.AutoFromAlso2SelfField = NormKey(Str(autoFrom, "also2SelfField", null, errors, at + ".autoFrom.also2SelfField"));
            }
            var snapshotFrom = obj["snapshotFrom"] as JObject;
            if (obj["snapshotFrom"] != null && obj["snapshotFrom"].Type != JTokenType.Null &&
                snapshotFrom == null)
                errors.Add(at + ".snapshotFrom must be an object {\"entity\":\"...\",\"matchField\":\"...\",\"valueField\":\"...\"}; it was not applied.");
            if (snapshotFrom != null)
            {
                field.SnapshotFromEntity = NormKey(Str(snapshotFrom, "entity", null, errors, at + ".snapshotFrom.entity"));
                field.SnapshotFromMatchField = NormKey(Str(snapshotFrom, "matchField", null, errors, at + ".snapshotFrom.matchField"));
                field.SnapshotFromValueField = NormKey(Str(snapshotFrom, "valueField", null, errors, at + ".snapshotFrom.valueField"));
                field.SnapshotAlsoMatchField = NormKey(Str(snapshotFrom, "alsoMatchField", null, errors, at + ".snapshotFrom.alsoMatchField"));
                field.SnapshotAlsoSelfField = NormKey(Str(snapshotFrom, "alsoSelfField", null, errors, at + ".snapshotFrom.alsoSelfField"));
                field.SnapshotAlso2MatchField = NormKey(Str(snapshotFrom, "also2MatchField", null, errors, at + ".snapshotFrom.also2MatchField"));
                field.SnapshotAlso2SelfField = NormKey(Str(snapshotFrom, "also2SelfField", null, errors, at + ".snapshotFrom.also2SelfField"));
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
                field.AggregateBaseField = NormKey(Str(aggregate, "baseField", null, errors, at + ".aggregate.baseField"));
                field.AggregateSelfMatchField = NormKey(Str(aggregate, "selfMatchField", null, errors, at + ".aggregate.selfMatchField"));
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
                            Entity = NormKey(Str(term, "entity", null, errors, at + ".aggregate.entity")),
                            MatchField = NormKey(Str(term, "matchField", null, errors, at + ".aggregate.matchField")),
                            ValueField = NormKey(Str(term, "valueField", null, errors, at + ".aggregate.valueField")),
                            ExcludeField = NormKey(Str(term, "excludeField", null, errors, at + ".aggregate.excludeField")),
                            AlsoMatchField = NormKey(Str(term, "alsoMatchField", null, errors, at + ".aggregate.alsoMatchField")),
                            AlsoSelfField = NormKey(Str(term, "alsoSelfField", null, errors, at + ".aggregate.alsoSelfField")),
                            Also2MatchField = NormKey(Str(term, "also2MatchField", null, errors, at + ".aggregate.also2MatchField")),
                            Also2SelfField = NormKey(Str(term, "also2SelfField", null, errors, at + ".aggregate.also2SelfField"))
                        };
                        parsed.Sign = Int(term, "sign", -1, errors, at + ".aggregate.sign");
                        var extraMatches = term["extraMatches"] as JArray;
                        if (term["extraMatches"] != null &&
                            term["extraMatches"].Type != JTokenType.Null &&
                            extraMatches == null)
                            errors.Add(at + ".aggregate.extraMatches must be an array of {\"matchField\":\"...\",\"selfMatchField\":\"...\"}; it was not applied.");
                        if (extraMatches != null)
                        {
                            if (extraMatches.Count > 3)
                                errors.Add(at + ".aggregate.extraMatches lists at most 3 extra matches.");
                            parsed.ExtraMatches =
                                new List<KeyValuePair<string, string>>();
                            foreach (var extraToken in extraMatches.Take(3))
                            {
                                var extra = extraToken as JObject;
                                if (extra == null)
                                {
                                    errors.Add(at + ".aggregate.extraMatches entries must be objects.");
                                    continue;
                                }
                                parsed.ExtraMatches.Add(
                                    new KeyValuePair<string, string>(
                                        Str(extra, "matchField", null, errors,
                                            at + ".aggregate.extraMatches.matchField"),
                                        Str(extra, "selfMatchField", null, errors,
                                            at + ".aggregate.extraMatches.selfMatchField")));
                            }
                        }
                        // excludeValues was silently Take(16)/filtered:
                        // a 17th excluded status deducted stock, and a
                        // bare-string value vanished. Every other cap
                        // in this parser errors; this one must too.
                        if (term["excludeValues"] != null &&
                            term["excludeValues"].Type != JTokenType.Null)
                        {
                            var exclude = term["excludeValues"] as JArray;
                            if (exclude == null)
                                errors.Add(at + ".aggregate.excludeValues must be an array of status values. Fix: e.g. [\"لغو\"].");
                            else if (exclude.Count > 16)
                                errors.Add(at + ".aggregate.excludeValues lists " + exclude.Count + " values; at most 16 are supported. Fix: keep the excluded statuses only.");
                            else if (exclude.Any(t => t.Type != JTokenType.String ||
                                     string.IsNullOrWhiteSpace((string)t)))
                                errors.Add(at + ".aggregate.excludeValues entries must be non-empty strings.");
                            else
                            {
                                parsed.ExcludeValues = exclude
                                    .Select(t => ((string)t).Trim()).ToArray();
                                // Oversized/unsafe values blow the
                                // formula-length cap mid-build.
                                if (parsed.ExcludeValues.Any(v =>
                                        v.Length > 500 || HasUnsafeText(v)))
                                    errors.Add(at + ".aggregate.excludeValues values must be plain text of 1-500 characters, none blank.");
                            }
                        }
                        field.AggregateTerms.Add(parsed);
                    }
            }
            // Omitted type with a payload: infer it. Defaulting to
            // text silently dropped the drop-down (لغو rows entered
            // totals), the formula (blank column) and the lookup.
            // Non-string type (object/array/number) already earned a
            // Str() error above; casting it here crashed the whole
            // parse instead of returning that repair hint.
            bool typeGiven = obj["type"] != null &&
                obj["type"].Type == JTokenType.String &&
                !string.IsNullOrWhiteSpace((string)obj["type"]);
            string inferred = field.AggregateTerms != null ||
                              !string.IsNullOrWhiteSpace(field.Formula)
                ? "formula"
                : field.LookupEntity != null ? "lookup"
                : field.Choices != null && field.Choices.Count > 0
                ? "choice" : null;
            if (!typeGiven && inferred != null)
                field.Type = inferred;
            else if (typeGiven && field.Type == "text" && inferred != null)
                errors.Add(at + ": type \"text\" contradicts its " +
                    inferred + " payload (choices/formula/lookup/" +
                    "aggregate would be ignored). Fix: set type \"" +
                    inferred + "\" or drop the payload.");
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
            // Aggregate terms name primitive ids (self-aggregates like
            // leave, and movements like sale/purchase); a renamed entity
            // key must not downgrade derived stock/مانده to typed numbers.
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields)
                    if (field.IsAggregate)
                        foreach (var term in field.AggregateTerms)
                        {
                            DbEntity movement;
                            if (term.Entity != null &&
                                byPrimitive.TryGetValue(term.Entity, out movement))
                                term.Entity = movement.Key;
                        }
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
            // Resolve primitive autoFrom helpers (sale.unit ->
            // product.unit through the item lookup). If the catalogue
            // digit was not composed in, the helper is removed: a
            // unit column that can never fill would only confuse,
            // and quantity totals stay plain for a lone digit.
            foreach (var entity in spec.Entities)
            {
                var remove = new List<DbField>();
                foreach (var field in entity.Fields)
                {
                    if (field.AutoFromPrimitive == null) continue;
                    DbEntity target;
                    bool resolved = byPrimitive.TryGetValue(
                            field.AutoFromPrimitive, out target) &&
                        target.Key != entity.Key &&
                        target.Field(field.AutoFromValueField ?? "") != null &&
                        entity.Fields.Any(f => f.Type == "lookup" &&
                            f.LookupEntity == target.Key &&
                            f.LookupField == field.AutoFromMatchField);
                    if (resolved)
                        field.AutoFromEntity = target.Key;
                    else
                        remove.Add(field);
                    field.AutoFromPrimitive = null;
                }
                foreach (var field in remove)
                    entity.Fields.Remove(field);
            }
            // Coerce numeric strings BEFORE snapshot fill: a
            // catalogue price typed "۵۰۰"/"12,500" was still a
            // string when ExpandSnapshots read it, so نرخ ثابت
            // stayed blank while the catalogue showed 500. (The
            // later coercion pass then finds nothing to do.)
            foreach (var entity in spec.Entities)
                foreach (var row in entity.Rows)
                    foreach (var field in entity.Fields)
                    {
                        if (field.Type != "number" &&
                            field.Type != "money") continue;
                        var token = row[field.Key];
                        if (token == null ||
                            token.Type != JTokenType.String) continue;
                        string normalized =
                            Util.LocalizedNumber.Normalize(
                                (string)token);
                        double amount;
                        if (normalized != null &&
                            double.TryParse(normalized,
                                System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo
                                    .InvariantCulture, out amount) &&
                            !double.IsNaN(amount) &&
                            !double.IsInfinity(amount))
                            row[field.Key] =
                                amount == Math.Floor(amount) &&
                                Math.Abs(amount) < 9007199254740992d
                                    ? (JToken)new JValue((long)amount)
                                    : new JValue(amount);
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
                foreach (var field in entity.Fields)
                {
                    if (IsOptionalZeroKey(field.Key) &&
                        !field.OptionalZeroSet) field.OptionalZero = true;
                    if (field.Key == "imei" && !field.UniqueSet)
                        field.Unique = true;
                }
                // Weak models write sample money/qty as text ("450",
                // "۴۵۰", "12,500"): coerce a well-formed numeric string
                // to a JSON number instead of burning a repair round.
                // Anything else stays text and validation rejects it.
                foreach (var row in entity.Rows)
                    foreach (var field in entity.Fields)
                    {
                        if (field.Type != "number" && field.Type != "money")
                            continue;
                        var token = row[field.Key];
                        if (token == null || token.Type != JTokenType.String)
                            continue;
                        string normalized = Util.LocalizedNumber.Normalize(
                            (string)token);
                        double amount;
                        if (normalized != null && double.TryParse(normalized,
                                System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture,
                                out amount) &&
                            !double.IsNaN(amount) && !double.IsInfinity(amount))
                            row[field.Key] = amount == Math.Floor(amount) &&
                                             Math.Abs(amount) < 9007199254740992d
                                ? (JToken)new JValue((long)amount)
                                : new JValue(amount);
                    }
                if (!spec.SampleData) entity.Rows.Clear();
                // Computed values in sample rows are dropped, not an error:
                // code generates them, and weak models often include them.
                foreach (var row in entity.Rows)
                    foreach (var field in entity.Fields.Where(f => f.IsComputed))
                        row.Remove(field.Key);
            }
            AccountingSemantics.ResolveAggregateMoney(spec);
            bool autoSummary = spec.Summary == null;
            if (autoSummary)
            {
                spec.Summary = new DbSummary();
                // Auto metrics obey the same MaxMetrics cap as an
                // explicit summary: uncapped, a composed system
                // generated 52 summary rows and Compile died in
                // GuardCreateTableStages (50-row stage bound) instead
                // of building. Counts for every entity first, then
                // totals until the cap.
                foreach (var entity in spec.Entities)
                {
                    if (spec.Summary.Metrics.Count >= MaxMetrics) break;
                    spec.Summary.Metrics.Add(new DbMetric
                    {
                        Label = (spec.IsPersian ? "تعداد " : "Count: ") + entity.Sheet,
                        Entity = entity.Key,
                        Aggregate = "count"
                    });
                }
                foreach (var entity in spec.Entities)
                {
                    var currency = AccountingSemantics.CurrencyField(entity);
                    var unit = AccountingSemantics.UnitField(entity);
                    foreach (var field in entity.Fields.Where(
                             f => f.Total && f.IsNumeric && f.Type != "id" && f.Key != "id" &&
                                  !AccountingSemantics.IsCumulative(entity, f)))
                    {
                            if (spec.Summary.Metrics.Count >= MaxMetrics) break;
                        // Mixed currency/unit: one metric per choice,
                        // never a combined افغانی+دالر or کیلو+کارتن sum.
                        var dimension = currency != null &&
                                        AccountingSemantics.IsMoneyLike(entity, field)
                            ? currency
                            : unit != null &&
                              AccountingSemantics.IsQuantityLike(entity, field)
                                ? unit : null;
                        if (dimension != null)
                        {
                            // Atomic per-field block: the cap used to
                            // split a currency dimension mid-field
                            // (افغانی metric landed, دالر + blank rows
                            // silently absent, گزارش understated).
                            // Reserve choices+blank or skip the field.
                            if (spec.Summary.Metrics.Count +
                                dimension.Choices.Count + 1 > MaxMetrics)
                                continue;
                            foreach (string choice in dimension.Choices)
                            {
                                spec.Summary.Metrics.Add(new DbMetric
                                {
                                    Label = field.Label + " [" + choice + "] (" + entity.Sheet + ")",
                                    Entity = entity.Key,
                                    Field = dimension.Key,
                                    SumField = field.Key,
                                    Criteria = choice,
                                    Aggregate = "sumif"
                                });
                            }
                            // A row whose dimension cell is blank
                            // belongs to no per-choice total; without
                            // this row its amount vanishes from the
                            // گزارش while sitting in the sheet.
                            if (spec.Summary.Metrics.Count < MaxMetrics)
                                spec.Summary.Metrics.Add(new DbMetric
                                {
                                    Label = field.Label + " [" +
                                        (dimension == currency
                                            ? (spec.IsPersian ? "واحد پول خالی" : "currency blank")
                                            : (spec.IsPersian ? "واحد خالی" : "unit blank")) +
                                        "] (" + entity.Sheet + ")",
                                    Entity = entity.Key,
                                    Field = dimension.Key,
                                    SumField = field.Key,
                                    CriteriaBlank = true,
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
            // Per-unit/per-currency splits multiply metrics (8 units
            // x every quantity field): a five-digit shop composition
            // reached 78 auto metrics and the summary stage broke
            // the 50-row create_data_table bound, failing a build
            // that compiled before the unit helper existed. Trim
            // split metrics from the end (counts and plain money
            // sums stay; totals rows still split per unit on-sheet).
            while (autoSummary && spec.Summary.Metrics.Count > 44)
            {
                int drop = spec.Summary.Metrics.FindLastIndex(m =>
                {
                    if (m.Aggregate != "sumif") return false;
                    var e = spec.Entity(m.Entity);
                    var u = e == null ? null
                        : AccountingSemantics.UnitField(e);
                    return u != null && m.Field == u.Key;
                });
                if (drop < 0)
                    drop = spec.Summary.Metrics.FindLastIndex(
                        m => m.Aggregate == "sumif");
                if (drop < 0) break;
                spec.Summary.Metrics.RemoveAt(drop);
            }
            // قرض قبلی/قرض ما are opening balances the shop already
            // carries: an explicit summary that omits them reports
            // only new sale balances and understates total debt.
            // Append the missing lines (auto summaries already carry
            // them via total:true, deduped below).
            foreach (var entity in spec.Entities)
                foreach (string debtKey in new[] { "previous_debt", "our_debt" })
                {
                    var debt = entity.Field(debtKey);
                    if (debt == null || !debt.IsNumeric) continue;
                    // Present as a plain sum OR per-currency sumif
                    // (auto-summary shape: Field=currency,
                    // SumField=debt). An average does not carry the
                    // total and must not suppress it. Appending a
                    // plain sum beside per-currency rows double-counted
                    // the debt — and in a mixed-currency entity the
                    // appended sum failed currency validation,
                    // rejecting a correct spec.
                    if (spec.Summary.Metrics.Any(m =>
                            m.Entity == entity.Key &&
                            ((m.Aggregate == "sum" && m.Field == debtKey) ||
                             (m.Aggregate == "sumif" && m.SumField == debtKey))))
                        continue;
                    var currency = AccountingSemantics.CurrencyField(entity);
                    if (currency != null)
                    {
                        // Atomic like the auto-summary block above:
                        // never land افغانی debt without دالر + blank.
                        if (spec.Summary.Metrics.Count +
                            currency.Choices.Count + 1 > MaxMetrics)
                            continue;
                        foreach (string choice in currency.Choices)
                        {
                            spec.Summary.Metrics.Add(new DbMetric
                            {
                                Label = debt.Label + " [" + choice + "] (" +
                                        entity.Sheet + ")",
                                Entity = entity.Key,
                                Field = currency.Key,
                                SumField = debtKey,
                                Criteria = choice,
                                Aggregate = "sumif"
                            });
                        }
                        spec.Summary.Metrics.Add(new DbMetric
                            {
                                Label = debt.Label + " [" +
                                    (spec.IsPersian ? "واحد پول خالی" : "currency blank") +
                                    "] (" + entity.Sheet + ")",
                                Entity = entity.Key,
                                Field = currency.Key,
                                SumField = debtKey,
                                CriteriaBlank = true,
                                Aggregate = "sumif"
                            });
                        continue;
                    }
                    if (spec.Summary.Metrics.Count >= MaxMetrics) continue;
                    spec.Summary.Metrics.Add(new DbMetric
                    {
                        Label = debt.Label + " (" + entity.Sheet + ")",
                        Entity = entity.Key,
                        Field = debtKey,
                        Aggregate = "sum"
                    });
                }
            if (string.IsNullOrWhiteSpace(spec.Summary.Sheet))
                spec.Summary.Sheet = spec.IsPersian ? "گزارش" : "Summary";
            if (string.IsNullOrWhiteSpace(spec.Summary.Title))
                spec.Summary.Title = spec.IsPersian ? "گزارش کلی" : "Summary";
            // Numeric-field criteria typed localized ("۵",
            // "۱۲٬۵۰۰", "12,500") passed dead-criteria validation
            // but compiled a criteria Excel/evaluator read as 0:
            // normalize to invariant once, here.
            foreach (var metric in spec.Summary.Metrics)
            {
                if (metric.CriteriaBlank ||
                    string.IsNullOrWhiteSpace(metric.Criteria)) continue;
                var metricEntity = spec.Entity(metric.Entity ?? "");
                var metricField = metricEntity == null ? null
                    : metricEntity.Field(metric.Field ?? "");
                if (metricField == null || !metricField.IsNumeric)
                    continue;
                string normalized = Util.LocalizedNumber.Normalize(
                    metric.Criteria.Trim());
                double amount;
                if (normalized != null && double.TryParse(normalized,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo
                            .InvariantCulture, out amount) &&
                    !double.IsNaN(amount) && !double.IsInfinity(amount))
                    metric.Criteria = amount.ToString(
                        System.Globalization.CultureInfo
                            .InvariantCulture);
            }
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
                        field.SnapshotAlsoMatchField = null;
                        field.SnapshotAlsoSelfField = null;
                        field.SnapshotAlso2MatchField = null;
                        field.SnapshotAlso2SelfField = null;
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
                        AutoFromAlsoMatchField = field.SnapshotAlsoMatchField,
                        AutoFromAlsoSelfField = field.SnapshotAlsoSelfField,
                        AutoFromAlso2MatchField = field.SnapshotAlso2MatchField,
                        AutoFromAlso2SelfField = field.SnapshotAlso2SelfField,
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
                            if (field.SnapshotAlsoMatchField != null &&
                                field.SnapshotAlsoSelfField != null &&
                                !SnapshotKeyEquals(
                                    targetRow[field.SnapshotAlsoMatchField],
                                    row[field.SnapshotAlsoSelfField]))
                                continue;
                            if (field.SnapshotAlso2MatchField != null &&
                                field.SnapshotAlso2SelfField != null &&
                                !SnapshotKeyEquals(
                                    targetRow[field.SnapshotAlso2MatchField],
                                    row[field.SnapshotAlso2SelfField]))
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

        private static string[] CompositeKey(string match, string also,
            string also2)
        {
            var parts = new List<string> { match };
            if (also != null) parts.Add(also);
            if (also2 != null) parts.Add(also2);
            return parts.ToArray();
        }

        private static bool SnapshotKeyEquals(JToken a, JToken b)
        {
            if (a == null || b == null) return false;
            bool aNum = a.Type == JTokenType.Integer || a.Type == JTokenType.Float;
            bool bNum = b.Type == JTokenType.Integer || b.Type == JTokenType.Float;
            if (aNum && bNum)
                return Convert.ToDouble(a, CultureInfo.InvariantCulture) ==
                       Convert.ToDouble(b, CultureInfo.InvariantCulture);
            // Type-sensitive like Excel MATCH and KeyEquals: text
            // "123" never equals numeric 123, so the sample snapshot
            // fill must not promise a pull Excel returns blank for.
            if (aNum != bNum) return false;
            if (a.Type == JTokenType.Boolean ||
                b.Type == JTokenType.Boolean)
                return a.Type == b.Type &&
                       (bool)a == (bool)b;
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

        /// <summary>A pull/snapshot whose heading names one currency
        /// while the catalogue value heading names another silently
        /// relabels the amount (USD 10 catalogue rate stored under an
        /// افغانی heading, totals then read it as AFN). Only a clear
        /// single-vs-single mismatch errors; a heading naming no
        /// currency or spanning both stays legal.</summary>
        private static void ValidatePullCurrency(List<string> errors,
            string fat, string kind, DbField field, DbField valueField)
        {
            if (field == null || valueField == null) return;
            var here = AccountingSemantics.CurrenciesNamedInLabel(
                field.Label);
            var there = AccountingSemantics.CurrenciesNamedInLabel(
                valueField.Label);
            if (here.Length == 1 && there.Length == 1 &&
                here[0] != there[0])
                errors.Add(fat + ": " + kind + " pulls '" +
                           valueField.Key + "' (" + there[0] +
                           ") into a field labelled " + here[0] +
                           " — the amount would be relabelled in the " +
                           "wrong currency. Fix: name the same currency " +
                           "in both headings, or pull the " + here[0] +
                           " price field.");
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
                    // total on the id sequence sums ROW()-4 over the
                    // whole capacity (20100 for an empty table).
                    if (field.Total && field.Type == "id")
                        errors.Add(fat + ": total:true on the id field would sum the row-number sequence over the whole capacity. Fix: drop total (record counts are in the summary).");
                    if (field.Total && field.Type == "formula" &&
                        entity.Fields.Any(f => f.Type == "id" &&
                            (field.Formula ?? "").Contains("{" + f.Key + "}")))
                        errors.Add(fat + ": total:true on a formula over {id} sums the row-number sequence over the whole capacity. Fix: drop total (record counts are in the summary).");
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
            // The aggregate key is COMPOSITE (self + also + also2): برنج
            // in سیر and برنج in کیلو are two stocks, not a duplicate.
            // A cumulative register whose aggregate reads its OWN entity
            // (مانده رخصتی per employee, تحویلخانه موجودی per جنس)
            // repeats the key on every movement row by design — two
            // leave rows for one employee must not reject the spec.
            var keySets = new List<KeyValuePair<string, string[]>>();
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields)
                {
                    // Composite name+unit keys: the catalogue key is
                    // match+also, so برنج/سیر and برنج/کیلو coexist
                    // while an exact name+unit duplicate still rejects.
                    if (field.AutoFromEntity != null &&
                        !string.IsNullOrEmpty(field.AutoFromMatchField))
                        keySets.Add(new KeyValuePair<string, string[]>(
                            field.AutoFromEntity,
                            CompositeKey(field.AutoFromMatchField,
                                field.AutoFromAlsoMatchField,
                                field.AutoFromAlso2MatchField)));
                    if (field.SnapshotFromEntity != null &&
                        !string.IsNullOrEmpty(field.SnapshotFromMatchField))
                        keySets.Add(new KeyValuePair<string, string[]>(
                            field.SnapshotFromEntity,
                            CompositeKey(field.SnapshotFromMatchField,
                                field.SnapshotAlsoMatchField,
                                field.SnapshotAlso2MatchField)));
                    if (field.IsAggregate &&
                        !string.IsNullOrEmpty(field.AggregateSelfMatchField) &&
                        field.AggregateTerms != null &&
                        field.AggregateTerms.Any(t => t.Entity != entity.Key))
                    {
                        var parts = new List<string>
                            { field.AggregateSelfMatchField };
                        foreach (var term in field.AggregateTerms)
                        {
                            if (!string.IsNullOrEmpty(term.AlsoSelfField) &&
                                !parts.Contains(term.AlsoSelfField))
                                parts.Add(term.AlsoSelfField);
                            if (!string.IsNullOrEmpty(term.Also2SelfField) &&
                                !parts.Contains(term.Also2SelfField))
                                parts.Add(term.Also2SelfField);
                        }
                        keySets.Add(new KeyValuePair<string, string[]>(
                            entity.Key, parts.ToArray()));
                    }
                }
            foreach (var pair in keySets
                         .GroupBy(k => k.Key + "|" + string.Join("+", k.Value))
                         .Select(g => g.First()))
            {
                var entity = spec.Entity(pair.Key);
                if (entity == null) continue;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var row in entity.Rows)
                {
                    var values = pair.Value.Select(k =>
                    {
                        var token = row[k];
                        return token == null ||
                               token.Type == JTokenType.Null
                            ? "" : token.ToString().Trim();
                    }).ToArray();
                    if (values.All(v => v.Length == 0)) continue;
                    string value = string.Join(" + ", values);
                    // Length-prefixed typed signature: joining with
                    // " + " made (name="a + b", unit="c") collide
                    // with (name="a", unit="b + c"), and numeric 1
                    // with text "1" — valid catalogues rejected as
                    // duplicates Excel MATCH keeps apart. No trim in
                    // the signature: "برنج " and "برنج" are distinct
                    // cell values.
                    string signature = string.Join("", pair.Value.Select(k =>
                    {
                        var token = row[k];
                        if (token == null || token.Type == JTokenType.Null)
                            return "0:";
                        string raw = token.ToString();
                        char kind = token.Type == JTokenType.Integer ||
                                    token.Type == JTokenType.Float
                            ? 'n' : 's';
                        return kind + raw.Length.ToString(
                            CultureInfo.InvariantCulture) + ":" + raw + ";";
                    }));
                    if (!seen.Add(signature))
                        errors.Add("entity '" + entity.Key + "': duplicate sample " +
                                   string.Join("+", pair.Value) + " \"" +
                                   Short(value) + "\". Fix: key " +
                                   "values that autoFrom/stock match on must be " +
                                   "unique — distinguish them (کد، ولد، مدل) or " +
                                   "match on a code field instead of the name.");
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
                        // Key types: the drop-down offers the target
                        // field's cells and the sample must be text, so
                        // a numeric/date/computed target key can never
                        // MATCH the text the user picks (numeric 123
                        // vs text "123" is #N/A) — every autoFrom pull
                        // silently came back blank.
                        var lookupTargetField = target == null ? null
                            : target.Field(field.LookupField ?? "");
                        if (lookupTargetField != null &&
                            (lookupTargetField.IsComputed ||
                             KeyFamily(lookupTargetField) != "text"))
                            errors.Add(fat + ": lookup field \"" +
                                       field.LookupField + "\" in '" +
                                       target.Key + "' is type " +
                                       lookupTargetField.Type +
                                       "; a lookup key must be a typed text/choice/phone/jalali-date field. Fix: look up the name/code text field, not a number, date or formula.");
                        if (target == null)
                            errors.Add(fat + ": lookup entity \"" + field.LookupEntity + "\" does not exist. Known entities: " +
                                       string.Join(", ", spec.Entities.Select(e => e.Key)) + ".");
                        else if (target.Key == entity.Key)
                            errors.Add(fat + ": lookup cannot target its own entity.");
                        else if (target.Field(field.LookupField ?? "") == null)
                            errors.Add(fat + ": lookup field \"" + field.LookupField + "\" does not exist in entity '" + target.Key +
                                       "'. Its fields: " + string.Join(", ", target.Fields.Select(f => f.Key)) + ".");
                        else if (KeyFamily(target.Field(field.LookupField)) == "numeric")
                            // A lookup cell holds the drop-down text
                            // ("123"); MATCH is type-sensitive, so it
                            // never matches a numeric کد/نمبر column
                            // and every autoFrom/snapshot pull silently
                            // came back blank. Key on a text field
                            // (نام/کد as text), as templates do.
                            errors.Add(fat + ": lookup field \"" + field.LookupField +
                                       "\" in '" + target.Key + "' is numeric (" +
                                       target.Field(field.LookupField).Type +
                                       "); a lookup drop-down holds text and Excel MATCH " +
                                       "never matches text \"123\" to numeric 123, so pulls " +
                                       "would silently stay blank. Fix: look up a text " +
                                       "field (e.g. \"name\"), or make the code a text field.");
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
                            var autoValueField = target.Field(field.AutoFromValueField ?? "");
                            if (autoValueField == null)
                                errors.Add(fat + ": autoFrom valueField \"" + field.AutoFromValueField + "\" does not exist in '" + target.Key + "'.");
                            else if (field.IsNumeric && !autoValueField.IsNumeric)
                                errors.Add(fat + ": autoFrom valueField \"" + field.AutoFromValueField + "\" is type " + autoValueField.Type + " but this field is " + field.Type + "; a numeric field must pull a numeric value. Fix: pull the numeric price/amount field, or make this a text field.");
                            else if (!field.IsNumeric && autoValueField.IsNumeric)
                                errors.Add(fat + ": autoFrom valueField \"" + field.AutoFromValueField + "\" is numeric but this field is " + field.Type + "; the pull would land as a number in a text column (leading zeros and text matching lost). Fix: make this field number/money, or pull a text field.");
                            var autoMatchField = target.Field(field.AutoFromMatchField ?? "");
                            if (autoMatchField != null &&
                                (autoMatchField.IsComputed ||
                                 KeyFamily(autoMatchField) != "text"))
                                errors.Add(fat + ": autoFrom matchField \"" + field.AutoFromMatchField + "\" is type " + autoMatchField.Type + "; the lookup cell holds text, so MATCH against a numeric/date/computed key never matches. Fix: match on the text name/code field the lookup offers.");
                            if (autoValueField != null &&
                                !field.IsSnapshotHelper)
                                ValidatePullCurrency(errors, fat, "autoFrom",
                                    field, autoValueField);
                            if ((field.AutoFromAlsoMatchField == null) !=
                                (field.AutoFromAlsoSelfField == null))
                                errors.Add(fat + ": autoFrom alsoMatchField and alsoSelfField must be given together (the second key dimension, e.g. unit).");
                            if (field.AutoFromAlsoMatchField != null &&
                                target.Field(field.AutoFromAlsoMatchField) == null)
                                errors.Add(fat + ": autoFrom alsoMatchField \"" + field.AutoFromAlsoMatchField + "\" does not exist in '" + target.Key + "'.");
                            if (field.AutoFromAlsoSelfField != null &&
                                entity.Field(field.AutoFromAlsoSelfField) == null)
                                errors.Add(fat + ": autoFrom alsoSelfField \"" + field.AutoFromAlsoSelfField + "\" does not exist here.");
                            if (field.AutoFromAlsoSelfField != null &&
                                field.AutoFromAlsoSelfField == field.Key)
                                errors.Add(fat + ": autoFrom alsoSelfField cannot be the pulled field itself. Fix: name the unit/dimension field here.");
                            if ((field.AutoFromAlso2MatchField == null) !=
                                (field.AutoFromAlso2SelfField == null))
                                errors.Add(fat + ": autoFrom also2MatchField and also2SelfField must be given together (the third key dimension, e.g. batch).");
                            if (field.AutoFromAlso2MatchField != null &&
                                field.AutoFromAlsoMatchField == null)
                                errors.Add(fat + ": autoFrom also2* needs alsoMatchField/alsoSelfField first (dimensions in order: name, unit, batch).");
                            if (field.AutoFromAlso2MatchField != null &&
                                target.Field(field.AutoFromAlso2MatchField) == null)
                                errors.Add(fat + ": autoFrom also2MatchField \"" + field.AutoFromAlso2MatchField + "\" does not exist in '" + target.Key + "'.");
                            if (field.AutoFromAlso2SelfField != null &&
                                entity.Field(field.AutoFromAlso2SelfField) == null)
                                errors.Add(fat + ": autoFrom also2SelfField \"" + field.AutoFromAlso2SelfField + "\" does not exist here.");
                            if (field.AutoFromAlso2SelfField != null &&
                                field.AutoFromAlso2SelfField == field.Key)
                                errors.Add(fat + ": autoFrom also2SelfField cannot be the pulled field itself. Fix: name the batch/dimension field here.");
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
                        // Catalogue side too: a دالر catalogue price
                        // snapshotted into an افغانی sale relabels the
                        // amount (USD 10 became 20 AFN total).
                        var catalogue = spec.Entity(field.SnapshotFromEntity ?? "");
                        if (catalogue != null &&
                            AccountingSemantics.CurrencyField(catalogue) != null)
                            errors.Add(fat + ": snapshotFrom catalogue '" +
                                       catalogue.Key + "' mixes currencies (" +
                                       string.Join("/", AccountingSemantics
                                           .CurrencyField(catalogue).Choices) +
                                       ") — one snapshot rate cannot carry " +
                                       "both. Fix: one catalogue sheet per " +
                                       "currency, or a typed نرخ ثابت هر فروش.");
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
                            else
                                ValidatePullCurrency(errors, fat,
                                    "snapshotFrom", field, valueField);
                            if ((field.SnapshotAlsoMatchField == null) !=
                                (field.SnapshotAlsoSelfField == null))
                                errors.Add(fat + ": snapshotFrom alsoMatchField and alsoSelfField must be given together (the second key dimension, e.g. unit, so same-name items in different units keep separate rates).");
                            if (field.SnapshotAlsoMatchField != null &&
                                target.Field(field.SnapshotAlsoMatchField) == null)
                                errors.Add(fat + ": snapshotFrom alsoMatchField \"" + field.SnapshotAlsoMatchField + "\" does not exist in '" + target.Key + "'.");
                            if (field.SnapshotAlsoSelfField != null &&
                                entity.Field(field.SnapshotAlsoSelfField) == null)
                                errors.Add(fat + ": snapshotFrom alsoSelfField \"" + field.SnapshotAlsoSelfField + "\" does not exist here.");
                            if (field.SnapshotAlsoSelfField != null &&
                                field.SnapshotAlsoSelfField == field.Key)
                                errors.Add(fat + ": snapshotFrom alsoSelfField cannot be the rate field itself. Fix: name the unit/dimension field here.");
                            if ((field.SnapshotAlso2MatchField == null) !=
                                (field.SnapshotAlso2SelfField == null))
                                errors.Add(fat + ": snapshotFrom also2MatchField and also2SelfField must be given together (the third key dimension, e.g. batch, so same medicine+unit in different batches keep separate rates).");
                            if (field.SnapshotAlso2MatchField != null &&
                                field.SnapshotAlsoMatchField == null)
                                errors.Add(fat + ": snapshotFrom also2* needs alsoMatchField/alsoSelfField first (dimensions in order: name, unit, batch).");
                            if (field.SnapshotAlso2MatchField != null &&
                                target.Field(field.SnapshotAlso2MatchField) == null)
                                errors.Add(fat + ": snapshotFrom also2MatchField \"" + field.SnapshotAlso2MatchField + "\" does not exist in '" + target.Key + "'.");
                            if (field.SnapshotAlso2SelfField != null &&
                                entity.Field(field.SnapshotAlso2SelfField) == null)
                                errors.Add(fat + ": snapshotFrom also2SelfField \"" + field.SnapshotAlso2SelfField + "\" does not exist here.");
                            if (field.SnapshotAlso2SelfField != null &&
                                field.SnapshotAlso2SelfField == field.Key)
                                errors.Add(fat + ": snapshotFrom also2SelfField cannot be the rate field itself. Fix: name the batch/dimension field here.");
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
                        var seenTerms = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var term in field.AggregateTerms)
                        {
                            string termKey = string.Join("\u001f", new[]
                            {
                                term.Entity ?? "", term.MatchField ?? "",
                                term.ValueField ?? "",
                                term.Sign.ToString(CultureInfo.InvariantCulture),
                                term.ExcludeField ?? "",
                                string.Join("\u001e",
                                    (term.ExcludeValues ?? new string[0])
                                        .Select(v => FoldKey(v))
                                        .OrderBy(v => v, StringComparer.Ordinal)),
                                string.Join("\u001e",
                                    (term.ExtraMatches ??
                                     new List<KeyValuePair<string, string>>())
                                        .Select(x => x.Key + "=" + x.Value)
                                        .OrderBy(v => v, StringComparer.Ordinal))
                            });
                            if (!seenTerms.Add(termKey))
                                errors.Add(fat + ": duplicate aggregate term (" +
                                           term.Entity + "." + term.ValueField +
                                           ", sign " + term.Sign +
                                           ") would double-count the same movement rows. Fix: list each movement term once.");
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
                            if (term.ExtraMatches != null)
                                foreach (var extra in term.ExtraMatches)
                                {
                                    var extraTarget = target.Field(extra.Key ?? "");
                                    var extraSelf = entity.Field(extra.Value ?? "");
                                    if (extraTarget == null || extraSelf == null)
                                        errors.Add(fat + ": aggregate extraMatches \"" +
                                                   extra.Key + "\"/\"" + extra.Value +
                                                   "\" must name a field in '" +
                                                   target.Key + "' and a field here.");
                                    else if (extra.Value == field.Key ||
                                             extra.Key == field.Key &&
                                             target.Key == entity.Key)
                                        errors.Add(fat + ": aggregate extraMatches cannot match on the aggregate field itself (circular).");
                                    else if (KeyFamily(extraSelf) != null &&
                                             KeyFamily(extraTarget) != null &&
                                             KeyFamily(extraSelf) !=
                                                 KeyFamily(extraTarget))
                                        errors.Add(fat + ": aggregate extraMatches \"" +
                                                   extra.Value + "\" (" + extraSelf.Type +
                                                   ") cannot match \"" + extra.Key +
                                                   "\" (" + extraTarget.Type +
                                                   ") in '" + target.Key +
                                                   "' — SUMIFS would match nothing.");
                                }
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
                                 !target.Field(term.ValueField).IsNumeric ||
                                 target.Field(term.ValueField).Type == "id"))
                                // id is IsNumeric (sequence) but summing
                                // it adds row numbers, not quantities —
                                // same refusal as summary sum over id.
                                errors.Add(fat + ": aggregate valueField \"" + term.ValueField +
                                           "\" must be a numeric field in '" + target.Key +
                                           "' (omit it to count rows).");
                            // An aggregate SUMIFS has no currency criteria:
                            // summing a money field of a mixed افغانی/دالر
                            // movement sheet would add currencies together
                            // into one derived balance.
                            var targetCurrency =
                                AccountingSemantics.CurrencyField(target);
                            if (term.ValueField != null &&
                                target.Field(term.ValueField) != null &&
                                targetCurrency != null &&
                                term.AlsoMatchField != targetCurrency.Key &&
                                term.Also2MatchField != targetCurrency.Key &&
                                (term.ExtraMatches == null ||
                                 !term.ExtraMatches.Any(
                                     x => x.Key == targetCurrency.Key)) &&
                                AccountingSemantics.IsMoneyLike(
                                    target, target.Field(term.ValueField)))
                                errors.Add(fat + ": aggregate sums money field \"" +
                                           term.ValueField + "\" of '" + target.Key +
                                           "', which mixes افغانی/دالر — one derived " +
                                           "total would add currencies together. Fix: " +
                                           "one aggregate field per currency over " +
                                           "single-currency movement sheets, or sum a " +
                                           "quantity field instead.");
                            // Unit analogue: quantity from a mixed-unit
                            // movement sheet needs the unit dimension,
                            // or سیر sales deduct کیلو stock.
                            var targetUnit =
                                AccountingSemantics.UnitField(target);
                            if (term.ValueField != null &&
                                target.Field(term.ValueField) != null &&
                                targetUnit != null &&
                                AccountingSemantics.IsQuantityLike(
                                    target, target.Field(term.ValueField)) &&
                                term.AlsoMatchField != targetUnit.Key &&
                                term.Also2MatchField != targetUnit.Key &&
                                (term.ExtraMatches == null ||
                                 !term.ExtraMatches.Any(
                                     x => x.Key == targetUnit.Key)))
                                errors.Add(fat + ": aggregate sums quantity field \"" +
                                           term.ValueField + "\" of '" + target.Key +
                                           "', which mixes units (" +
                                           string.Join("/", targetUnit.Choices) +
                                           ") without matching the unit dimension — different units would add together. Fix: alsoMatchField/alsoSelfField on the unit fields.");
                            if (term.ExcludeField != null &&
                                target.Field(term.ExcludeField) == null)
                                errors.Add(fat + ": aggregate excludeField \"" + term.ExcludeField +
                                           "\" does not exist in '" + target.Key + "'.");
                            // A misspelled exclude value (لغو‌شده for لغو)
                            // silently excluded nothing from stock.
                            var excludeTarget = term.ExcludeField == null
                                ? null : target.Field(term.ExcludeField);
                            if (excludeTarget != null &&
                                excludeTarget.Type == "choice" &&
                                excludeTarget.Choices != null &&
                                term.ExcludeValues != null)
                                foreach (string v in term.ExcludeValues)
                                    // Blank (exclude blank cells) and the
                                    // known bilingual excluded/pending
                                    // vocabulary are deliberate (leave
                                    // primitive); only true typos error.
                                    if (!string.IsNullOrWhiteSpace(v) &&
                                        !AccountingSemantics.IsKnownExcludedValue(v) &&
                                        !excludeTarget.Choices.Any(c =>
                                            string.Equals((c ?? "").Trim(), v,
                                                StringComparison.OrdinalIgnoreCase)))
                                        errors.Add(fat + ": aggregate excludeValues entry \"" + v +
                                                   "\" is not a choice of '" + term.ExcludeField +
                                                   "' (" + string.Join("/", excludeTarget.Choices) +
                                                   ") — it would exclude nothing. Fix: use the exact choice text.");
                            if ((term.AlsoMatchField == null) !=
                                (term.AlsoSelfField == null))
                                errors.Add(fat + ": aggregate alsoMatchField and alsoSelfField " +
                                           "must be given together (the second dimension, " +
                                           "e.g. unit, movement rows must match).");
                            if (term.AlsoMatchField != null &&
                                target.Field(term.AlsoMatchField) == null)
                                errors.Add(fat + ": aggregate alsoMatchField \"" + term.AlsoMatchField +
                                           "\" does not exist in '" + target.Key + "'.");
                            if (term.AlsoSelfField != null &&
                                entity.Field(term.AlsoSelfField) == null)
                                errors.Add(fat + ": aggregate alsoSelfField \"" + term.AlsoSelfField +
                                           "\" does not exist here.");
                            if ((term.Also2MatchField == null) !=
                                (term.Also2SelfField == null))
                                errors.Add(fat + ": aggregate also2MatchField and also2SelfField " +
                                           "must be given together (the third dimension, " +
                                           "e.g. leave year, movement rows must match).");
                            if (term.Also2MatchField != null &&
                                target.Field(term.Also2MatchField) == null)
                                errors.Add(fat + ": aggregate also2MatchField \"" + term.Also2MatchField +
                                           "\" does not exist in '" + target.Key + "'.");
                            if (term.Also2SelfField != null &&
                                entity.Field(term.Also2SelfField) == null)
                                errors.Add(fat + ": aggregate also2SelfField \"" + term.Also2SelfField +
                                           "\" does not exist here.");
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

            // Cross-entity computed cycles: a.stock aggregates
            // b.stock while b.stock aggregates a.stock (or a formula
            // chain through an aggregate) compiles to circular Excel
            // references; the intra-entity FormulaCycle cannot see it
            // and the expected-value evaluator masked it as zero.
            {
                var edges = new Dictionary<string, List<string>>(
                    StringComparer.Ordinal);
                foreach (var entity in spec.Entities)
                    foreach (var field in entity.Fields)
                    {
                        if (!field.IsComputed) continue;
                        var deps = new List<string>();
                        if (!string.IsNullOrWhiteSpace(field.Formula))
                            foreach (Match m in Regex.Matches(field.Formula,
                                         @"\{([a-z][a-z0-9_]*)\}"))
                            {
                                var dep = entity.Field(m.Groups[1].Value);
                                if (dep != null && dep.IsComputed)
                                    deps.Add(entity.Key + "." + dep.Key);
                            }
                        if (field.IsAggregate)
                            foreach (var term in field.AggregateTerms)
                            {
                                var target = spec.Entity(term.Entity ?? "");
                                var dep = target == null || term.ValueField == null
                                    ? null : target.Field(term.ValueField);
                                if (dep != null && dep.IsComputed &&
                                    !(target.Key == entity.Key))
                                    deps.Add(target.Key + "." + dep.Key);
                            }
                        if (field.AutoFromEntity != null)
                        {
                            var target = spec.Entity(field.AutoFromEntity);
                            var dep = target == null
                                ? null : target.Field(field.AutoFromValueField ?? "");
                            if (dep != null && dep.IsComputed)
                                deps.Add(target.Key + "." + dep.Key);
                        }
                        edges[entity.Key + "." + field.Key] = deps;
                    }
                var state = new Dictionary<string, int>(StringComparer.Ordinal);
                Func<string, List<string>, bool> visit = null;
                visit = (node, path) =>
                {
                    int mark;
                    if (state.TryGetValue(node, out mark))
                        return mark == 1;
                    state[node] = 1;
                    path.Add(node);
                    List<string> deps;
                    if (edges.TryGetValue(node, out deps))
                        foreach (string dep in deps)
                            if (visit(dep, path)) return true;
                    path.RemoveAt(path.Count - 1);
                    state[node] = 2;
                    return false;
                };
                foreach (string node in edges.Keys.ToList())
                {
                    var path = new List<string>();
                    if (visit(node, path))
                    {
                        errors.Add("computed fields form a cross-entity " +
                            "cycle (" + string.Join(" -> ", path) +
                            "). Fix: compute one side from typed inputs, " +
                            "not from the other side's derived column.");
                        break;
                    }
                }
            }

            // نرخ ثابت هر فروش guard: a live money pull (autoFrom) may be
            // displayed, but it must never feed a total/balance/summary/
            // aggregate — editing the catalogue price would silently
            // rewrite every past sale. Transaction rates snapshot instead.
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields)
                {
                    if (field.AutoFromEntity == null)
                        continue;
                    // Money-ness is semantic, not the declared type:
                    // type:"number" label:"نرخ (افغانی)" pulling
                    // sell_price fed totals exactly like money did.
                    var pullTarget = spec.Entity(field.AutoFromEntity);
                    var pullValue = pullTarget == null ? null
                        : pullTarget.Field(field.AutoFromValueField ?? "");
                    if (!AccountingSemantics.IsMoneyLike(entity, field) &&
                        !(pullValue != null &&
                          AccountingSemantics.IsMoneyLike(
                              pullTarget, pullValue)))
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
                                   (field.AutoFromAlsoMatchField == null ? "" :
                                       "\",\"alsoMatchField\":\"" + field.AutoFromAlsoMatchField +
                                       "\",\"alsoSelfField\":\"" + field.AutoFromAlsoSelfField) +
                                   (field.AutoFromAlso2MatchField == null ? "" :
                                       "\",\"also2MatchField\":\"" + field.AutoFromAlso2MatchField +
                                       "\",\"also2SelfField\":\"" + field.AutoFromAlso2SelfField) +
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
                        ((string.IsNullOrWhiteSpace(metric.Criteria) &&
                          !metric.CriteriaBlank) ||
                         entity.Field(metric.Field ?? "") == null))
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
                    // Dead criteria: a typo'd choice (حاظر for حاضر) or
                    // non-numeric text on a numeric column can never
                    // match a row, so the گزارش showed a verified,
                    // plausible-looking zero forever. Runs after the
                    // fold-canonicalisation above, so a folded spelling
                    // of a real choice is already exact here.
                    if ((metric.Aggregate == "countif" ||
                         metric.Aggregate == "sumif") &&
                        !metric.CriteriaBlank &&
                        !string.IsNullOrWhiteSpace(metric.Criteria) &&
                        entity.Field(metric.Field ?? "") != null)
                    {
                        var criteriaField = entity.Field(metric.Field);
                        string criteria = metric.Criteria.Trim();
                        if (criteriaField.Type == "choice" &&
                            criteriaField.Choices != null &&
                            !criteriaField.Choices.Any(c =>
                                string.Equals((c ?? "").Trim(), criteria,
                                    StringComparison.OrdinalIgnoreCase)))
                            errors.Add("summary metric \"" + metric.Label +
                                       "\": criteria \"" + criteria +
                                       "\" is not a choice of '" +
                                       criteriaField.Key + "' (" +
                                       string.Join("/",
                                           criteriaField.Choices) +
                                       ") — it would always count zero. " +
                                       "Fix: use the exact choice text.");
                        else if (criteriaField.IsNumeric &&
                                 criteriaField.Type != "choice")
                        {
                            string normalized =
                                Util.LocalizedNumber.Normalize(criteria);
                            double parsed;
                            if (normalized == null ||
                                !double.TryParse(normalized,
                                    System.Globalization.NumberStyles.Float,
                                    System.Globalization.CultureInfo
                                        .InvariantCulture, out parsed))
                                errors.Add("summary metric \"" +
                                           metric.Label +
                                           "\": criteria \"" + criteria +
                                           "\" is not numeric but '" +
                                           criteriaField.Key +
                                           "' is a numeric column — it " +
                                           "would always count zero. Fix: " +
                                           "use a numeric criteria or a " +
                                           "text/choice field.");
                        }
                    }
                    if ((metric.Aggregate == "sum" ||
                         metric.Aggregate == "average") &&
                        entity.Field(metric.Field ?? "") != null &&
                        entity.Field(metric.Field).Type == "id")
                        errors.Add("summary metric \"" + metric.Label + "\": sum/average over the id field sums the row-number sequence. Fix: use count for record totals.");
                    if (metric.Aggregate == "sumif" &&
                        (entity.Field(metric.SumField ?? "") == null || !entity.Field(metric.SumField).IsNumeric))
                        errors.Add("summary metric \"" + metric.Label + "\": sumif needs a numeric sumField.");
                    if (metric.Aggregate == "sumif" &&
                        entity.Field(metric.SumField ?? "") != null &&
                        (entity.Field(metric.SumField).Type == "id" ||
                         metric.SumField == "id" ||
                         AccountingSemantics.IsCumulative(entity,
                             entity.Field(metric.SumField))))
                        errors.Add("summary metric \"" + metric.Label +
                                   "\": sumif over '" + metric.SumField +
                                   "' sums " +
                                   (metric.SumField == "id" ||
                                    entity.Field(metric.SumField).Type == "id"
                                       ? "the auto id sequence (capacity, not data)"
                                       : "a cumulative per-key balance repeated on every row") +
                                   ". Fix: sum a typed movement field instead.");
                    if (metric.Aggregate == "sumif" &&
                        entity.Field(metric.SumField ?? "") != null)
                    {
                        var unitField = AccountingSemantics.UnitField(entity);
                        if (unitField != null &&
                            metric.Field != unitField.Key &&
                            AccountingSemantics.IsQuantityLike(
                                entity, entity.Field(metric.SumField)))
                            errors.Add("summary metric \"" + metric.Label + "\": '" +
                                       entity.Key + "' mixes units; this sumif " +
                                       "would add دانه and کیلو and لیتر together. Fix: one " +
                                       "sumif metric per unit (field \"" +
                                       unitField.Key + "\", criteria the " +
                                       "unit, sumField \"" + metric.SumField + "\").");
                    }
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
                        else if (field.Type == "id" || field.Key == "id" ||
                                 AccountingSemantics.IsCumulative(entity, field))
                            errors.Add("summary metric \"" + metric.Label +
                                       "\": " + metric.Aggregate + " over '" +
                                       field.Key + "' " +
                                       (field.Type == "id" || field.Key == "id"
                                           ? "sums the auto id sequence (capacity, not data)"
                                           : "repeats a cumulative per-key balance once per row") +
                                       ". Fix: " + metric.Aggregate +
                                       " a typed movement field instead.");
                        var metricUnit = AccountingSemantics.UnitField(entity);
                        if (field != null && metricUnit != null &&
                            AccountingSemantics.IsQuantityLike(entity, field))
                            errors.Add("summary metric \"" + metric.Label + "\": '" +
                                       entity.Key + "' mixes units; a plain " +
                                       metric.Aggregate + " would add دانه and کیلو " +
                                       "and لیتر together. Fix: one sumif metric per " +
                                       "unit (field \"" + metricUnit.Key +
                                       "\", criteria the unit, sumField \"" +
                                       field.Key + "\").");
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
            if (HasConstantZeroDivisor(formula))
                errors.Add(fat + ": formula divides by a constant zero; every row would show blank. Fix: divide by a field (blank until it is present) or a non-zero constant.");
            // Percent convention is one everywhere (db1937): a فیصدی
            // value is a fraction (0.10) and the % format displays it
            // as 10.0%. Scaling by 100 displays 1000.0%, and dividing
            // a percent field by 100 again shrinks a تخفیف 100x.
            bool scalesBy100 = Regex.IsMatch(formula,
                @"(\*\s*100(?![0-9.])|(?<![0-9.])100\s*\*)");
            if (IsPercentFormulaField(field) && scalesBy100)
                errors.Add(fat + ": percent formula must stay a fraction (e.g. \"{spent}/{allotted}\"); " +
                           "the % format already displays 0.64 as 64.0%, so \"*100\" would show 6400.0%. " +
                           "Fix: remove the *100.");
            if (Regex.IsMatch(formula, @"/\s*\(?\s*100(?![0-9.])") &&
                placeholders.Any(key =>
                {
                    var target = entity.Field(key);
                    return target != null && IsPercentFormulaField(target);
                }))
                errors.Add(fat + ": a percent field already holds a fraction (0.10 = 10%), " +
                           "so dividing by 100 makes the result 100x too small. " +
                           "Fix: multiply by the percent field directly, without /100.");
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
            else
            {
            }
        }

        /// <summary>Constant arithmetic only (no placeholders);
        /// false on division by zero or malformed input.</summary>
        /// <summary>فیصدی/percent field holding a fraction (db1937):
        /// money and amount-after-discount headings are money, not
        /// percents.</summary>
        internal static bool IsPercentFormulaField(DbField field)
        {
            if (field == null || field.Type == "money") return false;
            string key = field.Key ?? "";
            string label = FoldKey(field.Label ?? "");
            bool hint = key.IndexOf("percent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        key.IndexOf("pct", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        label.Contains("فیصد") || label.Contains("درصد") ||
                        label.Contains("%") || label.Contains("\u066A") ||
                        label.IndexOf("percent", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!hint) return false;
            if (field.Type == "formula" &&
                (label.Contains("افغانی") || label.Contains("دالر") ||
                 label.Contains("کلدار") ||
                 label.IndexOf("afn", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 label.IndexOf("usd", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 ((label.Contains("مبلغ") || label.Contains("قیمت") ||
                   label.IndexOf("amount", StringComparison.OrdinalIgnoreCase) >= 0) &&
                  (label.Contains("%") || label.Contains("فیصد") ||
                   label.Contains("درصد")))))
                return false;
            return field.Type == "number" || field.Type == "formula";
        }

        /// <summary>True when a '/' is followed by a constant factor
        /// that evaluates to zero (0, 0.0, (2-2), -(3*0)): the guarded
        /// formula would be blank on every row forever, which reads
        /// as missing data instead of a broken spec. Division by a
        /// field stays legal (blank until the field is present).</summary>
        private static bool HasConstantZeroDivisor(string formula)
        {
            for (int i = 0; i < formula.Length; i++)
            {
                if (formula[i] != '/') continue;
                int j = i + 1;
                while (j < formula.Length && char.IsWhiteSpace(formula[j])) j++;
                while (j < formula.Length &&
                       (formula[j] == '+' || formula[j] == '-'))
                {
                    j++;
                    while (j < formula.Length && char.IsWhiteSpace(formula[j])) j++;
                }
                if (j >= formula.Length) continue;
                string factor = null;
                if (formula[j] == '(')
                {
                    int depth = 0, k = j;
                    for (; k < formula.Length; k++)
                    {
                        if (formula[k] == '(') depth++;
                        else if (formula[k] == ')' && --depth == 0) break;
                    }
                    if (k < formula.Length)
                        factor = formula.Substring(j + 1, k - j - 1);
                }
                else if (char.IsDigit(formula[j]) || formula[j] == '.')
                {
                    int k = j;
                    while (k < formula.Length &&
                           (char.IsDigit(formula[k]) || formula[k] == '.'))
                        k++;
                    factor = formula.Substring(j, k - j);
                }
                if (factor == null || factor.Contains("{")) continue;
                double value;
                if (!TryEvalConstant(factor, out value) || value == 0)
                    return true;
            }
            return false;
        }

        /// <summary>Constant arithmetic only (no placeholders);
        /// false on division by zero or malformed input.</summary>
        private static bool TryEvalConstant(string text, out double value)
        {
            int pos = 0;
            value = 0;
            Func<double> factor = null;
            Func<double> term = null;
            Func<double> expr = null;
            bool ok = true;
            factor = () =>
            {
                while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
                if (pos < text.Length && (text[pos] == '+' || text[pos] == '-'))
                {
                    char sign = text[pos++];
                    double inner = factor();
                    return sign == '-' ? -inner : inner;
                }
                if (pos < text.Length && text[pos] == '(')
                {
                    pos++;
                    double inner = expr();
                    while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
                    if (pos >= text.Length || text[pos] != ')') { ok = false; return 0; }
                    pos++;
                    return inner;
                }
                int start = pos;
                while (pos < text.Length &&
                       (char.IsDigit(text[pos]) || text[pos] == '.')) pos++;
                double number;
                if (start == pos || !double.TryParse(
                        text.Substring(start, pos - start),
                        NumberStyles.Float, CultureInfo.InvariantCulture,
                        out number))
                { ok = false; return 0; }
                return number;
            };
            term = () =>
            {
                double left = factor();
                while (ok)
                {
                    while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
                    if (pos >= text.Length ||
                        (text[pos] != '*' && text[pos] != '/')) break;
                    char op = text[pos++];
                    double right = factor();
                    if (op == '/' && right == 0) { ok = false; return 0; }
                    left = op == '*' ? left * right : left / right;
                }
                return left;
            };
            expr = () =>
            {
                double left = term();
                while (ok)
                {
                    while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
                    if (pos >= text.Length ||
                        (text[pos] != '+' && text[pos] != '-')) break;
                    char op = text[pos++];
                    double right = term();
                    left = op == '+' ? left + right : left - right;
                }
                return left;
            };
            value = expr();
            while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
            return ok && pos == text.Length &&
                   !double.IsNaN(value) && !double.IsInfinity(value);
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
            // At most ONE currency unit, at one end: "$1 2,3 AFN"
            // used to strip both symbols and every separator and
            // silently become 123 — a different amount in a
            // different currency. Two units is a contradiction the
            // model must repair, not a number to guess.
            int unitCount = 0;
            foreach (string unit in units)
            {
                if (v.StartsWith(unit, StringComparison.OrdinalIgnoreCase))
                {
                    unitCount++;
                    v = v.Substring(unit.Length).Trim();
                    break;
                }
            }
            foreach (string unit in units)
            {
                if (v.EndsWith(unit, StringComparison.OrdinalIgnoreCase))
                {
                    unitCount++;
                    v = v.Substring(0, v.Length - unit.Length).Trim();
                    break;
                }
            }
            if (unitCount > 1 || v.Length == 0) return false;
            v = JalaliCalendar.NormalizeDigits(v)
                .Replace('٫', '.').Replace('−', '-');
            // Thousands separators must group by three with ONE
            // separator kind: "1,250" and "1 250" coerce, but
            // "1,2,3" (123?) and "12,34" (decimal comma 12.34, or
            // 1234?) are ambiguous and must not silently change
            // the amount.
            string sign = "";
            if (v.StartsWith("+") || v.StartsWith("-"))
            { sign = v.Substring(0, 1); v = v.Substring(1); }
            string exponent = "";
            int eAt = v.IndexOfAny(new[] { 'e', 'E' });
            if (eAt >= 0)
            {
                exponent = v.Substring(eAt);
                v = v.Substring(0, eAt);
                if (!Regex.IsMatch(exponent, @"^[eE][+-]?\d+$"))
                    return false;
            }
            string[] dotParts = v.Split('.');
            if (dotParts.Length > 2) return false;
            string intPart = dotParts[0];
            string fracPart = dotParts.Length == 2 ? dotParts[1] : null;
            if (fracPart != null &&
                (fracPart.Length == 0 ||
                 !fracPart.All(char.IsDigit)))
                return false;
            char[] separators = { ',', '٬', ' ', '\u00A0' };
            char usedSeparator = '\0';
            foreach (char sep in separators)
                if (intPart.IndexOf(sep) >= 0)
                {
                    if (usedSeparator != '\0') return false;
                    usedSeparator = sep;
                }
            string intDigits;
            if (usedSeparator == '\0')
            {
                if (intPart.Length == 0 && fracPart == null) return false;
                if (!intPart.All(char.IsDigit)) return false;
                intDigits = intPart;
            }
            else
            {
                if (exponent.Length > 0) return false;
                string[] groups = intPart.Split(usedSeparator);
                if (groups.Length < 2 ||
                    groups[0].Length < 1 || groups[0].Length > 3 ||
                    !groups[0].All(char.IsDigit))
                    return false;
                for (int g = 1; g < groups.Length; g++)
                    if (groups[g].Length != 3 ||
                        !groups[g].All(char.IsDigit))
                        return false;
                intDigits = string.Concat(groups);
            }
            if (intDigits.Length == 0) intDigits = "0";
            string normalized = sign + intDigits +
                (fracPart == null ? "" : "." + fracPart) + exponent;
            return double.TryParse(normalized, NumberStyles.Float,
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
            // Same-IMEI resale in samples: a lookup IMEI column (sales)
            // sold the same device twice in sample rows and per-device
            // stock went negative with no spec error. Returned/
            // cancelled rows do not count (resale after return is
            // legitimate), mirroring the live highlight rule.
            foreach (var imeiField in entity.Fields.Where(f =>
                         f.Type == "lookup" &&
                         f.Key.IndexOf("imei",
                             StringComparison.OrdinalIgnoreCase) >= 0))
            {
                var seenImei = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);
                for (int r = 0; r < entity.Rows.Count; r++)
                {
                    var row = entity.Rows[r];
                    var status = row["status"];
                    string statusText = status == null ? ""
                        : status.ToString();
                    if (statusText == "برگشتی" || statusText == "لغو" ||
                        string.Equals(statusText, "Returned",
                            StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(statusText, "Cancelled",
                            StringComparison.OrdinalIgnoreCase))
                        continue;
                    var imei = row[imeiField.Key];
                    if (imei == null ||
                        imei.Type == JTokenType.Null) continue;
                    string key = imei.ToString().Trim();
                    if (key.Length == 0) continue;
                    if (!seenImei.Add(key))
                        errors.Add("entity '" + entity.Key + "' rows[" +
                            r + "]." + imeiField.Key + " sells IMEI \"" +
                            Short(key) + "\" a second time. Fix: one " +
                            "active sale per IMEI; mark the earlier sale " +
                            "برگشتی/لغو if the phone came back.");
                }
            }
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
                                string sampleText = ((string)value).Trim();
                                // A فیصدی sample written "10%" (or
                                // ٪۱۰) is the fraction 0.10 the %
                                // format expects; it used to fail
                                // coercion outright while a plain
                                // 10 displayed as 1000.0%.
                                bool percentSample =
                                    field.Type == "number" &&
                                    IsPercentFormulaField(field) &&
                                    sampleText.Count(c => c == '%' ||
                                                          c == '\u066A') == 1 &&
                                    (sampleText.EndsWith("%") ||
                                     sampleText.EndsWith("\u066A") ||
                                     sampleText.StartsWith("%") ||
                                     sampleText.StartsWith("\u066A"));
                                if (percentSample)
                                {
                                    string inner = sampleText.Trim('%', '\u066A').Trim();
                                    if (!inner.Any(c => char.IsLetter(c) ||
                                                        c == '$' || c == '؋') &&
                                        TryCoerceSampleNumber(inner, out coerced))
                                    {
                                        property.Value = new JValue(coerced / 100.0);
                                        value = property.Value;
                                    }
                                }
                                else if (TryCoerceSampleNumber((string)value, out coerced))
                                {
                                    property.Value = coerced == Math.Truncate(coerced) &&
                                                     Math.Abs(coerced) < 9e15
                                        ? new JValue((long)coerced)
                                        : new JValue(coerced);
                                    value = property.Value;
                                }
                            }
                            // Percent convention: the field stores a
                            // fraction (0.1 = 10.0%). A sample written
                            // "10%"/"۱۰٪" or bare 10 (what typing 10
                            // into a percent-formatted cell means in
                            // Excel) must land as 0.1, not display as
                            // 1000.0%. Values <= 1 are already
                            // fractions and stay untouched.
                            bool percentField = field.Type == "number" &&
                                DesignSystem.IsPercentField(field);
                            if (percentField && value.Type == JTokenType.String)
                            {
                                string rawPercent = ((string)value).Trim();
                                if (rawPercent.EndsWith("%") ||
                                    rawPercent.EndsWith("٪"))
                                {
                                    double pct;
                                    if (TryCoerceSampleNumber(
                                            rawPercent.Substring(0,
                                                rawPercent.Length - 1),
                                            out pct))
                                    {
                                        property.Value = new JValue(pct / 100.0);
                                        value = property.Value;
                                    }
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
                                else if (percentField && Math.Abs(amount) > 1)
                                {
                                    amount = amount / 100.0;
                                    property.Value = new JValue(amount);
                                    value = property.Value;
                                }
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
                // Leave shape (from_date/to_date/days): days typed
                // independently of the dates deducted whatever was
                // typed (1403/07/01-05 with days:30, or to<from).
                // Sample rows must reconcile exactly; live rows are
                // the user's register, flagged by the balance itself.
                if (fieldByKey.ContainsKey("from_date") &&
                    fieldByKey.ContainsKey("to_date") &&
                    fieldByKey.ContainsKey("days") &&
                    row["from_date"] != null && row["to_date"] != null &&
                    row["days"] != null &&
                    (row["days"].Type == JTokenType.Integer ||
                     row["days"].Type == JTokenType.Float))
                {
                    int fy, fm, fd, ty, tm, td;
                    if (JalaliCalendar.TryParse(row["from_date"].ToString(),
                            out fy, out fm, out fd) &&
                        JalaliCalendar.TryParse(row["to_date"].ToString(),
                            out ty, out tm, out td))
                    {
                        int span = JalaliCalendar.DaysBetween(
                            fy, fm, fd, ty, tm, td) + 1;
                        double days = Convert.ToDouble(row["days"],
                            CultureInfo.InvariantCulture);
                        if (span < 1 || days != span)
                            errors.Add("entity '" + entity.Key + "' rows[" +
                                       r + "].days is " + days +
                                       " but from_date..to_date spans " +
                                       span + " day(s). Fix: days must " +
                                       "equal the inclusive Jalali span.");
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
