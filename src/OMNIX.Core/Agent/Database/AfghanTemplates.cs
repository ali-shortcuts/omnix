using System.Collections.Generic;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Afghan domain template pack (part J): تانگ تیل، طلا فروشی، خوراکه
    /// فروشی، دواخانه، موبایل فروشی، رستورانت. Same DatabaseSpec JSON
    /// machinery as the embedded school/clinic/shop templates, kept as code
    /// so the pack ships without new embedded resources. Dari headings carry
    /// their units (لیتر، گرام، افغانی), every total/balance is a
    /// code-generated formula, قرض/باقی‌مانده and پیش‌پرداخت are first-class,
    /// dates are Jalali, and sample rows are clearly labelled (نمونه) with
    /// round placeholder amounts the user replaces — never real prices/rates.
    /// Gold purity (عیار) is a text choice, so it can never enter a formula:
    /// double purity multiplication is structurally impossible. Sale rates
    /// are نرخ ثابت هر فروش snapshots (snapshotFrom): the live نرخ فعلی
    /// helper defaults a new sale, totals read the stored snapshot, so
    /// changing an item/menu price never rewrites past sales.
    /// </summary>
    public static class AfghanTemplates
    {
        // JSON written with single quotes for readability; converted on load.
        private static string J(string json) { return json.Replace('\'', '"'); }

        private static readonly Dictionary<string, string> Templates =
            new Dictionary<string, string>
        {
            { "fuel_station", J(FuelStation) },
            { "gold_shop", J(GoldShop) },
            { "grocery", J(Grocery) },
            { "pharmacy", J(Pharmacy) },
            { "mobile_shop", J(MobileShop) },
            { "restaurant", J(Restaurant) },
            { "gov_payroll", J(GovPayroll) },
            { "correspondence", J(Correspondence) },
            { "warehouse", J(Warehouse) },
        };

        public static bool TryGet(string name, out string json)
        {
            return Templates.TryGetValue(name ?? "", out json);
        }

        // Shared entity fragments (customers with قرض, suppliers, expenses).
        private const string Customers = @"
        {'key':'customers','sheet':'مشتریان','title':'مشتریان قرضی','fields':[
          {'key':'id','label':'کد مشتری','type':'id'},
          {'key':'name','label':'نام','type':'text','required':true},
          {'key':'phone','label':'شماره تماس','type':'phone'},
          {'key':'province','label':'ولایت','type':'choice','choices':'provinces'},
          {'key':'district','label':'ولسوالی','type':'text'},
          {'key':'address','label':'آدرس','type':'text'},
          {'key':'previous_debt','label':'قرض قبلی (افغانی)','type':'money','total':true}],
         'rows':[
          {'name':'احمد (نمونه)','phone':'0700 000 000','province':'کابل','district':'مرکز','address':'ناحیه سوم (نمونه)','previous_debt':0},
          {'name':'فاطمه (نمونه)','phone':'0700 000 001','province':'هرات','district':'مرکز','address':'شهر نو (نمونه)','previous_debt':1500},
          {'name':'علی (نمونه)','phone':'0700 000 002','province':'بلخ','district':'مرکز','address':'مزار شریف (نمونه)','previous_debt':0}]}";

        private const string Suppliers = @"
        {'key':'suppliers','sheet':'تأمین‌کنندگان','title':'تأمین‌کنندگان','fields':[
          {'key':'id','label':'کد تأمین‌کننده','type':'id'},
          {'key':'name','label':'نام تأمین‌کننده','type':'text','required':true},
          {'key':'phone','label':'شماره تماس','type':'phone'},
          {'key':'province','label':'ولایت','type':'choice','choices':'provinces'},
          {'key':'our_debt','label':'قرض قبلی ما (افغانی)','type':'money','total':true}],
         'rows':[
          {'name':'شرکت تأمین‌کننده نمونه','phone':'0700 000 010','province':'کابل','our_debt':0},
          {'name':'تأمین‌کننده دوم (نمونه)','phone':'0700 000 011','province':'هرات','our_debt':20000}]}";

        private const string Expenses = @"
        {'key':'expenses','sheet':'مصارف','title':'مصارف','fields':[
          {'key':'id','label':'کد مصرف','type':'id'},
          {'key':'date','label':'تاریخ','type':'jalali-date'},
          {'key':'category','label':'کتگوری مصرف','type':'choice','choices':['کرایه دکان','برق','معاش کارمندان','ترانسپورت','ترمیم و نگهداری','سایر']},
          {'key':'description','label':'شرح','type':'text'},
          {'key':'amount','label':'مبلغ (افغانی)','type':'money','total':true},
          {'key':'paid_to','label':'پرداخت به','type':'text'}],
         'rows':[
          {'date':'1403/07/01','category':'کرایه دکان','description':'کرایه ماه میزان (نمونه)','amount':15000,'paid_to':'مالک دکان (نمونه)'},
          {'date':'1403/07/10','category':'برق','description':'بل برق (نمونه)','amount':2500,'paid_to':'شرکت برق (نمونه)'},
          {'date':'1403/07/12','category':'ترانسپورت','description':'کرایه انتقال اجناس (نمونه)','amount':1000,'paid_to':'راننده (نمونه)'}]}";

        // ---------- تانگ تیل ----------
        private const string FuelStation = @"{
        'kind':'fuel_station','title':'دیتابیس تانگ تیل {organization}','language':'fa','rtl':true,
        'capacity':300,'sampleData':true,'entities':[
        {'key':'tanks','sheet':'تانک‌ها','title':'تانک‌ها و موجودی تیل','fields':[
          {'key':'id','label':'کد تانک','type':'id'},
          {'key':'name','label':'نام تانک','type':'text','required':true},
          {'key':'fuel_type','label':'نوع تیل','type':'choice','choices':['پترول','دیزل','گاز مایع','روغنیات']},
          {'key':'unit','label':'واحد فروش','type':'choice','required':true,'choices':['لیتر','کیلو']},
          {'key':'capacity','label':'ظرفیت تانک (لیتر/کیلو)','type':'number'},
          {'key':'opening_stock','label':'موجودی اول دوره (لیتر/کیلو)','type':'number'},
          {'key':'received','label':'دریافت‌شده (لیتر/کیلو)','type':'formula',
           'aggregate':{'selfMatchField':'name','terms':[
             {'entity':'purchases','matchField':'tank','valueField':'qty','sign':1,
              'alsoMatchField':'unit','alsoSelfField':'unit',
              'excludeField':'status','excludeValues':['لغو','برگشتی']}]}},
          {'key':'sold','label':'فروخته‌شده (لیتر/کیلو)','type':'formula',
           'aggregate':{'selfMatchField':'name','terms':[
             {'entity':'daily_sales','matchField':'tank','valueField':'qty','sign':1,
              'alsoMatchField':'unit','alsoSelfField':'unit',
              'excludeField':'status','excludeValues':['لغو','برگشتی']},
             {'entity':'credit_sales','matchField':'tank','valueField':'qty','sign':1,
              'alsoMatchField':'unit','alsoSelfField':'unit',
              'excludeField':'status','excludeValues':['لغو','برگشتی']}] }},
          {'key':'book_stock','label':'موجودی دفتری (لیتر/کیلو)','type':'formula','formula':'{opening_stock}+{received}-{sold}'},
          {'key':'dip_stock','label':'موجودی اندازه‌گیری‌شده (لیتر/کیلو)','type':'number'},
          {'key':'variance','label':'کسری/اضافه (لیتر/کیلو)','type':'formula','formula':'{dip_stock}-{book_stock}'},
          {'key':'sell_rate','label':'نرخ فروش فی لیتر/کیلو (افغانی)','type':'money'}],
         'rows':[
          {'name':'تانک پترول (نمونه)','fuel_type':'پترول','unit':'لیتر','capacity':10000,'opening_stock':1000,'dip_stock':5580},
          {'name':'تانک دیزل (نمونه)','fuel_type':'دیزل','unit':'لیتر','capacity':10000,'opening_stock':4000,'dip_stock':7620},
          {'name':'تانک گاز مایع (نمونه)','fuel_type':'گاز مایع','unit':'کیلو','capacity':3000,'opening_stock':1500,'dip_stock':1490}]},
        {'key':'pumps','sheet':'پمپ‌ها','title':'پمپ‌ها و میتر','fields':[
          {'key':'id','label':'کد پمپ','type':'id'},
          {'key':'name','label':'نام پمپ','type':'text','required':true},
          {'key':'tank','label':'تانک','type':'lookup','lookup':{'entity':'tanks','field':'name'}},
          {'key':'unit','label':'واحد پمپ','type':'choice','required':true,'choices':['لیتر','کیلو']},
          {'key':'meter_start','label':'عدد شروع میتر (لیتر/کیلو)','type':'number'},
          {'key':'meter_current','label':'عدد فعلی میتر (لیتر/کیلو)','type':'number'},
          {'key':'meter_sold','label':'فروش ثبت‌شده میتر (لیتر/کیلو)','type':'formula','formula':'{meter_current}-{meter_start}','total':true},
          {'key':'sales_qty','label':'فروش ثبت‌شده این پمپ (لیتر/کیلو)','type':'formula',
           'aggregate':{'selfMatchField':'name','terms':[
             {'entity':'daily_sales','matchField':'pump','valueField':'qty','sign':1,
              'alsoMatchField':'unit','alsoSelfField':'unit',
              'excludeField':'status','excludeValues':['لغو','برگشتی']},
             {'entity':'credit_sales','matchField':'pump','valueField':'qty','sign':1,
              'alsoMatchField':'unit','alsoSelfField':'unit',
              'excludeField':'status','excludeValues':['لغو','برگشتی']}]}},
          {'key':'meter_variance','label':'تفاوت میتر و فروش ثبت‌شده (لیتر/کیلو)','type':'formula','formula':'{meter_sold}-{sales_qty}'}],
         'rows':[
          {'name':'پمپ ۱ پترول (نمونه)','tank':'تانک پترول (نمونه)','unit':'لیتر','meter_start':1000,'meter_current':1370},
          {'name':'پمپ ۲ دیزل (نمونه)','tank':'تانک دیزل (نمونه)','unit':'لیتر','meter_start':2000,'meter_current':2330}]},
        {'key':'daily_sales','sheet':'فروش روزانه','title':'فروش روزانه تیل','fields':[
          {'key':'id','label':'کد فروش','type':'id'},
          {'key':'date','label':'تاریخ','type':'jalali-date'},
          {'key':'fuel_type','label':'نوع تیل','type':'choice','choices':['پترول','دیزل','گاز مایع','روغنیات']},
          {'key':'pump','label':'پمپ','type':'lookup','lookup':{'entity':'pumps','field':'name'}},
          {'key':'tank','label':'تانک','type':'lookup','lookup':{'entity':'tanks','field':'name'}},
          {'key':'qty','label':'مقدار فروخته‌شده (لیتر/کیلو)','type':'number','total':true},
          {'key':'unit','label':'واحد فروش','type':'choice','required':true,'choices':['لیتر','کیلو']},
          {'key':'rate','label':'نرخ فی لیتر/کیلو (افغانی)','type':'money'},
          {'key':'total','label':'مجموع فروش (افغانی)','type':'formula','formula':'{qty}*{rate}','total':true},
          {'key':'cash','label':'نقد دریافت‌شده (افغانی)','type':'money','total':true},
          {'key':'credit','label':'قرضی (افغانی)','type':'formula','formula':'{total}-{cash}','total':true},
          {'key':'seller','label':'مسئول فروش','type':'text'},
          {'key':'status','label':'حالت فروش','type':'choice','choices':['تکمیل','برگشتی','لغو']}],
         'rows':[
          {'date':'1403/07/15','fuel_type':'پترول','pump':'پمپ ۱ پترول (نمونه)','tank':'تانک پترول (نمونه)','qty':350,'unit':'لیتر','rate':70,'cash':20000,'seller':'کارمند نمونه','status':'تکمیل'},
          {'date':'1403/07/15','fuel_type':'دیزل','pump':'پمپ ۲ دیزل (نمونه)','tank':'تانک دیزل (نمونه)','qty':280,'unit':'لیتر','rate':65,'cash':18200,'seller':'کارمند نمونه','status':'تکمیل'}]},
        {'key':'customers','sheet':'مشتریان','title':'مشتریان قرضی','fields':[
          {'key':'id','label':'کد مشتری','type':'id'},
          {'key':'name','label':'نام','type':'text','required':true},
          {'key':'phone','label':'شماره تماس','type':'phone'},
          {'key':'plate','label':'نمبر پلیت موتر','type':'text'},
          {'key':'province','label':'ولایت','type':'choice','choices':'provinces'},
          {'key':'previous_debt','label':'قرض قبلی (افغانی)','type':'money','total':true}],
         'rows':[
          {'name':'احمد (نمونه)','phone':'0700 000 000','plate':'کابل 12345 (نمونه)','province':'کابل','previous_debt':0},
          {'name':'علی (نمونه)','phone':'0700 000 002','plate':'هرات 6789 (نمونه)','province':'هرات','previous_debt':4500}]},
        {'key':'credit_sales','sheet':'فروش قرضی','title':'فروش قرضی به مشتریان','fields':[
          {'key':'id','label':'کد فروش قرضی','type':'id'},
          {'key':'date','label':'تاریخ','type':'jalali-date'},
          {'key':'customer','label':'مشتری','type':'lookup','lookup':{'entity':'customers','field':'name'}},
          {'key':'fuel_type','label':'نوع تیل','type':'choice','choices':['پترول','دیزل','گاز مایع','روغنیات']},
          {'key':'pump','label':'پمپ','type':'lookup','lookup':{'entity':'pumps','field':'name'}},
          {'key':'tank','label':'تانک','type':'lookup','lookup':{'entity':'tanks','field':'name'}},
          {'key':'qty','label':'مقدار (لیتر/کیلو)','type':'number','total':true},
          {'key':'unit','label':'واحد فروش','type':'choice','required':true,'choices':['لیتر','کیلو']},
          {'key':'rate','label':'نرخ فی لیتر/کیلو (افغانی)','type':'money'},
          {'key':'total','label':'مجموع (افغانی)','type':'formula','formula':'{qty}*{rate}','total':true},
          {'key':'paid','label':'پرداخت‌شده (افغانی)','type':'money','total':true},
          {'key':'balance','label':'باقی‌مانده قرض (افغانی)','type':'formula','formula':'{total}-{paid}','total':true},
          {'key':'status','label':'حالت فروش','type':'choice','choices':['تکمیل','برگشتی','لغو']}],
         'rows':[
          {'date':'1403/07/15','customer':'احمد (نمونه)','fuel_type':'پترول','pump':'پمپ ۱ پترول (نمونه)','tank':'تانک پترول (نمونه)','qty':20,'unit':'لیتر','rate':70,'paid':1000,'status':'تکمیل'},
          {'date':'1403/07/16','customer':'علی (نمونه)','fuel_type':'دیزل','pump':'پمپ ۲ دیزل (نمونه)','tank':'تانک دیزل (نمونه)','qty':50,'unit':'لیتر','rate':65,'paid':0,'status':'تکمیل'}]},
        " + Suppliers + @",
        {'key':'purchases','sheet':'خرید تیل','title':'خرید تیل از تأمین‌کننده','fields':[
          {'key':'id','label':'کد خرید','type':'id'},
          {'key':'date','label':'تاریخ','type':'jalali-date'},
          {'key':'supplier','label':'تأمین‌کننده','type':'lookup','lookup':{'entity':'suppliers','field':'name'}},
          {'key':'fuel_type','label':'نوع تیل','type':'choice','choices':['پترول','دیزل','گاز مایع','روغنیات']},
          {'key':'tank','label':'تانک مقصد','type':'lookup','lookup':{'entity':'tanks','field':'name'}},
          {'key':'qty','label':'مقدار خرید (لیتر/کیلو)','type':'number','total':true},
          {'key':'unit','label':'واحد خرید','type':'choice','required':true,'choices':['لیتر','کیلو']},
          {'key':'buy_rate','label':'نرخ خرید فی لیتر/کیلو (افغانی)','type':'money'},
          {'key':'total','label':'مجموع خرید (افغانی)','type':'formula','formula':'{qty}*{buy_rate}','total':true},
          {'key':'paid','label':'پرداخت‌شده (افغانی)','type':'money','total':true},
          {'key':'balance','label':'باقی‌مانده به تأمین‌کننده (افغانی)','type':'formula','formula':'{total}-{paid}','total':true},
          {'key':'status','label':'حالت خرید','type':'choice','choices':['تکمیل','برگشتی','لغو']}],
         'rows':[
          {'date':'1403/07/10','supplier':'شرکت تأمین‌کننده نمونه','fuel_type':'پترول','tank':'تانک پترول (نمونه)','qty':5000,'unit':'لیتر','buy_rate':62,'paid':300000,'status':'تکمیل'},
          {'date':'1403/07/12','supplier':'تأمین‌کننده دوم (نمونه)','fuel_type':'دیزل','tank':'تانک دیزل (نمونه)','qty':4000,'unit':'لیتر','buy_rate':58,'paid':200000,'status':'تکمیل'}]},
        " + Expenses + @"],
        'summary':{'title':'گزارش کلی تانگ تیل','metrics':[
          {'label':'موجودی دفتری تانک‌ها (لیتر)','entity':'tanks','field':'unit','criteria':'لیتر','sumField':'book_stock','aggregate':'sumif'},
          {'label':'موجودی دفتری تانک‌ها (کیلو)','entity':'tanks','field':'unit','criteria':'کیلو','sumField':'book_stock','aggregate':'sumif'},
          {'label':'مجموع کسری/اضافه تانک‌ها (لیتر)','entity':'tanks','field':'unit','criteria':'لیتر','sumField':'variance','aggregate':'sumif'},
          {'label':'مجموع کسری/اضافه تانک‌ها (کیلو)','entity':'tanks','field':'unit','criteria':'کیلو','sumField':'variance','aggregate':'sumif'},
          {'label':'مجموع فروش پترول (افغانی)','entity':'daily_sales','field':'fuel_type','criteria':'پترول','sumField':'total','aggregate':'sumif'},
          {'label':'مجموع فروش روزانه (افغانی)','entity':'daily_sales','field':'total','aggregate':'sum'},
          {'label':'مجموع نقد دریافت‌شده (افغانی)','entity':'daily_sales','field':'cash','aggregate':'sum'},
          {'label':'مجموع قرضی فروش روزانه (افغانی)','entity':'daily_sales','field':'credit','aggregate':'sum'},
          {'label':'باقی‌مانده قرض مشتریان (افغانی)','entity':'credit_sales','field':'balance','aggregate':'sum'},
          {'label':'قرض قبلی مشتریان (افغانی)','entity':'customers','field':'previous_debt','aggregate':'sum'},
          {'label':'مجموع خرید تیل (افغانی)','entity':'purchases','field':'total','aggregate':'sum'},
          {'label':'باقی‌مانده به تأمین‌کنندگان (افغانی)','entity':'purchases','field':'balance','aggregate':'sum'},
          {'label':'قرض قبلی ما به تأمین‌کنندگان (افغانی)','entity':'suppliers','field':'our_debt','aggregate':'sum'},
          {'label':'مجموع مصارف (افغانی)','entity':'expenses','field':'amount','aggregate':'sum'}]}}";

        // ---------- طلا فروشی ----------
        private const string GoldShop = @"{
        'kind':'gold_shop','title':'دیتابیس طلا فروشی {organization}','language':'fa','rtl':true,
        'capacity':300,'sampleData':true,'entities':[
        {'key':'items','sheet':'اجناس طلا','title':'اجناس طلا و موجودی','fields':[
          {'key':'id','label':'کد جنس','type':'id'},
          {'key':'name','label':'نام جنس','type':'text','required':true},
          {'key':'item_type','label':'نوع جنس','type':'choice','choices':['انگشتر','دست‌بند','گردن‌بند','گوشواره','سرویس','شمش','سکه','سایر']},
          {'key':'purity','label':'عیار','type':'choice','choices':['۲۴ عیار','۲۱ عیار (کویتی/عربی)','۲۲ عیار','۱۸ عیار (ایرانی)','۱۴ عیار (روسی)']},
          {'key':'gross_weight','label':'وزن ناخالص (گرام)','type':'number'},
          {'key':'stone_weight','label':'وزن سنگ (گرام)','type':'number'},
          {'key':'net_weight','label':'وزن خالص طلا (گرام)','type':'formula','formula':'{gross_weight}-{stone_weight}'},
          {'key':'net_mithqal','label':'وزن خالص (مثقال؛ ۱ مثقال = ۴٫۶۰۸ گرام)','type':'formula','formula':'{net_weight}/4.608'},
          {'key':'making_per_gram','label':'اجرت ساخت فی گرام (افغانی)','type':'money'},
          {'key':'sale_count','label':'تعداد فروش ثبت‌شده این جنس','type':'formula','total':true,
           'aggregate':{'selfMatchField':'name','terms':[
             {'entity':'sales','matchField':'item','sign':1,
              'excludeField':'status','excludeValues':['لغو','برگشتی']}]}},
          {'key':'status','label':'وضعیت','type':'choice','choices':['موجود','فروخته‌شده','سفارشی']}],
         'rows':[
          {'name':'انگشتر نمونه','item_type':'انگشتر','purity':'۲۱ عیار (کویتی/عربی)','gross_weight':5.2,'stone_weight':0.2,'making_per_gram':300,'status':'فروخته‌شده'},
          {'name':'دست‌بند نمونه','item_type':'دست‌بند','purity':'۱۸ عیار (ایرانی)','gross_weight':12,'stone_weight':0,'making_per_gram':400,'status':'فروخته‌شده'},
          {'name':'شمش نمونه','item_type':'شمش','purity':'۲۴ عیار','gross_weight':10,'stone_weight':0,'making_per_gram':0,'status':'موجود'}]},
        {'key':'customers','sheet':'مشتریان','title':'مشتریان','fields':[
          {'key':'id','label':'کد مشتری','type':'id'},
          {'key':'name','label':'نام','type':'text','required':true},
          {'key':'phone','label':'شماره تماس','type':'phone'},
          {'key':'tazkira','label':'نمبر تذکره','type':'text'},
          {'key':'province','label':'ولایت','type':'choice','choices':'provinces'},
          {'key':'district','label':'ولسوالی','type':'text'},
          {'key':'previous_debt','label':'قرض قبلی (افغانی)','type':'money','total':true}],
         'rows':[
          {'name':'احمد (نمونه)','phone':'0700 000 000','tazkira':'0000-0000 (نمونه)','province':'کابل','district':'مرکز','previous_debt':0},
          {'name':'فاطمه (نمونه)','phone':'0700 000 001','tazkira':'0000-0001 (نمونه)','province':'هرات','district':'مرکز','previous_debt':5000}]},
        {'key':'sales','sheet':'فروش','title':'فروش طلا','fields':[
          {'key':'id','label':'کد فروش','type':'id'},
          {'key':'date','label':'تاریخ','type':'jalali-date'},
          {'key':'customer','label':'مشتری','type':'lookup','lookup':{'entity':'customers','field':'name'}},
          {'key':'item','label':'جنس','type':'lookup','lookup':{'entity':'items','field':'name'}},
          {'key':'purity','label':'عیار','type':'choice','choices':['۲۴ عیار','۲۱ عیار (کویتی/عربی)','۲۲ عیار','۱۸ عیار (ایرانی)','۱۴ عیار (روسی)']},
          {'key':'net_weight','label':'وزن خالص (گرام)','type':'number','total':true},
          {'key':'net_mithqal','label':'وزن خالص (مثقال؛ ۱ مثقال = ۴٫۶۰۸ گرام)','type':'formula','formula':'{net_weight}/4.608','total':true},
          {'key':'rate_per_gram','label':'نرخ فی گرام همین عیار (افغانی)','type':'money'},
          {'key':'rate_per_mithqal','label':'نرخ فی مثقال همین عیار (افغانی)','type':'formula','formula':'{rate_per_gram}*4.608'},
          {'key':'gold_price','label':'قیمت طلا (افغانی)','type':'formula','formula':'{net_weight}*{rate_per_gram}','total':true},
          {'key':'making_per_gram','label':'اجرت ساخت فی گرام (افغانی)','type':'money'},
          {'key':'making_total','label':'اجرت ساخت مجموع (افغانی)','type':'formula','formula':'{net_weight}*{making_per_gram}','total':true},
          {'key':'total','label':'مجموع قابل پرداخت (افغانی)','type':'formula','formula':'{gold_price}+{making_total}','total':true},
          {'key':'paid','label':'پرداخت‌شده (افغانی)','type':'money','total':true},
          {'key':'balance','label':'باقی‌مانده (افغانی)','type':'formula','formula':'{total}-{paid}','total':true},
          {'key':'status','label':'حالت فروش','type':'choice','choices':['تکمیل','برگشتی','لغو']}],
         'rows':[
          {'date':'1403/07/15','customer':'احمد (نمونه)','item':'انگشتر نمونه','purity':'۲۱ عیار (کویتی/عربی)','net_weight':5,'rate_per_gram':4000,'making_per_gram':300,'paid':20000,'status':'تکمیل'},
          {'date':'1403/07/16','customer':'فاطمه (نمونه)','item':'دست‌بند نمونه','purity':'۱۸ عیار (ایرانی)','net_weight':12,'rate_per_gram':3400,'making_per_gram':400,'paid':45600,'status':'تکمیل'}]},
        {'key':'purchases','sheet':'خرید طلا','title':'خرید طلا از مشتری و بازار','fields':[
          {'key':'id','label':'کد خرید','type':'id'},
          {'key':'date','label':'تاریخ','type':'jalali-date'},
          {'key':'seller','label':'فروشنده','type':'text'},
          {'key':'buy_type','label':'نوع خرید','type':'choice','choices':['طلای کهنه','شمش','طلای آب‌شده','سکه']},
          {'key':'purity','label':'عیار','type':'choice','choices':['۲۴ عیار','۲۱ عیار (کویتی/عربی)','۲۲ عیار','۱۸ عیار (ایرانی)','۱۴ عیار (روسی)']},
          {'key':'weight','label':'وزن (گرام)','type':'number','total':true},
          {'key':'weight_mithqal','label':'وزن (مثقال؛ ۱ مثقال = ۴٫۶۰۸ گرام)','type':'formula','formula':'{weight}/4.608','total':true},
          {'key':'rate_per_gram','label':'نرخ خرید فی گرام (افغانی)','type':'money'},
          {'key':'rate_per_mithqal','label':'نرخ خرید فی مثقال (افغانی)','type':'formula','formula':'{rate_per_gram}*4.608'},
          {'key':'total','label':'مجموع خرید (افغانی)','type':'formula','formula':'{weight}*{rate_per_gram}','total':true},
          {'key':'paid','label':'پرداخت‌شده (افغانی)','type':'money','total':true},
          {'key':'balance','label':'باقی‌مانده (افغانی)','type':'formula','formula':'{total}-{paid}','total':true},
          {'key':'status','label':'حالت خرید','type':'choice','choices':['تکمیل','برگشتی','لغو']}],
         'rows':[
          {'date':'1403/07/14','seller':'فروشنده نمونه','buy_type':'طلای کهنه','purity':'۲۱ عیار (کویتی/عربی)','weight':8,'rate_per_gram':3800,'paid':30400,'status':'تکمیل'},
          {'date':'1403/07/15','seller':'فروشنده دوم (نمونه)','buy_type':'شمش','purity':'۲۴ عیار','weight':10,'rate_per_gram':4500,'paid':40000,'status':'تکمیل'}]},
        {'key':'orders','sheet':'سفارش‌ها','title':'سفارش مشتریان','fields':[
          {'key':'id','label':'کد سفارش','type':'id'},
          {'key':'order_date','label':'تاریخ سفارش','type':'jalali-date'},
          {'key':'customer','label':'مشتری','type':'lookup','lookup':{'entity':'customers','field':'name'}},
          {'key':'description','label':'شرح سفارش','type':'text'},
          {'key':'purity','label':'عیار','type':'choice','choices':['۲۴ عیار','۲۱ عیار (کویتی/عربی)','۲۲ عیار','۱۸ عیار (ایرانی)','۱۴ عیار (روسی)']},
          {'key':'approx_weight','label':'وزن تقریبی (گرام)','type':'number'},
          {'key':'agreed_rate','label':'نرخ توافق‌شده فی گرام (افغانی)','type':'money'},
          {'key':'making_total','label':'اجرت ساخت (افغانی)','type':'money','total':true},
          {'key':'approx_total','label':'مجموع تقریبی (افغانی)','type':'formula','formula':'{approx_weight}*{agreed_rate}+{making_total}','total':true},
          {'key':'advance','label':'پیش‌پرداخت (افغانی)','type':'money','total':true},
          {'key':'balance','label':'باقی‌مانده (افغانی)','type':'formula','formula':'{approx_total}-{advance}','total':true},
          {'key':'delivery_date','label':'تاریخ تحویل','type':'jalali-date'},
          {'key':'status','label':'وضعیت','type':'choice','choices':['در حال ساخت','آماده','تحویل‌شده','لغو']}],
         'rows':[
          {'order_date':'1403/07/15','customer':'احمد (نمونه)','description':'انگشتر سفارشی (نمونه)','purity':'۲۱ عیار (کویتی/عربی)','approx_weight':6,'agreed_rate':4000,'making_total':2000,'advance':10000,'delivery_date':'1403/07/25','status':'در حال ساخت'},
          {'order_date':'1403/07/16','customer':'فاطمه (نمونه)','description':'گردن‌بند سفارشی (نمونه)','purity':'۱۸ عیار (ایرانی)','approx_weight':15,'agreed_rate':3400,'making_total':6000,'advance':30000,'delivery_date':'1403/08/01','status':'در حال ساخت'}]},
        " + Expenses + @"],
        'summary':{'title':'گزارش کلی طلا فروشی','metrics':[
          {'label':'وزن خالص موجودی اجناس (گرام)','entity':'items','field':'status','criteria':'موجود','sumField':'net_weight','aggregate':'sumif'},
          {'label':'تعداد اجناس موجود','entity':'items','field':'status','criteria':'موجود','aggregate':'countif'},
          {'label':'تعداد سفارش‌های در حال ساخت','entity':'orders','field':'status','criteria':'در حال ساخت','aggregate':'countif'},
          {'label':'مجموع فروش (افغانی)','entity':'sales','field':'total','aggregate':'sum'},
          {'label':'باقی‌مانده فروش (افغانی)','entity':'sales','field':'balance','aggregate':'sum'},
          {'label':'قرض قبلی مشتریان (افغانی)','entity':'customers','field':'previous_debt','aggregate':'sum'},
          {'label':'مجموع خرید طلا (افغانی)','entity':'purchases','field':'total','aggregate':'sum'},
          {'label':'مجموع پیش‌پرداخت سفارش‌ها (افغانی)','entity':'orders','field':'advance','aggregate':'sum'},
          {'label':'باقی‌مانده سفارش‌ها (افغانی)','entity':'orders','field':'balance','aggregate':'sum'},
          {'label':'مجموع مصارف (افغانی)','entity':'expenses','field':'amount','aggregate':'sum'}]}}";

        // ---------- خوراکه فروشی ----------
        private const string Grocery = @"{
        'kind':'grocery','title':'دیتابیس خوراکه فروشی {organization}','language':'fa','rtl':true,
        'capacity':300,'sampleData':true,'entities':[
        " + Suppliers + @",
        {'key':'goods','sheet':'اجناس','title':'اجناس خوراکه و موجودی','fields':[
          {'key':'id','label':'کد جنس','type':'id'},
          {'key':'name','label':'نام جنس','type':'text','required':true},
          {'key':'category','label':'کتگوری','type':'choice','choices':['برنج و غله','روغن','چای و شکر','لبنیات','نوشیدنی','بهداشتی','سایر']},
          {'key':'unit','label':'واحد','type':'choice','required':true,'choices':['کیلو','سیر','چارک','پاو','کارتن','دانه','لیتر','بسته','بوجی']},
          {'key':'buy_price','label':'قیمت خرید فی واحد (افغانی)','type':'money'},
          {'key':'sell_price','label':'قیمت فروش فی واحد (افغانی)','type':'money'},
          {'key':'opening_stock','label':'موجودی اول دوره','type':'number'},
          {'key':'stock','label':'موجودی فعلی (به واحد جنس)','type':'formula',
           'aggregate':{'baseField':'opening_stock','selfMatchField':'name','terms':[
             {'entity':'purchases','matchField':'good','valueField':'qty','sign':1,
              'alsoMatchField':'unit','alsoSelfField':'unit',
              'excludeField':'status','excludeValues':['لغو','برگشتی']},
             {'entity':'sales','matchField':'good','valueField':'qty','sign':-1,
              'alsoMatchField':'unit','alsoSelfField':'unit',
              'excludeField':'status','excludeValues':['لغو','برگشتی']}]}},
          {'key':'low_stock','label':'حد کمبود موجودی','type':'number'},
          {'key':'expiry','label':'تاریخ انقضا','type':'jalali-date'},
          {'key':'supplier','label':'تأمین‌کننده','type':'lookup','lookup':{'entity':'suppliers','field':'name'}}],
         'rows':[
          {'name':'برنج (نمونه)','category':'برنج و غله','unit':'سیر','buy_price':1400,'sell_price':1600,'opening_stock':21,'low_stock':5,'expiry':'1404/01/01','supplier':'شرکت تأمین‌کننده نمونه'},
          {'name':'روغن (نمونه)','category':'روغن','unit':'کارتن','buy_price':2400,'sell_price':2700,'opening_stock':26,'low_stock':5,'expiry':'1404/03/01','supplier':'شرکت تأمین‌کننده نمونه'},
          {'name':'چای سبز (نمونه)','category':'چای و شکر','unit':'کیلو','buy_price':350,'sell_price':450,'opening_stock':32,'low_stock':10,'expiry':'1404/06/01','supplier':'تأمین‌کننده دوم (نمونه)'},
          {'name':'شیر (نمونه)','category':'لبنیات','unit':'لیتر','buy_price':50,'sell_price':70,'opening_stock':80,'low_stock':20,'expiry':'1403/07/25','supplier':'تأمین‌کننده دوم (نمونه)'}]},
        " + Customers + @",
        {'key':'sales','sheet':'فروش','title':'فروش روزانه','fields':[
          {'key':'id','label':'کد فروش','type':'id'},
          {'key':'date','label':'تاریخ','type':'jalali-date'},
          {'key':'good','label':'جنس','type':'lookup','lookup':{'entity':'goods','field':'name'}},
          {'key':'customer','label':'مشتری','type':'lookup','lookup':{'entity':'customers','field':'name'}},
          {'key':'qty','label':'مقدار (به واحد جنس)','type':'number'},
          {'key':'unit','label':'واحد جنس','type':'text','required':true,'autoFrom':{'entity':'goods','matchField':'name','valueField':'unit'}},
          {'key':'unit_price','label':'نرخ ثابت هر فروش فی واحد (افغانی)','type':'money','snapshotFrom':{'entity':'goods','matchField':'name','alsoMatchField':'unit','alsoSelfField':'unit','valueField':'sell_price','currentLabel':'نرخ فعلی جنس فی واحد (افغانی)'}},
          {'key':'total','label':'مجموع (افغانی)','type':'formula','formula':'{qty}*{unit_price}','total':true},
          {'key':'paid','label':'پرداخت‌شده (افغانی)','type':'money','total':true},
          {'key':'balance','label':'باقی‌مانده قرض (افغانی)','type':'formula','formula':'{total}-{paid}','total':true},
          {'key':'status','label':'حالت فروش','type':'choice','choices':['تکمیل','برگشتی','لغو']}],
         'rows':[
          {'date':'1403/07/15','good':'برنج (نمونه)','customer':'احمد (نمونه)','qty':1,'unit':'سیر','unit_price':1600,'paid':1600,'status':'تکمیل'},
          {'date':'1403/07/15','good':'روغن (نمونه)','customer':'فاطمه (نمونه)','qty':1,'unit':'کارتن','unit_price':2700,'paid':1500,'status':'تکمیل'},
          {'date':'1403/07/16','good':'چای سبز (نمونه)','customer':'علی (نمونه)','qty':2,'unit':'کیلو','unit_price':450,'paid':900,'status':'تکمیل'}]},
        {'key':'purchases','sheet':'خرید اجناس','title':'خرید اجناس از تأمین‌کننده','fields':[
          {'key':'id','label':'کد خرید','type':'id'},
          {'key':'date','label':'تاریخ','type':'jalali-date'},
          {'key':'supplier','label':'تأمین‌کننده','type':'lookup','lookup':{'entity':'suppliers','field':'name'}},
          {'key':'good','label':'جنس','type':'lookup','lookup':{'entity':'goods','field':'name'}},
          {'key':'qty','label':'مقدار (به واحد جنس)','type':'number'},
          {'key':'unit','label':'واحد جنس','type':'text','required':true,'autoFrom':{'entity':'goods','matchField':'name','valueField':'unit'}},
          {'key':'buy_price','label':'قیمت خرید فی واحد (افغانی)','type':'money'},
          {'key':'total','label':'مجموع خرید (افغانی)','type':'formula','formula':'{qty}*{buy_price}','total':true},
          {'key':'paid','label':'پرداخت‌شده (افغانی)','type':'money','total':true},
          {'key':'balance','label':'باقی‌مانده به تأمین‌کننده (افغانی)','type':'formula','formula':'{total}-{paid}','total':true},
          {'key':'status','label':'حالت خرید','type':'choice','choices':['تکمیل','برگشتی','لغو']}],
         'rows':[
          {'date':'1403/07/10','supplier':'شرکت تأمین‌کننده نمونه','good':'برنج (نمونه)','qty':20,'unit':'سیر','buy_price':1400,'paid':20000,'status':'تکمیل'},
          {'date':'1403/07/12','supplier':'تأمین‌کننده دوم (نمونه)','good':'چای سبز (نمونه)','qty':30,'unit':'کیلو','buy_price':350,'paid':10500,'status':'تکمیل'}]},
        " + Expenses + @"],
        'summary':{'title':'گزارش کلی خوراکه فروشی','metrics':[
          {'label':'تعداد اجناس','entity':'goods','aggregate':'count'},
          {'label':'مجموع فروش (افغانی)','entity':'sales','field':'total','aggregate':'sum'},
          {'label':'باقی‌مانده قرض مشتریان (افغانی)','entity':'sales','field':'balance','aggregate':'sum'},
          {'label':'قرض قبلی مشتریان (افغانی)','entity':'customers','field':'previous_debt','aggregate':'sum'},
          {'label':'مجموع خرید اجناس (افغانی)','entity':'purchases','field':'total','aggregate':'sum'},
          {'label':'باقی‌مانده به تأمین‌کنندگان (افغانی)','entity':'purchases','field':'balance','aggregate':'sum'},
          {'label':'قرض قبلی ما به تأمین‌کنندگان (افغانی)','entity':'suppliers','field':'our_debt','aggregate':'sum'},
          {'label':'مجموع مصارف (افغانی)','entity':'expenses','field':'amount','aggregate':'sum'}]}}";

        // ---------- دواخانه ----------
        private const string Pharmacy = @"{
        'kind':'pharmacy','title':'دیتابیس دواخانه {organization}','language':'fa','rtl':true,
        'capacity':300,'sampleData':true,'entities':[
        {'key':'suppliers','sheet':'شرکت‌های دوایی','title':'شرکت‌های تأمین‌کننده دوا','fields':[
          {'key':'id','label':'کد شرکت','type':'id'},
          {'key':'name','label':'نام شرکت','type':'text','required':true},
          {'key':'phone','label':'شماره تماس','type':'phone'},
          {'key':'province','label':'ولایت','type':'choice','choices':'provinces'},
          {'key':'our_debt','label':'قرض قبلی ما (افغانی)','type':'money','total':true}],
         'rows':[
          {'name':'شرکت دوایی نمونه','phone':'0700 000 010','province':'کابل','our_debt':0},
          {'name':'شرکت دوایی دوم (نمونه)','phone':'0700 000 011','province':'هرات','our_debt':30000}]},
        {'key':'medicines','sheet':'دواها','title':'دواها و موجودی','fields':[
          {'key':'id','label':'کد دوا','type':'id'},
          {'key':'name','label':'نام دوا','type':'text','required':true},
          {'key':'brand','label':'شرکت سازنده','type':'text'},
          {'key':'med_type','label':'نوع دوا','type':'choice','choices':['تابلیت','کپسول','شربت','پیچکاری','پماد','قطره','سایر']},
          {'key':'unit','label':'واحد','type':'choice','required':true,'choices':['پته','کارتن','بوتل','دانه']},
          {'key':'buy_price','label':'قیمت خرید فی واحد (افغانی)','type':'money'},
          {'key':'sell_price','label':'قیمت فروش فی واحد (افغانی)','type':'money'},
          {'key':'opening_stock','label':'موجودی اول دوره','type':'number'},
          {'key':'stock','label':'موجودی فعلی (به واحد دوا)','type':'formula',
           'aggregate':{'baseField':'opening_stock','selfMatchField':'name','terms':[
             {'entity':'purchases','matchField':'medicine','valueField':'qty','sign':1,
              'alsoMatchField':'unit','alsoSelfField':'unit',
              'also2MatchField':'batch','also2SelfField':'batch',
              'excludeField':'status','excludeValues':['لغو','برگشتی']},
             {'entity':'sales','matchField':'medicine','valueField':'qty','sign':-1,
              'alsoMatchField':'unit','alsoSelfField':'unit',
              'also2MatchField':'batch','also2SelfField':'batch',
              'excludeField':'status','excludeValues':['لغو','برگشتی']}]}},
          {'key':'expiry','label':'تاریخ انقضا (میلادی روی بسته)','type':'date'},
          {'key':'batch','label':'نمبر بچ','type':'text','required':true},
          {'key':'supplier','label':'تأمین‌کننده','type':'lookup','lookup':{'entity':'suppliers','field':'name'}}],
         'rows':[
          {'name':'پاراسیتامول (نمونه)','brand':'شرکت نمونه','med_type':'تابلیت','unit':'پته','buy_price':30,'sell_price':50,'opening_stock':102,'expiry':'2026-12-31','batch':'B001 (نمونه)','supplier':'شرکت دوایی نمونه'},
          {'name':'شربت سرفه (نمونه)','brand':'شرکت نمونه','med_type':'شربت','unit':'بوتل','buy_price':80,'sell_price':120,'opening_stock':61,'expiry':'2026-06-30','batch':'B002 (نمونه)','supplier':'شرکت دوایی نمونه'},
          {'name':'پماد (نمونه)','brand':'شرکت دوم (نمونه)','med_type':'پماد','unit':'دانه','buy_price':60,'sell_price':90,'opening_stock':0,'expiry':'2027-01-31','batch':'B003 (نمونه)','supplier':'شرکت دوایی دوم (نمونه)'}]},
        " + Customers + @",
        {'key':'sales','sheet':'فروش','title':'فروش دوا','fields':[
          {'key':'id','label':'کد فروش','type':'id'},
          {'key':'date','label':'تاریخ','type':'jalali-date'},
          {'key':'medicine','label':'دوا','type':'lookup','lookup':{'entity':'medicines','field':'name'}},
          {'key':'customer','label':'مشتری','type':'lookup','lookup':{'entity':'customers','field':'name'}},
          {'key':'unit','label':'واحد','type':'choice','required':true,'choices':['پته','کارتن','بوتل','دانه']},
          {'key':'batch','label':'نمبر بچ','type':'text','required':true},
          {'key':'qty','label':'تعداد (به واحد دوا)','type':'number'},
          {'key':'unit_price','label':'نرخ ثابت هر فروش فی واحد (افغانی)','type':'money','snapshotFrom':{'entity':'medicines','matchField':'name','alsoMatchField':'unit','alsoSelfField':'unit','also2MatchField':'batch','also2SelfField':'batch','valueField':'sell_price','currentLabel':'نرخ فعلی دوا فی واحد (افغانی)'}},
          {'key':'total','label':'مجموع (افغانی)','type':'formula','formula':'{qty}*{unit_price}','total':true},
          {'key':'paid','label':'پرداخت‌شده (افغانی)','type':'money','total':true},
          {'key':'balance','label':'باقی‌مانده قرض (افغانی)','type':'formula','formula':'{total}-{paid}','total':true},
          {'key':'status','label':'حالت فروش','type':'choice','choices':['تکمیل','برگشتی','لغو']}],
         'rows':[
          {'date':'1403/07/15','medicine':'پاراسیتامول (نمونه)','customer':'احمد (نمونه)','qty':2,'unit':'پته','batch':'B001 (نمونه)','unit_price':50,'paid':100,'status':'تکمیل'},
          {'date':'1403/07/15','medicine':'شربت سرفه (نمونه)','customer':'فاطمه (نمونه)','qty':1,'unit':'بوتل','batch':'B002 (نمونه)','unit_price':120,'paid':50,'status':'تکمیل'},
          {'date':'1403/07/16','medicine':'پماد (نمونه)','customer':'علی (نمونه)','qty':1,'unit':'دانه','batch':'B003 (نمونه)','unit_price':90,'paid':90,'status':'تکمیل'}]},
        {'key':'purchases','sheet':'خرید دوا','title':'خرید دوا از شرکت','fields':[
          {'key':'id','label':'کد خرید','type':'id'},
          {'key':'date','label':'تاریخ','type':'jalali-date'},
          {'key':'supplier','label':'شرکت تأمین‌کننده','type':'lookup','lookup':{'entity':'suppliers','field':'name'}},
          {'key':'medicine','label':'دوا','type':'lookup','lookup':{'entity':'medicines','field':'name'}},
          {'key':'unit','label':'واحد','type':'choice','required':true,'choices':['پته','کارتن','بوتل','دانه']},
          {'key':'batch','label':'نمبر بچ','type':'text','required':true},
          {'key':'qty','label':'تعداد (به واحد دوا)','type':'number'},
          {'key':'buy_price','label':'قیمت خرید فی واحد (افغانی)','type':'money'},
          {'key':'total','label':'مجموع خرید (افغانی)','type':'formula','formula':'{qty}*{buy_price}','total':true},
          {'key':'paid','label':'پرداخت‌شده (افغانی)','type':'money','total':true},
          {'key':'balance','label':'باقی‌مانده به شرکت (افغانی)','type':'formula','formula':'{total}-{paid}','total':true},
          {'key':'status','label':'حالت خرید','type':'choice','choices':['تکمیل','برگشتی','لغو']}],
         'rows':[
          {'date':'1403/07/10','supplier':'شرکت دوایی نمونه','medicine':'پاراسیتامول (نمونه)','qty':100,'unit':'پته','batch':'B001 (نمونه)','buy_price':30,'paid':3000,'status':'تکمیل'},
          {'date':'1403/07/12','supplier':'شرکت دوایی دوم (نمونه)','medicine':'پماد (نمونه)','qty':50,'unit':'دانه','batch':'B003 (نمونه)','buy_price':60,'paid':2000,'status':'تکمیل'}]},
        " + Expenses + @"],
        'summary':{'title':'گزارش کلی دواخانه','metrics':[
          {'label':'تعداد دواها','entity':'medicines','aggregate':'count'},
          {'label':'تعداد تابلیت‌ها','entity':'medicines','field':'med_type','criteria':'تابلیت','aggregate':'countif'},
          {'label':'موجودی دواها (پته)','entity':'medicines','field':'unit','criteria':'پته','sumField':'stock','aggregate':'sumif'},
          {'label':'موجودی دواها (کارتن)','entity':'medicines','field':'unit','criteria':'کارتن','sumField':'stock','aggregate':'sumif'},
          {'label':'موجودی دواها (بوتل)','entity':'medicines','field':'unit','criteria':'بوتل','sumField':'stock','aggregate':'sumif'},
          {'label':'موجودی دواها (دانه)','entity':'medicines','field':'unit','criteria':'دانه','sumField':'stock','aggregate':'sumif'},
          {'label':'مجموع فروش (افغانی)','entity':'sales','field':'total','aggregate':'sum'},
          {'label':'باقی‌مانده قرض مشتریان (افغانی)','entity':'sales','field':'balance','aggregate':'sum'},
          {'label':'قرض قبلی مشتریان (افغانی)','entity':'customers','field':'previous_debt','aggregate':'sum'},
          {'label':'مجموع خرید دوا (افغانی)','entity':'purchases','field':'total','aggregate':'sum'},
          {'label':'باقی‌مانده به شرکت‌ها (افغانی)','entity':'purchases','field':'balance','aggregate':'sum'},
          {'label':'قرض قبلی ما به تأمین‌کنندگان (افغانی)','entity':'suppliers','field':'our_debt','aggregate':'sum'},
          {'label':'مجموع مصارف (افغانی)','entity':'expenses','field':'amount','aggregate':'sum'}]}}";

        // ---------- موبایل فروشی ----------
        // Phones are a per-IMEI register (imei required, one row per
        // device), so stock is per device: opening (1) minus sales of
        // THAT imei. The old model-matched aggregate added every
        // purchase qty and subtracted every sale on every row of the
        // model, and the summary then summed that per-model number
        // once per IMEI row. Bulk purchases enter stock when each
        // device is registered with its IMEI.
        private const string MobileShop = @"{
        'kind':'mobile_shop','title':'دیتابیس موبایل فروشی {organization}','language':'fa','rtl':true,
        'capacity':300,'sampleData':true,'entities':[
        {'key':'phones','sheet':'موبایل‌ها','title':'موبایل‌ها و موجودی','fields':[
          {'key':'id','label':'کد موبایل','type':'id'},
          {'key':'model','label':'مدل موبایل','type':'text','required':true},
          {'key':'brand','label':'برند','type':'choice','choices':['سامسونگ','آیفون','شیائومی','هواوی','انفینیکس','تکنو','سایر']},
          {'key':'memory','label':'حافظه','type':'text'},
          {'key':'color','label':'رنگ','type':'text'},
          {'key':'imei','label':'نمبر IMEI','type':'text','required':true},
          {'key':'condition','label':'وضعیت','type':'choice','choices':['نو','مستعمل','در ترمیم']},
          {'key':'buy_price','label':'قیمت خرید (افغانی)','type':'money'},
          {'key':'sell_price','label':'قیمت فروش (افغانی)','type':'money'},
          {'key':'opening_stock','label':'موجودی اول دوره','type':'number'},
          {'key':'stock','label':'موجودی فعلی (دانه)','type':'formula','total':true,
           'aggregate':{'baseField':'opening_stock','selfMatchField':'imei','terms':[
             {'entity':'sales','matchField':'imei','sign':-1,
              'excludeField':'status','excludeValues':['لغو','برگشتی']}]}}],
         'rows':[
          {'model':'مدل نمونه الف','brand':'سامسونگ','memory':'128GB','color':'سیاه','imei':'000000000000001 (نمونه)','condition':'نو','buy_price':12000,'sell_price':14000,'opening_stock':1},
          {'model':'مدل نمونه ب','brand':'شیائومی','memory':'256GB','color':'آبی','imei':'000000000000002 (نمونه)','condition':'نو','buy_price':9000,'sell_price':10500,'opening_stock':1},
          {'model':'مدل نمونه ج','brand':'آیفون','memory':'128GB','color':'سفید','imei':'000000000000003 (نمونه)','condition':'مستعمل','buy_price':20000,'sell_price':23000,'opening_stock':1}]},
        {'key':'customers','sheet':'مشتریان','title':'مشتریان','fields':[
          {'key':'id','label':'کد مشتری','type':'id'},
          {'key':'name','label':'نام','type':'text','required':true},
          {'key':'phone','label':'شماره تماس','type':'phone'},
          {'key':'tazkira','label':'نمبر تذکره','type':'text'},
          {'key':'province','label':'ولایت','type':'choice','choices':'provinces'},
          {'key':'previous_debt','label':'قرض قبلی (افغانی)','type':'money','total':true}],
         'rows':[
          {'name':'احمد (نمونه)','phone':'0700 000 000','tazkira':'0000-0000 (نمونه)','province':'کابل','previous_debt':0},
          {'name':'علی (نمونه)','phone':'0700 000 002','tazkira':'0000-0002 (نمونه)','province':'بلخ','previous_debt':3000}]},
        {'key':'sales','sheet':'فروش','title':'فروش موبایل','fields':[
          {'key':'id','label':'کد فروش','type':'id'},
          {'key':'date','label':'تاریخ','type':'jalali-date'},
          {'key':'phone_model','label':'مدل موبایل','type':'lookup','lookup':{'entity':'phones','field':'model'}},
          {'key':'customer','label':'مشتری','type':'lookup','lookup':{'entity':'customers','field':'name'}},
          {'key':'imei','label':'نمبر IMEI','type':'lookup','lookup':{'entity':'phones','field':'imei'}},
          {'key':'price','label':'نرخ ثابت هر فروش (افغانی)','type':'money','snapshotFrom':{'entity':'phones','matchField':'imei','valueField':'sell_price','currentLabel':'نرخ فعلی موبایل (افغانی)'}},
          {'key':'discount','label':'تخفیف (افغانی)','type':'money','total':true},
          {'key':'total','label':'مجموع قابل پرداخت (افغانی)','type':'formula','formula':'{price}-{discount}','total':true},
          {'key':'paid','label':'پرداخت‌شده / پیش‌پرداخت (افغانی)','type':'money','total':true},
          {'key':'balance','label':'باقی‌مانده قسط (افغانی)','type':'formula','formula':'{total}-{paid}','total':true},
          {'key':'status','label':'حالت فروش','type':'choice','choices':['تکمیل','برگشتی','لغو']}],
         'rows':[
          {'date':'1403/07/15','phone_model':'مدل نمونه الف','customer':'احمد (نمونه)','imei':'000000000000001 (نمونه)','price':14000,'discount':500,'paid':10000,'status':'تکمیل'},
          {'date':'1403/07/16','phone_model':'مدل نمونه ب','customer':'علی (نمونه)','imei':'000000000000002 (نمونه)','price':10500,'discount':0,'paid':10500,'status':'تکمیل'}]},
        {'key':'repairs','sheet':'ترمیم','title':'ترمیم موبایل مشتریان','fields':[
          {'key':'id','label':'کد ترمیم','type':'id'},
          {'key':'received_date','label':'تاریخ دریافت','type':'jalali-date'},
          {'key':'customer','label':'مشتری','type':'lookup','lookup':{'entity':'customers','field':'name'}},
          {'key':'model','label':'مدل موبایل','type':'text'},
          {'key':'problem','label':'عیب / مشکل','type':'text'},
          {'key':'repair_cost','label':'هزینه ترمیم (افغانی)','type':'money','total':true},
          {'key':'advance','label':'پیش‌پرداخت (افغانی)','type':'money','total':true},
          {'key':'balance','label':'باقی‌مانده (افغانی)','type':'formula','formula':'{repair_cost}-{advance}','total':true},
          {'key':'status','label':'وضعیت','type':'choice','choices':['در حال ترمیم','آماده','تحویل‌شده','لغو']},
          {'key':'delivery_date','label':'تاریخ تحویل','type':'jalali-date'}],
         'rows':[
          {'received_date':'1403/07/15','customer':'احمد (نمونه)','model':'مدل نمونه الف','problem':'شکستگی صفحه (نمونه)','repair_cost':2500,'advance':1000,'status':'در حال ترمیم','delivery_date':'1403/07/18'},
          {'received_date':'1403/07/16','customer':'علی (نمونه)','model':'مدل نمونه ب','problem':'بطری (نمونه)','repair_cost':800,'advance':800,'status':'آماده','delivery_date':'1403/07/17'}]},
        " + Suppliers + @",
        {'key':'purchases','sheet':'خرید موبایل','title':'خرید موبایل از تأمین‌کننده','fields':[
          {'key':'id','label':'کد خرید','type':'id'},
          {'key':'date','label':'تاریخ','type':'jalali-date'},
          {'key':'supplier','label':'تأمین‌کننده','type':'lookup','lookup':{'entity':'suppliers','field':'name'}},
          {'key':'model','label':'مدل موبایل','type':'text'},
          {'key':'qty','label':'تعداد','type':'number','total':true},
          {'key':'buy_price','label':'قیمت خرید فی دانه (افغانی)','type':'money'},
          {'key':'total','label':'مجموع خرید (افغانی)','type':'formula','formula':'{qty}*{buy_price}','total':true},
          {'key':'paid','label':'پرداخت‌شده (افغانی)','type':'money','total':true},
          {'key':'balance','label':'باقی‌مانده به تأمین‌کننده (افغانی)','type':'formula','formula':'{total}-{paid}','total':true},
          {'key':'status','label':'حالت خرید','type':'choice','choices':['تکمیل','برگشتی','لغو']}],
         'rows':[
          {'date':'1403/07/10','supplier':'شرکت تأمین‌کننده نمونه','model':'مدل نمونه الف','qty':5,'buy_price':12000,'paid':50000,'status':'تکمیل'},
          {'date':'1403/07/12','supplier':'تأمین‌کننده دوم (نمونه)','model':'مدل نمونه ب','qty':8,'buy_price':9000,'paid':72000,'status':'تکمیل'}]},
        " + Expenses + @"],
        'summary':{'title':'گزارش کلی موبایل فروشی','metrics':[
          {'label':'تعداد مدل‌های موبایل','entity':'phones','aggregate':'count'},
          {'label':'تعداد موبایل‌های نو','entity':'phones','field':'condition','criteria':'نو','aggregate':'countif'},
          {'label':'تعداد ترمیم‌های در حال انجام','entity':'repairs','field':'status','criteria':'در حال ترمیم','aggregate':'countif'},
          {'label':'مجموع موجودی موبایل','entity':'phones','field':'stock','aggregate':'sum'},
          {'label':'مجموع فروش (افغانی)','entity':'sales','field':'total','aggregate':'sum'},
          {'label':'باقی‌مانده قسط مشتریان (افغانی)','entity':'sales','field':'balance','aggregate':'sum'},
          {'label':'قرض قبلی مشتریان (افغانی)','entity':'customers','field':'previous_debt','aggregate':'sum'},
          {'label':'مجموع هزینه ترمیم (افغانی)','entity':'repairs','field':'repair_cost','aggregate':'sum'},
          {'label':'مجموع خرید موبایل (افغانی)','entity':'purchases','field':'total','aggregate':'sum'},
          {'label':'قرض قبلی ما به تأمین‌کنندگان (افغانی)','entity':'suppliers','field':'our_debt','aggregate':'sum'},
          {'label':'مجموع مصارف (افغانی)','entity':'expenses','field':'amount','aggregate':'sum'}]}}";

        // ---------- رستورانت ----------
        private const string Restaurant = @"{
        'kind':'restaurant','title':'دیتابیس رستورانت {organization}','language':'fa','rtl':true,
        'capacity':300,'sampleData':true,'entities':[
        {'key':'menu','sheet':'منیو','title':'منیو غذا','fields':[
          {'key':'id','label':'کد غذا','type':'id'},
          {'key':'name','label':'نام غذا','type':'text','required':true},
          {'key':'category','label':'کتگوری','type':'choice','choices':['غذای اصلی','کباب','پلو','سوپ','نوشیدنی','شیرینی','سایر']},
          {'key':'price','label':'قیمت فی پرس (افغانی)','type':'money'},
          {'key':'status','label':'وضعیت','type':'choice','choices':['موجود','تمام‌شده']}],
         'rows':[
          {'name':'قابلی پلو (نمونه)','category':'پلو','price':250,'status':'موجود'},
          {'name':'کباب (نمونه)','category':'کباب','price':300,'status':'موجود'},
          {'name':'سوپ (نمونه)','category':'سوپ','price':100,'status':'موجود'},
          {'name':'چای (نمونه)','category':'نوشیدنی','price':30,'status':'موجود'}]},
        " + Customers + @",
        {'key':'orders','sheet':'سفارش‌ها','title':'سفارش‌های روزانه','fields':[
          {'key':'id','label':'کد سفارش','type':'id'},
          {'key':'date','label':'تاریخ','type':'jalali-date'},
          {'key':'table_no','label':'نمبر میز','type':'text'},
          {'key':'dish','label':'غذا','type':'lookup','lookup':{'entity':'menu','field':'name'}},
          {'key':'customer','label':'مشتری','type':'lookup','lookup':{'entity':'customers','field':'name'}},
          {'key':'qty','label':'تعداد پرس','type':'number','total':true},
          {'key':'unit_price','label':'نرخ ثابت هر فروش فی پرس (افغانی)','type':'money','snapshotFrom':{'entity':'menu','matchField':'name','valueField':'price','currentLabel':'نرخ فعلی غذا فی پرس (افغانی)'}},
          {'key':'total','label':'مجموع (افغانی)','type':'formula','formula':'{qty}*{unit_price}','total':true},
          {'key':'paid','label':'پرداخت‌شده (افغانی)','type':'money','total':true},
          {'key':'balance','label':'باقی‌مانده قرض (افغانی)','type':'formula','formula':'{total}-{paid}','total':true},
          {'key':'status','label':'حالت سفارش','type':'choice','choices':['تکمیل','لغو']}],
         'rows':[
          {'date':'1403/07/15','table_no':'۱ (نمونه)','dish':'قابلی پلو (نمونه)','customer':'احمد (نمونه)','qty':2,'unit_price':250,'paid':500,'status':'تکمیل'},
          {'date':'1403/07/15','table_no':'۲ (نمونه)','dish':'کباب (نمونه)','customer':'فاطمه (نمونه)','qty':3,'unit_price':300,'paid':600,'status':'تکمیل'},
          {'date':'1403/07/16','table_no':'۳ (نمونه)','dish':'سوپ (نمونه)','customer':'علی (نمونه)','qty':4,'unit_price':100,'paid':400,'status':'تکمیل'}]},
        " + Suppliers + @",
        {'key':'purchases','sheet':'خرید مواد','title':'خرید مواد غذایی','fields':[
          {'key':'id','label':'کد خرید','type':'id'},
          {'key':'date','label':'تاریخ','type':'jalali-date'},
          {'key':'item','label':'نام جنس','type':'text'},
          {'key':'qty','label':'مقدار (به واحد جنس)','type':'number'},
          {'key':'unit','label':'واحد','type':'choice','choices':['کیلو','سیر','کارتن','دانه','لیتر','بوجی']},
          {'key':'buy_price','label':'قیمت خرید فی واحد (افغانی)','type':'money'},
          {'key':'total','label':'مجموع خرید (افغانی)','type':'formula','formula':'{qty}*{buy_price}','total':true},
          {'key':'paid','label':'پرداخت‌شده (افغانی)','type':'money','total':true},
          {'key':'balance','label':'باقی‌مانده به تأمین‌کننده (افغانی)','type':'formula','formula':'{total}-{paid}','total':true},
          {'key':'supplier','label':'تأمین‌کننده','type':'lookup','lookup':{'entity':'suppliers','field':'name'}},
          {'key':'status','label':'حالت خرید','type':'choice','choices':['تکمیل','برگشتی','لغو']}],
         'rows':[
          {'date':'1403/07/10','item':'برنج (نمونه)','qty':5,'unit':'سیر','buy_price':1400,'paid':7000,'supplier':'شرکت تأمین‌کننده نمونه','status':'تکمیل'},
          {'date':'1403/07/12','item':'گوشت (نمونه)','qty':20,'unit':'کیلو','buy_price':450,'paid':6000,'supplier':'تأمین‌کننده دوم (نمونه)','status':'تکمیل'}]},
        {'key':'expenses','sheet':'مصارف','title':'مصارف رستورانت','fields':[
          {'key':'id','label':'کد مصرف','type':'id'},
          {'key':'date','label':'تاریخ','type':'jalali-date'},
          {'key':'category','label':'کتگوری مصرف','type':'choice','choices':['کرایه','گاز و تیل','برق','معاش کارمندان','ترانسپورت','سایر']},
          {'key':'description','label':'شرح','type':'text'},
          {'key':'amount','label':'مبلغ (افغانی)','type':'money','total':true},
          {'key':'paid_to','label':'پرداخت به','type':'text'}],
         'rows':[
          {'date':'1403/07/01','category':'کرایه','description':'کرایه ماه میزان (نمونه)','amount':20000,'paid_to':'مالک (نمونه)'},
          {'date':'1403/07/10','category':'گاز و تیل','description':'گاز آشپزخانه (نمونه)','amount':3000,'paid_to':'فروشنده گاز (نمونه)'}]}],
        'summary':{'title':'گزارش کلی رستورانت','metrics':[
          {'label':'تعداد غذاهای منیو','entity':'menu','aggregate':'count'},
          {'label':'تعداد غذاهای موجود','entity':'menu','field':'status','criteria':'موجود','aggregate':'countif'},
          {'label':'مجموع فروش سفارش‌ها (افغانی)','entity':'orders','field':'total','aggregate':'sum'},
          {'label':'باقی‌مانده قرض مشتریان (افغانی)','entity':'orders','field':'balance','aggregate':'sum'},
          {'label':'قرض قبلی مشتریان (افغانی)','entity':'customers','field':'previous_debt','aggregate':'sum'},
          {'label':'مجموع خرید مواد (افغانی)','entity':'purchases','field':'total','aggregate':'sum'},
          {'label':'باقی‌مانده به تأمین‌کنندگان (افغانی)','entity':'purchases','field':'balance','aggregate':'sum'},
          {'label':'قرض قبلی ما به تأمین‌کنندگان (افغانی)','entity':'suppliers','field':'our_debt','aggregate':'sum'},
          {'label':'مجموع مصارف (افغانی)','entity':'expenses','field':'amount','aggregate':'sum'}]}}";
        // ---------- Government office family (دفاتر دولتی) ----------
        // Composed from primitives; rates/grades configurable, never invented.
        private const string GovPayroll = @"{
          'kind':'gov_payroll','title':'دیتابیس حاضری و معاش دولتی {organization}',
          'language':'fa','rtl':true,
          'compose':['gov_employee','attendance','leave','gov_payroll','summary_metrics']}";

        private const string Correspondence = @"{
          'kind':'correspondence','title':'دفتر وارده و صادره {organization}',
          'language':'fa','rtl':true,
          'compose':['correspondence','archive_file','approval','summary_metrics']}";

        private const string Warehouse = @"{
          'kind':'warehouse','title':'دیتابیس تحویلخانه {organization}',
          'language':'fa','rtl':true,
          'compose':['warehouse_issue','supplier','employee','summary_metrics']}";

    }
}
