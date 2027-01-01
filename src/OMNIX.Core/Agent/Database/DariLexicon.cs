using System;
using System.Collections.Generic;
using System.Linq;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Dari register lexicon: the canonical Afghan words used as headings
    /// in offices, shops, schools and clinics, with the variants,
    /// spellings and transliterations users actually type. Every
    /// primitive/template heading comes from this vocabulary; the spec
    /// validator rejects forbidden Iranian/foreign substitutes
    /// (AfghanIntent.ForbiddenTerms) and NormalizeHeading maps a typed
    /// variant to the canonical heading. Sources and coverage honesty:
    /// docs/DARI-LEXICON.md.
    /// </summary>
    public sealed class LexiconEntry
    {
        public string Canonical;    // canonical Dari heading
        public string English;
        public string[] Variants;   // spellings/transliterations users type
        public string UsedIn;       // where the heading appears
    }

    public static class DariLexicon
    {
        private static LexiconEntry E(string canonical, string english,
            string usedIn, params string[] variants)
        {
            return new LexiconEntry
            {
                Canonical = canonical, English = english,
                UsedIn = usedIn, Variants = variants
            };
        }

        public static readonly LexiconEntry[] Entries =
        {
            E("نمبر", "number", "every register", "شماره", "نمبر مسلسل", "number", "no"),
            E("تاریخ", "date", "every register", "تاریخ ثبت", "date", "tarikh"),
            E("اسم", "name", "person registers", "نام", "name", "ism"),
            E("ولد", "son of (father's name)", "identity/disambiguation", "نام پدر", "ولدیت", "father name"),
            E("سکونت", "residence", "identity", "محل سکونت", "آدرس", "residence"),
            E("تذکره", "national ID card", "identity", "نمبر تذکره", "شناسنامه", "tazkira", "id card"),
            E("امضا", "signature", "sign-off", "امضاء", "signature", "imza"),
            E("مهر", "stamp/seal", "sign-off", "مهر اداره", "stamp", "muhr"),
            E("ملاحظات", "remarks", "every register", "توضیحات", "یادداشت", "remarks", "notes"),
            E("مجموع", "total", "money/quantity", "جمع", "مجموعه", "total", "majmu"),
            E("باقی", "remaining balance", "money", "باقی‌مانده", "باقیمانده", "balance", "baqi"),
            E("قرض", "debt/credit", "money", "قرضه", "بدهی", "debt", "qarz"),
            E("رسید", "receipt", "money", "رسید پول", "receipt", "rasid"),
            E("بل", "bill/invoice", "money", "بل فروش", "فاکتور", "فیش", "bill", "invoice"),
            E("تحویل", "handed over / received into store", "warehouse", "تحویلی", "received"),
            E("تسلیم", "delivered out", "warehouse/delivery", "تسلیمی", "delivered"),
            E("موجودی", "stock on hand", "inventory", "موجود", "stock", "mawjud"),
            E("حاضری", "attendance", "attendance", "حاضر", "attendance", "hazeri"),
            E("غیابت", "absence", "attendance", "غایب", "absence"),
            E("رخصتی", "leave", "attendance/payroll", "مرخصی", "leave", "rukhsati"),
            E("بست", "grade/post (civil service)", "government payroll", "grade", "bast"),
            E("قدم", "step within grade", "government payroll", "step", "qadam"),
            E("معاش", "salary", "payroll", "حقوق", "salary", "maash"),
            E("کسرات", "deductions", "payroll", "کسورات", "deductions"),
            E("امتیازات", "allowances", "payroll", "امتیاز", "allowances"),
            E("مالیات", "tax", "payroll", "مالیه", "tax"),
            E("تقاعد", "pension/retirement", "payroll", "بازنشستگی", "pension"),
            E("وارده", "incoming (correspondence)", "correspondence", "مکتوب وارده", "incoming"),
            E("صادره", "outgoing (correspondence)", "correspondence", "مکتوب صادره", "outgoing"),
            E("مکتوب", "official letter", "correspondence", "نامه رسمی", "letter", "maktub"),
            E("حکم", "order/decree", "government", "فرمان", "order", "hukm"),
            E("منظور", "approved", "approval", "منظوری", "approved", "manzur"),
            E("اجراات", "actions taken / processing", "correspondence", "اجراآت", "اجرا", "actions"),
            E("شعبه", "branch/section", "government office", "بخش", "branch", "shuba"),
            E("ریاست", "directorate", "government office", "اداره", "directorate", "riyasat"),
            E("وزارت", "ministry", "government office", "ministry", "wizarat"),
            E("دوسیه", "file/dossier", "archive", "پرونده", "file", "dosya"),
            E("آرشیف", "archive", "archive", "بایگانی", "archive"),
            E("تخصیص", "budget allotment", "budget", "بودجه", "allotment"),
            E("تدارکات", "procurement", "procurement", "خریداری", "procurement"),
            E("تحویلخانه", "government store/warehouse", "warehouse", "store", "warehouse"),
            E("اجناس", "goods/items", "warehouse/inventory", "جنس", "کالا", "goods"),
            E("ثبت", "registration/entry", "every register", "ثبت‌کننده", "registered"),
            E("فی", "per unit (price each)", "sale/purchase", "قیمت فی", "per unit"),
            E("نرخ", "rate/price", "sale/purchase", "قیمت", "rate", "price", "narkh"),
            E("مقدار", "quantity", "quantity", "تعداد", "quantity"),
            E("واحد", "unit", "quantity", "واحد اندازه", "unit"),
            E("فروش", "sale", "sale", "فروخته", "sale"),
            E("خرید", "purchase", "purchase", "خریداری", "purchase"),
            E("مشتری", "customer", "sale", "خریدار", "customer", "mushtari"),
            E("دکاندار", "shopkeeper", "shop", "shopkeeper"),
            E("شاگرد", "student/pupil", "school/course", "دانش‌آموز", "student", "shagird"),
            E("استاد", "teacher", "school/course", "معلم", "teacher", "ustad"),
            E("مریض", "patient", "clinic/lab", "بیمار", "patient", "mariz"),
            E("داکتر", "doctor", "clinic", "پزشک", "doctor", "daaktar"),
            E("نسخه", "prescription", "clinic/pharmacy", "prescription"),
            E("دوا", "medicine", "pharmacy", "دارو", "medicine", "dawa"),
            E("کرایه", "rent/fare", "rental/transport", "اجاره", "rent", "fare", "kiraya"),
            E("گروی", "mortgage/pledge (property)", "real estate", "رهن", "mortgage", "grawi"),
            E("فیس", "fee", "course/clinic", "شهریه", "fee", "fees"),
            E("جریمه", "fine/penalty", "money", "fine"),
            E("تخفیف", "discount", "sale", "discount"),
            E("بیعانه", "advance/deposit", "sale/rental", "پیش‌پرداخت", "advance", "deposit"),
            E("ضمانت", "guarantee", "credit/rental", "ضامن", "guarantee"),
            E("شاهد", "witness", "contracts", "witness"),
            E("افغانی", "afghani (AFN)", "money", "افغانی‌", "afn", "afghani"),
            E("دالر", "dollar (USD)", "money", "دلار", "dollar", "usd"),
            E("موتر", "car/vehicle", "vehicle", "خودرو", "ماشین", "car", "motar"),
            E("دکان", "shop", "shop", "مغازه", "دوکان", "shop", "dokan"),
            E("مکتب", "school", "school", "مدرسه", "school", "maktab"),
            E("شفاخانه", "hospital", "clinic", "بیمارستان", "hospital", "shifakhana"),
            E("دواخانه", "pharmacy", "pharmacy", "داروخانه", "pharmacy", "dawakhana"),
            E("تانگ تیل", "fuel station", "fuel", "بنزین فروشی", "پمپ بنزین", "fuel station", "tang tel"),
            E("خوراکه", "foodstuffs/groceries", "grocery", "مواد غذایی", "groceries", "khoraka"),
            E("رستورانت", "restaurant", "restaurant", "رستوران", "restaurant"),
            E("موبایل", "mobile phone", "mobile shop", "تلفن همراه", "mobile"),
            E("پوهنتون", "university", "education", "دانشگاه", "university"),
            E("تخلص", "surname", "identity", "نام خانوادگی", "takhalos"),
            E("شهرت", "personal particulars", "identity block", "shohrat"),
            E("صنف", "class/grade", "school", "کلاس", "sinf"),
            E("متعلم", "student (official form term)", "school", "دانش‌آموز"),
            E("محصل", "university student", "university", "دانشجو"),
            E("پوهنځی", "faculty", "university", "دانشکده"),
            E("گدام", "store-room (shop)", "inventory", "انبار", "godam"),
            E("کلدار", "Pakistani rupee (PKR)", "money", "kaldar"),
            E("پیشکی", "advance (spoken Afghan)", "money/payroll", "pishaki"),
            E("غیرحاضری", "absence (register heading)", "attendance", "غیبت"),
            E("پطرول", "petrol", "fuel", "بنزین"),
            E("دیزل", "diesel", "fuel", "گازوئیل"),
            E("تیل", "fuel/oil", "fuel", "نفت", "سوخت"),
            E("تیلفون", "telephone", "contact", "تلفن"),
            E("نرس", "nurse", "clinic", "پرستار"),
            E("عاجل", "emergency/urgent", "clinic", "اورژانس"),
            E("شاروالی", "municipality", "government", "شهرداری"),
            E("ولایت", "province", "geography", "استان"),
            E("ولسوالی", "district", "geography", "شهرستان"),
            E("منظوری", "approval", "approval", "منظور"),
            E("پیشنهاد", "proposal seeking approval", "government", "pishnahad", "وړاندیز"),
            E("استعلام", "official inquiry", "government", "istalam"),
            E("استعلام قیمت", "price inquiry", "government", "نرخ‌گیری"),
            E("تقدیرنامه", "certificate of appreciation", "government", "taqdirnama", "ستاینلیک"),
            E("قرارداد", "contract", "legal", "qarardad", "تړون"),
            E("معرفی‌نامه", "introduction letter", "government", "marifinama", "پېژندلیک"),
            E("درخواست رخصتی", "leave request", "government", "leave application", "د رخصتۍ غوښتنلیک"),
            E("دعوت‌نامه", "invitation letter", "correspondence", "dawatnama", "بلنلیک"),
            E("اطلاعیه", "official notice", "government", "etelaiya", "خبرتیا"),
            E("استعفانامه", "resignation letter", "government", "estefanama", "د استعفا لیک"),
            E("درخواست وظیفه", "job application", "government", "darkhast-e wazifa", "عریضه استخدام", "د دندې غوښتنلیک"),
            E("تعهدنامه", "commitment letter", "government", "tahodnama", "ژمنلیک"),
            E("ضمانت‌نامه", "guarantee letter", "government", "zamanatnama", "ضمانت نامه", "ضمانت‌لیک"),
            E("مرسل", "sender", "correspondence", "mursal"),
            E("مصارف", "expenses", "money", "masarif"),
            E("مفاد", "profit", "money", "mafad"),
            E("طلب", "receivable", "money", "talab"),
            E("تصفیه", "settlement/clearing", "money", "tasfiya"),
            // Headings the primitives/templates actually print: canonical
            // here so NormalizeHeading returns the printed heading, not
            // a shorter synonym (پیش‌پرداخت, not بیعانه; باقی‌مانده,
            // not باقی).
            E("باقی‌مانده", "remaining balance (heading)", "money", "باقیمانده"),
            E("پیش‌پرداخت", "advance payment (heading)", "money", "پیش پرداخت", "پیشپرداخت"),
            E("شماره تماس", "phone number (heading)", "contact", "تماس", "نمبر تماس"),
            E("ثبت‌کننده", "registered by", "audit", "ثبت کننده"),
            E("تاریخ ثبت", "registration date", "audit"),
            E("مرسل‌الیه", "recipient (correspondence)", "correspondence", "مرسل الیه"),
            E("تعداد ضمایم", "attachments/enclosures", "correspondence", "ضمایم"),
            E("معتمد", "storekeeper (تحویلخانه)", "warehouse"),
            E("امضای معتمد", "storekeeper signature", "warehouse"),
            E("قابل تادیه", "net payable", "payroll"),
            E("مجموع استحقاق", "gross entitlement", "payroll"),
            E("اصل معاش", "base salary", "payroll", "معاش اصلی"),
            E("مانده", "balance carried (رخصتی/تخصیص/نقدی)", "registers"),
            E("مانده رخصتی", "leave remaining", "leave"),
            E("مانده نقدی", "cash balance", "cash book"),
            E("برگشتی", "returned (status)", "sale/purchase", "برگشت"),
            E("لغو", "cancelled (status)", "registers", "لغوشده"),
            E("حاضر", "present (status)", "attendance"),
            E("غیرحاضر", "absent (status)", "attendance"),
            E("عارض", "petitioner", "petition"),
            E("اسم عارض", "petitioner name (heading)", "petition"),
            E("عریضه", "petition", "petition", "عرایض"),
            E("دفتر نقدی", "cash book", "money", "کتاب نقدی", "رسیدات"),
            E("دارایی ثابت", "fixed asset", "asset register", "اموال دولتی"),
            E("دارایی‌ها", "assets (sheet)", "asset register"),
            E("صندوق", "cash box/account", "cash book"),
            E("شرح", "description", "registers"),
            E("دریافت", "received (cash in)", "cash book"),
            E("پرداخت", "payment/paid out", "money"),
            E("پرداخت‌شده", "paid (heading)", "money"),
            E("مبلغ", "amount", "money"),
            E("نرخ فی واحد", "rate per unit (heading)", "sale/purchase", "قیمت فی واحد"),
            E("جنس", "item (singular heading)", "inventory"),
            E("تحویل‌گیرنده", "custodian/recipient of goods", "warehouse/asset", "تحویل گیرنده"),
            E("اجرا شد", "action completed (status)", "correspondence/petition"),
            E("تحت اجرا", "in progress (status)", "correspondence/petition"),
        };

        // Normalized-heading indexes, built once: NormalizeHeading used
        // to re-normalize every canonical + variant (~350 strings) on
        // every call. Canonical headings win over variants (منظوری is
        // canonical and also a variant of منظور); within each map the
        // first lexicon entry wins, exactly as the old linear scans.
        private static readonly Dictionary<string, string> CanonicalByNormalized;
        private static readonly Dictionary<string, string> CanonicalByVariant;
        private static readonly Dictionary<string, LexiconEntry> EntryByCanonical;

        static DariLexicon()
        {
            CanonicalByNormalized =
                new Dictionary<string, string>(StringComparer.Ordinal);
            CanonicalByVariant =
                new Dictionary<string, string>(StringComparer.Ordinal);
            EntryByCanonical =
                new Dictionary<string, LexiconEntry>(StringComparer.Ordinal);
            foreach (var entry in Entries)
            {
                string canonical = AfghanIntent.Normalize(entry.Canonical);
                if (!CanonicalByNormalized.ContainsKey(canonical))
                    CanonicalByNormalized[canonical] = entry.Canonical;
                if (!EntryByCanonical.ContainsKey(entry.Canonical))
                    EntryByCanonical[entry.Canonical] = entry;
            }
            foreach (var entry in Entries)
                foreach (string variant in entry.Variants)
                {
                    string key = AfghanIntent.Normalize(variant);
                    if (!CanonicalByVariant.ContainsKey(key))
                        CanonicalByVariant[key] = entry.Canonical;
                }
        }

        /// <summary>Canonical heading for a typed variant, or null.</summary>
        public static string NormalizeHeading(string typed)
        {
            if (string.IsNullOrWhiteSpace(typed)) return null;
            // Unit suffixes are not part of the term: "مبلغ (افغانی)" and
            // "نرخ فی واحد (افغانی)" normalize by their heading term.
            string bare = typed.Trim();
            int paren = bare.IndexOf('(');
            if (paren > 0 && bare.EndsWith(")"))
                bare = bare.Substring(0, paren).Trim();
            string n = AfghanIntent.Normalize(bare);
            string canonical;
            if (CanonicalByNormalized.TryGetValue(n, out canonical))
                return canonical;
            if (CanonicalByVariant.TryGetValue(n, out canonical))
                return canonical;
            // Forbidden substitutes are single-sourced in
            // AfghanIntent.ForbiddenTerms: a typed بنزین فروشی / داروخانه
            // normalizes to the correct Dari term even if no lexicon
            // variant lists it.
            string replacement;
            string forbidden = AfghanIntent.ForbiddenTermIn(typed, out replacement);
            if (forbidden != null && AfghanIntent.Normalize(forbidden) == n)
                return replacement;
            return null;
        }

        public static LexiconEntry Find(string canonical)
        {
            LexiconEntry entry;
            return canonical != null &&
                   EntryByCanonical.TryGetValue(canonical, out entry)
                ? entry : null;
        }
    }
}
