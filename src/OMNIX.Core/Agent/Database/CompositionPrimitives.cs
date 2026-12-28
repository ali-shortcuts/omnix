using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Compositional skill primitives — the "digits" (0-9) of OMNIX.
    ///
    /// Known businesses (تانگ تیل, طلا فروشی, ...) have templates, the way
    /// 32 and 69 are ready-made numbers. But a user may ask for a database
    /// whose name is in NO template. Then the model must not improvise: it
    /// decomposes the request into these reusable primitives (actors,
    /// things, transactions, money, time, status) and composes them, the
    /// way 6 then 9 makes 69. Each primitive carries canonical Dari/English
    /// headings, field types, code-generated formula patterns, validation
    /// choices and its forbidden mistake, so a weak model only picks digits
    /// and code does the arithmetic, ordering and design.
    ///
    /// Pure logic, no Office dependency. The spec parser expands
    /// "primitive" entities and root "compose" lists from this catalogue;
    /// load_skill returns a token-bounded composition slice for unknown
    /// domains. See docs/COMPOSITIONAL-SKILL.md.
    /// </summary>
    public sealed class PrimitiveField
    {
        public string Key;
        public string LabelFa;
        public string LabelEn;
        public string Type = "text";   // DatabaseSpec field types
        public bool Total;
        public bool Required;
        public string Formula;          // {field} placeholders, code-generated
        public string[] ChoicesFa;
        public string[] ChoicesEn;
        public string LookupPrimitive;  // resolve to that primitive's entity
        public string[] LookupPrimitiveAlternatives; // e.g. employee|gov_employee
        public string LookupField;      // field key offered by the lookup
        // نرخ ثابت هر فروش: snapshot the catalogue price of that digit
        // (product.sell_price / buy_price) into this row; code inserts
        // the live نرخ فعلی helper. Downgrades to a typed rate when the
        // catalogue digit was not composed in.
        public string SnapshotPrimitive;
        // Live pull from the catalogue digit (unit helper: sale.unit
        // follows product.unit through the item lookup so quantity
        // totals split per unit instead of summing دانه+کیلو+لیتر).
        // Downgrades to no field when the catalogue digit is absent.
        public string AutoFromPrimitive;
        public string AutoFromMatchField;
        public string AutoFromValueField;
        public string SnapshotMatchField;
        public string SnapshotValueField;
        public string SnapshotCurrentLabelFa;
        public string SnapshotCurrentLabelEn;
        public string AggregateBaseField;
        public string AggregateSelfMatchField;
        public AggregateTerm[] AggregateTerms; // optional derived stock

        public DbField ToDbField(bool persian)
        {
            var field = new DbField
            {
                Key = Key,
                Label = persian ? LabelFa : LabelEn,
                Type = Type,
                Total = Total,
                Required = Required,
                Formula = Formula,
                LookupPrimitive = LookupPrimitive,
                LookupPrimitiveAlternatives = LookupPrimitiveAlternatives,
                LookupField = LookupField,
                SnapshotPrimitive = SnapshotPrimitive,
                AutoFromPrimitive = AutoFromPrimitive,
                AutoFromMatchField = AutoFromMatchField,
                AutoFromValueField = AutoFromValueField,
                SnapshotFromMatchField = SnapshotMatchField,
                SnapshotFromValueField = SnapshotValueField,
                SnapshotCurrentLabel = persian
                    ? SnapshotCurrentLabelFa : SnapshotCurrentLabelEn,
                AggregateBaseField = AggregateBaseField,
                AggregateSelfMatchField = AggregateSelfMatchField,
                // Deep clone: Normalize rewrites term.Entity in place;
                // sharing the static catalogue's term objects poisoned
                // every later parse in the process (renamed leave once,
                // plain leave downgraded forever after).
                AggregateTerms = AggregateTerms == null ? null
                    : AggregateTerms.Select(t => new AggregateTerm
                    {
                        Entity = t.Entity, MatchField = t.MatchField,
                        ValueField = t.ValueField, Sign = t.Sign,
                        ExcludeField = t.ExcludeField,
                        ExcludeValues = t.ExcludeValues == null ? null
                            : (string[])t.ExcludeValues.Clone(),
                        AlsoMatchField = t.AlsoMatchField,
                        AlsoSelfField = t.AlsoSelfField,
                        Also2MatchField = t.Also2MatchField,
                        Also2SelfField = t.Also2SelfField,
                        // ExtraMatches is the warehouse/leave dimension:
                        // dropping it in the clone re-merged units.
                        ExtraMatches = t.ExtraMatches == null ? null
                            : new List<KeyValuePair<string, string>>(
                                t.ExtraMatches),
                        ValueIsMoney = t.ValueIsMoney
                    }).ToList(),
                AggregateOptional = AggregateTerms != null
            };
            var choices = persian ? ChoicesFa : ChoicesEn;
            if (choices != null && choices.Length > 0)
                field.Choices = new List<string>(choices);
            else if (Key == "province" && Type == "choice")
            {
                field.ChoicesAreProvinces = true;
                field.Choices = new List<string>(persian
                    ? AfghanReference.ProvinceNamesFa
                    : AfghanReference.ProvinceNamesEn);
            }
            return field;
        }
    }

    public sealed class SkillPrimitive
    {
        public string Id;
        public string TitleFa;
        public string TitleEn;
        public string SheetFa;
        public string SheetEn;
        /// <summary>actor | thing | transaction | money | time | status | summary</summary>
        public string Category;
        public string When;             // model-facing: when to pick this digit
        public string[] Keywords;       // fa/en/transliteration intent words
        public PrimitiveField[] Fields;
        public string Forbidden;        // the one mistake never to make
        public Dictionary<string, object> Sample; // one نمونه row (inputs only)

        public bool IsEntity { get { return Category != "summary"; } }
    }

    public static class CompositionPrimitives
    {
        private static PrimitiveField StockField()
        {
            // Derived موجودی: opening + purchases - sales (cancelled /
            // returned sales never move stock). Optional: downgrades to a
            // typed number when sale/purchase digits are absent.
            return new PrimitiveField
            {
                Key = "stock", LabelFa = "موجودی فعلی", LabelEn = "Stock on hand",
                Type = "formula", Total = true,
                AggregateBaseField = "opening_stock",
                AggregateSelfMatchField = "name",
                AggregateTerms = new[]
                {
                    new AggregateTerm { Entity = "purchase", MatchField = "item",
                        ValueField = "qty", Sign = 1,
                        AlsoMatchField = "unit", AlsoSelfField = "unit",
                        ExcludeField = "status",
                        ExcludeValues = new[] { "لغو", "برگشتی", "Cancelled", "Returned" } },
                    new AggregateTerm { Entity = "sale", MatchField = "item",
                        ValueField = "qty", Sign = -1,
                        AlsoMatchField = "unit", AlsoSelfField = "unit",
                        ExcludeField = "status",
                        ExcludeValues = new[] { "لغو", "برگشتی", "Cancelled", "Returned" } }
                }
            };
        }


        // Unit helper column: live pull of product.unit through the
        // item lookup. Without it, sale/purchase/inventory/delivery
        // quantity totals summed دانه+کیلو+لیتر into one number
        // because the unit lived only on the product sheet.
        // Choices ride along so AccountingSemantics.UnitField can
        // split totals/summary per unit; the field itself is
        // computed (autoFrom), never typed, never a drop-down.
        private static PrimitiveField UnitHelperField()
        {
            return F("unit", "واحد جنس", "Item unit", "text",
                choicesFa: new[] { "دانه", "کیلو", "سیر", "چارک", "کارتن", "بوجی", "لیتر", "متر" },
                choicesEn: new[] { "piece", "kg", "seer", "charak", "carton", "sack", "litre", "metre" },
                autoFromPrimitive: "product", autoFromMatchField: "name",
                autoFromValueField: "unit");
        }

        // Cumulative register field: base (same row, may be null = 0) plus
        // signed SUMIFS over movement rows matched on a key — مانده رخصتی
        // per employee and تحویلخانه موجودی per جنس are cumulative across
        // rows, never this-row-only arithmetic.
        private static PrimitiveField AggregateField(string key, string fa,
            string en, string baseField, string selfMatchField,
            AggregateTerm[] terms, bool total = false)
        {
            return new PrimitiveField
            {
                Key = key, LabelFa = fa, LabelEn = en, Type = "formula",
                Total = total,
                AggregateBaseField = baseField,
                AggregateSelfMatchField = selfMatchField,
                AggregateTerms = terms
            };
        }

        private static PrimitiveField F(string key, string fa, string en,
            string type = "text", bool total = false, string formula = null,
            string lookupPrimitive = null, string lookupField = null,
            string[] choicesFa = null, string[] choicesEn = null,
            bool required = false, string[] lookupAlternatives = null,
            string snapshotPrimitive = null, string snapshotMatchField = null,
            string snapshotValueField = null,
            string snapshotCurrentFa = null, string snapshotCurrentEn = null,
            string autoFromPrimitive = null, string autoFromMatchField = null,
            string autoFromValueField = null)
        {
            return new PrimitiveField
            {
                Key = key, LabelFa = fa, LabelEn = en, Type = type,
                Total = total, Formula = formula,
                LookupPrimitive = lookupPrimitive, LookupField = lookupField,
                LookupPrimitiveAlternatives = lookupAlternatives,
                ChoicesFa = choicesFa, ChoicesEn = choicesEn,
                Required = required,
                SnapshotPrimitive = snapshotPrimitive,
                SnapshotMatchField = snapshotMatchField,
                SnapshotValueField = snapshotValueField,
                SnapshotCurrentLabelFa = snapshotCurrentFa,
                SnapshotCurrentLabelEn = snapshotCurrentEn,
                AutoFromPrimitive = autoFromPrimitive,
                AutoFromMatchField = autoFromMatchField,
                AutoFromValueField = autoFromValueField
            };
        }

        private static Dictionary<string, object> Row(params object[] pairs)
        {
            var row = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
                row[(string)pairs[i]] = pairs[i + 1];
            return row;
        }

        private static readonly string[] StatusFa =
            { "جدید", "در جریان", "تکمیل", "لغو" };
        private static readonly string[] StatusEn =
            { "New", "In progress", "Done", "Cancelled" };
        private static readonly string[] PayStatusFa =
            { "پرداخت‌شده", "قرضی", "نیمه‌پرداخت", "لغو" };
        private static readonly string[] PayStatusEn =
            { "Paid", "On credit", "Part paid", "Cancelled" };

        private static readonly SkillPrimitive[] CoreAll =
        {
            new SkillPrimitive
            {
                Id = "customer", Category = "actor",
                TitleFa = "مشتریان", TitleEn = "Customers",
                SheetFa = "مشتریان", SheetEn = "Customers",
                When = "people/organizations who buy, rent, book or owe قرض",
                Keywords = new[] { "مشتری", "customer", "client", "خریدار", "مستأجر", "مهمان", "شاگرد", "عضو", "member", "tenant", "guest", "student" },
                Forbidden = "never store قرض only here; balance lives on each transaction (payment primitive)",
                Fields = new[]
                {
                    F("name", "نام مشتری", "Customer name", required: true),
                    F("father", "ولد", "Father's name (ولد)"),
                    F("tazkira", "نمبر تذکره", "Tazkira no."),
                    F("phone", "شماره تماس", "Phone", "phone"),
                    F("address", "آدرس", "Address"),
                    F("province", "ولایت", "Province", "choice"),
                    F("note", "یادداشت", "Note")
                },
                Sample = Row("name", "احمد کریمی", "phone", "0700123456",
                             "address", "کابل، شهر نو", "province", "کابل")
            },
            new SkillPrimitive
            {
                Id = "supplier", Category = "actor",
                TitleFa = "تأمین‌کنندگان", TitleEn = "Suppliers",
                SheetFa = "تأمین‌کنندگان", SheetEn = "Suppliers",
                When = "whoever the business buys from on credit or cash",
                Keywords = new[] { "تأمین‌کننده", "supplier", "عمده‌فروش", "فروشنده", "vendor" },
                Forbidden = "never mix supplier قرض with customer قرض in one sheet",
                Fields = new[]
                {
                    F("name", "نام تأمین‌کننده", "Supplier name", required: true),
                    F("phone", "شماره تماس", "Phone", "phone"),
                    F("address", "آدرس", "Address"),
                    F("note", "یادداشت", "Note")
                },
                Sample = Row("name", "شرکت تجارتی نور", "phone", "0799123456",
                             "address", "کابل، مندوی")
            },
            new SkillPrimitive
            {
                Id = "product", Category = "thing",
                TitleFa = "اجناس", TitleEn = "Items",
                SheetFa = "اجناس", SheetEn = "Items",
                When = "goods/services with a unit and a price",
                Keywords = new[] { "جنس", "اجناس", "product", "item", "کالا", "محصول", "کتاب", "book", "زراعت", "مالداری", "مواشی", "نانوایی", "قصابی", "لباس", "قالین", "قرطاسیه", "farm", "livestock", "bakery", "butcher" },
                Forbidden = "never invent a price; نرخ is user-given or نمونه-labelled",
                Fields = new[]
                {
                    F("name", "نام جنس", "Item name", required: true),
                    F("unit", "واحد", "Unit", "choice",
                      choicesFa: new[] { "دانه", "کیلو", "سیر", "چارک", "کارتن", "بوجی", "لیتر", "متر" },
                      choicesEn: new[] { "piece", "kg", "seer", "charak", "carton", "sack", "litre", "metre" }),
                    F("buy_price", "قیمت خرید (افغانی)", "Buy price (AFN)", "money"),
                    F("sell_price", "قیمت فروش (افغانی)", "Sell price (AFN)", "money"),
                    F("opening_stock", "موجودی اول دوره", "Opening stock", "number"),
                    StockField(),
                    F("note", "یادداشت", "Note")
                },
                Sample = Row("name", "نمونه جنس", "unit", "دانه",
                             "buy_price", 80, "sell_price", 100,
                             "opening_stock", 50)
            },
            new SkillPrimitive
            {
                Id = "inventory", Category = "thing",
                TitleFa = "انبار", TitleEn = "Inventory",
                SheetFa = "انبار", SheetEn = "Inventory",
                When = "stock levels: in, out, remaining, reorder point",
                Keywords = new[] { "انبار", "موجودی", "inventory", "stock", "گدام", "مالداری", "livestock", "ورکشاپ", "workshop" },
                Forbidden = "remaining is a formula {stock_in}-{stock_out}, never typed",
                Fields = new[]
                {
                    F("item", "جنس", "Item", "lookup",
                      lookupPrimitive: "product", lookupField: "name", required: true),
                    UnitHelperField(),
                    F("stock_in", "ورودی", "Stock in", "number", total: true),
                    F("stock_out", "خروجی", "Stock out", "number", total: true),
                    F("remaining", "باقی‌مانده موجودی", "Remaining", "formula",
                      total: true, formula: "{stock_in}-{stock_out}"),
                    F("reorder", "حد سفارش دوباره", "Reorder level", "number")
                },
                Sample = Row("item", "نمونه جنس", "stock_in", 50,
                             "stock_out", 20, "reorder", 10)
            },
            new SkillPrimitive
            {
                Id = "sale", Category = "transaction",
                TitleFa = "فروش", TitleEn = "Sales",
                SheetFa = "فروش", SheetEn = "Sales",
                When = "selling lines: qty x rate = total, paid, باقی‌مانده قرض",
                Keywords = new[] { "فروش", "sale", "بل", "invoice", "فاکتور", "خرید مشتری", "نانوایی", "قصابی", "زراعت", "مالداری" },
                Forbidden = "total and balance are formulas; نرخ is a per-row snapshot so later price changes never rewrite old بل‌ها; برگشتی/لغو is a status, never erase the row",
                Fields = new[]
                {
                    F("date", "تاریخ", "Date", "jalali-date", required: true),
                    F("customer", "مشتری", "Customer", "lookup",
                      lookupPrimitive: "customer", lookupField: "name"),
                    F("item", "جنس", "Item", "lookup",
                      lookupPrimitive: "product", lookupField: "name"),
                    UnitHelperField(),
                    F("qty", "مقدار", "Quantity", "number", total: true),
                    F("rate", "نرخ ثابت هر فروش فی واحد (افغانی)",
                      "Fixed rate for this sale (AFN)", "money",
                      snapshotPrimitive: "product", snapshotMatchField: "name",
                      snapshotValueField: "sell_price",
                      snapshotCurrentFa: "نرخ فعلی جنس فی واحد (افغانی)",
                      snapshotCurrentEn: "Current item rate (AFN)"),
                    F("total", "مجموع (افغانی)", "Total (AFN)", "formula",
                      total: true, formula: "{qty}*{rate}"),
                    F("paid", "پرداخت‌شده (افغانی)", "Paid (AFN)", "money", total: true),
                    F("balance", "باقی‌مانده (افغانی)", "Balance (AFN)", "formula",
                      total: true, formula: "{total}-{paid}"),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: new[] { "تکمیل", "برگشتی", "لغو" },
                      choicesEn: new[] { "Completed", "Returned", "Cancelled" })
                },
                Sample = Row("date", "1403/07/15", "customer", "احمد کریمی",
                             "item", "نمونه جنس", "qty", 2, "rate", 100, "paid", 150)
            },
            new SkillPrimitive
            {
                Id = "purchase", Category = "transaction",
                TitleFa = "خرید", TitleEn = "Purchases",
                SheetFa = "خرید", SheetEn = "Purchases",
                When = "buying from a supplier: qty x rate, paid, باقی‌مانده",
                Keywords = new[] { "خرید", "purchase", "خریداری", "واردات", "مالداری", "livestock" },
                Forbidden = "supplier balance is a formula, never typed; نرخ خرید is a per-row snapshot so later buy-price changes never rewrite old purchases",
                Fields = new[]
                {
                    F("date", "تاریخ", "Date", "jalali-date", required: true),
                    F("supplier", "تأمین‌کننده", "Supplier", "lookup",
                      lookupPrimitive: "supplier", lookupField: "name"),
                    F("item", "جنس", "Item", "lookup",
                      lookupPrimitive: "product", lookupField: "name"),
                    UnitHelperField(),
                    F("qty", "مقدار", "Quantity", "number", total: true),
                    F("rate", "نرخ ثابت هر خرید فی واحد (افغانی)",
                      "Fixed rate for this purchase (AFN)", "money",
                      snapshotPrimitive: "product", snapshotMatchField: "name",
                      snapshotValueField: "buy_price",
                      snapshotCurrentFa: "نرخ فعلی خرید فی واحد (افغانی)",
                      snapshotCurrentEn: "Current buy rate (AFN)"),
                    F("total", "مجموع (افغانی)", "Total (AFN)", "formula",
                      total: true, formula: "{qty}*{rate}"),
                    F("paid", "پرداخت‌شده (افغانی)", "Paid (AFN)", "money", total: true),
                    F("balance", "باقی‌مانده (افغانی)", "Balance (AFN)", "formula",
                      total: true, formula: "{total}-{paid}"),
                    // A purchase returned to the supplier (برگشتی) or
                    // cancelled (لغو) stays as a row but must leave stock
                    // and money totals — deleting it erases the audit trail.
                    F("status", "حالت خرید", "Purchase status", "choice",
                      choicesFa: new[] { "تکمیل", "برگشتی", "لغو" },
                      choicesEn: new[] { "Completed", "Returned", "Cancelled" })
                },
                Sample = Row("date", "1403/07/15", "supplier", "شرکت تجارتی نور",
                             "item", "نمونه جنس", "qty", 50, "rate", 80, "paid", 3000,
                             "status", "تکمیل")
            },
            new SkillPrimitive
            {
                Id = "payment", Category = "money",
                TitleFa = "پرداخت‌ها و قرض", TitleEn = "Payments & credit",
                SheetFa = "پرداخت‌ها", SheetEn = "Payments",
                When = "money in/out over time: قرض, پیش‌پرداخت, installments, باقی‌مانده",
                Keywords = new[] { "قرض", "پرداخت", "payment", "باقی‌مانده", "پیش‌پرداخت", "قسط", "installment", "credit", "پول", "فیس", "fee", "صرافی", "حواله", "sarafi", "hawala" },
                Forbidden = "a system with money but no باقی‌مانده formula is wrong; never sum افغانی and دالر together",
                Fields = new[]
                {
                    F("date", "تاریخ", "Date", "jalali-date", required: true),
                    F("customer", "مشتری", "Customer", "lookup",
                      lookupPrimitive: "customer", lookupField: "name"),
                    F("amount_due", "مبلغ قابل پرداخت (افغانی/دالر)", "Amount due (AFN/USD)", "money", total: true),
                    F("paid", "پرداخت‌شده (افغانی/دالر)", "Paid (AFN/USD)", "money", total: true),
                    F("balance", "باقی‌مانده (افغانی/دالر)", "Balance (AFN/USD)", "formula",
                      total: true, formula: "{amount_due}-{paid}"),
                    F("currency", "واحد پول", "Currency", "choice",
                      choicesFa: new[] { "افغانی", "دالر" },
                      choicesEn: new[] { "AFN", "USD" }),
                    F("status", "حالت پرداخت", "Payment status", "choice",
                      choicesFa: PayStatusFa, choicesEn: PayStatusEn)
                },
                Sample = Row("date", "1403/07/15", "customer", "احمد کریمی",
                             "currency", "افغانی",
                             "amount_due", 1000, "paid", 600, "status", "نیمه‌پرداخت")
            },
            new SkillPrimitive
            {
                Id = "expense", Category = "money",
                TitleFa = "مصارف", TitleEn = "Expenses",
                SheetFa = "مصارف", SheetEn = "Expenses",
                When = "daily costs: کرایه دکان, برق, تیل, معاش روزانه",
                Keywords = new[] { "مصرف", "مصارف", "expense", "هزینه", "کرایه دکان", "برق", "مالداری", "livestock" },
                Forbidden = "expenses never hide inside sales; own sheet, own total",
                Fields = new[]
                {
                    F("date", "تاریخ", "Date", "jalali-date", required: true),
                    F("kind", "نوع مصرف", "Expense type", "choice",
                      choicesFa: new[] { "کرایه", "برق", "تیل", "ترانسپورت", "خوراکه", "دیگر" },
                      choicesEn: new[] { "Rent", "Electricity", "Fuel", "Transport", "Food", "Other" }),
                    F("amount", "مبلغ (افغانی)", "Amount (AFN)", "money", total: true),
                    F("note", "یادداشت", "Note")
                },
                Sample = Row("date", "1403/07/15", "kind", "برق", "amount", 500)
            },
            new SkillPrimitive
            {
                Id = "employee", Category = "actor",
                TitleFa = "کارمندان", TitleEn = "Employees",
                SheetFa = "کارمندان", SheetEn = "Employees",
                When = "staff/workers with وظیفه and معاش پایه",
                Keywords = new[] { "کارمند", "employee", "کارگر", "استاد", "معلم", "staff", "worker" },
                Forbidden = "معاش is user-given; never invent a salary",
                Fields = new[]
                {
                    F("name", "نام کارمند", "Employee name", required: true),
                    F("job", "وظیفه", "Job"),
                    F("phone", "شماره تماس", "Phone", "phone"),
                    F("base_salary", "معاش پایه (افغانی)", "Base salary (AFN)", "money"),
                    F("hire_date", "تاریخ استخدام", "Hire date", "jalali-date")
                },
                Sample = Row("name", "محمد یوسف (نمونه)", "job", "کارگر",
                             "phone", "0788123456", "base_salary", 12000,
                             "hire_date", "1403/01/01")
            },
            new SkillPrimitive
            {
                Id = "attendance", Category = "time",
                TitleFa = "حاضری", TitleEn = "Attendance",
                SheetFa = "حاضری", SheetEn = "Attendance",
                When = "daily حاضر/غیرحاضر for employees or students",
                Keywords = new[] { "حاضری", "attendance", "حاضر", "غیرحاضر" },
                Forbidden = "status is a choice (حاضر/غیرحاضر/رخصت), never free text",
                Fields = new[]
                {
                    F("date", "تاریخ", "Date", "jalali-date", required: true),
                    F("employee", "کارمند", "Employee", "lookup",
                      lookupPrimitive: "employee", lookupField: "name",
                      lookupAlternatives: new[] { "gov_employee" }),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: new[] { "حاضر", "غیرحاضر", "رخصت", "نیمه‌روز" },
                      choicesEn: new[] { "Present", "Absent", "Leave", "Half day" }),
                    F("note", "یادداشت", "Note")
                },
                Sample = Row("date", "1403/07/15", "employee", "محمد یوسف (نمونه)",
                             "status", "حاضر")
            },
            new SkillPrimitive
            {
                Id = "appointment", Category = "time",
                TitleFa = "نوبت‌ها", TitleEn = "Appointments",
                SheetFa = "نوبت‌ها", SheetEn = "Appointments",
                When = "bookings by date/time: نوبت, رزرو, ملاقات",
                Keywords = new[] { "نوبت", "رزرو", "appointment", "booking", "ملاقات", "سالون", "عروسی", "wedding", "hall", "سلمانی", "آرایشگاه", "barber", "salon" },
                Forbidden = "never double-book silently; status choice tracks لغو/تکمیل",
                Fields = new[]
                {
                    F("date", "تاریخ", "Date", "jalali-date", required: true),
                    F("customer", "مشتری", "Customer", "lookup",
                      lookupPrimitive: "customer", lookupField: "name"),
                    F("service", "خدمت", "Service"),
                    F("price", "قیمت (افغانی)", "Price (AFN)", "money", total: true),
                    F("advance", "پیش‌پرداخت (افغانی)", "Advance (AFN)", "money", total: true),
                    F("balance", "باقی‌مانده (افغانی)", "Balance (AFN)", "formula",
                      total: true, formula: "{price}-{advance}"),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: StatusFa, choicesEn: StatusEn)
                },
                Sample = Row("date", "1403/07/20", "customer", "احمد کریمی",
                             "service", "نمونه خدمت", "price", 5000,
                             "advance", 2000, "status", "جدید")
            },
            new SkillPrimitive
            {
                Id = "rental", Category = "transaction",
                TitleFa = "کرایه‌ها", TitleEn = "Rentals",
                SheetFa = "کرایه‌ها", SheetEn = "Rentals",
                When = "renting a thing/room/vehicle: days x daily rate, deposit, balance",
                Keywords = new[] { "کرایه", "rental", "rent", "rented", "اجاره", "کرایه موتر", "car rental", "رهن" },
                Forbidden = "days and rate are inputs; total/balance are formulas",
                Fields = new[]
                {
                    F("start_date", "تاریخ شروع", "Start date", "jalali-date", required: true),
                    F("customer", "مشتری", "Customer", "lookup",
                      lookupPrimitive: "customer", lookupField: "name"),
                    F("asset", "جنس کرایه‌ای", "Rented item"),
                    F("days", "مدت (روز)", "Days", "number", total: true),
                    F("daily_rate", "کرایه روزانه (افغانی)", "Daily rate (AFN)", "money"),
                    F("total", "مجموع (افغانی)", "Total (AFN)", "formula",
                      total: true, formula: "{days}*{daily_rate}"),
                    F("deposit", "ضمانت (افغانی)", "Deposit (AFN)", "money", total: true),
                    F("paid", "پرداخت‌شده (افغانی)", "Paid (AFN)", "money", total: true),
                    F("balance", "باقی‌مانده (افغانی)", "Balance (AFN)", "formula",
                      total: true, formula: "{total}-{paid}"),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: StatusFa, choicesEn: StatusEn)
                },
                Sample = Row("start_date", "1403/07/15", "customer", "احمد کریمی",
                             "asset", "نمونه", "days", 3, "daily_rate", 2000,
                             "deposit", 5000, "paid", 4000, "status", "در جریان")
            },
            new SkillPrimitive
            {
                Id = "order", Category = "transaction",
                TitleFa = "سفارش‌ها", TitleEn = "Orders",
                SheetFa = "سفارش‌ها", SheetEn = "Orders",
                When = "made-to-order work: خیاطی, چاپ, ساخت; advance + balance + due date",
                Keywords = new[] { "سفارش", "order", "خیاطی", "tailoring", "چاپ", "printing", "چاپخانه", "دوخت" },
                Forbidden = "every order has پیش‌پرداخت + باقی‌مانده + تاریخ تحویل",
                Fields = new[]
                {
                    F("date", "تاریخ سفارش", "Order date", "jalali-date", required: true),
                    F("customer", "مشتری", "Customer", "lookup",
                      lookupPrimitive: "customer", lookupField: "name"),
                    F("details", "جزئیات سفارش", "Order details"),
                    F("qty", "مقدار", "Quantity", "number", total: true),
                    F("rate", "نرخ فی واحد (افغانی)", "Rate (AFN)", "money"),
                    F("total", "مجموع (افغانی)", "Total (AFN)", "formula",
                      total: true, formula: "{qty}*{rate}"),
                    F("advance", "پیش‌پرداخت (افغانی)", "Advance (AFN)", "money", total: true),
                    F("balance", "باقی‌مانده (افغانی)", "Balance (AFN)", "formula",
                      total: true, formula: "{total}-{advance}"),
                    F("due_date", "تاریخ تحویل", "Due date", "jalali-date"),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: StatusFa, choicesEn: StatusEn)
                },
                Sample = Row("date", "1403/07/15", "customer", "احمد کریمی",
                             "details", "نمونه سفارش", "qty", 1, "rate", 3000,
                             "advance", 1000, "due_date", "1403/07/25",
                             "status", "در جریان")
            },
            new SkillPrimitive
            {
                Id = "delivery", Category = "transaction",
                TitleFa = "توزیع و تحویل", TitleEn = "Deliveries",
                SheetFa = "تحویل‌ها", SheetEn = "Deliveries",
                When = "goods sent/received: بار, توزیع, تحویل به مشتری",
                Keywords = new[] { "توزیع", "تحویل به مشتری", "delivery", "باربری", "ارسال", "حمل" },
                Forbidden = "delivered qty never exceeds ordered qty silently; status tracks it",
                Fields = new[]
                {
                    F("date", "تاریخ", "Date", "jalali-date", required: true),
                    F("customer", "مشتری", "Customer", "lookup",
                      lookupPrimitive: "customer", lookupField: "name"),
                    F("item", "جنس", "Item", "lookup",
                      lookupPrimitive: "product", lookupField: "name"),
                    UnitHelperField(),
                    F("qty", "مقدار", "Quantity", "number", total: true),
                    F("fee", "کرایه حمل (افغانی)", "Delivery fee (AFN)", "money", total: true),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: StatusFa, choicesEn: StatusEn)
                },
                Sample = Row("date", "1403/07/15", "customer", "احمد کریمی",
                             "item", "نمونه جنس", "qty", 10, "fee", 300,
                             "status", "در جریان")
            },
            new SkillPrimitive
            {
                Id = "service_job", Category = "transaction",
                TitleFa = "کارهای خدماتی", TitleEn = "Service jobs",
                SheetFa = "کارها", SheetEn = "Jobs",
                When = "repair/service work: ورکشاپ, ترمیم, labour + parts",
                Keywords = new[] { "ترمیم", "ورکشاپ", "repair", "workshop", "خدمت", "service", "میکانیک", "مستری", "mechanic" },
                Forbidden = "labour and parts are separate inputs; total is their formula sum",
                Fields = new[]
                {
                    F("date", "تاریخ", "Date", "jalali-date", required: true),
                    F("customer", "مشتری", "Customer", "lookup",
                      lookupPrimitive: "customer", lookupField: "name"),
                    F("job", "شرح کار", "Job description"),
                    F("labour", "اجرت کار (افغانی)", "Labour (AFN)", "money", total: true),
                    F("parts", "قیمت پرزه‌ها (افغانی)", "Parts (AFN)", "money", total: true),
                    F("total", "مجموع (افغانی)", "Total (AFN)", "formula",
                      total: true, formula: "{labour}+{parts}"),
                    F("paid", "پرداخت‌شده (افغانی)", "Paid (AFN)", "money", total: true),
                    F("balance", "باقی‌مانده (افغانی)", "Balance (AFN)", "formula",
                      total: true, formula: "{total}-{paid}"),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: StatusFa, choicesEn: StatusEn)
                },
                Sample = Row("date", "1403/07/15", "customer", "احمد کریمی",
                             "job", "نمونه ترمیم", "labour", 1000, "parts", 1500,
                             "paid", 2000, "status", "در جریان")
            },
            new SkillPrimitive
            {
                Id = "vehicle", Category = "thing",
                TitleFa = "موترها", TitleEn = "Vehicles",
                SheetFa = "موترها", SheetEn = "Vehicles",
                When = "vehicles: موتر, پلیت, مدل, کرایه روزانه",
                Keywords = new[] { "موتر", "vehicle", "car", "پلیت", "موتر فروشی", "ترانسپورت", "transport", "ورکشاپ", "workshop", "ترمیم" },
                Forbidden = "پلیت is text, never a number (leading zeros/letters)",
                Fields = new[]
                {
                    F("name", "نام موتر", "Vehicle", required: true),
                    F("plate", "نمبر پلیت", "Plate number"),
                    F("model_year", "سال مدل", "Model year", "number"),
                    F("daily_rate", "کرایه روزانه (افغانی)", "Daily rate (AFN)", "money"),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: new[] { "آماده", "کرایه داده‌شده", "در ترمیم" },
                      choicesEn: new[] { "Available", "Rented", "In repair" })
                },
                Sample = Row("name", "کرولا نمونه", "plate", "کابل 12345",
                             "model_year", 2015, "daily_rate", 2000,
                             "status", "آماده")
            },
            new SkillPrimitive
            {
                Id = "property_room", Category = "thing",
                TitleFa = "اتاق‌ها و ملکیت‌ها", TitleEn = "Rooms & properties",
                SheetFa = "اتاق‌ها", SheetEn = "Rooms",
                When = "rooms/houses/shops for rent or sale: هوتل, رهنمای معاملات, خانه",
                Keywords = new[] { "اتاق", "room", "کرایه خانه", "خانه کرایه", "ملکیت", "رهنمای معاملات", "real estate", "هوتل", "hotel", "آپارتمان", "دکان کرایه" },
                Forbidden = "monthly rent and deposit are separate money fields",
                Fields = new[]
                {
                    F("name", "نام اتاق/ملکیت", "Room/property", required: true),
                    F("address", "آدرس", "Address"),
                    F("monthly_rent", "کرایه ماهانه (افغانی)", "Monthly rent (AFN)", "money"),
                    F("deposit", "ضمانت (افغانی)", "Deposit (AFN)", "money"),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: new[] { "خالی", "کرایه داده‌شده", "رزرو" },
                      choicesEn: new[] { "Vacant", "Rented", "Reserved" })
                },
                Sample = Row("name", "اتاق نمونه ۱۰۱", "address", "کابل",
                             "monthly_rent", 8000, "deposit", 16000,
                             "status", "خالی")
            },
            new SkillPrimitive
            {
                Id = "course", Category = "time",
                TitleFa = "کورس‌ها", TitleEn = "Courses",
                SheetFa = "کورس‌ها", SheetEn = "Courses",
                When = "training courses/classes with فیس and schedule",
                Keywords = new[] { "کورس", "course", "آموزشی", "آموزشگاه", "صنف", "class", "training", "انگلیسی", "کمپیوتر" },
                Forbidden = "فیس per student is an input; collected fees live in payment",
                Fields = new[]
                {
                    F("name", "نام کورس", "Course name", required: true),
                    F("teacher", "استاد", "Teacher", "lookup",
                      lookupPrimitive: "employee", lookupField: "name",
                      lookupAlternatives: new[] { "gov_employee" }),
                    F("start_date", "تاریخ شروع", "Start date", "jalali-date"),
                    F("fee", "فیس (افغانی)", "Fee (AFN)", "money"),
                    F("capacity", "ظرفیت شاگردان", "Capacity", "number")
                },
                Sample = Row("name", "کورس نمونه", "teacher", "محمد یوسف (نمونه)",
                             "start_date", "1403/08/01", "fee", 2000,
                             "capacity", 25)
            },
            new SkillPrimitive
            {
                Id = "patient_record", Category = "actor",
                TitleFa = "سوابق مراجعین", TitleEn = "Client records",
                SheetFa = "سوابق", SheetEn = "Records",
                When = "person records with visits/tests: لابراتوار, کلینیک کوچک, معاینه",
                Keywords = new[] { "مریض", "مراجع", "patient", "لابراتوار", "lab", "آزمایش", "معاینه", "سابقه" },
                Forbidden = "never invent a medical result; result fields stay user-entered",
                Fields = new[]
                {
                    F("name", "نام مراجع", "Client name", required: true),
                    F("phone", "شماره تماس", "Phone", "phone"),
                    F("date", "تاریخ مراجعه", "Visit date", "jalali-date"),
                    F("service", "خدمت/آزمایش", "Service/test"),
                    F("fee", "فیس (افغانی)", "Fee (AFN)", "money", total: true),
                    F("paid", "پرداخت‌شده (افغانی)", "Paid (AFN)", "money", total: true),
                    F("balance", "باقی‌مانده (افغانی)", "Balance (AFN)", "formula",
                      total: true, formula: "{fee}-{paid}"),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: StatusFa, choicesEn: StatusEn)
                },
                Sample = Row("name", "احمد کریمی", "phone", "0700123456",
                             "date", "1403/07/15", "service", "نمونه آزمایش",
                             "fee", 800, "paid", 800, "status", "تکمیل")
            },
            new SkillPrimitive
            {
                Id = "document", Category = "thing",
                TitleFa = "اسناد و کتاب‌ها", TitleEn = "Documents & books",
                SheetFa = "اسناد", SheetEn = "Documents",
                When = "documents/books/files lent or archived: کتابخانه, دوسیه",
                Keywords = new[] { "کتاب", "کتابخانه", "library", "سند", "دوسیه", "document", "امانت", "loan" },
                Forbidden = "امانت needs borrower + return date; a loan without them is wrong",
                Fields = new[]
                {
                    F("title", "عنوان", "Title", required: true),
                    F("author", "نویسنده/منبع", "Author/source"),
                    F("borrower", "امانت‌گیرنده", "Borrower", "lookup",
                      lookupPrimitive: "customer", lookupField: "name"),
                    F("loan_date", "تاریخ امانت", "Loan date", "jalali-date"),
                    F("return_date", "تاریخ برگشت", "Return date", "jalali-date"),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: new[] { "موجود", "امانت داده‌شده", "برگشت", "حذف‌شده" },
                      choicesEn: new[] { "Available", "On loan", "Returned", "Deleted" }),
                    F("registered_by", "ثبت‌کننده", "Registered by"),
                    F("registered_date", "تاریخ ثبت", "Registered date", "jalali-date")
                },
                Sample = Row("title", "کتاب نمونه", "author", "نویسنده نمونه",
                             "borrower", "احمد کریمی", "loan_date", "1403/07/15",
                             "return_date", "1403/07/29", "status", "امانت داده‌شده")
            },
            new SkillPrimitive
            {
                Id = "approval", Category = "status",
                TitleFa = "تأیید و گردش کار", TitleEn = "Approvals",
                SheetFa = "تأییدها", SheetEn = "Approvals",
                When = "requests needing approval: درخواست, اجازه, امضا",
                Keywords = new[] { "تأیید", "approval", "درخواست", "اجازه", "امضا", "request" },
                Forbidden = "status is a choice (در انتظار/تأیید/رد), never free text",
                Fields = new[]
                {
                    F("date", "تاریخ درخواست", "Request date", "jalali-date", required: true),
                    F("requester", "درخواست‌کننده", "Requester", "lookup",
                      lookupPrimitive: "employee", lookupField: "name",
                      lookupAlternatives: new[] { "gov_employee" }),
                    F("subject", "موضوع", "Subject"),
                    F("amount", "مبلغ (افغانی)", "Amount (AFN)", "money", total: true),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: new[] { "در انتظار", "تأیید", "رد" },
                      choicesEn: new[] { "Pending", "Approved", "Rejected" })
                },
                Sample = Row("date", "1403/07/15", "requester", "محمد یوسف (نمونه)",
                             "subject", "نمونه درخواست", "amount", 3000,
                             "status", "در انتظار")
            },
            // ---- Afghan government office digits (دفاتر دولتی) ----
            // Structure only: بست/قدم/معاش اصلی/امتیازات/کسرات/مالیات/تقاعد
            // are configurable fields — official rates/grades are never
            // invented (docs/AFGHAN-GOVERNMENT.md).
            new SkillPrimitive
            {
                Id = "gov_employee", Category = "actor",
                TitleFa = "کارمندان دولتی", TitleEn = "Government employees",
                SheetFa = "کارمندان", SheetEn = "Employees",
                When = "ministry/directorate/branch staff with بست and قدم",
                Keywords = new[] { "کارمند دولتی", "بست", "قدم", "شعبه", "ریاست", "وزارت", "دفتر دولتی", "government employee", "civil servant", "ministry" },
                Forbidden = "never invent بست/قدم values or معاش rates; they are user-given configurable fields",
                Fields = new[]
                {
                    F("id", "نمبر", "No.", "id"),
                    F("name", "اسم", "Name", required: true),
                    F("father", "ولد", "Father's name"),
                    F("tazkira", "نمبر تذکره", "Tazkira no."),
                    F("bast", "بست", "Grade (بست)", "choice",
                      choicesFa: new[] { "بست ۱", "بست ۲", "بست ۳", "بست ۴", "بست ۵", "بست ۶", "بست ۷", "بست ۸" },
                      choicesEn: new[] { "Grade 1", "Grade 2", "Grade 3", "Grade 4", "Grade 5", "Grade 6", "Grade 7", "Grade 8" }),
                    F("employment_type", "نوع استخدام", "Employment type", "choice",
                      choicesFa: new[] { "مامور", "قراردادی" },
                      choicesEn: new[] { "Permanent (مامور)", "Contract" }),
                    F("qadam", "قدم", "Step (قدم)", "number"),
                    F("position", "وظیفه", "Position"),
                    F("branch", "شعبه", "Branch/section"),
                    F("province", "ولایت", "Province", "choice"),
                    F("phone", "شماره تماس", "Phone", "phone"),
                    F("hire_date", "تاریخ تقرر", "Appointment date", "jalali-date"),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: new[] { "فعال", "رخصتی", "منفک", "تقاعدی" },
                      choicesEn: new[] { "Active", "On leave", "Separated", "Retired" })
                },
                Sample = Row("name", "محمد یوسف (نمونه)", "father", "عبدالله",
                             "tazkira", "0000-0000", "bast", "بست ۴", "qadam", 2,
                             "position", "مدیر شعبه (نمونه)", "branch", "شعبه اداری",
                             "province", "کابل", "phone", "0700 000 000",
                             "hire_date", "1400/01/15", "status", "فعال", "employment_type", "مامور")
            },
            new SkillPrimitive
            {
                Id = "gov_payroll", Category = "transaction",
                TitleFa = "معاشات", TitleEn = "Payroll",
                SheetFa = "معاشات", SheetEn = "Payroll",
                When = "monthly government salary: معاش اصلی + امتیازات − کسرات/مالیات/تقاعد",
                Keywords = new[] { "معاش دولتی", "معاشات", "لیست معاش", "کسرات", "امتیازات", "مالیات", "تقاعد", "payroll", "salary list" },
                Forbidden = "قابل تادیه is a formula; never invent مالیات/تقاعد rates — amounts are entered per official حکم",
                Fields = new[]
                {
                    F("id", "نمبر", "No.", "id"),
                    F("employee", "اسم کارمند", "Employee", "lookup",
                      lookupPrimitive: "gov_employee", lookupField: "name",
                      lookupAlternatives: new[] { "employee" }),
                    F("month", "ماه", "Month", "choice",
                      choicesFa: JalaliCalendar.MonthNamesFa,
                      choicesEn: JalaliCalendar.MonthNamesEn),
                    F("year", "سال", "Year", "number"),
                    F("base", "اصل معاش (افغانی)", "Base salary (AFN)", "money", total: true),
                    F("allowances", "امتیازات (افغانی)", "Allowances (AFN)", "money", total: true),
                    F("overtime", "اضافه‌کاری (افغانی)", "Overtime (AFN)", "money", total: true),
                    F("gross", "مجموع استحقاق (افغانی)", "Gross entitlement (AFN)", "formula",
                      formula: "{base}+{allowances}+{overtime}", total: true),
                    F("deductions", "کسرات (افغانی)", "Deductions (AFN)", "money", total: true),
                    F("tax", "مالیات (افغانی)", "Tax (AFN)", "money", total: true),
                    F("pension", "تقاعد (افغانی)", "Pension (AFN)", "money", total: true),
                    F("net", "قابل تادیه (افغانی)", "Net payable (AFN)", "formula",
                      formula: "{gross}-{deductions}-{tax}-{pension}", total: true),
                    F("bank_account", "نمبر حساب بانکی", "Bank account no."),
                    F("status", "حالت پرداخت", "Payment status", "choice",
                      choicesFa: new[] { "پرداخت‌شده", "پرداخت‌نشده", "لغو" },
                      choicesEn: new[] { "Paid", "Unpaid", "Cancelled" }),
                    F("signature", "امضا", "Signature")
                },
                Sample = Row("employee", "محمد یوسف (نمونه)", "month", "میزان",
                             "year", 1403, "base", 20000, "allowances", 3000,
                             "overtime", 0, "deductions", 500, "tax", 1000,
                             "pension", 1600, "status", "پرداخت‌نشده")
            },
            new SkillPrimitive
            {
                Id = "leave", Category = "transaction",
                TitleFa = "رخصتی‌ها", TitleEn = "Leave",
                SheetFa = "رخصتی‌ها", SheetEn = "Leave",
                When = "staff leave requests/registers (تفریحی، مریضی، ضروری…)",
                Keywords = new[] { "رخصتی", "leave", "rukhsati" },
                Forbidden = "leave day entitlements are configurable; never invent legal limits",
                Fields = new[]
                {
                    F("id", "نمبر", "No.", "id"),
                    F("employee", "اسم کارمند", "Employee", "lookup",
                      lookupPrimitive: "gov_employee", lookupField: "name",
                      lookupAlternatives: new[] { "employee" }),
                    F("leave_type", "نوع رخصتی", "Leave type", "choice",
                      choicesFa: new[] { "تفریحی", "مریضی", "ضروری", "بدون معاش", "حج", "ولادی" },
                      choicesEn: new[] { "Recreational", "Sick", "Urgent", "Unpaid", "Hajj", "Maternity" }),
                    F("year", "سال", "Year", "number", required: true),
                    F("from_date", "از تاریخ", "From", "jalali-date"),
                    F("to_date", "تا تاریخ", "To", "jalali-date"),
                    F("days", "تعداد روز", "Days", "number"),
                    F("entitlement", "استحقاق سالانه (روز)", "Annual entitlement (days)", "number"),
                    AggregateField("remaining", "مانده رخصتی (روز)",
                      "Leave remaining (days)", "entitlement", "employee",
                      new[]
                      {
                          // Per employee AND year AND type: last
                          // year's days and مریضی/حج leave must not
                          // deduct from this year's تفریحی balance
                          // (20 - 23 = -3 on the first 1404 row).
                          new AggregateTerm { Entity = "leave",
                              MatchField = "employee", ValueField = "days",
                              AlsoMatchField = "leave_type",
                              AlsoSelfField = "leave_type",
                              Also2MatchField = "year",
                              Also2SelfField = "year",
                              Sign = -1, ExcludeField = "approved",
                              ExcludeValues = new[] { "", "رد", "در انتظار",
                                  "Rejected", "Pending" },
                              ExtraMatches = new List<KeyValuePair<string, string>>
                              {
                                  new KeyValuePair<string, string>(
                                      "year", "year"),
                                  new KeyValuePair<string, string>(
                                      "leave_type", "leave_type")
                              } }
                      }),
                    F("approved", "منظور شده؟", "Approved?", "choice",
                      choicesFa: new[] { "منظور", "در انتظار", "رد" },
                      choicesEn: new[] { "Approved", "Pending", "Rejected" }),
                    F("remarks", "ملاحظات", "Remarks")
                },
                Sample = Row("employee", "محمد یوسف (نمونه)", "leave_type", "تفریحی",
                             "year", 1403,
                             "from_date", "1403/07/01", "to_date", "1403/07/05",
                             "days", 5, "entitlement", 20, "approved", "منظور")
            },
            new SkillPrimitive
            {
                Id = "correspondence", Category = "transaction",
                TitleFa = "وارده و صادره", TitleEn = "Correspondence",
                SheetFa = "وارده و صادره", SheetEn = "Correspondence",
                When = "incoming/outgoing official letters register (مکتوب)",
                Keywords = new[] { "وارده", "صادره", "مکتوب", "مکاتبات", "correspondence", "maktub" },
                Forbidden = "every مکتوب keeps its نمبر + تاریخ + اجراات; never delete a row, mark اجرا شده",
                Fields = new[]
                {
                    F("id", "نمبر", "No.", "id"),
                    F("date", "تاریخ", "Date", "jalali-date"),
                    F("direction", "نوع", "Direction", "choice",
                      choicesFa: new[] { "وارده", "صادره" },
                      choicesEn: new[] { "Incoming", "Outgoing" }),
                    F("reference", "نمبر مرجع", "Reference no."),
                    F("party", "مرسل / مرسل‌الیه", "Sender / recipient"),
                    F("subject", "موضوع", "Subject", required: true),
                    F("branch", "شعبه ارجاع", "Referred to branch"),
                    F("attachments", "تعداد ضمایم", "Attachments", "number"),
                    F("file_no", "نمبر دوسیه", "File no."),
                    F("status", "اجراات", "Action status", "choice",
                      choicesFa: new[] { "ثبت شد", "ارجاع به شعبه", "تحت اجرا", "اجرا شد" },
                      choicesEn: new[] { "Registered", "Referred", "In progress", "Done" }),
                    F("registered_by", "ثبت‌کننده", "Registered by"),
                    F("remarks", "ملاحظات", "Remarks")
                },
                Sample = Row("date", "1403/07/10", "direction", "وارده",
                             "reference", "۱۲۳", "party", "ریاست نمونه",
                             "subject", "موضوع نمونه", "branch", "شعبه اداری",
                             "status", "ثبت شد", "registered_by", "ثبت‌کننده نمونه")
            },
            new SkillPrimitive
            {
                Id = "archive_file", Category = "thing",
                TitleFa = "دوسیه و آرشیف", TitleEn = "Files & archive",
                SheetFa = "آرشیف", SheetEn = "Archive",
                When = "dossiers/files archive with location and soft-delete status",
                Keywords = new[] { "دوسیه", "آرشیف", "archive", "dosya" },
                Forbidden = "never erase a دوسیه row; set حالت to حذف‌شده (soft delete) for audit",
                Fields = new[]
                {
                    F("id", "نمبر", "No.", "id"),
                    F("file_no", "نمبر دوسیه", "File no.", required: true),
                    F("title", "عنوان", "Title", required: true),
                    F("branch", "شعبه", "Branch"),
                    F("year", "سال", "Year", "number"),
                    F("location", "محل نگهداری", "Location"),
                    F("pages", "تعداد اوراق", "Pages", "number", total: true),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: new[] { "فعال", "آرشیف شده", "حذف‌شده" },
                      choicesEn: new[] { "Active", "Archived", "Deleted" }),
                    F("remarks", "ملاحظات", "Remarks")
                },
                Sample = Row("file_no", "۱۴۰۳-۰۰۱", "title", "دوسیه نمونه",
                             "branch", "شعبه اداری", "year", 1403,
                             "location", "الماری نمونه", "pages", 25,
                             "status", "فعال")
            },
            new SkillPrimitive
            {
                Id = "budget_allotment", Category = "money",
                TitleFa = "تخصیص بودجه", TitleEn = "Budget allotment",
                SheetFa = "تخصیص", SheetEn = "Allotment",
                When = "budget lines: تخصیص, مصرف, باقی‌مانده per کود/ربع",
                Keywords = new[] { "تخصیص", "بودجه", "budget", "allotment" },
                Forbidden = "باقی‌مانده is a formula; never type it, never overspend silently",
                Fields = new[]
                {
                    F("id", "نمبر", "No.", "id"),
                    F("code", "کود بودجه", "Budget code"),
                    F("title", "عنوان", "Title", required: true),
                    F("quarter", "ربع", "Quarter", "choice",
                      choicesFa: new[] { "ربع اول", "ربع دوم", "ربع سوم", "ربع چهارم" },
                      choicesEn: new[] { "Q1", "Q2", "Q3", "Q4" }),
                    F("year", "سال مالی", "Fiscal year", "number"),
                    F("allotted", "مبلغ تخصیص (افغانی)", "Allotted (AFN)", "money", total: true),
                    F("spent", "مصرف‌شده (افغانی)", "Spent (AFN)", "money", total: true),
                    F("remaining", "باقی‌مانده (افغانی)", "Remaining (AFN)", "formula",
                      formula: "{allotted}-{spent}", total: true),
                    F("spent_percent", "فیصدی مصرف", "Spent %", "formula",
                      formula: "{spent}/{allotted}"),
                    F("remarks", "ملاحظات", "Remarks")
                },
                Sample = Row("code", "۲۲", "title", "مصارف اداری (نمونه)",
                             "quarter", "ربع سوم", "year", 1403,
                             "allotted", 500000, "spent", 320000)
            },
            new SkillPrimitive
            {
                Id = "procurement", Category = "transaction",
                TitleFa = "تدارکات", TitleEn = "Procurement",
                SheetFa = "تدارکات", SheetEn = "Procurement",
                When = "purchases by روش تدارکات with نمبر قرارداد and status",
                Keywords = new[] { "تدارکات", "قرارداد", "داوطلبی", "procurement", "tender" },
                Forbidden = "never invent procurement thresholds/methods law; روش is a configurable choice",
                Fields = new[]
                {
                    F("id", "نمبر", "No.", "id"),
                    F("date", "تاریخ", "Date", "jalali-date"),
                    F("item", "جنس / خدمت", "Item / service", required: true),
                    F("method", "روش تدارکات", "Method", "choice",
                      choicesFa: new[] { "داوطلبی باز", "داوطلبی مقید", "منبع واحد", "درخواست نرخ‌گیری" },
                      choicesEn: new[] { "Open tender", "Restricted tender", "Single source", "Request for quotation" }),
                    F("supplier", "تأمین‌کننده", "Supplier", "lookup",
                      lookupPrimitive: "supplier", lookupField: "name"),
                    F("amount", "مبلغ (افغانی)", "Amount (AFN)", "money", total: true),
                    F("tender_no", "نمبر داوطلبی", "Tender no."),
                    F("contract_no", "نمبر قرارداد", "Contract no."),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: new[] { "اعلان", "ارزیابی", "منظور", "قرارداد", "تسلیم شده", "لغو" },
                      choicesEn: new[] { "Announced", "Evaluation", "Approved", "Contracted", "Delivered", "Cancelled" }),
                    F("remarks", "ملاحظات", "Remarks")
                },
                Sample = Row("date", "1403/07/12", "item", "قرطاسیه (نمونه)",
                             "method", "درخواست نرخ‌گیری", "supplier", "شرکت تجارتی نور",
                             "amount", 45000, "status", "منظور")
            },
            new SkillPrimitive
            {
                Id = "warehouse_issue", Category = "transaction",
                TitleFa = "تحویلخانه", TitleEn = "Store / warehouse",
                SheetFa = "تحویلخانه", SheetEn = "Store",
                When = "store register: تحویل گرفته‌شده / تسلیم داده‌شده / موجودی",
                Keywords = new[] { "تحویلخانه", "اجناس", "تحویل", "تسلیم", "گدام", "warehouse", "store register" },
                Forbidden = "موجودی is a formula and may go negative to expose errors; never hide it with MAX",
                Fields = new[]
                {
                    F("id", "نمبر", "No.", "id"),
                    F("date", "تاریخ", "Date", "jalali-date"),
                    F("item", "جنس", "Item", required: true),
                    F("unit", "واحد", "Unit", "choice",
                      choicesFa: new[] { "دانه", "کیلو", "سیر", "چارک", "کارتن", "بوجی", "لیتر", "متر", "بسته" },
                      choicesEn: new[] { "piece", "kg", "seer", "charak", "carton", "sack", "litre", "metre", "pack" }),
                    F("qty_in", "تحویل گرفته‌شده", "Received in", "number", total: true),
                    F("qty_out", "تسلیم داده‌شده", "Issued out", "number", total: true),
                    AggregateField("remaining", "موجودی", "On hand", null,
                      "item",
                      new[]
                      {
                          // Item AND unit: 100 بسته in and 500 دانه
                          // out of the same item never merge into
                          // one -400 on-hand.
                          new AggregateTerm { Entity = "warehouse_issue",
                              MatchField = "item", ValueField = "qty_in",
                              Sign = 1,
                              ExtraMatches = new List<KeyValuePair<string, string>>
                              {
                                  new KeyValuePair<string, string>(
                                      "unit", "unit")
                              } },
                          new AggregateTerm { Entity = "warehouse_issue",
                              MatchField = "item", ValueField = "qty_out",
                              Sign = -1,
                              ExtraMatches = new List<KeyValuePair<string, string>>
                              {
                                  new KeyValuePair<string, string>(
                                      "unit", "unit")
                              } }
                      }),
                    F("party", "از کی / به کی", "From / to"),
                    F("unit_price", "قیمت فی واحد (افغانی)", "Unit price (AFN)", "money"),
                    // Per-row received value, never cumulative
                    // remaining x this row's price (that repeated
                    // today's whole stock value on every movement
                    // row and rewrote old rows as stock moved).
                    F("total_value", "قیمت ورودی (افغانی)", "Received value (AFN)", "formula",
                      formula: "{qty_in}*{unit_price}"),
                    F("signature", "امضای معتمد", "Storekeeper signature"),
                    F("remarks", "ملاحظات", "Remarks")
                },
                Sample = Row("date", "1403/07/08", "item", "کاغذ A4 (نمونه)",
                             "unit", "بسته", "qty_in", 100, "qty_out", 35,
                             "party", "شعبه اداری (نمونه)", "unit_price", 250)
            },
            new SkillPrimitive
            {
                Id = "travel_expense", Category = "transaction",
                TitleFa = "سفر و مصارف", TitleEn = "Travel expenses",
                SheetFa = "سفرها", SheetEn = "Travel",
                When = "official travel: مقصد, کرایه, اقامت, خوراکه, مجموع, منظور",
                Keywords = new[] { "سفر دولتی", "مصارف سفر", "سفریه", "travel expense", "per diem" },
                Forbidden = "never invent سفریه rates; amounts are entered per حکم/منظوری",
                Fields = new[]
                {
                    F("id", "نمبر", "No.", "id"),
                    F("employee", "اسم کارمند", "Employee", "lookup",
                      lookupPrimitive: "gov_employee", lookupField: "name",
                      lookupAlternatives: new[] { "employee" }),
                    F("destination", "مقصد", "Destination"),
                    F("from_date", "از تاریخ", "From", "jalali-date"),
                    F("to_date", "تا تاریخ", "To", "jalali-date"),
                    F("transport", "کرایه ترانسپورت (افغانی)", "Transport (AFN)", "money", total: true),
                    F("lodging", "اقامت (افغانی)", "Lodging (AFN)", "money", total: true),
                    F("food", "سفریه و خوراکه (افغانی)", "Per diem & food (AFN)", "money", total: true),
                    F("other", "سایر مصارف (افغانی)", "Other (AFN)", "money", total: true),
                    F("total", "مجموع (افغانی)", "Total (AFN)", "formula",
                      formula: "{transport}+{lodging}+{food}+{other}", total: true),
                    F("advance", "پیشکی گرفته‌شده (افغانی)", "Advance taken (AFN)", "money", total: true),
                    F("balance", "مانده / قابل بازگشت (افغانی)", "Balance to return (AFN)", "formula",
                      formula: "{advance}-{total}", total: true),
                    F("approved", "منظور شده؟", "Approved?", "choice",
                      choicesFa: new[] { "منظور", "در انتظار", "رد" },
                      choicesEn: new[] { "Approved", "Pending", "Rejected" })
                },
                Sample = Row("employee", "محمد یوسف (نمونه)", "destination", "هرات",
                             "from_date", "1403/07/20", "to_date", "1403/07/23",
                             "transport", 6000, "lodging", 4500, "food", 3000,
                             "other", 500, "advance", 15000, "approved", "منظور")
            },
            new SkillPrimitive
            {
                Id = "cash_book", Category = "money",
                TitleFa = "دفتر نقدی", TitleEn = "Cash book",
                SheetFa = "دفتر نقدی", SheetEn = "Cash book",
                When = "cash received/paid register: رسیدات, دفتر نقدی, مانده صندوق",
                Keywords = new[] { "دفتر نقدی", "کتاب نقدی", "رسیدات", "cash book", "دفتر رسید" },
                Forbidden = "مانده نقدی is a cumulative formula per صندوق, never typed; one دفتر per currency — افغانی and دالر never share a مانده",
                Fields = new[]
                {
                    F("id", "نمبر", "No.", "id"),
                    F("date", "تاریخ", "Date", "jalali-date", required: true),
                    F("account", "صندوق / حساب", "Cash account", required: true),
                    F("receipt_no", "نمبر رسید", "Receipt no."),
                    F("description", "شرح", "Description"),
                    F("received", "دریافت (افغانی)", "Received (AFN)", "money", total: true),
                    F("paid_out", "پرداخت (افغانی)", "Paid out (AFN)", "money", total: true),
                    AggregateField("balance", "مانده نقدی (افغانی)",
                      "Cash balance (AFN)", null, "account",
                      new[]
                      {
                          new AggregateTerm { Entity = "cash_book",
                              MatchField = "account", ValueField = "received",
                              Sign = 1 },
                          new AggregateTerm { Entity = "cash_book",
                              MatchField = "account", ValueField = "paid_out",
                              Sign = -1 }
                      }),
                    F("registered_by", "ثبت‌کننده", "Registered by"),
                    F("remarks", "ملاحظات", "Remarks")
                },
                Sample = Row("date", "1403/07/15", "account", "صندوق اصلی (نمونه)",
                             "receipt_no", "۱۲۳", "description", "دریافت نمونه",
                             "received", 10000, "paid_out", 2500)
            },
            new SkillPrimitive
            {
                Id = "asset_register", Category = "thing",
                TitleFa = "ثبت دارایی‌های ثابت", TitleEn = "Fixed asset register",
                SheetFa = "دارایی‌ها", SheetEn = "Assets",
                When = "fixed assets register: دارایی ثابت, اموال دولتی, نمبر سریال, تحویل‌گیرنده",
                Keywords = new[] { "دارایی ثابت", "ثبت دارایی", "اموال دولتی", "asset register", "fixed assets", "ثبت اموال" },
                Forbidden = "never erase a دارایی row; حالت tracks فعال/در ترمیم/از کار افتاده/حذف‌شده and تحویل‌گیرنده is named",
                Fields = new[]
                {
                    F("id", "نمبر", "No.", "id"),
                    F("name", "نام دارایی", "Asset name", required: true),
                    F("serial", "نمبر سریال", "Serial no."),
                    F("kind", "نوع دارایی", "Asset type"),
                    F("branch", "شعبه / محل", "Branch / location"),
                    F("custodian", "تحویل‌گیرنده", "Custodian", "lookup",
                      lookupPrimitive: "gov_employee", lookupField: "name",
                      lookupAlternatives: new[] { "employee" }),
                    F("acquired_date", "تاریخ خرید / تحویل", "Acquired date", "jalali-date"),
                    F("value", "قیمت خرید (افغانی)", "Purchase value (AFN)", "money", total: true),
                    F("status", "حالت", "Status", "choice",
                      choicesFa: new[] { "فعال", "در ترمیم", "از کار افتاده", "حذف‌شده" },
                      choicesEn: new[] { "Active", "In repair", "Written off", "Deleted" }),
                    F("remarks", "ملاحظات", "Remarks")
                },
                Sample = Row("name", "کمپیوتر نمونه", "serial", "SN-نمونه",
                             "kind", "تجهیزات دفتری", "branch", "شعبه اداری (نمونه)",
                             "custodian", "محمد یوسف (نمونه)",
                             "acquired_date", "1403/01/15", "value", 45000,
                             "status", "فعال")
            },
            new SkillPrimitive
            {
                Id = "petition", Category = "transaction",
                TitleFa = "عریضه‌ها", TitleEn = "Petitions",
                SheetFa = "عریضه‌ها", SheetEn = "Petitions",
                When = "citizen petitions register: عریضه, عارض, ارجاع به شعبه, اجراات",
                Keywords = new[] { "عریضه", "عرایض", "petition", "petitions" },
                Forbidden = "every عریضه keeps نمبر + تاریخ + عارض + اجراات; never delete a row, mark اجرا شد/رد",
                Fields = new[]
                {
                    F("id", "نمبر", "No.", "id"),
                    F("date", "تاریخ", "Date", "jalali-date", required: true),
                    F("petitioner", "اسم عارض", "Petitioner", required: true),
                    F("father", "ولد", "Father's name (ولد)"),
                    F("phone", "شماره تماس", "Phone", "phone"),
                    F("subject", "موضوع عریضه", "Petition subject"),
                    F("branch", "شعبه ارجاع", "Referred to branch"),
                    F("status", "اجراات", "Action status", "choice",
                      choicesFa: new[] { "ثبت شد", "ارجاع به شعبه", "تحت اجرا", "اجرا شد", "رد" },
                      choicesEn: new[] { "Registered", "Referred", "In progress", "Done", "Rejected" }),
                    F("registered_by", "ثبت‌کننده", "Registered by"),
                    F("remarks", "ملاحظات", "Remarks")
                },
                Sample = Row("date", "1403/07/15", "petitioner", "عارض نمونه",
                             "father", "ولد نمونه", "phone", "0700 000 000",
                             "subject", "موضوع نمونه", "branch", "شعبه اداری",
                             "status", "ثبت شد", "registered_by", "ثبت‌کننده نمونه")
            },
            new SkillPrimitive
            {
                Id = "summary_metrics", Category = "summary",
                TitleFa = "گزارش کلی", TitleEn = "Summary",
                SheetFa = "گزارش", SheetEn = "Summary",
                When = "always: counts + money totals + قرض remaining on گزارش sheet",
                Keywords = new[] { "گزارش", "summary", "مجموع", "total", "آمار" },
                Forbidden = "summary numbers are code formulas (SUM/COUNTIF), never typed",
                Fields = new PrimitiveField[0],
                Sample = null
            }
        };

        public static readonly SkillPrimitive[] All =
            CoreAll.Concat(ExpandedPrimitives.All).ToArray();

        // Indexes over the compile-time catalogue, built once: ById was
        // a linear scan called per compose token / completion companion,
        // and Select re-lowered every keyword of every primitive on
        // every request. Keywords are treated as immutable catalogue
        // data (nothing mutates All after type initialization).
        private static readonly Dictionary<string, SkillPrimitive> PrimitiveById;
        private static readonly Dictionary<string, SkillPrimitive> PrimitiveAlias;
        private static readonly string[][] NormalizedJoinedKeywords;
        private static readonly AhoCorasick AsciiKeywordAutomaton;
        private static readonly int[] AsciiKeywordPrimitive;
        private static readonly int[] AsciiKeywordScore;
        private static readonly AhoCorasick NonAsciiKeywordAutomaton;
        private static readonly int[] NonAsciiKeywordPrimitive;
        private static readonly int[] NonAsciiKeywordScore;
        private static readonly string[][] WorkedExampleIds;
        private static readonly string[][] WorkedExampleWords;

        private static bool IsLowerAlnum(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
        }

        static CompositionPrimitives()
        {
            PrimitiveById = new Dictionary<string, SkillPrimitive>(
                StringComparer.OrdinalIgnoreCase);
            PrimitiveAlias = new Dictionary<string, SkillPrimitive>(
                StringComparer.OrdinalIgnoreCase);
            NormalizedJoinedKeywords = new string[All.Length][];
            var asciiPatterns = new List<string>();
            var asciiPrimitive = new List<int>();
            var asciiScore = new List<int>();
            var nonAsciiPatterns = new List<string>();
            var nonAsciiPrimitive = new List<int>();
            var nonAsciiScore = new List<int>();
            for (int i = 0; i < All.Length; i++)
            {
                if (!PrimitiveById.ContainsKey(All[i].Id))
                    PrimitiveById[All[i].Id] = All[i];
                var keywords = All[i].Keywords ?? new string[0];
                NormalizedJoinedKeywords[i] = new string[keywords.Length];
                for (int k = 0; k < keywords.Length; k++)
                {
                    string normalized =
                        SkillSelector.NormalizeText(keywords[k]);
                    string joinedKw = normalized.Replace(" ", "");
                    NormalizedJoinedKeywords[i][k] = joinedKw;
                    if (joinedKw.Length == 0) continue;
                    int score = joinedKw.Length >= 4 ? 3 : 2;
                    if (normalized.All(c => c < 128))
                    {
                        asciiPatterns.Add(normalized);
                        asciiPrimitive.Add(i); asciiScore.Add(score);
                    }
                    else
                    {
                        nonAsciiPatterns.Add(joinedKw);
                        nonAsciiPrimitive.Add(i); nonAsciiScore.Add(score);
                    }
                }
            }
            // Weak-model aliases: plurals/synonyms/transliterations and
            // exact Dari/English titles resolve to the canonical digit
            // ("customers", "vendor", "مشتریان", "وارده و صادره") so a
            // near-miss compose list builds instead of erroring. First
            // primitive wins a shared title (کارمندان sheet).
            foreach (var pair in PrimitiveAliases)
            {
                var target = PrimitiveById[pair[1]];
                if (!PrimitiveAlias.ContainsKey(pair[0]))
                    PrimitiveAlias[pair[0]] = target;
            }
            foreach (var primitive in All)
            {
                foreach (string title in new[]
                    { primitive.TitleFa, primitive.SheetFa,
                      primitive.TitleEn, primitive.SheetEn })
                {
                    if (string.IsNullOrWhiteSpace(title)) continue;
                    string joinedTitle = SkillSelector.NormalizeText(title)
                        .Replace(" ", "");
                    if (joinedTitle.Length > 0 &&
                        !PrimitiveAlias.ContainsKey(joinedTitle))
                        PrimitiveAlias[joinedTitle] = primitive;
                    string underscored = title.Trim().ToLowerInvariant()
                        .Replace('-', '_').Replace(' ', '_');
                    if (!PrimitiveAlias.ContainsKey(underscored))
                        PrimitiveAlias[underscored] = primitive;
                }
            }
            AsciiKeywordAutomaton = new AhoCorasick(asciiPatterns.ToArray());
            AsciiKeywordPrimitive = asciiPrimitive.ToArray();
            AsciiKeywordScore = asciiScore.ToArray();
            NonAsciiKeywordAutomaton =
                new AhoCorasick(nonAsciiPatterns.ToArray());
            NonAsciiKeywordPrimitive = nonAsciiPrimitive.ToArray();
            NonAsciiKeywordScore = nonAsciiScore.ToArray();
            WorkedExampleIds = new string[WorkedCompositions.Length][];
            WorkedExampleWords = new string[WorkedCompositions.Length][];
            for (int i = 0; i < WorkedCompositions.Length; i++)
            {
                WorkedExampleIds[i] = WorkedCompositions[i][1].Split('+');
                WorkedExampleWords[i] = WorkedCompositions[i][0].Split(' ')
                    .Where(w => w.Length >= 3)
                    .Select(w => SkillSelector.NormalizeText(w)
                        .Replace(" ", ""))
                    .Where(w => w.Length > 0).ToArray();
            }
        }

        // alias -> canonical digit id (weak-model spellings only; the
        // slice always teaches canonical ids).
        private static readonly string[][] PrimitiveAliases =
        {
            new[] { "client", "customer" }, new[] { "clients", "customer" },
            new[] { "vendor", "supplier" }, new[] { "vendors", "supplier" },
            new[] { "item", "product" }, new[] { "items", "product" },
            new[] { "goods", "product" }, new[] { "stock", "inventory" },
            new[] { "invoice", "sale" }, new[] { "invoices", "sale" },
            new[] { "staff", "employee" }, new[] { "worker", "employee" },
            new[] { "workers", "employee" },
            new[] { "govemployee", "gov_employee" },
            new[] { "government_employee", "gov_employee" },
            new[] { "civil_servant", "gov_employee" },
            new[] { "payroll", "gov_payroll" },
            new[] { "salary", "gov_payroll" },
            new[] { "archive", "archive_file" },
            new[] { "files", "archive_file" },
            new[] { "budget", "budget_allotment" },
            new[] { "tender", "procurement" },
            new[] { "warehouse", "warehouse_issue" },
            new[] { "store_register", "warehouse_issue" },
            new[] { "travel", "travel_expense" },
            new[] { "summary", "summary_metrics" },
            new[] { "report", "summary_metrics" },
            new[] { "cashbook", "cash_book" },
            new[] { "assets", "asset_register" },
            new[] { "fixed_assets", "asset_register" },
            new[] { "petitions", "petition" },
            new[] { "jobs", "service_job" },
            new[] { "repairs", "service_job" },
            new[] { "bookings", "appointment" },
            new[] { "patients", "patient_record" },
            new[] { "rooms", "property_room" },
            new[] { "properties", "property_room" },
            new[] { "books", "document" },
            new[] { "library", "document" },
            new[] { "credit", "payment" },
            new[] { "qarz", "payment" }
        };

        public static SkillPrimitive ById(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            string key = id.Trim().ToLowerInvariant()
                .Replace('-', '_').Replace(' ', '_');
            SkillPrimitive primitive;
            if (PrimitiveById.TryGetValue(key, out primitive))
                return primitive;
            if (PrimitiveAlias.TryGetValue(key, out primitive))
                return primitive;
            string joined = SkillSelector.NormalizeText(id)
                .Replace(" ", "");
            if (PrimitiveAlias.TryGetValue(joined, out primitive))
                return primitive;
            // Regular English plurals of canonical ids: customers,
            // sales, deliveries, expenses, leaves...
            foreach (string candidate in PluralForms(key))
            {
                if (PrimitiveById.TryGetValue(candidate, out primitive))
                    return primitive;
                if (PrimitiveAlias.TryGetValue(candidate, out primitive))
                    return primitive;
            }
            return null;
        }

        private static IEnumerable<string> PluralForms(string key)
        {
            if (key.EndsWith("ies") && key.Length > 3)
                yield return key.Substring(0, key.Length - 3) + "y";
            if (key.EndsWith("es") && key.Length > 2)
                yield return key.Substring(0, key.Length - 2);
            if (key.EndsWith("s") && key.Length > 1)
                yield return key.Substring(0, key.Length - 1);
        }

        /// <summary>Closest canonical digit for an unknown id (repair
        /// hint), or null when nothing is within edit distance 2.</summary>
        public static string SuggestId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            string key = id.Trim().ToLowerInvariant()
                .Replace('-', '_').Replace(' ', '_');
            string best = null;
            int bestDistance = 3;
            foreach (var primitive in All)
            {
                int limit = primitive.Id.Length >= 7 ? 2 : 1;
                if (Math.Abs(key.Length - primitive.Id.Length) > limit)
                    continue;
                int d = SkillSelector.EditDistance(key, primitive.Id, limit);
                if (d > 0 && d <= limit && d < bestDistance)
                { bestDistance = d; best = primitive.Id; }
            }
            return best;
        }

        /// <summary>
        /// Companion digits a composition needs to be a finished number:
        /// the right actor per transaction (purchase -> supplier, never
        /// customer; sale beside a supplier still needs its customer),
        /// product for sale/purchase/delivery/inventory lookups, staff
        /// for attendance/course/gov registers, and payment for قرض
        /// tracking on commercial transactions. Government-only
        /// compositions (وارده, عریضه, تحویلخانه...) get NO customer or
        /// payment sheet — money/status lives in the register itself.
        /// Shared by Select (slice) and the spec parser (weak-model
        /// compose lists), so both complete identically.
        /// </summary>
        public static List<string> CompanionIds(IEnumerable<string> ids,
            bool full = true)
        {
            var present = new HashSet<string>(
                (ids ?? Enumerable.Empty<string>())
                    .Where(i => i != null), StringComparer.OrdinalIgnoreCase);
            bool Has(params string[] wanted)
            { return wanted.Any(w => present.Contains(w)); }
            bool govOnly = IsGovOnlyComposition(present);
            var companions = new List<string>();
            void Add(string id)
            {
                if (!present.Contains(id) && !companions.Contains(id))
                    companions.Add(id);
            }
            bool customerWork = Has("sale", "rental", "order", "delivery",
                "service_job", "appointment", "course") ||
                (Has("document") && !govOnly) ||
                (Has("payment") && !govOnly &&
                 !Has("customer", "supplier", "employee", "gov_employee",
                      "patient_record"));
            if (customerWork) Add("customer");
            // Parser completion (full:false) adds only core companions:
            // staff/procurement-supplier sheets are slice-taught, and
            // forcing them in the parser would reshape golden templates
            // (correspondence = وارده+آرشیف+تأیید) and ministry specs.
            if (Has("purchase") || (full && Has("procurement")))
                Add("supplier");
            if (!full) { /* staff companions are Select-only */ }
            else if (Has("gov_payroll", "leave", "travel_expense") ||
                (Has("attendance", "approval") &&
                 present.Any(IsGovFamilyId)))
                Add("gov_employee");
            else if (Has("attendance", "approval", "course") &&
                     !present.Contains("gov_employee"))
                Add("employee");
            if (Has("sale", "purchase", "delivery", "inventory"))
                Add("product");
            bool moneyWork = Has("sale", "purchase", "rental", "order",
                    "delivery", "service_job", "appointment",
                    "patient_record", "course") ||
                (Has("document") && !govOnly);
            if (moneyWork && !govOnly) Add("payment");
            return companions;
        }

        public static string KnownIds
        {
            get { return string.Join(", ", All.Select(p => p.Id).ToArray()); }
        }

        /// <summary>
        /// Keyword/intent selection of the digits a request needs. Dari
        /// keywords match as substrings (ZWNJ/suffixes), ASCII on word
        /// boundaries — same rule as skill triggers. Transaction digits
        /// pull in their actor + money companions so the composition is
        /// never missing قرض tracking.
        /// </summary>
        /// <summary>Government-register digits: money lives in the register
        /// itself (قابل تادیه/مانده تخصیص), so completion must not force a
        /// customer payment sheet into correspondence/warehouse/payroll
        /// compositions. A commercial transaction digit overrides this.</summary>
        public static bool IsGovFamilyId(string id)
        {
            return id != null && (id.StartsWith("gov_") ||
                id == "correspondence" || id == "archive_file" ||
                id == "approval" || id == "warehouse_issue" ||
                id == "leave" || id == "budget_allotment" ||
                id == "procurement" || id == "travel_expense" ||
                id == "cash_book" || id == "asset_register" ||
                id == "petition");
        }

        public static bool IsGovOnlyComposition(IEnumerable<string> ids)
        {
            var list = ids.Where(i => i != null).ToList();
            return list.Any(IsGovFamilyId) &&
                   !list.Any(id => id == "sale" || id == "purchase" ||
                                   id == "rental" || id == "order" ||
                                   id == "service_job" || id == "delivery");
        }

        public static List<SkillPrimitive> Select(string requestText, int max = 7)
        {
            // Same normalization as skill triggers: Arabic-keyboard ي/ك,
            // ZWNJ/space/no-space variants, آ/ئ folding and diacritics
            // must select the same digits as canonical Dari. One
            // Aho-Corasick pass per script class over pre-normalized
            // keywords: non-ASCII joined-substring, ASCII word
            // boundaries with optional plural (TriggerMatches rules).
            string request = SkillSelector.NormalizeText(requestText);
            string joined = request.Replace(" ", "");
            var matched = new HashSet<int>();
            var scores = new int[All.Length];
            NonAsciiKeywordAutomaton.Scan(joined, (flat, end) =>
            {
                if (!matched.Add(flat)) return;
                scores[NonAsciiKeywordPrimitive[flat]] +=
                    NonAsciiKeywordScore[flat];
            });
            var matchedAscii = new HashSet<int>();
            AsciiKeywordAutomaton.Scan(request, (flat, end) =>
            {
                if (matchedAscii.Contains(flat)) return;
                int start = end - AsciiKeywordAutomaton.PatternLength(flat) + 1;
                bool leftOk = start == 0 || !IsLowerAlnum(request[start - 1]);
                if (!leftOk) return;
                int after = end + 1;
                bool rightOk = after >= request.Length ||
                    !IsLowerAlnum(request[after]) ||
                    (request[after] == 's' &&
                     (after + 1 >= request.Length ||
                      !IsLowerAlnum(request[after + 1]))) ||
                    (after + 1 < request.Length && request[after] == 'e' &&
                     request[after + 1] == 's' &&
                     (after + 2 >= request.Length ||
                      !IsLowerAlnum(request[after + 2])));
                if (!rightOk) return;
                matchedAscii.Add(flat);
                scores[AsciiKeywordPrimitive[flat]] += AsciiKeywordScore[flat];
            });
            var scored = new List<KeyValuePair<int, int>>();
            for (int i = 0; i < All.Length; i++)
                if (All[i].IsEntity && scores[i] > 0)
                    scored.Add(new KeyValuePair<int, int>(i, scores[i]));
            if (scored.Count == 0)
            {
                // Typo fallback (only when nothing matched exactly, so it
                // can never outvote a real keyword): "خیاتی" / "لابراتور"
                // / "rentl" still select their digit.
                var tokens = System.Text.RegularExpressions.Regex
                    .Split(request, "[^\\p{L}\\p{N}]+")
                    .Where(tok => tok.Length >= 5).Take(24).ToArray();
                for (int i = 0; i < All.Length; i++)
                {
                    if (!All[i].IsEntity) continue;
                    int best = 3;
                    foreach (string k in NormalizedJoinedKeywords[i])
                    {
                        if (k.Length < 5) continue;
                        int limit = k.Length >= 7 ? 2 : 1;
                        foreach (string token in tokens)
                        {
                            if (Math.Abs(token.Length - k.Length) > limit)
                                continue;
                            int d = SkillSelector.EditDistance(token, k, limit);
                            if (d > 0 && d <= limit && d < best) best = d;
                        }
                    }
                    if (best <= 2)
                        scored.Add(new KeyValuePair<int, int>(i, 4 - best));
                }
            }
            var selected = scored
                .OrderByDescending(s => s.Value)
                .ThenBy(s => s.Key)
                .Take(Math.Max(1, max))
                .Select(s => All[s.Key]).ToList();

            // employee and gov_employee share the کارمندان sheet: composing
            // both is a duplicate-sheet spec error. The gov digit wins
            // (attendance/approval/course lookups accept it as alternative).
            if (selected.Any(p => p.Id == "gov_employee"))
                selected.RemoveAll(p => p.Id == "employee");

            // Composition completion via the shared companion rules:
            // purchase pulls supplier+product (never a customer sheet),
            // a sale beside a supplier still pulls its customer, and
            // gov-only registers (وارده/عریضه/تحویلخانه) pull neither
            // customer nor payment.
            foreach (string companionId in
                     CompanionIds(selected.Select(p => p.Id)))
            {
                var companion = ById(companionId);
                if (companion != null &&
                    selected.All(p => p.Id != companion.Id))
                    selected.Add(companion);
            }
            // Completion companions are essential: truncation must drop the
            // lowest-scored optional digits, never payment/customer/product/
            // employee/gov_employee (payment used to be appended last and
            // then cut by Take(max + 2)).
            // Never teach a compose list the parser must reject:
            // max+2 = 9 exceeded MaxEntities (8), so following the
            // slice exactly burned a spec-repair attempt.
            int cap = Math.Min(Math.Max(1, max + 2),
                DatabaseSpecParser.MaxEntities);
            var essential = new HashSet<string>
                { "payment", "customer", "supplier", "product",
                  "employee", "gov_employee" };
            while (selected.Count > cap)
            {
                // Livestock beside product+inventory is the same
                // stock represented twice (the worked composition
                // is product+inventory+sale+purchase+expense):
                // drop the duplicate thing digit before expense,
                // mirroring RenderSlice's compose-list policy.
                // The generic money-first drop below cut expense
                // and the slice stopped teaching it.
                int drop = -1;
                if (selected.Any(p => p.Id == "product") &&
                    selected.Any(p => p.Id == "inventory"))
                    drop = selected.FindIndex(p => p.Id == "livestock");
                // Drop generic time/status/money digits before the
                // domain thing/actor digits (vehicle/inventory for a
                // repair workshop were cut while generic companions
                // stayed, so the slice stopped teaching the domain).
                for (int i = selected.Count - 1; i >= 0 && drop < 0; i--)
                    if (!essential.Contains(selected[i].Id) &&
                        selected[i].Category != "transaction" &&
                        selected[i].Category != "thing" &&
                        selected[i].Category != "actor")
                        drop = i;
                for (int i = selected.Count - 1; i >= 0 && drop < 0; i--)
                    if (!essential.Contains(selected[i].Id) &&
                        selected[i].Category != "transaction")
                        drop = i;
                for (int i = selected.Count - 1; i >= 0 && drop < 0; i--)
                    if (!essential.Contains(selected[i].Id)) drop = i;
                if (drop < 0) break; // all essential: keep, slice is token-bounded
                selected.RemoveAt(drop);
            }
            // Canonical digit order for the slice/compose skeleton:
            // actors -> things -> time -> transactions -> money ->
            // status, stable within a category, so lookups point
            // backwards and a weak model copies a sane sheet order.
            return selected
                .Select((p, i) => new { Primitive = p, Index = i })
                .OrderBy(x => CategoryRank(x.Primitive.Category))
                .ThenBy(x => x.Index)
                .Select(x => x.Primitive).ToList();
        }

        private static int CategoryRank(string category)
        {
            switch (category)
            {
                case "actor": return 0;
                case "thing": return 1;
                case "time": return 2;
                case "transaction": return 3;
                case "money": return 4;
                case "status": return 5;
                default: return 6;
            }
        }

        internal static bool KeywordMatches(string keyword, string requestText)
        {
            // One matcher for triggers and primitive keywords: Persian
            // substrings ignoring spaces/ZWNJ, ASCII word boundaries with
            // optional plural ("rentals"/"customers" select their digit;
            // the old boundary check rejected every English plural).
            return SkillSelector.TriggerMatches(keyword,
                SkillSelector.NormalizeText(requestText));
        }

        // Digits that name a domain by themselves: a noun-only request
        // ("خیاطی", "رخصتی", "کتابخانه") is a composition, while generic
        // money/actor nouns ("قرض", "فروش", "مشتری") stay with the
        // afghan-business pack routing instead of stealing it.
        private static readonly HashSet<string> DomainDigitIds =
            new HashSet<string>
            {
                "rental", "order", "service_job", "appointment", "course",
                "patient_record", "document", "property_room", "vehicle",
                "leave", "correspondence", "archive_file",
                "budget_allotment", "procurement", "warehouse_issue",
                "travel_expense", "gov_payroll", "gov_employee",
                "cash_book", "asset_register", "petition"
            };

        private static bool ContainsAny(string joined, params string[] words)
        {
            return words.Any(w => joined.Contains(
                SkillSelector.NormalizeText(w).Replace(" ", "")));
        }

        /// <summary>
        /// True when the request names a domain with NO template (or a
        /// known word used in a novel sense, e.g. هوتل اتاق‌ها = hotel
        /// rooms, not restaurant) — load_skill then returns the
        /// composition slice instead of a template skill. One specific
        /// digit is enough: "دیتابیس خیاطی بساز" and noun-only "خیاطی"
        /// used to fall through to the generic excel slice with no
        /// digits at all. A pure formula question ("فرمول مجموع فروش و
        /// قرض") is not a database composition and must not steal the
        /// excel-formulas routing.
        /// </summary>
        public static bool IsNovelDomain(string requestText)
        {
            if (string.IsNullOrWhiteSpace(requestText)) return false;
            var selected = Select(requestText);
            if (selected.Count == 0) return false;
            string joined = SkillSelector.NormalizeText(requestText)
                .Replace(" ", "");
            bool buildIntent = ContainsAny(joined,
                "دیتابیس", "سیستم", "جدول", "لیست", "ثبت", "بساز", "ایجاد",
                "دفتر", "database", "system", "table", "build", "create",
                "register", "records");
            bool formulaIntent = ContainsAny(joined,
                "فرمول", "formula", "محاسبه", "calculate", "calculation",
                "جمع کن", "اوسط", "average", "فیصد", "percentage");
            if (formulaIntent && !buildIntent) return false;

            var intent = AfghanIntent.Detect(requestText);
            if (intent.Template != null)
            {
                // A whole ministry office (3+ gov registers) composes
                // better than any single gov template.
                int govRegisters = selected.Count(p =>
                    p.Id == "correspondence" || p.Id == "warehouse_issue" ||
                    p.Id == "procurement" || p.Id == "budget_allotment" ||
                    p.Id == "archive_file" || p.Id == "leave" ||
                    p.Id == "travel_expense" || p.Id == "gov_payroll");
                if (govRegisters >= 3) return true;
                // Known word, novel sense: rooms/booking beats restaurant,
                // repair workshop beats mobile shop, lab beats clinic,
                // course beats school, leave beats plain attendance.
                bool novelSense =
                    (intent.Template == "restaurant" &&
                        ContainsAny(joined, "اتاق", "room", "رزرو", "عروسی")) ||
                    (intent.Template == "clinic" &&
                        ContainsAny(joined, "لابراتوار", "آزمایش", "lab")) ||
                    ((intent.Template == "attendance_payroll" ||
                      intent.Template == "school") &&
                        ContainsAny(joined, "کورس", "course")) ||
                    (intent.Template == "attendance_payroll" &&
                        ContainsAny(joined, "رخصتی", "leave")) ||
                    (intent.Template == "mobile_shop" &&
                        ContainsAny(joined, "ورکشاپ", "ترمیم موتر", "workshop"));
                if (!novelSense) return false;
            }
            if (buildIntent) return true;
            return selected.Any(p => DomainDigitIds.Contains(p.Id));
        }

        /// <summary>Novel-domain worked compositions (none is a template):
        /// request words -> the digits that compose it.</summary>
        public static readonly string[][] WorkedCompositions =
        {
            new[] { "کرایه موتر car rental", "customer+vehicle+rental+payment+expense" },
            new[] { "خیاطی tailoring", "customer+order+payment+expense" },
            new[] { "رهنمای معاملات real estate", "customer+property_room+rental+payment" },
            new[] { "هوتل hotel rooms", "customer+property_room+appointment+payment+expense" },
            new[] { "لابراتوار lab", "patient_record+payment+expense" },
            new[] { "چاپخانه printing", "customer+order+inventory+payment" },
            new[] { "سالون عروسی wedding hall", "customer+appointment+payment+expense" },
            new[] { "کورس آموزشی training course", "customer+employee+course+payment+attendance" },
            new[] { "زراعت farm", "supplier+product+inventory+sale+expense" },
            new[] { "مالداری livestock", "product+inventory+sale+purchase+expense" },
            new[] { "کتابخانه library", "customer+document+payment" },
            new[] { "ورکشاپ ترمیم repair workshop", "customer+vehicle+service_job+inventory+payment" },
            new[] { "دفتر نقدی cash book", "cash_book+expense" },
            new[] { "ثبت دارایی ثابت asset register", "gov_employee+asset_register+warehouse_issue" },
            new[] { "عریضه petition", "petition+archive_file+approval" }
        };

        /// <summary>
        /// Token-bounded composition slice for load_skill when the domain
        /// has no template: digits analogy, decomposition checklist, the
        /// selected primitives (fields/formulas/forbidden), 2-3 novel
        /// worked compositions and the compose-spec skeleton. Background,
        /// model-only; never exceeds maxChars. Budget cuts drop worked
        /// examples first, then the least-scored primitive lines — never
        /// the Build skeleton (a crowded request used to tail-truncate
        /// exactly the compose instruction the weak model must copy).
        /// </summary>
        public static string RenderSlice(string requestText, bool persian,
            int maxChars = 2600)
        {
            if (maxChars < 600) maxChars = 600;
            var selected = Select(requestText);
            if (selected.Count == 0)
                selected = new List<SkillPrimitive>
                    { ById("customer"), ById("sale"), ById("payment") };

            string header = "SKILL LOADED [composition — no template for this domain; " +
                          "compose it from primitives like digits 0-9 make any number: " +
                          "pick the pieces, code builds the rest]. " +
                          "مهارت ترکیبی بارگذاری شد؛ از بخش‌های آماده ترکیب بساز.";
            string decompose = "Decompose: 1) actors (who) 2) things (what) " +
                          "3) transactions (sale/order/rental/job) 4) money " +
                          "(قرض/پیش‌پرداخت/باقی‌مانده formula) 5) time " +
                          "(Jalali dates) 6) status choice. Order: actors/things " +
                          "first, transactions after (lookups point backwards). " +
                          "Dari headings with units; money (افغانی); never invent " +
                          "prices/rates — نمونه sample rows only. Ask ONE question " +
                          "only if a price/rate or the core transaction is unknown; " +
                          "otherwise proceed and state assumptions.";
            // The skeleton compose list must itself parse: the
            // spec caps entities at 8, but selection+companions
            // can reach 9 (livestock: product+inventory+livestock
            // +sale+purchase+expense+customer+supplier+payment).
            // Keep every digit taught above; the copyable compose
            // list drops the lowest-priority thing digits first,
            // never actors/transactions/money/essentials.
            var composeIds = selected
                .Select((p, i) => new { Primitive = p, Index = i })
                .OrderBy(x => x.Primitive.Category == "thing" &&
                    x.Primitive.Id != "product" &&
                    x.Primitive.Id != "inventory" ? 1 : 0)
                .ThenBy(x => x.Index)
                .Take(8)
                .OrderBy(x => x.Index)
                .Select(x => x.Primitive.Id).ToList();
            string build = "Build: call build_database ONCE with " +
                          "{\"spec\":{\"title\":\"دیتابیس ...\",\"language\":\"" +
                          (persian ? "fa" : "en") + "\",\"compose\":[" +
                          string.Join(",", composeIds.Select(id => "\"" + id + "\"").ToArray()) +
                          "]}} — or entities:[{\"primitive\":\"customer\"},...] " +
                          "adding extra fields/rows per entity. Code expands " +
                          "headings, formulas, lookups, design and گزارش summary. " +
                          "On SPEC ERRORS fix exactly what each error names " +
                          "(it quotes the primitive), max 3 retries.";
            // Budget tiers: field detail yields first, then examples;
            // every selected digit, its NEVER rule and the build
            // instruction are reserved and never truncated away (the old
            // tail-cut dropped payment + the build line exactly on wide
            // requests). Examples survive the key-only tier: they teach
            // domain digits keyword selection missed (vehicle/inventory
            // for a repair workshop, whose selected digits are generic
            // service/ticket ones) — dropping them with field detail
            // left that slice teaching no vehicle or stock sheet.
            for (int tier = 0; tier < 5; tier++)
            {
                var sb = new StringBuilder();
                sb.AppendLine(tier < 3 ? header
                    : "SKILL LOADED [composition — compose from primitives like digits 0-9].");
                if (tier < 2) sb.AppendLine(decompose);
                sb.AppendLine("Primitives for this request:");
                foreach (var p in selected)
                {
                    if (tier >= 3)
                    {
                        sb.AppendLine("- " + p.Id + " | NEVER: " + p.Forbidden);
                        continue;
                    }
                    string fields = tier == 0
                        ? string.Join(", ", p.Fields.Select(f =>
                            f.Key + ":" + f.Type +
                            (f.Formula != null ? "=" + f.Formula : "") +
                            (f.LookupPrimitive != null ? "->" + f.LookupPrimitive : ""))
                            .ToArray())
                        : string.Join(", ", p.Fields.Select(f => f.Key).ToArray());
                    sb.AppendLine("- " + p.Id + " (" +
                                  (persian ? p.TitleFa : p.TitleEn) +
                                  "): " + fields + " | NEVER: " + p.Forbidden);
                }
                if (tier <= 1)
                {
                    sb.AppendLine("Worked compositions (novel domains, copy the pattern):");
                    foreach (string[] example in PickExamples(requestText, selected))
                        sb.AppendLine("- " + example[0] + " -> compose [" +
                                      example[1].Replace("+", ", ") + "]");
                }
                sb.AppendLine(build);
                string result = sb.ToString().TrimEnd();
                if (result.Length <= maxChars) return result;
                if (tier == 4)
                {
                    // Smallest budget: header + digit ids + Build skeleton
                    // are reserved whole; NEVER lines yield, the compose
                    // instruction a weak model must copy never truncates.
                    string minimal = "SKILL LOADED [composition — compose from primitives like digits 0-9].\n" +
                        "Primitives: " +
                        string.Join(", ", selected.Select(p => p.Id).ToArray()) +
                        "\n" + build;
                    if (minimal.Length <= maxChars) return minimal;
                    int cut = minimal.LastIndexOf('\n', maxChars - 1);
                    return minimal.Substring(0,
                        cut > 200 ? cut : maxChars - 1).TrimEnd() + "…";
                }
            }
            return "";
        }

        private static List<string[]> PickExamples(
            string requestText, List<SkillPrimitive> selected)
        {
            string joined = SkillSelector.NormalizeText(requestText)
                .Replace(" ", "");
            var ids = new HashSet<string>(selected.Select(p => p.Id));
            return WorkedCompositions
                .Select((e, i) => new
                {
                    Example = e,
                    Score = WorkedExampleIds[i].Count(ids.Contains) +
                            (WorkedExampleWords[i].Any(w =>
                                joined.Contains(w)) ? 3 : 0)
                })
                .OrderByDescending(x => x.Score)
                .Take(3)
                .Select(x => x.Example)
                .ToList();
        }

        /// <summary>
        /// Builds a compose-spec JSON object from primitive ids (the weak
        /// model only lists digits). The spec parser expands it into a
        /// full validated DatabaseSpec.
        /// </summary>
        public static JObject ComposeSpecJson(string title, string language,
            IEnumerable<string> primitiveIds)
        {
            var compose = new JArray();
            foreach (string id in primitiveIds ?? Enumerable.Empty<string>())
                compose.Add(id);
            return new JObject
            {
                ["title"] = title ?? "",
                ["language"] = string.IsNullOrWhiteSpace(language) ? "fa" : language,
                ["compose"] = compose
            };
        }
    }
}
