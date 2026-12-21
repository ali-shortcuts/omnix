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
                AggregateBaseField = AggregateBaseField,
                AggregateSelfMatchField = AggregateSelfMatchField,
                AggregateTerms = AggregateTerms == null ? null
                    : new List<AggregateTerm>(AggregateTerms),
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
                        ValueField = "qty", Sign = 1 },
                    new AggregateTerm { Entity = "sale", MatchField = "item",
                        ValueField = "qty", Sign = -1,
                        ExcludeField = "status",
                        ExcludeValues = new[] { "لغو", "برگشتی", "Cancelled", "Returned" } }
                }
            };
        }

        private static PrimitiveField F(string key, string fa, string en,
            string type = "text", bool total = false, string formula = null,
            string lookupPrimitive = null, string lookupField = null,
            string[] choicesFa = null, string[] choicesEn = null,
            bool required = false, string[] lookupAlternatives = null)
        {
            return new PrimitiveField
            {
                Key = key, LabelFa = fa, LabelEn = en, Type = type,
                Total = total, Formula = formula,
                LookupPrimitive = lookupPrimitive, LookupField = lookupField,
                LookupPrimitiveAlternatives = lookupAlternatives,
                ChoicesFa = choicesFa, ChoicesEn = choicesEn,
                Required = required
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
            { "پرداخت‌شده", "قرضی", "نیمه‌پرداخت" };
        private static readonly string[] PayStatusEn =
            { "Paid", "On credit", "Part paid" };

        public static readonly SkillPrimitive[] All =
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
                Keywords = new[] { "جنس", "اجناس", "product", "item", "کالا", "محصول", "کتاب", "book" },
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
                Keywords = new[] { "انبار", "موجودی", "inventory", "stock", "گدام" },
                Forbidden = "remaining is a formula {stock_in}-{stock_out}, never typed",
                Fields = new[]
                {
                    F("item", "جنس", "Item", "lookup",
                      lookupPrimitive: "product", lookupField: "name", required: true),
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
                Keywords = new[] { "فروش", "sale", "بل", "invoice", "فاکتور", "خرید مشتری" },
                Forbidden = "total and balance are formulas; نرخ is a per-row snapshot so later price changes never rewrite old بل‌ها; برگشتی/لغو is a status, never erase the row",
                Fields = new[]
                {
                    F("date", "تاریخ", "Date", "jalali-date", required: true),
                    F("customer", "مشتری", "Customer", "lookup",
                      lookupPrimitive: "customer", lookupField: "name"),
                    F("item", "جنس", "Item", "lookup",
                      lookupPrimitive: "product", lookupField: "name"),
                    F("qty", "مقدار", "Quantity", "number", total: true),
                    F("rate", "نرخ فی واحد (افغانی)", "Rate (AFN)", "money"),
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
                Keywords = new[] { "خرید", "purchase", "خریداری", "واردات" },
                Forbidden = "supplier balance is a formula, never typed",
                Fields = new[]
                {
                    F("date", "تاریخ", "Date", "jalali-date", required: true),
                    F("supplier", "تأمین‌کننده", "Supplier", "lookup",
                      lookupPrimitive: "supplier", lookupField: "name"),
                    F("item", "جنس", "Item", "lookup",
                      lookupPrimitive: "product", lookupField: "name"),
                    F("qty", "مقدار", "Quantity", "number", total: true),
                    F("rate", "نرخ فی واحد (افغانی)", "Rate (AFN)", "money"),
                    F("total", "مجموع (افغانی)", "Total (AFN)", "formula",
                      total: true, formula: "{qty}*{rate}"),
                    F("paid", "پرداخت‌شده (افغانی)", "Paid (AFN)", "money", total: true),
                    F("balance", "باقی‌مانده (افغانی)", "Balance (AFN)", "formula",
                      total: true, formula: "{total}-{paid}")
                },
                Sample = Row("date", "1403/07/15", "supplier", "شرکت تجارتی نور",
                             "item", "نمونه جنس", "qty", 50, "rate", 80, "paid", 3000)
            },
            new SkillPrimitive
            {
                Id = "payment", Category = "money",
                TitleFa = "پرداخت‌ها و قرض", TitleEn = "Payments & credit",
                SheetFa = "پرداخت‌ها", SheetEn = "Payments",
                When = "money in/out over time: قرض, پیش‌پرداخت, installments, باقی‌مانده",
                Keywords = new[] { "قرض", "پرداخت", "payment", "باقی‌مانده", "پیش‌پرداخت", "قسط", "installment", "credit", "پول", "فیس", "fee" },
                Forbidden = "a system with money but no باقی‌مانده formula is wrong; never sum افغانی and دالر together",
                Fields = new[]
                {
                    F("date", "تاریخ", "Date", "jalali-date", required: true),
                    F("customer", "مشتری", "Customer", "lookup",
                      lookupPrimitive: "customer", lookupField: "name"),
                    F("amount_due", "مبلغ قابل پرداخت (افغانی)", "Amount due (AFN)", "money", total: true),
                    F("paid", "پرداخت‌شده (افغانی)", "Paid (AFN)", "money", total: true),
                    F("balance", "باقی‌مانده (افغانی)", "Balance (AFN)", "formula",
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
                Keywords = new[] { "مصرف", "مصارف", "expense", "هزینه", "کرایه دکان", "برق" },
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
                Keywords = new[] { "نوبت", "رزرو", "appointment", "booking", "ملاقات", "سالون", "عروسی", "wedding", "hall" },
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
                Keywords = new[] { "کرایه", "rental", "rent", "اجاره", "کرایه موتر", "car rental", "رهن" },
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
                Keywords = new[] { "تحویل", "توزیع", "delivery", "باربری", "ارسال", "حمل" },
                Forbidden = "delivered qty never exceeds ordered qty silently; status tracks it",
                Fields = new[]
                {
                    F("date", "تاریخ", "Date", "jalali-date", required: true),
                    F("customer", "مشتری", "Customer", "lookup",
                      lookupPrimitive: "customer", lookupField: "name"),
                    F("item", "جنس", "Item", "lookup",
                      lookupPrimitive: "product", lookupField: "name"),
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
                Keywords = new[] { "ترمیم", "ورکشاپ", "repair", "workshop", "خدمت", "service", "میکانیک" },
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
                Keywords = new[] { "موتر", "vehicle", "car", "پلیت", "موتر فروشی", "ترانسپورت", "transport" },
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
                Keywords = new[] { "اتاق", "room", "خانه", "ملکیت", "رهنمای معاملات", "real estate", "هوتل", "hotel", "آپارتمان", "دکان کرایه" },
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
                Keywords = new[] { "کورس", "course", "آموزشی", "صنف", "class", "training", "انگلیسی", "کمپیوتر" },
                Forbidden = "فیس per student is an input; collected fees live in payment",
                Fields = new[]
                {
                    F("name", "نام کورس", "Course name", required: true),
                    F("teacher", "استاد", "Teacher", "lookup",
                      lookupPrimitive: "employee", lookupField: "name"),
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
                Keywords = new[] { "مریض", "patient", "لابراتوار", "lab", "آزمایش", "معاینه", "سابقه" },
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
                      lookupPrimitive: "gov_employee", lookupField: "name"),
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
                      choicesFa: new[] { "پرداخت‌شده", "پرداخت‌نشده" },
                      choicesEn: new[] { "Paid", "Unpaid" }),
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
                      lookupPrimitive: "gov_employee", lookupField: "name"),
                    F("leave_type", "نوع رخصتی", "Leave type", "choice",
                      choicesFa: new[] { "تفریحی", "مریضی", "ضروری", "بدون معاش", "حج", "ولادی" },
                      choicesEn: new[] { "Recreational", "Sick", "Urgent", "Unpaid", "Hajj", "Maternity" }),
                    F("from_date", "از تاریخ", "From", "jalali-date"),
                    F("to_date", "تا تاریخ", "To", "jalali-date"),
                    F("days", "تعداد روز", "Days", "number", total: true),
                    F("entitlement", "استحقاق سالانه (روز)", "Annual entitlement (days)", "number"),
                    F("remaining", "مانده رخصتی (روز)", "Leave remaining (days)", "formula",
                      formula: "{entitlement}-{days}"),
                    F("approved", "منظور شده؟", "Approved?", "choice",
                      choicesFa: new[] { "منظور", "در انتظار", "رد" },
                      choicesEn: new[] { "Approved", "Pending", "Rejected" }),
                    F("remarks", "ملاحظات", "Remarks")
                },
                Sample = Row("employee", "محمد یوسف (نمونه)", "leave_type", "تفریحی",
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
                      choicesFa: new[] { "اعلان", "ارزیابی", "منظور", "قرارداد", "تسلیم شده" },
                      choicesEn: new[] { "Announced", "Evaluation", "Approved", "Contracted", "Delivered" }),
                    F("remarks", "ملاحظات", "Remarks")
                },
                Sample = Row("date", "1403/07/12", "item", "قرطاسیه (نمونه)",
                             "method", "درخواست نرخ‌گیری", "supplier", "تأمین‌کننده نمونه",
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
                    F("unit", "واحد", "Unit"),
                    F("qty_in", "تحویل گرفته‌شده", "Received in", "number", total: true),
                    F("qty_out", "تسلیم داده‌شده", "Issued out", "number", total: true),
                    F("remaining", "موجودی", "On hand", "formula",
                      formula: "{qty_in}-{qty_out}", total: true),
                    F("party", "از کی / به کی", "From / to"),
                    F("unit_price", "قیمت فی واحد (افغانی)", "Unit price (AFN)", "money"),
                    F("total_value", "مجموع قیمت (افغانی)", "Total value (AFN)", "formula",
                      formula: "{remaining}*{unit_price}", total: true),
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
                      lookupPrimitive: "gov_employee", lookupField: "name"),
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

        public static SkillPrimitive ById(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            string key = id.Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
            return All.FirstOrDefault(p =>
                string.Equals(p.Id, key, StringComparison.OrdinalIgnoreCase));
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
                id == "procurement" || id == "travel_expense");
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
            string request = (requestText ?? "").ToLowerInvariant();
            var scored = new List<KeyValuePair<SkillPrimitive, int>>();
            foreach (var primitive in All)
            {
                if (!primitive.IsEntity) continue;
                int score = 0;
                foreach (string keyword in primitive.Keywords)
                    if (KeywordMatches(keyword, request))
                        score += keyword.Length >= 4 ? 3 : 2;
                if (score > 0)
                    scored.Add(new KeyValuePair<SkillPrimitive, int>(primitive, score));
            }
            var selected = scored
                .OrderByDescending(s => s.Value)
                .ThenBy(s => Array.IndexOf(All, s.Key))
                .Take(Math.Max(1, max))
                .Select(s => s.Key).ToList();

            // Composition completion: a transaction without its actor or
            // without money tracking is an unfinished number.
            bool hasTransaction = selected.Any(p => p.Category == "transaction" ||
                                                   p.Id == "appointment" ||
                                                   p.Id == "patient_record");
            if (hasTransaction && selected.All(p => p.Id != "customer") &&
                selected.All(p => p.Category != "actor"))
                selected.Insert(0, ById("customer"));
            if (selected.Any(p => p.Id == "inventory") &&
                selected.All(p => p.Id != "product"))
                selected.Insert(0, ById("product"));
            if (selected.Any(p => p.Id == "gov_payroll" || p.Id == "leave" ||
                                  p.Id == "travel_expense") &&
                selected.All(p => p.Id != "gov_employee"))
                selected.Insert(0, ById("gov_employee"));
            if (selected.Any(p => p.Id == "attendance" || p.Id == "approval") &&
                selected.All(p => p.Id != "employee") &&
                selected.All(p => p.Id != "gov_employee"))
                // Gov context (بست/وزارت/معاش دولتی in the selection) takes
                // gov_employee, not a duplicate plain employee sheet.
                selected.Insert(0, ById(selected.Any(p =>
                    p.Id.StartsWith("gov_") || p.Id == "leave" ||
                    p.Id == "correspondence" || p.Id == "warehouse")
                    ? "gov_employee" : "employee"));
            bool govOnly = IsGovOnlyComposition(selected.Select(p => p.Id));
            if (hasTransaction && !govOnly && selected.All(p => p.Id != "payment"))
                selected.Add(ById("payment"));
            // Completion companions are essential: truncation must drop the
            // lowest-scored optional digits, never payment/customer/product/
            // employee/gov_employee (payment used to be appended last and
            // then cut by Take(max + 2)).
            int cap = Math.Max(1, max + 2);
            var essential = new HashSet<string>
                { "payment", "customer", "product", "employee", "gov_employee" };
            while (selected.Count > cap)
            {
                int drop = -1;
                for (int i = selected.Count - 1; i >= 0; i--)
                    if (!essential.Contains(selected[i].Id) &&
                        selected[i].Category != "transaction")
                    { drop = i; break; }
                if (drop < 0)
                    for (int i = selected.Count - 1; i >= 0; i--)
                        if (!essential.Contains(selected[i].Id)) { drop = i; break; }
                if (drop < 0) break; // all essential: keep, slice is token-bounded
                selected.RemoveAt(drop);
            }
            return selected;
        }

        internal static bool KeywordMatches(string keyword, string loweredRequest)
        {
            if (string.IsNullOrEmpty(keyword) || loweredRequest.Length == 0)
                return false;
            string k = keyword.ToLowerInvariant();
            if (k.Any(c => c >= 128)) return loweredRequest.Contains(k);
            int at = 0;
            while ((at = loweredRequest.IndexOf(k, at, StringComparison.Ordinal)) >= 0)
            {
                bool leftOk = at == 0 || !char.IsLetterOrDigit(loweredRequest[at - 1]);
                int end = at + k.Length;
                bool rightOk = end >= loweredRequest.Length ||
                               !char.IsLetterOrDigit(loweredRequest[end]);
                if (leftOk && rightOk) return true;
                at++;
            }
            return false;
        }

        /// <summary>
        /// True when the request names a domain with NO template (or a
        /// known word used in a novel sense, e.g. هوتل اتاق‌ها = hotel
        /// rooms, not restaurant) but at least two primitives match —
        /// load_skill then returns the composition slice instead of a
        /// template skill.
        /// </summary>
        public static bool IsNovelDomain(string requestText)
        {
            if (string.IsNullOrWhiteSpace(requestText)) return false;
            if (Select(requestText).Count < 2) return false;
            var intent = AfghanIntent.Detect(requestText);
            if (intent.Template == null) return true;
            string text = requestText.ToLowerInvariant();
            // Known word, novel sense: rooms/booking beats restaurant,
            // repair workshop beats mobile shop, library beats book shop.
            if (intent.Template == "restaurant" &&
                (text.Contains("اتاق") || text.Contains("room") ||
                 text.Contains("رزرو")))
                return true;
            if (intent.Template == "clinic" &&
                (text.Contains("لابراتوار") || text.Contains("آزمایش") ||
                 text.Contains("lab")))
                return true;
            if ((intent.Template == "attendance_payroll" ||
                 intent.Template == "school") &&
                (text.Contains("کورس") || text.Contains("course")))
                return true;
            if (intent.Template == "mobile_shop" &&
                (text.Contains("ورکشاپ") || text.Contains("ترمیم موتر") ||
                 text.Contains("workshop")))
                return true;
            return false;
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
            new[] { "ورکشاپ ترمیم repair workshop", "customer+vehicle+service_job+inventory+payment" }
        };

        /// <summary>
        /// Token-bounded composition slice for load_skill when the domain
        /// has no template: digits analogy, decomposition checklist, the
        /// selected primitives (fields/formulas/forbidden), 2-3 novel
        /// worked compositions and the compose-spec skeleton. Background,
        /// model-only; never exceeds maxChars.
        /// </summary>
        public static string RenderSlice(string requestText, bool persian,
            int maxChars = 2600)
        {
            if (maxChars < 600) maxChars = 600;
            var selected = Select(requestText);
            if (selected.Count == 0)
                selected = new List<SkillPrimitive>
                    { ById("customer"), ById("sale"), ById("payment") };

            var sb = new StringBuilder();
            sb.AppendLine("SKILL LOADED [composition — no template for this domain; " +
                          "compose it from primitives like digits 0-9 make any number: " +
                          "pick the pieces, code builds the rest]. " +
                          "مهارت ترکیبی بارگذاری شد؛ از بخش‌های آماده ترکیب بساز.");
            sb.AppendLine("Decompose: 1) actors (who) 2) things (what) " +
                          "3) transactions (sale/order/rental/job) 4) money " +
                          "(قرض/پیش‌پرداخت/باقی‌مانده formula) 5) time " +
                          "(Jalali dates) 6) status choice. Order: actors/things " +
                          "first, transactions after (lookups point backwards). " +
                          "Dari headings with units; money (افغانی); never invent " +
                          "prices/rates — نمونه sample rows only. Ask ONE question " +
                          "only if a price/rate or the core transaction is unknown; " +
                          "otherwise proceed and state assumptions.");
            sb.AppendLine("Primitives for this request:");
            foreach (var p in selected)
            {
                string fields = string.Join(", ", p.Fields.Select(f =>
                    f.Key + ":" + f.Type +
                    (f.Formula != null ? "=" + f.Formula : "") +
                    (f.LookupPrimitive != null ? "->" + f.LookupPrimitive : ""))
                    .ToArray());
                sb.AppendLine("- " + p.Id + " (" + (persian ? p.TitleFa : p.TitleEn) +
                              "): " + fields + " | NEVER: " + p.Forbidden);
            }
            sb.AppendLine("Worked compositions (novel domains, copy the pattern):");
            foreach (string[] example in PickExamples(requestText, selected))
                sb.AppendLine("- " + example[0] + " -> compose [" +
                              example[1].Replace("+", ", ") + "]");
            sb.AppendLine("Build: call build_database ONCE with " +
                          "{\"spec\":{\"title\":\"دیتابیس ...\",\"language\":\"" +
                          (persian ? "fa" : "en") + "\",\"compose\":[" +
                          string.Join(",", selected.Select(p => "\"" + p.Id + "\"").ToArray()) +
                          "]}} — or entities:[{\"primitive\":\"customer\"},...] " +
                          "adding extra fields/rows per entity. Code expands " +
                          "headings, formulas, lookups, design and گزارش summary. " +
                          "On SPEC ERRORS fix exactly what each error names " +
                          "(it quotes the primitive), max 3 retries.");
            string result = sb.ToString().TrimEnd();
            if (result.Length > maxChars)
            {
                int cut = result.LastIndexOf('\n', maxChars - 1);
                result = result.Substring(0, cut > 200 ? cut : maxChars - 1).TrimEnd() + "…";
            }
            return result;
        }

        private static List<string[]> PickExamples(
            string requestText, List<SkillPrimitive> selected)
        {
            string request = (requestText ?? "").ToLowerInvariant();
            var ids = new HashSet<string>(selected.Select(p => p.Id));
            return WorkedCompositions
                .Select(e => new
                {
                    Example = e,
                    Score = e[1].Split('+').Count(ids.Contains) +
                            (e[0].Split(' ').Any(w => w.Length >= 3 &&
                                request.Contains(w.ToLowerInvariant())) ? 3 : 0)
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
