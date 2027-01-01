using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Security;

namespace OMNIX.Core.Context
{
    /// <summary>
    /// Pure (no-COM) catalog, argument validation, bilingual preview text and
    /// deterministic transforms for the expanded Excel capability set
    /// implemented in OfficeCapabilityExcel. Everything here is unit-tested
    /// without Office: the same Validate() runs before confirmation
    /// (DescribePreview) and again at Apply, so what the user approves is
    /// exactly what executes. No VBA, shell, external links or arbitrary
    /// files: every capability is a whitelisted object-model operation on
    /// the active workbook with bounded ranges.
    /// </summary>
    public static class ExcelCapabilityPlan
    {
        public const int MaxRangeCells = 10000;
        public const int MaxTextChars = 1000;

        public sealed class Entry
        {
            public string Id;
            public string Category;
            public string DescriptionEn;
            public string DescriptionFa;
            public string Arguments;
            /// <summary>True when Edit mode must still confirm (destructive,
            /// overwriting, hiding or document-wide). Mirrored into
            /// ToolRisk.HighRiskCapabilities; a test keeps the two in sync.</summary>
            public bool HighRisk;
        }

        public sealed class Plan
        {
            public Entry Entry;
            public JObject Args;
            public string PreviewEn;
            public string PreviewFa;
            public string Preview { get { return PreviewEn + " / " + PreviewFa; } }
        }

        private static Entry E(string id, string category, string en, string fa,
            string args, bool highRisk = false)
        {
            return new Entry
            {
                Id = id, Category = category, DescriptionEn = en,
                DescriptionFa = fa, Arguments = args, HighRisk = highRisk
            };
        }

        public static readonly Entry[] Catalog =
        {
            // ---- Range data transforms (journal-snapshotted by address) ----
            E("range.transpose","Range",
              "Transpose a bounded range (rows become columns) into an exact-size destination range, values and formulas.",
              "یک محدودهٔ محدود را ترانهاده کنید (سطرها ستون می‌شوند) در محدودهٔ مقصد با اندازهٔ دقیق، با مقدارها و فرمول‌ها.",
              "sheet,address,destinationSheet(optional),destinationAddress", true),
            E("range.text_to_columns","Data",
              "Split one column of delimited text into columns (comma/semicolon/tab/space/pipe). Refuses if the spill would overwrite non-empty cells to the right; fields stay text unless fieldFormat=general.",
              "یک ستون متن جداشده با جداکننده را به چند ستون تقسیم کنید (کامه/نقطه‌کامه/تب/فاصله/خط عمودی). اگر خانه‌های سمت راست خالی نباشند رد می‌شود؛ فیلدها متن می‌مانند مگر fieldFormat=general.",
              "sheet,address,delimiter=comma|semicolon|tab|space|pipe,consecutiveDelimiters=false,fieldFormat=text|general", true),
            E("range.fill_up","Formula",
              "Fill bottom row formulas/values up through the range.",
              "فرمول‌ها/مقدارهای سطر پایینی را به بالا در سراسر محدوده پر کنید.",
              "sheet,address", true),
            E("range.fill_left","Formula",
              "Fill right column formulas/values left through the range.",
              "فرمول‌ها/مقدارهای ستون راستی را به چپ در سراسر محدوده پر کنید.",
              "sheet,address", true),
            E("range.fill_series","Formula",
              "Fill a deterministic linear or growth number series from the first cell of a row/column range.",
              "یک سلسلهٔ عددی خطی یا رشدی قطعی را از خانهٔ اول یک محدودهٔ سطری/ستونی پر کنید.",
              "sheet,address,type=linear|growth,step,stop(optional)", true),
            E("range.trim_text","Editing",
              "Trim leading/trailing spaces in text cells (optionally collapse repeated inner spaces). Formulas and numbers untouched.",
              "فاصله‌های آغاز و پایان خانه‌های متنی را حذف کنید (اختیاری: فاصله‌های تکراری داخلی را یکی کنید). فرمول‌ها و عددها دست‌نخورده می‌مانند.",
              "sheet,address,collapseSpaces=true", true),
            E("range.change_case","Editing",
              "Change letter case of text cells: upper, lower, title or sentence. Formulas and numbers untouched.",
              "حالت حروف خانه‌های متنی را تغییر دهید: بزرگ، کوچک، عنوانی یا جمله‌ای. فرمول‌ها و عددها دست‌نخورده می‌مانند.",
              "sheet,address,case=upper|lower|title|sentence", true),
            E("range.normalize_digits","Editing",
              "Convert digits in text cells between Latin (123), Persian (۱۲۳) and Arabic-Indic (١٢٣) forms.",
              "رقم‌های خانه‌های متنی را میان شکل‌های لاتین (123)، فارسی (۱۲۳) و عربی (١٢٣) تبدیل کنید.",
              "sheet,address,target=latin|persian|arabic", true),
            E("range.fill_blanks","Editing",
              "Fill blank cells in a range from the value above in each column, or with one constant value.",
              "خانه‌های خالی یک محدوده را از مقدار بالای هر ستون، یا با یک مقدار ثابت، پر کنید.",
              "sheet,address,mode=above|value,value(optional)", true),
            E("range.delete_blank_rows","Editing",
              "Delete rows that are completely blank inside the range, shifting the range columns up. Other columns untouched.",
              "سطرهایی را که در محدوده کاملاً خالی‌اند حذف کنید و ستون‌های محدوده را به بالا بکشید. ستون‌های دیگر دست‌نخورده می‌مانند.",
              "sheet,address", true),
            E("range.subtotal","Data",
              "Insert subtotal rows grouped by one column (sum/count/average/max/min/product). Inserts rows; journal restore of the original range is best-effort.",
              "سطرهای جمع فرعی را بر اساس یک ستون درج کنید (جمع/شمارش/میانگین/بیشینه/کمینه/حاصل‌ضرب). سطر درج می‌شود؛ بازگردانی ژورنال بهترین تلاش است.",
              "sheet,address,groupByColumn,totalColumns=[2,3],function=sum|count|average|max|min|product,replace=true,summaryBelow=true", true),
            E("range.advanced_filter","Filter",
              "Filter a range in place using a criteria range on the same sheet (headers must match). Optionally unique records only.",
              "یک محدوده را درجا با محدودهٔ معیار در همان ورق پالایش کنید (سرستون‌ها باید یکی باشند). اختیاری: فقط رکوردهای یکتا.",
              "sheet,address,criteriaAddress,uniqueOnly=false", true),
            E("range.locked","Protection",
              "Set locked / formula-hidden flags on a range (takes effect when the sheet is protected).",
              "پرچم‌های قفل‌شده / فرمول‌پنهان را برای یک محدوده تنظیم کنید (با محافظت ورق اثر می‌کند).",
              "sheet,address,locked=true,formulaHidden=false"),

            // ---- Sort / filter ----
            E("sort.multi","Sort",
              "Sort a rectangular range by up to four key columns, each ascending or descending.",
              "یک محدودهٔ مستطیلی را بر اساس حداکثر چهار ستون کلیدی، هر یک صعودی یا نزولی، مرتب کنید.",
              "sheet,address,keys=[{column,descending}],hasHeader=true", true),
            E("filter.top_items","Filter",
              "AutoFilter one field to its top N items (or top N percent).",
              "یک فیلد را با پالایهٔ خودکار به N مورد برتر (یا N درصد برتر) محدود کنید.",
              "sheet,address,field,count=10,percent=false", true),
            E("filter.custom","Filter",
              "AutoFilter one field by one or two numeric comparisons joined with and/or.",
              "یک فیلد را با پالایهٔ خودکار بر اساس یک یا دو مقایسهٔ عددی با «و»/«یا» پالایش کنید.",
              "sheet,address,field,operator=greaterThan|greaterOrEqual|lessThan|lessOrEqual|equal|notEqual,value,join=and|or(optional),operator2(optional),value2(optional)", true),
            E("filter.by_color","Filter",
              "AutoFilter one field to cells filled with an exact color.",
              "یک فیلد را با پالایهٔ خودکار به خانه‌های پرشده با یک رنگ دقیق محدود کنید.",
              "sheet,address,field,color=#RRGGBB", true),
            E("filter.remove","Filter",
              "Remove AutoFilter drop-downs and criteria from the sheet entirely.",
              "پالایهٔ خودکار و معیارهای آن را کاملاً از ورق بردارید.",
              "sheet", true),

            // ---- Data validation ----
            E("validation.text_length","Data Validation",
              "Validate text length between min and max characters.",
              "درازی متن را میان کمینه و بیشینهٔ نویسه‌ها اعتبارسنجی کنید.",
              "sheet,address,min=0,max=255,ignoreBlank=true"),
            E("validation.time","Data Validation",
              "Validate times between HH:mm min and max.",
              "زمان‌ها را میان کمینه و بیشینهٔ HH:mm اعتبارسنجی کنید.",
              "sheet,address,min=HH:mm,max=HH:mm,ignoreBlank=true"),
            E("validation.custom_formula","Data Validation",
              "Validate with a custom in-workbook formula (external/web functions refused).",
              "با یک فرمول سفارشی درون کتاب کار اعتبارسنجی کنید (تابع‌های بیرونی/وب رد می‌شوند).",
              "sheet,address,formula,ignoreBlank=true,alertStyle=stop|warning|information"),
            E("validation.alert","Data Validation",
              "Set input prompt and error alert text/style on existing data validation.",
              "متن و سبک پیام ورودی و هشدار خطا را روی اعتبارسنجی موجود تنظیم کنید.",
              "sheet,address,style=stop|warning|information,inputTitle,inputMessage,errorTitle,errorMessage,showInput=true,showError=true"),

            // ---- Conditional formatting ----
            E("conditional.between","Conditional Formatting",
              "Highlight cells whose value is between min and max.",
              "خانه‌هایی را که مقدارشان میان کمینه و بیشینه است برجسته کنید.",
              "sheet,address,min=0,max=100,fillColor=#FFF2CC"),
            E("conditional.color_scale","Conditional Formatting",
              "Apply a two- or three-color scale (min, optional midpoint, max).",
              "یک مقیاس دو یا سه‌رنگه اعمال کنید (کمینه، نقطهٔ میانی اختیاری، بیشینه).",
              "sheet,address,minColor=#F8696B,midColor=#FFEB84(optional),maxColor=#63BE7B"),
            E("conditional.data_bar","Conditional Formatting",
              "Apply in-cell data bars in one color.",
              "نوارهای دادهٔ درون‌خانه‌ای با یک رنگ اعمال کنید.",
              "sheet,address,color=#638EC6"),
            E("conditional.icon_set","Conditional Formatting",
              "Apply a three-icon set (arrows, traffic lights, symbols or flags).",
              "یک مجموعهٔ سه‌نشانه‌ای اعمال کنید (پیکان‌ها، چراغ راهنمایی، نمادها یا پرچم‌ها).",
              "sheet,address,set=arrows|traffic|symbols|flags"),
            E("conditional.top10","Conditional Formatting",
              "Highlight the top or bottom N values (or N percent).",
              "N مقدار برتر یا پایین‌تر (یا N درصد) را برجسته کنید.",
              "sheet,address,rank=10,percent=false,bottom=false,fillColor=#FFF2CC"),
            E("conditional.duplicates","Conditional Formatting",
              "Highlight duplicate values, or unique values when unique=true.",
              "مقدارهای تکراری را برجسته کنید، یا مقدارهای یکتا را وقتی unique=true است.",
              "sheet,address,unique=false,fillColor=#FFC7CE"),

            // ---- Tables ----
            E("table.display","Table",
              "Toggle table banded rows/columns, header row, first/last column emphasis.",
              "سطرها/ستون‌های راه‌راه، سطر سرستون و تأکید ستون اول/آخر جدول را روشن/خاموش کنید.",
              "sheet,name,bandedRows,bandedColumns,headerRow,firstColumn,lastColumn"),
            E("table.rename","Table",
              "Rename a table (refuses a name already in use).",
              "نام یک جدول را تغییر دهید (نامی که در حال استفاده است رد می‌شود).",
              "sheet,name,newName"),
            E("table.add_column","Table",
              "Add a column to a table, optionally named and at a position.",
              "یک ستون به جدول بیفزایید، اختیاری با نام و در یک جایگاه.",
              "sheet,name,columnName(optional),position(optional)"),
            E("table.delete_column","Table",
              "Delete one table column by name or one-based index, with its data.",
              "یک ستون جدول را با نام یا شمارهٔ یک‌مبنا، همراه داده‌اش، حذف کنید.",
              "sheet,name,column", true),
            E("table.total_function","Table",
              "Set a table column totals-row function (sum/count/average/max/min/stdDev/var/none) and show the totals row.",
              "تابع سطر جمع یک ستون جدول را تنظیم کنید (جمع/شمارش/میانگین/بیشینه/کمینه/انحراف معیار/واریانس/هیچ) و سطر جمع را نشان دهید.",
              "sheet,name,column,function=sum|count|average|max|min|stdDev|var|none"),
            E("table.calculated_column","Table",
              "Write one validated in-workbook formula down a whole table column (overwrites its current contents).",
              "یک فرمول اعتبارسنجی‌شدهٔ درون کتاب کار را در سراسر یک ستون جدول بنویسید (محتوای کنونی آن بازنویسی می‌شود).",
              "sheet,name,column,formula", true),

            // ---- Names / protection / workbook ----
            E("name.define_sheet","Names",
              "Create/update a sheet-scoped named range (visible only on that sheet).",
              "یک محدودهٔ نام‌دار در سطح ورق بسازید/به‌روز کنید (فقط در همان ورق دیده می‌شود).",
              "name,sheet,address", true),
            E("name.visible","Names",
              "Show or hide a workbook-level defined name in Name Manager.",
              "یک نام تعریف‌شدهٔ سطح کتاب کار را در مدیر نام‌ها نشان دهید یا پنهان کنید.",
              "name,visible=true", true),
            E("protection.allow_edit","Protection",
              "Allow editing one range while the sheet is protected (no password).",
              "ویرایش یک محدوده را هنگام محافظت ورق اجازه دهید (بدون گذرواژه).",
              "sheet,address,title", true),
            E("protection.allow_edit_delete","Protection",
              "Remove an allow-edit range by its title.",
              "یک محدودهٔ مجاز ویرایش را با عنوانش بردارید.",
              "sheet,title", true),
            E("workbook.properties","Workbook",
              "Set workbook document properties (title, author, subject, keywords, comments, category, company).",
              "ویژگی‌های سند کتاب کار را تنظیم کنید (عنوان، نویسنده، موضوع، کلیدواژه‌ها، دیدگاه‌ها، رده، شرکت).",
              "title,author,subject,keywords,comments,category,company"),
            E("calc.mode","Calculation",
              "Set calculation mode: automatic, manual, or automatic except data tables. Manual leaves formulas stale until recalculation.",
              "حالت محاسبه را تنظیم کنید: خودکار، دستی، یا خودکار جز جدول‌های داده. حالت دستی فرمول‌ها را تا محاسبهٔ دوباره کهنه نگه می‌دارد.",
              "mode=automatic|manual|automaticNoTables", true),

            // ---- View / outline / page ----
            E("worksheet.right_to_left","View",
              "Show the sheet right-to-left (Persian/Arabic layout) or left-to-right.",
              "ورق را راست‌به‌چپ (چیدمان فارسی/عربی) یا چپ‌به‌راست نشان دهید.",
              "sheet,enabled=true"),
            E("view.split_panes","View",
              "Split the window at a cell without freezing; split at A1 removes the split.",
              "پنجره را در یک خانه بدون ثابت‌کردن تقسیم کنید؛ تقسیم در A1 تقسیم را برمی‌دارد.",
              "sheet,address"),
            E("view.sheet_view","View",
              "Switch sheet view: normal, page break preview or page layout.",
              "نمای ورق را تغییر دهید: عادی، پیش‌نمایش شکست صفحه یا چیدمان صفحه.",
              "sheet,view=normal|pageBreak|pageLayout"),
            E("view.formulas","View",
              "Show formulas instead of results on the sheet, or hide them again.",
              "فرمول‌ها را به جای نتیجه‌ها در ورق نشان دهید، یا دوباره پنهان کنید.",
              "sheet,visible=true"),
            E("outline.show_levels","Outline",
              "Show outline detail up to the given row/column levels (0 leaves that axis unchanged).",
              "جزئیات طرح کلی را تا سطح‌های سطر/ستون داده‌شده نشان دهید (۰ آن محور را بی‌تغییر می‌گذارد).",
              "sheet,rowLevel=0..8,columnLevel=0..8"),
            E("outline.summary_position","Outline",
              "Place outline summary rows below/above detail and summary columns right/left of detail.",
              "سطرهای خلاصهٔ طرح کلی را پایین/بالای جزئیات و ستون‌های خلاصه را راست/چپ جزئیات بگذارید.",
              "sheet,summaryBelow=true,summaryRight=true"),
            E("page.setup","Page Layout",
              "Apply whole print setup once: orientation, A4, fit-to-pages (wide/tall), repeated rows, footer, gridlines. Guarded per property.",
              "تنظیم کامل چاپ را یک‌جا اعمال کنید: جهت، A4، برازش به صفحه‌ها، سطر تکرارشونده، پابرگ و خط‌های شبکه.",
              "sheet,orientation=portrait|landscape,fitWide=0..10,fitTall=0..100,repeatRows=$4:$4,footer,gridlines=true|false OR items=[{sheet,...}] for many sheets in one stage", true),
            E("page.scale","Page Layout",
              "Scale the printout to a percentage (clears fit-to-pages).",
              "چاپ را به یک درصد مقیاس کنید (برازش به صفحه‌ها پاک می‌شود).",
              "sheet,percent=10..400", true),
            E("page.header_footer_sides","Page Layout",
              "Set left/right header and footer text (center sections are page.header_footer).",
              "متن سربرگ و پابرگ چپ/راست را تنظیم کنید (بخش‌های میانی با page.header_footer است).",
              "sheet,leftHeader,rightHeader,leftFooter,rightFooter", true),
            E("page.order","Page Layout",
              "Set print page order: down then over, or over then down.",
              "ترتیب صفحه‌های چاپ را تنظیم کنید: پایین سپس راست، یا راست سپس پایین.",
              "sheet,order=downThenOver|overThenDown"),
            E("print_titles.clear","Page Layout",
              "Clear repeated print title rows and columns.",
              "سطرها و ستون‌های تکرارشوندهٔ عنوان چاپ را پاک کنید.",
              "sheet", true),

            // ---- Charts ----
            E("chart.position","Chart",
              "Move/resize a named chart (points).",
              "یک نمودار نام‌دار را جابه‌جا/تغییر اندازه دهید (نقطه).",
              "sheet,name,left,top,width,height"),
            E("chart.rename","Chart",
              "Rename a chart (refuses a name already used on the sheet).",
              "نام یک نمودار را تغییر دهید (نامی که در ورق استفاده شده رد می‌شود).",
              "sheet,name,newName"),
            E("chart.style","Chart",
              "Apply a built-in chart style (1-48).",
              "یک سبک آمادهٔ نمودار اعمال کنید (۱ تا ۴۸).",
              "sheet,name,style=1..48"),
            E("chart.trendline","Chart",
              "Add a trendline to one series (linear/exponential/logarithmic/power/moving average), optionally showing equation and R-squared.",
              "به یک سری خط روند بیفزایید (خطی/نمایی/لگاریتمی/توانی/میانگین متحرک)، اختیاری با نمایش معادله و R².",
              "sheet,name,series=1,type=linear|exponential|logarithmic|power|movingAverage,period(optional),displayEquation=false,displayRSquared=false"),
            E("chart.series_format","Chart",
              "Format one chart series fill color, line color and line width.",
              "رنگ پرکردن، رنگ خط و پهنای خط یک سری نمودار را قالب‌بندی کنید.",
              "sheet,name,series=1,fillColor,lineColor,lineWidth"),
            E("chart.axis_scale","Chart",
              "Set value/category axis minimum, maximum, major unit and linear/log scale.",
              "کمینه، بیشینه، واحد اصلی و مقیاس خطی/لگاریتمی محور مقدار/رده را تنظیم کنید.",
              "sheet,name,axis=value|category,min(optional),max(optional),majorUnit(optional),logScale(optional)"),
            E("chart.data_table","Chart",
              "Show or hide the chart data table, optionally with legend keys.",
              "جدول دادهٔ نمودار را نشان دهید یا پنهان کنید، اختیاری با کلیدهای راهنما.",
              "sheet,name,visible=true,showLegendKey=false"),
            E("chart.gap_overlap","Chart",
              "Set bar/column gap width (0-500) and series overlap (-100..100).",
              "پهنای فاصلهٔ میله/ستون (۰ تا ۵۰۰) و هم‌پوشانی سری‌ها (۱۰۰- تا ۱۰۰) را تنظیم کنید.",
              "sheet,name,gapWidth=0..500,overlap=-100..100"),

            // ---- Shapes / notes / links ----
            E("shape.position","Shapes",
              "Move/resize a worksheet shape (points).",
              "یک شکل ورق را جابه‌جا/تغییر اندازه دهید (نقطه).",
              "sheet,shape,left,top,width,height"),
            E("shape.rename","Shapes",
              "Rename a worksheet shape (refuses a name already used on the sheet).",
              "نام یک شکل ورق را تغییر دهید (نامی که در ورق استفاده شده رد می‌شود).",
              "sheet,shape,newName"),
            E("shape.visible","Shapes",
              "Show or hide a worksheet shape.",
              "یک شکل ورق را نشان دهید یا پنهان کنید.",
              "sheet,shape,visible=true", true),
            E("shape.zorder","Shapes",
              "Move a worksheet shape to front/back or one step forward/backward.",
              "یک شکل ورق را به جلو/عقب یا یک گام جلوتر/عقب‌تر ببرید.",
              "sheet,shape,position=front|back|forward|backward"),
            E("shape.rotate","Shapes",
              "Rotate a worksheet shape by degrees (-360..360).",
              "یک شکل ورق را به اندازهٔ درجه بچرخانید (۳۶۰- تا ۳۶۰).",
              "sheet,shape,degrees"),
            E("shape.duplicate","Shapes",
              "Duplicate a worksheet shape, optionally naming the copy.",
              "یک شکل ورق را تکثیر کنید، اختیاری با نام‌گذاری نسخه.",
              "sheet,shape,newName(optional)"),
            E("hyperlink.delete","Links",
              "Remove hyperlinks from a bounded range, keeping visible text.",
              "پیوندها را از یک محدودهٔ محدود بردارید و متن دیده‌شده را نگه دارید.",
              "sheet,address", true),
            E("note.visible","Notes",
              "Show or hide the legacy note/comment on one cell.",
              "یادداشت/دیدگاه قدیمی یک خانه را نشان دهید یا پنهان کنید.",
              "sheet,address,visible=true", true),

            // ---- PivotTables ----
            E("pivot.style","PivotTable",
              "Apply a built-in pivot table style.",
              "یک سبک آمادهٔ جدول محوری اعمال کنید.",
              "sheet,name,style"),
            E("pivot.grand_totals","PivotTable",
              "Show or hide pivot grand totals for rows and columns.",
              "جمع‌های کلی جدول محوری را برای سطرها و ستون‌ها نشان دهید یا پنهان کنید.",
              "sheet,name,rows=true,columns=true"),
            E("pivot.layout","PivotTable",
              "Set pivot report layout: compact, outline or tabular form.",
              "چیدمان گزارش جدول محوری را تنظیم کنید: فشرده، طرح کلی یا جدولی.",
              "sheet,name,layout=compact|outline|tabular"),
        };

        public static Entry Find(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            string key = id.Trim().ToLowerInvariant();
            foreach (var e in Catalog)
                if (e.Id == key) return e;
            return null;
        }

        // ---------------- argument readers (pure mirrors) ----------------
        public static string S(JObject a, string key, string fallback = "")
        {
            var t = a == null ? null : a[key];
            if (t == null || t.Type == JTokenType.Null) return fallback;
            // A composite arg stringified to its JSON text and was
            // used literally ({"password":{"x":1}} protected the
            // sheet with the JSON as its password): a shape error
            // is a repair error, never text. Scalars still coerce.
            if (t.Type == JTokenType.Object || t.Type == JTokenType.Array)
                throw new ArgumentException(key + " must be a string.");
            return t.ToString();
        }

        /// <summary>True when present AND not JSON null:
        /// {"midColor":null} means "not supplied", as S/B/D read
        /// it — raw null gates validated/applied the fallback.</summary>
        public static bool Has(JObject a, string key)
        {
            var t = a == null ? null : a[key];
            return t != null && t.Type != JTokenType.Null;
        }

        public static bool B(JObject a, string key, bool fallback = false)
        {
            var t = a == null ? null : a[key];
            if (t == null || t.Type == JTokenType.Null) return fallback;
            bool v;
            if (bool.TryParse(t.ToString(), out v)) return v;
            string raw = HostGuards.NormalizeNumericText(t.ToString().Trim());
            if (raw == "1") return true;
            if (raw == "0") return false;
            throw new ArgumentException(key + " must be true or false.");
        }

        public static int I(JObject a, string key, int fallback, int min, int max)
        {
            int v;
            // Persian/Arabic digits and float-form counts ("۵", "5.0")
            // are how weak models write these; invariant parse refused.
            if (!Util.LocalizedNumber.TryParseInteger(
                    S(a, key, fallback.ToString(CultureInfo.InvariantCulture)),
                    out v) || v < min || v > max)
                throw new ArgumentException(key + " must be between " + min + " and " + max + ".");
            return v;
        }

        public static double D(JObject a, string key, double fallback, double min, double max)
        {
            double v;
            if (!Util.LocalizedNumber.TryParseDouble(
                    S(a, key, fallback.ToString(CultureInfo.InvariantCulture)),
                    out v) || double.IsNaN(v) || double.IsInfinity(v) || v < min || v > max)
                throw new ArgumentException(key + " must be between " +
                    min.ToString(CultureInfo.InvariantCulture) + " and " +
                    max.ToString(CultureInfo.InvariantCulture) + ".");
            return v;
        }

        public static string Color(JObject a, string key, string fallback)
        {
            string raw = S(a, key, fallback).Trim();
            if (raw.Length != 7 || raw[0] != '#' || !raw.Substring(1).All(Uri.IsHexDigit))
                throw new ArgumentException(key + " must be #RRGGBB.");
            return raw.ToUpperInvariant();
        }

        public static string Choice(JObject a, string key, string fallback, params string[] allowed)
        {
            string v = S(a, key, fallback).Trim();
            foreach (var option in allowed)
                if (string.Equals(v, option, StringComparison.OrdinalIgnoreCase))
                    return option;
            throw new ArgumentException(key + " must be one of: " + string.Join(", ", allowed) + ".");
        }

        /// <summary>Canonical form of a conditional-format rule
        /// formula for identical-rule detection. Code spaces and
        /// function case are ignored, but string literals keep
        /// their spaces/case verbatim ("a b" is not "ab": the old
        /// space-stripping norm called those the same rule and a
        /// re-apply kept the wrong one). A plain numeric threshold
        /// canonicalises by value, because Excel rewrites 1E-07
        /// as 0.0000001 on read-back and the duplicate stacked.
        /// Only one leading '=' is the formula marker.</summary>
        public static string NormRuleFormula(string formula)
        {
            string f = (formula ?? "").Trim();
            if (f.StartsWith("=", StringComparison.Ordinal))
                f = f.Substring(1).Trim();
            double number;
            if (double.TryParse(f, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out number) &&
                !double.IsNaN(number) && !double.IsInfinity(number))
            {
                // -0 and 0 are the same threshold; Excel reads
                // back "0", so "-0" never matched its own rule.
                if (number == 0) return "0";
                return number.ToString("R",
                    CultureInfo.InvariantCulture);
            }
            var sb = new StringBuilder(f.Length);
            bool inString = false;
            for (int i = 0; i < f.Length; i++)
            {
                char c = f[i];
                if (inString)
                {
                    sb.Append(c);
                    if (c == '"')
                    {
                        if (i + 1 < f.Length && f[i + 1] == '"')
                        { sb.Append('"'); i++; }
                        else inString = false;
                    }
                    continue;
                }
                if (c == '"') { inString = true; sb.Append(c); continue; }
                if (c == ' ' || c == '\t') continue;
                sb.Append(char.ToUpperInvariant(c));
            }
            return sb.ToString();
        }


        /// <summary>Exact CF rule threshold text. Default G keeps
        /// only 15 significant digits, so the applied rule silently
        /// differed from the approved value; R round-trips, and -0
        /// canonicalises to the "0" Excel reads back.</summary>
        public static string CfThreshold(double value)
        {
            if (value == 0) return "0";
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>Refuse a CF/DV-style numeric bound Excel cannot
        /// hold: nonzero magnitudes below Excel's smallest positive
        /// number (~2.2E-308) collapse to 0 or throw inside COM
        /// after the user confirmed the exact threshold.</summary>
        public static double CfBound(JObject a, string key,
            double fallback)
        {
            double value = D(a, key, fallback, -1e15, 1e15);
            if (value != 0 && Math.Abs(value) < 1e-307)
                throw new ArgumentException(key +
                    " is below the smallest number Excel can hold; " +
                    "use 0 or a magnitude of at least 1E-307.");
            return value;
        }

        /// <summary>Canonical print-titles address ("$1:$2" rows,
        /// "$A:$B" columns) from any accepted spelling: whole-row/
        /// column forms (what Excel's own Page Setup shows), or a
        /// cell range whose row/column span is the title span. The
        /// wrong axis, reversed spans and spans over 100 repeated
        /// rows/columns are refused: EntireRow on A1:A10000 used to
        /// repeat 10,000 title rows, while "$1:$2" itself was
        /// refused at preview although Apply accepted it.</summary>
        public static string PrintTitlesAddress(JObject a, bool rows)
        {
            string raw = HostGuards.NormalizeNumericText(
                S(a, "address", "").Trim());
            string text = Agent.Database.JalaliCalendar
                .NormalizeDigits(raw);
            if (text.Length == 0)
                throw new ArgumentException("Missing address.");
            var whole = Regex.Match(text, rows
                ? @"^\$?([0-9]{1,7}):\$?([0-9]{1,7})$"
                : @"^\$?([A-Za-z]{1,3}):\$?([A-Za-z]{1,3})$");
            int first, last;
            if (whole.Success)
            {
                first = rows
                    ? int.Parse(whole.Groups[1].Value,
                        CultureInfo.InvariantCulture)
                    : ColumnIndex(whole.Groups[1].Value);
                last = rows
                    ? int.Parse(whole.Groups[2].Value,
                        CultureInfo.InvariantCulture)
                    : ColumnIndex(whole.Groups[2].Value);
            }
            else
            {
                // Cell range: its span on the title axis counts.
                // ParseAddress also refuses the wrong-axis whole
                // forms, qualifiers and unions.
                Address range = ParseAddress(text, "address",
                    int.MaxValue);
                first = rows ? range.Row1 : range.Col1;
                last = rows ? range.Row2 : range.Col2;
            }
            int limit = rows ? 1048576 : 16384;
            if (first < 1 || last < first || last > limit)
                throw new ArgumentException(
                    "address must be " + (rows
                        ? "title rows like $1:$2 inside the sheet, start not after end."
                        : "title columns like $A:$B inside the sheet, start not after end."));
            if (last - first + 1 > 100)
                throw new ArgumentException(
                    "print titles may repeat at most 100 " +
                    (rows ? "rows." : "columns."));
            return rows
                ? "$" + first + ":$" + last
                : "$" + ColumnName(first) + ":$" + ColumnName(last);
        }

        /// <summary>Word page.numbers duplicate decision (pure, so
        /// the COM applier and tests share it): PageNumbers.Add on
        /// every call stacked another PAGE field in the footer
        /// ("1 1 1"). One existing number with the requested
        /// alignment is kept, a different alignment realigns the
        /// existing number, and stacked duplicates collapse to
        /// one instead of growing.</summary>
        public static string PageNumberPlan(int existingCount,
            string existingAlignment, string requestedAlignment)
        {
            if (existingCount <= 0) return "add";
            if (existingCount > 1) return "collapse";
            return string.Equals(
                (existingAlignment ?? "").Trim(),
                (requestedAlignment ?? "").Trim(),
                StringComparison.OrdinalIgnoreCase)
                ? "keep" : "realign";
        }

        /// <summary>Which footer stories carry their own page
        /// number (pure): Word's first-page and even-page footers
        /// are separate stories, so numbering only the primary
        /// footer left first/even pages unnumbered while the call
        /// reported success.</summary>
        public static string PageNumberFooterKinds(
            bool differentFirstPage, bool oddAndEvenPages)
        {
            return PageNumberFooterKinds(differentFirstPage,
                oddAndEvenPages, null);
        }

        /// <summary>Footer stories when firstPage is named (pure):
        /// firstPage=false drops the separate first-page story —
        /// numbering it anyway would still show a number on the
        /// title page the caller asked to keep clean. Unnamed or
        /// true keeps every story in use.</summary>
        public static string PageNumberFooterKinds(
            bool differentFirstPage, bool oddAndEvenPages,
            bool? firstPage)
        {
            return "primary" +
                (differentFirstPage && firstPage != false
                    ? ",first" : "") +
                (oddAndEvenPages ? ",even" : "");
        }

        /// <summary>Word page.numbers story position (pure):
        /// "footer" (the documented default), "header", or null
        /// when the named position is neither. Header numbers
        /// were impossible: position was not an argument at all,
        /// so a header request silently numbered the footer.</summary>
        public static string PageNumberPosition(string position)
        {
            string p = (position ?? "").Trim().ToLowerInvariant();
            if (p.Length == 0 || p == "footer") return "footer";
            return p == "header" ? "header" : null;
        }

        /// <summary>True when a section's footer does not inherit
        /// the previous section's page number (pure): an unlinked
        /// section (LinkToPrevious=false) keeps its own footer
        /// story, so numbering the selection's section alone left
        /// every unlinked section unnumbered.</summary>
        public static bool PageNumberSectionNeedsOwn(
            int sectionIndex, bool linkToPrevious)
        {
            return sectionIndex <= 1 || !linkToPrevious;
        }

        // ---- CF rule identity signatures (pure) ----
        // Identity used to compare only colours / bar colour / icon
        // set id, so a rule with the same colours but fixed number
        // bounds, a reversed icon order, ShowIconOnly/ShowBarOnly
        // or StopIfTrue was called "already applied" and the
        // requested rule never landed. The applier sets every
        // particle below explicitly, so the wanted signature is
        // exact; the COM side builds the existing signature from
        // the live rule with the same builders. Types/operators
        // are the XlConditionValueTypes / operator enum values.

        public static string CfColorScaleSignature(int[] colors,
            int[] criterionTypes, double[] criterionValues,
            bool stopIfTrue)
        {
            return CfColorScaleSignature(colors, criterionTypes,
                criterionValues, stopIfTrue, null, null);
        }

        /// <summary>Colour-scale identity incl. theme/tint per
        /// criterion (pure): a theme-coloured stop whose resolved
        /// OLE happens to equal the wanted RGB was called
        /// identical, then a theme change silently recoloured
        /// the "already applied" scale. theme -1 / tint 0 is the
        /// plain RGB the applier sets (TintAndShade reset to 0
        /// after Color, so no stored tint survives).</summary>
        public static string CfColorScaleSignature(int[] colors,
            int[] criterionTypes, double[] criterionValues,
            bool stopIfTrue, int[] criterionThemes,
            double[] criterionTints)
        {
            var sb = new StringBuilder("scale");
            for (int i = 0; i < (colors == null ? 0 : colors.Length); i++)
            {
                sb.Append('|').Append(colors[i]
                    .ToString(CultureInfo.InvariantCulture));
                sb.Append(':').Append(criterionTypes != null &&
                    i < criterionTypes.Length
                    ? criterionTypes[i].ToString(
                        CultureInfo.InvariantCulture) : "?");
                sb.Append(':').Append(criterionValues != null &&
                    i < criterionValues.Length
                    ? CfThreshold(criterionValues[i]) : "?");
                int theme = criterionThemes != null &&
                    i < criterionThemes.Length
                    ? criterionThemes[i] : -1;
                sb.Append(':').Append(theme.ToString(
                    CultureInfo.InvariantCulture));
                sb.Append(':').Append(CfThreshold(theme < 0 ? 0
                    : criterionTints != null &&
                      i < criterionTints.Length
                        ? criterionTints[i] : 0));
            }
            return sb.Append(stopIfTrue ? "|stop" : "|go").ToString();
        }

        public static string CfDataBarSignature(int color,
            int minType, double minValue, int maxType,
            double maxValue, bool showBarOnly, bool stopIfTrue)
        {
            return CfDataBarSignature(color, minType, minValue,
                maxType, maxValue, showBarOnly, stopIfTrue, null);
        }

        /// <summary>Full data-bar identity: colour/min/max alone
        /// called a solid-filled, bordered, RTL, axis-midpoint bar
        /// with red negative bars and 10..90 margins "already
        /// applied". styleParticles, in order: fillType
        /// (XlDataBarFillType), borderType (XlDataBarBorderType),
        /// borderColor, negativeColorType
        /// (XlDataBarNegativeColorType), negativeColor,
        /// negativeBorderColorType, negativeBorderColor,
        /// axisPosition (XlDataBarAxisPosition), axisColor,
        /// direction (xlContext/xlLTR/xlRTL), percentMin,
        /// percentMax. A colour Excel cannot show (border colour
        /// with no border, negative colour when same-as-positive,
        /// axis colour with no axis) is passed as -1 by both
        /// sides, so an invisible stored value cannot split
        /// identity. The applier sets every particle explicitly.</summary>
        public static string CfDataBarSignature(int color,
            int minType, double minValue, int maxType,
            double maxValue, bool showBarOnly, bool stopIfTrue,
            int[] styleParticles)
        {
            var sb = new StringBuilder("bar|");
            sb.Append(color.ToString(CultureInfo.InvariantCulture));
            sb.Append('|').Append(minType.ToString(
                CultureInfo.InvariantCulture));
            sb.Append(':').Append(CfThreshold(minValue));
            sb.Append('|').Append(maxType.ToString(
                CultureInfo.InvariantCulture));
            sb.Append(':').Append(CfThreshold(maxValue));
            sb.Append(showBarOnly ? "|barOnly" : "|withValue");
            sb.Append(stopIfTrue ? "|stop" : "|go");
            if (styleParticles != null)
                foreach (int p in styleParticles)
                    sb.Append('|').Append(p.ToString(
                        CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        /// <summary>Data-bar identity incl. theme/tint of every
        /// FormatColor (pure): bar, border, negative, negative
        /// border and axis colours compared by resolved OLE only,
        /// so a theme-coloured bar was "identical" until the
        /// theme changed. colorParticles, in order, theme/tint
        /// (tint in thousandths) for bar, border, negative,
        /// negative border, axis; an invisible colour (no border,
        /// same-as-positive, no axis) is -1/0 on both sides.</summary>
        public static string CfDataBarSignature(int color,
            int minType, double minValue, int maxType,
            double maxValue, bool showBarOnly, bool stopIfTrue,
            int[] styleParticles, int[] colorParticles)
        {
            var sb = new StringBuilder(CfDataBarSignature(color,
                minType, minValue, maxType, maxValue, showBarOnly,
                stopIfTrue, styleParticles));
            sb.Append("|theme");
            if (colorParticles != null)
                foreach (int p in colorParticles)
                    sb.Append('|').Append(p.ToString(
                        CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        /// <summary>The plain theme/tint particles
        /// conditional.data_bar applies (every colour plain RGB,
        /// tint reset to 0; invisible colours -1/0).</summary>
        public static int[] CfDataBarWantedColorParticles()
        {
            return new[] { -1, 0, -1, 0, -1, 0, -1, 0, -1, 0 };
        }

        /// <summary>The style particles conditional.data_bar
        /// applies (gradient fill, no border, red negative bars
        /// with positive-colour negative borders, no axis,
        /// context direction, 0..100 margins), matching the
        /// applier particle for particle.</summary>
        public static int[] CfDataBarWantedParticles()
        {
            return new[]
            {
                1,    // xlDataBarFillGradient
                0,    // xlDataBarBorderNone
                -1,   // border colour invisible without a border
                0,    // xlDataBarColor (own negative colour)
                255,  // negative colour: red OLE
                1,    // xlDataBarSameAsPositive (negative border)
                -1,   // negative border colour invisible
                2,    // xlDataBarAxisNone
                -1,   // axis colour invisible without an axis
                -5002, // xlContext direction
                0,    // percentMin
                100   // percentMax
            };
        }

        /// <summary>Word page-number format name to
        /// WdPageNumberStyle value, or -1 when unknown (pure).</summary>
        public static int PageNumberStyleId(string format)
        {
            switch ((format ?? "").Trim().ToLowerInvariant())
            {
                case "arabic": return 0;
                case "romanupper": return 1;
                case "romanlower": return 2;
                case "letterupper": return 3;
                case "letterlower": return 4;
                default: return -1;
            }
        }

        public static string CfIconSetSignature(int iconSetId,
            bool reverseOrder, bool showIconOnly,
            int[] criterionTypes, int[] criterionOperators,
            double[] criterionValues, bool stopIfTrue)
        {
            return CfIconSetSignature(iconSetId, reverseOrder,
                showIconOnly, criterionTypes, criterionOperators,
                criterionValues, stopIfTrue, null);
        }

        /// <summary>The XlIcon defaults conditional.icon_set
        /// applies per set, criteria 1..3 incl. the else branch
        /// (arrows green-up/yellow-side/red-down, traffic
        /// green/yellow/red-with-border circles, symbols
        /// check/exclamation/cross, flags green/yellow/red).</summary>
        public static int[] CfIconSetWantedIcons(string set)
        {
            switch ((set ?? "").Trim().ToLowerInvariant())
            {
                case "traffic": return new[] { 10, 11, 12 };
                case "symbols": return new[] { 19, 20, 21 };
                case "flags": return new[] { 7, 8, 9 };
                default: return new[] { 1, 2, 3 };
            }
        }

        /// <summary>Icon-set identity incl. the per-criterion
        /// icon (pure): criterionIcons holds one XlIcon per
        /// criterion incl. the else branch. Setting any
        /// criterion icon flips the set to xlCustomSet (-1), so a
        /// non-custom set's icons are its defaults by definition
        /// and normalize away (however Excel spells the
        /// read-back); a custom set splits on every icon, incl.
        /// xlIconNoCellIcon (-1) for a band the user blanked.
        /// Two different custom sets used to collide, and a
        /// custom set was indistinguishable in the sheet hash.</summary>
        public static string CfIconSetSignature(int iconSetId,
            bool reverseOrder, bool showIconOnly,
            int[] criterionTypes, int[] criterionOperators,
            double[] criterionValues, bool stopIfTrue,
            int[] criterionIcons)
        {
            // Wanted: percent thresholds (PercentileValues false,
            // pinned by the applier before the criteria).
            return CfIconSetSignature(iconSetId, reverseOrder,
                showIconOnly, criterionTypes, criterionOperators,
                criterionValues, stopIfTrue, criterionIcons, false);
        }

        /// <summary>Icon-set identity incl. PercentileValues
        /// (pure): a percentile-threshold set (67th/33rd
        /// percentile of the values) is a different rule from
        /// the percent-of-range set conditional.icon_set
        /// applies, even with identical criteria numbers; it
        /// used to be called "already applied" and the percent
        /// rule never landed.</summary>
        public static string CfIconSetSignature(int iconSetId,
            bool reverseOrder, bool showIconOnly,
            int[] criterionTypes, int[] criterionOperators,
            double[] criterionValues, bool stopIfTrue,
            int[] criterionIcons, bool percentileValues)
        {
            var sb = new StringBuilder("icons|");
            sb.Append(iconSetId.ToString(
                CultureInfo.InvariantCulture));
            sb.Append(reverseOrder ? "|reversed" : "|normal");
            sb.Append(showIconOnly ? "|iconOnly" : "|withValue");
            int n = criterionTypes == null ? 0 : criterionTypes.Length;
            for (int i = 0; i < n; i++)
            {
                sb.Append('|').Append(criterionTypes[i]
                    .ToString(CultureInfo.InvariantCulture));
                sb.Append(':').Append(criterionOperators != null &&
                    i < criterionOperators.Length
                    ? criterionOperators[i].ToString(
                        CultureInfo.InvariantCulture) : "?");
                sb.Append(':').Append(criterionValues != null &&
                    i < criterionValues.Length
                    ? CfThreshold(criterionValues[i]) : "?");
            }
            sb.Append("|icons:");
            int iconCount = criterionIcons != null
                ? criterionIcons.Length : n + 1;
            for (int i = 0; i < iconCount; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(iconSetId == -1 && criterionIcons != null
                    ? criterionIcons[i].ToString(
                        CultureInfo.InvariantCulture) : "0");
            }
            sb.Append(percentileValues
                ? "|percentile" : "|percent");
            return sb.Append(stopIfTrue ? "|stop" : "|go").ToString();
        }

        /// <summary>Pivot-scope identity of a CF rule (pure):
        /// ScopeType (XlPivotConditionScope: xlSelectionScope=0,
        /// xlFieldsScope=1, xlDataFieldScope=2), PTCondition and,
        /// for colour-scale/data-bar/icon rules, Formula (the
        /// pivot selection formula). Identical-rule detection
        /// ignored all three, so a PivotTable-scoped rule with
        /// the same colours/thresholds on the same AppliesTo
        /// was called "already applied" and the plain rule
        /// never landed (the sheet hash already fingerprinted
        /// them, so hash and identity disagreed). Plain is
        /// selection scope, not a pivot condition, and a
        /// Formula that is empty or merely restates AppliesTo
        /// (however Excel spells it: '=', '$', sheet prefix,
        /// case); any other formula is kept verbatim-normalized
        /// so different pivot selections split.</summary>
        public static string CfScopeSignature(int scopeType,
            bool ptCondition, string formula, string appliesTo)
        {
            string f = NormCfScopeFormula(formula);
            string plain = f.Length == 0 ||
                f == NormCfScopeFormula(appliesTo)
                ? "plain" : f;
            return "scope|" + scopeType.ToString(
                    CultureInfo.InvariantCulture) +
                (ptCondition ? "|pt" : "|nopt") + "|" + plain;
        }

        /// <summary>The plain pivot-scope particles every
        /// conditional.* applier pins (xlSelectionScope, not a
        /// pivot condition, no pivot formula).</summary>
        public static string CfScopeWantedSignature()
        {
            return CfScopeSignature(0, false, null, null);
        }

        private static string NormCfScopeFormula(string formula)
        {
            string f = (formula ?? "").Trim();
            if (f.StartsWith("=", StringComparison.Ordinal))
                f = f.Substring(1).Trim();
            // Drop a sheet prefix (Sheet1! or 'My Sheet'!): the
            // rule already lives on that sheet, and AppliesTo
            // read-back carries no prefix.
            if (f.StartsWith("'", StringComparison.Ordinal))
            {
                int close = f.IndexOf("'!", StringComparison.Ordinal);
                if (close > 0) f = f.Substring(close + 2);
            }
            else
            {
                int bang = f.IndexOf('!');
                // Only a bare sheet name before '!': a formula
                // like GETPIVOTDATA(...) keeps its text (and its
                // '!' inside arguments) untouched.
                if (bang > 0 && f.IndexOfAny(
                        new[] { '(', ':', ',', ' ' }) > bang)
                    f = f.Substring(bang + 1);
                else if (bang > 0 && f.IndexOfAny(
                        new[] { '(', ':', ',', ' ' }) < 0)
                    f = f.Substring(bang + 1);
            }
            return f.Replace("$", "").Replace(" ", "")
                .ToUpperInvariant();
        }

        /// <summary>Full formatting identity of a fill-only CF
        /// rule (between/cell_value/formula/top10/duplicates;
        /// pure). Fill colour alone called a rule with bold red
        /// font, borders, a patterned/theme fill or a number
        /// format "already applied", so the requested plain rule
        /// never landed. The applier sets only Interior.Color +
        /// StopIfTrue, so wanted is plain: solid pattern, no
        /// theme/tint, no font particle, no number format, no
        /// border. Visually-plain spellings Excel may read back
        /// (automatic pattern, none underline/border, false for
        /// an unset font flag, "General") normalize to plain so
        /// a genuine re-apply still matches. Enum values:
        /// xlPatternSolid=1, xlPatternAutomatic=-4105,
        /// xlUnderlineStyleNone/xlLineStyleNone=-4142; an unset
        /// colour/theme is -1, unset size 0.</summary>
        public static string CfFormatSignature(int interiorPattern,
            int interiorTheme, double interiorTint, string fontName,
            double fontSize, int fontColor, int fontTheme,
            double fontTint, bool? bold, bool? italic, int underline,
            bool? strikethrough, bool? superscript, bool? subscript,
            string numberFormat, int[] borderStyles)
        {
            return CfFormatSignature(interiorPattern, interiorTheme,
                interiorTint, fontName, fontSize, fontColor, fontTheme,
                fontTint, bold, italic, underline, strikethrough,
                superscript, subscript, numberFormat, borderStyles,
                null, null);
        }

        /// <summary>CfFormatSignature plus font shadow/outline
        /// (pure): a shadowed or outlined font was the one font
        /// particle identity still missed, so that rule was
        /// called the plain fill-only rule. The applier sets
        /// Shadow/OutlineFont false explicitly.</summary>
        public static string CfFormatSignature(int interiorPattern,
            int interiorTheme, double interiorTint, string fontName,
            double fontSize, int fontColor, int fontTheme,
            double fontTint, bool? bold, bool? italic, int underline,
            bool? strikethrough, bool? superscript, bool? subscript,
            string numberFormat, int[] borderStyles,
            bool? shadow, bool? outlineFont)
        {
            var sb = new StringBuilder("fmt|");
            sb.Append(interiorPattern == -4105 ? 1 : interiorPattern)
                .Append(':').Append(interiorTheme)
                .Append(':').Append(CfThreshold(interiorTint));
            sb.Append('|').Append((fontName ?? "").Trim());
            sb.Append(':').Append(CfThreshold(fontSize));
            sb.Append(':').Append(fontColor)
                .Append(':').Append(fontTheme)
                .Append(':').Append(CfThreshold(fontTint));
            sb.Append('|').Append(bold == true ? "b" : "-")
                .Append(italic == true ? "i" : "-")
                .Append(underline == -4142 ? 0 : underline)
                .Append(strikethrough == true ? "s" : "-")
                .Append(superscript == true ? "^" : "-")
                .Append(subscript == true ? "_" : "-")
                .Append(shadow == true ? "h" : "-")
                .Append(outlineFont == true ? "o" : "-");
            string nf = (numberFormat ?? "").Trim();
            sb.Append('|').Append(
                string.Equals(nf, "General",
                    StringComparison.OrdinalIgnoreCase) ? "" : nf);
            sb.Append('|');
            int n = borderStyles == null ? 0 : borderStyles.Length;
            for (int i = 0; i < n; i++)
                sb.Append(borderStyles[i] == -4142 ? 0
                    : borderStyles[i]).Append(',');
            return sb.ToString();
        }

        /// <summary>The plain formatting every fill-only CF rule
        /// this tool creates carries (see CfFormatSignature).</summary>
        public static string CfWantedFormatSignature()
        {
            return CfFormatSignature(1, -1, 0, "", 0, -1, -1, 0,
                null, null, 0, null, null, null, "", new int[8]);
        }

        /// <summary>Border identity of a fill-only CF rule
        /// (pure): CfFormatSignature carried only the line
        /// style, so a red thick border and a blue hairline were
        /// the same rule. Per edge style:colour:theme:tint:
        /// weight; a style-less edge's stored colour/weight is
        /// invisible and normalizes plain, as does a tint beside
        /// no theme. xlLineStyleNone=-4142.</summary>
        public static string CfBorderSignature(int[] styles,
            int[] colors, int[] themes, double[] tints,
            int[] weights)
        {
            var sb = new StringBuilder("borders|");
            int n = styles == null ? 0 : styles.Length;
            for (int i = 0; i < n; i++)
            {
                int style = styles[i] == -4142 ? 0 : styles[i];
                int theme = themes != null && i < themes.Length
                    ? themes[i] : -1;
                if (i > 0) sb.Append(',');
                sb.Append(style).Append(':')
                    .Append(style == 0 ? -1 : colors != null &&
                        i < colors.Length ? colors[i] : -1)
                    .Append(':').Append(style == 0 ? -1 : theme)
                    .Append(':').Append(CfThreshold(
                        style == 0 || theme < 0 ? 0
                        : tints != null && i < tints.Length
                            ? tints[i] : 0))
                    .Append(':').Append(style == 0 ? 0
                        : weights != null && i < weights.Length
                            ? weights[i] : 0);
            }
            return sb.ToString();
        }

        /// <summary>The borderless formatting every fill-only CF
        /// rule this tool creates carries.</summary>
        public static string CfWantedBorderSignature()
        {
            var themes = new int[8];
            for (int i = 0; i < themes.Length; i++) themes[i] = -1;
            return CfBorderSignature(new int[8], new int[8],
                themes, new double[8], new int[8]);
        }

        /// <summary>Pattern-colour identity of a fill-only CF
        /// rule (pure): the pattern alone was compared, so a
        /// red-hatched and a blue-hatched fill were the same
        /// rule. A solid (1) or automatic (-4105) pattern shows
        /// no pattern colour, so it normalizes plain.</summary>
        public static string CfPatternSignature(int pattern,
            int patternColor, int patternTheme, double patternTint)
        {
            if (pattern == 1 || pattern == -4105 || pattern == 0)
                return "pattern|solid";
            return "pattern|" + pattern + ":" + patternColor +
                ":" + patternTheme + ":" + CfThreshold(
                    patternTheme < 0 ? 0 : patternTint);
        }

        /// <summary>The solid pattern every fill-only CF rule
        /// this tool creates carries.</summary>
        public static string CfWantedPatternSignature()
        {
            return CfPatternSignature(1, -1, -1, 0);
        }

        /// <summary>Palette-index identity of a fill-only CF
        /// rule (pure, db0437d27): RGB was signed, but a
        /// palette-indexed colour (ColorIndex 3) and the same
        /// RGB spelled directly collided in the sheet hash, so
        /// re-spelling a rule's font/fill/pattern/border colour
        /// as a palette index (which diverges if the workbook
        /// palette later changes) kept the hash and Reject
        /// deleted the rule unguarded. Non-positive spellings
        /// (automatic -4105, none -4142, unset -1/0) are all
        /// "no palette colour" and normalize plain. Hash-only:
        /// identity stays RGB-based, since the applier sets
        /// Interior.Color and its ColorIndex read-back spelling
        /// must not break genuine re-apply.</summary>
        public static string CfColorIndexSignature(
            int fontColorIndex, int interiorColorIndex,
            int patternColorIndex, int[] borderColorIndexes)
        {
            var sb = new StringBuilder("colorindex|");
            sb.Append(NormColorIndex(fontColorIndex)).Append(':')
                .Append(NormColorIndex(interiorColorIndex))
                .Append(':')
                .Append(NormColorIndex(patternColorIndex))
                .Append('|');
            int n = borderColorIndexes == null
                ? 0 : borderColorIndexes.Length;
            for (int i = 0; i < n; i++)
                sb.Append(NormColorIndex(
                    borderColorIndexes[i])).Append(',');
            return sb.ToString();
        }

        private static int NormColorIndex(int index)
        {
            return index > 0 ? index : -1;
        }

        /// <summary>Canonical print-area address ("$A$1:$J$5000",
        /// multi-area "$A$1:$B$2,$D$1:$E$2", whole rows "$1:$100",
        /// whole columns "$A:$J"). A print area rewrites nothing,
        /// so the 10,000-cell rewrite cap refused a real database
        /// print area; instead it carries span caps of its own
        /// (100,000 rows, 1,000 columns, 5,000,000 cells, at most
        /// 10 areas, no overlaps): a whole-sheet print area is a
        /// broken printout, not a print area.</summary>
        public static string PrintAreaAddress(JObject a)
        {
            string raw = HostGuards.NormalizeNumericText(
                S(a, "address", "").Trim());
            string text = Agent.Database.JalaliCalendar
                .NormalizeDigits(raw);
            if (text.Length == 0)
                throw new ArgumentException("Missing address.");
            string[] parts = text.Split(',');
            if (parts.Length > 10)
                throw new ArgumentException(
                    "print area may name at most 10 areas.");
            var rects = new List<int[]>();
            var canon = new List<string>();
            long totalCells = 0;
            foreach (string part in parts)
            {
                string area = part.Trim();
                if (area.Length == 0)
                    throw new ArgumentException(
                        "address has an empty print area.");
                int r1, c1, r2, c2;
                string one;
                var wholeRows = Regex.Match(area,
                    @"^\$?([0-9]{1,7}):\$?([0-9]{1,7})$");
                var wholeCols = Regex.Match(area,
                    @"^\$?([A-Za-z]{1,3}):\$?([A-Za-z]{1,3})$");
                var cells = AddressPattern.Match(area);
                if (wholeRows.Success)
                {
                    r1 = int.Parse(wholeRows.Groups[1].Value,
                        CultureInfo.InvariantCulture);
                    r2 = int.Parse(wholeRows.Groups[2].Value,
                        CultureInfo.InvariantCulture);
                    c1 = 1; c2 = 16384;
                    if (r1 < 1 || r2 < r1 || r2 > 1048576)
                        throw new ArgumentException(
                            "address must be print rows like $1:$100 inside the sheet, start not after end.");
                    one = "$" + r1 + ":$" + r2;
                }
                else if (wholeCols.Success)
                {
                    c1 = ColumnIndex(wholeCols.Groups[1].Value);
                    c2 = ColumnIndex(wholeCols.Groups[2].Value);
                    r1 = 1; r2 = 1048576;
                    if (c1 < 1 || c2 < c1 || c2 > 16384)
                        throw new ArgumentException(
                            "address must be print columns like $A:$J inside the sheet, start not after end.");
                    one = "$" + ColumnName(c1) + ":$" + ColumnName(c2);
                }
                else if (cells.Success &&
                    HostGuards.IsUnqualifiedRangeAddress(area))
                {
                    c1 = ColumnIndex(cells.Groups[1].Value);
                    r1 = int.Parse(cells.Groups[2].Value,
                        CultureInfo.InvariantCulture);
                    c2 = cells.Groups[3].Success
                        ? ColumnIndex(cells.Groups[3].Value) : c1;
                    r2 = cells.Groups[4].Success
                        ? int.Parse(cells.Groups[4].Value,
                            CultureInfo.InvariantCulture) : r1;
                    if (r1 < 1 || r2 < r1 || r2 > 1048576 ||
                        c1 < 1 || c2 < c1 || c2 > 16384)
                        throw new ArgumentException(
                            "address must be a print area like A1:J100 inside the sheet, start not after end.");
                    totalCells += (long)(r2 - r1 + 1) * (c2 - c1 + 1);
                    one = "$" + ColumnName(c1) + "$" + r1 +
                        (r1 == r2 && c1 == c2 ? ""
                            : ":$" + ColumnName(c2) + "$" + r2);
                }
                else
                    throw new ArgumentException(
                        "address must be an unqualified print area like A1:J100, $1:$100, $A:$J or A1:B2,D1:E2 (no sheet qualifier or defined name).");
                // Span caps apply to the named axis: whole rows
                // name rows, whole columns name columns, a cell
                // area names both.
                if (!wholeCols.Success && r2 - r1 + 1 > 100000)
                    throw new ArgumentException(
                        "print area may span at most 100,000 rows.");
                if (!wholeRows.Success && c2 - c1 + 1 > 1000)
                    throw new ArgumentException(
                        "print area may span at most 1,000 columns.");
                foreach (int[] other in rects)
                    if (r1 <= other[2] && other[0] <= r2 &&
                        c1 <= other[3] && other[1] <= c2)
                        throw new ArgumentException(
                            "print areas must not overlap; overlapping areas print the same cells twice.");
                rects.Add(new[] { r1, c1, r2, c2 });
                canon.Add(one);
            }
            if (totalCells > 5000000)
                throw new ArgumentException(
                    "print area may cover at most 5,000,000 cells.");
            return string.Join(",", canon.ToArray());
        }

        private static void RequireKey(JObject a, string key,
            string what)
        {
            if (!Has(a, key))
                throw new ArgumentException(
                    key + " is required (" + what + ").");
        }

        private static void RequireBool(JObject a, string key)
        { RequireKey(a, key, "true or false"); B(a, key); }

        private static void RequireChoice(JObject a, string key,
            params string[] allowed)
        {
            RequireKey(a, key, string.Join("|", allowed));
            Choice(a, key, allowed[0], allowed);
        }

        private static void RequireNum(JObject a, string key,
            double min, double max)
        { RequireKey(a, key, min + ".." + max); D(a, key, min, min, max); }

        private static void RequireInt(JObject a, string key,
            int min, int max)
        { RequireKey(a, key, min + ".." + max); I(a, key, min, min, max); }

        private static bool AnyKey(JObject a, params string[] keys)
        {
            foreach (string key in keys) if (Has(a, key)) return true;
            return false;
        }

        /// <summary>Text box creation rule (Word textbox.add,
        /// PowerPoint shape.textbox): an empty/blank text box is
        /// invisible — success that shows nothing at default
        /// geometry nobody asked for — and a box under 10pt in
        /// either dimension clips its text to invisibility.
        /// Geometry stays optional with documented defaults.</summary>
        private static void ValidateTextboxArgs(JObject a)
        {
            string text = BoundedText(a, "text", 10000, true);
            if (text.Trim().Length == 0)
                throw new ArgumentException(
                    "text is required (an empty text box is invisible).");
            if (Has(a, "left")) D(a, "left", 50, 0, 5000);
            if (Has(a, "top")) D(a, "top", 50, 0, 5000);
            if (Has(a, "width")) D(a, "width", 250, 10, 5000);
            if (Has(a, "height")) D(a, "height", 80, 10, 5000);
        }

        /// <summary>Line/connector creation rule: forgotten
        /// coordinates drew a default line at 10,10-200,10, and a
        /// zero-length line is invisible.</summary>
        private static void ValidateLineArgs(JObject a)
        {
            RequireNum(a, "x1", -5000, 10000);
            RequireNum(a, "y1", -5000, 10000);
            RequireNum(a, "x2", -5000, 10000);
            RequireNum(a, "y2", -5000, 10000);
            double dx = D(a, "x2", 0, -5000, 10000) -
                D(a, "x1", 0, -5000, 10000);
            double dy = D(a, "y2", 0, -5000, 10000) -
                D(a, "y1", 0, -5000, 10000);
            if (dx * dx + dy * dy < 1)
                throw new ArgumentException(
                    "line endpoints must differ by at least 1pt (a zero-length line is invisible).");
        }

        /// <summary>PowerPoint capabilities that act on one
        /// named slide (pure).</summary>
        public static bool PptSlideTargeting(string id)
        {
            switch ((id ?? "").Trim().ToLowerInvariant())
            {
                case "animation.appear": case "animation.clear":
                case "animation.fade": case "animation.fly":
                case "animation.set": case "chart.data_labels":
                case "chart.insert": case "chart.legend":
                case "chart.title": case "chart.type":
                case "connector.add": case "hyperlink.add":
                case "line.add": case "notes.append":
                case "notes.clear": case "notes.direction":
                case "notes.set": case "picture.crop":
                case "picture.insert":
                case "section.add": case "shape.add":
                case "shape.align": case "shape.alt_text":
                case "shape.delete":
                case "shape.duplicate":
                case "shape.flip_horizontal":
                case "shape.flip_vertical": case "shape.format":
                case "shape.group":
                case "shape.line_weight":
                case "shape.lock_aspect": case "shape.position":
                case "shape.rename": case "shape.rotate":
                case "shape.shadow": case "shape.text":
                case "shape.textbox": case "shape.transparency":
                case "shape.ungroup":
                case "shape.visible": case "shape.zorder":
                case "slide.background": case "slide.delete":
                case "slide.footer":
                case "slide.duplicate":
                case "slide.follow_master_background":
                case "slide.follow_master_graphics":
                case "slide.hidden": case "slide.layout":
                case "slide.layout_by_name":
                case "slide.move": case "slide.slide_number":
                case "table.add": case "table.add_column":
                case "table.banding":
                case "table.add_row": case "table.cell_format":
                case "table.cell_text":
                case "table.column_width":
                case "table.delete_column":
                case "table.delete_row":
                case "table.merge_cells": case "table.row_height":
                case "table.split_cell": case "text.autofit":
                case "text.direction":
                case "text.bullets": case "text.font":
                case "text.margins": case "text.paragraph":
                case "transition.advance":
                case "transition.duration":
                case "transition.fade": case "transition.set":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Word/PowerPoint non-print argument rule, the
        /// sibling of ValidateHostPageArgs: a forgotten argument
        /// used to silently hide the slide, reset rotation to 0,
        /// uppercase the selection, switch Track Changes on, move
        /// a slide/shape to the front, or report success while
        /// changing nothing. Returns true when this host/id is
        /// covered (and valid), false when another lane owns it;
        /// throws ArgumentException when covered but the explicit
        /// argument is missing or out of range. Shared by Prepare
        /// (before confirmation) and the COM appliers.</summary>
        public static bool ValidateHostArgs(string host, string id,
            JObject a)
        {
            a = StripNullArgs(a);
            string h = (host ?? "").Trim().ToLowerInvariant();
            string cap = (id ?? "").Trim().ToLowerInvariant();
            if (h == "word")
            {
                switch (cap)
                {
                    case "page.numbers":
                        RequireChoice(a, "alignment", "left",
                            "center", "right", "inside", "outside");
                        // Optional restart/format: only what is
                        // named is touched, never a silent reset
                        // of an existing restart or number style.
                        if (Has(a, "restart")) RequireBool(a, "restart");
                        if (Has(a, "startAt"))
                        {
                            RequireInt(a, "startAt", 0, 99999);
                            if (Has(a, "restart") &&
                                !B(a, "restart"))
                                throw new ArgumentException(
                                    "startAt needs restart=true (restart=false continues the previous section).");
                        }
                        if (Has(a, "firstPage"))
                            RequireBool(a, "firstPage");
                        if (Has(a, "position") &&
                            PageNumberPosition(
                                S(a, "position", "")) == null)
                            throw new ArgumentException(
                                "position must be footer or header.");
                        if (Has(a, "format") &&
                            PageNumberStyleId(S(a, "format", "")) < 0)
                            throw new ArgumentException(
                                "format must be arabic, romanUpper, romanLower, letterUpper or letterLower.");
                        return true;
                    case "selection.case":
                        RequireChoice(a, "case", "upper", "lower",
                            "title", "sentence");
                        return true;
                    case "selection.language":
                        RequireInt(a, "languageId", 0, 99999);
                        return true;
                    case "selection.border":
                    case "selection.bullets":
                    case "selection.numbering":
                    case "table.repeat_header":
                    case "review.track_changes":
                        RequireBool(a, "enabled");
                        return true;
                    case "selection.highlight":
                        RequireChoice(a, "color", "none", "yellow",
                            "green", "cyan", "pink", "red", "blue",
                            "turquoise", "gray", "grey");
                        return true;
                    case "selection.shading":
                        RequireKey(a, "color", "#RRGGBB");
                        Color(a, "color", "#000000");
                        return true;
                    case "selection.style":
                        BoundedText(a, "style", 255, true);
                        return true;
                    case "paragraph.indent":
                        if (!AnyKey(a, "left", "right", "firstLine"))
                            throw new ArgumentException(
                                "set at least one of left, right, firstLine.");
                        foreach (string key in new[]
                            { "left", "right", "firstLine" })
                            if (Has(a, key)) D(a, key, 0, -1000, 1000);
                        return true;
                    case "paragraph.pagination":
                        if (!AnyKey(a, "keepTogether", "keepWithNext",
                                "pageBreakBefore"))
                            throw new ArgumentException(
                                "set at least one of keepTogether, keepWithNext, pageBreakBefore.");
                        foreach (string key in new[] { "keepTogether",
                            "keepWithNext", "pageBreakBefore" })
                            if (Has(a, key)) B(a, key);
                        return true;
                    case "selection.font":
                        if (!AnyKey(a, "name", "size", "bold",
                                "italic", "underline", "color") ||
                            (S(a, "name", "").Trim().Length == 0 &&
                             S(a, "color", "").Trim().Length == 0 &&
                             !AnyKey(a, "size", "bold", "italic",
                                 "underline")))
                            throw new ArgumentException(
                                "set at least one of name, size, bold, italic, underline, color.");
                        if (Has(a, "size")) D(a, "size", 11, 6, 96);
                        if (S(a, "color", "").Trim().Length > 0)
                            Color(a, "color", "#000000");
                        return true;
                    case "selection.paragraph":
                        if (!AnyKey(a, "alignment", "spaceBefore",
                                "spaceAfter", "lineSpacing"))
                            throw new ArgumentException(
                                "set at least one of alignment, spaceBefore, spaceAfter, lineSpacing.");
                        if (Has(a, "alignment"))
                            RequireChoice(a, "alignment", "left",
                                "center", "right", "justify");
                        if (Has(a, "spaceBefore"))
                            D(a, "spaceBefore", 0, 0, 500);
                        if (Has(a, "spaceAfter"))
                            D(a, "spaceAfter", 0, 0, 500);
                        if (Has(a, "lineSpacing"))
                            D(a, "lineSpacing", 12, 1, 500);
                        return true;
                    case "table.row_height":
                        RequireInt(a, "row", 1, 100000);
                        RequireNum(a, "height", 1, 1000);
                        return true;
                    case "table.column_width":
                        RequireInt(a, "column", 1, 1000);
                        RequireNum(a, "width", 1, 1000);
                        return true;
                    case "table.cell_text":
                    case "table.cell_shading":
                    case "table.cell_alignment":
                        RequireInt(a, "row", 1, 100000);
                        RequireInt(a, "column", 1, 1000);
                        if (cap == "table.cell_shading")
                        {
                            RequireKey(a, "color", "#RRGGBB");
                            Color(a, "color", "#000000");
                        }
                        if (cap == "table.cell_alignment")
                            RequireChoice(a, "alignment", "top",
                                "center", "bottom");
                        return true;
                    case "table.merge_cells":
                        RequireInt(a, "startRow", 1, 100000);
                        RequireInt(a, "startColumn", 1, 1000);
                        RequireInt(a, "endRow", 1, 100000);
                        RequireInt(a, "endColumn", 1, 1000);
                        if (I(a, "endRow", 1, 1, 100000) <
                                I(a, "startRow", 1, 1, 100000) ||
                            I(a, "endColumn", 1, 1, 1000) <
                                I(a, "startColumn", 1, 1, 1000))
                            throw new ArgumentException(
                                "endRow/endColumn must not precede startRow/startColumn.");
                        if (I(a, "endRow", 1, 1, 100000) ==
                                I(a, "startRow", 1, 1, 100000) &&
                            I(a, "endColumn", 1, 1, 1000) ==
                                I(a, "startColumn", 1, 1, 1000))
                            throw new ArgumentException(
                                "Merge needs at least two cells.");
                        return true;
                    case "table.split_cell":
                        // Row/column defaulted to cell 1,1: a
                        // forgotten target split the wrong cell.
                        RequireInt(a, "row", 1, 100000);
                        RequireInt(a, "column", 1, 1000);
                        RequireInt(a, "rows", 1, 20);
                        RequireInt(a, "columns", 1, 20);
                        if (I(a, "rows", 1, 1, 20) == 1 &&
                            I(a, "columns", 1, 1, 20) == 1)
                            throw new ArgumentException(
                                "Split needs rows or columns greater than 1.");
                        return true;
                    case "table.autofit":
                        RequireChoice(a, "mode", "content",
                            "window", "fixed");
                        return true;
                    case "content_control.add":
                        RequireChoice(a, "type", "text", "richText",
                            "checkBox", "date", "combo");
                        return true;
                    case "toc.insert":
                        RequireInt(a, "levels", 1, 9);
                        return true;
                    case "caption.insert":
                        RequireChoice(a, "label", "Figure",
                            "Table", "Equation");
                        return true;
                    case "textbox.add":
                        ValidateTextboxArgs(a);
                        return true;
                    case "text.insert_before":
                    case "text.insert_after":
                    case "comment.add":
                    case "footnote.add":
                    case "endnote.add":
                        // Omitted text inserted nothing / added
                        // an empty comment or note and reported
                        // success (header.set already required
                        // its text).
                        if (S(a, "text", "").Trim().Length == 0)
                            throw new ArgumentException(
                                "text is required (empty text " +
                                "changes nothing).");
                        return true;
                    case "text.find_replace":
                        // Omitted replace defaulted to "":
                        // a forgotten replacement silently
                        // deleted every match. Explicit ""
                        // still deletes, on purpose.
                        RequireKey(a, "find", "text to find");
                        RequireKey(a, "replace",
                            "replacement text; pass \"\" to " +
                            "delete matches");
                        return true;
                    default:
                        return false;
                }
            }
            if (h == "powerpoint")
            {
                // slide defaulted to 1 in every applier and was
                // never required: slide.delete / notes.clear /
                // animation.clear with a forgotten slide silently
                // hit slide 1. Every slide-targeting capability
                // must name its slide (slide.add appends,
                // presentation.size / transition.apply_all /
                // section.rename/delete target no single slide).
                if (PptSlideTargeting(cap))
                    RequireInt(a, "slide", 1, 100000);
                switch (cap)
                {
                    case "slide.hidden":
                        RequireBool(a, "hidden");
                        return true;
                    case "slide.layout":
                        RequireInt(a, "layoutIndex", 1, 1000);
                        return true;
                    case "slide.follow_master_background":
                    case "text.bullets":
                        RequireBool(a, "enabled");
                        return true;
                    case "slide.move":
                        RequireInt(a, "index", 1, 100000);
                        return true;
                    case "shape.rotate":
                        RequireNum(a, "degrees", -360, 360);
                        return true;
                    case "shape.lock_aspect":
                        RequireBool(a, "locked");
                        return true;
                    case "shape.transparency":
                        RequireNum(a, "value", 0, 1);
                        return true;
                    case "shape.line_weight":
                        RequireNum(a, "weight", 0.1, 50);
                        return true;
                    case "shape.shadow":
                    case "shape.visible":
                        RequireBool(a, "visible");
                        return true;
                    case "shape.zorder":
                        RequireChoice(a, "position", "front",
                            "back", "forward", "backward");
                        return true;
                    case "shape.align":
                        RequireChoice(a, "alignment", "left",
                            "center", "right", "top", "middle",
                            "bottom");
                        return true;
                    case "shape.position":
                        if (!AnyKey(a, "left", "top", "width",
                                "height"))
                            throw new ArgumentException(
                                "set at least one of left, top, width, height.");
                        if (Has(a, "left"))
                            D(a, "left", 0, -5000, 10000);
                        if (Has(a, "top"))
                            D(a, "top", 0, -5000, 10000);
                        if (Has(a, "width")) D(a, "width", 1, 1, 10000);
                        if (Has(a, "height"))
                            D(a, "height", 1, 1, 10000);
                        return true;
                    case "shape.format":
                        if (!AnyKey(a, "fillColor", "lineColor",
                                "fontColor", "fontSize", "bold") ||
                            (S(a, "fillColor", "").Trim().Length == 0 &&
                             S(a, "lineColor", "").Trim().Length == 0 &&
                             S(a, "fontColor", "").Trim().Length == 0 &&
                             !AnyKey(a, "fontSize", "bold")))
                            throw new ArgumentException(
                                "set at least one of fillColor, lineColor, fontColor, fontSize, bold.");
                        foreach (string key in new[] { "fillColor",
                            "lineColor", "fontColor" })
                            if (S(a, key, "").Trim().Length > 0)
                                Color(a, key, "#000000");
                        if (Has(a, "fontSize"))
                            D(a, "fontSize", 18, 6, 96);
                        if (Has(a, "bold")) B(a, "bold");
                        return true;
                    case "shape.rename":
                        BoundedText(a, "name", 100, true);
                        return true;
                    case "text.paragraph":
                        RequireChoice(a, "alignment", "left",
                            "center", "right", "justify");
                        return true;
                    case "text.autofit":
                        RequireChoice(a, "mode", "none", "shrink",
                            "shapeToFit");
                        return true;
                    case "text.font":
                        if (!AnyKey(a, "name", "size", "bold",
                                "italic", "color") ||
                            (S(a, "name", "").Trim().Length == 0 &&
                             S(a, "color", "").Trim().Length == 0 &&
                             !AnyKey(a, "size", "bold", "italic")))
                            throw new ArgumentException(
                                "set at least one of name, size, bold, italic, color.");
                        if (Has(a, "size")) D(a, "size", 18, 6, 96);
                        if (S(a, "color", "").Trim().Length > 0)
                            Color(a, "color", "#000000");
                        return true;
                    case "text.margins":
                        if (!AnyKey(a, "left", "right", "top",
                                "bottom"))
                            throw new ArgumentException(
                                "text.margins needs at least one of left, right, top, bottom.");
                        foreach (string key in new[] { "left",
                            "right", "top", "bottom" })
                            if (Has(a, key)) D(a, key, 0, 0, 500);
                        return true;
                    case "transition.duration":
                        RequireNum(a, "seconds", 0, 60);
                        return true;
                    case "transition.advance":
                        RequireBool(a, "enabled");
                        RequireNum(a, "seconds", 0, 3600);
                        return true;
                    case "table.delete_row":
                        RequireInt(a, "row", 1, 100000);
                        return true;
                    case "table.delete_column":
                        RequireInt(a, "column", 1, 1000);
                        return true;
                    case "table.cell_text":
                        RequireInt(a, "row", 1, 100000);
                        RequireInt(a, "column", 1, 1000);
                        return true;
                    case "slide.follow_master_graphics":
                        RequireBool(a, "enabled");
                        return true;
                    case "slide.slide_number":
                    case "chart.data_labels":
                        RequireBool(a, "visible");
                        return true;
                    case "transition.apply_all":
                        // Empty used to apply fade to EVERY slide.
                        RequireChoice(a, "type", "none", "fade",
                            "push", "wipe", "split", "blinds",
                            "checkerboard", "cover", "dissolve");
                        if (Has(a, "seconds"))
                            D(a, "seconds", 1, 0, 60);
                        return true;
                    case "section.rename":
                        RequireInt(a, "section", 1, 10000);
                        BoundedText(a, "name", 255, true);
                        return true;
                    case "section.delete":
                        RequireInt(a, "section", 1, 10000);
                        return true;
                    case "table.row_height":
                        RequireInt(a, "row", 1, 75);
                        RequireNum(a, "height", 1, 2000);
                        return true;
                    case "table.column_width":
                        RequireInt(a, "column", 1, 75);
                        RequireNum(a, "width", 1, 5000);
                        return true;
                    case "table.split_cell":
                        RequireInt(a, "row", 1, 75);
                        RequireInt(a, "column", 1, 75);
                        RequireInt(a, "rows", 1, 75);
                        RequireInt(a, "columns", 1, 75);
                        if (I(a, "rows", 1, 1, 75) == 1 &&
                            I(a, "columns", 1, 1, 75) == 1)
                            throw new ArgumentException(
                                "rows/columns must split the cell into at least two cells.");
                        return true;
                    case "table.cell_format":
                        RequireInt(a, "row", 1, 100000);
                        RequireInt(a, "column", 1, 1000);
                        if (!AnyKey(a, "fillColor", "fontColor",
                                "fontSize", "bold") ||
                            (S(a, "fillColor", "").Trim().Length == 0 &&
                             S(a, "fontColor", "").Trim().Length == 0 &&
                             !AnyKey(a, "fontSize", "bold")))
                            throw new ArgumentException(
                                "set at least one of fillColor, fontColor, fontSize, bold.");
                        return true;
                    case "table.merge_cells":
                        // Rectangle corners defaulted to cell
                        // 1,1 (end = start), so {endRow:2}
                        // silently merged R1C1:R2C1.
                        RequireInt(a, "startRow", 1, 100000);
                        RequireInt(a, "startColumn", 1, 1000);
                        RequireInt(a, "endRow", 1, 100000);
                        RequireInt(a, "endColumn", 1, 1000);
                        return true;
                    case "shape.textbox":
                        ValidateTextboxArgs(a);
                        return true;
                    case "line.add":
                    case "connector.add":
                        ValidateLineArgs(a);
                        return true;
                    case "shape.add":
                        // Forgotten type drew a default rectangle
                        // at default geometry.
                        BoundedText(a, "type", 64, true);
                        if (Has(a, "left")) D(a, "left", 50, 0, 5000);
                        if (Has(a, "top")) D(a, "top", 50, 0, 5000);
                        if (Has(a, "width")) D(a, "width", 200, 1, 5000);
                        if (Has(a, "height"))
                            D(a, "height", 100, 1, 5000);
                        return true;
                    default:
                        return false;
                }
            }
            return false;
        }


        /// <summary>Word/PowerPoint page-setup argument rule, shared
        /// by the COM appliers so preview-less hosts get the same
        /// no-silent-reset semantics as Excel: partial arguments
        /// set only what they name, an empty call is refused
        /// instead of resetting margins/size/orientation/columns
        /// to defaults. Returns the keys to apply, in order.</summary>
        public static List<string> ValidateHostPageArgs(
            string host, string id, JObject a)
        {
            a = StripNullArgs(a);
            var keys = new List<string>();
            string h = (host ?? "").Trim().ToLowerInvariant();
            switch ((id ?? "").Trim().ToLowerInvariant())
            {
                case "page.margins":
                    if (h != "word") break;
                    foreach (var key in new[]
                        { "top", "bottom", "left", "right" })
                        if (Has(a, key))
                        { D(a, key, 72, 0, 1000); keys.Add(key); }
                    if (keys.Count == 0)
                        throw new ArgumentException(
                            "set at least one of top, bottom, left, right.");
                    return keys;
                case "page.size":
                    if (h != "word") break;
                    if (Has(a, "width"))
                    { D(a, "width", 612, 100, 2000); keys.Add("width"); }
                    if (Has(a, "height"))
                    { D(a, "height", 792, 100, 3000); keys.Add("height"); }
                    if (keys.Count == 0)
                        throw new ArgumentException(
                            "set at least one of width, height.");
                    return keys;
                case "presentation.size":
                    if (h != "powerpoint") break;
                    foreach (var key in new[] { "width", "height" })
                        if (Has(a, key))
                        { D(a, key, 960, 100, 5000); keys.Add(key); }
                    if (keys.Count == 0)
                        throw new ArgumentException(
                            "set at least one of width, height.");
                    return keys;
                case "page.orientation":
                    if (h != "word") break;
                    if (!Has(a, "orientation"))
                        throw new ArgumentException(
                            "orientation is required (portrait or landscape).");
                    Choice(a, "orientation", "portrait",
                        "portrait", "landscape");
                    keys.Add("orientation");
                    return keys;
                case "page.columns":
                    if (h != "word") break;
                    if (!Has(a, "count"))
                        throw new ArgumentException(
                            "count is required (1-12).");
                    I(a, "count", 1, 1, 12);
                    keys.Add("count");
                    return keys;
                case "page.first_page_different":
                case "page.odd_even_headers":
                    if (h != "word") break;
                    if (!Has(a, "enabled"))
                        throw new ArgumentException(
                            "enabled is required (true or false).");
                    B(a, "enabled", true);
                    keys.Add("enabled");
                    return keys;
            }
            throw new ArgumentException(
                "Unsupported page setup: " + host + " " + id);
        }

        public static string BoundedText(JObject a, string key, int maxChars, bool required = false)
        {
            string v = S(a, key, "");
            if (required && v.Trim().Length == 0)
                throw new ArgumentException(key + " is required.");
            if (v.Length > maxChars)
                throw new ArgumentException(key + " exceeds " + maxChars + " characters.");
            foreach (char c in v)
                if (char.IsControl(c) && c != '\t')
                    throw new ArgumentException(key + " contains control characters.");
            return v;
        }

        // ---------------- A1 address parsing ----------------
        public sealed class Address
        {
            public int Row1, Col1, Row2, Col2;
            public int Rows { get { return Row2 - Row1 + 1; } }
            public int Columns { get { return Col2 - Col1 + 1; } }
            public long Cells { get { return (long)Rows * Columns; } }
            public string Text
            {
                get
                {
                    string first = ColumnName(Col1) + Row1.ToString(CultureInfo.InvariantCulture);
                    if (Rows == 1 && Columns == 1) return first;
                    return first + ":" + ColumnName(Col2) + Row2.ToString(CultureInfo.InvariantCulture);
                }
            }
        }

        public static string ColumnName(int column)
        {
            var sb = new StringBuilder();
            int c = column;
            while (c > 0) { int rem = (c - 1) % 26; sb.Insert(0, (char)('A' + rem)); c = (c - 1) / 26; }
            return sb.ToString();
        }

        private static readonly Regex AddressPattern = new Regex(
            @"^\$?([A-Za-z]{1,3})\$?([0-9]{1,7})(?::\$?([A-Za-z]{1,3})\$?([0-9]{1,7}))?$",
            RegexOptions.Compiled);

        /// <summary>Parse an explicit bounded A1 address (no sheet qualifier,
        /// no whole row/column, no defined name) and enforce the cell cap.
        /// Whole-column forms are refused here on purpose: a capability that
        /// rewrites cells must name exactly the cells it may touch.</summary>
        public static Address ParseAddress(string raw, string key = "address", int maxCells = MaxRangeCells)
        {
            // Row digits may arrive Persian/Arabic ("B۲:D۹").
            string text = Agent.Database.JalaliCalendar.NormalizeDigits(
                (raw ?? "").Trim());
            var m = AddressPattern.Match(text);
            if (!m.Success || !HostGuards.IsUnqualifiedRangeAddress(text))
                throw new ArgumentException(key + " must be an explicit unqualified A1 address like B2:D9 " +
                    "(no sheet qualifier, defined name, whole row/column or multi-area union).");
            int col1 = ColumnIndex(m.Groups[1].Value);
            int row1 = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            int col2 = m.Groups[3].Success ? ColumnIndex(m.Groups[3].Value) : col1;
            int row2 = m.Groups[4].Success ? int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) : row1;
            if (row1 < 1 || row2 < 1 || row1 > 1048576 || row2 > 1048576 ||
                col1 < 1 || col2 < 1 || col1 > 16384 || col2 > 16384)
                throw new ArgumentException(key + " is outside the worksheet grid.");
            var address = new Address
            {
                Row1 = Math.Min(row1, row2), Row2 = Math.Max(row1, row2),
                Col1 = Math.Min(col1, col2), Col2 = Math.Max(col1, col2)
            };
            if (address.Cells > maxCells)
                throw new ArgumentException(key + " exceeds the " + maxCells + "-cell capability limit.");
            return address;
        }

        private static int ColumnIndex(string letters)
        {
            int value = 0;
            foreach (char c in letters.ToUpperInvariant())
                value = value * 26 + (c - 'A' + 1);
            return value;
        }

        public static Address RangeArg(JObject a, string key = "address")
        {
            return ParseAddress(S(a, key, ""), key);
        }

        // ---------------- deterministic text transforms ----------------
        /// <summary>True when writing this string through Range.Value2 could
        /// make Excel reinterpret plain text as a formula or a signed
        /// number ("=SUM(..)", "+1+1", "-5", "@SUM(..)" Lotus form, also
        /// after leading blanks/tabs a transform may strip). Such text
        /// must be written with NumberFormat "@" set first so it stays
        /// text; a text transform must never create a live formula that
        /// bypassed ValidateExcelFormula.</summary>
        public static bool IsFormulaLikeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            int i = 0;
            while (i < text.Length &&
                   (text[i] == ' ' || text[i] == '\t' || text[i] == '\r' || text[i] == '\n'))
                i++;
            if (i >= text.Length - 1) return false;
            char c = text[i];
            return c == '=' || c == '+' || c == '-' || c == '@';
        }

        public static string TrimCellText(string text, bool collapseSpaces)
        {
            if (text == null) return null;
            string trimmed = text.Trim();
            if (!collapseSpaces) return trimmed;
            var sb = new StringBuilder(trimmed.Length);
            bool lastWasSpace = false;
            foreach (char c in trimmed)
            {
                bool space = c == ' ' || c == '\t' || c == ' ';
                if (space)
                {
                    if (!lastWasSpace) sb.Append(' ');
                    lastWasSpace = true;
                }
                else { sb.Append(c); lastWasSpace = false; }
            }
            return sb.ToString();
        }

        public static string ChangeCase(string text, string mode)
        {
            if (text == null) return null;
            switch (mode)
            {
                case "upper": return text.ToUpperInvariant();
                case "lower": return text.ToLowerInvariant();
                case "title":
                    return Regex.Replace(text.ToLowerInvariant(),
                        @"(?<=^|[\s\-/(\[])(\p{L})",
                        m => m.Value.ToUpperInvariant());
                case "sentence":
                    string lower = text.ToLowerInvariant();
                    return Regex.Replace(lower,
                        @"(?<=^|[.!?؟]\s+)(\p{L})",
                        m => m.Value.ToUpperInvariant());
                default: throw new ArgumentException("case must be upper, lower, title or sentence.");
            }
        }

        /// <summary>Digit-script conversion. Latin 0-9, Persian U+06F0..06F9,
        /// Arabic-Indic U+0660..0669. Only digit characters change; every
        /// other character (including decimal separators) is preserved.</summary>
        public static string NormalizeDigits(string text, string target)
        {
            if (text == null) return null;
            int baseCode;
            switch (target)
            {
                case "latin": baseCode = '0'; break;
                case "persian": baseCode = 0x06F0; break;
                case "arabic": baseCode = 0x0660; break;
                default: throw new ArgumentException("target must be latin, persian or arabic.");
            }
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                int digit = -1;
                if (c >= '0' && c <= '9') digit = c - '0';
                else if (c >= '۰' && c <= '۹') digit = c - '۰';
                else if (c >= '٠' && c <= '٩') digit = c - '٠';
                sb.Append(digit >= 0 ? (char)(baseCode + digit) : c);
            }
            return sb.ToString();
        }

        /// <summary>Linear/growth series values after the seed, exactly as
        /// Excel DataSeries computes them (seed, seed+step, ... or
        /// seed, seed*step, ...), stopping before passing stop when given.</summary>
        public static double[] SeriesValues(double seed, string type, double step,
            double? stop, int count)
        {
            if (count < 1 || count > MaxRangeCells)
                throw new ArgumentException("series length must be between 1 and " + MaxRangeCells + ".");
            if (type != "linear" && type != "growth")
                throw new ArgumentException("type must be linear or growth.");
            if (double.IsNaN(seed) || double.IsInfinity(seed) ||
                double.IsNaN(step) || double.IsInfinity(step))
                throw new ArgumentException("series seed/step must be finite numbers.");
            if (type == "growth" && (seed == 0 || step == 0))
                throw new ArgumentException("growth series needs a non-zero seed and step.");
            var values = new List<double> { seed };
            double current = seed;
            for (int i = 1; i < count; i++)
            {
                current = type == "linear" ? current + step : current * step;
                if (double.IsNaN(current) || double.IsInfinity(current))
                    throw new ArgumentException("series overflows at step " + i + ".");
                if (stop.HasValue)
                {
                    // Direction from the first step's actual movement:
                    // growth toward zero from a negative seed rises
                    // (-100,-50,-25) although Abs(step) < 1, and a
                    // zero step never passes stop. The old
                    // Abs(step)>1 && seed>0 test stopped both at
                    // the seed, so this mirror disagreed with the
                    // DataSeries write it verifies.
                    double firstStep = type == "linear"
                        ? step : seed * step - seed;
                    if ((firstStep > 0 && current > stop.Value) ||
                        (firstStep < 0 && current < stop.Value))
                        break;
                }
                values.Add(current);
            }
            return values.ToArray();
        }

        /// <summary>Fill-blanks-above over a value grid (null = blank).
        /// Returns the filled grid; leading blanks with nothing above stay
        /// blank. Pure mirror of the COM write so behaviour is testable.</summary>
        public static object[,] FillBlanksAbove(object[,] grid)
        {
            int rows = grid.GetLength(0), cols = grid.GetLength(1);
            var result = (object[,])grid.Clone();
            for (int c = 0; c < cols; c++)
            {
                object carry = null;
                for (int r = 0; r < rows; r++)
                {
                    if (result[r, c] == null || (result[r, c] is string && ((string)result[r, c]).Length == 0))
                    {
                        if (carry != null) result[r, c] = carry;
                    }
                    else carry = result[r, c];
                }
            }
            return result;
        }

        // ---------------- validation + bilingual preview ----------------
        private static string SheetLabel(JObject a)
        {
            string sheet = S(a, "sheet", "").Trim();
            return sheet.Length > 0 ? sheet : "(active sheet)";
        }

        private static void RequireName(JObject a, string key)
        {
            string name = S(a, key, "").Trim();
            if (name.Length == 0 || name.Length > 255)
                throw new ArgumentException(key + " is required (1-255 characters).");
            foreach (char c in name)
                if (char.IsControl(c))
                    throw new ArgumentException(key + " contains control characters.");
        }

        /// <summary>Excel defined/table name validity, shared by the plan
        /// validator and the COM appliers so preview and apply agree.
        /// Beyond A1 addresses, Excel also forbids every R1C1-shaped name
        /// (R, C, RC, R1C, RC1, R1C1, any case): Names.Add / table rename
        /// throw a raw COM error for them, which used to surface only
        /// after the user confirmed a preview that claimed validity.</summary>
        public static bool IsDefinedName(string name)
        {
            return HostGuards.IsValidDefinedName(name);
        }

        private static double TimeFraction(JObject a, string key)
        {
            string raw = HostGuards.NormalizeNumericText(S(a, key, "").Trim());
            var m = Regex.Match(raw, @"^([0-9]{1,2}):([0-9]{2})$");
            int hour, minute;
            if (!m.Success ||
                !int.TryParse(m.Groups[1].Value, out hour) ||
                !int.TryParse(m.Groups[2].Value, out minute) ||
                hour > 23 || minute > 59)
                throw new ArgumentException(key + " must be a time HH:mm between 00:00 and 23:59.");
            return (hour * 60 + minute) / 1440.0;
        }

        public static double TimeMinFraction(JObject a) { return TimeFraction(a, "min"); }
        public static double TimeMaxFraction(JObject a) { return TimeFraction(a, "max"); }

        // ---------------- sort read-back (pure mirror) ----------------
        /// <summary>True when a sorted key column reads back in Excel's own
        /// order: numbers before text before logicals ascending (reversed
        /// descending), blanks always last in both directions. Numeric
        /// TEXT ("10", "2") compares as text, exactly as Excel sorts it;
        /// comparing it numerically made a correct sort read back as a
        /// failure and the retry re-sorted already-sorted data.</summary>
        /// <summary>True when a Value2 read-back is an Excel error
        /// value: error cells come back as the CVErr int code, while a
        /// text cell holding the literal string "#DIV/0!" stays a
        /// string — only the typed code is an error. A formula whose
        /// result is an error must never verify as success.</summary>
        public static bool IsExcelErrorValue(object value)
        {
            if (!(value is int)) return false;
            switch ((int)value)
            {
                case -2146826288: // #NULL!
                case -2146826281: // #DIV/0!
                case -2146826259: // #VALUE!
                case -2146826265: // #REF!
                case -2146826252: // #NAME?
                case -2146826246: // #NUM!
                case -2146826238: // #N/A
                case -2146826237: // #GETTING_DATA
                    return true;
                default:
                    return false;
            }
        }

        public static bool SortOrderOk(object[] values, bool descending)
        {
            if (values == null) return true;
            object previous = null;
            bool seenBlank = false;
            foreach (object value in values)
            {
                if (value == null || (value is string && ((string)value).Length == 0))
                {
                    seenBlank = true;
                    continue;
                }
                if (seenBlank) return false; // blanks sort last, both ways
                if (previous != null)
                {
                    int compare = CompareSortValues(previous, value);
                    if (descending ? compare < 0 : compare > 0) return false;
                }
                previous = value;
            }
            return true;
        }

        private static int SortKindRank(object value)
        {
            if (value is bool) return 2;
            if (value is string) return 1;
            return 0; // numbers and dates (Value2 doubles / DateTime)
        }

        private static int CompareSortValues(object left, object right)
        {
            int rank = SortKindRank(left).CompareTo(SortKindRank(right));
            if (rank != 0) return rank;
            if (left is bool) return ((bool)left).CompareTo((bool)right);
            if (left is string)
                return string.Compare((string)left, (string)right,
                    StringComparison.CurrentCultureIgnoreCase);
            double l = Convert.ToDouble(left, CultureInfo.InvariantCulture);
            double r = Convert.ToDouble(right, CultureInfo.InvariantCulture);
            return l.CompareTo(r);
        }

        // ---------------- core/extension feature validation ----------------
        // The catalog above validates itself before confirmation; the older
        // core (OfficeCapabilityEngine) and extension
        // (OfficeCapabilityExtensions) Excel capabilities did not, so bad
        // arguments were only discovered at Apply, after the user had
        // confirmed, sometimes after a partial mutation (a conditional
        // rule added, then its invalid fill color threw). This pure
        // validator mirrors those Apply defaults exactly and runs in
        // Prepare and again at Apply. Returns false for ids owned
        // elsewhere (catalog, media, Word, PowerPoint).
        // Explicit JSON null = omitted (top level only; nested spec /
        // sample-row nulls stay meaningful blanks).
        public static JObject StripNullArgs(JObject a)
        {
            if (a == null) return new JObject();
            foreach (var prop in a.Properties()
                         .Where(p => p.Value.Type == JTokenType.Null).ToList())
                prop.Remove();
            return a;
        }

        // Sheet-batch capabilities (cycle9 speed): the four
        // per-sheet cosmetic finishers a compiled build used to
        // pay one stage round trip per sheet for (tab colour,
        // freeze, print setup, banding: 39 of fuel's 128 stages)
        // accept items=[{sheet,...}] and apply every item
        // exactly as a standalone call. No new capability id,
        // so the catalog count is unchanged. Cycle10 adds
        // conditional.cell_value: negative-balance guard rules
        // were one stage per sheet run (9 of fuel's 93) for a
        // single FormatConditions.Add each.
        public static bool IsSheetBatchCapability(string id)
        {
            switch ((id ?? "").Trim().ToLowerInvariant())
            {
                case "worksheet.tab_color":
                case "window.freeze_panes":
                case "page.setup":
                case "conditional.formula":
                case "conditional.cell_value":
                    return true;
                default:
                    return false;
            }
        }

        public static bool ValidateFeatureArgs(string id, JObject a)
        {
            a = StripNullArgs(a);
            if (IsSheetBatchCapability(id) && Has(a, "items"))
            {
                // Validate every item under this same capability
                // BEFORE any item applies: a bad late item must
                // not strand earlier sheets under a failed
                // stage. Each item names its sheet explicitly:
                // a batch item silently retargeting the active
                // sheet would paint/freeze/print the wrong
                // sheet. Top-level sheet/address may mirror the
                // first item (reveal/journal target); any other
                // top-level argument beside items is ambiguous
                // and refused instead of silently ignored.
                foreach (var prop in a.Properties())
                {
                    string key = prop.Name;
                    if (key != "items" && key != "sheet" &&
                        key != "address" &&
                        key != "_pinnedWorkbook")
                        throw new ArgumentException(
                            id + " items cannot be combined with '" +
                            key + "'; put it inside each item.");
                }
                var batchItems = a["items"] as JArray;
                if (batchItems == null || batchItems.Count < 1 ||
                    batchItems.Count > 32)
                    throw new ArgumentException(
                        id + " items must contain 1-32 sheets.");
                var seenSheets = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var token in batchItems)
                {
                    var item = token as JObject;
                    if (item == null)
                        throw new ArgumentException(
                            id + " items must be objects.");
                    if (Has(item, "items"))
                        throw new ArgumentException(
                            id + " items cannot nest items.");
                    string sheet = BoundedText(item, "sheet", 255)
                        .Trim();
                    if (sheet.Length == 0)
                        throw new ArgumentException(
                            id + " batch item needs an explicit sheet.");
                    if (!seenSheets.Add(sheet))
                        throw new ArgumentException(
                            id + " batch names sheet '" + sheet +
                            "' twice.");
                    ValidateFeatureArgs(id, item);
                }
                return true;
            }
            switch ((id ?? "").Trim().ToLowerInvariant())
            {
                case "worksheet.add":
                    if (!HostGuards.IsValidWorksheetName(S(a, "name", "Sheet").Trim()))
                        throw new ArgumentException("Invalid worksheet name (1-31 characters, none of \\ / ? * : [ ], no leading/trailing apostrophe, not \"History\").");
                    return true;
                case "worksheet.rename":
                    if (!HostGuards.IsValidWorksheetName(S(a, "newName", "").Trim()))
                        throw new ArgumentException("Invalid worksheet name (1-31 characters, none of \\ / ? * : [ ], no leading/trailing apostrophe, not \"History\").");
                    return true;
                case "worksheet.copy":
                    if (S(a, "newName", "").Trim().Length > 0 &&
                        !HostGuards.IsValidWorksheetName(S(a, "newName", "").Trim()))
                        throw new ArgumentException("Invalid worksheet name (1-31 characters, none of \\ / ? * : [ ], no leading/trailing apostrophe, not \"History\").");
                    return true;
                case "worksheet.move":
                    // Empty used to move the sheet to the front.
                    RequireInt(a, "index", 1, 10000);
                    return true;
                case "worksheet.visibility":
                    // Empty used to unhide the sheet.
                    RequireChoice(a, "state", "visible", "hidden",
                        "veryHidden");
                    return true;
                case "worksheet.tab_color":
                    Color(a, "color", "");
                    return true;
                case "worksheet.delete":
                case "worksheet.calculate":
                    return true;
                case "worksheet.protect":
                case "worksheet.unprotect":
                case "workbook.protect_structure":
                case "workbook.unprotect":
                    BoundedText(a, "password", 255);
                    return true;
                case "range.copy":
                case "range.copy_values":
                {
                    // Destination was uncapped/unvalidated: copying
                    // A1:B2 to A:A tiles the source across the whole
                    // destination, overwriting far beyond the preview.
                    var src = ParseAddress(S(a, "address", ""), "address");
                    var dst = ParseAddress(
                        S(a, "destinationAddress", ""),
                        "destinationAddress");
                    if (!(dst.Rows == 1 && dst.Columns == 1) &&
                        (dst.Rows != src.Rows || dst.Columns != src.Columns))
                        throw new ArgumentException(
                            "destinationAddress must be one cell or exactly " +
                            src.Rows + " rows x " + src.Columns +
                            " columns (the source shape); a larger destination would tile the copy over it.");
                    return true;
                }
                case "validation.batch":
                {
                    // Validate every item under its own capability
                    // BEFORE any item applies: a bad late item
                    // must not strand earlier validations under a
                    // failed stage. Only typed validations batch;
                    // anything else fails closed here.
                    var items = a["items"] as JArray;
                    if (items == null || items.Count < 1 ||
                        items.Count > 32)
                        throw new ArgumentException(
                            "validation.batch items must contain " +
                            "1-32 validations.");
                    foreach (var token in items)
                    {
                        var item = token as JObject;
                        if (item == null)
                            throw new ArgumentException(
                                "validation.batch items must be " +
                                "objects.");
                        string itemCapability = S(item,
                            "capability", "").Trim()
                            .ToLowerInvariant();
                        switch (itemCapability)
                        {
                            case "validation.list":
                            case "validation.decimal":
                            case "validation.date":
                            case "validation.text_length":
                            case "validation.custom_formula":
                                break;
                            default:
                                throw new ArgumentException(
                                    "validation.batch item capability " +
                                    "must be a typed validation, got '" +
                                    itemCapability + "'.");
                        }
                        ValidateFeatureArgs(itemCapability, item);
                    }
                    return true;
                }
                case "validation.list":
                    RequireAddress(a);
                    B(a, "ignoreBlank", true);
                    OfficeWriteSafety.ValidateValidationListSource(S(a, "source", ""));
                    return true;
                case "validation.clear":
                    RequireAddress(a);
                    return true;
                case "range.hide_columns":
                case "range.hide_rows":
                    // No preview validation existed: a whole-column
                    // address (E:E) passed preview and threw inside
                    // COM at Apply. Same bounded-address rule as
                    // every other range capability.
                    RequireAddress(a);
                    // Empty used to hide the rows/columns.
                    RequireBool(a, "hidden");
                    return true;
                case "validation.whole_number":
                case "validation.decimal":
                {
                    RequireAddress(a);
                    B(a, "ignoreBlank", true);
                    double min = CfBound(a, "min", 0);
                    double max = CfBound(a, "max", 100);
                    if (min > max) throw new ArgumentException("min must not exceed max.");
                    if (id == "validation.whole_number" &&
                        (min != Math.Truncate(min) || max != Math.Truncate(max)))
                        throw new ArgumentException("Whole-number validation bounds must be integers.");
                    return true;
                }
                case "validation.date":
                {
                    RequireAddress(a);
                    B(a, "ignoreBlank", true);
                    DateTime min = ParseValidationDate(a, "min", "2000-01-01");
                    DateTime max = ParseValidationDate(a, "max", "2100-01-01");
                    if (min > max) throw new ArgumentException("min must not exceed max.");
                    return true;
                }
                case "filter.apply":
                {
                    int columns = RequireAddress(a);
                    I(a, "field", 1, 1, columns > 0 ? columns : 16384);
                    string criteria = S(a, "criteria", "");
                    if (criteria.Trim().Length == 0)
                        throw new ArgumentException("filter.apply requires a criteria (e.g. \">5\", \"Tehran\", \"*\"); use filter.clear to remove filtering.");
                    if (criteria.Length > 1000)
                        throw new ArgumentException("criteria exceeds 1000 characters.");
                    foreach (char c in criteria)
                        if (char.IsControl(c))
                            throw new ArgumentException("criteria contains control characters.");
                    return true;
                }
                case "filter.clear":
                    return true;
                case "sort.range":
                {
                    int columns = RequireAddress(a);
                    I(a, "keyColumn", 1, 1, columns > 0 ? columns : 16384);
                    B(a, "descending", false); B(a, "hasHeader", true);
                    return true;
                }
                case "window.freeze_panes":
                    RequireAddress(a);
                    return true;
                case "window.unfreeze_panes":
                    return true;
                case "view.gridlines":
                case "view.headings":
                    RequireBool(a, "visible");
                    return true;
                case "view.zoom":
                    // Empty used to reset zoom to 100%.
                    RequireInt(a, "percent", 10, 400);
                    return true;
                case "name.define":
                    if (!HostGuards.IsValidDefinedName(S(a, "name", "").Trim()))
                        throw new ArgumentException("Invalid defined name (letter/underscore/backslash first, then letters/digits/period/underscore, max 255, not a cell address like A1/R1C1, not C or R, not a reserved print/filter name).");
                    RequireAddress(a);
                    return true;
                case "name.delete":
                    RequireName(a, "name");
                    return true;
                case "hyperlink.add":
                    RequireAddress(a);
                    OfficeWriteSafety.ValidateHyperlinkUrl(S(a, "url", ""));
                    BoundedText(a, "text", 1000);
                    return true;
                case "note.add":
                    RequireAddress(a);
                    BoundedText(a, "text", 32767, true);
                    return true;
                case "note.delete":
                    RequireAddress(a);
                    return true;
                case "table.create":
                {
                    RequireAddress(a);
                    string name = S(a, "name", "").Trim();
                    if (name.Length > 0 && !HostGuards.IsValidDefinedName(name))
                        throw new ArgumentException("Invalid table name (letter/underscore/backslash first, then letters/digits/period/underscore, max 255, not a cell address like A1/R1C1, not C or R).");
                    BoundedText(a, "style", 255);
                    if (S(a, "style", "TableStyleMedium2").Trim().Length == 0)
                        throw new ArgumentException("style must not be empty.");
                    return true;
                }
                case "table.delete":
                    RequireName(a, "name");
                    B(a, "deleteData", false);
                    return true;
                case "table.resize":
                    RequireName(a, "name");
                    RequireAddress(a);
                    return true;
                case "table.style":
                    RequireName(a, "name");
                    BoundedText(a, "style", 255, true);
                    return true;
                case "table.totals":
                    RequireName(a, "name");
                    RequireBool(a, "visible");
                    return true;
                case "chart.create":
                {
                    RequireAddress(a);
                    string chartType = Choice(a, "type", "column",
                        "column", "bar", "line", "pie");
                    if (S(a, "name", "").Trim().Length > 0) BoundedText(a, "name", 255, true);
                    BoundedText(a, "title", 255);
                    // Optional selected-fields shape (analysis planner):
                    // categoryField + valueFields name header columns;
                    // half a selection would plot the whole range while
                    // the preview promised the selection.
                    string category = BoundedText(a, "categoryField", 255)
                        .Trim();
                    var valueFields = a["valueFields"] as JArray;
                    if (Has(a, "valueFields") &&
                        a["valueFields"].Type != JTokenType.Null &&
                        valueFields == null)
                        throw new ArgumentException(
                            "valueFields must be an array of header names.");
                    if ((category.Length == 0) != (valueFields == null))
                        throw new ArgumentException(
                            "chart.create needs categoryField and valueFields together, or neither.");
                    if (valueFields != null)
                    {
                        if (valueFields.Count == 0 || valueFields.Count > 6)
                            throw new ArgumentException(
                                "chart needs 1..6 value fields.");
                        if (chartType == "pie" && valueFields.Count != 1)
                            throw new ArgumentException(
                                "a pie chart takes exactly one value field.");
                        var seen = new HashSet<string>(
                            StringComparer.OrdinalIgnoreCase);
                        foreach (var token in valueFields)
                        {
                            string field = token.Type == JTokenType.String
                                ? token.ToString().Trim() : "";
                            if (field.Length == 0 || field.Length > 255)
                                throw new ArgumentException(
                                    "each chart value field must be a header name of 1..255 characters.");
                            if (string.Equals(field, category,
                                    StringComparison.OrdinalIgnoreCase))
                                throw new ArgumentException(
                                    "chart categoryField cannot also be a value field.");
                            if (!seen.Add(field))
                                throw new ArgumentException(
                                    "duplicate chart value field: " + field);
                        }
                    }
                    return true;
                }
                case "chart.delete":
                    RequireName(a, "name");
                    return true;
                case "chart.title":
                    RequireName(a, "name");
                    BoundedText(a, "title", 255);
                    return true;
                case "chart.legend":
                    RequireName(a, "name");
                    // Position-only used to also show the legend.
                    RequireBool(a, "visible");
                    if (S(a, "position", "").Trim().Length > 0)
                        Choice(a, "position", "right", "right", "left", "top", "bottom");
                    return true;
                case "chart.axis_titles":
                    RequireName(a, "name");
                    BoundedText(a, "categoryTitle", 255);
                    BoundedText(a, "valueTitle", 255);
                    if (S(a, "categoryTitle", "").Trim().Length == 0 &&
                        S(a, "valueTitle", "").Trim().Length == 0)
                        throw new ArgumentException("set categoryTitle and/or valueTitle.");
                    return true;
                case "chart.data_labels":
                    RequireName(a, "name");
                    RequireBool(a, "visible");
                    return true;
                case "chart.type":
                    RequireName(a, "name");
                    // Empty used to reset the chart to column.
                    RequireChoice(a, "type", "column", "bar",
                        "line", "pie", "area", "scatter");
                    return true;
                case "chart.source":
                    RequireName(a, "name");
                    RequireAddress(a);
                    return true;
                case "conditional.clear":
                    RequireAddress(a);
                    return true;
                case "conditional.cell_value":
                    RequireAddress(a);
                    Choice(a, "operator", "greaterThan", "greaterThan", "lessThan", "equal");
                    CfBound(a, "minOrValue", 0);
                    Color(a, "fillColor", "#FFF2CC");
                    return true;
                case "conditional.formula":
                    RequireAddress(a);
                    OfficeWriteSafety.ValidateConditionalFormula(S(a, "formula", ""));
                    Color(a, "fillColor", "#FFF2CC");
                    return true;
                case "page.orientation":
                    // Empty used to reset a landscape sheet to
                    // portrait: a forgotten argument is not a
                    // portrait request.
                    if (!Has(a, "orientation"))
                        throw new ArgumentException(
                            "orientation is required (portrait or landscape).");
                    Choice(a, "orientation", "portrait", "portrait", "landscape");
                    return true;
                case "page.fit":
                    // Partial fit sets only the named axis (the
                    // applier mirrors this); empty reset fit to
                    // 1 wide x 0 tall.
                    if (!Has(a, "pagesWide") && !Has(a, "pagesTall"))
                        throw new ArgumentException(
                            "set at least one of pagesWide, pagesTall.");
                    if (Has(a, "pagesWide")) I(a, "pagesWide", 1, 1, 100);
                    if (Has(a, "pagesTall")) I(a, "pagesTall", 0, 0, 100);
                    return true;
                case "page.setup":
                    // Whole print setup in one guarded batch
                    // (database build ds-print stage). Partial args
                    // set only what they name; empty is refused.
                    if (!Has(a, "orientation") && !Has(a, "fitWide") &&
                        !Has(a, "fitTall") && !Has(a, "repeatRows") &&
                        !Has(a, "footer") && !Has(a, "gridlines"))
                        throw new ArgumentException(
                            "set at least one of orientation, fitWide, fitTall, repeatRows, footer, gridlines.");
                    if (Has(a, "orientation"))
                        Choice(a, "orientation", "portrait",
                            "portrait", "landscape");
                    if (Has(a, "fitWide")) I(a, "fitWide", 1, 0, 10);
                    if (Has(a, "fitTall")) I(a, "fitTall", 0, 0, 100);
                    if (Has(a, "repeatRows") &&
                        !System.Text.RegularExpressions.Regex.IsMatch(
                            S(a, "repeatRows", ""),
                            @"^\$[1-9][0-9]{0,6}:\$[1-9][0-9]{0,6}$"))
                        throw new ArgumentException(
                            "repeatRows must be like $4:$4.");
                    if (Has(a, "footer"))
                        OMNIX.Core.Security.OfficeWriteSafety
                            .ValidateExcelDesignFooterText(
                                S(a, "footer", ""));
                    if (Has(a, "gridlines")) B(a, "gridlines", false);
                    return true;
                case "page.margins":
                    // Partial args set only what they name (the
                    // applier mirrors this): an empty call used to
                    // reset every margin to the 54pt default, and
                    // a top-only call reset the other three.
                    if (!Has(a, "top") && !Has(a, "bottom") &&
                        !Has(a, "left") && !Has(a, "right"))
                        throw new ArgumentException(
                            "set at least one of top, bottom, left, right.");
                    D(a, "top", 54, 0, 1000); D(a, "bottom", 54, 0, 1000);
                    D(a, "left", 54, 0, 1000); D(a, "right", 54, 0, 1000);
                    return true;
                case "page.header_footer":
                    // Header-only used to clear the existing
                    // footer (and an empty call cleared both),
                    // unlike page.header_footer_sides.
                    if (!Has(a, "header") && !Has(a, "footer"))
                        throw new ArgumentException(
                            "set at least one of header, footer (use \"\" to clear one).");
                    if (Has(a, "header"))
                        OfficeWriteSafety.ValidateExcelHeaderFooterText(S(a, "header", ""));
                    if (Has(a, "footer"))
                        OfficeWriteSafety.ValidateExcelHeaderFooterText(S(a, "footer", ""));
                    return true;
                case "page.center":
                    if (!Has(a, "horizontal") && !Has(a, "vertical"))
                        throw new ArgumentException(
                            "set at least one of horizontal, vertical.");
                    B(a, "horizontal", false); B(a, "vertical", false);
                    return true;
                case "print_area.set":
                    PrintAreaAddress(a);
                    return true;
                case "print_area.clear":
                    return true;
                case "print_titles.rows":
                    PrintTitlesAddress(a, true);
                    return true;
                case "print_titles.columns":
                    PrintTitlesAddress(a, false);
                    return true;
                case "shape.add":
                    // Forgotten type drew a default rectangle.
                    RequireChoice(a, "type", "rectangle", "ellipse",
                        "roundedRectangle", "arrow");
                    D(a, "left", 50, 0, 10000); D(a, "top", 50, 0, 10000);
                    D(a, "width", 150, 1, 10000); D(a, "height", 80, 1, 10000);
                    if (Has(a, "name")) BoundedText(a, "name", 255, true);
                    return true;
                case "shape.text":
                    RequireName(a, "shape");
                    // Absent/null/non-string text is a forgotten
                    // argument, not a clear: only an explicit ""
                    // may erase the shape text.
                    if (!Has(a, "text") ||
                        a["text"].Type != JTokenType.String)
                        throw new ArgumentException(
                            "text is required (use \"\" to clear the shape text).");
                    BoundedText(a, "text", 32767);
                    return true;
                case "shape.format":
                {
                    RequireName(a, "shape");
                    bool any = false;
                    foreach (var key in new[] { "fillColor", "lineColor", "fontColor" })
                        if (S(a, key, "").Trim().Length > 0) { Color(a, key, ""); any = true; }
                    if (Has(a, "fontSize")) { D(a, "fontSize", 11, 6, 96); any = true; }
                    if (Has(a, "bold")) { B(a, "bold"); any = true; }
                    if (!any)
                        throw new ArgumentException("set at least one of fillColor, lineColor, fontColor, fontSize, bold.");
                    return true;
                }
                default:
                    return false;
            }
        }

        /// <summary>Address must be an explicit bounded A1 range
        /// within the same 10,000-cell cap every Apply range() helper
        /// enforces. Whole-column/row forms and oversized ranges used
        /// to pass preview and deterministically throw at Apply after
        /// the user confirmed. Returns the column count.</summary>
        private static int RequireAddress(JObject a, string key = "address")
        {
            string raw = HostGuards.NormalizeNumericText(S(a, key, "").Trim());
            if (raw.Length == 0)
                throw new ArgumentException("Missing " + key + ".");
            return ParseAddress(raw, key).Columns;
        }

        /// <summary>Strict ISO date for validation.date. The old
        /// DateTime.Parse accepted ambiguous spellings, threw a raw
        /// FormatException, and let pre-1900 dates through to fail inside
        /// COM after the existing validation had already been deleted.</summary>
        public static DateTime ParseValidationDate(JObject a, string key, string fallback)
        {
            string raw = HostGuards.NormalizeNumericText(S(a, key, fallback).Trim());
            DateTime value;
            if (!DateTime.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out value) ||
                value < new DateTime(1900, 1, 1) || value > new DateTime(9999, 12, 31))
                throw new ArgumentException(key + " must be an ISO date yyyy-MM-dd between 1900-01-01 and 9999-12-31.");
            return value;
        }

        /// <summary>Excel 1900-system serial for a date/time. Serial 1
        /// is 1900-01-01 and serial 60 is the invented 1900-02-29, so
        /// DateTime.ToOADate (1899-12-30 epoch) is one higher through
        /// January/February 1900: validation.date bounds there shifted
        /// a day (max 1900-02-28 landed on the fake day) and a journal
        /// snapshot of such a cell reverted one day late. Dates before
        /// 1900-01-01 have no Excel serial; callers validate first.</summary>
        public static double ExcelSerial(DateTime value)
        {
            double serial = value.ToOADate();
            if (value >= new DateTime(1900, 1, 1) &&
                value < new DateTime(1900, 3, 1)) serial -= 1;
            return serial;
        }

        /// <summary>Validate arguments for one catalog capability and build
        /// the concrete bilingual preview. Throws ArgumentException with a
        /// precise message; called before confirmation and again at Apply.</summary>
        public static Plan Validate(string id, JObject a)
        {
            var entry = Find(id);
            if (entry == null)
                throw new ArgumentException("Unsupported Excel capability: " + id);
            a = StripNullArgs(a);
            string detailEn = "", detailFa = "";

            switch (entry.Id)
            {
                case "range.transpose":
                {
                    var src = RangeArg(a);
                    var dst = ParseAddress(S(a, "destinationAddress", ""), "destinationAddress");
                    if (dst.Rows != src.Columns || dst.Columns != src.Rows)
                        throw new ArgumentException("destinationAddress must be exactly " +
                            src.Columns + " rows x " + src.Rows + " columns to receive the transpose of " +
                            src.Text + ".");
                    string dstSheet = S(a, "destinationSheet", "").Trim();
                    detailEn = "Transpose " + SheetLabel(a) + "!" + src.Text + " into " +
                        (dstSheet.Length > 0 ? dstSheet : SheetLabel(a)) + "!" + dst.Text +
                        " (overwrites the destination).";
                    detailFa = "ترانهادهٔ " + SheetLabel(a) + "!" + src.Text + " در " +
                        (dstSheet.Length > 0 ? dstSheet : SheetLabel(a)) + "!" + dst.Text +
                        " (مقصد بازنویسی می‌شود).";
                    break;
                }
                case "range.text_to_columns":
                {
                    var r = RangeArg(a);
                    if (r.Columns != 1)
                        throw new ArgumentException("text_to_columns needs a single-column range.");
                    string delimiter = Choice(a, "delimiter", "comma",
                        "comma", "semicolon", "tab", "space", "pipe");
                    B(a, "consecutiveDelimiters", false);
                    string fieldFormat = Choice(a, "fieldFormat", "text",
                        "text", "general");
                    detailEn = "Split " + SheetLabel(a) + "!" + r.Text + " on " + delimiter +
                        " into columns to the right (refuses if neighbouring cells are not empty; fields " +
                        (fieldFormat == "text" ? "stay text" : "convert like typed input") + ").";
                    detailFa = "تقسیم " + SheetLabel(a) + "!" + r.Text + " با جداکنندهٔ " + delimiter +
                        " به ستون‌های سمت راست (اگر خانه‌های همسایه خالی نباشند رد می‌شود؛ فیلدها " +
                        (fieldFormat == "text" ? "متن می‌مانند" : "مثل ورودی تایپ‌شده تبدیل می‌شوند") + ").";
                    break;
                }
                case "range.fill_up":
                case "range.fill_left":
                {
                    var r = RangeArg(a);
                    if (entry.Id == "range.fill_up" && r.Rows < 2)
                        throw new ArgumentException("fill_up needs at least two rows.");
                    if (entry.Id == "range.fill_left" && r.Columns < 2)
                        throw new ArgumentException("fill_left needs at least two columns.");
                    detailEn = "Fill " + SheetLabel(a) + "!" + r.Text +
                        (entry.Id == "range.fill_up" ? " upward from its bottom row." : " leftward from its right column.");
                    detailFa = "پر کردن " + SheetLabel(a) + "!" + r.Text +
                        (entry.Id == "range.fill_up" ? " به بالا از سطر پایینی." : " به چپ از ستون راستی.");
                    break;
                }
                case "range.fill_series":
                {
                    var r = RangeArg(a);
                    if (r.Rows > 1 && r.Columns > 1)
                        throw new ArgumentException("fill_series needs a single row or single column range.");
                    if (r.Cells < 2)
                        throw new ArgumentException("fill_series needs at least two cells.");
                    string type = Choice(a, "type", "linear", "linear", "growth");
                    double step = D(a, "step", 1, -1e12, 1e12);
                    if (step == 0) throw new ArgumentException("step must not be zero.");
                    if (Has(a, "stop")) D(a, "stop", 0, -1e15, 1e15);
                    detailEn = "Fill " + type + " series (step " +
                        step.ToString(CultureInfo.InvariantCulture) + ") into " +
                        SheetLabel(a) + "!" + r.Text + " from its first cell.";
                    detailFa = "پر کردن سلسلهٔ " + (type == "linear" ? "خطی" : "رشدی") +
                        " (گام " + step.ToString(CultureInfo.InvariantCulture) + ") در " +
                        SheetLabel(a) + "!" + r.Text + " از خانهٔ اول.";
                    break;
                }
                case "range.trim_text":
                {
                    var r = RangeArg(a);
                    bool collapse = B(a, "collapseSpaces", true);
                    detailEn = "Trim spaces in text cells of " + SheetLabel(a) + "!" + r.Text +
                        (collapse ? " and collapse repeated inner spaces." : ".");
                    detailFa = "حذف فاصله‌های خانه‌های متنی " + SheetLabel(a) + "!" + r.Text +
                        (collapse ? " و یکی‌کردن فاصله‌های تکراری داخلی." : ".");
                    break;
                }
                case "range.change_case":
                {
                    var r = RangeArg(a);
                    string mode = Choice(a, "case", "upper", "upper", "lower", "title", "sentence");
                    detailEn = "Change text cells of " + SheetLabel(a) + "!" + r.Text + " to " + mode + " case.";
                    detailFa = "تغییر حالت حروف خانه‌های متنی " + SheetLabel(a) + "!" + r.Text + " به " + mode + ".";
                    break;
                }
                case "range.normalize_digits":
                {
                    var r = RangeArg(a);
                    string target = Choice(a, "target", "latin", "latin", "persian", "arabic");
                    detailEn = "Convert digits in text cells of " + SheetLabel(a) + "!" + r.Text +
                        " to " + target + " digits.";
                    detailFa = "تبدیل رقم‌های خانه‌های متنی " + SheetLabel(a) + "!" + r.Text +
                        " به رقم‌های " + (target == "latin" ? "لاتین" : target == "persian" ? "فارسی" : "عربی") + ".";
                    break;
                }
                case "range.fill_blanks":
                {
                    var r = RangeArg(a);
                    string mode = Choice(a, "mode", "above", "above", "value");
                    if (mode == "value") BoundedText(a, "value", MaxTextChars, true);
                    detailEn = "Fill blank cells of " + SheetLabel(a) + "!" + r.Text +
                        (mode == "above" ? " from the value above each column."
                                         : " with the constant \"" + S(a, "value", "") + "\".");
                    detailFa = "پر کردن خانه‌های خالی " + SheetLabel(a) + "!" + r.Text +
                        (mode == "above" ? " از مقدار بالای هر ستون."
                                         : " با مقدار ثابت «" + S(a, "value", "") + "».");
                    break;
                }
                case "range.delete_blank_rows":
                {
                    var r = RangeArg(a);
                    detailEn = "Delete completely blank rows inside " + SheetLabel(a) + "!" + r.Text +
                        ", shifting only these columns up.";
                    detailFa = "حذف سطرهای کاملاً خالی در " + SheetLabel(a) + "!" + r.Text +
                        " و بالا کشیدن فقط همین ستون‌ها.";
                    break;
                }
                case "range.subtotal":
                {
                    var r = RangeArg(a);
                    if (r.Rows < 3)
                        throw new ArgumentException("subtotal needs a header row plus at least two data rows.");
                    int groupBy = I(a, "groupByColumn", 1, 1, r.Columns);
                    var totals = a["totalColumns"] as JArray;
                    if (totals == null || totals.Count == 0 || totals.Count > 32)
                        throw new ArgumentException("totalColumns must list 1-32 one-based column indices.");
                    var seen = new HashSet<int>();
                    foreach (var token in totals)
                    {
                        int col;
                        if (!HostGuards.TryParseIntArg(token.ToString(), out col) ||
                            col < 1 || col > r.Columns)
                            throw new ArgumentException("totalColumns entries must be inside the range.");
                        if (col == groupBy)
                            throw new ArgumentException("totalColumns must not include the groupByColumn.");
                        if (!seen.Add(col))
                            throw new ArgumentException("totalColumns contains a duplicate column.");
                    }
                    string fn = Choice(a, "function", "sum",
                        "sum", "count", "average", "max", "min", "product");
                    B(a, "replace", true); B(a, "summaryBelow", true);
                    detailEn = "Insert " + fn + " subtotals into " + SheetLabel(a) + "!" + r.Text +
                        " grouped by column " + groupBy + " (range must already be sorted by that column).";
                    detailFa = "درج جمع‌های فرعی " + fn + " در " + SheetLabel(a) + "!" + r.Text +
                        " بر اساس ستون " + groupBy + " (محدوده باید از پیش بر اساس آن ستون مرتب باشد).";
                    break;
                }
                case "range.advanced_filter":
                {
                    var r = RangeArg(a);
                    var criteria = ParseAddress(S(a, "criteriaAddress", ""), "criteriaAddress");
                    if (criteria.Rows < 2)
                        throw new ArgumentException("criteriaAddress needs a header row plus at least one criteria row.");
                    B(a, "uniqueOnly", false);
                    detailEn = "Filter " + SheetLabel(a) + "!" + r.Text + " in place by criteria " +
                        criteria.Text + " (non-matching rows are hidden).";
                    detailFa = "پالایش درجا‌ی " + SheetLabel(a) + "!" + r.Text + " با معیار " +
                        criteria.Text + " (سطرهای ناهمخوان پنهان می‌شوند).";
                    break;
                }
                case "range.locked":
                {
                    var r = RangeArg(a);
                    bool locked = B(a, "locked", true);
                    bool hidden = B(a, "formulaHidden", false);
                    detailEn = "Set locked=" + locked + ", formulaHidden=" + hidden + " on " +
                        SheetLabel(a) + "!" + r.Text + ".";
                    detailFa = "تنظیم قفل=" + locked + " و فرمول‌پنهان=" + hidden + " روی " +
                        SheetLabel(a) + "!" + r.Text + ".";
                    break;
                }
                case "sort.multi":
                {
                    var r = RangeArg(a);
                    var keys = a["keys"] as JArray;
                    if (keys == null || keys.Count == 0 || keys.Count > 4)
                        throw new ArgumentException("keys must list 1-4 sort keys.");
                    var seen = new HashSet<int>();
                    var parts = new List<string>();
                    foreach (var token in keys)
                    {
                        var key = token as JObject;
                        if (key == null) throw new ArgumentException("each sort key must be an object {column,descending}.");
                        int col = I(key, "column", 1, 1, r.Columns);
                        if (!seen.Add(col))
                            throw new ArgumentException("sort keys contain a duplicate column.");
                        bool desc = B(key, "descending", false);
                        parts.Add("column " + col + (desc ? " descending" : " ascending"));
                    }
                    B(a, "hasHeader", true);
                    detailEn = "Sort " + SheetLabel(a) + "!" + r.Text + " by " +
                        string.Join(", then ", parts.ToArray()) + ".";
                    detailFa = "مرتب‌سازی " + SheetLabel(a) + "!" + r.Text + " بر اساس " +
                        string.Join("، سپس ", parts.ToArray()) + ".";
                    break;
                }
                case "filter.top_items":
                {
                    var r = RangeArg(a);
                    int field = I(a, "field", 1, 1, r.Columns);
                    bool percent = B(a, "percent", false);
                    int count = I(a, "count", 10, 1, percent ? 100 : 500);
                    detailEn = "Show top " + count + (percent ? "%" : "") + " of field " + field +
                        " in " + SheetLabel(a) + "!" + r.Text + ".";
                    detailFa = "نمایش " + count + (percent ? " درصد" : "") + " برتر فیلد " + field +
                        " در " + SheetLabel(a) + "!" + r.Text + ".";
                    break;
                }
                case "filter.custom":
                {
                    var r = RangeArg(a);
                    int field = I(a, "field", 1, 1, r.Columns);
                    string op = Choice(a, "operator", "greaterThan",
                        "greaterThan", "greaterOrEqual", "lessThan", "lessOrEqual", "equal", "notEqual");
                    double value = D(a, "value", 0, -1e15, 1e15);
                    string second = "";
                    if (a["operator2"] != null || a["value2"] != null)
                    {
                        string join = Choice(a, "join", "and", "and", "or");
                        string op2 = Choice(a, "operator2", "lessThan",
                            "greaterThan", "greaterOrEqual", "lessThan", "lessOrEqual", "equal", "notEqual");
                        double value2 = D(a, "value2", 0, -1e15, 1e15);
                        second = " " + join + " " + op2 + " " + value2.ToString(CultureInfo.InvariantCulture);
                    }
                    detailEn = "Filter field " + field + " of " + SheetLabel(a) + "!" + r.Text +
                        " where value " + op + " " + value.ToString(CultureInfo.InvariantCulture) + second + ".";
                    detailFa = "پالایش فیلد " + field + " از " + SheetLabel(a) + "!" + r.Text +
                        " جایی که مقدار " + op + " " + value.ToString(CultureInfo.InvariantCulture) + second + " است.";
                    break;
                }
                case "filter.by_color":
                {
                    var r = RangeArg(a);
                    int field = I(a, "field", 1, 1, r.Columns);
                    string color = Color(a, "color", "");
                    detailEn = "Filter field " + field + " of " + SheetLabel(a) + "!" + r.Text +
                        " to fill color " + color + ".";
                    detailFa = "پالایش فیلد " + field + " از " + SheetLabel(a) + "!" + r.Text +
                        " به رنگ پرکردن " + color + ".";
                    break;
                }
                case "filter.remove":
                    detailEn = "Remove AutoFilter from " + SheetLabel(a) + " (all rows become visible).";
                    detailFa = "برداشتن پالایهٔ خودکار از " + SheetLabel(a) + " (همهٔ سطرها دیده می‌شوند).";
                    break;
                case "validation.text_length":
                {
                    var r = RangeArg(a);
                    B(a, "ignoreBlank", true);
                    int min = I(a, "min", 0, 0, 32767);
                    int max = I(a, "max", 255, 0, 32767);
                    if (min > max) throw new ArgumentException("min must not exceed max.");
                    detailEn = "Validate text length " + min + "-" + max + " characters on " +
                        SheetLabel(a) + "!" + r.Text + ".";
                    detailFa = "اعتبارسنجی درازی متن " + min + " تا " + max + " نویسه روی " +
                        SheetLabel(a) + "!" + r.Text + ".";
                    break;
                }
                case "validation.time":
                {
                    var r = RangeArg(a);
                    B(a, "ignoreBlank", true);
                    if (TimeMinFraction(a) > TimeMaxFraction(a))
                        throw new ArgumentException("min time must not exceed max time.");
                    detailEn = "Validate times " + S(a, "min", "") + "-" + S(a, "max", "") +
                        " on " + SheetLabel(a) + "!" + r.Text + ".";
                    detailFa = "اعتبارسنجی زمان‌های " + S(a, "min", "") + " تا " + S(a, "max", "") +
                        " روی " + SheetLabel(a) + "!" + r.Text + ".";
                    break;
                }
                case "validation.custom_formula":
                {
                    var r = RangeArg(a);
                    B(a, "ignoreBlank", true);
                    Choice(a, "alertStyle", "stop", "stop", "warning",
                        "information");
                    BoundedText(a, "errorTitle", 32);
                    BoundedText(a, "errorMessage", 255);
                    // Microsoft caps Validation.Add Formula1 at 255
                    // characters: a longer custom formula passed every
                    // OMNIX check and then threw inside COM after the
                    // existing validation had been deleted. Refuse at
                    // preview, before confirmation, with the fix
                    // (helper cell; see ValidateValidationCustomFormula).
                    string formula = OfficeWriteSafety.ValidateValidationCustomFormula(S(a, "formula", ""));
                    detailEn = "Validate " + SheetLabel(a) + "!" + r.Text + " with formula " + formula + ".";
                    detailFa = "اعتبارسنجی " + SheetLabel(a) + "!" + r.Text + " با فرمول " + formula + ".";
                    break;
                }
                case "validation.alert":
                {
                    var r = RangeArg(a);
                    string style = Choice(a, "style", "stop", "stop", "warning", "information");
                    BoundedText(a, "inputTitle", 32);
                    BoundedText(a, "inputMessage", 255);
                    BoundedText(a, "errorTitle", 32);
                    BoundedText(a, "errorMessage", 255);
                    B(a, "showInput", true); B(a, "showError", true);
                    detailEn = "Set " + style + " validation alert/prompt text on " +
                        SheetLabel(a) + "!" + r.Text + " (existing validation required).";
                    detailFa = "تنظیم متن هشدار/پیام اعتبارسنجی " + style + " روی " +
                        SheetLabel(a) + "!" + r.Text + " (اعتبارسنجی موجود لازم است).";
                    break;
                }
                case "conditional.between":
                {
                    var r = RangeArg(a);
                    double min = CfBound(a, "min", 0);
                    double max = CfBound(a, "max", 100);
                    if (min > max) throw new ArgumentException("min must not exceed max.");
                    string fill = Color(a, "fillColor", "#FFF2CC");
                    detailEn = "Highlight values between " + min.ToString(CultureInfo.InvariantCulture) +
                        " and " + max.ToString(CultureInfo.InvariantCulture) + " in " +
                        SheetLabel(a) + "!" + r.Text + " with " + fill + ".";
                    detailFa = "برجسته‌کردن مقدارهای میان " + min.ToString(CultureInfo.InvariantCulture) +
                        " و " + max.ToString(CultureInfo.InvariantCulture) + " در " +
                        SheetLabel(a) + "!" + r.Text + " با " + fill + ".";
                    break;
                }
                case "conditional.color_scale":
                {
                    var r = RangeArg(a);
                    if (r.Cells < 2)
                        throw new ArgumentException(
                            "a colour scale needs at least two cells to show a scale.");
                    string min = Color(a, "minColor", "#F8696B");
                    string max = Color(a, "maxColor", "#63BE7B");
                    string mid = !Has(a, "midColor") ? "" : Color(a, "midColor", "#FFEB84");
                    if (min == max && (mid.Length == 0 || mid == min))
                        throw new ArgumentException(
                            "color scale stops must not all be the same colour.");
                    detailEn = "Apply " + (mid.Length > 0 ? "three" : "two") + "-color scale " +
                        min + (mid.Length > 0 ? " → " + mid : "") + " → " + max + " to " +
                        SheetLabel(a) + "!" + r.Text + ".";
                    detailFa = "اعمال مقیاس " + (mid.Length > 0 ? "سه" : "دو") + "‌رنگهٔ " +
                        min + (mid.Length > 0 ? " ← " + mid : "") + " ← " + max + " روی " +
                        SheetLabel(a) + "!" + r.Text + ".";
                    break;
                }
                case "conditional.data_bar":
                {
                    var r = RangeArg(a);
                    if (r.Cells < 2)
                        throw new ArgumentException(
                            "data bars need at least two cells to compare.");
                    string color = Color(a, "color", "#638EC6");
                    // A white/near-white bar on white cells is
                    // invisible: success that shows nothing.
                    int barR = int.Parse(color.Substring(1, 2),
                        NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture);
                    int barG = int.Parse(color.Substring(3, 2),
                        NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture);
                    int barB = int.Parse(color.Substring(5, 2),
                        NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture);
                    if (barR >= 240 && barG >= 240 && barB >= 240)
                        throw new ArgumentException(
                            "data bar colour " + color +
                            " is white/near-white and would be invisible on white cells; choose a visible colour.");
                    detailEn = "Apply " + color + " data bars to " + SheetLabel(a) + "!" + r.Text + ".";
                    detailFa = "اعمال نوارهای دادهٔ " + color + " روی " + SheetLabel(a) + "!" + r.Text + ".";
                    break;
                }
                case "conditional.icon_set":
                {
                    var r = RangeArg(a);
                    // Three icons on fewer than three cells can
                    // never show the set (sibling of the top10
                    // rank-past-range refusal).
                    if (r.Cells < 3)
                        throw new ArgumentException(
                            "a three-icon set needs at least three cells.");
                    string set = Choice(a, "set", "arrows", "arrows", "traffic", "symbols", "flags");
                    detailEn = "Apply " + set + " icon set to " + SheetLabel(a) + "!" + r.Text + ".";
                    detailFa = "اعمال مجموعه‌نشانهٔ " + set + " روی " + SheetLabel(a) + "!" + r.Text + ".";
                    break;
                }
                case "conditional.top10":
                {
                    var r = RangeArg(a);
                    bool percent = B(a, "percent", false);
                    bool bottom = B(a, "bottom", false);
                    int rank = I(a, "rank", 10, 1, percent ? 100 : 1000);
                    if (!percent && rank > r.Cells)
                        throw new ArgumentException(
                            "rank exceeds the " + r.Cells +
                            " cells in the range; it would highlight everything.");
                    string fill = Color(a, "fillColor", "#FFF2CC");
                    detailEn = "Highlight " + (bottom ? "bottom" : "top") + " " + rank +
                        (percent ? "%" : "") + " values in " + SheetLabel(a) + "!" + r.Text +
                        " with " + fill + ".";
                    detailFa = "برجسته‌کردن " + rank + (percent ? " درصد" : "") +
                        (bottom ? " پایین‌ترین" : " برترین") + " مقدارها در " +
                        SheetLabel(a) + "!" + r.Text + " با " + fill + ".";
                    break;
                }
                case "conditional.duplicates":
                {
                    var r = RangeArg(a);
                    bool unique = B(a, "unique", false);
                    string fill = Color(a, "fillColor", "#FFC7CE");
                    detailEn = "Highlight " + (unique ? "unique" : "duplicate") + " values in " +
                        SheetLabel(a) + "!" + r.Text + " with " + fill + ".";
                    detailFa = "برجسته‌کردن مقدارهای " + (unique ? "یکتا" : "تکراری") + " در " +
                        SheetLabel(a) + "!" + r.Text + " با " + fill + ".";
                    break;
                }
                case "table.display":
                {
                    RequireName(a, "name");
                    var toggles = new List<string>();
                    foreach (var key in new[] { "bandedRows", "bandedColumns", "headerRow", "firstColumn", "lastColumn" })
                        if (a[key] != null) toggles.Add(key + "=" + B(a, key));
                    if (toggles.Count == 0)
                        throw new ArgumentException("set at least one of bandedRows, bandedColumns, headerRow, firstColumn, lastColumn.");
                    detailEn = "Table '" + S(a, "name", "") + "' on " + SheetLabel(a) + ": " +
                        string.Join(", ", toggles.ToArray()) + ".";
                    detailFa = "جدول «" + S(a, "name", "") + "» در " + SheetLabel(a) + ": " +
                        string.Join("، ", toggles.ToArray()) + ".";
                    break;
                }
                case "table.rename":
                {
                    RequireName(a, "name");
                    string newName = S(a, "newName", "").Trim();
                    if (!IsDefinedName(newName))
                        throw new ArgumentException("newName must be a valid table name (letters/digits/underscore/dot, not a cell address).");
                    detailEn = "Rename table '" + S(a, "name", "") + "' to '" + newName + "'.";
                    detailFa = "تغییر نام جدول «" + S(a, "name", "") + "» به «" + newName + "».";
                    break;
                }
                case "table.add_column":
                {
                    RequireName(a, "name");
                    if (Has(a, "columnName"))
                    {
                        string columnName = BoundedText(a, "columnName", 255, true);
                        // The name lands in the table header cell; a
                        // formula-shaped name must never be re-parsed
                        // as a live formula there.
                        if (OMNIX.Core.Security.OfficeWriteSafety
                                .IsFormulaLikeCellText(columnName))
                            throw new ArgumentException(
                                "columnName must not start with =, +, - or @ (Excel would treat it as a formula).");
                    }
                    if (Has(a, "position")) I(a, "position", 1, 1, 16384);
                    detailEn = "Add a column to table '" + S(a, "name", "") + "' on " + SheetLabel(a) + ".";
                    detailFa = "افزودن یک ستون به جدول «" + S(a, "name", "") + "» در " + SheetLabel(a) + ".";
                    break;
                }
                case "table.delete_column":
                {
                    RequireName(a, "name");
                    BoundedText(a, "column", 255, true);
                    detailEn = "Delete column '" + S(a, "column", "") + "' (with its data) from table '" +
                        S(a, "name", "") + "'.";
                    detailFa = "حذف ستون «" + S(a, "column", "") + "» (همراه داده‌اش) از جدول «" +
                        S(a, "name", "") + "».";
                    break;
                }
                case "table.total_function":
                {
                    RequireName(a, "name");
                    BoundedText(a, "column", 255, true);
                    string fn = Choice(a, "function", "sum",
                        "sum", "count", "average", "max", "min", "stdDev", "var", "none");
                    detailEn = "Set totals function " + fn + " on column '" + S(a, "column", "") +
                        "' of table '" + S(a, "name", "") + "' and show the totals row.";
                    detailFa = "تنظیم تابع جمع " + fn + " روی ستون «" + S(a, "column", "") +
                        "» جدول «" + S(a, "name", "") + "» و نمایش سطر جمع.";
                    break;
                }
                case "table.calculated_column":
                {
                    RequireName(a, "name");
                    BoundedText(a, "column", 255, true);
                    string formula = OfficeWriteSafety.ValidateExcelFormula(S(a, "formula", ""));
                    detailEn = "Write formula " + formula + " down column '" + S(a, "column", "") +
                        "' of table '" + S(a, "name", "") + "' (overwrites the column).";
                    detailFa = "نوشتن فرمول " + formula + " در سراسر ستون «" + S(a, "column", "") +
                        "» جدول «" + S(a, "name", "") + "» (ستون بازنویسی می‌شود).";
                    break;
                }
                case "name.define_sheet":
                {
                    string name = S(a, "name", "").Trim();
                    if (!IsDefinedName(name))
                        throw new ArgumentException("name must be a valid defined name (letters/digits/underscore/dot, not a cell address or reserved print/filter name).");
                    var r = RangeArg(a);
                    detailEn = "Define sheet-scoped name '" + name + "' for " + SheetLabel(a) + "!" + r.Text + ".";
                    detailFa = "تعریف نام سطح‌ورق «" + name + "» برای " + SheetLabel(a) + "!" + r.Text + ".";
                    break;
                }
                case "name.visible":
                {
                    RequireName(a, "name");
                    bool visible = B(a, "visible", true);
                    detailEn = (visible ? "Show" : "Hide") + " defined name '" + S(a, "name", "") + "' in Name Manager.";
                    detailFa = (visible ? "نمایش" : "پنهان‌کردن") + " نام تعریف‌شدهٔ «" + S(a, "name", "") + "» در مدیر نام‌ها.";
                    break;
                }
                case "protection.allow_edit":
                {
                    var r = RangeArg(a);
                    BoundedText(a, "title", 255, true);
                    detailEn = "Allow editing " + SheetLabel(a) + "!" + r.Text +
                        " while protected, as '" + S(a, "title", "") + "'.";
                    detailFa = "اجازهٔ ویرایش " + SheetLabel(a) + "!" + r.Text +
                        " هنگام محافظت، با عنوان «" + S(a, "title", "") + "».";
                    break;
                }
                case "protection.allow_edit_delete":
                {
                    BoundedText(a, "title", 255, true);
                    detailEn = "Remove allow-edit range '" + S(a, "title", "") + "' from " + SheetLabel(a) + ".";
                    detailFa = "برداشتن محدودهٔ مجاز ویرایش «" + S(a, "title", "") + "» از " + SheetLabel(a) + ".";
                    break;
                }
                case "workbook.properties":
                {
                    var set = new List<string>();
                    foreach (var key in new[] { "title", "author", "subject", "keywords", "comments", "category", "company" })
                        if (a[key] != null) { BoundedText(a, key, 1000); set.Add(key); }
                    if (set.Count == 0)
                        throw new ArgumentException("set at least one of title, author, subject, keywords, comments, category, company.");
                    detailEn = "Set workbook properties: " + string.Join(", ", set.ToArray()) + ".";
                    detailFa = "تنظیم ویژگی‌های کتاب کار: " + string.Join("، ", set.ToArray()) + ".";
                    break;
                }
                case "calc.mode":
                {
                    string mode = Choice(a, "mode", "automatic",
                        "automatic", "manual", "automaticNoTables");
                    detailEn = "Set calculation mode to " + mode +
                        (mode == "manual" ? " (formulas stay stale until recalculated)." : ".");
                    detailFa = "تنظیم حالت محاسبه به " + mode +
                        (mode == "manual" ? " (فرمول‌ها تا محاسبهٔ دوباره کهنه می‌مانند)." : ".");
                    break;
                }
                case "worksheet.right_to_left":
                {
                    bool enabled = B(a, "enabled", true);
                    detailEn = "Show " + SheetLabel(a) + (enabled ? " right-to-left." : " left-to-right.");
                    detailFa = "نمایش " + SheetLabel(a) + (enabled ? " راست‌به‌چپ." : " چپ‌به‌راست.");
                    break;
                }
                case "view.split_panes":
                {
                    var r = RangeArg(a);
                    if (r.Cells != 1)
                        throw new ArgumentException("split_panes address must be one cell (A1 removes the split).");
                    detailEn = r.Text == "A1"
                        ? "Remove the window split on " + SheetLabel(a) + "."
                        : "Split the window at " + SheetLabel(a) + "!" + r.Text + " (not frozen).";
                    detailFa = r.Text == "A1"
                        ? "برداشتن تقسیم پنجره در " + SheetLabel(a) + "."
                        : "تقسیم پنجره در " + SheetLabel(a) + "!" + r.Text + " (ثابت نمی‌شود).";
                    break;
                }
                case "view.sheet_view":
                {
                    string view = Choice(a, "view", "normal", "normal", "pageBreak", "pageLayout");
                    detailEn = "Switch " + SheetLabel(a) + " to " + view + " view.";
                    detailFa = "تغییر نمای " + SheetLabel(a) + " به " + view + ".";
                    break;
                }
                case "view.formulas":
                {
                    bool visible = B(a, "visible", true);
                    detailEn = (visible ? "Show formulas" : "Show results") + " on " + SheetLabel(a) + ".";
                    detailFa = (visible ? "نمایش فرمول‌ها" : "نمایش نتیجه‌ها") + " در " + SheetLabel(a) + ".";
                    break;
                }
                case "outline.show_levels":
                {
                    int rowLevel = I(a, "rowLevel", 0, 0, 8);
                    int colLevel = I(a, "columnLevel", 0, 0, 8);
                    if (rowLevel == 0 && colLevel == 0)
                        throw new ArgumentException("set rowLevel and/or columnLevel between 1 and 8.");
                    detailEn = "Show outline levels rows=" + rowLevel + ", columns=" + colLevel +
                        " on " + SheetLabel(a) + ".";
                    detailFa = "نمایش سطح‌های طرح کلی سطر=" + rowLevel + "، ستون=" + colLevel +
                        " در " + SheetLabel(a) + ".";
                    break;
                }
                case "outline.summary_position":
                {
                    bool below = B(a, "summaryBelow", true);
                    bool right = B(a, "summaryRight", true);
                    detailEn = "Outline summaries on " + SheetLabel(a) + ": rows " +
                        (below ? "below" : "above") + " detail, columns " + (right ? "right" : "left") + " of detail.";
                    detailFa = "خلاصه‌های طرح کلی در " + SheetLabel(a) + ": سطرها " +
                        (below ? "پایین" : "بالای") + " جزئیات، ستون‌ها " + (right ? "راست" : "چپ") + " جزئیات.";
                    break;
                }
                case "page.setup":
                {
                    ValidateFeatureArgs(entry.Id, a);
                    var printItems = a["items"] as JArray;
                    if (printItems != null)
                    {
                        var names = printItems.OfType<JObject>()
                            .Select(item => S(item, "sheet", ""))
                            .ToArray();
                        detailEn = "Apply print setup once on " +
                            printItems.Count + " sheets (" +
                            string.Join(", ", names) +
                            ") (orientation/A4/fit/repeat rows/footer/gridlines, guarded per property).";
                        detailFa = "تنظیم چاپ را یک‌جا روی " +
                            printItems.Count + " برگ (" +
                            string.Join("، ", names) +
                            ") اعمال کنید.";
                    }
                    else
                    {
                        detailEn = "Apply print setup once on " +
                            SheetLabel(a) +
                            " (orientation/A4/fit/repeat rows/footer/gridlines, guarded per property).";
                        detailFa = "تنظیم چاپ را یک‌جا روی " +
                            SheetLabel(a) + " اعمال کنید.";
                    }
                    break;
                }
                case "page.scale":
                {
                    if (!Has(a, "percent"))
                        throw new ArgumentException(
                            "percent is required (10-400).");
                    int percent = I(a, "percent", 100, 10, 400);
                    detailEn = "Scale " + SheetLabel(a) + " printout to " + percent + "% (clears fit-to-pages).";
                    detailFa = "مقیاس چاپ " + SheetLabel(a) + " به " + percent + "٪ (برازش به صفحه‌ها پاک می‌شود).";
                    break;
                }
                case "page.header_footer_sides":
                {
                    var set = new List<string>();
                    foreach (var key in new[] { "leftHeader", "rightHeader", "leftFooter", "rightFooter" })
                        if (a[key] != null)
                        {
                            OfficeWriteSafety.ValidateExcelHeaderFooterText(S(a, key, ""));
                            set.Add(key);
                        }
                    if (set.Count == 0)
                        throw new ArgumentException("set at least one of leftHeader, rightHeader, leftFooter, rightFooter.");
                    detailEn = "Set " + string.Join(", ", set.ToArray()) + " on " + SheetLabel(a) + ".";
                    detailFa = "تنظیم " + string.Join("، ", set.ToArray()) + " در " + SheetLabel(a) + ".";
                    break;
                }
                case "page.order":
                {
                    if (!Has(a, "order"))
                        throw new ArgumentException(
                            "order is required (downThenOver or overThenDown).");
                    string order = Choice(a, "order", "downThenOver", "downThenOver", "overThenDown");
                    detailEn = "Print " + SheetLabel(a) + " pages " + order + ".";
                    detailFa = "چاپ صفحه‌های " + SheetLabel(a) + " به ترتیب " + order + ".";
                    break;
                }
                case "print_titles.clear":
                    detailEn = "Clear repeated print titles on " + SheetLabel(a) + ".";
                    detailFa = "پاک‌کردن عنوان‌های تکرارشوندهٔ چاپ در " + SheetLabel(a) + ".";
                    break;
                case "chart.position":
                {
                    RequireName(a, "name");
                    D(a, "left", 0, 0, 10000); D(a, "top", 0, 0, 10000);
                    D(a, "width", 420, 10, 10000); D(a, "height", 260, 10, 10000);
                    detailEn = "Move/resize chart '" + S(a, "name", "") + "' on " + SheetLabel(a) + ".";
                    detailFa = "جابه‌جایی/تغییر اندازهٔ نمودار «" + S(a, "name", "") + "» در " + SheetLabel(a) + ".";
                    break;
                }
                case "chart.rename":
                {
                    RequireName(a, "name");
                    BoundedText(a, "newName", 255, true);
                    detailEn = "Rename chart '" + S(a, "name", "") + "' to '" + S(a, "newName", "") + "'.";
                    detailFa = "تغییر نام نمودار «" + S(a, "name", "") + "» به «" + S(a, "newName", "") + "».";
                    break;
                }
                case "chart.style":
                {
                    RequireName(a, "name");
                    int style = I(a, "style", 2, 1, 48);
                    detailEn = "Apply chart style " + style + " to '" + S(a, "name", "") + "'.";
                    detailFa = "اعمال سبک نمودار " + style + " روی «" + S(a, "name", "") + "».";
                    break;
                }
                case "chart.trendline":
                {
                    RequireName(a, "name");
                    int series = I(a, "series", 1, 1, 255);
                    string type = Choice(a, "type", "linear",
                        "linear", "exponential", "logarithmic", "power", "movingAverage");
                    if (Has(a, "period")) I(a, "period", 2, 2, 100);
                    if (type == "movingAverage" && !Has(a, "period"))
                        throw new ArgumentException("movingAverage trendline needs a period of at least 2.");
                    B(a, "displayEquation", false); B(a, "displayRSquared", false);
                    detailEn = "Add " + type + " trendline to series " + series +
                        " of chart '" + S(a, "name", "") + "'.";
                    detailFa = "افزودن خط روند " + type + " به سری " + series +
                        " نمودار «" + S(a, "name", "") + "».";
                    break;
                }
                case "chart.series_format":
                {
                    RequireName(a, "name");
                    int series = I(a, "series", 1, 1, 255);
                    var set = new List<string>();
                    if (Has(a, "fillColor")) { Color(a, "fillColor", ""); set.Add("fillColor"); }
                    if (Has(a, "lineColor")) { Color(a, "lineColor", ""); set.Add("lineColor"); }
                    if (Has(a, "lineWidth")) { D(a, "lineWidth", 1, 0.1, 20); set.Add("lineWidth"); }
                    if (set.Count == 0)
                        throw new ArgumentException("set at least one of fillColor, lineColor, lineWidth.");
                    detailEn = "Format series " + series + " of chart '" + S(a, "name", "") +
                        "' (" + string.Join(", ", set.ToArray()) + ").";
                    detailFa = "قالب‌بندی سری " + series + " نمودار «" + S(a, "name", "") +
                        "» (" + string.Join("، ", set.ToArray()) + ").";
                    break;
                }
                case "chart.axis_scale":
                {
                    RequireName(a, "name");
                    string axis = Choice(a, "axis", "value", "value", "category");
                    bool any = false;
                    if (Has(a, "min")) { D(a, "min", 0, -1e15, 1e15); any = true; }
                    if (Has(a, "max")) { D(a, "max", 0, -1e15, 1e15); any = true; }
                    if (Has(a, "min") && Has(a, "max") &&
                        D(a, "min", 0, -1e15, 1e15) >= D(a, "max", 0, -1e15, 1e15))
                        throw new ArgumentException("axis min must be below max.");
                    if (Has(a, "majorUnit"))
                    {
                        if (D(a, "majorUnit", 1, -1e15, 1e15) <= 0)
                            throw new ArgumentException("majorUnit must be positive.");
                        any = true;
                    }
                    if (Has(a, "logScale")) { B(a, "logScale"); any = true; }
                    if (!any)
                        throw new ArgumentException("set at least one of min, max, majorUnit, logScale.");
                    detailEn = "Set " + axis + " axis scale of chart '" + S(a, "name", "") + "'.";
                    detailFa = "تنظیم مقیاس محور " + axis + " نمودار «" + S(a, "name", "") + "».";
                    break;
                }
                case "chart.data_table":
                {
                    RequireName(a, "name");
                    bool visible = B(a, "visible", true);
                    B(a, "showLegendKey", false);
                    detailEn = (visible ? "Show" : "Hide") + " data table of chart '" + S(a, "name", "") + "'.";
                    detailFa = (visible ? "نمایش" : "پنهان‌کردن") + " جدول دادهٔ نمودار «" + S(a, "name", "") + "».";
                    break;
                }
                case "chart.gap_overlap":
                {
                    RequireName(a, "name");
                    if (!Has(a, "gapWidth") && !Has(a, "overlap"))
                        throw new ArgumentException("set gapWidth and/or overlap.");
                    if (Has(a, "gapWidth")) I(a, "gapWidth", 150, 0, 500);
                    if (Has(a, "overlap")) I(a, "overlap", 0, -100, 100);
                    detailEn = "Set gap width/overlap of chart '" + S(a, "name", "") + "'.";
                    detailFa = "تنظیم پهنای فاصله/هم‌پوشانی نمودار «" + S(a, "name", "") + "».";
                    break;
                }
                case "shape.position":
                {
                    RequireName(a, "shape");
                    D(a, "left", 0, 0, 10000); D(a, "top", 0, 0, 10000);
                    D(a, "width", 150, 1, 10000); D(a, "height", 80, 1, 10000);
                    detailEn = "Move/resize shape '" + S(a, "shape", "") + "' on " + SheetLabel(a) + ".";
                    detailFa = "جابه‌جایی/تغییر اندازهٔ شکل «" + S(a, "shape", "") + "» در " + SheetLabel(a) + ".";
                    break;
                }
                case "shape.rename":
                {
                    RequireName(a, "shape");
                    BoundedText(a, "newName", 255, true);
                    detailEn = "Rename shape '" + S(a, "shape", "") + "' to '" + S(a, "newName", "") + "'.";
                    detailFa = "تغییر نام شکل «" + S(a, "shape", "") + "» به «" + S(a, "newName", "") + "».";
                    break;
                }
                case "shape.visible":
                {
                    RequireName(a, "shape");
                    bool visible = B(a, "visible", true);
                    detailEn = (visible ? "Show" : "Hide") + " shape '" + S(a, "shape", "") +
                        "' on " + SheetLabel(a) + ".";
                    detailFa = (visible ? "نمایش" : "پنهان‌کردن") + " شکل «" + S(a, "shape", "") +
                        "» در " + SheetLabel(a) + ".";
                    break;
                }
                case "shape.zorder":
                {
                    RequireName(a, "shape");
                    // Empty used to bring the shape to the front.
                    RequireChoice(a, "position", "front", "back",
                        "forward", "backward");
                    string position = Choice(a, "position", "front",
                        "front", "back", "forward", "backward");
                    detailEn = "Move shape '" + S(a, "shape", "") + "' " + position + " on " + SheetLabel(a) + ".";
                    detailFa = "بردن شکل «" + S(a, "shape", "") + "» به " + position + " در " + SheetLabel(a) + ".";
                    break;
                }
                case "shape.rotate":
                {
                    RequireName(a, "shape");
                    // Empty used to reset rotation to 0 degrees.
                    RequireNum(a, "degrees", -360, 360);
                    double degrees = D(a, "degrees", 0, -360, 360);
                    detailEn = "Rotate shape '" + S(a, "shape", "") + "' to " +
                        degrees.ToString(CultureInfo.InvariantCulture) + " degrees.";
                    detailFa = "چرخاندن شکل «" + S(a, "shape", "") + "» به " +
                        degrees.ToString(CultureInfo.InvariantCulture) + " درجه.";
                    break;
                }
                case "shape.duplicate":
                {
                    RequireName(a, "shape");
                    if (Has(a, "newName")) BoundedText(a, "newName", 255, true);
                    detailEn = "Duplicate shape '" + S(a, "shape", "") + "' on " + SheetLabel(a) + ".";
                    detailFa = "تکثیر شکل «" + S(a, "shape", "") + "» در " + SheetLabel(a) + ".";
                    break;
                }
                case "hyperlink.delete":
                {
                    var r = RangeArg(a);
                    detailEn = "Remove hyperlinks from " + SheetLabel(a) + "!" + r.Text +
                        " (visible text stays).";
                    detailFa = "برداشتن پیوندها از " + SheetLabel(a) + "!" + r.Text +
                        " (متن دیده‌شده می‌ماند).";
                    break;
                }
                case "note.visible":
                {
                    var r = RangeArg(a);
                    if (r.Cells != 1)
                        throw new ArgumentException("note.visible requires one cell.");
                    bool visible = B(a, "visible", true);
                    detailEn = (visible ? "Show" : "Hide") + " note on " + SheetLabel(a) + "!" + r.Text + ".";
                    detailFa = (visible ? "نمایش" : "پنهان‌کردن") + " یادداشت در " + SheetLabel(a) + "!" + r.Text + ".";
                    break;
                }
                case "pivot.style":
                {
                    RequireName(a, "name");
                    string style = S(a, "style", "").Trim();
                    if (!Regex.IsMatch(style, @"^PivotStyle(Light|Medium|Dark)([1-9]|1[0-9]|2[0-8])$"))
                        throw new ArgumentException("style must be a built-in pivot style like PivotStyleMedium9.");
                    detailEn = "Apply pivot style " + style + " to '" + S(a, "name", "") + "'.";
                    detailFa = "اعمال سبک جدول محوری " + style + " روی «" + S(a, "name", "") + "».";
                    break;
                }
                case "pivot.grand_totals":
                {
                    RequireName(a, "name");
                    bool rows = B(a, "rows", true);
                    bool columns = B(a, "columns", true);
                    detailEn = "Pivot '" + S(a, "name", "") + "' grand totals: rows=" + rows +
                        ", columns=" + columns + ".";
                    detailFa = "جمع‌های کلی جدول محوری «" + S(a, "name", "") + "»: سطرها=" + rows +
                        "، ستون‌ها=" + columns + ".";
                    break;
                }
                case "pivot.layout":
                {
                    RequireName(a, "name");
                    RequireChoice(a, "layout", "compact",
                        "outline", "tabular");
                    string layout = Choice(a, "layout", "compact", "compact", "outline", "tabular");
                    detailEn = "Set pivot '" + S(a, "name", "") + "' layout to " + layout + " form.";
                    detailFa = "تنظیم چیدمان جدول محوری «" + S(a, "name", "") + "» به شکل " + layout + ".";
                    break;
                }
                default:
                    throw new ArgumentException("Unsupported Excel capability: " + entry.Id);
            }

            return new Plan
            {
                Entry = entry,
                Args = a,
                PreviewEn = detailEn,
                PreviewFa = detailFa
            };
        }
    }
}
