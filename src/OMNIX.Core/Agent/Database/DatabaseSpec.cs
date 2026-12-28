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
        /// <summary>Non-fatal omissions the user must see before
        /// approving (e.g. auto summary metrics dropped at the cap).
        /// Surfaced in the build preview; never silent.</summary>
        public List<string> Warnings = new List<string>();

        public bool IsPersian { get { return Language != "en"; } }
        public DbEntity Entity(string key)
        {
            if (Entities == null) return null;
            return Entities.FirstOrDefault(e => e != null &&
                string.Equals(e.Key, key, StringComparison.Ordinal));
        }

        /// <summary>The type of the VALUES a field carries, following
        /// indirection: a text autoFrom pulling a jalali-date value
        /// and a lookup offering jalali-date values both carry Jalali
        /// text verbatim (digit script included), so every Jalali
        /// guard keyed on the direct Type alone missed them and the
        /// summary/aggregate counted zero cross-script.</summary>
        public string EffectiveType(DbField field)
        {
            var seen = new HashSet<DbField>();
            while (field != null && seen.Add(field))
            {
                string targetKey = field.AutoFromEntity ??
                    (field.Type == "lookup" ? field.LookupEntity : null);
                string targetField = field.AutoFromEntity != null
                    ? field.AutoFromValueField : field.LookupField;
                if (targetKey == null || targetField == null)
                    return field.Type;
                var target = Entity(targetKey);
                field = target == null ? null : target.Field(targetField);
            }
            return field == null ? null : field.Type;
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
        /// <summary>Kept spelling when 2+ synonym/fold choices
        /// collapsed to one (افغانی/AFN, کیلو/kg, كابل/کابل):
        /// that one-entry drop-down is a single currency/unit,
        /// not the dead one-option control a spec that simply
        /// lists one choice is refused for. Set only by
        /// CanonicalizeStoredValues; the exemption below holds
        /// only while the single choice is still this spelling,
        /// so mutating the list to a lone other value is refused
        /// again. Row membership stays enforced either way, so
        /// an unlisted دالر row cannot slip into an AFN total.</summary>
        public string ChoicesCollapsedTo;
        public bool ChoicesCollapsedToOne
        {
            get
            {
                return Choices != null && Choices.Count == 1 &&
                    ChoicesCollapsedTo != null &&
                    Choices[0] == ChoicesCollapsedTo;
            }
        }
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
            // Formal-register rejection (Afghan office writing):
            // منظور نگردید / تأیید نشد matched nothing and read
            // as the approval marker itself.
            "منظور نگردید", "منظور نگردیده", "منظور نشد",
            "تأیید نگردید", "تأیید نگردیده", "تأیید نشد",
            "مرجوعی", "حذف‌شده", "حذف شده", "حذف",
            // Departed staff / dead assets: منفک/تقاعدی/ترک وظیفه
            // salaries inflated مجموع معاش like لغو rows once did.
            "منفک", "تقاعدی", "ترک وظیفه", "از کار افتاده",
            // Same departed-staff family in the other common
            // spellings: استعفا/بازنشسته/برکنار/وفات salaries
            // entered مجموع معاش while منفک/تقاعدی were excluded.
            "استعفا", "بازنشسته", "برکنار", "وفات", "فوت", "فوتی",
            // Dari twins of inactive/suspended/failed/blocked:
            // غیرفعال staff, ناموفق payments, معلق/مسدود accounts
            // entered totals while inactive/suspended were excluded.
            "غیرفعال", "غیر فعال", "ناموفق", "پرداخت ناموفق",
            "معلق", "تعلیق‌شده", "تعلیق شده", "تعلیق", "مسدود",
            // Returned goods / annulled / written off: مرجوعی
            // sales and ابطال‌شده documents entered totals while
            // برگشتی/باطل were excluded. Bare سوخت is fuel, so
            // only سوخت‌شده (written off) counts.
            "مرجوعی", "مرجوع", "عودتی", "عودت", "ابطال", "ملغی",
            "غیرقابل وصول", "سوخت‌شده", "سوخت شده",
            // Dismissed / bankrupt / dissolved / deceased:
            // اخراج‌شده staff and منحل‌شده firms entered totals
            // while منفک/برکنار were excluded.
            "اخراج", "معزول", "ورشکسته", "ورشکست", "منحل", "متوفی",
            "dismissed", "bankrupt", "dissolved", "deceased",
            "expelled",
            // Resigned/scrapped/out-of-service twins: مستعفی
            // staff, اسقاطی assets, فاقد اعتبار documents entered
            // totals while استعفا/نامعتبر were excluded; the
            // concatenated برکنارشده typing matched nothing.
            "مستعفی", "اسقاطی", "از رده خارج", "فاقد اعتبار",
            "ضایع", "برکنارشده", "منفکشده", "اخراجشده",
            "scrapped", "decommissioned", "written-off",
            "written off", "uncollectible",
            // Frozen/dormant accounts, halted projects,
            // shut-down branches entered totals while مسدود/
            // معلق were excluded. Bare تعطیل is a holiday, so
            // only تعطیل‌شده counts.
            "منجمد", "راکد", "متوقف", "تعطیل‌شده", "تعطیل شده",
            "frozen", "dormant", "halted",
            // Seized/confiscated assets, expired documents,
            // spoiled goods entered totals while مسدود/ضایع/
            // expired were excluded.
            "توقیف", "ضبط", "مصادره", "منقضی", "فاسد",
            "seized", "confiscated", "impounded", "spoiled",
            // Lost/stolen/damaged/defective/abandoned assets
            // and goods entered totals while ضایع/اسقاطی/
            // scrapped were excluded. گم covers گم‌شده (folded
            // to گم شده); گمشده is the concatenated typing.
            "گمشده", "گم", "مفقود", "سرقت", "دزدیده",
            "آسیب", "خراب", "معیوب", "متروکه",
            "غیرقابل استفاده",
            "lost", "stolen", "damaged", "defective",
            "abandoned", "missing",
            // Destroyed/burnt/quarantined/recalled/condemned
            // goods entered totals while ضایع/فاسد/spoiled were
            // excluded. Bare سوخت is fuel; سوخته is burnt
            // goods, and نابود covers نابودشده via the suffix
            // rule in IsExcludedChoice.
            "نابود", "سوخته", "قرنطینه", "فراخوان", "تحریم",
            "غیرقابل فروش", "غیرقابل ترمیم",
            "destroyed", "burnt", "burned", "quarantined",
            "recalled", "condemned", "unsellable",
            // Draft/duplicate/obsolete/sealed/disposed/on-hold
            // rows entered totals while لغو/حذف were excluded;
            // Dari twins پیش‌نویس/مسوده/تکراری/منسوخ/پلمپ/امحا.
            // Bare اسقاط beside اسقاطی (اسقاط‌شده matched
            // neither). سفارش تکراری (repeat order) starts
            // with سفارش, so the prefix rule keeps it counted.
            "پیش‌نویس", "پیشنویس", "مسوده", "تکراری", "منسوخ",
            "پلمپ", "امحا", "اسقاط",
            "draft", "duplicate", "duplicated", "obsolete",
            "sealed", "disposed", "on hold", "on-hold", "held",
            "detained", "repossessed", "foreclosed",
            // English noun forms of the excluded verbs below:
            // cancellation/termination matched no verb entry.
            "cancellation", "termination", "resignation",
            "retirement", "suspension", "deletion", "rejection",
            "refund", "expiry", "failure", "withdrawal",
            "reversal", "annulment", "dissolution", "bankruptcy",
            "dismissal", "expulsion", "confiscation", "seizure",
            "quarantine", "recall", "destruction", "abandonment",
            "damage", "defect", "theft",
            // Archived/superseded/deprecated rows entered
            // totals while obsolete/duplicate were excluded;
            // Dari بایگانی/جایگزین‌شده likewise. Bare جایگزین
            // is a substitute (active), so only the شده form.
            "بایگانی", "جایگزین‌شده", "جایگزین شده",
            "archived", "trashed", "superseded", "deprecated",
            "deactivated", "discontinued",
            // Revoked/blacklisted/defaulted/charged-off rows
            // entered totals while suspended/written-off were
            // excluded; Dari محروم/ممنوع likewise.
            "محروم", "ممنوع",
            "revoked", "blacklisted", "defaulted",
            "charged-off", "charged off", "chargeback",
            "delisted",
            // Noun forms of the newer excluded verbs/Dari
            // adjectives: revocation/foreclosure/محرومیت
            // entered totals while revoked/محروم were out.
            "محرومیت", "ممنوعیت", "ورشکستگی", "انحلال",
            "بازنشستگی", "برکناری",
            "revocation", "blacklisting", "delisting",
            "foreclosure", "repossession", "detention",
            "disposal", "duplication", "obsolescence",
            "deactivation", "discontinuation", "deprecation",
            "archiving", "charge-off", "in default",
            // More noun/adjective twins: انفصال/عزل staff,
            // تعطیلی branches, رکود/انجماد accounts and
            // banned/disqualified/forfeited rows entered
            // totals while برکنار/مسدود/revoked were out.
            // Bare توقف is the halt noun (متوقف was in).
            "انفصال", "عزل", "منع", "تعطیلی", "رکود",
            "انجماد", "توقف",
            "banned", "barred", "debarred", "disqualified",
            "excluded", "evicted", "forfeited", "forfeiture",
            "insolvency", "liquidation", "sanctioned",
            "impoundment",
            // Invalid/counterfeit/broken goods, withdrawn/
            // retired/separated staff, annulled/disqualified/
            // absconded rows entered totals while نامعتبر/
            // استعفا/منفک/ملغی/disqualified were out. Bare
            // تلف is a telephone, so only تلف‌شده (perished
            // livestock); bare تعطیل/سوخت traps stay out.
            "بی‌اعتبار", "تقلبی", "جعلی", "شکسته", "پوسیده",
            "ناقص", "غیرمجاز", "قاچاق", "انصراف", "تقاعد",
            "انفکاک", "الغا", "الغاء", "ردصلاحیت",
            "سلب صلاحیت", "خلع", "فراری", "تلف‌شده",
            "تلف شده", "مرده", "ازکارافتاده", "موقوف",
            "معطل", "درگذشته", "مرحوم", "مفقودالاثر",
            "دزدی", "عیب", "نقص", "ممنوعه", "قطع‌شده",
            "قطع شده", "خارج از خدمت", "خارج از رده",
            "invalid", "ineligible", "unqualified",
            "counterfeit", "forged", "fake", "broken",
            "cracked", "rusted", "rotten", "incomplete",
            "unauthorized", "unauthorised", "contraband",
            "smuggled", "absconded", "fugitive", "ousted",
            "deposed", "lapsed", "defunct", "struck-off",
            "struck off", "deregistered", "inoperative",
            "unenforceable", "perished", "dead",
            "disconnected", "out of service",
            "out-of-service", "disqualification",
            "exclusion", "eviction", "ban", "sanction",
            "forfeit", "separation",
            // Loan/HR twins from the 2307 salvage: انسداد/
            // اعسار/قطع خدمت and write-off/default/bounced/
            // laid-off rows entered totals.
            "انسداد", "اعسار", "قطع خدمت",
            "write-off", "write off", "default", "defaulted",
            "rescinded", "rescission", "dishonoured",
            "dishonored", "bounced", "laid off", "layoff",
            "non-performing", "nonperforming", "bad debt",
            "surrendered",
            // Absent/imprisoned staff, rotten/rusted/cracked
            // goods, fraud/forgery/embezzlement and the
            // ـنامه noun forms entered totals while their
            // twins منفک/تقلبی/جعلی were out. Traps: حاضر/
            // بیمار/مرخصی staff are still paid, معوق/arrears
            // debt is still owed.
            "غایب", "غیبت", "زندانی", "محبوس", "گندیده",
            "زنگ‌زده", "زنگ زده", "ترک‌خورده", "ترک خورده",
            "شکستگی", "پوسیدگی", "تقلب", "جعل", "اختلاس",
            "فساد", "استعفانامه", "لغونامه", "فسخنامه", "فرار",
            "absent", "absence", "imprisoned", "jailed",
            "fraud", "fraudulent", "forgery", "embezzled",
            "embezzlement", "expiration", "invalidity",
            "charged back",
            // Detained/convicted/hostage/exiled staff,
            // death nouns, contaminated/poisoned/rottenness
            // goods, default noun نکول and bounced-cheque
            // rows entered totals while زندانی/متوفی/فاسد/
            // default were out. Traps stay counted: سالم/
            // تازه/دست‌دوم/کهنه/تعمیرشده goods still sell,
            // بدهکار/قرضدار still owe, حاضر/مرخصی still paid.
            "بازداشت", "محکوم", "محکومیت", "اسیر", "گروگان",
            "مرگ", "هلاکت", "شهید", "تبعید", "آلوده", "مسموم",
            "گندیدگی", "زنگ‌زدگی", "زنگ زدگی", "ترک‌خوردگی",
            "ترک خوردگی", "فرسوده", "مستهلک", "نکول",
            "چک برگشتی",
            "imprisonment", "conviction", "convicted",
            "hostage", "exile", "exiled", "contaminated",
            "poisoned", "spoilage", "corrosion", "corroded",
            "breakage", "depreciated", "mortality", "death",
            // Torn/leaking/mouldy/worn/depreciated goods,
            // fire/destruction/loss nouns, holed/melted/
            // frozen/wilted/worm-eaten/soured stock entered
            // totals while شکسته/فاسد/فرسوده were out.
            // Traps stay counted: بیمه‌شده/گارانتی‌دار/
            // تخفیف‌دار/حراجی/قسطی/کرایی/قابل تعمیر goods
            // still sell or owe.
            "پارگی", "نشتی", "کپک", "فرسودگی", "استهلاک",
            "تخریب", "آتش‌سوزی", "آتش سوزی", "گمشدگی",
            "مسدودیت", "سوراخ", "ذوب", "یخ‌زده", "یخ زده",
            "خشکیده", "پژمرده", "کرم‌خورده", "کرم خورده",
            "آفت‌زده", "آفت زده", "ترشیده",
            "moldy", "mouldy", "leakage", "torn",
            "punctured", "infested", "demolished",
            "melted", "wilted", "unsubscribed", "churned",
            // Burst/damp/musty/crushed/spilled goods and
            // منفصل (separated) staff entered totals while
            // شکسته/کپک/منفک were out. Traps stay counted:
            // معوق/overdue still owe, فرورفته/خم‌شده/چروک
            // (dented/bent/wrinkled) goods still sell.
            "منفصل", "ترکیده", "نم‌زده", "نم زده", "بوگرفته",
            "بو گرفته", "له‌شده", "له شده", "خردشده",
            "خرد شده", "ریخته‌شده", "ریخته شده",
            "burst", "crushed", "waterlogged", "musty",
            "shattered", "frayed", "burned-out",
            // Capsized/sunken/incinerated/vanished goods
            // and ناپدید staff entered totals while
            // غرق/نابود/مفقود were out. Traps stay
            // counted: تعمیرشده/repaired, لنگرانداخته/
            // anchored, حاضر/present.
            "واژگون‌شده", "واژگون شده", "غرق‌شده",
            "غرق شده", "معدوم", "ناپدید", "خاکسترشده",
            "خاکستر شده",
            "capsized", "sunken", "incinerated",
            "vanished", "ashen",
            "cancelled", "canceled", "returned", "refunded", "rejected", "void",
            "voided", "annulled", "deleted", "resigned", "terminated",
            "retired", "inactive", "suspended", "declined",
            "withdrawn", "reversed", "expired", "failed", "blocked"
        };

        private static readonly string[] FoldedExcludedValues =
            ExcludedValues.Select(v => Fold(v)).ToArray();
        private static readonly string[] CurrencyValues =
            { "افغانی", "دالر", "دلار", "کلدار", "روپیه", "یورو", "درهم", "تومان",
              "ریال", "پوند", "afn", "usd", "pkr", "eur", "aed", "gbp",
              "euro", "dirham", "یوان", "yuan", "qar", "sgd", "cny",
              "toman", "pound", "afghani", "dollar", "rupee", "؋", "$",
              // 3-decimal dinar/rial family: دینار کویت named no
              // currency, so AFN/KWD choices summed together.
              "دینار", "dinar", "omr", "kwd", "bhd", "jod",
              "iqd", "tnd", "lyd",
              // Regional trade currencies named none either
              // (افغانی/فرانک summed together). Bare سوم/درام are
              // NOT here: سومین/درآمد contain them as substrings.
              "فرانک", "لیره", "روبل", "تنگه", "سومونی", "منات",
              "وون", "سوم ازبکستان", "سوم قرقیزستان",
              "chf", "try", "rub", "kzt", "tjs", "jpy", "krw",
              "azn", "tmt", "uzs", "kgs", "yer", "lbp", "syp",
              "twd", "jmd", "lkr", "npr", "dzd",
              // CFA francs collapsed under CHF, Armenian dram
              // (qualifier-only: bare درام hides in درآمد) and
              // the krone family named no currency at all.
              "فرانک آفریقای مرکزی", "فرانک آفریقای غربی",
              "درام ارمنستان", "درام ارمنی", "کرون",
              "xaf", "xof", "amd", "dram",
              "sek", "nok", "dkk", "czk", "isk",
              // Other qualified francs collapsed under CHF and
              // the peso family named no currency at all.
              "فرانک کنگو", "فرانک جیبوتی", "فرانک کومور",
              "فرانک بوروندی", "فرانک رواندا", "فرانک گینه",
              "فرانک اقیانوسیه", "پزو", "peso",
              "cdf", "djf", "kmf", "bif", "rwf", "gnf", "xpf",
              "mxn", "php", "clp", "cop", "ars",
              // Shilling (KES/UGX/TZS/SOS) and leu (RON/MDL)
              // families named no currency at all. لیو is the
              // folded spelling of لئو (ئ folds to ی).
              "شیلینگ", "shilling", "لیو", "leu",
              "kes", "ugx", "tzs", "sos", "ron", "mdl",
              // ZAR/THB/VND/MYR/IDR/UAH/HUF/PLN/BGN named no
              // currency (IDR collapsed into PKR). Bare رند/
              // بات/لف hide inside برند/ارتباط/تلفن, so only
              // qualified Dari forms here, like درام. افریقای
              // is the folded spelling of آفریقای.
              "رند افریقای جنوبی", "بات تایلند", "دونگ",
              "رینگیت", "روپیه اندونزیا", "گریونا", "فورینت",
              "زلوتی", "لف بلغاریا",
              "rand", "baht", "dong", "ringgit", "rupiah",
              "hryvnia", "forint", "zloty", "lev",
              "zar", "thb", "vnd", "myr", "idr",
              "uah", "huf", "pln", "bgn",
              "฿", "₫", "₴", "zł",
              // GEL/ALL named no currency (MKD/RSD collapsed
              // into DINAR, BYN into RUB). Bare لاری is a truck
              // and bare لک a spot/lakh, so only qualified Dari
              // forms here, like درام; البانی is the folded
              // spelling of آلبانی. The code ALL is the English
              // word "all", so it is NOT here — IsCurrencyChoice
              // accepts only the uppercase token.
              "لاری گرجستان", "لک البانی", "دینار مقدونیه",
              "دینار صربستان", "روبل بلاروس",
              "lari", "lek", "denar",
              "gel", "mkd", "rsd", "byn",
              "₾",
              // BAM/MGA/MRU/STN/AOA/MZN/ZMW named no currency.
              // Bare مارک is a brand and bare "mark" a generic
              // word, so only qualified forms here, like درام;
              // اریاری is the folded spelling of آریاری. Bare
              // کواچا/kwacha is Zambia and Malawi both.
              "مارک بوسنیا", "اریاری", "اوگویا", "دوبرا",
              "کوانزا", "متیکال", "کواچا",
              "convertible mark", "ariary", "ouguiya",
              "dobra", "kwanza", "metical", "kwacha",
              "bam", "mga", "mru", "stn", "aoa", "mzn", "zmw",
              // MWK/GHS/NGN/ETB/GMD/BWP named no currency.
              // Bare سدی hides in اسدی, bare بیر in بیرون,
              // bare پولا in پولاد, so only qualified Dari
              // forms here, like درام; نایرا/دالاسی and the
              // English names are unambiguous. کواچا above
              // already covers کواچا مالاوی as a choice.
              "سدی غنا", "نایرا", "بیر اتیوپیا", "دالاسی",
              "پولا بوتسوانا",
              "cedi", "naira", "birr", "dalasi", "pula",
              "mwk", "ghs", "ngn", "etb", "gmd", "bwp",
              // SDG/SSP/LSL/SZL/ERN/CVE/BRL + dollar
              // qualifiers named none / collapsed into
              // GBP/USD/IRR. Folded spellings: رئال is ریال,
              // برونئی is برونیی. Bare لوتی needs لسوتو;
              // English bare "real" is the adjective.
              "لوتی لسوتو", "لیلانگنی", "ناکفا", "اسکودو",
              "ریال برزیل",
              "loti", "maloti", "lilangeni", "emalangeni",
              "nakfa", "escudo", "brazilian real",
              "sdg", "ssp", "lsl", "szl", "ern", "cve", "brl",
              "xcd", "fjd", "ttd", "bbd", "bsd", "bzd",
              "bnd", "kyd",
              // GYD/LRD/NAD/SBD/SRD dollars collapsed into
              // USD, FKP/GIP/SHP pounds into GBP, MUR/SCR
              // rupees into PKR; ZWG named none. Bare طلا
              // is gold metal, so only qualified ZWG forms.
              "دالر گویانا", "دالر لیبریا", "دالر نامیبیا",
              "دالر جزایر سلیمان", "دالر سورینام",
              "زیگ زیمبابوی", "دالر زیمبابوی",
              "پوند فالکلند", "پوند جبل الطارق",
              "پوند سنت هلنا",
              "روپیه موریس", "روپیه سیشل",
              "guyanese dollar", "liberian dollar",
              "namibian dollar", "solomon islands dollar",
              "surinamese dollar", "zimbabwe gold",
              "falkland pound", "gibraltar pound",
              "saint helena pound",
              "mauritian rupee", "seychellois rupee",
              "gyd", "lrd", "nad", "sbd", "srd", "zwg",
              "fkp", "gip", "shp", "mur", "scr",
              // Latin-American qualifiers collapsed into
              // generic PESO or named none. Bare سول/کولون/
              // فلورین/کوردوبا are traps, qualified only.
              "پزو کوبا", "پزو دومینیکن", "پزو اروگویه",
              "کتزال", "سول پرو", "بولیویانو",
              "گوارانی پاراگویه", "کولون کاستاریکا",
              "بالبوا پاناما", "لمپیرا",
              "کوردوبا نیکاراگویه", "گورد هاییتی",
              "فلورین اروبا",
              "cuban peso", "dominican peso",
              "uruguayan peso", "quetzal", "peruvian sol",
              "boliviano", "guarani", "costa rican colon",
              "panamanian balboa", "honduran lempira",
              "nicaraguan cordoba", "haitian gourde",
              "aruban florin",
              "cup", "dop", "uyu", "gtq", "pen", "bob",
              "pyg", "crc", "pab", "hnl", "nio", "htg",
              "awg",
              // VES + Asian unique names and the ISO
              // remainder named none. Bare ریل (rail)/کیپ
              // (cap)/گیلدر (historical Dutch) are traps,
              // qualified Dari only, like درام.
              "بولیوار", "ریل کامبوج", "کیپ لایوس", "کیات",
              "توگریک", "نگولتروم", "روفیه", "تاکا",
              "پاتاکا", "پانگا", "واتو وانواتو", "تالا",
              "گیلدر انتیل",
              "bolivar", "cambodian riel", "lao kip",
              "kyat", "tugrik", "ngultrum", "rufiyaa",
              "taka", "pataca", "paanga", "vatu", "tala",
              "netherlands antillean guilder",
              "ves", "khr", "lak", "mmk", "mnt", "btn",
              "mvr", "bdt", "mop", "top", "vuv", "wst",
              "ang",
              // Circulating ISO remainder: BMD collapsed
              // into USD, XCG/SVC/ILS/KPW/PGK/SLE named
              // none. Folded: کارائیب is کاراییب, لئون is
              // لیون. Bare English franc/krone/lira/ruble/
              // manat/yen/won/tenge/somoni/riyal choices
              // named no currency either.
              "دالر برمودا", "گیلدر کاراییب",
              "کولون السالوادور", "شیکل", "وون کره شمالی",
              "کینا", "لیون", "لیون قدیم",
              "bermudian dollar", "caribbean guilder",
              "salvadoran colon", "shekel",
              "north korean won", "kina", "leone",
              "old leone", "franc", "krone", "krona",
              "koruna", "lira", "ruble", "rouble",
              "manat", "yen", "won", "tenge", "somoni",
              "riyal",
              "bmd", "xcg", "svc", "ils", "kpw", "pgk",
              "sle", "sll", "₪",
              "cad", "aud", "nzd", "hkd", "sgd",
              "egp", "sar", "qar", "mad", "inr",
              // Metal/historical codes: انس طلا/نقره named
              // no currency, لیره قدیم/سدی قدیم collapsed
              // into TRY/GHS. Bare طلا/نقره/gold/silver are
              // the metal, never here. سوم ازبکی/قرقیزی
              // adjective forms likewise named none.
              "انس طلا", "انس نقره", "لیره قدیم",
              "سدی قدیم", "سوم ازبکی", "سوم قرقیزی",
              "gold ounce", "silver ounce",
              "old turkish lira", "old ghana cedi",
              "xau", "xag", "trl", "ghc",
              // Historical DEM/FRF/ITL/VEB/ZWL + metals
              // XPT/XPD named none / collapsed into CHF/
              // TRY/VES/ZWG. Bare مارک/پلاتین/پالادیوم are
              // brand/metal, never here. المان is folded
              // آلمان.
              "مارک المان", "مارک المانی", "فرانک فرانسه",
              "فرانک فرانسوی", "لیره ایتالیا",
              "لیره ایتالیایی", "بولیوار قدیم",
              "دالر قدیم زیمبابوی", "انس پلاتین",
              "انس پالادیوم",
              "german mark", "deutsche mark",
              "french franc", "italian lira",
              "old bolivar", "old zimbabwe dollar",
              "platinum ounce", "palladium ounce",
              "dem", "frf", "itl", "veb", "zwl",
              "xpt", "xpd",
              // Pre-euro ESP/NLG/BEF/ATS/PTE/GRD + HRK/XDR
              // named none or collapsed into CHF/SHILLING/
              // CVE. Bare گیلدر/ویژه are traps, never here;
              // پزتا/دراخما/کونا are unique names.
              "پزتا", "گیلدر هالند", "گیلدر هالندی",
              "فلورین هالند", "فرانک بلژیک", "فرانک بلژیکی",
              "شیلینگ اتریش", "شیلینگ اتریشی",
              "اسکودو پرتغال", "اسکودوی پرتغالی",
              "دراخما", "کونا", "حق برداشت ویژه",
              "peseta", "spanish peseta", "dutch guilder",
              "netherlands guilder", "dutch florin",
              "belgian franc", "austrian schilling",
              "portuguese escudo", "drachma",
              "greek drachma", "kuna", "croatian kuna",
              "special drawing right",
              "special drawing rights",
              "esp", "nlg", "bef", "ats", "pte", "grd",
              "hrk", "xdr", "sdr",
              // Legacy FIM/IEP/LUF/MTL/CYP/SIT/SKK/EEK/
              // LVL/LTL/SUR/CSK/ROL/BGL named none or
              // collapsed into GBP/CHF/TRY/CZK/RUB/RON/
              // BGN. Bare مارکا/پونت/punt are traps, never
              // here; تولار/لاتس/لیتاس are unique names.
              // Folded لئو قدیم is لیو قدیم.
              "مارکا فنلند", "مارکای فنلندی", "پوند ایرلند",
              "پوند ایرلندی", "پونت ایرلند",
              "فرانک لوکزامبورگ", "فرانک لوکزامبورگی",
              "لیره مالت", "لیره مالتی", "پوند قبرس",
              "پوند قبرسی", "تولار", "کرون اسلواکی",
              "کرون استونی", "کرون استونیایی", "لاتس",
              "لیتاس", "روبل شوروی", "کرون چکسلواکی",
              "لیو قدیم", "لف قدیم",
              "finnish markka", "markka", "irish pound",
              "irish punt", "luxembourg franc",
              "maltese lira", "cyprus pound",
              "cypriot pound", "tolar", "slovenian tolar",
              "slovak koruna", "estonian kroon", "kroon",
              "latvian lats", "lats", "lithuanian litas",
              "litas", "soviet ruble", "soviet rouble",
              "czechoslovak koruna", "old romanian leu",
              "old leu", "old bulgarian lev", "old lev",
              "fim", "iep", "luf", "mtl", "cyp", "sit",
              "skk", "eek", "lvl", "ltl", "sur", "csk",
              "rol", "bgl",
              // Legacy ADF/ADP/YUM/YUD/RUR/BYB/BYR/TMM/
              // MZM/AON/AOR/SDD/SRG/MGF named none or
              // collapsed into CHF/ESP/DINAR/RUB/BYN/
              // TMT/MZN/AOA. Folded: آندورا is اندورا,
              // آنگولا is انگولا, ZWNJ is a space.
              "فرانک اندورا", "فرانک اندورایی",
              "پزتا اندورا", "پزتای اندورایی",
              "دینار یوگسلاوی", "دینار قدیم یوگسلاوی",
              "روبل قدیم", "روبل قدیم بلاروس",
              "روبل بلاروس ۱۹۹۴", "منات قدیم ترکمنستان",
              "متیکال قدیم", "کوانزا جدید",
              "کوانزای جدید انگولا", "کوانزا تعدیل شده",
              "کوانزای تعدیل شده انگولا", "دینار سودان",
              "گیلدر سورینام", "فرانک ماداگاسکار",
              "andorran franc", "andorran peseta",
              "yugoslav dinar", "old yugoslav dinar",
              "old ruble", "old russian ruble",
              "old belarusian ruble",
              "belarusian ruble 1994",
              "old turkmen manat", "old metical",
              "old mozambican metical", "new kwanza",
              "novo kwanza", "kwanza reajustado",
              "readjusted kwanza", "sudanese dinar",
              "surinamese guilder", "malagasy franc",
              "adf", "adp", "yum", "yud", "rur", "byb",
              "byr", "tmm", "mzm", "aon", "aor", "sdd",
              "srg", "mgf",
              // Legacy AFA/ALK/AOK/YUN/YUR/VEF (all real
              // ISO 4217 historic codes) collapsed into
              // AFN/ALL/AOA/YUM/VES. Bare لک stays a trap;
              // اصلاح‌شده folds to اصلاح شده.
              "افغانی قدیم", "لک قدیم", "کوانزا قدیم",
              "کوانزای قدیم", "دینار جدید یوگسلاوی",
              "دینار اصلاح شده یوگسلاوی", "بولیوار قوی",
              "old afghani", "old lek", "old albanian lek",
              "old kwanza", "old angolan kwanza",
              "yugoslav new dinar", "new yugoslav dinar",
              "yugoslav reformed dinar",
              "reformed yugoslav dinar", "bolivar fuerte",
              "bolívar fuerte",
              "afa", "alk", "aok", "yun", "yur", "vef",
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

        /// <summary>Arabic-keyboard spellings are the same Dari words:
        /// ي/ك/ة/ى fold to ی/ک/ه/ی (برگشتي entered every total because
        /// exclusion matched only برگشتی), and NBSP/ZWSP are word
        /// boundaries like space (لغو شده typed with NBSP).</summary>
        internal static string FoldFa(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var chars = text.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                switch (chars[i])
                {
                    case 'ي': case 'ى': case 'ئ': chars[i] = 'ی'; break;
                    // Hamza/madda spellings are the same Dari words:
                    // تایید نشده (hamza-less, the common typing) matched
                    // no excluded entry, so rejected+pending rows
                    // entered every money total.
                    case 'أ': case 'إ': case 'آ': case 'ٱ':
                        chars[i] = 'ا'; break;
                    case 'ؤ': chars[i] = 'و'; break;
                    case 'ك': chars[i] = 'ک'; break;
                    case 'ة': chars[i] = 'ه'; break;
                    case '\u00A0': case '\u200B': case '\u200C': case '\u200D':
                    case '\t': chars[i] = ' '; break;
                }
            }
            return new string(chars);
        }

        /// <summary>One status choice is cancelled-like: folded
        /// exact, or the cancelled word followed by a qualifier
        /// (لغو‌شده توسط مشتری, Cancelled by user). Word-boundary
        /// prefix only, so ردیف/مردود never match رد.</summary>
        // Choice vocabulary recurs across compiles; the
        // fold+scan per choice was a fifth of a catalogue
        // compile. Bounded cache, exact result.
        private static readonly System.Collections.Generic
            .Dictionary<string, bool> ExcludedChoiceCache =
            new System.Collections.Generic
                .Dictionary<string, bool>();

        private static bool IsExcludedChoice(string choice)
        {
            string key = choice ?? "";
            bool cached;
            lock (ExcludedChoiceCache)
                if (ExcludedChoiceCache.TryGetValue(key,
                        out cached)) return cached;
            bool result = IsExcludedChoiceCore(choice);
            lock (ExcludedChoiceCache)
                if (ExcludedChoiceCache.Count < 8192)
                    ExcludedChoiceCache[key] = result;
            return result;
        }

        private static bool IsExcludedChoiceCore(string choice)
        {
            string f = Fold((choice ?? "").Trim());
            string c = f;
            if (f.Length == 0) return false;
            foreach (string v in FoldedExcludedValues)
            {
                string fv = v;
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
                // Concatenated ـشده and adjective ـی/ـای/ـیی
                // typings of the same stems (مسدودشده، توقیفی،
                // استعفایی): the suffix must end the word or
                // meet a boundary, so ردیف never matches رد.
                if (c.Length > v.Length &&
                    c.StartsWith(v, StringComparison.OrdinalIgnoreCase))
                {
                    string rest = c.Substring(v.Length);
                    // ـگردیده/ـگردید concatenated typings too
                    // (لغوگردیده); نشده is negation (لغونشده =
                    // NOT cancelled) and must never join here.
                    foreach (string suffix in
                        new[] { "شده", "گردیده", "گردید",
                                "یی", "ای", "ی" })
                    {
                        if (!rest.StartsWith(suffix,
                                StringComparison.Ordinal))
                            continue;
                        int end = suffix.Length;
                        if (end >= rest.Length ||
                            rest[end] == ' ' || rest[end] == '-' ||
                            rest[end] == '(' || rest[end] == '،' ||
                            rest[end] == ',' || rest[end] == ':' ||
                            rest[end] == ';' || rest[end] == '/')
                            return true;
                    }
                }
            }
            return false;
        }

        /// <summary>One choice names a currency: exact, or containing
        /// the currency word (دالر آمریکا, USD ($)) — weak models write
        /// those, and exact-only matching summed افغانی+دالر together.</summary>
        public static bool IsCurrencyChoice(string choice)
        {
            string c = FoldFa(choice).Trim();
            if (c.Length == 0) return false;
            // ALL is the Albanian lek code AND the English word
            // "all": only the uppercase token names the currency.
            if (Regex.IsMatch(choice ?? "",
                    @"(?<![A-Za-z])ALL(?![A-Za-z])"))
                return true;
            // Latin codes need word boundaries (try inside entry,
            // eur inside European are not currencies); Persian
            // words keep substring matching (دالر آمریکا).
            return CurrencyValues.Any(v => v.All(ch => ch < 128)
                ? ContainsCurrencyWord(c, v)
                : c.IndexOf(v, StringComparison.OrdinalIgnoreCase) >= 0);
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
            bool marker = field.Choices.Any(c =>
                {
                    string t = FoldFa(c).Trim();
                    return !t.Contains("نشده") &&
                        !t.Contains("نشد") &&
                        !t.Contains("نگردید") &&
                        (t.Contains("تایید") || t.Contains("منظور") ||
                         t.IndexOf("approved",
                             StringComparison.OrdinalIgnoreCase) >= 0);
                });
            // منتظر تأیید / awaiting approval names the approval
            // workflow itself, even with no رد choice beside it.
            bool approval = marker &&
                (field.Choices.Any(IsExcludedChoice) ||
                 field.Choices.Any(c => IsPendingChoice(c) &&
                     (FoldFa(c).Contains("تایید") ||
                      FoldFa(c).Contains("منظور") ||
                      (c ?? "").IndexOf("approval",
                          StringComparison.OrdinalIgnoreCase) >= 0)));
            if (approval)
                foreach (string c in field.Choices)
                    if (IsPendingChoice(c) && !found.Contains(c))
                        found.Add(c);
            return found.ToArray();
        }

        /// <summary>ISO minor unit is 3 (fils/baisa): stored
        /// rounding and display must keep the third decimal.</summary>
        public static bool IsThreeDecimalCurrency(string code)
        {
            // DINAR = bare دینار, country unknown: most dinars
            // are 3-decimal, and rounding to 3 never loses a
            // 2-decimal dinar, so keep fils rather than guess.
            return code == "OMR" || code == "KWD" || code == "BHD" ||
                   code == "JOD" || code == "IQD" || code == "TND" ||
                   code == "LYD" || code == "DINAR";
        }

        /// <summary>ISO minor unit is 0: display must not show
        /// .00 fractions stored rounding can never hold.</summary>
        public static bool IsWholeUnitCurrency(string code)
        {
            return code == "JPY" || code == "KRW" ||
                   code == "XAF" || code == "XOF" ||
                   code == "ISK" || code == "DJF" ||
                   code == "KMF" || code == "BIF" ||
                   code == "RWF" || code == "GNF" ||
                   code == "XPF" || code == "CLP" ||
                   code == "UGX" || code == "VND" ||
                   code == "PYG" || code == "VUV" ||
                   // Pre-euro whole-unit exponents.
                   code == "ESP" || code == "BEF" ||
                   code == "PTE" || code == "GRD" ||
                   // Legacy whole-unit exponents.
                   code == "LUF" || code == "ROL" ||
                   code == "BGL" ||
                   // Legacy whole-unit exponents.
                   code == "ADP" || code == "BYR" ||
                   code == "AON" || code == "AOR" ||
                   code == "MGF";
        }

        /// <summary>Pending forms in either language: در انتظار /
        /// منتظر / در حال بررسی / تحت بررسی, pending / awaiting /
        /// under review. Only excluded inside an approval flow
        /// (see ExcludedValuesFor); a plain order's در حال بررسی
        /// keeps counting.</summary>
        private static bool IsPendingChoice(string choice)
        {
            string t = FoldFa(choice).Trim();
            if (t.StartsWith("در انتظار", StringComparison.Ordinal) ||
                t.StartsWith("منتظر", StringComparison.Ordinal) ||
                t.StartsWith("در حال بررسی", StringComparison.Ordinal) ||
                t.StartsWith("تحت بررسی", StringComparison.Ordinal))
                return true;
            string raw = (choice ?? "").Trim();
            return raw.StartsWith("pending",
                       StringComparison.OrdinalIgnoreCase) ||
                   raw.StartsWith("awaiting",
                       StringComparison.OrdinalIgnoreCase) ||
                   raw.StartsWith("under review",
                       StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Known excluded/pending vocabulary in either
        /// language (exact list entry or pending form).</summary>
        public static bool IsKnownExcludedValue(string value)
        {
            string v = FoldFa(value).Trim();
            if (v.Length == 0) return false;
            if (ExcludedValues.Any(e => string.Equals(FoldFa(e), v,
                    StringComparison.OrdinalIgnoreCase))) return true;
            return IsPendingChoice(value);
        }

        private static bool IsStatusLike(DbField field)
        {
            if (field == null) return false;
            string key = field.Key ?? "";
            string label = Fold(field.Label ?? "");
            return key == "status" || key == "state" ||
                key == "approved" ||
                key.EndsWith("_status", StringComparison.Ordinal) ||
                key.EndsWith("_state", StringComparison.Ordinal) ||
                label.Contains("حالت") || label.Contains("وضعیت") ||
                label.Contains("اجراات") || label.Contains("status") ||
                label.Contains("state");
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
                // Raw compare: the exclusion criteria "<>لغو"
                // is space-significant in Excel, so a padded
                // status cell is NOT excluded there; trimming
                // here excluded it in every mirror (db0137d27).
                if (token != null && pair.Value.Any(v =>
                        token.ToString() == token.ToString().Trim() &&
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
                if (field == null || field.Type != "choice" ||
                    field.Choices == null) continue;
                bool currencyLike = field.Key == "currency" ||
                    (field.Key ?? "").StartsWith("currency",
                        StringComparison.Ordinal) ||
                    field.Key == "money_type" || field.Key == "arz" ||
                    (field.Key ?? "").StartsWith("arz_",
                        StringComparison.Ordinal) ||
                    (field.Key ?? "").StartsWith("curr",
                        StringComparison.Ordinal) ||
                    (field.Label ?? "").Contains("اسعار") ||
                    (field.Label ?? "").Contains("پول") ||
                    (field.Label ?? "").Contains("واحد پول") ||
                    (field.Label ?? "").Contains("نوع پول") ||
                    (field.Label ?? "").Trim() == "ارز" ||
                    (field.Label ?? "").Contains("نوع ارز") ||
                    (field.Label ?? "").ToLowerInvariant().Contains("currency");
                // Two unambiguous known currencies in the choices
                // are a dimension whatever the key/label wording
                // (pay_currency labelled نوع پرداخت added افغانی
                // and دالر in one SUM). نقد/قرضی names no known
                // currency and stays a payment kind.
                var choiceCodes = field.Choices
                    .SelectMany(c => CurrenciesNamedInLabel(c))
                    .Distinct(StringComparer.Ordinal).Count();
                if (choiceCodes >= 2) return field;
                if (!currencyLike) continue;
                // Synonym choices for ONE currency (افغانی/AFN,
                // دالر/USD) are not a dimension: splitting totals
                // per spelling showed each row only part of the
                // same money. Every choice must name exactly the
                // same single currency to collapse; an unlisted
                // second currency (افغانی/وان) still splits.
                var distinctChoices = field.Choices
                    .Select(c => (c ?? "").Trim())
                    .Where(c => c.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (distinctChoices.Count >= 2 &&
                    distinctChoices.All(c =>
                        CurrenciesNamedInLabel(c).Length == 1) &&
                    distinctChoices
                        .SelectMany(c => CurrenciesNamedInLabel(c))
                        .Distinct(StringComparer.Ordinal).Count() == 1)
                    continue;
                int known = field.Choices.Count(IsCurrencyChoice);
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
            "کیلو", "کیلوگرام", "سیر", "چارک", "پاو", "کارتن", "دانه", "عدد", "لیتر", "بسته",
            "بوجی", "پته", "بوتل", "متر", "گرام", "گرم", "تن", "گالن", "جوره", "جفت",
            "خروار", "جریب", "قیراط", "بسوه",
            "kg", "litre", "liter", "piece", "pieces", "carton", "sack", "seer",
            "charak", "metre", "meter", "gram", "grams", "tonne", "gallon", "pack",
            "bottle", "pair", "box", "bag"
        };

        // fa/en spellings of the same measurement unit.
        private static string CanonicalUnit(string choice)
        {
            string c = FoldFa(choice).Trim().ToLowerInvariant();
            switch (c)
            {
                case "کیلو": case "کیلوگرام": case "kg": return "kg";
                case "سیر": case "seer": return "seer";
                case "چارک": case "charak": return "charak";
                case "کارتن": case "carton": return "carton";
                case "دانه": case "عدد": case "piece": case "pieces": return "piece";
                case "لیتر": case "litre": case "liter": return "litre";
                case "بسته": case "pack": return "pack";
                case "بوجی": case "sack": return "sack";
                case "بوتل": case "bottle": return "bottle";
                case "متر": case "metre": case "meter": return "metre";
                case "گرام": case "گرم": case "gram": case "grams": return "gram";
                case "تن": case "tonne": return "tonne";
                case "گالن": case "gallon": return "gallon";
                case "جوره": case "جفت": case "pair": return "pair";
                default: return null;
            }
        }

        /// <summary>Canonical key when a choice is EXACTLY one
        /// currency/unit synonym spelling (افغانی/AFN, کیلو/kg), else
        /// null. Beside another dimension value (افغانی/AFN/دالر) the
        /// per-choice totals split per spelling and the افغانی total
        /// silently missed AFN rows; Normalize collapses synonyms to
        /// the first spelling. Qualified choices (نقد افغانی) are not
        /// pure synonyms and stay distinct.</summary>
        public static string CanonicalDimensionChoice(string choice)
        {
            // ALL (lek) vs all (the English word): case decides,
            // before the lowercasing below erases it. Bare لاری
            // (truck) / لک (spot) are likewise never canonical.
            if ((choice ?? "").Trim() == "ALL") return "cur:ALL";
            string c = FoldFa(choice).Trim().ToLowerInvariant();
            switch (c)
            {
                case "افغانی": case "afn": case "afghani": case "؋":
                    return "cur:AFN";
                case "دالر": case "دلار": case "usd": case "dollar":
                case "$": return "cur:USD";
                case "کلدار": case "روپیه": case "pkr": case "rupee":
                    return "cur:PKR";
                case "یورو": case "eur": case "euro": case "€":
                    return "cur:EUR";
                case "درهم": case "aed": case "dirham":
                    return "cur:AED";
                case "پوند": case "gbp": case "pound": case "£":
                    return "cur:GBP";
                case "تومان": case "toman": return "cur:IRT";
                case "ریال": case "rial": return "cur:IRR";
                case "ریال عمان": case "omr": return "cur:OMR";
                case "دینار کویت": case "kwd": return "cur:KWD";
                case "دینار بحرین": case "bhd": return "cur:BHD";
                case "دینار اردن": case "jod": return "cur:JOD";
                case "دینار عراق": case "iqd": return "cur:IQD";
                case "دینار تونس": case "tnd": return "cur:TND";
                case "دینار لیبیا": case "lyd": return "cur:LYD";
                // Bare ambiguous names are their own currency,
                // never a guessed country (دینار != دینار کویت).
                case "دینار": case "dinar": return "cur:DINAR";
                case "دینار الجزایر": case "dzd": return "cur:DZD";
                case "ریال یمن": case "yer": return "cur:YER";
                case "پوند لبنان": case "لیره لبنان": case "lbp":
                    return "cur:LBP";
                case "پوند سوریه": case "لیره سوریه": case "syp":
                    return "cur:SYP";
                case "دالر تایوان": case "twd": return "cur:TWD";
                case "دالر جامائیکا": case "jmd": return "cur:JMD";
                case "روپیه سریلانکا": case "lkr": return "cur:LKR";
                case "روپیه نپال": case "npr": return "cur:NPR";
                case "فرانک": case "chf": return "cur:CHF";
                case "لیره": case "لیره ترکیه": case "try":
                    return "cur:TRY";
                case "روبل": case "rub": return "cur:RUB";
                case "تنگه": case "kzt": return "cur:KZT";
                case "سومونی": case "tjs": return "cur:TJS";
                case "ین": case "ین ژاپن": case "jpy":
                    return "cur:JPY";
                case "وون": case "وون کره": case "krw":
                    return "cur:KRW";
                case "منات": return "cur:MANAT";
                case "منات اذربایجان": case "azn": return "cur:AZN";
                case "منات ترکمنستان": case "tmt": return "cur:TMT";
                case "سوم ازبکستان": case "uzs": return "cur:UZS";
                case "سوم قرقیزستان": case "kgs": return "cur:KGS";
                case "فرانک افریقای مرکزی": case "xaf":
                    return "cur:XAF";
                case "فرانک افریقای غربی": case "xof":
                    return "cur:XOF";
                case "درام ارمنستان": case "درام ارمنی":
                case "amd": case "dram": return "cur:AMD";
                case "کرون": return "cur:KRONE";
                case "کرون سوید": case "sek": return "cur:SEK";
                case "کرون نروژ": case "nok": return "cur:NOK";
                case "کرون دانمارک": case "dkk": return "cur:DKK";
                case "کرون چک": case "czk": return "cur:CZK";
                case "کرون ایسلند": case "isk": return "cur:ISK";
                case "فرانک کنگو": case "cdf": return "cur:CDF";
                case "فرانک جیبوتی": case "djf": return "cur:DJF";
                case "فرانک کومور": case "فرانک جزایر قمر":
                case "kmf": return "cur:KMF";
                case "فرانک بوروندی": case "bif": return "cur:BIF";
                case "فرانک رواندا": case "rwf": return "cur:RWF";
                case "فرانک گینه": case "gnf": return "cur:GNF";
                case "فرانک اقیانوسیه": case "xpf":
                    return "cur:XPF";
                case "پزو": case "peso": return "cur:PESO";
                case "پزو مکزیک": case "mxn": return "cur:MXN";
                case "پزو فیلیپین": case "php": return "cur:PHP";
                case "پزو شیلی": case "clp": return "cur:CLP";
                case "پزو کلمبیا": case "cop": return "cur:COP";
                case "پزو ارژانتین": case "ars": return "cur:ARS";
                case "شیلینگ": case "shilling":
                    return "cur:SHILLING";
                case "شیلینگ کنیا": case "kes": return "cur:KES";
                case "شیلینگ اوگاندا": case "ugx":
                    return "cur:UGX";
                case "شیلینگ تانزانیا": case "tzs":
                    return "cur:TZS";
                case "شیلینگ سومالیا": case "شیلینگ سومالی":
                case "sos": return "cur:SOS";
                // Folded لئو is لیو.
                case "لیو": case "leu": return "cur:LEU";
                case "لیو رومانیا": case "لیو رومانی":
                case "ron": return "cur:RON";
                case "لیو مولداوی": case "لیو مولداویا":
                case "mdl": return "cur:MDL";
                case "رند": case "رند افریقای جنوبی":
                case "rand": case "zar": return "cur:ZAR";
                case "بات": case "بات تایلند":
                case "baht": case "thb": case "฿":
                    return "cur:THB";
                case "دونگ": case "دونگ ویتنام":
                case "dong": case "vnd": case "₫":
                    return "cur:VND";
                case "رینگیت": case "رینگیت مالیزیا":
                case "ringgit": case "myr": return "cur:MYR";
                case "روپیه اندونزیا": case "روپیه اندونزی":
                case "rupiah": case "idr": return "cur:IDR";
                case "گریونا": case "گریونا اوکراین":
                case "hryvnia": case "uah": case "₴":
                    return "cur:UAH";
                case "فورینت": case "فورینت مجارستان":
                case "forint": case "huf": return "cur:HUF";
                case "زلوتی": case "زلوتی پولند":
                case "zloty": case "pln": case "zł":
                    return "cur:PLN";
                case "لف": case "لف بلغاریا":
                case "lev": case "bgn": return "cur:BGN";
                case "لاری گرجستان": case "لاری گرجی":
                case "lari": case "gel": case "₾":
                    return "cur:GEL";
                // Folded آلبانی is البانی.
                case "لک البانی": case "lek":
                    return "cur:ALL";
                case "دینار مقدونیه":
                case "دینار مقدونیه شمالی":
                case "denar": case "mkd": return "cur:MKD";
                case "دینار صربستان": case "rsd":
                    return "cur:RSD";
                case "روبل بلاروس": case "byn":
                    return "cur:BYN";
                // Bare مارک (brand) / "mark" are never canonical.
                case "مارک بوسنیا": case "convertible mark":
                case "bam": return "cur:BAM";
                // Folded آریاری is اریاری, آنگولا is انگولا,
                // سائوتومه is سایوتومه.
                case "اریاری": case "اریاری ماداگاسکار":
                case "ariary": case "mga": return "cur:MGA";
                case "اوگویا": case "اوگویا موریتانی":
                case "ouguiya": case "mru": return "cur:MRU";
                case "دوبرا": case "دوبرا سایوتومه":
                case "dobra": case "stn": return "cur:STN";
                case "کوانزا": case "کوانزا انگولا":
                case "kwanza": case "aoa": return "cur:AOA";
                case "متیکال": case "متیکال موزامبیک":
                case "metical": case "mzn": return "cur:MZN";
                case "کواچا زامبیا": case "zmw":
                    return "cur:ZMW";
                case "کواچا مالاوی": case "mwk":
                    return "cur:MWK";
                case "کواچا": case "kwacha":
                    return "cur:KWACHA";
                // Bare سدی/بیر/پولا are never canonical
                // (اسدی/بیرون/پولاد traps); qualified Dari,
                // English name and code are.
                case "سدی غنا": case "cedi": case "ghs":
                    return "cur:GHS";
                case "نایرا": case "نایرا نایجریا":
                case "naira": case "ngn": return "cur:NGN";
                case "بیر اتیوپیا": case "birr": case "etb":
                    return "cur:ETB";
                case "دالاسی": case "دالاسی گامبیا":
                case "dalasi": case "gmd": return "cur:GMD";
                case "پولا بوتسوانا": case "pula": case "bwp":
                    return "cur:BWP";
                // Qualified variants CurrenciesNamedInLabel
                // knew but canonical did not: دالر کانادا vs
                // CAD split one currency per spelling.
                // Folded: هنگ‌کنگ is هنگ کنگ, رئال is ریال,
                // برونئی is برونیی.
                case "دالر کانادا": case "دالر کانادایی":
                case "cad": return "cur:CAD";
                case "دالر استرالیا": case "دالر استرالیایی":
                case "aud": return "cur:AUD";
                case "دالر نیوزیلند": case "nzd":
                    return "cur:NZD";
                case "دالر هنگ کنگ": case "hkd":
                    return "cur:HKD";
                case "دالر سنگاپور": case "sgd":
                    return "cur:SGD";
                case "پوند مصر": case "پوند مصری":
                case "egp": return "cur:EGP";
                case "ریال سعودی": case "sar":
                    return "cur:SAR";
                case "ریال قطر": case "ریال قطری":
                case "qar": return "cur:QAR";
                case "درهم مراکش": case "mad":
                    return "cur:MAD";
                case "روپیه هند": case "روپیه هندی":
                case "inr": return "cur:INR";
                case "پوند سودان": case "پوند سودانی":
                case "sdg": return "cur:SDG";
                case "پوند سودان جنوبی": case "ssp":
                    return "cur:SSP";
                case "لوتی لسوتو": case "loti":
                case "maloti": case "lsl": return "cur:LSL";
                case "لیلانگنی": case "لیلانگنی اسواتینی":
                case "lilangeni": case "emalangeni":
                case "szl": return "cur:SZL";
                case "ناکفا": case "ناکفا اریتره":
                case "nakfa": case "ern": return "cur:ERN";
                case "اسکودو": case "اسکودو کیپ ورد":
                case "escudo": case "cve": return "cur:CVE";
                // Bare ریال above stays IRR; bare "real"
                // is the English adjective, never canonical.
                case "ریال برزیل": case "brazilian real":
                case "brl": return "cur:BRL";
                case "دالر کاراییب شرقی": case "دالر کاراییب":
                case "xcd": return "cur:XCD";
                case "دالر فیجی": case "fjd":
                    return "cur:FJD";
                case "دالر ترینیداد": case "ttd":
                    return "cur:TTD";
                case "دالر باربادوس": case "bbd":
                    return "cur:BBD";
                case "دالر باهاما": case "bsd":
                    return "cur:BSD";
                case "دالر بلیز": case "bzd":
                    return "cur:BZD";
                case "دالر برونیی": case "bnd":
                    return "cur:BND";
                case "دالر کیمن": case "دالر جزایر کیمن":
                case "kyd": return "cur:KYD";
                // Folded: جبل‌الطارق is جبل الطارق. Bare طلا
                // (gold metal) is never canonical.
                case "دالر گویانا": case "gyd":
                    return "cur:GYD";
                case "دالر لیبریا": case "lrd":
                    return "cur:LRD";
                case "دالر نامیبیا": case "nad":
                    return "cur:NAD";
                case "دالر جزایر سلیمان": case "sbd":
                    return "cur:SBD";
                case "دالر سورینام": case "srd":
                    return "cur:SRD";
                case "زیگ زیمبابوی": case "دالر زیمبابوی":
                case "zimbabwe gold": case "zwg":
                    return "cur:ZWG";
                case "پوند فالکلند": case "fkp":
                    return "cur:FKP";
                case "پوند جبل الطارق": case "gip":
                    return "cur:GIP";
                case "پوند سنت هلنا": case "shp":
                    return "cur:SHP";
                case "روپیه موریس": case "mur":
                    return "cur:MUR";
                case "روپیه سیشل": case "scr":
                    return "cur:SCR";
                // Folded: اروگوئه/پاراگوئه/نیکاراگوئه/هائیتی/
                // بالبوآ/آروبا lose ئ/آ. Bare سول/کولون/فلورین/
                // کوردوبا are never canonical.
                case "پزو کوبا": case "cuban peso":
                case "cup": return "cur:CUP";
                case "پزو دومینیکن": case "dominican peso":
                case "dop": return "cur:DOP";
                case "پزو اروگویه": case "uruguayan peso":
                case "uyu": return "cur:UYU";
                case "کتزال": case "کتزال گواتمالا":
                case "quetzal": case "gtq": return "cur:GTQ";
                case "سول پرو": case "peruvian sol":
                case "pen": return "cur:PEN";
                case "بولیویانو": case "boliviano":
                case "bob": return "cur:BOB";
                case "گوارانی پاراگویه": case "guarani":
                case "pyg": return "cur:PYG";
                case "کولون کاستاریکا":
                case "costa rican colon": case "crc":
                    return "cur:CRC";
                case "بالبوا پاناما": case "balboa":
                case "pab": return "cur:PAB";
                case "لمپیرا": case "لمپیرا هندوراس":
                case "lempira":
                case "hnl": return "cur:HNL";
                case "کوردوبا نیکاراگویه":
                case "nicaraguan cordoba": case "nio":
                    return "cur:NIO";
                case "گورد": case "گورد هاییتی":
                case "gourde": case "htg": return "cur:HTG";
                case "فلورین اروبا": case "aruban florin":
                case "awg": return "cur:AWG";
                // Folded: لائوس/ماکائو/آنتیل lose ئ/آ. Bare
                // ریل/کیپ/گیلدر are never canonical.
                case "بولیوار": case "بولیوار ونزویلا":
                case "bolivar": case "ves": return "cur:VES";
                case "ریل کامبوج": case "cambodian riel":
                case "khr": return "cur:KHR";
                case "کیپ لایوس": case "کیپ لاوس":
                case "lao kip": case "lak": return "cur:LAK";
                case "کیات": case "کیات میانمار":
                case "kyat": case "mmk": return "cur:MMK";
                case "توگریک": case "توگریک مغولستان":
                case "tugrik": case "mnt": return "cur:MNT";
                case "نگولتروم": case "نگولتروم بوتان":
                case "ngultrum": case "btn": return "cur:BTN";
                case "روفیه": case "روفیه مالدیو":
                case "rufiyaa": case "mvr": return "cur:MVR";
                case "تاکا": case "تاکا بنگلادش":
                case "taka": case "bdt": return "cur:BDT";
                case "پاتاکا": case "پاتاکا ماکایو":
                case "pataca": case "mop": return "cur:MOP";
                case "پانگا": case "پانگا تونگا":
                case "paanga": case "top": return "cur:TOP";
                case "واتو": case "واتو وانواتو":
                case "vatu": case "vuv": return "cur:VUV";
                case "تالا": case "تالا ساموا":
                case "tala": case "wst": return "cur:WST";
                case "گیلدر انتیل":
                case "netherlands antillean guilder":
                case "ang": return "cur:ANG";
                // Circulating ISO remainder. Folded:
                // کارائیب/اسرائیل/پاپوآ/لئون lose ئ/آ.
                // Legacy SLL is its own currency (1000:1
                // redenomination), never SLE.
                case "دالر برمودا": case "bermudian dollar":
                case "bermuda dollar":
                case "bmd": return "cur:BMD";
                case "گیلدر کاراییب":
                case "caribbean guilder":
                case "xcg": return "cur:XCG";
                case "کولون السالوادور":
                case "کولون ال سالوادور":
                case "salvadoran colon":
                case "salvadoran colón":
                case "svc": return "cur:SVC";
                case "شیکل": case "شیکل اسراییل":
                case "shekel": case "israeli shekel":
                case "new israeli shekel":
                case "ils": case "₪": return "cur:ILS";
                case "وون کره شمالی":
                case "north korean won":
                case "kpw": return "cur:KPW";
                case "وون کره جنوبی":
                case "south korean won": case "won":
                    return "cur:KRW";
                case "کینا": case "کینا پاپوا":
                case "کینا پاپوا گینه نو": case "kina":
                case "papua new guinea kina":
                case "pgk": return "cur:PGK";
                case "لیون": case "لیون سیرالیون":
                case "leone": case "sierra leone leone":
                case "sle": return "cur:SLE";
                case "لیون قدیم": case "old leone":
                case "sll": return "cur:SLL";
                // CNY/yen/tenge/somoni/koruna named a
                // currency in labels but canonicalised to
                // nothing, splitting یوان from CNY.
                case "یوان": case "یوان چین":
                case "رنمینبی": case "yuan":
                case "renminbi": case "chinese yuan":
                case "cny": return "cur:CNY";
                case "yen": return "cur:JPY";
                case "tenge": return "cur:KZT";
                case "somoni": return "cur:TJS";
                case "koruna": case "czech koruna":
                    return "cur:CZK";
                // English qualified names split from their
                // codes (Canadian dollar vs CAD, Saudi
                // riyal named none); Dari qualified
                // spellings of the generics likewise
                // (دالر امریکا vs USD).
                case "canadian dollar": return "cur:CAD";
                case "australian dollar": return "cur:AUD";
                case "new zealand dollar":
                    return "cur:NZD";
                case "hong kong dollar": return "cur:HKD";
                case "singapore dollar": return "cur:SGD";
                case "taiwan dollar":
                case "taiwanese dollar": return "cur:TWD";
                case "jamaican dollar": return "cur:JMD";
                case "east caribbean dollar":
                case "caribbean dollar": return "cur:XCD";
                case "fijian dollar": return "cur:FJD";
                case "trinidad and tobago dollar":
                    return "cur:TTD";
                case "barbadian dollar": return "cur:BBD";
                case "bahamian dollar": return "cur:BSD";
                case "belize dollar": return "cur:BZD";
                case "brunei dollar": return "cur:BND";
                case "cayman islands dollar":
                    return "cur:KYD";
                case "guyanese dollar": return "cur:GYD";
                case "liberian dollar": return "cur:LRD";
                case "namibian dollar": return "cur:NAD";
                case "solomon islands dollar":
                    return "cur:SBD";
                case "surinamese dollar": return "cur:SRD";
                case "zimbabwe dollar": return "cur:ZWG";
                case "egyptian pound": return "cur:EGP";
                case "lebanese pound":
                case "lebanese lira": return "cur:LBP";
                case "syrian pound":
                case "syrian lira": return "cur:SYP";
                case "sudanese pound": return "cur:SDG";
                case "south sudanese pound":
                    return "cur:SSP";
                case "falkland pound":
                case "falkland islands pound":
                    return "cur:FKP";
                case "gibraltar pound": return "cur:GIP";
                case "saint helena pound":
                    return "cur:SHP";
                case "indian rupee": return "cur:INR";
                case "sri lankan rupee": return "cur:LKR";
                case "nepalese rupee": return "cur:NPR";
                case "mauritian rupee": return "cur:MUR";
                case "seychellois rupee": return "cur:SCR";
                case "saudi rial": case "saudi riyal":
                    return "cur:SAR";
                case "qatari rial": case "qatari riyal":
                    return "cur:QAR";
                case "omani rial": case "omani riyal":
                    return "cur:OMR";
                case "yemeni rial": case "yemeni riyal":
                    return "cur:YER";
                case "iranian rial": case "iranian riyal":
                    return "cur:IRR";
                case "kuwaiti dinar": return "cur:KWD";
                case "bahraini dinar": return "cur:BHD";
                case "jordanian dinar": return "cur:JOD";
                case "iraqi dinar": return "cur:IQD";
                case "tunisian dinar": return "cur:TND";
                case "libyan dinar": return "cur:LYD";
                case "algerian dinar": return "cur:DZD";
                case "serbian dinar": return "cur:RSD";
                case "moroccan dirham": return "cur:MAD";
                case "swiss franc": return "cur:CHF";
                case "central african franc":
                    return "cur:XAF";
                case "west african franc":
                    return "cur:XOF";
                case "congolese franc": return "cur:CDF";
                case "djiboutian franc": return "cur:DJF";
                case "comorian franc": return "cur:KMF";
                case "burundian franc": return "cur:BIF";
                case "rwandan franc": return "cur:RWF";
                case "guinean franc": return "cur:GNF";
                case "cfp franc": return "cur:XPF";
                case "swedish krona": return "cur:SEK";
                case "norwegian krone": return "cur:NOK";
                case "danish krone": return "cur:DKK";
                case "icelandic krona": return "cur:ISK";
                case "mexican peso": return "cur:MXN";
                case "philippine peso": return "cur:PHP";
                case "chilean peso": return "cur:CLP";
                case "colombian peso": return "cur:COP";
                case "argentine peso":
                case "argentinian peso": return "cur:ARS";
                case "kenyan shilling": return "cur:KES";
                case "ugandan shilling": return "cur:UGX";
                case "tanzanian shilling":
                    return "cur:TZS";
                case "somali shilling": return "cur:SOS";
                case "romanian leu": return "cur:RON";
                case "moldovan leu": return "cur:MDL";
                case "azerbaijani manat":
                case "azerbaijan manat": return "cur:AZN";
                case "turkmen manat":
                case "turkmenistan manat":
                    return "cur:TMT";
                case "uzbek som":
                case "uzbekistani som": return "cur:UZS";
                case "kyrgyz som": return "cur:KGS";
                case "belarusian ruble":
                case "belarusian rouble": return "cur:BYN";
                case "russian ruble":
                case "russian rouble": return "cur:RUB";
                case "turkish lira": return "cur:TRY";
                case "bosnian convertible mark":
                    return "cur:BAM";
                case "zambian kwacha": return "cur:ZMW";
                case "malawian kwacha": return "cur:MWK";
                case "دالر امریکا": case "دالر امریکایی":
                    return "cur:USD";
                case "ریال ایران": case "ریال ایرانی":
                    return "cur:IRR";
                case "درهم امارات": return "cur:AED";
                case "پوند انگلیس": case "پوند انگلستان":
                    return "cur:GBP";
                case "روپیه پاکستان":
                case "روپیه پاکستانی": return "cur:PKR";
                // Folded سوئیس is سوییس (ئ -> ی).
                case "فرانک سویس": case "فرانک سوییس":
                    return "cur:CHF";
                case "روبل روسیه": return "cur:RUB";
                // Dari adjective forms split from their
                // codes (دینار کویتی vs KWD). Folded:
                // سوئیسی/سوئدی/آذربایجانی lose ئ/آ.
                case "دینار کویتی": return "cur:KWD";
                case "دینار بحرینی": return "cur:BHD";
                case "دینار اردنی": return "cur:JOD";
                case "دینار عراقی": return "cur:IQD";
                case "دینار تونسی": return "cur:TND";
                case "دینار لیبیایی": return "cur:LYD";
                case "دینار الجزایری": return "cur:DZD";
                case "ریال عمانی": return "cur:OMR";
                case "ریال یمنی": return "cur:YER";
                case "ریال عربستان": return "cur:SAR";
                case "درهم اماراتی": return "cur:AED";
                case "درهم مراکشی": return "cur:MAD";
                case "پوند بریتانیا":
                case "پوند بریتانیایی": return "cur:GBP";
                case "پوند لبنانی": return "cur:LBP";
                case "پوند سوری": return "cur:SYP";
                case "لیره ترکی": return "cur:TRY";
                case "لیره لبنانی": return "cur:LBP";
                case "لیره سوری": return "cur:SYP";
                case "روبل روسی": return "cur:RUB";
                case "روبل بلاروسی": return "cur:BYN";
                case "فرانک سوییسی": return "cur:CHF";
                case "کرون سویدی": return "cur:SEK";
                case "کرون نروژی": return "cur:NOK";
                case "کرون دانمارکی": return "cur:DKK";
                case "کرون چکی": return "cur:CZK";
                case "کرون ایسلندی": return "cur:ISK";
                case "منات اذربایجانی": return "cur:AZN";
                case "منات ترکمنی": return "cur:TMT";
                case "سوم ازبکی": return "cur:UZS";
                case "سوم قرقیزی": return "cur:KGS";
                case "تنگه قزاقستانی": return "cur:KZT";
                case "سومونی تاجیکستانی": return "cur:TJS";
                case "ین ژاپنی": return "cur:JPY";
                case "یوان چینی": return "cur:CNY";
                case "شیلینگ کنیایی": return "cur:KES";
                case "پزو مکزیکی": return "cur:MXN";
                case "دالر نیوزیلندی": return "cur:NZD";
                case "دالر هنگ کنگی": return "cur:HKD";
                case "دالر سنگاپوری": return "cur:SGD";
                case "روپیه سریلانکایی": return "cur:LKR";
                // Metal/historical codes. Bare طلا/نقره/
                // gold/silver (the metal) never canonical.
                case "انس طلا": case "طلای جهانی":
                case "gold ounce":
                case "troy ounce of gold":
                case "xau": return "cur:XAU";
                case "انس نقره": case "نقره جهانی":
                case "silver ounce":
                case "xag": return "cur:XAG";
                case "لیره قدیم": case "لیره قدیم ترکیه":
                case "old turkish lira":
                case "trl": return "cur:TRL";
                case "سدی قدیم": case "سدی قدیم غنا":
                case "old ghana cedi":
                case "old ghanaian cedi":
                case "ghc": return "cur:GHC";
                // Historical DEM/FRF/ITL/VEB/ZWL + metals
                // XPT/XPD. Folded: آلمان is المان, جامائیکایی
                // is جاماییکایی, آرژانتینی is ارژانتینی,
                // لئو is لیو. Bare مارک/پلاتین/پالادیوم
                // (brand/metal) never canonical.
                case "مارک المان": case "مارک المانی":
                case "german mark": case "deutsche mark":
                case "dem": return "cur:DEM";
                case "فرانک فرانسه": case "فرانک فرانسوی":
                case "french franc":
                case "frf": return "cur:FRF";
                case "لیره ایتالیا": case "لیره ایتالیایی":
                case "italian lira":
                case "itl": return "cur:ITL";
                case "بولیوار قدیم": case "old bolivar":
                case "old venezuelan bolivar":
                case "veb": return "cur:VEB";
                case "دالر قدیم زیمبابوی":
                case "old zimbabwe dollar":
                case "zwl": return "cur:ZWL";
                case "انس پلاتین": case "پلاتین جهانی":
                case "platinum ounce":
                case "xpt": return "cur:XPT";
                case "انس پالادیوم": case "پالادیوم جهانی":
                case "palladium ounce":
                case "xpd": return "cur:XPD";
                // More Dari adjective forms split from
                // their codes (دالر تایوانی vs TWD).
                case "دالر تایوانی": return "cur:TWD";
                case "دالر جاماییکایی": return "cur:JMD";
                case "دالر برمودایی": return "cur:BMD";
                case "روپیه نپالی": return "cur:NPR";
                case "روپیه اندونزیایی": return "cur:IDR";
                case "دینار صربستانی": return "cur:RSD";
                case "فرانک کنگویی": return "cur:CDF";
                case "فرانک رواندایی": return "cur:RWF";
                case "پزو فیلیپینی": return "cur:PHP";
                case "پزو شیلیایی": return "cur:CLP";
                case "پزو کلمبیایی": return "cur:COP";
                case "پزو ارژانتینی": return "cur:ARS";
                case "پزو کوبایی": return "cur:CUP";
                case "شیلینگ اوگاندایی": return "cur:UGX";
                case "شیلینگ تانزانیایی": return "cur:TZS";
                case "شیلینگ سومالیایی": return "cur:SOS";
                case "لیو رومانیایی": return "cur:RON";
                case "لیو مولداوایی": return "cur:MDL";
                case "سومونی تاجیکی": return "cur:TJS";
                case "تنگه قزاقی": return "cur:KZT";
                case "ین جاپانی": return "cur:JPY";
                // Pre-euro ESP/NLG/BEF/ATS/PTE/GRD + HRK/
                // XDR. Folded: آمریکایی is امریکایی,
                // آلبانیایی is البانیایی, ونزوئلایی is
                // ونزویلایی. Bare گیلدر/ویژه never canonical.
                case "پزتا": case "پزتا اسپانیا":
                case "پزتای اسپانیایی":
                case "peseta": case "spanish peseta":
                case "esp": return "cur:ESP";
                case "گیلدر هالند": case "گیلدر هالندی":
                case "فلورین هالند":
                case "dutch guilder":
                case "netherlands guilder":
                case "dutch florin":
                case "nlg": return "cur:NLG";
                case "فرانک بلژیک": case "فرانک بلژیکی":
                case "belgian franc":
                case "bef": return "cur:BEF";
                case "شیلینگ اتریش": case "شیلینگ اتریشی":
                case "austrian schilling":
                case "ats": return "cur:ATS";
                case "اسکودو پرتغال": case "اسکودوی پرتغالی":
                case "portuguese escudo":
                case "pte": return "cur:PTE";
                case "دراخما": case "دراخما یونان":
                case "دراخمای یونانی":
                case "drachma": case "greek drachma":
                case "grd": return "cur:GRD";
                case "کونا": case "کونا کرواسی":
                case "کونای کرواسیایی":
                case "kuna": case "croatian kuna":
                case "hrk": return "cur:HRK";
                case "حق برداشت ویژه":
                case "special drawing right":
                case "special drawing rights":
                case "xdr": case "sdr": return "cur:XDR";
                // More Dari adjective forms split from
                // their codes (پوند انگلیسی vs GBP).
                case "پوند انگلیسی": return "cur:GBP";
                case "دالر فیجیایی": return "cur:FJD";
                case "دالر باهامایی": return "cur:BSD";
                case "دالر بلیزی": return "cur:BZD";
                case "روپیه موریسی": return "cur:MUR";
                case "روپیه سیشلی": return "cur:SCR";
                case "پوند فالکلندی": return "cur:FKP";
                case "کولون کاستاریکایی": return "cur:CRC";
                case "فلورین اروبایی": return "cur:AWG";
                case "لک البانیایی": return "cur:ALL";
                case "تاکا بنگلادشی": return "cur:BDT";
                case "کیات میانماری": return "cur:MMK";
                case "بولیوار ونزویلایی": return "cur:VES";
                case "بات تایلندی": return "cur:THB";
                case "دونگ ویتنامی": return "cur:VND";
                case "زلوتی لهستانی": return "cur:PLN";
                case "لف بلغاری": return "cur:BGN";
                case "رینگیت مالیزیایی": return "cur:MYR";
                case "گریونای اوکراینی": return "cur:UAH";
                case "فورینت مجستانی": return "cur:HUF";
                // Legacy FIM..BGL. Folded: لئو قدیم is
                // لیو قدیم, لئو مولداویایی is لیو مولداویایی,
                // اسرائیلی is اسراییلی, پاپوآیی is پاپوایی.
                // Bare مارکا/پونت/punt never canonical.
                case "مارکا فنلند": case "مارکای فنلندی":
                case "finnish markka": case "markka":
                case "fim": return "cur:FIM";
                case "پوند ایرلند": case "پوند ایرلندی":
                case "پونت ایرلند": case "irish pound":
                case "irish punt":
                case "iep": return "cur:IEP";
                case "فرانک لوکزامبورگ":
                case "فرانک لوکزامبورگی":
                case "luxembourg franc":
                case "luxembourgish franc":
                case "luf": return "cur:LUF";
                case "لیره مالت": case "لیره مالتی":
                case "maltese lira":
                case "mtl": return "cur:MTL";
                case "پوند قبرس": case "پوند قبرسی":
                case "cyprus pound": case "cypriot pound":
                case "cyp": return "cur:CYP";
                case "تولار": case "تولار اسلوونی":
                case "تولار اسلوونیایی":
                case "tolar": case "slovenian tolar":
                case "sit": return "cur:SIT";
                case "کرون اسلواکی": case "slovak koruna":
                case "skk": return "cur:SKK";
                case "کرون استونی": case "کرون استونیایی":
                case "estonian kroon": case "kroon":
                case "eek": return "cur:EEK";
                case "لاتس": case "لاتس لتونی":
                case "لاتس لتونیایی": case "latvian lats":
                case "lats": case "lvl": return "cur:LVL";
                case "لیتاس": case "لیتاس لیتوانی":
                case "لیتاس لیتوانیایی":
                case "lithuanian litas": case "litas":
                case "ltl": return "cur:LTL";
                case "روبل شوروی": case "روبل اتحاد شوروی":
                case "soviet ruble": case "soviet rouble":
                case "sur": return "cur:SUR";
                case "کرون چکسلواکی":
                case "czechoslovak koruna":
                case "csk": return "cur:CSK";
                case "لیو قدیم": case "لیو قدیم رومانی":
                case "لیو قدیم رومانیا":
                case "old romanian leu": case "old leu":
                case "rol": return "cur:ROL";
                case "لف قدیم": case "لف قدیم بلغاریا":
                case "لف قدیم بلغاری":
                case "old bulgarian lev": case "old lev":
                case "bgl": return "cur:BGL";
                // Legacy ADF..MGF. Folded: آندورا is
                // اندورا, آنگولا is انگولا, تعدیل‌شده is
                // تعدیل شده.
                case "فرانک اندورا": case "فرانک اندورایی":
                case "andorran franc":
                case "adf": return "cur:ADF";
                case "پزتا اندورا": case "پزتای اندورایی":
                case "andorran peseta":
                case "adp": return "cur:ADP";
                case "دینار یوگسلاوی":
                case "yugoslav dinar":
                case "yum": return "cur:YUM";
                case "دینار قدیم یوگسلاوی":
                case "old yugoslav dinar":
                case "yud": return "cur:YUD";
                case "روبل قدیم": case "روبل قدیم روسیه":
                case "old ruble": case "old russian ruble":
                case "old russian rouble":
                case "rur": return "cur:RUR";
                case "روبل قدیم بلاروس":
                case "old belarusian ruble":
                case "old belarusian rouble":
                case "byr": return "cur:BYR";
                case "روبل بلاروس ۱۹۹۴":
                case "روبل بلاروس 1994":
                case "belarusian ruble 1994":
                case "byb": return "cur:BYB";
                case "منات قدیم ترکمنستان":
                case "old turkmen manat":
                case "tmm": return "cur:TMM";
                case "متیکال قدیم":
                case "متیکال قدیم موزامبیک":
                case "old metical":
                case "old mozambican metical":
                case "mzm": return "cur:MZM";
                case "کوانزا جدید":
                case "کوانزای جدید انگولا":
                case "new kwanza": case "novo kwanza":
                case "aon": return "cur:AON";
                case "کوانزا تعدیل شده":
                case "کوانزای تعدیل شده انگولا":
                case "kwanza reajustado":
                case "readjusted kwanza":
                case "aor": return "cur:AOR";
                case "دینار سودان": case "دینار سودانی":
                case "sudanese dinar":
                case "sdd": return "cur:SDD";
                case "گیلدر سورینام":
                case "گیلدر سورینامی":
                case "surinamese guilder":
                case "srg": return "cur:SRG";
                case "فرانک ماداگاسکار":
                case "malagasy franc":
                case "mgf": return "cur:MGF";
                // More Dari adjective forms split from
                // their codes (روپیه نیپالی vs NPR).
                case "روپیه نیپالی": return "cur:NPR";
                case "فرانک جیبوتیایی": return "cur:DJF";
                case "لیو مولداویایی": return "cur:MDL";
                case "دینار مقدونیایی": return "cur:MKD";
                case "مارک بوسنیایی": return "cur:BAM";
                case "کواچا زامبیایی": return "cur:ZMW";
                case "کواچا مالاویایی": return "cur:MWK";
                case "سدی غنایی": return "cur:GHS";
                case "بیر اتیوپیایی": return "cur:ETB";
                case "پولا بوتسوانایی": return "cur:BWP";
                case "اسکودو کیپ وردی": return "cur:CVE";
                case "پوند جبل الطارقی": return "cur:GIP";
                case "کولون السالوادوری": return "cur:SVC";
                case "شیکل اسراییلی": return "cur:ILS";
                case "کینا پاپوایی": return "cur:PGK";
                case "لیون سیرالیونی": return "cur:SLE";
                // Legacy AFA/ALK/AOK/YUN/YUR/VEF.
                case "افغانی قدیم": case "old afghani":
                case "afa": return "cur:AFA";
                case "لک قدیم البانی": case "لک قدیم":
                case "old albanian lek": case "old lek":
                case "alk": return "cur:ALK";
                case "کوانزای قدیم انگولا":
                case "کوانزای قدیم": case "کوانزا قدیم":
                case "old kwanza":
                case "old angolan kwanza":
                case "aok": return "cur:AOK";
                case "دینار جدید یوگسلاوی":
                case "yugoslav new dinar":
                case "new yugoslav dinar":
                case "yun": return "cur:YUN";
                case "دینار اصلاح شده یوگسلاوی":
                case "yugoslav reformed dinar":
                case "reformed yugoslav dinar":
                case "yur": return "cur:YUR";
                case "بولیوار قوی":
                case "بولیوار قوی ونزویلا":
                case "bolivar fuerte":
                case "bolívar fuerte":
                case "vef": return "cur:VEF";
            }
            string unit = CanonicalUnit(choice);
            return unit == null ? null : "unit:" + unit;
        }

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
                if (field == null) continue;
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
                // Distinct canonical units are a dimension whatever
                // the wording; synonym spellings of one unit are not.
                var knownUnits = field.Choices
                    .Select(c => CanonicalUnit(c) ??
                        (UnitValues.Any(v => FoldEquals(c, v))
                            ? Fold(c) : null))
                    .Where(u => u != null)
                    .Distinct(StringComparer.Ordinal).Count();
                if (knownUnits >= 2 && known >= 2) return field;
                // Named unit field with distinct choices is a
                // dimension even when the units are unlisted
                // (واحد1..واحد45 split or warn, never sum).
                if (named && field.Choices
                        .Select(c => (c ?? "").Trim())
                        .Where(c => c.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count() >= 2 && knownUnits != 1)
                    return field;
                if (known >= 3 && knownUnits >= 2) return field;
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
            if (IsPercentLike(field)) return false;
            string label = Fold(field.Label ?? "");
            if (label.Contains("مقدار") || label.Contains("موجودی") ||
                label.Contains("وزن") || label.Contains("تعداد") ||
                label.Contains("لیتر") || label.Contains("کیلو") ||
                label.Contains("quantity") || label.Contains("stock") ||
                label.Contains("weight"))
                return true;
            // A heading naming its unit is a quantity in that unit
            // whatever the wording: "Qty (کارتن)" carried no
            // dimension, so {kg}-{carton} compiled and a کیلو
            // metric could total کارتن rows (db1637d26/db1707d26).
            // Money/percent headings already returned false above.
            if (MixedUnitsInLabel(field.Label).Length > 0)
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

        /// <summary>Unit names a label itself mixes, e.g. مقدار (لیتر/کیلو):
        /// 2+ known units named in one heading.</summary>
        public static string[] MixedUnitsInLabel(string label)
        {
            if (string.IsNullOrEmpty(label)) return new string[0];
            // Longest-match span claiming with a word-start boundary:
            // plain substring matching read مقدار (کارتن) as کارتن+تن
            // and مقدار (کیلوگرام) as کیلو+کیلوگرام+گرام, rejecting a
            // single-unit total as "mixed units"; تن inside متن and
            // عدد inside تعداد are not units either.
            var hits = new List<Tuple<string, int, int>>();
            foreach (string unit in UnitValues)
            {
                int at = 0;
                while (at <= label.Length - unit.Length)
                {
                    int found = label.IndexOf(unit, at,
                        StringComparison.OrdinalIgnoreCase);
                    if (found < 0) break;
                    if (found == 0 || !char.IsLetter(label[found - 1]))
                        hits.Add(Tuple.Create(unit, found, unit.Length));
                    at = found + 1;
                }
            }
            var claimed = new bool[label.Length];
            var units = new List<string>();
            foreach (var hit in hits
                .OrderByDescending(h => h.Item3).ThenBy(h => h.Item2))
            {
                bool overlap = false;
                for (int i = hit.Item2; i < hit.Item2 + hit.Item3; i++)
                    if (claimed[i]) { overlap = true; break; }
                if (overlap) continue;
                for (int i = hit.Item2; i < hit.Item2 + hit.Item3; i++)
                    claimed[i] = true;
                if (!units.Contains(hit.Item1,
                        StringComparer.OrdinalIgnoreCase))
                    units.Add(hit.Item1);
            }
            return units.ToArray();
        }

        /// <summary>Word-start match: ریال inside سریال (serial) and
        /// rial inside Material / euro inside European are not
        /// currencies. Latin words also need a word end; Persian
        /// suffixes (دالرها) still count.</summary>
        // Currency vocabulary is constant; folding every
        // search word on every label scan was ~17% of a
        // catalogue compile. Bounded cache, exact fold.
        private static readonly System.Collections.Generic
            .Dictionary<string, string> FoldedWordCache =
            new System.Collections.Generic
                .Dictionary<string, string>();

        private static string FoldedWord(string word)
        {
            string folded;
            lock (FoldedWordCache)
            {
                if (FoldedWordCache.TryGetValue(word ?? "",
                        out folded)) return folded;
                folded = FoldFa(word);
                if (FoldedWordCache.Count < 4096)
                    FoldedWordCache[word ?? ""] = folded;
                return folded;
            }
        }

        private static bool ContainsCurrencyWord(string text, string word)
        {
            // Text arrives FoldFa'd; the search word must fold
            // too or جامائیکا/آذربایجان (ئ/آ) never match.
            word = FoldedWord(word);
            if (word.Length == 1 && !char.IsLetter(word[0]))
                return text.IndexOf(word,
                    StringComparison.OrdinalIgnoreCase) >= 0;
            bool latin = word.All(c => c < 128);
            int at = 0;
            while (at <= text.Length - word.Length)
            {
                int found = text.IndexOf(word, at,
                    StringComparison.OrdinalIgnoreCase);
                if (found < 0) return false;
                bool startOk = found == 0 ||
                    !char.IsLetter(text[found - 1]);
                int end = found + word.Length;
                bool endOk = !latin || end >= text.Length ||
                    !char.IsLetter(text[end]);
                if (startOk && endOk) return true;
                at = found + 1;
            }
            return false;
        }

        /// <summary>Occurrences of a currency word (same
        /// boundaries as ContainsCurrencyWord). A heading naming
        /// a qualified variant AND the bare word (دینار کویت و
        /// دینار) spans two currencies: generic occurrences
        /// beyond the qualifier occurrences are the bare part.</summary>
        private static int CountCurrencyWord(string text, string word)
        {
            word = FoldedWord(word);
            if (word.Length == 0) return 0;
            bool latin = word.All(c => c < 128);
            int count = 0, at = 0;
            while (at <= text.Length - word.Length)
            {
                int found = text.IndexOf(word, at,
                    StringComparison.OrdinalIgnoreCase);
                if (found < 0) break;
                bool startOk = found == 0 ||
                    !char.IsLetter(text[found - 1]);
                int end = found + word.Length;
                bool endOk = !latin || end >= text.Length ||
                    !char.IsLetter(text[end]);
                if (startOk && endOk) count++;
                at = found + 1;
            }
            return count;
        }

        /// <summary>Percent-labelled numeric field (فیصدی/درصد/%):
        /// a ratio — summing it (80% + 90% = 170%) is meaningless.</summary>
        public static bool IsPercentLike(DbField field)
        {
            if (field == null || !field.IsNumeric) return false;
            string label = FoldFa(field.Label);
            return label.Contains("فیصد") || label.Contains("درصد") ||
                   label.Contains("%") || label.Contains("٪") ||
                   label.IndexOf("percent",
                       StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool IsMoneyLike(DbField field)
        {
            if (field == null) return false;
            if (field.Type == "money") return true;
            // One currency vocabulary: the hand list here omitted
            // پوند/روپیه/ریال and £/€/$ that CurrenciesNamedInLabel
            // knew, so a نرخ (پوند) total summed افغانی+پوند in one
            // row instead of splitting per currency.
            return field.IsNumeric &&
                   CurrenciesNamedInLabel(field.Label).Length > 0;
        }

        /// <summary>Currencies a heading itself names, as codes
        /// (نرخ (دالر) -> USD). Empty when the heading names none;
        /// two or more when it deliberately spans currencies.</summary>
        // Same headings recur across every guard/design/
        // format pass and across catalogue compiles; the
        // scan below is ~200 word checks per label and was
        // half of a catalogue compile. Bounded cache keyed
        // by the exact label; callers get a clone.
        private static readonly System.Collections.Generic
            .Dictionary<string, string[]> LabelCurrencyCache =
            new System.Collections.Generic
                .Dictionary<string, string[]>();

        public static string[] CurrenciesNamedInLabel(string label)
        {
            string key = label ?? "";
            string[] cached;
            lock (LabelCurrencyCache)
                if (LabelCurrencyCache.TryGetValue(key,
                        out cached))
                    return (string[])cached.Clone();
            string[] result = CurrenciesNamedInLabelCore(label);
            lock (LabelCurrencyCache)
                if (LabelCurrencyCache.Count < 8192)
                    LabelCurrencyCache[key] = result;
            return (string[])result.Clone();
        }

        private static string[] CurrenciesNamedInLabelCore(
            string label)
        {
            string text = FoldFa(label);
            var found = new List<string>();
            Action<string, string[]> add = (code, words) =>
            {
                if (words.Any(w => ContainsCurrencyWord(text, w)))
                    found.Add(code);
            };
            // Qualified variants are different currencies, not
            // spellings of the generic one: دالر کانادایی summed
            // together with دالر امریکایی as one "USD" total, and
            // روپیه هندی with روپیه پاکستانی as one "PKR" total.
            bool cad = ContainsCurrencyWord(text, "کانادا") ||
                ContainsCurrencyWord(text, "canadian");
            bool aud = ContainsCurrencyWord(text, "استرالیا") ||
                ContainsCurrencyWord(text, "australian");
            bool nzd = ContainsCurrencyWord(text, "نیوزیلند") ||
                ContainsCurrencyWord(text, "new zealand");
            bool inr = (ContainsCurrencyWord(text, "روپیه") ||
                        ContainsCurrencyWord(text, "rupee")) &&
                       (ContainsCurrencyWord(text, "هند") ||
                        ContainsCurrencyWord(text, "indian"));
            bool egp = (ContainsCurrencyWord(text, "پوند") ||
                        ContainsCurrencyWord(text, "pound")) &&
                       (ContainsCurrencyWord(text, "مصر") ||
                        ContainsCurrencyWord(text, "egyptian"));
            // ریال سعودی collapsed into IRR (Saudi + Iranian
            // rials summed together, halalas rounded away);
            // دالر هنگ‌کنگ into USD; درهم مراکش into AED.
            bool sar = (ContainsCurrencyWord(text, "ریال") ||
                        ContainsCurrencyWord(text, "rial")) &&
                       (ContainsCurrencyWord(text, "سعودی") ||
                        ContainsCurrencyWord(text, "عربستان") ||
                        ContainsCurrencyWord(text, "saudi"));
            bool hkd = ContainsCurrencyWord(text, "هنگ") ||
                ContainsCurrencyWord(text, "hong kong");
            bool mad = (ContainsCurrencyWord(text, "درهم") ||
                        ContainsCurrencyWord(text, "dirham")) &&
                       (ContainsCurrencyWord(text, "مراکش") ||
                        ContainsCurrencyWord(text, "moroccan"));
            // ریال قطری collapsed into IRR and دالر سنگاپور into
            // USD the same way; یوان چین named no currency at all.
            bool qar = (ContainsCurrencyWord(text, "ریال") ||
                        ContainsCurrencyWord(text, "rial")) &&
                       (ContainsCurrencyWord(text, "قطر") ||
                        ContainsCurrencyWord(text, "qatari"));
            bool sgd = (ContainsCurrencyWord(text, "دالر") ||
                        ContainsCurrencyWord(text, "دلار") ||
                        ContainsCurrencyWord(text, "dollar")) &&
                       (ContainsCurrencyWord(text, "سنگاپور") ||
                        ContainsCurrencyWord(text, "singapore"));
            // 3-decimal currencies (ISO minor unit 3): ریال عمان
            // collapsed into IRR and دینار کویت/بحرین/اردن named
            // no currency at all, so their fils were rounded away
            // and their totals summed with other money.
            bool omr = (ContainsCurrencyWord(text, "ریال") ||
                        ContainsCurrencyWord(text, "rial")) &&
                       (ContainsCurrencyWord(text, "عمان") ||
                        ContainsCurrencyWord(text, "omani") ||
                        ContainsCurrencyWord(text, "oman"));
            Func<string, string, bool> dinar = (fa, en) =>
                (ContainsCurrencyWord(text, "دینار") ||
                 ContainsCurrencyWord(text, "dinar")) &&
                (ContainsCurrencyWord(text, fa) ||
                 ContainsCurrencyWord(text, en));
            bool kwd = dinar("کویت", "kuwait");
            bool bhd = dinar("بحرین", "bahrain");
            bool jod = dinar("اردن", "jordan");
            bool iqd = dinar("عراق", "iraq");
            bool tnd = dinar("تونس", "tunisia");
            bool lyd = dinar("لیبیا", "libya");
            bool dzd = dinar("الجزایر", "algeria");
            // More qualified collapses of the same family:
            // ریال یمن into IRR, پوند/لیره لبنان into GBP/TRY,
            // دالر تایوان into USD, روپیه سریلانکا into PKR.
            Func<string, string, string, string, bool> qualified =
                (faWord, enWord, faCountry, enCountry) =>
                    (ContainsCurrencyWord(text, faWord) ||
                     ContainsCurrencyWord(text, enWord)) &&
                    (ContainsCurrencyWord(text, faCountry) ||
                     ContainsCurrencyWord(text, enCountry));
            bool yer = qualified("ریال", "rial", "یمن", "yemeni");
            bool lbp = qualified("پوند", "pound", "لبنان", "lebanese") ||
                       qualified("لیره", "lira", "لبنان", "lebanese");
            bool syp = qualified("پوند", "pound", "سوریه", "syrian") ||
                       qualified("لیره", "lira", "سوریه", "syrian");
            bool twd = qualified("دالر", "dollar", "تایوان", "taiwan");
            bool jmd = qualified("دالر", "dollar", "جامائیکا", "jamaican");
            bool lkr = qualified("روپیه", "rupee", "سریلانکا",
                "sri lanka");
            // نیپالی stem: نپال never matches نیپالی.
            bool npr = qualified("روپیه", "rupee", "نپال",
                           "nepal") ||
                       qualified("روپیه", "rupee", "نیپال",
                           "nepalese");
            // روپیه اندونزیا collapsed into PKR under the bare
            // روپیه rule; English rupiah is its own word.
            bool idr = qualified("روپیه", "rupee", "اندونزی",
                           "indonesian") ||
                       ContainsCurrencyWord(text, "rupiah");
            // منات/سوم qualified by country (bare منات below is
            // ambiguous AZN/TMT; bare سوم is not matched at all —
            // سومین contains it).
            bool azn = qualified("منات", "manat", "آذربایجان",
                "azerbaijan");
            bool tmt = qualified("منات", "manat", "ترکمنستان",
                "turkmen");
            // ازبک/قرقیز stems cover ازبکستان and the
            // adjective ازبکی/قرقیزی alike.
            bool uzs = qualified("سوم", "som", "ازبک", "uzbek");
            bool kgs = qualified("سوم", "som", "قرقیز", "kyrgyz");
            // CFA francs collapsed under CHF (فرانک alone is
            // Swiss); Armenian dram is qualifier-only in Dari
            // (bare درام hides inside درآمد after folding),
            // while English dram is unambiguous.
            bool xaf = qualified("فرانک", "franc",
                "آفریقای مرکزی", "central african");
            bool xof = qualified("فرانک", "franc",
                "آفریقای غربی", "west african");
            bool amd = qualified("درام", "dram",
                    "ارمنستان", "armenian") ||
                qualified("درام", "dram", "ارمنی", "armenia") ||
                ContainsCurrencyWord(text, "dram");
            // Krone family named no currency; bare کرون is
            // ambiguous (SEK/NOK/DKK/CZK/ISK) like دینار.
            bool kroneWord = ContainsCurrencyWord(text, "کرون") ||
                ContainsCurrencyWord(text, "krone") ||
                ContainsCurrencyWord(text, "krona");
            bool sek = kroneWord &&
                (ContainsCurrencyWord(text, "سوئد") ||
                 ContainsCurrencyWord(text, "swedish"));
            bool nok = kroneWord &&
                (ContainsCurrencyWord(text, "نروژ") ||
                 ContainsCurrencyWord(text, "norwegian"));
            bool dkk = kroneWord &&
                (ContainsCurrencyWord(text, "دانمارک") ||
                 ContainsCurrencyWord(text, "danish"));
            bool czk = kroneWord &&
                (ContainsCurrencyWord(text, "چک") ||
                 ContainsCurrencyWord(text, "czech"));
            bool isk = kroneWord &&
                (ContainsCurrencyWord(text, "ایسلند") ||
                 ContainsCurrencyWord(text, "icelandic"));
            // Other qualified francs collapsed under CHF the
            // same way the CFA francs did; the peso family
            // named no currency, bare پزو ambiguous like کرون.
            bool cdf = qualified("فرانک", "franc",
                "کنگو", "congolese");
            bool djf = qualified("فرانک", "franc",
                "جیبوتی", "djiboutian");
            bool kmf = qualified("فرانک", "franc",
                    "کومور", "comorian") ||
                qualified("فرانک", "franc", "قمر", "comoros");
            bool bif = qualified("فرانک", "franc",
                "بوروندی", "burundian");
            bool rwf = qualified("فرانک", "franc",
                "رواندا", "rwandan");
            bool gnf = qualified("فرانک", "franc",
                "گینه", "guinean");
            bool xpf = qualified("فرانک", "franc",
                "اقیانوسیه", "cfp");
            bool pesoWord = ContainsCurrencyWord(text, "پزو") ||
                ContainsCurrencyWord(text, "peso");
            bool mxn = pesoWord &&
                (ContainsCurrencyWord(text, "مکزیک") ||
                 ContainsCurrencyWord(text, "mexican"));
            bool php = pesoWord &&
                (ContainsCurrencyWord(text, "فیلیپین") ||
                 ContainsCurrencyWord(text, "philippine"));
            bool clp = pesoWord &&
                (ContainsCurrencyWord(text, "شیلی") ||
                 ContainsCurrencyWord(text, "chilean"));
            bool cop = pesoWord &&
                (ContainsCurrencyWord(text, "کلمبیا") ||
                 ContainsCurrencyWord(text, "colombian"));
            bool ars = pesoWord &&
                (ContainsCurrencyWord(text, "آرژانتین") ||
                 ContainsCurrencyWord(text, "argentine"));
            // Shilling and leu families named no currency;
            // bare شیلینگ/لئو ambiguous like پزو/کرون.
            bool shillingWord =
                ContainsCurrencyWord(text, "شیلینگ") ||
                ContainsCurrencyWord(text, "shilling");
            bool kes = shillingWord &&
                (ContainsCurrencyWord(text, "کنیا") ||
                 ContainsCurrencyWord(text, "kenyan"));
            bool ugx = shillingWord &&
                (ContainsCurrencyWord(text, "اوگاندا") ||
                 ContainsCurrencyWord(text, "ugandan"));
            bool tzs = shillingWord &&
                (ContainsCurrencyWord(text, "تانزانیا") ||
                 ContainsCurrencyWord(text, "tanzanian"));
            bool sos = shillingWord &&
                (ContainsCurrencyWord(text, "سومالی") ||
                 ContainsCurrencyWord(text, "somali"));
            bool leuWord = ContainsCurrencyWord(text, "لئو") ||
                ContainsCurrencyWord(text, "leu");
            bool ron = leuWord &&
                (ContainsCurrencyWord(text, "رومانی") ||
                 ContainsCurrencyWord(text, "romanian"));
            bool mdl = leuWord &&
                (ContainsCurrencyWord(text, "مولداو") ||
                 ContainsCurrencyWord(text, "moldovan"));
            // GEL/ALL named no currency; MKD/RSD collapsed into
            // generic DINAR and BYN into RUB. Bare لاری is a
            // truck and bare لک a spot/lakh, so Dari needs the
            // country qualifier; English lari/lek/denar are
            // unambiguous. ALL counts only uppercase (the word
            // "all" is not a currency).
            bool gel = qualified("لاری", "lari", "گرجستان",
                           "georgian") ||
                       qualified("لاری", "lari", "گرجی",
                           "georgia") ||
                       ContainsCurrencyWord(text, "lari") ||
                       ContainsCurrencyWord(text, "₾");
            bool allCur = qualified("لک", "lek", "آلبانی",
                              "albanian") ||
                          ContainsCurrencyWord(text, "lek") ||
                          (label != null && Regex.IsMatch(label,
                              @"(?<![A-Za-z])ALL(?![A-Za-z])"));
            // مقدونی stem covers مقدونیه and مقدونیایی.
            bool mkd = dinar("مقدونی", "macedonian") ||
                       ContainsCurrencyWord(text, "denar");
            bool rsd = dinar("صربستان", "serbian");
            bool byn = (ContainsCurrencyWord(text, "روبل") ||
                        ContainsCurrencyWord(text, "ruble") ||
                        ContainsCurrencyWord(text, "rouble")) &&
                       (ContainsCurrencyWord(text, "بلاروس") ||
                        ContainsCurrencyWord(text, "belarusian"));
            // BAM/MGA/MRU/STN/AOA/MZN/ZMW named no currency.
            // Bare مارک is a brand and bare "mark" a generic
            // word, so BAM needs its qualifier; آریاری/اوگویا/
            // دوبرا/کوانزا/متیکال are unambiguous. Bare کواچا
            // is Zambia and Malawi both (generic below).
            bool bam = (ContainsCurrencyWord(text, "مارک") ||
                        ContainsCurrencyWord(text, "mark")) &&
                       (ContainsCurrencyWord(text, "بوسنیا") ||
                        ContainsCurrencyWord(text, "bosnia") ||
                        ContainsCurrencyWord(text, "bosnian") ||
                        ContainsCurrencyWord(text, "convertible"));
            bool mga = ContainsCurrencyWord(text, "آریاری") ||
                       ContainsCurrencyWord(text, "ariary");
            bool mru = ContainsCurrencyWord(text, "اوگویا") ||
                       ContainsCurrencyWord(text, "ouguiya");
            bool stn = ContainsCurrencyWord(text, "دوبرا") ||
                       ContainsCurrencyWord(text, "dobra");
            bool aoa = ContainsCurrencyWord(text, "کوانزا") ||
                       ContainsCurrencyWord(text, "kwanza");
            bool mzn = ContainsCurrencyWord(text, "متیکال") ||
                       ContainsCurrencyWord(text, "metical");
            bool zmw = qualified("کواچا", "kwacha",
                           "زامبیا", "zambian");
            // MWK beside ZMW (bare کواچا generic below);
            // GHS/NGN/ETB/GMD/BWP named none. Bare سدی/
            // بیر/پولا hide in اسدی/بیرون/پولاد, so Dari
            // needs the country; English names are exact.
            bool mwk = qualified("کواچا", "kwacha",
                           "مالاوی", "malawian");
            bool ghs = qualified("سدی", "cedi", "غنا",
                           "ghana") ||
                       ContainsCurrencyWord(text, "cedi");
            bool ngn = ContainsCurrencyWord(text, "نایرا") ||
                       ContainsCurrencyWord(text, "naira");
            bool etb = qualified("بیر", "birr", "اتیوپی",
                           "ethiopian") ||
                       ContainsCurrencyWord(text, "birr");
            bool gmd = ContainsCurrencyWord(text, "دالاسی") ||
                       ContainsCurrencyWord(text, "dalasi");
            bool bwp = qualified("پولا", "pula", "بوتسوانا",
                           "botswana") ||
                       ContainsCurrencyWord(text, "pula");
            // SDG/SSP collapsed into GBP. سودان/Sudanese
            // hides inside the South phrase, so SDG needs
            // a Sudan occurrence beyond the South ones;
            // mixed headings then keep both.
            bool poundWord =
                ContainsCurrencyWord(text, "پوند") ||
                ContainsCurrencyWord(text, "pound");
            int sudanCount = CountCurrencyWord(text, "سودان") +
                CountCurrencyWord(text, "sudanese") +
                CountCurrencyWord(text, "sudan");
            int southCount = CountCurrencyWord(text, "جنوبی") +
                CountCurrencyWord(text, "south");
            bool ssp = poundWord && sudanCount > 0 &&
                       southCount > 0;
            bool sdg = poundWord && sudanCount > southCount;
            // LSL/SZL/ERN/CVE named none. Bare لوتی needs
            // لسوتو; لیلانگنی/ناکفا/اسکودو unambiguous.
            bool lsl = qualified("لوتی", "loti", "لسوتو",
                           "lesotho") ||
                       ContainsCurrencyWord(text, "loti") ||
                       ContainsCurrencyWord(text, "maloti");
            bool szl = ContainsCurrencyWord(text, "لیلانگنی") ||
                       ContainsCurrencyWord(text, "lilangeni") ||
                       ContainsCurrencyWord(text, "emalangeni");
            bool ern = ContainsCurrencyWord(text, "ناکفا") ||
                       ContainsCurrencyWord(text, "nakfa");
            // اسکودو پرتغال is PTE (pre-euro), not CVE:
            // CVE needs an escudo occurrence beyond the
            // Portuguese phrases (mixed heading keeps both).
            int escudoCount = CountCurrencyWord(text, "اسکودو") +
                CountCurrencyWord(text, "escudo");
            int portugueseCount =
                CountCurrencyWord(text, "پرتغال") +
                CountCurrencyWord(text, "portuguese");
            bool cve = escudoCount > portugueseCount;
            // رئال folds to ریال, so رئال برزیل read as IRR;
            // English needs the phrase (bare "real" is the
            // adjective).
            bool brl = qualified("ریال", "real", "برزیل",
                           "brazil") ||
                       ContainsCurrencyWord(text,
                           "brazilian real");
            // Dollar qualifiers collapsed into USD.
            bool xcd = qualified("دالر", "dollar", "کارائیب",
                           "caribbean");
            bool fjd = qualified("دالر", "dollar", "فیجی",
                           "fijian") ||
                       qualified("دالر", "dollar", "فیجی",
                           "fiji");
            bool ttd = qualified("دالر", "dollar", "ترینیداد",
                           "trinidad");
            bool bbd = qualified("دالر", "dollar", "باربادوس",
                           "barbadian") ||
                       qualified("دالر", "dollar", "باربادوس",
                           "barbados");
            bool bsd = qualified("دالر", "dollar", "باهاما",
                           "bahamian") ||
                       qualified("دالر", "dollar", "باهاما",
                           "bahamas");
            bool bzd = qualified("دالر", "dollar", "بلیز",
                           "belize");
            bool bnd = qualified("دالر", "dollar", "برونئی",
                           "brunei");
            bool kyd = qualified("دالر", "dollar", "کیمن",
                           "cayman");
            // More dollar/pound/rupee qualifiers collapsed
            // into USD/GBP/PKR; ZWG named none (bare طلا is
            // gold metal, bare "zig" a word).
            bool gyd = qualified("دالر", "dollar", "گویانا",
                           "guyanese") ||
                       qualified("دالر", "dollar", "گویانا",
                           "guyana");
            bool lrd = qualified("دالر", "dollar", "لیبریا",
                           "liberian") ||
                       qualified("دالر", "dollar", "لیبریا",
                           "liberia");
            bool nad = qualified("دالر", "dollar", "نامیبیا",
                           "namibian") ||
                       qualified("دالر", "dollar", "نامیبیا",
                           "namibia");
            bool sbd = qualified("دالر", "dollar", "سلیمان",
                           "solomon");
            bool srd = qualified("دالر", "dollar", "سورینام",
                           "surinamese") ||
                       qualified("دالر", "dollar", "سورینام",
                           "suriname");
            // دالر قدیم زیمبابوی is ZWL (pre-2024), not
            // ZWG: ZWG needs a Zimbabwe occurrence beyond
            // the old-dollar phrases.
            int zimbabweCount =
                CountCurrencyWord(text, "زیمبابوی") +
                CountCurrencyWord(text, "zimbabwe");
            int oldZimbabweCount =
                CountCurrencyWord(text, "قدیم زیمبابوی") +
                CountCurrencyWord(text, "old zimbabwe");
            bool zwl = oldZimbabweCount > 0;
            bool zwg = (qualified("دالر", "dollar", "زیمبابوی",
                           "zimbabwe") ||
                       (ContainsCurrencyWord(text, "زیگ") &&
                        ContainsCurrencyWord(text, "زیمبابوی")) ||
                       ContainsCurrencyWord(text,
                           "zimbabwe gold")) &&
                       zimbabweCount > oldZimbabweCount;
            bool fkp = qualified("پوند", "pound", "فالکلند",
                           "falkland");
            bool gip = qualified("پوند", "pound",
                           "جبل الطارق", "gibraltar");
            bool shp = qualified("پوند", "pound", "سنت هلنا",
                           "saint helena") ||
                       qualified("پوند", "pound", "سنت هلنا",
                           "st helena");
            bool mur = qualified("روپیه", "rupee", "موریس",
                           "mauritian") ||
                       qualified("روپیه", "rupee", "موریس",
                           "mauritius");
            bool scr = qualified("روپیه", "rupee", "سیشل",
                           "seychellois") ||
                       qualified("روپیه", "rupee", "سیشل",
                           "seychelles");
            // Latin-American pesos collapsed into generic
            // PESO; the unique names named none. Bare سول/
            // کولون/فلورین/کوردوبا/گورد are traps (sun,
            // anatomy, historical florin, city, گوردستان),
            // so Dari needs the country qualifier.
            bool cup = pesoWord &&
                (ContainsCurrencyWord(text, "کوبا") ||
                 ContainsCurrencyWord(text, "cuban"));
            bool dop = pesoWord &&
                (ContainsCurrencyWord(text, "دومینیکن") ||
                 ContainsCurrencyWord(text, "dominican"));
            bool uyu = pesoWord &&
                (ContainsCurrencyWord(text, "اروگوئه") ||
                 ContainsCurrencyWord(text, "uruguayan"));
            bool gtq = ContainsCurrencyWord(text, "کتزال") ||
                       ContainsCurrencyWord(text, "quetzal");
            bool pen = qualified("سول", "sol", "پرو",
                           "peruvian");
            bool bob = ContainsCurrencyWord(text, "بولیویانو") ||
                       ContainsCurrencyWord(text, "boliviano");
            bool pyg = qualified("گوارانی", "guarani",
                           "پاراگوئه", "paraguayan") ||
                       ContainsCurrencyWord(text, "guarani") ||
                       ContainsCurrencyWord(text, "guaraní");
            bool crc = qualified("کولون", "colon",
                           "کاستاریکا", "costa rican") ||
                       qualified("کولون", "colón",
                           "کاستاریکا", "costa rican");
            bool pab = qualified("بالبوآ", "balboa",
                           "پاناما", "panamanian") ||
                       ContainsCurrencyWord(text, "balboa");
            bool hnl = ContainsCurrencyWord(text, "لمپیرا") ||
                       ContainsCurrencyWord(text, "lempira");
            bool nio = qualified("کوردوبا", "cordoba",
                           "نیکاراگوئه", "nicaraguan") ||
                       qualified("کوردوبا", "córdoba",
                           "نیکاراگوئه", "nicaraguan");
            bool htg = qualified("گورد", "gourde",
                           "هائیتی", "haitian") ||
                       ContainsCurrencyWord(text, "gourde");
            bool awg = qualified("فلورین", "florin",
                           "آروبا", "aruban");
            // VES/Asian unique names + ISO remainder named
            // none. Bare ریل (rail)/کیپ (cap)/گیلدر
            // (historical Dutch) need the qualifier in
            // Dari; the English unique names stand alone.
            // بولیوار قدیم is VEB (pre-2008, 1000:1), not
            // current VES: VES needs a bolivar occurrence
            // beyond the old-bolivar phrases.
            int bolivarCount =
                CountCurrencyWord(text, "بولیوار") +
                CountCurrencyWord(text, "bolivar") +
                CountCurrencyWord(text, "bolívar");
            int oldBolivarCount =
                CountCurrencyWord(text, "بولیوار قدیم") +
                CountCurrencyWord(text, "old bolivar") +
                CountCurrencyWord(text, "old venezuelan");
            bool veb = oldBolivarCount > 0;
            bool ves = bolivarCount > oldBolivarCount;
            bool khr = qualified("ریل", "riel",
                           "کامبوج", "cambodian");
            bool lak = qualified("کیپ", "kip",
                           "لائوس", "lao") ||
                       qualified("کیپ", "kip", "لاوس", "laos");
            bool mmk = ContainsCurrencyWord(text, "کیات") ||
                       ContainsCurrencyWord(text, "kyat");
            bool mnt = ContainsCurrencyWord(text, "توگریک") ||
                       ContainsCurrencyWord(text, "tugrik") ||
                       ContainsCurrencyWord(text, "tögrög");
            bool btn = ContainsCurrencyWord(text, "نگولتروم") ||
                       ContainsCurrencyWord(text, "ngultrum");
            bool mvr = ContainsCurrencyWord(text, "روفیه") ||
                       ContainsCurrencyWord(text, "rufiyaa");
            bool bdt = ContainsCurrencyWord(text, "تاکا") ||
                       ContainsCurrencyWord(text, "taka");
            bool mop = ContainsCurrencyWord(text, "پاتاکا") ||
                       ContainsCurrencyWord(text, "pataca");
            bool top = ContainsCurrencyWord(text, "پانگا") ||
                       ContainsCurrencyWord(text, "paanga") ||
                       ContainsCurrencyWord(text, "paʻanga");
            bool vuv = qualified("واتو", "vatu",
                           "وانواتو", "vanuatu") ||
                       ContainsCurrencyWord(text, "vatu");
            bool wst = ContainsCurrencyWord(text, "تالا") ||
                       ContainsCurrencyWord(text, "tala");
            bool ang = qualified("گیلدر", "guilder",
                           "آنتیل", "antillean");
            // Circulating ISO remainder: BMD collapsed
            // into USD, KPW into KRW, SLE read as LEU
            // (لئو hides in لئون), XCG/SVC/ILS/PGK named
            // none. Legacy SLL stays separate from SLE.
            bool bmd = qualified("دالر", "dollar",
                           "برمودا", "bermudian") ||
                       qualified("دالر", "dollar",
                           "برمودا", "bermuda");
            bool xcg = qualified("گیلدر", "guilder",
                           "کارائیب", "caribbean");
            bool svc = qualified("کولون", "colon",
                           "السالوادور", "salvadoran") ||
                       qualified("کولون", "colón",
                           "السالوادور", "salvadoran") ||
                       qualified("کولون", "colon",
                           "سالوادور", "salvadoran");
            bool ils = ContainsCurrencyWord(text, "شیکل") ||
                       ContainsCurrencyWord(text, "shekel") ||
                       ContainsCurrencyWord(text, "₪");
            bool kpw = qualified("وون", "won",
                           "شمالی", "north");
            bool pgk = ContainsCurrencyWord(text, "کینا") ||
                       ContainsCurrencyWord(text, "kina");
            int leoneCount = CountCurrencyWord(text, "لئون") +
                CountCurrencyWord(text, "leone");
            int oldLeoneCount =
                CountCurrencyWord(text, "قدیم") +
                CountCurrencyWord(text, "old");
            bool sle = leoneCount > oldLeoneCount;
            bool sll = leoneCount > 0 && oldLeoneCount > 0;
            // Metal codes XAU/XAG: انس طلا/طلای جهانی and
            // gold/silver ounce; bare طلا/نقره/gold/silver
            // are the metal itself. Historical TRL/GHC
            // stay separate from TRY/GHS (redenominations
            // 1,000,000:1 and 10,000:1).
            bool xau = (ContainsCurrencyWord(text, "انس") &&
                        ContainsCurrencyWord(text, "طلا")) ||
                       qualified("طلا", "gold",
                           "جهانی", "ounce");
            bool xag = (ContainsCurrencyWord(text, "انس") &&
                        ContainsCurrencyWord(text, "نقره")) ||
                       qualified("نقره", "silver",
                           "جهانی", "ounce");
            int oldLiraCount =
                CountCurrencyWord(text, "لیره قدیم") +
                CountCurrencyWord(text, "old turkish");
            bool trl = oldLiraCount > 0;
            int oldCediCount =
                CountCurrencyWord(text, "سدی قدیم") +
                CountCurrencyWord(text, "old ghana") +
                CountCurrencyWord(text, "old ghanaian");
            bool ghc = oldCediCount > 0;
            // سدی قدیم غنا is GHC only: GHS needs a cedi
            // occurrence beyond the old-cedi phrases (or
            // its explicit code, added below).
            // Historical DEM/FRF/ITL + metals XPT/XPD:
            // فرانک فرانسه collapsed into CHF, لیره
            // ایتالیا into TRY, مارک آلمان/انس پلاتین/
            // انس پالادیوم named none. Bare مارک (brand)
            // and پلاتین/پالادیوم (metal) name none.
            bool dem = qualified("مارک", "mark",
                           "آلمان", "german") ||
                       ContainsCurrencyWord(text,
                           "deutsche mark");
            bool frf = qualified("فرانک", "franc",
                           "فرانس", "french");
            bool itl = qualified("لیره", "lira",
                           "ایتالیا", "italian");
            bool xpt = (ContainsCurrencyWord(text, "انس") &&
                        ContainsCurrencyWord(text, "پلاتین")) ||
                       qualified("پلاتین", "platinum",
                           "جهانی", "ounce");
            bool xpd = (ContainsCurrencyWord(text, "انس") &&
                        ContainsCurrencyWord(text,
                            "پالادیوم")) ||
                       qualified("پالادیوم", "palladium",
                           "جهانی", "ounce");
            // Pre-euro ESP/NLG/BEF/ATS/PTE/GRD + HRK/XDR:
            // فرانک بلژیک collapsed into CHF, شیلینگ
            // اتریش into SHILLING, اسکودو پرتغال into
            // CVE; the rest named none. Bare گیلدر and
            // ویژه name none; پزتا/دراخما/کونا are unique.
            // "netherlands guilder" as a phrase only:
            // Netherlands Antillean guilder is ANG.
            bool esp = ContainsCurrencyWord(text, "پزتا") ||
                       ContainsCurrencyWord(text, "peseta");
            bool nlg = qualified("گیلدر", "guilder",
                           "هالند", "dutch") ||
                       qualified("فلورین", "florin",
                           "هالند", "dutch") ||
                       ContainsCurrencyWord(text,
                           "گیلدر نیدرلند") ||
                       ContainsCurrencyWord(text,
                           "netherlands guilder");
            bool bef = qualified("فرانک", "franc",
                           "بلژیک", "belgian");
            // English Austrian is "schilling", not the
            // East-African "shilling".
            bool ats = qualified("شیلینگ", "shilling",
                           "اتریش", "austrian") ||
                       qualified("شیلینگ", "schilling",
                           "اتریش", "austrian");
            bool pte = qualified("اسکودو", "escudo",
                           "پرتغال", "portuguese");
            bool grd = ContainsCurrencyWord(text, "دراخما") ||
                       ContainsCurrencyWord(text, "drachma");
            bool hrk = ContainsCurrencyWord(text, "کونا") ||
                       ContainsCurrencyWord(text, "kuna");
            bool xdr = ContainsCurrencyWord(text,
                           "حق برداشت ویژه") ||
                       ContainsCurrencyWord(text,
                           "special drawing right") ||
                       ContainsCurrencyWord(text,
                           "special drawing rights");
            // Legacy FIM..BGL named none or collapsed into
            // GBP/CHF/TRY/CZK/RUB/RON/BGN. Bare مارکا/
            // پونت/punt name none; تولار/لاتس/لیتاس unique.
            bool fim = qualified("مارکا", "markka",
                           "فنلند", "finnish") ||
                       ContainsCurrencyWord(text, "markka");
            bool iep = qualified("پوند", "pound",
                           "ایرلند", "irish") ||
                       qualified("پونت", "punt",
                           "ایرلند", "irish");
            bool luf = qualified("فرانک", "franc",
                           "لوکزامبورگ", "luxembourg");
            bool mtl = qualified("لیره", "lira",
                           "مالت", "maltese");
            bool cyp = qualified("پوند", "pound",
                           "قبرس", "cyprus") ||
                       qualified("پوند", "pound",
                           "قبرس", "cypriot");
            bool sit = ContainsCurrencyWord(text, "تولار") ||
                       ContainsCurrencyWord(text, "tolar");
            bool skk = qualified("کرون", "koruna",
                           "اسلواک", "slovak");
            bool eek = qualified("کرون", "kroon",
                           "استونی", "estonian") ||
                       ContainsCurrencyWord(text, "kroon");
            bool lvl = ContainsCurrencyWord(text, "لاتس") ||
                       ContainsCurrencyWord(text, "lats");
            bool ltl = ContainsCurrencyWord(text, "لیتاس") ||
                       ContainsCurrencyWord(text, "litas");
            bool sur = qualified("روبل", "ruble",
                           "شوروی", "soviet") ||
                       qualified("روبل", "rouble",
                           "شوروی", "soviet");
            bool csk = qualified("کرون", "koruna",
                           "چکسلواک", "czechoslovak");
            // Slovak/Czechoslovak koruna read as CZK: چک
            // hides inside چکسلواکی and bare koruna was
            // Czech-only. CZK needs a چک/koruna occurrence
            // beyond the Slovak/Czechoslovak phrases (or
            // its explicit code, added below).
            int korunaCount = CountCurrencyWord(text, "koruna");
            czk = (kroneWord &&
                       (CountCurrencyWord(text, "چک") >
                            CountCurrencyWord(text, "چکسلواک") ||
                        ContainsCurrencyWord(text, "czech"))) ||
                  korunaCount >
                      CountCurrencyWord(text, "slovak koruna") +
                      CountCurrencyWord(text,
                          "czechoslovak koruna");
            // Old leu/lev (redenominations) read as RON/
            // BGN: the current currency needs an occurrence
            // beyond the old phrases (or its code below).
            int leuCount = CountCurrencyWord(text, "لئو") +
                CountCurrencyWord(text, "leu");
            int oldLeuCount =
                CountCurrencyWord(text, "لئو قدیم") +
                CountCurrencyWord(text, "لئوی قدیم") +
                CountCurrencyWord(text, "old leu") +
                CountCurrencyWord(text, "old romanian");
            bool rol = oldLeuCount > 0;
            if (ron && leuCount <= oldLeuCount) ron = false;
            int levCount = CountCurrencyWord(text, "لف") +
                CountCurrencyWord(text, "lev");
            int oldLevCount =
                CountCurrencyWord(text, "لف قدیم") +
                CountCurrencyWord(text, "old lev") +
                CountCurrencyWord(text, "old bulgarian");
            bool bgl = oldLevCount > 0;
            // Legacy ADF..MGF named none or collapsed into
            // CHF/ESP/DINAR/RUB/BYN/TMT/MZN/AOA. Each
            // current currency needs an occurrence beyond
            // the legacy phrases (mixed headings keep
            // both, or its explicit code below).
            bool adf = qualified("فرانک", "franc",
                           "آندورا", "andorran");
            int pesetaCount = CountCurrencyWord(text, "پزتا") +
                CountCurrencyWord(text, "peseta");
            int andorraCount =
                CountCurrencyWord(text, "آندورا") +
                CountCurrencyWord(text, "andorran");
            bool adp = qualified("پزتا", "peseta",
                           "آندورا", "andorran");
            esp = pesetaCount > andorraCount;
            int oldYugoslavCount =
                CountCurrencyWord(text, "دینار قدیم یوگسلاوی") +
                CountCurrencyWord(text, "old yugoslav");
            int yugoslavCount =
                CountCurrencyWord(text, "یوگسلاوی") +
                CountCurrencyWord(text, "yugoslav");
            bool yud = oldYugoslavCount > 0;
            int newYugoslavCount =
                CountCurrencyWord(text, "دینار جدید یوگسلاوی") +
                CountCurrencyWord(text, "yugoslav new") +
                CountCurrencyWord(text, "new yugoslav");
            int reformedYugoslavCount =
                CountCurrencyWord(text,
                    "دینار اصلاح شده یوگسلاوی") +
                CountCurrencyWord(text, "yugoslav reformed") +
                CountCurrencyWord(text, "reformed yugoslav");
            bool yun = newYugoslavCount > 0;
            bool yur = reformedYugoslavCount > 0;
            bool yum = (ContainsCurrencyWord(text, "دینار") ||
                        ContainsCurrencyWord(text, "dinar")) &&
                       yugoslavCount > oldYugoslavCount +
                           newYugoslavCount +
                           reformedYugoslavCount;
            bool sdd = dinar("سودان", "sudanese");
            int oldBelarusCount =
                CountCurrencyWord(text, "روبل قدیم بلاروس") +
                CountCurrencyWord(text, "old belarusian");
            int oldRubleCount =
                CountCurrencyWord(text, "روبل قدیم") +
                CountCurrencyWord(text, "old ruble") +
                CountCurrencyWord(text, "old russian") +
                CountCurrencyWord(text, "old rouble");
            // روبل قدیم بلاروس is BYR, not RUR: the old-
            // ruble phrases must exceed the Belarus ones.
            bool rur = oldRubleCount > oldBelarusCount;
            bool byr = oldBelarusCount > 0;
            int bybCount =
                CountCurrencyWord(text, "بلاروس ۱۹۹۴") +
                CountCurrencyWord(text, "belarusian ruble 1994") +
                CountCurrencyWord(text, "belarusian rouble 1994");
            bool byb = bybCount > 0;
            int belarusCount =
                CountCurrencyWord(text, "بلاروس") +
                CountCurrencyWord(text, "belarusian");
            if (byn && belarusCount <=
                    oldBelarusCount + bybCount)
                byn = false;
            int oldManatCount =
                CountCurrencyWord(text, "منات قدیم") +
                CountCurrencyWord(text, "old turkmen");
            bool tmm = oldManatCount > 0 &&
                (ContainsCurrencyWord(text, "ترکمنستان") ||
                 ContainsCurrencyWord(text, "turkmen"));
            int turkmenCount =
                CountCurrencyWord(text, "ترکمنستان") +
                CountCurrencyWord(text, "turkmen");
            if (tmt && turkmenCount <= oldManatCount)
                tmt = false;
            int oldMeticalCount =
                CountCurrencyWord(text, "متیکال قدیم") +
                CountCurrencyWord(text, "old metical") +
                CountCurrencyWord(text, "old mozambican");
            bool mzm = oldMeticalCount > 0;
            int meticalCount =
                CountCurrencyWord(text, "متیکال") +
                CountCurrencyWord(text, "metical");
            if (mzn && meticalCount <= oldMeticalCount)
                mzn = false;
            int newKwanzaCount =
                CountCurrencyWord(text, "کوانزا جدید") +
                CountCurrencyWord(text, "کوانزای جدید") +
                CountCurrencyWord(text, "new kwanza") +
                CountCurrencyWord(text, "novo kwanza");
            bool aon = newKwanzaCount > 0;
            int readjustedCount =
                CountCurrencyWord(text, "تعدیل") +
                CountCurrencyWord(text, "reajustado") +
                CountCurrencyWord(text, "readjusted");
            bool aor = (ContainsCurrencyWord(text, "کوانزا") ||
                        ContainsCurrencyWord(text, "kwanza")) &&
                       readjustedCount > 0;
            int kwanzaCount =
                CountCurrencyWord(text, "کوانزا") +
                CountCurrencyWord(text, "kwanza");
            int oldKwanzaCount =
                CountCurrencyWord(text, "کوانزا قدیم") +
                CountCurrencyWord(text, "کوانزای قدیم") +
                CountCurrencyWord(text, "old kwanza") +
                CountCurrencyWord(text, "old angolan");
            bool aok = oldKwanzaCount > 0;
            if (aoa && kwanzaCount <=
                    newKwanzaCount + readjustedCount +
                    oldKwanzaCount)
                aoa = false;
            // Legacy AFA/ALK/VEF: current AFN/ALL/VES
            // need an occurrence beyond the legacy
            // phrases (mixed headings keep both).
            int oldAfghaniCount =
                CountCurrencyWord(text, "افغانی قدیم") +
                CountCurrencyWord(text, "old afghani");
            bool afa = oldAfghaniCount > 0;
            int oldLekCount =
                CountCurrencyWord(text, "لک قدیم") +
                CountCurrencyWord(text, "old lek") +
                CountCurrencyWord(text, "old albanian");
            bool alk = oldLekCount > 0;
            if (alk && allCur)
                allCur =
                    CountCurrencyWord(text, "لک") >
                        CountCurrencyWord(text, "لک قدیم") ||
                    CountCurrencyWord(text, "lek") >
                        CountCurrencyWord(text, "old lek") +
                        CountCurrencyWord(text,
                            "old albanian") ||
                    (label != null && Regex.IsMatch(label,
                        @"(?<![A-Za-z])ALL(?![A-Za-z])"));
            int fuerteCount =
                CountCurrencyWord(text, "بولیوار قوی") +
                CountCurrencyWord(text, "bolivar fuerte") +
                CountCurrencyWord(text, "bolívar fuerte");
            bool vef = fuerteCount > 0;
            if (ves && bolivarCount <=
                    oldBolivarCount + fuerteCount)
                ves = false;
            bool srg = qualified("گیلدر", "guilder",
                           "سورینام", "surinamese");
            bool mgf = qualified("فرانک", "franc",
                           "ماداگاسکار", "malagasy");
            if (ghs && CountCurrencyWord(text, "سدی") +
                    CountCurrencyWord(text, "cedi") <=
                    oldCediCount &&
                !ContainsCurrencyWord(text, "ghs"))
                ghs = false;
            // Rial spelled riyal named no currency;
            // koruna is the Czech krone's own name.
            sar = sar || qualified("ریال", "riyal",
                            "سعودی", "saudi");
            qar = qar || qualified("ریال", "riyal",
                            "قطر", "qatari");
            omr = omr || qualified("ریال", "riyal",
                            "عمان", "omani");
            yer = yer || qualified("ریال", "riyal",
                            "یمن", "yemeni");
            // Bare koruna is CZK only beyond the Slovak/
            // Czechoslovak phrases (counted above).
            czk = czk || korunaCount >
                      CountCurrencyWord(text, "slovak koruna") +
                      CountCurrencyWord(text,
                          "czechoslovak koruna");
            // Explicit codes name the qualified currency too
            // (مبلغ (SAR) over ریال سعودی choices), and speak
            // for the generic word the same way.
            cad = cad || ContainsCurrencyWord(text, "cad");
            aud = aud || ContainsCurrencyWord(text, "aud");
            nzd = nzd || ContainsCurrencyWord(text, "nzd");
            inr = inr || ContainsCurrencyWord(text, "inr");
            egp = egp || ContainsCurrencyWord(text, "egp");
            sar = sar || ContainsCurrencyWord(text, "sar");
            hkd = hkd || ContainsCurrencyWord(text, "hkd");
            mad = mad || ContainsCurrencyWord(text, "mad");
            qar = qar || ContainsCurrencyWord(text, "qar");
            sgd = sgd || ContainsCurrencyWord(text, "sgd");
            omr = omr || ContainsCurrencyWord(text, "omr");
            kwd = kwd || ContainsCurrencyWord(text, "kwd");
            bhd = bhd || ContainsCurrencyWord(text, "bhd");
            jod = jod || ContainsCurrencyWord(text, "jod");
            iqd = iqd || ContainsCurrencyWord(text, "iqd");
            tnd = tnd || ContainsCurrencyWord(text, "tnd");
            lyd = lyd || ContainsCurrencyWord(text, "lyd");
            dzd = dzd || ContainsCurrencyWord(text, "dzd");
            yer = yer || ContainsCurrencyWord(text, "yer");
            lbp = lbp || ContainsCurrencyWord(text, "lbp");
            syp = syp || ContainsCurrencyWord(text, "syp");
            twd = twd || ContainsCurrencyWord(text, "twd");
            jmd = jmd || ContainsCurrencyWord(text, "jmd");
            lkr = lkr || ContainsCurrencyWord(text, "lkr");
            npr = npr || ContainsCurrencyWord(text, "npr");
            idr = idr || ContainsCurrencyWord(text, "idr");
            azn = azn || ContainsCurrencyWord(text, "azn");
            tmt = tmt || ContainsCurrencyWord(text, "tmt");
            uzs = uzs || ContainsCurrencyWord(text, "uzs");
            kgs = kgs || ContainsCurrencyWord(text, "kgs");
            xaf = xaf || ContainsCurrencyWord(text, "xaf");
            xof = xof || ContainsCurrencyWord(text, "xof");
            amd = amd || ContainsCurrencyWord(text, "amd");
            sek = sek || ContainsCurrencyWord(text, "sek");
            nok = nok || ContainsCurrencyWord(text, "nok");
            dkk = dkk || ContainsCurrencyWord(text, "dkk");
            czk = czk || ContainsCurrencyWord(text, "czk");
            isk = isk || ContainsCurrencyWord(text, "isk");
            cdf = cdf || ContainsCurrencyWord(text, "cdf");
            djf = djf || ContainsCurrencyWord(text, "djf");
            kmf = kmf || ContainsCurrencyWord(text, "kmf");
            bif = bif || ContainsCurrencyWord(text, "bif");
            rwf = rwf || ContainsCurrencyWord(text, "rwf");
            gnf = gnf || ContainsCurrencyWord(text, "gnf");
            xpf = xpf || ContainsCurrencyWord(text, "xpf");
            mxn = mxn || ContainsCurrencyWord(text, "mxn");
            php = php || ContainsCurrencyWord(text, "php");
            clp = clp || ContainsCurrencyWord(text, "clp");
            cop = cop || ContainsCurrencyWord(text, "cop");
            ars = ars || ContainsCurrencyWord(text, "ars");
            kes = kes || ContainsCurrencyWord(text, "kes");
            ugx = ugx || ContainsCurrencyWord(text, "ugx");
            tzs = tzs || ContainsCurrencyWord(text, "tzs");
            sos = sos || ContainsCurrencyWord(text, "sos");
            ron = ron || ContainsCurrencyWord(text, "ron");
            mdl = mdl || ContainsCurrencyWord(text, "mdl");
            gel = gel || ContainsCurrencyWord(text, "gel");
            mkd = mkd || ContainsCurrencyWord(text, "mkd");
            rsd = rsd || ContainsCurrencyWord(text, "rsd");
            byn = byn || ContainsCurrencyWord(text, "byn");
            bam = bam || ContainsCurrencyWord(text, "bam");
            mga = mga || ContainsCurrencyWord(text, "mga");
            mru = mru || ContainsCurrencyWord(text, "mru");
            stn = stn || ContainsCurrencyWord(text, "stn");
            aoa = aoa || ContainsCurrencyWord(text, "aoa");
            mzn = mzn || ContainsCurrencyWord(text, "mzn");
            zmw = zmw || ContainsCurrencyWord(text, "zmw");
            mwk = mwk || ContainsCurrencyWord(text, "mwk");
            ghs = ghs || ContainsCurrencyWord(text, "ghs");
            ngn = ngn || ContainsCurrencyWord(text, "ngn");
            etb = etb || ContainsCurrencyWord(text, "etb");
            gmd = gmd || ContainsCurrencyWord(text, "gmd");
            bwp = bwp || ContainsCurrencyWord(text, "bwp");
            sdg = sdg || ContainsCurrencyWord(text, "sdg");
            ssp = ssp || ContainsCurrencyWord(text, "ssp");
            lsl = lsl || ContainsCurrencyWord(text, "lsl");
            szl = szl || ContainsCurrencyWord(text, "szl");
            ern = ern || ContainsCurrencyWord(text, "ern");
            cve = cve || ContainsCurrencyWord(text, "cve");
            brl = brl || ContainsCurrencyWord(text, "brl");
            xcd = xcd || ContainsCurrencyWord(text, "xcd");
            fjd = fjd || ContainsCurrencyWord(text, "fjd");
            ttd = ttd || ContainsCurrencyWord(text, "ttd");
            bbd = bbd || ContainsCurrencyWord(text, "bbd");
            bsd = bsd || ContainsCurrencyWord(text, "bsd");
            bzd = bzd || ContainsCurrencyWord(text, "bzd");
            bnd = bnd || ContainsCurrencyWord(text, "bnd");
            kyd = kyd || ContainsCurrencyWord(text, "kyd");
            gyd = gyd || ContainsCurrencyWord(text, "gyd");
            lrd = lrd || ContainsCurrencyWord(text, "lrd");
            nad = nad || ContainsCurrencyWord(text, "nad");
            sbd = sbd || ContainsCurrencyWord(text, "sbd");
            srd = srd || ContainsCurrencyWord(text, "srd");
            zwg = zwg || ContainsCurrencyWord(text, "zwg");
            fkp = fkp || ContainsCurrencyWord(text, "fkp");
            gip = gip || ContainsCurrencyWord(text, "gip");
            shp = shp || ContainsCurrencyWord(text, "shp");
            mur = mur || ContainsCurrencyWord(text, "mur");
            scr = scr || ContainsCurrencyWord(text, "scr");
            cup = cup || ContainsCurrencyWord(text, "cup");
            dop = dop || ContainsCurrencyWord(text, "dop");
            uyu = uyu || ContainsCurrencyWord(text, "uyu");
            gtq = gtq || ContainsCurrencyWord(text, "gtq");
            pen = pen || ContainsCurrencyWord(text, "pen");
            bob = bob || ContainsCurrencyWord(text, "bob");
            pyg = pyg || ContainsCurrencyWord(text, "pyg");
            crc = crc || ContainsCurrencyWord(text, "crc");
            pab = pab || ContainsCurrencyWord(text, "pab");
            hnl = hnl || ContainsCurrencyWord(text, "hnl");
            nio = nio || ContainsCurrencyWord(text, "nio");
            htg = htg || ContainsCurrencyWord(text, "htg");
            awg = awg || ContainsCurrencyWord(text, "awg");
            ves = ves || ContainsCurrencyWord(text, "ves");
            khr = khr || ContainsCurrencyWord(text, "khr");
            lak = lak || ContainsCurrencyWord(text, "lak");
            mmk = mmk || ContainsCurrencyWord(text, "mmk");
            mnt = mnt || ContainsCurrencyWord(text, "mnt");
            btn = btn || ContainsCurrencyWord(text, "btn");
            mvr = mvr || ContainsCurrencyWord(text, "mvr");
            bdt = bdt || ContainsCurrencyWord(text, "bdt");
            mop = mop || ContainsCurrencyWord(text, "mop");
            top = top || ContainsCurrencyWord(text, "top");
            vuv = vuv || ContainsCurrencyWord(text, "vuv");
            wst = wst || ContainsCurrencyWord(text, "wst");
            ang = ang || ContainsCurrencyWord(text, "ang");
            bmd = bmd || ContainsCurrencyWord(text, "bmd");
            xcg = xcg || ContainsCurrencyWord(text, "xcg");
            svc = svc || ContainsCurrencyWord(text, "svc");
            ils = ils || ContainsCurrencyWord(text, "ils");
            kpw = kpw || ContainsCurrencyWord(text, "kpw");
            pgk = pgk || ContainsCurrencyWord(text, "pgk");
            sle = sle || ContainsCurrencyWord(text, "sle");
            sll = sll || ContainsCurrencyWord(text, "sll");
            xau = xau || ContainsCurrencyWord(text, "xau");
            xag = xag || ContainsCurrencyWord(text, "xag");
            trl = trl || ContainsCurrencyWord(text, "trl");
            ghc = ghc || ContainsCurrencyWord(text, "ghc");
            dem = dem || ContainsCurrencyWord(text, "dem");
            frf = frf || ContainsCurrencyWord(text, "frf");
            itl = itl || ContainsCurrencyWord(text, "itl");
            veb = veb || ContainsCurrencyWord(text, "veb");
            zwl = zwl || ContainsCurrencyWord(text, "zwl");
            xpt = xpt || ContainsCurrencyWord(text, "xpt");
            xpd = xpd || ContainsCurrencyWord(text, "xpd");
            esp = esp || ContainsCurrencyWord(text, "esp");
            nlg = nlg || ContainsCurrencyWord(text, "nlg");
            bef = bef || ContainsCurrencyWord(text, "bef");
            ats = ats || ContainsCurrencyWord(text, "ats");
            pte = pte || ContainsCurrencyWord(text, "pte");
            grd = grd || ContainsCurrencyWord(text, "grd");
            hrk = hrk || ContainsCurrencyWord(text, "hrk");
            xdr = xdr || ContainsCurrencyWord(text, "xdr") ||
                  ContainsCurrencyWord(text, "sdr");
            fim = fim || ContainsCurrencyWord(text, "fim");
            iep = iep || ContainsCurrencyWord(text, "iep");
            luf = luf || ContainsCurrencyWord(text, "luf");
            mtl = mtl || ContainsCurrencyWord(text, "mtl");
            cyp = cyp || ContainsCurrencyWord(text, "cyp");
            sit = sit || ContainsCurrencyWord(text, "sit");
            skk = skk || ContainsCurrencyWord(text, "skk");
            eek = eek || ContainsCurrencyWord(text, "eek");
            lvl = lvl || ContainsCurrencyWord(text, "lvl");
            ltl = ltl || ContainsCurrencyWord(text, "ltl");
            sur = sur || ContainsCurrencyWord(text, "sur");
            csk = csk || ContainsCurrencyWord(text, "csk");
            rol = rol || ContainsCurrencyWord(text, "rol");
            bgl = bgl || ContainsCurrencyWord(text, "bgl");
            adf = adf || ContainsCurrencyWord(text, "adf");
            adp = adp || ContainsCurrencyWord(text, "adp");
            yum = yum || ContainsCurrencyWord(text, "yum");
            yud = yud || ContainsCurrencyWord(text, "yud");
            rur = rur || ContainsCurrencyWord(text, "rur");
            byb = byb || ContainsCurrencyWord(text, "byb");
            byr = byr || ContainsCurrencyWord(text, "byr");
            tmm = tmm || ContainsCurrencyWord(text, "tmm");
            mzm = mzm || ContainsCurrencyWord(text, "mzm");
            aon = aon || ContainsCurrencyWord(text, "aon");
            aor = aor || ContainsCurrencyWord(text, "aor");
            sdd = sdd || ContainsCurrencyWord(text, "sdd");
            srg = srg || ContainsCurrencyWord(text, "srg");
            mgf = mgf || ContainsCurrencyWord(text, "mgf");
            afa = afa || ContainsCurrencyWord(text, "afa");
            alk = alk || ContainsCurrencyWord(text, "alk");
            aok = aok || ContainsCurrencyWord(text, "aok");
            yun = yun || ContainsCurrencyWord(text, "yun");
            yur = yur || ContainsCurrencyWord(text, "yur");
            vef = vef || ContainsCurrencyWord(text, "vef");
            if (cad) found.Add("CAD");
            if (aud) found.Add("AUD");
            if (nzd) found.Add("NZD");
            if (inr) found.Add("INR");
            if (egp) found.Add("EGP");
            if (sar) found.Add("SAR");
            if (hkd) found.Add("HKD");
            if (mad) found.Add("MAD");
            if (qar) found.Add("QAR");
            if (sgd) found.Add("SGD");
            if (omr) found.Add("OMR");
            if (kwd) found.Add("KWD");
            if (bhd) found.Add("BHD");
            if (jod) found.Add("JOD");
            if (iqd) found.Add("IQD");
            if (tnd) found.Add("TND");
            if (lyd) found.Add("LYD");
            if (dzd) found.Add("DZD");
            if (yer) found.Add("YER");
            if (lbp) found.Add("LBP");
            if (syp) found.Add("SYP");
            if (twd) found.Add("TWD");
            if (jmd) found.Add("JMD");
            if (lkr) found.Add("LKR");
            if (npr) found.Add("NPR");
            if (idr) found.Add("IDR");
            if (azn) found.Add("AZN");
            if (tmt) found.Add("TMT");
            if (uzs) found.Add("UZS");
            if (kgs) found.Add("KGS");
            if (xaf) found.Add("XAF");
            if (xof) found.Add("XOF");
            if (amd) found.Add("AMD");
            if (sek) found.Add("SEK");
            if (nok) found.Add("NOK");
            if (dkk) found.Add("DKK");
            if (czk) found.Add("CZK");
            if (isk) found.Add("ISK");
            if (cdf) found.Add("CDF");
            if (djf) found.Add("DJF");
            if (kmf) found.Add("KMF");
            if (bif) found.Add("BIF");
            if (rwf) found.Add("RWF");
            if (gnf) found.Add("GNF");
            if (xpf) found.Add("XPF");
            if (mxn) found.Add("MXN");
            if (php) found.Add("PHP");
            if (clp) found.Add("CLP");
            if (cop) found.Add("COP");
            if (ars) found.Add("ARS");
            if (kes) found.Add("KES");
            if (ugx) found.Add("UGX");
            if (tzs) found.Add("TZS");
            if (sos) found.Add("SOS");
            if (ron) found.Add("RON");
            if (mdl) found.Add("MDL");
            if (gel) found.Add("GEL");
            if (allCur) found.Add("ALL");
            if (mkd) found.Add("MKD");
            if (rsd) found.Add("RSD");
            if (byn) found.Add("BYN");
            if (bam) found.Add("BAM");
            if (mga) found.Add("MGA");
            if (mru) found.Add("MRU");
            if (stn) found.Add("STN");
            if (aoa) found.Add("AOA");
            if (mzn) found.Add("MZN");
            if (zmw) found.Add("ZMW");
            if (mwk) found.Add("MWK");
            if (ghs) found.Add("GHS");
            if (ngn) found.Add("NGN");
            if (etb) found.Add("ETB");
            if (gmd) found.Add("GMD");
            if (bwp) found.Add("BWP");
            if (sdg) found.Add("SDG");
            if (ssp) found.Add("SSP");
            if (lsl) found.Add("LSL");
            if (szl) found.Add("SZL");
            if (ern) found.Add("ERN");
            if (cve) found.Add("CVE");
            if (brl) found.Add("BRL");
            if (xcd) found.Add("XCD");
            if (fjd) found.Add("FJD");
            if (ttd) found.Add("TTD");
            if (bbd) found.Add("BBD");
            if (bsd) found.Add("BSD");
            if (bzd) found.Add("BZD");
            if (bnd) found.Add("BND");
            if (kyd) found.Add("KYD");
            if (gyd) found.Add("GYD");
            if (lrd) found.Add("LRD");
            if (nad) found.Add("NAD");
            if (sbd) found.Add("SBD");
            if (srd) found.Add("SRD");
            if (zwg) found.Add("ZWG");
            if (fkp) found.Add("FKP");
            if (gip) found.Add("GIP");
            if (shp) found.Add("SHP");
            if (mur) found.Add("MUR");
            if (scr) found.Add("SCR");
            if (cup) found.Add("CUP");
            if (dop) found.Add("DOP");
            if (uyu) found.Add("UYU");
            if (gtq) found.Add("GTQ");
            if (pen) found.Add("PEN");
            if (bob) found.Add("BOB");
            if (pyg) found.Add("PYG");
            if (crc) found.Add("CRC");
            if (pab) found.Add("PAB");
            if (hnl) found.Add("HNL");
            if (nio) found.Add("NIO");
            if (htg) found.Add("HTG");
            if (awg) found.Add("AWG");
            if (ves) found.Add("VES");
            if (khr) found.Add("KHR");
            if (lak) found.Add("LAK");
            if (mmk) found.Add("MMK");
            if (mnt) found.Add("MNT");
            if (btn) found.Add("BTN");
            if (mvr) found.Add("MVR");
            if (bdt) found.Add("BDT");
            if (mop) found.Add("MOP");
            if (top) found.Add("TOP");
            if (vuv) found.Add("VUV");
            if (wst) found.Add("WST");
            if (ang) found.Add("ANG");
            if (bmd) found.Add("BMD");
            if (xcg) found.Add("XCG");
            if (svc) found.Add("SVC");
            if (ils) found.Add("ILS");
            if (kpw) found.Add("KPW");
            if (pgk) found.Add("PGK");
            if (sle) found.Add("SLE");
            if (sll) found.Add("SLL");
            if (xau) found.Add("XAU");
            if (xag) found.Add("XAG");
            if (trl) found.Add("TRL");
            if (ghc) found.Add("GHC");
            if (dem) found.Add("DEM");
            if (frf) found.Add("FRF");
            if (itl) found.Add("ITL");
            if (veb) found.Add("VEB");
            if (zwl) found.Add("ZWL");
            if (xpt) found.Add("XPT");
            if (xpd) found.Add("XPD");
            if (esp) found.Add("ESP");
            if (nlg) found.Add("NLG");
            if (bef) found.Add("BEF");
            if (ats) found.Add("ATS");
            if (pte) found.Add("PTE");
            if (grd) found.Add("GRD");
            if (hrk) found.Add("HRK");
            if (xdr) found.Add("XDR");
            if (fim) found.Add("FIM");
            if (iep) found.Add("IEP");
            if (luf) found.Add("LUF");
            if (mtl) found.Add("MTL");
            if (cyp) found.Add("CYP");
            if (sit) found.Add("SIT");
            if (skk) found.Add("SKK");
            if (eek) found.Add("EEK");
            if (lvl) found.Add("LVL");
            if (ltl) found.Add("LTL");
            if (sur) found.Add("SUR");
            if (csk) found.Add("CSK");
            if (rol) found.Add("ROL");
            if (bgl) found.Add("BGL");
            if (adf) found.Add("ADF");
            if (adp) found.Add("ADP");
            if (yum) found.Add("YUM");
            if (yud) found.Add("YUD");
            if (rur) found.Add("RUR");
            if (byb) found.Add("BYB");
            if (byr) found.Add("BYR");
            if (tmm) found.Add("TMM");
            if (mzm) found.Add("MZM");
            if (aon) found.Add("AON");
            if (aor) found.Add("AOR");
            if (sdd) found.Add("SDD");
            if (srg) found.Add("SRG");
            if (mgf) found.Add("MGF");
            if (afa) found.Add("AFA");
            if (alk) found.Add("ALK");
            if (aok) found.Add("AOK");
            if (yun) found.Add("YUN");
            if (yur) found.Add("YUR");
            if (vef) found.Add("VEF");
            // Bare دینار/منات/کرون name no country: an ambiguous
            // currency of its own, distinct from every qualified
            // one — guessing KWD/AZN would merge different money,
            // naming none summed it with افغانی. Occurrence
            // counting keeps the bare part of a mixed heading
            // (دینار کویت و دینار = KWD + DINAR) while a repeated
            // qualified phrase stays one currency.
            Func<string[], int> countAny = words =>
                words.Sum(w => CountCurrencyWord(text, w));
            // "Macedonian" qualifies denar, not a dinar
            // occurrence, so it must not cancel a bare dinar
            // beside it (Macedonian denar and dinar = MKD +
            // DINAR); subtract the denar-paired occurrences.
            bool bareDinar = countAny(new[] { "دینار", "dinar" }) >
                countAny(new[]
                {
                    "کویت", "kuwait", "بحرین", "bahrain",
                    "اردن", "jordan", "عراق", "iraq",
                    "تونس", "tunisia", "لیبیا", "libya",
                    "الجزایر", "algeria", "مقدونی",
                    "macedonian", "صربستان", "serbian",
                    "یوگسلاوی", "yugoslav", "سودان",
                    "sudanese"
                }) - Math.Min(
                    countAny(new[] { "مقدونیه", "macedonian" }),
                    CountCurrencyWord(text, "denar"));
            if (bareDinar) found.Add("DINAR");
            bool bareManat = countAny(new[] { "منات", "manat" }) >
                countAny(new[]
                {
                    "آذربایجان", "azerbaijan",
                    "ترکمنستان", "turkmen"
                });
            if (bareManat) found.Add("MANAT");
            // چک inside چکسلواکی would double-count the
            // qualifier, hiding a bare کرون beside it.
            bool bareKrone =
                countAny(new[] { "کرون", "krone", "krona" }) >
                countAny(new[]
                {
                    "سوئد", "swedish", "نروژ", "norwegian",
                    "دانمارک", "danish", "چک", "czech",
                    "ایسلند", "icelandic", "اسلواک", "slovak",
                    "استونی", "estonian", "چکسلواک",
                    "czechoslovak"
                }) - CountCurrencyWord(text, "چکسلواک");
            if (bareKrone) found.Add("KRONE");
            bool barePeso =
                countAny(new[] { "پزو", "peso" }) >
                countAny(new[]
                {
                    "مکزیک", "mexican", "فیلیپین", "philippine",
                    "شیلی", "chilean", "کلمبیا", "colombian",
                    "آرژانتین", "argentine", "کوبا", "cuban",
                    "دومینیکن", "dominican", "اروگوئه",
                    "uruguayan"
                });
            if (barePeso) found.Add("PESO");
            bool bareShilling =
                countAny(new[] { "شیلینگ", "shilling" }) >
                countAny(new[]
                {
                    "کنیا", "kenyan", "اوگاندا", "ugandan",
                    "تانزانیا", "tanzanian", "سومالی", "somali",
                    "اتریش", "austrian"
                });
            if (bareShilling) found.Add("SHILLING");
            bool bareLeu =
                countAny(new[] { "لئو", "leu" }) >
                countAny(new[]
                {
                    "رومانی", "romanian", "مولداو", "moldovan"
                }) + CountCurrencyWord(text, "لئون") +
                oldLeuCount;
            if (bareLeu) found.Add("LEU");
            bool bareKwacha =
                countAny(new[] { "کواچا", "kwacha" }) >
                countAny(new[] { "زامبیا", "zambian",
                                 "مالاوی", "malawian" });
            if (bareKwacha) found.Add("KWACHA");
            // Same mixed-heading rule for the generic words a
            // qualified variant speaks for: دالر کانادا و دالر
            // spans CAD + USD, ریال سعودی و ریال spans SAR +
            // IRR. Generic occurrences beyond the qualifier
            // occurrences are the generic currency itself.
            bool bareDollar =
                countAny(new[] { "دالر", "دلار", "dollar" }) >
                countAny(new[]
                {
                    "کانادا", "canadian", "استرالیا", "australian",
                    "نیوزیلند", "new zealand", "هنگ", "hong kong",
                    "سنگاپور", "singapore", "تایوان", "taiwan",
                    "جامائیکا", "jamaican", "کارائیب",
                    "caribbean", "فیجی", "fijian", "fiji",
                    "ترینیداد", "trinidad", "باربادوس",
                    "barbadian", "barbados", "باهاما",
                    "bahamian", "bahamas", "بلیز", "belize",
                    "برونئی", "brunei", "کیمن", "cayman",
                    "گویانا", "guyanese", "guyana",
                    "لیبریا", "liberian", "liberia",
                    "نامیبیا", "namibian", "namibia",
                    "سلیمان", "solomon",
                    "سورینام", "surinamese", "suriname",
                    "زیمبابوی", "zimbabwe",
                    "برمودا", "bermudian", "bermuda"
                });
            bool bareRupee =
                countAny(new[] { "روپیه", "rupee" }) >
                countAny(new[]
                {
                    "هند", "indian", "سریلانکا", "sri lanka",
                    "نپال", "nepal", "نیپال", "nepalese",
                    "اندونزی", "indonesian",
                    "موریس", "mauritian", "mauritius",
                    "سیشل", "seychellois", "seychelles"
                });
            bool bareRuble =
                countAny(new[] { "روبل", "ruble", "rouble" }) >
                countAny(new[] { "بلاروس", "belarusian",
                                 "شوروی", "soviet",
                                 "قدیم", "old" });
            bool bareDirham =
                countAny(new[] { "درهم", "dirham" }) >
                countAny(new[] { "مراکش", "moroccan" });
            bool barePound =
                CountCurrencyWord(text, "پوند") >
                    countAny(new[] { "مصر", "لبنان", "سوریه",
                                     "سودان", "فالکلند",
                                     "جبل", "سنت هلنا",
                                     "ایرلند", "قبرس" }) ||
                CountCurrencyWord(text, "pound") >
                    countAny(new[] { "egyptian", "lebanese",
                                     "syrian", "sudanese",
                                     "falkland", "gibraltar",
                                     "helena", "irish",
                                     "cyprus", "cypriot" });
            bool bareLira =
                countAny(new[] { "لیره", "lira" }) >
                countAny(new[]
                {
                    "لبنان", "lebanese", "سوریه", "syrian",
                    "ایتالیا", "italian", "مالت", "maltese"
                }) + oldLiraCount;
            bool bareFranc =
                countAny(new[] { "فرانک", "franc" }) >
                countAny(new[]
                {
                    "آفریقا", "african", "کنگو", "congolese",
                    "جیبوتی", "djiboutian", "کومور", "comorian",
                    "قمر", "comoros", "بوروندی", "burundian",
                    "رواندا", "rwandan", "گینه", "guinean",
                    "اقیانوسیه", "cfp", "فرانس", "french",
                    "بلژیک", "belgian", "لوکزامبورگ",
                    "luxembourg", "آندورا", "andorran",
                    "ماداگاسکار", "malagasy"
                });
            bool bareRial =
                CountCurrencyWord(text, "ریال") >
                    countAny(new[] { "سعودی", "عربستان",
                                     "قطر", "عمان",
                                     "یمن", "برزیل" }) ||
                CountCurrencyWord(text, "rial") +
                    CountCurrencyWord(text, "riyal") >
                    countAny(new[] { "saudi", "qatari",
                                     "omani", "oman",
                                     "yemeni", "brazil" });
            // افغانی قدیم is AFA (1000:1), not AFN: the
            // generic word counts only beyond the old
            // phrases; an explicit afn/؋ still names AFN.
            bool bareAfghani =
                countAny(new[] { "افغانی", "afghani" }) >
                oldAfghaniCount;
            add("AFN", bareAfghani
                ? new[] { "افغانی", "afn", "afghani", "؋" }
                : new[] { "afn", "؋" });
            // The generic dollar/rupee/pound word is already spoken
            // for by the qualified variant above; an explicit code
            // or symbol (usd, $, pkr, gbp) still names the generic.
            add("USD", bareDollar
                ? new[] { "دالر", "دلار", "usd", "dollar", "$" }
                : new[] { "usd", "$" });
            add("PKR", bareRupee
                ? new[] { "کلدار", "روپیه", "pkr", "rupee" }
                : new[] { "کلدار", "pkr" });
            add("EUR", new[] { "یورو", "eur", "euro", "€" });
            add("CNY", new[] { "یوان", "رنمینبی", "cny", "yuan",
                "renminbi" });
            add("AED", bareDirham
                ? new[] { "درهم", "aed", "dirham" }
                : new[] { "aed" });
            add("GBP", barePound
                ? new[] { "پوند", "gbp", "pound", "£" }
                : new[] { "gbp", "£" });
            // Regional trade currencies: فرانک/لیره/روبل/تنگه/
            // سومونی/ین/وون named no currency, so their amounts
            // summed with افغانی and rounded to whole units.
            // لیره لبنان/سوریه already spoken for above.
            add("CHF", bareFranc
                ? new[] { "فرانک", "chf", "franc" }
                : new[] { "chf" });
            add("TRY", bareLira
                ? new[] { "لیره", "try", "lira" }
                : new[] { "try" });
            // Generic روبل is Russian only when not already
            // spoken for by بلاروس; an explicit rub still
            // names RUB in a بلاروس heading.
            add("RUB", bareRuble
                ? new[] { "روبل", "rub", "rouble", "ruble" }
                : new[] { "rub" });
            add("KZT", new[] { "تنگه", "kzt", "tenge" });
            add("TJS", new[] { "سومونی", "tjs", "somoni" });
            add("JPY", new[] { "ین", "jpy", "yen" });
            // وون کره شمالی is KPW above; the bare وون/won
            // word is KRW only beyond the شمالی/north
            // occurrences (mixed heading keeps both).
            bool bareWon =
                countAny(new[] { "وون", "won" }) >
                countAny(new[] { "شمالی", "north" });
            add("KRW", bareWon
                ? new[] { "وون", "krw", "won" }
                : new[] { "krw", "کره جنوبی",
                          "south korean" });
            // تومان and ریال are different denominations
            // (1 تومان = 10 ریال), never one currency.
            add("IRT", new[] { "تومان", "toman" });
            // Generic ریال is Iranian only when not already
            // spoken for by سعودی; an explicit ایرانی/irr in a
            // سعودی/ایرانی heading still names IRR.
            add("IRR", bareRial
                ? new[] { "ریال", "rial", "irr" }
                : new[] { "ایران", "iranian", "irr" });
            // Unique-name currencies that named none at all.
            // Word-start matching keeps برند/ارتباط/تلفن out
            // of رند/بات/لف; Latin ends keep brand/level/
            // dongle out of rand/lev/dong.
            add("ZAR", new[] { "رند", "rand", "zar" });
            add("THB", new[] { "بات", "baht", "thb", "฿" });
            add("VND", new[] { "دونگ", "dong", "vnd", "₫" });
            add("MYR", new[] { "رینگیت", "ringgit", "myr" });
            add("UAH", new[] { "گریونا", "hryvnia", "uah", "₴" });
            add("HUF", new[] { "فورینت", "forint", "huf" });
            add("PLN", new[] { "زلوتی", "zloty", "pln", "zł" });
            add("BGN", levCount > oldLevCount
                ? new[] { "لف", "lev", "bgn" }
                : new[] { "bgn" });
            return found.ToArray();
        }

        /// <summary>
        /// Entity-aware money detection: a formula derived from money
        /// fields is money even when its heading names no currency
        /// (باقی‌مانده = {amount_due}-{paid} in a mixed افغانی/دالر sheet
        /// was summed across currencies because the label-only check
        /// missed it). Division BY A FIELD is excluded — a ratio/
        /// percent/per-unit rate derived from money is not itself a
        /// money total — but scaling by a constant ({amount}/2, the
        /// twin of {amount}*0.5) stays money; the old any-"/" rule
        /// summed افغانی+دالر halves in one total. Percent-labelled
        /// fields are excluded too.
        /// True when some "/" divides by a field (or a
        /// parenthesised expression containing one): a rate/ratio,
        /// not scaled money. Constant denominators are scaling.</summary>
        private static bool HasPlaceholderDivision(string formula)
        {
            if (string.IsNullOrEmpty(formula)) return false;
            for (int i = 0; i < formula.Length; i++)
            {
                if (formula[i] != '/') continue;
                int j = i + 1;
                while (j < formula.Length &&
                       (char.IsWhiteSpace(formula[j]) ||
                        formula[j] == '+' || formula[j] == '-')) j++;
                if (j >= formula.Length) return true;
                if (formula[j] == '{') return true;
                if (formula[j] == '(')
                {
                    int depth = 0;
                    for (int k = j; k < formula.Length; k++)
                    {
                        if (formula[k] == '(') depth++;
                        else if (formula[k] == ')' && --depth == 0)
                        {
                            if (formula.Substring(j, k - j + 1)
                                    .Contains("{"))
                                return true;
                            break;
                        }
                    }
                }
            }
            return false;
        }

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
            // An aggregate balance has no Formula text: its money
            // nature rides the same-row base field (opening USD
            // debt - SUMIF payments). Without this the bare-label
            // balance was not money at all: no cent rounding, and
            // totals could sum it across currencies.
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
                (HasPlaceholderDivision(field.Formula) &&
                 !moneyWord && !label.Contains("سهم")))
            {
                visiting.Remove(field.Key);
                return false;
            }
            try
            {
                var deps = Regex.Matches(field.Formula ?? "",
                        @"\{([a-z][a-z0-9_]*)\}")
                    .Cast<Match>().Select(m => m.Groups[1].Value)
                    .ToList();
                if (field.AggregateBaseField != null)
                    deps.Add(field.AggregateBaseField);
                return deps.Distinct().Any(key =>
                    IsMoneyLike(entity, entity.Field(key), visiting));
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

        /// <summary>Currencies named by a computed field's own
        /// heading plus, transitively, its formula/aggregate-base
        /// dependencies (مجموع = {qty}*{نرخ (دالر)} is USD money
        /// even though its own heading is bare).</summary>
        public static string[] DerivedCurrencyCodes(DbEntity entity,
            DbField field)
        {
            var codes = new List<string>();
            if (field == null) return codes.ToArray();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<DbField>();
            queue.Enqueue(field);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (current == null || !seen.Add(current.Key)) continue;
                foreach (string code in
                         CurrenciesNamedInLabel(current.Label))
                    if (!codes.Contains(code)) codes.Add(code);
                if (entity == null) continue;
                var depKeys = new List<string>();
                if (current.Formula != null)
                    foreach (Match m in Regex.Matches(current.Formula,
                                 @"\{([a-z][a-z0-9_]*)\}"))
                        depKeys.Add(m.Groups[1].Value);
                if (current.AggregateBaseField != null)
                    depKeys.Add(current.AggregateBaseField);
                foreach (string depKey in depKeys)
                {
                    var dep = entity.Field(depKey);
                    if (dep != null) queue.Enqueue(dep);
                }
            }
            return codes.ToArray();
        }

        /// <summary>Canonical measurement units named by a field's
        /// own heading plus, transitively, its formula/aggregate-base
        /// dependencies (باقی‌مانده = {kg_in}-{kg_out} is کیلو even
        /// though its own heading is bare). fa/en spellings of one
        /// unit collapse (کیلو/kg).</summary>
        public static string[] DerivedUnitCodes(DbEntity entity,
            DbField field)
        {
            var units = new List<string>();
            if (field == null) return units.ToArray();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<DbField>();
            queue.Enqueue(field);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (current == null || !seen.Add(current.Key)) continue;
                // Own heading is authoritative: عدد شروع میتر
                // (لیتر/کیلو) is litre/kg, not piece — prose unit
                // words in dependency headings must not widen it.
                // Only bare headings inherit from dependencies.
                var ownUnits = MixedUnitsInLabel(current.Label);
                foreach (string unit in ownUnits)
                {
                    string canon = CanonicalDimensionChoice(unit);
                    string code = canon != null &&
                        canon.StartsWith("unit:",
                            StringComparison.Ordinal)
                        ? canon.Substring(5)
                        : unit.ToLowerInvariant();
                    if (!units.Contains(code)) units.Add(code);
                }
                if (ownUnits.Length > 0 || entity == null) continue;
                var depKeys = new List<string>();
                if (current.Formula != null)
                    foreach (Match m in Regex.Matches(current.Formula,
                                 @"\{([a-z][a-z0-9_]*)\}"))
                        depKeys.Add(m.Groups[1].Value);
                if (current.AggregateBaseField != null)
                    depKeys.Add(current.AggregateBaseField);
                foreach (string depKey in depKeys)
                {
                    var dep = entity.Field(depKey);
                    if (dep != null) queue.Enqueue(dep);
                }
            }
            return units.ToArray();
        }

        /// <summary>Summary metric whose label names one currency/
        /// unit while the summed field (or the sumif criteria it is
        /// split by) is another: the total is relabelled, exactly
        /// like a snapshot pull into a wrong-currency heading
        /// (db1637d26). Returns a repair hint, or null.</summary>
        public static string MetricDimensionMismatch(
            DbEntity entity, DbMetric metric)
        {
            if (entity == null || metric == null) return null;
            var target = metric.Aggregate == "sumif"
                ? entity.Field(metric.SumField ?? "")
                : (metric.Aggregate == "sum" ||
                   metric.Aggregate == "average")
                    ? entity.Field(metric.Field ?? "") : null;
            if (target == null) return null;
            var labelCodes = CurrenciesNamedInLabel(metric.Label);
            if (labelCodes.Length == 1)
            {
                var targetCodes =
                    DerivedCurrencyCodes(entity, target);
                if (targetCodes.Length == 1 &&
                    targetCodes[0] != labelCodes[0])
                    return "label names " + labelCodes[0] +
                        " but '" + target.Key + "' is " +
                        targetCodes[0] + " money — the total " +
                        "would be relabelled in the wrong " +
                        "currency. Fix: name " + targetCodes[0] +
                        " in the metric label.";
                if (metric.Aggregate == "sumif")
                {
                    var criteriaCodes = CurrenciesNamedInLabel(
                        metric.Criteria);
                    if (criteriaCodes.Length == 1 &&
                        criteriaCodes[0] != labelCodes[0])
                        return "label names " + labelCodes[0] +
                            " but the sumif criteria selects " +
                            criteriaCodes[0] + " rows — the " +
                            "total would be relabelled in the " +
                            "wrong currency. Fix: label it " +
                            criteriaCodes[0] + ".";
                }
            }
            var labelUnits = MixedUnitsInLabel(metric.Label)
                .Select(u =>
                {
                    string canon = CanonicalDimensionChoice(u);
                    return canon != null && canon.StartsWith(
                        "unit:", StringComparison.Ordinal)
                        ? canon.Substring(5)
                        : u.ToLowerInvariant();
                }).Distinct().ToArray();
            if (labelUnits.Length == 1 &&
                IsQuantityLike(entity, target))
            {
                var targetUnits = DerivedUnitCodes(entity, target);
                if (targetUnits.Length == 1 &&
                    targetUnits[0] != labelUnits[0])
                    return "label names unit " + labelUnits[0] +
                        " but '" + target.Key + "' is in " +
                        targetUnits[0] + " — the total would " +
                        "be relabelled in the wrong unit. Fix: " +
                        "name " + targetUnits[0] +
                        " in the metric label.";
                if (metric.Aggregate == "sumif" &&
                    metric.Criteria != null)
                {
                    string canon = CanonicalDimensionChoice(
                        metric.Criteria.Trim());
                    string criteriaUnit = canon != null &&
                        canon.StartsWith("unit:",
                            StringComparison.Ordinal)
                        ? canon.Substring(5) : null;
                    if (criteriaUnit != null &&
                        criteriaUnit != labelUnits[0])
                        return "label names unit " +
                            labelUnits[0] + " but the sumif " +
                            "criteria selects " + criteriaUnit +
                            " rows. Fix: label it " +
                            criteriaUnit + ".";
                }
            }
            return null;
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
            // Division BY A FIELD is a rate/ratio; division by a
            // constant ({amount}/2, {amount}*{discount}/100) is
            // scaled money and must round like its display, or
            // displayed lines miss the displayed total.
            bool divides = !field.IsAggregate &&
                HasPlaceholderDivision(field.Formula);
            // Currency may live only on an input (نرخ یورو) while
            // the total label is bare مجموع: scan dependencies too.
            var labels = new List<string> { label };
            if (entity != null)
            {
                // Transitive: USD on rate must reach balance two
                // hops away (rate -> subtotal -> balance), or the
                // balance rounds cents away. Aggregate base too.
                var seen = new HashSet<string>(
                    StringComparer.Ordinal) { field.Key };
                var queue = new Queue<DbField>();
                queue.Enqueue(field);
                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    var depKeys = new List<string>();
                    if (current.Formula != null)
                        foreach (Match m in Regex.Matches(
                                     current.Formula,
                                     @"\{([a-z][a-z0-9_]*)\}"))
                            depKeys.Add(m.Groups[1].Value);
                    if (current.AggregateBaseField != null)
                        depKeys.Add(current.AggregateBaseField);
                    foreach (string depKey in depKeys)
                    {
                        if (!seen.Add(depKey)) continue;
                        var dep = entity.Field(depKey);
                        if (dep == null) continue;
                        if (dep.Label != null) labels.Add(dep.Label);
                        queue.Enqueue(dep);
                    }
                }
            }
            string allLabels = string.Join(" ", labels);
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
            // Own heading naming exactly one currency decides the
            // precision: a conversion total must not inherit the
            // SOURCE currency's decimals from its inputs
            // (USD->AFN stored ROUND(...,2) under a whole-AFN
            // display, so displayed lines missed the total).
            bool ownUsd = label.Contains("دالر") ||
                label.Contains("دلار") ||
                label.ToLowerInvariant().Contains("dollar") ||
                label.IndexOf("USD",
                    StringComparison.OrdinalIgnoreCase) >= 0;
            bool ownCents = label.Contains("یورو") ||
                label.Contains("درهم") || label.Contains("پوند") ||
                Regex.IsMatch(label,
                    @"(?i)\b(eur|aed|gbp|euro|dirham|pound)\b");
            // Qualified cents currencies the word lists above miss:
            // روپیه هندی (INR paise) rounded to whole rupees under
            // a 2-decimal display, hiding paise on every line. The
            // one currency vocabulary decides per label (joining
            // labels could marry روپیه in one heading to هند in
            // another). AFN/PKR/IRT/IRR stay whole-unit.
            Func<string, bool> qualifiedCents = text =>
                CurrenciesNamedInLabel(text).Any(code =>
                    code == "INR" || code == "CAD" ||
                    code == "AUD" || code == "NZD" ||
                    code == "EGP" || code == "SAR" ||
                    code == "HKD" || code == "MAD" ||
                    code == "QAR" || code == "SGD" ||
                    code == "CNY" || code == "YER" ||
                    code == "LBP" || code == "SYP" ||
                    code == "TWD" || code == "JMD" ||
                    code == "LKR" || code == "NPR" ||
                    code == "DZD" || code == "CHF" ||
                    code == "TRY" || code == "RUB" ||
                    code == "KZT" || code == "TJS" ||
                    code == "AZN" || code == "TMT" ||
                    code == "UZS" || code == "KGS" ||
                    code == "MANAT" || code == "AMD" ||
                    code == "SEK" || code == "NOK" ||
                    code == "DKK" || code == "CZK" ||
                    code == "KRONE" || code == "CDF" ||
                    code == "MXN" || code == "PHP" ||
                    code == "COP" || code == "ARS" ||
                    code == "PESO" || code == "KES" ||
                    code == "TZS" || code == "SOS" ||
                    code == "SHILLING" || code == "RON" ||
                    code == "MDL" || code == "LEU" ||
                    code == "ZAR" || code == "THB" ||
                    code == "MYR" || code == "IDR" ||
                    code == "UAH" || code == "HUF" ||
                    code == "PLN" || code == "BGN" ||
                    code == "GEL" || code == "ALL" ||
                    code == "MKD" || code == "RSD" ||
                    code == "BYN" || code == "BAM" ||
                    code == "MGA" || code == "MRU" ||
                    code == "STN" || code == "AOA" ||
                    code == "MZN" || code == "ZMW" ||
                    code == "KWACHA" || code == "MWK" ||
                    code == "GHS" || code == "NGN" ||
                    code == "ETB" || code == "GMD" ||
                    code == "BWP" || code == "SDG" ||
                    code == "SSP" || code == "LSL" ||
                    code == "SZL" || code == "ERN" ||
                    code == "CVE" || code == "BRL" ||
                    code == "XCD" || code == "FJD" ||
                    code == "TTD" || code == "BBD" ||
                    code == "BSD" || code == "BZD" ||
                    code == "BND" || code == "KYD" ||
                    code == "GYD" || code == "LRD" ||
                    code == "NAD" || code == "SBD" ||
                    code == "SRD" || code == "ZWG" ||
                    code == "FKP" || code == "GIP" ||
                    code == "SHP" || code == "MUR" ||
                    code == "SCR" || code == "CUP" ||
                    code == "DOP" || code == "UYU" ||
                    code == "GTQ" || code == "PEN" ||
                    code == "BOB" || code == "CRC" ||
                    code == "PAB" || code == "HNL" ||
                    code == "NIO" || code == "HTG" ||
                    code == "AWG" || code == "VES" ||
                    code == "KHR" || code == "LAK" ||
                    code == "MMK" || code == "MNT" ||
                    code == "BTN" || code == "MVR" ||
                    code == "BDT" || code == "MOP" ||
                    code == "TOP" || code == "WST" ||
                    code == "ANG" || code == "BMD" ||
                    code == "XCG" || code == "SVC" ||
                    code == "ILS" || code == "KPW" ||
                    code == "PGK" || code == "SLE" ||
                    code == "SLL" || code == "XAU" ||
                    code == "XAG" || code == "TRL" ||
                    code == "GHC" || code == "DEM" ||
                    code == "FRF" || code == "ITL" ||
                    code == "VEB" || code == "ZWL" ||
                    code == "XPT" || code == "XPD" ||
                    code == "NLG" || code == "ATS" ||
                    code == "HRK" || code == "XDR" ||
                    code == "FIM" || code == "IEP" ||
                    code == "MTL" || code == "CYP" ||
                    code == "SIT" || code == "SKK" ||
                    code == "EEK" || code == "LVL" ||
                    code == "LTL" || code == "SUR" ||
                    code == "CSK" || code == "ADF" ||
                    code == "YUM" || code == "YUD" ||
                    code == "SDD" || code == "RUR" ||
                    code == "BYB" || code == "TMM" ||
                    code == "MZM" || code == "SRG" ||
                    code == "AFA" || code == "ALK" ||
                    code == "AOK" || code == "YUN" ||
                    code == "YUR" || code == "VEF");
            if (qualifiedCents(label)) ownCents = true;
            if (labels.Any(qualifiedCents)) cents = true;
            // 3-decimal currencies keep fils/baisa: rounding
            // them to cents (or whole units, when unrecognised)
            // invented/lost money on every line.
            Func<string, bool> threeDecimal = text =>
                CurrenciesNamedInLabel(text)
                    .Any(IsThreeDecimalCurrency);
            bool ownThree = threeDecimal(label);
            bool anyThree = labels.Any(threeDecimal);
            bool depAfn = allLabels.Contains("افغانی") ||
                allLabels.IndexOf("AFN",
                    StringComparison.OrdinalIgnoreCase) >= 0;
            if (divides)
            {
                // Division keeps full precision (unit rates,
                // percents) EXCEPT a cross-currency conversion:
                // AFN->USD مجموع (دالر) = {amount_afn}/{rate}
                // stored unrounded cents and displayed lines
                // missed the displayed total. PKR->USD (کلدار
                // source, no AFN anywhere) had the same bug:
                // key on source currency != own currency, not
                // on AFN specifically. Same-currency division
                // ({amount_afn}/{qty} unit rate) stays exact.
                var ownCodes = CurrenciesNamedInLabel(label);
                if (ownCodes.Length > 0)
                {
                    var depCodes = labels.Skip(1)
                        .SelectMany(CurrenciesNamedInLabel)
                        .Distinct(StringComparer.Ordinal).ToList();
                    if (depCodes.Any(code =>
                            !ownCodes.Contains(code)))
                        return ownCodes.Any(IsThreeDecimalCurrency)
                            ? 3
                            : afn && ownCodes.Contains("AFN")
                                ? 0
                                : ownCodes.All(
                                    IsWholeUnitCurrency)
                                    ? 0 : 2;
                }
                if ((ownUsd || ownCents) && !afn && depAfn) return 2;
                return null;
            }
            // Own heading decides a conversion target (KWD->AFN
            // stays whole); a bare total derived from KWD inputs
            // inherits their fils.
            if (ownThree || (anyThree && !afn)) return 3;
            if (afn && !ownUsd && !ownCents) return 0;
            if ((ownUsd || ownCents) && !afn) return 2;
            // Inherit currency from dependency labels: a USD-only
            // entity whose total is labelled just «مجموع» rounded
            // cents away (ROUND(...,0)) because only the field's
            // own label was read. {qty}*{rate (دالر)} is a dollar
            // amount. Scan the transitive labels collected above,
            // not just direct formula operands: USD two hops away
            // (rate -> subtotal -> balance) and an aggregate base
            // (opening (دالر) - SUMIF payments, no Formula text)
            // both rounded to whole units when only direct
            // operands were read.
            foreach (string depLabel in labels)
            {
                string operandLabel = Fold(depLabel ?? "");
                if (operandLabel.Contains("افغانی") ||
                    operandLabel.IndexOf("AFN",
                        StringComparison.OrdinalIgnoreCase) >= 0)
                    afn = true;
                if (operandLabel.Contains("دالر") ||
                    operandLabel.Contains("دلار") ||
                    operandLabel.ToLowerInvariant()
                        .Contains("dollar") ||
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
            var currencyField = CurrencyField(entity);
            if (currencyField != null)
                // Mixed sheet offering a 3-decimal currency:
                // cents rounding cut its fils on every row.
                return currencyField.Choices != null &&
                    currencyField.Choices
                        .SelectMany(CurrenciesNamedInLabel)
                        .Any(IsThreeDecimalCurrency) ? 3 : 2;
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
                double.IsInfinity(value)) return value;
            // G15 snap destroys integers past 15 significant
            // digits (1000000000000001 AFN read back as 1E+15);
            // at that magnitude the double spacing already
            // exceeds the rounding unit, so round directly.
            if (Math.Abs(value) >= 1e15)
                return Math.Round(value, decimals.Value,
                    MidpointRounding.AwayFromZero);
            try
            {
                decimal snapped = decimal.Parse(
                    value.ToString("G15",
                        System.Globalization.CultureInfo
                            .InvariantCulture),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo
                        .InvariantCulture);
                return (double)Math.Round(snapped, decimals.Value,
                    MidpointRounding.AwayFromZero);
            }
            catch (OverflowException)
            {
                return Math.Round(value, decimals.Value,
                    MidpointRounding.AwayFromZero);
            }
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

        /// <summary>A mistyped key was silently ignored ("totla"
        /// lost the total, "choice" lost the drop-down so لغو rows
        /// entered totals, "capactiy" lost the capacity). Unknown
        /// keys at every spec level are a repair hint naming the
        /// key and the known vocabulary.</summary>
        private static void CheckUnknownKeys(JObject obj, string at,
            List<string> errors, params string[] known)
        {
            if (obj == null) return;
            foreach (var prop in obj.Properties())
            {
                if (known.Contains(prop.Name)) continue;
                string suggestion = known.FirstOrDefault(k =>
                    string.Equals(k, prop.Name,
                        StringComparison.OrdinalIgnoreCase) ||
                    NormalizeKey(k) == NormalizeKey(prop.Name));
                errors.Add(at + ": unknown key \"" + Short(prop.Name) +
                    "\" (it would be ignored)." +
                    (suggestion != null
                        ? " Fix: did you mean \"" + suggestion + "\"?"
                        : " Fix: use one of: " +
                          string.Join(", ", known) + "."));
            }
        }

        public static DatabaseSpec Parse(JObject root, List<string> errors)
        {
            if (errors == null) errors = new List<string>();
            if (root == null)
            {
                errors.Add("spec is empty. Fix: send {\"spec\":{...}} or {\"template\":\"school\"}.");
                return null;
            }
            CheckUnknownKeys(root, "spec", errors,
                "kind", "title", "language", "rtl", "capacity",
                "sampleData", "entities", "compose", "primitives",
                "summary");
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
                CheckUnknownKeys(summary, "summary", errors,
                    "sheet", "title", "metrics");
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
                        CheckUnknownKeys(m, "summary.metrics", errors,
                            "label", "entity", "field", "sumField",
                            "criteria", "aggregate");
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
            // Align with LanguageTag: prs/per/farsi (+ variants) are
            // Persian in the UI; rejecting them here split the surfaces.
            if (Localization.LanguageTag.IsPersian(v) ||
                v == "دری" || v == "فارسی")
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
            CheckUnknownKeys(obj, at, errors,
                "key", "sheet", "title", "primitive", "fields", "rows");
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
        private static bool IsDigitLike(char c)
        {
            return (c >= '0' && c <= '9') ||
                   (c >= '\u06F0' && c <= '\u06F9') ||
                   (c >= '\u0660' && c <= '\u0669') ||
                   (c >= '\uFF10' && c <= '\uFF19');
        }

        private static string NormalizeFormula(string formula)
        {
            if (string.IsNullOrWhiteSpace(formula)) return formula;
            string f = formula.Trim();
            if (f.StartsWith("=", StringComparison.Ordinal))
                f = f.Substring(1).Trim();
            var sb = new System.Text.StringBuilder(f.Length);
            bool inPlaceholder = false;
            var placeholder = new System.Text.StringBuilder();
            for (int i = 0; i < f.Length; i++)
            {
                char c = f[i];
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
                // Afghan typing: Arabic decimal separator
                // (٥٫٥ = 5.5), thousands separator (١٬٠٠٠ =
                // 1000, dropped), fullwidth digits/operators
                // pasted from other keyboards.
                else if (c == '\u066B') sb.Append('.');
                else if (c == '\u066C') { }
                else if (c >= '\uFF10' && c <= '\uFF19')
                    sb.Append((char)('0' + (c - '\uFF10')));
                else if (c == '\uFF0B') sb.Append('+');
                else if (c == '\uFF0D') sb.Append('-');
                else if (c == '\uFF0A') sb.Append('*');
                else if (c == '\uFF0F') sb.Append('/');
                else if (c == '\uFF08') sb.Append('(');
                else if (c == '\uFF09') sb.Append(')');
                else if (c == '\uFF0E') sb.Append('.');
                // Percent postfix as typed (5%, ۵٪, ５％): /100
                // binds like Excel's % in every position
                // ({a}+5% = a+0.05, ({a}+{b})% scales the sum).
                else if (c == '%' || c == '\u066A' || c == '\uFF05')
                    sb.Append("/100");
                // Thousands comma between digits (1,000) is the
                // same literal; a comma anywhere else stays for
                // the grammar error.
                else if (c == ',' && i > 0 && i + 1 < f.Length &&
                         IsDigitLike(f[i - 1]) && IsDigitLike(f[i + 1]))
                { }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static DbField ParseField(JObject obj, string at, List<string> errors, bool persian)
        {
            var field = new DbField();
            if (obj == null) { errors.Add(at + " must be an object."); return field; }
            CheckUnknownKeys(obj, at, errors,
                "key", "label", "type", "required", "total",
                "optionalZero", "unique", "formula", "choices",
                "lookup", "autoFrom", "snapshotFrom", "aggregate");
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
                CheckUnknownKeys(lookup, at + ".lookup", errors,
                    "entity", "field");
                field.LookupEntity = NormKey(Str(lookup, "entity", null, errors, at + ".lookup.entity"));
                field.LookupField = NormKey(Str(lookup, "field", null, errors, at + ".lookup.field"));
            }
            var autoFrom = obj["autoFrom"] as JObject;
            if (obj["autoFrom"] != null && obj["autoFrom"].Type != JTokenType.Null && autoFrom == null)
                errors.Add(at + ".autoFrom must be an object {\"entity\":\"...\",\"matchField\":\"...\",\"valueField\":\"...\"}; it was not applied.");
            if (autoFrom != null)
            {
                CheckUnknownKeys(autoFrom, at + ".autoFrom", errors,
                    "entity", "matchField", "valueField",
                    "alsoMatchField", "alsoSelfField",
                    "also2MatchField", "also2SelfField");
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
                CheckUnknownKeys(snapshotFrom, at + ".snapshotFrom",
                    errors, "entity", "matchField", "valueField",
                    "alsoMatchField", "alsoSelfField",
                    "also2MatchField", "also2SelfField", "currentLabel");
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
                CheckUnknownKeys(aggregate, at + ".aggregate", errors,
                    "baseField", "selfMatchField", "terms",
                    // single-term shorthand keys:
                    "entity", "matchField", "valueField", "excludeField",
                    "alsoMatchField", "alsoSelfField",
                    "also2MatchField", "also2SelfField", "sign",
                    "excludeValues", "extraMatches");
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
                        // The single-term shorthand reuses the
                        // aggregate object itself (already checked).
                        if (!object.ReferenceEquals(term, aggregate))
                            CheckUnknownKeys(term,
                                at + ".aggregate.terms", errors,
                                "entity", "matchField", "valueField",
                                "excludeField", "alsoMatchField",
                                "alsoSelfField", "also2MatchField",
                                "also2SelfField", "sign",
                                "excludeValues", "extraMatches");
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
                                if (parsed.ExcludeValues
                                        .Distinct(StringComparer
                                            .OrdinalIgnoreCase).Count() !=
                                    parsed.ExcludeValues.Length)
                                    errors.Add(at + ".aggregate.excludeValues lists a value twice. Fix: keep each excluded status once.");
                                // Oversized/unsafe values blow the
                                // formula-length cap mid-build.
                                if (parsed.ExcludeValues.Any(v =>
                                        v.Length > 255 || HasUnsafeText(v)))
                                    errors.Add(at + ".aggregate.excludeValues values must be plain text of 1-255 characters, none blank.");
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
            var payloads = new List<string>();
            if (field.AggregateTerms != null ||
                !string.IsNullOrWhiteSpace(field.Formula))
                payloads.Add("formula");
            if (field.LookupEntity != null) payloads.Add("lookup");
            if (field.Choices != null && field.Choices.Count > 0)
                payloads.Add("choice");
            string inferred = payloads.Count > 0 ? payloads[0] : null;
            if (!typeGiven && inferred != null)
                field.Type = inferred;
            // Any payload the declared type does not consume would
            // be silently dropped: money+formula built a blank
            // column, number+choices lost the drop-down (and لغو
            // exclusion), formula+choices lost the choices. Only
            // type:"text" used to refuse.
            foreach (string payload in payloads)
                if (payload != field.Type)
                    errors.Add(at + ": type \"" + field.Type +
                        "\" contradicts its " + payload +
                        " payload (choices/formula/lookup/aggregate " +
                        "would be ignored). Fix: set type \"" + payload +
                        "\" or drop the payload.");
            return field;
        }

        /// <summary>True when a total field's per-currency/unit
        /// summary split exists but does not cover every dimension
        /// choice plus the blank-dimension row (cap truncation).</summary>
        private static bool DimensionTruncated(DatabaseSpec spec,
            DbEntity entity, DbField field)
        {
            var currency = AccountingSemantics.CurrencyField(entity);
            var unit = AccountingSemantics.UnitField(entity);
            var dimension = currency != null &&
                            AccountingSemantics.IsMoneyLike(entity, field)
                ? currency
                : unit != null &&
                  AccountingSemantics.IsQuantityLike(entity, field)
                    ? unit : null;
            if (dimension == null || dimension.Choices == null)
                return false;
            int present = spec.Summary.Metrics.Count(m =>
                m.Entity == entity.Key && m.SumField == field.Key &&
                m.Field == dimension.Key);
            return present < dimension.Choices.Count + 1 &&
                   (present > 0 ||
                    dimension.Choices.Count + 1 > MaxMetrics);
        }

        /// <summary>Deterministic defaults so the model may omit boilerplate.</summary>
        /// <summary>Canonical stored spellings before validation and
        /// summary generation: currency/unit synonym choices collapse
        /// to the first spelling (افغانی/AFN/دالر split totals per
        /// spelling), Arabic-fold choice values take the drop-down
        /// spelling (كابل stored beside کابل never matched), and
        /// phone rows store the one spaced shape (0700 123 456,
        /// as the parser stores them) however they were typed —
        /// compact here made programmatic COUNTIF criteria
        /// (spaced) miss the stored cell.</summary>
        // Internal: DatabaseCompiler.Compile runs this (and
        // CanonicalizeMetricCriteria) for programmatic specs,
        // which bypass the parser's Normalize (db0137d27).
        internal static void CanonicalizeStoredValues(
            DatabaseSpec spec)
        {
            if (spec == null || spec.Entities == null) return;
            foreach (var entity in spec.Entities)
            {
                if (entity == null || entity.Fields == null ||
                    entity.Rows == null) continue;
                foreach (var field in entity.Fields)
                {
                    if (field == null) continue;
                    if (spec.EffectiveType(field) == "phone")
                    {
                        foreach (var row in entity.Rows)
                        {
                            var token = row[field.Key];
                            if (token == null ||
                                token.Type != JTokenType.String) continue;
                            string canonical =
                                AfghanReference.CanonicalPhone((string)token);
                            if (canonical != null)
                                row[field.Key] =
                                    CanonicalPhone(canonical);
                        }
                        continue;
                    }
                    if (field.Type != "choice" || field.Choices == null)
                        continue;
                    int listedChoices = field.Choices.Count;
                    var keptByCanonical =
                        new Dictionary<string, string>(StringComparer.Ordinal);
                    var remap = new Dictionary<string, string>(
                        StringComparer.OrdinalIgnoreCase);
                    var choices = new List<string>();
                    foreach (string rawChoice in field.Choices)
                    {
                        // Padded choice ("افغانی ") stored verbatim
                        // while auto-summary criteria trimmed:
                        // SUMIFS criteria are space-significant,
                        // so the گزارش totalled zero forever.
                        // One trimmed spelling everywhere; rows
                        // and metrics remap through the fold below.
                        string choice = (rawChoice ?? "").Trim();
                        if (rawChoice != choice)
                            remap[rawChoice] = choice;
                        // Arabic-fold duplicate (كابل beside کابل) is
                        // one drop-down entry, not two.
                        string foldedChoice =
                            AccountingSemantics.FoldFa(choice).Trim();
                        string foldKept = choices.FirstOrDefault(c =>
                            string.Equals(
                                AccountingSemantics.FoldFa(c).Trim(),
                                foldedChoice,
                                StringComparison.OrdinalIgnoreCase));
                        // Exact duplicates stay for validation to
                        // reject; only fold/synonym spellings merge.
                        if (foldKept != null && foldKept != choice)
                        {
                            remap[choice] = foldKept;
                            continue;
                        }
                        string canonical =
                            AccountingSemantics.CanonicalDimensionChoice(choice);
                        string kept;
                        if (canonical != null &&
                            keptByCanonical.TryGetValue(canonical, out kept))
                        {
                            remap[choice] = kept;
                            continue;
                        }
                        if (canonical != null)
                            keptByCanonical[canonical] = choice;
                        choices.Add(choice);
                    }
                    field.Choices = choices;
                    // Synonym-only list (افغانی/AFN) collapsed to
                    // one entry: record the kept spelling so the
                    // 2-choice minimum exempts exactly this field
                    // (see DbField.ChoicesCollapsedTo). Without it
                    // validation refused the very spec the collapse
                    // exists to repair.
                    if (listedChoices >= 2 && choices.Count == 1)
                        field.ChoicesCollapsedTo = choices[0];
                    foreach (var row in entity.Rows)
                    {
                        var token = row[field.Key];
                        if (token == null ||
                            token.Type != JTokenType.String) continue;
                        string value = (string)token;
                        string mapped;
                        if (remap.TryGetValue(value, out mapped))
                        {
                            row[field.Key] = mapped;
                            continue;
                        }
                        // A synonym the choices never listed (rows
                        // typed AFN, choices افغانی/دالر) belongs to
                        // the kept spelling of its currency/unit.
                        string canonical =
                            AccountingSemantics.CanonicalDimensionChoice(value);
                        if (canonical != null &&
                            keptByCanonical.TryGetValue(canonical, out mapped))
                        {
                            row[field.Key] = mapped;
                            continue;
                        }
                        // Arabic-keyboard fold of a listed choice.
                        // Spaces removed: FoldFa turns ZWNJ into
                        // space, so سر‌پل never matched سرپل.
                        string folded =
                            AccountingSemantics.FoldFa(value)
                                .Replace(" ", "").Trim();
                        string match = choices.FirstOrDefault(c =>
                            string.Equals(
                                AccountingSemantics.FoldFa(c)
                                    .Replace(" ", "").Trim(), folded,
                                StringComparison.OrdinalIgnoreCase));
                        if (match != null && match != value)
                            row[field.Key] = match;
                    }
                    if (spec.Summary != null &&
                        spec.Summary.Metrics != null)
                        foreach (var metric in spec.Summary.Metrics)
                        {
                            if (metric == null ||
                                metric.Entity != entity.Key ||
                                metric.Field != field.Key ||
                                metric.Criteria == null) continue;
                            string mapped;
                            if (remap.TryGetValue(metric.Criteria, out mapped))
                                metric.Criteria = mapped;
                        }
                }
            }
        }

        /// <summary>One canonical spelling for summary criteria
        /// (trim, phone, Jalali/Gregorian date, localized numeric),
        /// shared by parser Normalize and programmatic Compile.</summary>
        internal static void CanonicalizeMetricCriteria(
            DatabaseSpec spec)
        {
            if (spec == null || spec.Summary == null ||
                spec.Summary.Metrics == null) return;
            // Numeric-field criteria typed localized ("۵",
            // "۱۲٬۵۰۰", "12,500") passed dead-criteria validation
            // but compiled a criteria Excel/evaluator read as 0:
            // normalize to invariant once, here.
            foreach (var metric in spec.Summary.Metrics)
            {
                if (metric == null || metric.CriteriaBlank ||
                    string.IsNullOrWhiteSpace(metric.Criteria)) continue;
                // Padded criteria (" حاضر ") validated and mirrored
                // trimmed but compiled raw into COUNTIF/SUMIFS, whose
                // text criteria are space-significant: the گزارش
                // counted zero forever. One form everywhere.
                metric.Criteria = metric.Criteria.Trim();
                var metricEntity = spec.Entity(metric.Entity ?? "");
                var metricField = metricEntity == null ? null
                    : metricEntity.Field(metric.Field ?? "");
                if (metricField == null) continue;
                // Date criteria typed like sample dates
                // ("1403/7/15", "۱۴۰۳/۰۷/۱۵", "2024/1/1",
                // "۲۰۲۴-۰۱-۰۲") never matched the canonical
                // stored cell / DATE() serial form: canonicalise
                // exactly as the cells are stored. Anything
                // unparseable stays and validation refuses it as
                // a dead criteria instead of a verified zero.
                if (spec.EffectiveType(metricField) == "phone")
                {
                    // Stored phones are canonical spaced
                    // 0700 123 456; criteria typed +93…/compact
                    // compared verbatim and shipped a verified
                    // zero.
                    string canonicalPhone =
                        AfghanReference.CanonicalPhone(
                            metric.Criteria);
                    if (canonicalPhone != null)
                        metric.Criteria =
                            CanonicalPhone(canonicalPhone);
                    continue;
                }
                if (spec.EffectiveType(metricField) == "jalali-date")
                {
                    int jy, jm, jd;
                    if (JalaliCalendar.TryParse(
                            metric.Criteria.Trim(), out jy, out jm, out jd))
                        metric.Criteria =
                            JalaliCalendar.Format(jy, jm, jd);
                    continue;
                }
                if (metricField.Type == "date")
                {
                    string shaped = JalaliCalendar.NormalizeDigits(
                            metric.Criteria.Trim())
                        .Replace('/', '-').Replace('.', '-');
                    DateTime day;
                    if (DateTime.TryParseExact(shaped,
                            new[] { "yyyy-MM-dd", "yyyy-M-d" },
                            System.Globalization.CultureInfo
                                .InvariantCulture,
                            System.Globalization.DateTimeStyles.None,
                            out day))
                        metric.Criteria = day.ToString("yyyy-MM-dd",
                            System.Globalization.CultureInfo
                                .InvariantCulture);
                    continue;
                }
                if (!metricField.IsNumeric) continue;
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

        private static void Normalize(DatabaseSpec spec)
        {
            CanonicalizeStoredValues(spec);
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
            // stayed blank while the catalogue showed 500. Jalali
            // sample dates canonicalise here too, for the same
            // reason: a sale typed ۱۴۰۳/۷/۱۵ never matched the
            // catalogue's 1403/07/15 on a snapshot also dimension,
            // so the rate stayed blank while both stored cells
            // (canonicalised later) showed the same day.
            foreach (var entity in spec.Entities)
                foreach (var row in entity.Rows)
                    foreach (var field in entity.Fields)
                    {
                        if (field.Type == "jalali-date")
                        {
                            var dateToken = row[field.Key];
                            int jy, jm, jd;
                            if (dateToken != null &&
                                dateToken.Type == JTokenType.String &&
                                JalaliCalendar.TryParse(
                                    (string)dateToken, out jy, out jm, out jd))
                                row[field.Key] =
                                    JalaliCalendar.Format(jy, jm, jd);
                            continue;
                        }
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
                        // Canonical Jalali sample text, matching
                        // the stored cell: the summary mirror
                        // compared the raw token ("۱۴۰۳/۷/۱۵")
                        // against canonical criteria and expected
                        // 0 where Excel counted the row.
                        if (field.Type == "jalali-date")
                        {
                            var dateToken = row[field.Key];
                            int jy, jm, jd;
                            if (dateToken != null &&
                                dateToken.Type == JTokenType.String &&
                                JalaliCalendar.TryParse(
                                    (string)dateToken, out jy, out jm, out jd))
                                row[field.Key] =
                                    JalaliCalendar.Format(jy, jm, jd);
                            continue;
                        }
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
            // Auto metrics stop at MaxMetrics; that used to be
            // silent, so the گزارش simply lacked totals the model
            // asked for. If the cap is reached and some entity count
            // or total field has no metric — or a per-currency/unit
            // split is truncated mid-dimension (45 units: the last
            // units vanished while qty still had metrics) — say so.
            if (spec.Entities.Any(entity =>
                    entity.Fields.Any(field =>
                        field.Total && field.IsNumeric &&
                        DimensionTruncated(spec, entity, field))) ||
                spec.Summary.Metrics.Count >= MaxMetrics &&
                spec.Entities.Any(entity =>
                    !spec.Summary.Metrics.Any(m =>
                        m.Entity == entity.Key &&
                        m.Aggregate == "count") ||
                    entity.Fields.Any(field =>
                        field.Total && field.IsNumeric &&
                        (!spec.Summary.Metrics.Any(m =>
                            m.Entity == entity.Key &&
                            (m.SumField == field.Key ||
                             (m.Aggregate == "sum" &&
                              m.Field == field.Key))) ||
                         DimensionTruncated(spec, entity, field)))))
                spec.Warnings.Add(spec.IsPersian
                    ? "خلاصه به سقف " + MaxMetrics + " شاخص رسیده است؛ بعضی مجموع‌ها شاخص خلاصه ندارند."
                    : "Summary reached the " + MaxMetrics + "-metric cap; some totals have no summary metric.");
            if (string.IsNullOrWhiteSpace(spec.Summary.Sheet))
                spec.Summary.Sheet = spec.IsPersian ? "گزارش" : "Summary";
            if (string.IsNullOrWhiteSpace(spec.Summary.Title))
                spec.Summary.Title = spec.IsPersian ? "گزارش کلی" : "Summary";
            CanonicalizeMetricCriteria(spec);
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

        /// <summary>True when a field's value is (transitively)
        /// the id row-number sequence: the id field itself, a
        /// formula referencing it through other formulas, or an
        /// aggregate based on it. Summing/averaging that over the
        /// whole capacity is never a real total.</summary>
        internal static bool DerivesFromId(DbEntity entity,
            DbField field, HashSet<string> visiting)
        {
            if (entity == null || field == null) return false;
            if (field.Type == "id") return true;
            if (!visiting.Add(field.Key ?? "")) return false;
            if (field.IsAggregate &&
                DerivesFromId(entity,
                    entity.Field(field.AggregateBaseField ?? ""),
                    visiting))
                return true;
            if (field.Type != "formula" ||
                string.IsNullOrWhiteSpace(field.Formula))
                return false;
            foreach (Match m in PlaceholderRegex.Matches(field.Formula))
                if (DerivesFromId(entity,
                        entity.Field(m.Groups[1].Value), visiting))
                    return true;
            return false;
        }

        // Arabic-keyboard/ZWNJ spellings of one name are
        // one indistinguishable sheet/header/row (كابل
        // beside کابل, مجموع‌کل beside مجموع کل): duplicate
        // checks key on the folded, space-collapsed form,
        // like choice canonicalisation already does.
        private static string FoldedNameKey(string text)
        {
            return string.Join(" ",
                AccountingSemantics.FoldFa(text ?? "")
                    .Split(new[] { ' ' },
                        StringSplitOptions.RemoveEmptyEntries));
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
                    errors.Add(at + ": sheet name \"" + Short(entity.Sheet) + "\" is invalid (1-31 chars, none of : \\ / ? * [ ] |).");
                else if (!sheetNames.Add(FoldedNameKey(entity.Sheet)))
                    errors.Add(at + ": duplicate sheet name \"" + Short(entity.Sheet) + "\". Fix: give each table its own sheet.");
                if (IsReservedSheetName(entity.Sheet))
                    errors.Add(at + ": sheet name \"" + Short(entity.Sheet) + "\" is reserved by Excel. Fix: rename the sheet.");
                // Folded like duplicate sheets: فهرست ها (space)
                // beside OMNIX's فهرست‌ها (ZWNJ) is one
                // indistinguishable pair of sheets.
                if (string.Equals(FoldedNameKey(entity.Sheet),
                        FoldedNameKey(ListsSheetName(spec)),
                        StringComparison.OrdinalIgnoreCase))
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
                    // required/unique guard CF skips computed
                    // columns (filled down, never typed), so
                    // the flag silently did nothing — same
                    // silent-drop class as total on text.
                    if ((field.Required || field.Unique) &&
                        field.IsComputed)
                        errors.Add(fat + ": required/unique on a computed field (" +
                                   field.Type + ") can never fire; the column is " +
                                   "generated. Fix: drop the flag, or guard the " +
                                   "input field it derives from.");
                    // total on the id sequence sums ROW()-4 over the
                    // whole capacity (20100 for an empty table).
                    if (field.Total && field.Type == "id")
                        errors.Add(fat + ": total:true on the id field would sum the row-number sequence over the whole capacity. Fix: drop total (record counts are in the summary).");
                    // total on a non-numeric column was silently
                    // dropped by the compiler (Total && IsNumeric):
                    // no totals row, no repair error.
                    if (field.Total && !field.IsNumeric)
                        errors.Add(fat + ": total:true on a " + field.Type +
                                   " field cannot be summed. Fix: drop total; totals are for number/money/formula fields (record counts are in the summary).");
                    if (field.Total &&
                        AccountingSemantics.IsPercentLike(field))
                        errors.Add(fat + ": total:true on a percent field would sum the percentages (80% + 90% = 170%). Fix: drop total; use a summary average for the mean percent.");
                    // مقدار (لیتر/کیلو) totalled with no unit column:
                    // litres and kilos land in one SUM with nothing
                    // to split by (the label itself mixes units).
                    if (field.Total && field.IsNumeric &&
                        AccountingSemantics.MixedUnitsInLabel(
                            field.Label).Length >= 2 &&
                        AccountingSemantics.UnitField(entity) == null)
                        errors.Add(fat + ": label \"" + field.Label +
                                   "\" mixes units (" +
                                   string.Join("/",
                                       AccountingSemantics
                                           .MixedUnitsInLabel(field.Label)) +
                                   ") but '" + entity.Key +
                                   "' has no unit column to split the total by — one SUM would add them together. Fix: add a unit choice field (واحد) so totals split per unit, or label the single unit this column holds.");
                    // Transitive: seq={id}*1, doubled={seq}*2 with
                    // total:true summed the row-number sequence
                    // just like the direct {id} spelling.
                    if (field.Total && field.Type == "formula" &&
                        DerivesFromId(entity, field,
                            new HashSet<string>()))
                        errors.Add(fat + ": total:true on a formula over {id} sums the row-number sequence over the whole capacity. Fix: drop total (record counts are in the summary).");
                    if (!Types.Contains(field.Type))
                        errors.Add(fat + ": unknown type \"" + field.Type + "\". Fix: use one of " + string.Join(", ", Types) + ".");
                    if (field.Type == "id" && ++idCount > 1)
                        errors.Add(fat + ": only one id field per entity.");
                    if (field.Type == "choice" && (field.Choices == null || (field.Choices.Count < 2 && !field.ChoicesCollapsedToOne) || field.Choices.Count > 60))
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
                    // The one currency vocabulary decides: a
                    // heading naming a choice by code/symbol
                    // (AFN/EUR, €, AED) names it, not only the
                    // three hard-coded AFN/USD/PKR spellings.
                    var labelCodes =
                        AccountingSemantics.CurrenciesNamedInLabel(label);
                    var named = currencyField.Choices.Where(c =>
                        label.Contains(FoldKey(c)) ||
                        AccountingSemantics.CurrenciesNamedInLabel(c)
                            .Any(code => labelCodes.Contains(code)))
                        .ToList();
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
                            else if (field.Type == "text" &&
                                     (target.Field(field.AutoFromValueField).IsNumeric ||
                                      target.Field(field.AutoFromValueField).Type == "date"))
                                // Mirror of the numeric-pull rule:
                                // INDEX returns the typed number/
                                // serial, so text summary criteria
                                // ("500") never match the pulled
                                // cell and count a verified zero.
                                errors.Add(fat + ": autoFrom valueField \"" + field.AutoFromValueField + "\" is numeric/date in '" + target.Key + "' but this field is text — the pull stores a number, not text, and text criteria never match it. Fix: make this field number/money, or pull a text field.");
                            else if (field.IsNumeric &&
                                     !target.Field(field.AutoFromValueField).IsNumeric)
                                // match/value swapped (valueField=name):
                                // INDEX pulled text into the money column
                                // and every total silently summed zero.
                                errors.Add(fat + ": autoFrom valueField \"" + field.AutoFromValueField + "\" is not numeric in '" + target.Key + "' but this field is — the pull would put text in a numeric column and totals would sum zero. Fix: point valueField at the numeric price/amount field (e.g. sell_price).");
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
                                 term.ValueField == field.Key ||
                                 term.MatchField == field.Key))
                                // Self-aggregate over a typed movement
                                // column is the cumulative-register shape
                                // (مانده رخصتی per employee, تحویلخانه
                                // موجودی per جنس). Summing an acyclic
                                // computed column of the same sheet is
                                // equally non-circular (balance over
                                // balance over a typed amount: each level
                                // reads only the level below, expanding
                                // range included); the computed-cycle
                                // graph below refuses real cycles. What
                                // stays circular is matching/summing the
                                // aggregate field itself.
                                errors.Add(fat + ": aggregate cannot match or sum its own field (circular). Fix: match on the key field and sum a typed or acyclic derived field.");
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
                            // Summing a money field of a mixed افغانی/دالر
                            // movement sheet adds currencies together
                            // into one derived balance — unless the
                            // currency dimension itself is matched
                            // (alsoMatch/also2Match on the واحد پول
                            // field), which is the legitimate
                            // per-currency aggregate.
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
                        // Cross-sheet currencies: the mixed-sheet
                        // reject above cannot see an AFN opening
                        // balance minus USD payments from a
                        // single-currency sheet — a plain SUMIFS
                        // aggregate has no rate, so two distinct
                        // single-currency headings among own label,
                        // base and term value fields would silently
                        // add currencies together.
                        var aggregateCodes = new List<string>();
                        Action<DbField> collectCode = f =>
                        {
                            if (f == null) return;
                            var codes = AccountingSemantics
                                .CurrenciesNamedInLabel(f.Label);
                            if (codes.Length == 1 &&
                                !aggregateCodes.Contains(codes[0]))
                                aggregateCodes.Add(codes[0]);
                        };
                        collectCode(field);
                        collectCode(entity.Field(
                            field.AggregateBaseField ?? ""));
                        foreach (var term in field.AggregateTerms)
                        {
                            var termTarget = spec.Entity(term.Entity ?? "");
                            if (termTarget != null && term.ValueField != null)
                                collectCode(termTarget.Field(
                                    term.ValueField));
                        }
                        if (aggregateCodes.Count > 1)
                            errors.Add(fat + ": aggregate mixes currencies (" +
                                       string.Join("/", aggregateCodes) +
                                       ") across its base/terms — one derived " +
                                       "total would add currencies together. Fix: " +
                                       "one aggregate field per currency over " +
                                       "single-currency movement sheets.");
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
                                if (dep != null && dep.IsComputed)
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
                else if (sheetNames.Contains(FoldedNameKey(spec.Summary.Sheet)))
                    errors.Add("summary.sheet \"" + Short(spec.Summary.Sheet) + "\" collides with an entity sheet. Fix: rename one.");
                if (IsReservedSheetName(spec.Summary.Sheet) ||
                    string.Equals(FoldedNameKey(spec.Summary.Sheet),
                        FoldedNameKey(ListsSheetName(spec)),
                        StringComparison.OrdinalIgnoreCase))
                    errors.Add("summary.sheet \"" + Short(spec.Summary.Sheet) + "\" is reserved or collides with the " +
                               "reference-lists sheet. Fix: rename the summary sheet.");
                if ((spec.Summary.Title ?? "").Length > 120 || HasUnsafeText(spec.Summary.Title) ||
                    FormulaLikeText(spec.Summary.Title))
                    errors.Add("summary.title must be plain text of at most 120 characters.");
                var metricLabels = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var metric in spec.Summary.Metrics)
                {
                    // Two metrics, one label: two
                    // indistinguishable گزارش rows (field
                    // labels already refuse duplicates).
                    if (!string.IsNullOrWhiteSpace(metric.Label) &&
                        !metricLabels.Add(FoldedNameKey(metric.Label)))
                        errors.Add("summary metric \"" +
                            Short(metric.Label) +
                            "\": duplicate summary metric label. Fix: give each metric its own label.");
                    if (string.IsNullOrWhiteSpace(metric.Label) || metric.Label.Length > 120 ||
                        HasUnsafeText(metric.Label) ||
                        FormulaLikeText(metric.Label))
                        errors.Add("summary metric label must be plain text of 1-120 characters.");
                    // The label lands as a summary-sheet cell:
                    // formula-looking text is refused by the
                    // table builder after entity sheets exist.
                    if ((metric.Label ?? "").TrimStart().StartsWith("=",
                            StringComparison.Ordinal))
                        errors.Add("summary metric label must not start with '=' (it would be read as a formula). Fix: write the label without the '='.");
                    if ((metric.Criteria ?? "").Length > 200 || HasUnsafeText(metric.Criteria))
                        errors.Add("summary metric \"" + Short(metric.Label) +
                                   "\": criteria must be plain text of at most 200 characters.");
                    // Escaping doubles ~*? past Excel's 255
                    // criteria limit is fine: FormulaCatalog
                    // routes such literals to the chunked
                    // SUMPRODUCT twin instead of *IF(S).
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
                        else if (spec.EffectiveType(criteriaField) ==
                                 "jalali-date")
                        {
                            int jy, jm, jd;
                            if (!JalaliCalendar.TryParse(criteria,
                                    out jy, out jm, out jd))
                                errors.Add("summary metric \"" +
                                           metric.Label +
                                           "\": criteria \"" + criteria +
                                           "\" is not a Jalali date but '" +
                                           criteriaField.Key +
                                           "' is a jalali-date column — " +
                                           "it would always count zero. " +
                                           "Fix: use a Jalali date like " +
                                           "\"1403/07/15\".");
                        }
                        else if (spec.EffectiveType(criteriaField) ==
                                 "phone")
                        {
                            if (AfghanReference.CanonicalPhone(
                                    criteria) == null)
                                errors.Add("summary metric \"" +
                                           metric.Label +
                                           "\": criteria \"" + criteria +
                                           "\" is not an Afghan mobile " +
                                           "number but '" +
                                           criteriaField.Key +
                                           "' is a phone column — " +
                                           "it would always count zero. " +
                                           "Fix: use a number like " +
                                           "\"0700123456\".");
                        }
                        else if (criteriaField.Type == "date")
                        {
                            DateTime day;
                            if (!DateTime.TryParseExact(criteria,
                                    "yyyy-MM-dd",
                                    System.Globalization.CultureInfo
                                        .InvariantCulture,
                                    System.Globalization
                                        .DateTimeStyles.None, out day) ||
                                day < new DateTime(1900, 1, 1))
                                errors.Add("summary metric \"" +
                                           metric.Label +
                                           "\": criteria \"" + criteria +
                                           "\" is not a Gregorian date " +
                                           "on/after 1900-01-01 but '" +
                                           criteriaField.Key +
                                           "' is a date column — it " +
                                           "would always count zero. " +
                                           "Fix: use \"yyyy-MM-dd\".");
                        }
                    }
                    if ((metric.Aggregate == "sum" ||
                         metric.Aggregate == "average") &&
                        entity.Field(metric.Field ?? "") != null &&
                        DerivesFromId(entity,
                            entity.Field(metric.Field),
                            new HashSet<string>()))
                        errors.Add("summary metric \"" + metric.Label + "\": sum/average over the id field (or a formula derived from it) sums the row-number sequence. Fix: use count for record totals.");
                    if (metric.Aggregate == "sumif" &&
                        (entity.Field(metric.SumField ?? "") == null || !entity.Field(metric.SumField).IsNumeric))
                        errors.Add("summary metric \"" + metric.Label + "\": sumif needs a numeric sumField.");
                    if (metric.Aggregate == "sumif" &&
                        entity.Field(metric.SumField ?? "") != null &&
                        (DerivesFromId(entity,
                             entity.Field(metric.SumField),
                             new HashSet<string>()) ||
                         entity.Field(metric.SumField).Type == "id" ||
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
                        if (unitField == null &&
                            AccountingSemantics.MixedUnitsInLabel(
                                entity.Field(metric.SumField).Label)
                                .Length >= 2)
                            errors.Add("summary metric \"" + metric.Label +
                                       "\": '" + metric.SumField +
                                       "' label mixes units and '" +
                                       entity.Key +
                                       "' has no unit column to split by; this sumif would add them together. Fix: add a unit choice field (واحد) and one sumif metric per unit.");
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
                        if (AccountingSemantics.IsPercentLike(
                                entity.Field(metric.SumField)))
                            errors.Add("summary metric \"" + metric.Label + "\": sumif over a percent field adds the percentages together. Fix: sum the underlying counts and divide, or use average.");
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
                        if (metric.Aggregate == "sum" && field != null &&
                            AccountingSemantics.IsPercentLike(field))
                            errors.Add("summary metric \"" + metric.Label + "\": sum over a percent field adds the percentages together (80% + 90% = 170%). Fix: use average for the mean percent.");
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
                        if (field != null && metricUnit == null &&
                            AccountingSemantics.MixedUnitsInLabel(
                                field.Label).Length >= 2)
                            errors.Add("summary metric \"" + metric.Label +
                                       "\": '" + field.Key +
                                       "' label mixes units (" +
                                       string.Join("/",
                                           AccountingSemantics
                                               .MixedUnitsInLabel(field.Label)) +
                                       ") and '" + entity.Key +
                                       "' has no unit column to split by; a plain " +
                                       metric.Aggregate +
                                       " would add them together. Fix: add a unit choice field (واحد) and one sumif metric per unit.");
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
                    string relabel = AccountingSemantics
                        .MetricDimensionMismatch(entity, metric);
                    if (relabel != null)
                        errors.Add("summary metric \"" + metric.Label +
                                   "\": " + relabel);
                }
            }

            // Dependency cycles would make sheet creation order impossible.
            var order = DependencyOrder(spec);
            if (order == null)
                errors.Add("lookup/autoFrom/snapshotFrom references form a cycle. Fix: make one direction a plain text/choice field.");
        }

        // Internal: DatabaseCompiler re-runs this for programmatic
        // specs that bypass the parser (db1407d26).
        internal static void ValidateFormula(DbEntity entity, DbField field, string fat, List<string> errors)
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
            {
                // Significant digits, as the message promises:
                // raw length let 1234567890123456 (16 significant,
                // Excel silently rounds it) through and refused
                // the tiny 0.0000000000000000001 (1 significant).
                string digits = literal.Value.Replace(".", "")
                    .TrimStart('0').TrimEnd('0');
                if (digits.Length > 15)
                {
                    errors.Add(fat + ": numeric literal \"" + Short(literal.Value) +
                               "\" is too large. Fix: use realistic amounts (at most 15 significant digits).");
                    return;
                }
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
            else if (HasConstantZeroDenominator(formula))
                // {fee}/0 (or /(2-2), /({paid}-{paid})) built
                // "successfully": IFERROR blanked every row and the
                // total reported 0. A data-dependent denominator
                // ({fee}/{qty}) may still blank on a zero row.
                errors.Add(fat + ": formula divides by a constant zero " +
                           "denominator, so every row would be blank. Fix: " +
                           "divide by a field or a non-zero number.");
            else
                CheckFormulaDimensions(entity, formula, fat, errors);
        }

        /// <summary>Same-row dimension mixing (db1637d26): an
        /// additive group whose direct operands carry different
        /// currencies/units/percent ({afn}-{usd}, {kg}+{carton},
        /// {fee}-{discount %}) adds unlike quantities in one row.
        /// Only a conversion-labelled/per-unit product operand
        /// ({afn}-{usd}*{rate}) is unjudged; dimensionless/percent
        /// scaling ({usd}*{one}, {usd}*{pct}) preserves the
        /// dimension and is judged (db1707d26).
        /// Nested groups are judged wherever they sit.</summary>
        private static void CheckFormulaDimensions(DbEntity entity,
            string formula, string fat, List<string> errors)
        {
            string conflict = AdditiveDimensionConflict(
                entity, formula);
            if (conflict != null)
                errors.Add(fat + ": formula adds different " +
                    "dimensions together (" + conflict + ") in " +
                    "one row. Fix: one formula per currency/unit, " +
                    "or convert through a rate field " +
                    "({usd}*{rate}).");
        }

        private static string AdditiveDimensionConflict(
            DbEntity entity, string expr)
        {
            var terms = SplitSignedTerms(expr);
            if (terms.Count > 1)
            {
                var dims = terms
                    .Select(t => TermDimension(entity, t.Value))
                    .Where(d => d != null)
                    .Distinct(StringComparer.Ordinal).ToList();
                if (dims.Count > 1)
                    return string.Join(" + ", dims);
            }
            // Judge every parenthesised group, even inside a
            // product: ({afn}-{usd})*{rate} still mixes.
            for (int i = 0; i < expr.Length; i++)
            {
                if (expr[i] != '(') continue;
                int depth = 0, end = -1;
                for (int k = i; k < expr.Length; k++)
                {
                    if (expr[k] == '(') depth++;
                    else if (expr[k] == ')' && --depth == 0)
                    { end = k; break; }
                }
                if (end < 0) break;
                string inner = expr.Substring(i + 1, end - i - 1);
                if (SplitSignedTerms(inner).Count > 1)
                {
                    string conflict = AdditiveDimensionConflict(
                        entity, inner);
                    if (conflict != null) return conflict;
                }
                i = end;
            }
            return null;
        }

        /// <summary>Dimension of one additive operand, or null
        /// when it carries none / is a conversion product.</summary>
        private static string TermDimension(DbEntity entity,
            string term)
        {
            string t = (term ?? "").Trim();
            while (t.Length >= 2 && t[0] == '(' &&
                   t[t.Length - 1] == ')')
            {
                int depth = 0; bool wraps = true;
                for (int i = 0; i < t.Length; i++)
                {
                    if (t[i] == '(') depth++;
                    else if (t[i] == ')' && --depth == 0 &&
                             i < t.Length - 1)
                    { wraps = false; break; }
                }
                if (!wraps || depth != 0) break;
                t = t.Substring(1, t.Length - 2).Trim();
            }
            var subTerms = SplitSignedTerms(t);
            if (subTerms.Count > 1)
            {
                var dims = subTerms
                    .Select(x => TermDimension(entity, x.Value))
                    .Where(d => d != null)
                    .Distinct(StringComparer.Ordinal).ToList();
                return dims.Count == 1 ? dims[0] : null;
            }
            string fieldKey;
            double coefficient;
            if (TryFieldCoefficient(t, out fieldKey,
                    out coefficient))
            {
                var field = entity == null ? null
                    : entity.Field(fieldKey);
                return field == null ? null
                    : FieldDimension(entity, field);
            }
            // Multiplicative algebra (db1707d26): a dimensionless
            // factor ({usd}*{one}, {usd}*{qty}) or percent scaler
            // ({usd}*{pct}) preserves the dimension — only a
            // conversion-labelled dimensionless field
            // ({usd}*{rate}, نرخ تبادله) or an explicit per-unit
            // factor ({carton}*{kg per carton}, فی واحد) changes
            // it and stays unjudged. Same-dimension quotient is a
            // ratio, inverse/squared/compound products are their
            // own dimensions, never plain money/quantity.
            var exponents = new Dictionary<string, int>(
                StringComparer.Ordinal);
            bool sawPercent = false, sawRatio = false;
            bool dividedField = false, numeratorField = false;
            foreach (var factor in SplitFactors(t))
            {
                string body = factor.Value.Trim();
                int sign = factor.Key;
                if (body.Length == 0) return null;
                if (!body.Contains("{"))
                {
                    double constant;
                    if (!TryEvalConstant(body, out constant))
                        return null;
                    continue;
                }
                if (sign < 0) dividedField = true;
                else numeratorField = true;
                string dim = null;
                var single = Regex.Match(body,
                    @"^\{([a-z][a-z0-9_]*)\}$");
                if (single.Success)
                {
                    var field = entity == null ? null
                        : entity.Field(single.Groups[1].Value);
                    if (field == null) return null;
                    if (IsConversionFactor(entity, field))
                        return null;
                    dim = FieldDimension(entity, field);
                }
                else
                {
                    dim = TermDimension(entity, body);
                    if (dim == null && SplitSignedTerms(
                            body.Trim('(', ')')).Count > 1)
                        return null;
                }
                if (dim == null) continue;
                if (dim == "percent") { sawPercent = true; continue; }
                if (dim == "ratio") { sawRatio = true; continue; }
                int existing;
                exponents.TryGetValue(dim, out existing);
                exponents[dim] = existing + sign;
            }
            var live = exponents.Where(p => p.Value != 0)
                .OrderBy(p => p.Key, StringComparer.Ordinal)
                .ToList();
            if (live.Count == 0)
            {
                if (sawRatio || (dividedField && numeratorField))
                    return "ratio";
                return sawPercent ? "percent" : null;
            }
            return string.Join("*", live.Select(p =>
                p.Value == 1 ? p.Key
                : p.Value == -1 ? "1/" + p.Key
                : p.Key + "^" + p.Value));
        }

        private static string FieldDimension(DbEntity entity,
            DbField field)
        {
            if (AccountingSemantics.IsPercentLike(field))
                return "percent";
            // Own heading wins: a converted مجموع (افغانی) over
            // {usd}*{rate} is AFN money, not AFN+USD.
            var codes = AccountingSemantics
                .CurrenciesNamedInLabel(field.Label);
            if (codes.Length == 0)
                codes = AccountingSemantics
                    .DerivedCurrencyCodes(entity, field);
            if (codes.Length > 0)
                return "currency " + string.Join("/",
                    codes.OrderBy(c => c,
                        StringComparer.Ordinal));
            if (AccountingSemantics.IsQuantityLike(entity, field))
            {
                var units = AccountingSemantics
                    .DerivedUnitCodes(entity, field);
                if (units.Length > 0)
                    return "unit " + string.Join("/",
                        units.OrderBy(u => u,
                            StringComparer.Ordinal));
            }
            return null;
        }

        /// <summary>Factor that legitimately changes dimension:
        /// a conversion-labelled dimensionless field (rate /
        /// exchange / نرخ / تبادله, or a currency-pair heading)
        /// or an explicit per-unit factor (فی واحد / per carton).
        /// A plain نرخ (افغانی) money field is AFN dimension, and
        /// فیصدی is percent, not فی-per.</summary>
        private static bool IsConversionFactor(DbEntity entity,
            DbField field)
        {
            string key = field.Key ?? "";
            string label = AccountingSemantics.FoldFa(field.Label);
            string lower = label.ToLowerInvariant();
            bool perUnit = key.Contains("per_") ||
                lower.Contains(" per ") ||
                label.Contains("فی ") || label.Contains("فی‌") ||
                label.Contains("فی/");
            if (perUnit) return true;
            bool conversion = key == "rate" ||
                key.Contains("_rate") || key.Contains("rate_") ||
                key.Contains("exchange") || key.Contains("_fx") ||
                lower.Contains("exchange") ||
                Regex.IsMatch(lower, @"\brate\b") ||
                label.Contains("نرخ") || label.Contains("تبادله") ||
                label.Contains("تبدیل");
            if (!conversion) return false;
            var codes = AccountingSemantics
                .CurrenciesNamedInLabel(field.Label);
            return codes.Length != 1;
        }

        /// <summary>Top-level * / factors with exponent sign
        /// (+1 numerator, -1 denominator).</summary>
        private static List<KeyValuePair<int, string>>
            SplitFactors(string text)
        {
            var parts = new List<KeyValuePair<int, string>>();
            int depth = 0, start = 0, sign = 1;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (depth == 0 && (c == '*' || c == '/'))
                {
                    parts.Add(new KeyValuePair<int, string>(
                        sign, text.Substring(start, i - start)));
                    sign = c == '/' ? -1 : 1;
                    start = i + 1;
                }
            }
            parts.Add(new KeyValuePair<int, string>(
                sign, text.Substring(start)));
            return parts;
        }


        /// <summary>Denominator that is zero for every row: a zero
        /// literal, a constant expression evaluating to zero, or
        /// ({x}-{x}). Field denominators are data-dependent.</summary>
        private static bool HasConstantZeroDenominator(string formula)
        {
            for (int i = 0; i < formula.Length; i++)
            {
                if (formula[i] != '/') continue;
                int j = i + 1;
                while (j < formula.Length &&
                       (char.IsWhiteSpace(formula[j]) ||
                        formula[j] == '+' || formula[j] == '-')) j++;
                if (j >= formula.Length) continue;
                if (formula[j] == '(')
                {
                    int depth = 0, end = -1;
                    for (int k = j; k < formula.Length; k++)
                    {
                        if (formula[k] == '(') depth++;
                        else if (formula[k] == ')' && --depth == 0)
                        { end = k; break; }
                    }
                    if (end < 0) continue;
                    string group = formula.Substring(j, end - j + 1);
                    if (Regex.IsMatch(group,
                            @"^\(\s*\{([a-z][a-z0-9_]*)\}\s*-\s*\{\1\}\s*\)$"))
                        return true;
                    // ({qty}*0), (0*{qty}), ({qty}-{qty}+0): zero
                    // for every row although a field is named.
                    if (IsAlwaysZeroExpr(group)) return true;
                    double value;
                    if (!group.Contains("{") &&
                        TryEvalConstant(group, out value) && value == 0)
                        return true;
                }
                else if (char.IsDigit(formula[j]) || formula[j] == '.')
                {
                    int k = j;
                    while (k < formula.Length &&
                           (char.IsDigit(formula[k]) || formula[k] == '.'))
                        k++;
                    double value;
                    if (double.TryParse(formula.Substring(j, k - j),
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out value) && value == 0)
                        return true;
                }
            }
            return false;
        }

        /// <summary>Expression that is zero for every row even
        /// though it names fields: a *0 factor, a sum/difference
        /// of such terms, or {x}-{x}. Conservative: anything
        /// unrecognised is not always-zero.</summary>
        private static bool IsAlwaysZeroExpr(string text)
        {
            string t = (text ?? "").Trim();
            while (t.Length >= 2 && t[0] == '(' &&
                   t[t.Length - 1] == ')')
            {
                int depth = 0; bool wraps = true;
                for (int i = 0; i < t.Length; i++)
                {
                    if (t[i] == '(') depth++;
                    else if (t[i] == ')' && --depth == 0 &&
                             i < t.Length - 1) { wraps = false; break; }
                }
                if (!wraps || depth != 0) break;
                t = t.Substring(1, t.Length - 2).Trim();
            }
            if (Regex.IsMatch(t,
                    @"^\{([a-z][a-z0-9_]*)\}\s*-\s*\{\1\}" +
                    @"(\s*[+-]\s*0(\.0*)?)*$") ||
                Regex.IsMatch(t,
                    @"^0(\.0*)?\s*[+-]\s*\{([a-z][a-z0-9_]*)\}" +
                    @"\s*-\s*\{\2\}$"))
                return true;
            // 0/{qty}: a zero numerator is zero (or #DIV/0!)
            // on every row, whatever the denominator does.
            var quotient = SplitTopLevel(t, '/');
            if (quotient.Count > 1 &&
                IsAlwaysZeroExpr(quotient[0]))
                return true;
            // Signed-term algebra: constants must cancel and
            // each field's coefficient must cancel, so
            // (2-2+{qty}*0) and ({qty}-{qty}*1) are zero while
            // ({qty}-1) and (2-{qty}) stay data-dependent.
            var signed = SplitSignedTerms(t);
            if (signed.Count > 1)
            {
                double constant = 0;
                var coefficients =
                    new Dictionary<string, double>(
                        StringComparer.Ordinal);
                foreach (var term in signed)
                {
                    string body = term.Value.Trim();
                    double value;
                    if (!body.Contains("{") &&
                        TryEvalConstant(body, out value))
                    {
                        constant += term.Key * value;
                        continue;
                    }
                    if (IsAlwaysZeroExpr(body)) continue;
                    string fieldKey;
                    double coefficient;
                    if (!TryFieldCoefficient(body, out fieldKey,
                            out coefficient))
                        return false;
                    double existing;
                    coefficients.TryGetValue(fieldKey, out existing);
                    coefficients[fieldKey] =
                        existing + term.Key * coefficient;
                }
                return constant == 0 &&
                    coefficients.Values.All(v => v == 0);
            }
            var factors = SplitTopLevel(t, '*');
            if (factors.Count > 1)
                return factors.Any(IsAlwaysZeroExpr);
            double parsed;
            return double.TryParse(t,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out parsed) && parsed == 0;
        }

        /// <summary>Top-level +/- terms with their signs; a
        /// leading sign belongs to the first term.</summary>
        private static List<KeyValuePair<int, string>>
            SplitSignedTerms(string text)
        {
            var parts = new List<KeyValuePair<int, string>>();
            int depth = 0, start = 0, sign = 1;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (depth == 0 && (c == '+' || c == '-'))
                {
                    string body = text.Substring(start, i - start);
                    if (body.Trim().Length > 0)
                        parts.Add(new KeyValuePair<int, string>(
                            sign, body));
                    sign = c == '-' ? -1 : 1;
                    start = i + 1;
                }
            }
            string tail = text.Substring(start);
            if (tail.Trim().Length > 0)
                parts.Add(new KeyValuePair<int, string>(sign, tail));
            return parts;
        }

        /// <summary>{x}, {x}*c, c*{x}, {x}/c as a field with a
        /// constant coefficient; anything else is unrecognised.</summary>
        private static bool TryFieldCoefficient(string term,
            out string fieldKey, out double coefficient)
        {
            fieldKey = null;
            coefficient = 0;
            var match = Regex.Match(term,
                @"^\{([a-z][a-z0-9_]*)\}$");
            if (match.Success)
            {
                fieldKey = match.Groups[1].Value;
                coefficient = 1;
                return true;
            }
            match = Regex.Match(term,
                @"^\{([a-z][a-z0-9_]*)\}\s*\*\s*([0-9]*\.?[0-9]+)$");
            if (!match.Success)
                match = Regex.Match(term,
                    @"^([0-9]*\.?[0-9]+)\s*\*\s*\{([a-z][a-z0-9_]*)\}$");
            if (match.Success)
            {
                bool fieldFirst = term.TrimStart().StartsWith("{",
                    StringComparison.Ordinal);
                fieldKey = match.Groups[fieldFirst ? 1 : 2].Value;
                return double.TryParse(
                    match.Groups[fieldFirst ? 2 : 1].Value,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo
                        .InvariantCulture, out coefficient);
            }
            match = Regex.Match(term,
                @"^\{([a-z][a-z0-9_]*)\}\s*/\s*([0-9]*\.?[0-9]+)$");
            if (match.Success)
            {
                double divisor;
                if (!double.TryParse(match.Groups[2].Value,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo
                            .InvariantCulture, out divisor) ||
                    divisor == 0)
                    return false;
                fieldKey = match.Groups[1].Value;
                coefficient = 1 / divisor;
                return true;
            }
            return false;
        }

        private static List<string> SplitTopLevel(
            string text, params char[] separators)
        {
            var parts = new List<string>();
            int depth = 0, start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (depth == 0 && i > start &&
                         separators.Contains(c))
                {
                    parts.Add(text.Substring(start, i - start));
                    start = i + 1;
                }
            }
            parts.Add(text.Substring(start));
            return parts;
        }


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
                    case 'أ': case 'إ': case 'آ': case 'ٱ': c = 'ا'; break;
                    case 'ـ': continue; // tatweel
                }
                if (c == '\u200C' || c == '\u200B' || c == '\u200D' ||
                    char.IsWhiteSpace(c))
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
            if (spec == null || spec.Entities == null) return result;
            var state = new Dictionary<string, int>(StringComparer.Ordinal); // 1=visiting 2=done
            foreach (var entity in spec.Entities)
                if (!Visit(spec, entity, state, result)) return null;
            return result;
        }

        private static bool Visit(DatabaseSpec spec, DbEntity entity, Dictionary<string, int> state, List<DbEntity> result)
        {
            if (entity == null) return true;
            string key = entity.Key ?? "";
            int mark;
            if (state.TryGetValue(key, out mark)) return mark == 2;
            state[key] = 1;
            foreach (var field in entity.Fields ?? new List<DbField>())
            {
                if (field == null) continue;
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
            state[key] = 2;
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
                   // '|' is legal in an Excel sheet name but
                   // OMNIX's formula safety reads 'a|b'!A1 as a
                   // DDE topic and refuses every cross-sheet
                   // formula to it, so such a spec parsed clean
                   // and died mid-build at apply.
                   name.IndexOfAny(new[] { ':', '\\', '/', '?', '*', '[', ']', '|' }) < 0 &&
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
            if (flat.Length <= 60) return flat;
            // Never split an astral pair: a lone surrogate in
            // the repair hint breaks JSON/COM echo of the error.
            int cut = char.IsHighSurrogate(flat[59]) ? 59 : 60;
            return flat.Substring(0, cut) + "…";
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
            string text = token.Type == JTokenType.String
                ? JalaliCalendar.NormalizeDigits(
                      ((string)token ?? "").Trim()).ToLowerInvariant()
                : null;
            if (text == "true" || text == "yes" || text == "1" || text == "on" || text == "بلی" || text == "بله") return true;
            if (text == "false" || text == "no" || text == "0" || text == "off" || text == "نخیر" || text == "نه") return false;
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float) return (double)token != 0;
            errors.Add(at + " must be true or false."); return fallback;
        }

        private static int Int(JObject obj, string key, int fallback, List<string> errors, string at)
        {
            var token = obj[key];
            // Null means absent, as Bool/Str already read it:
            // capacity:null errored instead of defaulting.
            if (token == null || token.Type == JTokenType.Null)
                return fallback;
            if (token.Type == JTokenType.String || token.Type == JTokenType.Float)
            {
                double parsed;
                string digits = JalaliCalendar.NormalizeDigits(
                    token.ToString()).Trim()
                    .Replace('\u066C', ',');
                // Not NumberStyles.Any: "(200)", "200-"
                // and currency forms are not integers a
                // model meant to send. A string must spell
                // the integer plainly: AllowThousands read
                // decimal-comma "2,00"/"20,0" as 200 and
                // Float read exponent "2e2" as 200. Real
                // thousands groups ("1,000", fa ٬) and a
                // trailing .0 stay legal; a JSON float
                // token is already a number, not a spelling.
                bool spelled = token.Type != JTokenType.String ||
                    System.Text.RegularExpressions.Regex.IsMatch(
                        digits,
                        @"^[+-]?(\d{1,3}(,\d{3})+|\d+)(\.0+)?$");
                if (spelled && double.TryParse(digits,
                        System.Globalization.NumberStyles.Float |
                        System.Globalization.NumberStyles
                            .AllowThousands,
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
