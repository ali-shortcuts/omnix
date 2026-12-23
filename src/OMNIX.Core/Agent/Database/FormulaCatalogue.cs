using System;
using System.Collections.Generic;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Domain formula catalogue (part L): the exact Afghan-business formula
    /// patterns, as code, complementing <see cref="FormulaCatalog"/> (which
    /// already owns guarded arithmetic, INDEX/MATCH lookup, SUM / COUNT /
    /// COUNTIF / SUMIF / AVERAGE ranges and Office-compatibility checks —
    /// those are tested, not duplicated here).
    ///
    /// What this file adds:
    ///  - division with an explicit zero guard (attendance %, ratios,
    ///    variance %): spec formulas containing '/' compile through
    ///    FormulaCatalog.GuardedArithmetic, which wraps them in IFERROR so
    ///    a zero denominator shows blank, never #DIV/0!; GuardedDivision
    ///    here is the explicit-denominator shape for named patterns;
    ///  - a guarded AVERAGE (empty range -> blank, not #DIV/0!), wired into
    ///    summary "average" metrics in DatabaseCompiler;
    ///  - named domain patterns (fuel meter, gold + اجرت, stock in-out,
    ///    payroll net, tank variance) so templates/skills/tests all quote
    ///    one canonical shape instead of re-deriving it.
    ///
    /// Every pattern: canonical English function names, comma separators
    /// (written via COM Range.Formula, never FormulaLocal), Office 2013
    /// functions only (IF/COUNT/MAX/AVERAGE/IFERROR), absolute column +
    /// relative row for same-row cells ($D5) so fill-down is correct by
    /// construction, absolute ranges ($D$5:$D$204) for aggregates.
    /// Blank-until-complete: a row with missing inputs shows "", never a
    /// misleading 0 or an error, matching FormulaCatalog.GuardedArithmetic.
    ///
    /// Wiring: DatabaseCompiler.FormulaFor routes spec formulas through
    /// GuardedArithmetic (COUNT guard + IFERROR on division) and summary
    /// "average" through AverageGuarded; these patterns are golden-tested
    /// in CorpusTests (docs/AFGHAN-EXAMPLES.md).
    /// </summary>
    public static class FormulaCatalogue
    {
        // Canonical cell or throw (grid bounds, Persian/Arabic digit
        // normalisation): the normalised form must be used in BOTH the
        // body and the COUNT guard, never the caller's raw text.
        private static string Cell(string cell, string param)
        {
            return FormulaCatalog.ValidateCellReference(cell, param);
        }

        private static string Guard(string body, params string[] inputs)
        {
            return FormulaCatalog.GuardedArithmetic(body, new List<string>(inputs));
        }

        // ---------- generic arithmetic patterns ----------

        /// <summary>Line total: qty × unit price. Spec: {qty}*{unit_price}.</summary>
        public static string LineTotal(string qtyCell, string priceCell)
        {
            string qty = Cell(qtyCell, "qtyCell"), price = Cell(priceCell, "priceCell");
            return Guard(qty + "*" + price, qty, price);
        }

        /// <summary>قرض باقی‌مانده: total − paid. Negative is kept (overpayment /
        /// پیش‌پرداخت credit), never clamped to 0 — the sign is information.</summary>
        public static string Balance(string totalCell, string paidCell)
        {
            string total = Cell(totalCell, "totalCell"), paid = Cell(paidCell, "paidCell");
            return Guard(total + "-" + paid, total, paid);
        }

        /// <summary>Stock on hand: opening + in − out (موجودی = موجودی اول + ورودی − خروجی).</summary>
        public static string StockOnHand(string openingCell, string inCell, string outCell)
        {
            string opening = Cell(openingCell, "openingCell"),
                   inflow = Cell(inCell, "inCell"), outflow = Cell(outCell, "outCell");
            return Guard(opening + "+" + inflow + "-" + outflow,
                opening, inflow, outflow);
        }

        /// <summary>
        /// Guarded division: blank when either input is missing OR the
        /// denominator is 0 (explicit shape; spec formulas get the IFERROR
        /// equivalent from GuardedArithmetic).
        /// =IF(COUNT($P5,$T5)&lt;2,"",IF($T5=0,"",$P5/$T5))
        /// </summary>
        public static string GuardedDivision(string numeratorCell, string denominatorCell)
        {
            string numerator = Cell(numeratorCell, "numeratorCell");
            string denominator = Cell(denominatorCell, "denominatorCell");
            return "=IF(COUNT(" + numerator + "," + denominator + ")<2,\"\",IF(" +
                   denominator + "=0,\"\"," + numerator + "/" + denominator + "))";
        }

        /// <summary>Attendance %: present / total days, as a 0..1 ratio
        /// (format the cell as %; never multiply by 100 in the formula).</summary>
        public static string AttendancePercent(string presentCell, string totalDaysCell)
        {
            return GuardedDivision(presentCell, totalDaysCell);
        }

        /// <summary>Guarded AVERAGE over a sheet range: blank until at least
        /// one number exists, instead of #DIV/0! on an empty capacity range.
        /// =IF(COUNT('فروش'!$F$5:$F$204)=0,"",AVERAGE('فروش'!$F$5:$F$204))</summary>
        public static string AverageGuarded(string sheet, string column,
            int dataStartRow, int dataEndRow)
        {
            string range = FormulaCatalog.Range(sheet, column, dataStartRow, dataEndRow);
            return "=IF(COUNT(" + range + ")=0,\"\",AVERAGE(" + range + "))";
        }

        // ---------- تانگ تیل (fuel station) ----------

        /// <summary>Litres sold from a pump totaliser: meter end − meter start.
        /// Spec: {meter_current}-{meter_start}. A negative result means a
        /// transposed/wrong reading (totalisers only count up) — surface it,
        /// do not clamp.</summary>
        public static string FuelLitresSold(string meterEndCell, string meterStartCell)
        {
            string end = Cell(meterEndCell, "meterEndCell"),
                   start = Cell(meterStartCell, "meterStartCell");
            return Guard(end + "-" + start, end, start);
        }

        /// <summary>Book closing stock of a tank: opening + received − sold.</summary>
        public static string TankBookStock(string openingCell, string receivedCell, string soldCell)
        {
            return StockOnHand(openingCell, receivedCell, soldCell);
        }

        /// <summary>Tank variance (کسری/اضافه): measured dip − book stock.
        /// Negative = fuel left the tank without being sold.</summary>
        public static string TankVariance(string dipCell, string bookStockCell)
        {
            return Balance(dipCell, bookStockCell);
        }

        /// <summary>Variance as a ratio of litres sold (zero-guarded).</summary>
        public static string TankVarianceRatio(string varianceCell, string soldCell)
        {
            return GuardedDivision(varianceCell, soldCell);
        }

        // ---------- طلا فروشی (gold shop) ----------

        /// <summary>وزن خالص: gross weight − stone weight (گرام).</summary>
        public static string GoldNetWeight(string grossCell, string stoneCell)
        {
            return Balance(grossCell, stoneCell);
        }

        /// <summary>اجرت ساخت مجموع from a per-gram making charge:
        /// net grams × اجرت فی گرام. (Templates currently type making_total
        /// by hand; this is the derived shape.)</summary>
        public static string GoldMakingTotal(string netWeightCell, string makingPerGramCell)
        {
            return LineTotal(netWeightCell, makingPerGramCell);
        }

        /// <summary>
        /// Gold price: net weight (گرام) × نرخ فی گرام for that عیار + اجرت ساخت.
        /// عیار is a label/choice only — the rate is already per gram for that
        /// purity, so purity is multiplied ZERO times. Spec shape:
        /// {net_weight}*{rate_per_gram}+{making_total}.
        /// </summary>
        public static string GoldTotal(string netWeightCell, string ratePerGramCell,
            string makingTotalCell)
        {
            string net = Cell(netWeightCell, "netWeightCell"),
                   rate = Cell(ratePerGramCell, "ratePerGramCell"),
                   making = Cell(makingTotalCell, "makingTotalCell");
            return Guard(net + "*" + rate + "+" + making, net, rate, making);
        }

        // ---------- معاشات / حاضری (payroll) ----------

        /// <summary>معاش خالص: base + overtime − deductions.
        /// Spec: {base}+{overtime}-{deduction}.</summary>
        public static string PayrollNet(string baseCell, string overtimeCell, string deductionCell)
        {
            string basePay = Cell(baseCell, "baseCell"),
                   overtime = Cell(overtimeCell, "overtimeCell"),
                   deduction = Cell(deductionCell, "deductionCell");
            return Guard(basePay + "+" + overtime + "-" + deduction,
                basePay, overtime, deduction);
        }

        // ---------- inventory helpers ----------

        /// <summary>Reorder quantity: max level − on hand, floored at 0
        /// (MAX is Office-2013-safe; a negative order is meaningless).</summary>
        public static string ReorderQty(string maxLevelCell, string onHandCell)
        {
            string max = Cell(maxLevelCell, "maxLevelCell"),
                   onHand = Cell(onHandCell, "onHandCell");
            return Guard("MAX(0," + max + "-" + onHand + ")", max, onHand);
        }

        /// <summary>Line profit: qty × (sell price − buy price).</summary>
        public static string LineProfit(string qtyCell, string sellCell, string buyCell)
        {
            string qty = Cell(qtyCell, "qtyCell"), sell = Cell(sellCell, "sellCell"),
                   buy = Cell(buyCell, "buyCell");
            return Guard(qty + "*(" + sell + "-" + buy + ")", qty, sell, buy);
        }

        // ---------- catalogue metadata (docs / skills / tests share this) ----------

        public sealed class Pattern
        {
            public string Domain;       // e.g. "fuel_station"
            public string NameEn;
            public string NameFa;
            public string SpecFormula;  // {field} placeholder shape for custom specs, or null
            public string ExcelExample; // canonical generated Excel formula (row 5)
            public string Note;
        }

        /// <summary>One row per pattern. ExcelExample is produced by the
        /// methods above (or FormulaCatalog) so docs can never drift from code.</summary>
        public static List<Pattern> Patterns()
        {
            return new List<Pattern>
            {
                P("shop", "Line total", "مجموع سطر", "{qty}*{unit_price}",
                    LineTotal("$D5", "$E5"), "qty × price; blank until both typed."),
                P("shop", "Balance / credit remaining", "باقی‌مانده قرض", "{total}-{paid}",
                    Balance("$F5", "$G5"), "Negative kept: overpayment is credit, not 0."),
                P("shop", "Stock on hand", "موجودی", "{opening}+{stock_in}-{stock_out}",
                    StockOnHand("$C5", "$D5", "$E5"), "Opening + in − out; typed stock drifts, derived stock reconciles."),
                P("fuel_station", "Litres sold (meter)", "فروش میتر (لیتر)", "{meter_current}-{meter_start}",
                    FuelLitresSold("$G5", "$F5"), "Totaliser end − start; negative = reading error, surface it."),
                P("fuel_station", "Tank book stock", "موجودی دفتری تانک", "{opening}+{received}-{sold}",
                    TankBookStock("$C5", "$D5", "$E5"), "Compare with dip for variance."),
                P("fuel_station", "Tank variance", "کسری/اضافه تانک", "{dip}-{book_stock}",
                    TankVariance("$G5", "$F5"), "Dip − book; negative = unexplained loss."),
                P("fuel_station", "Tank variance ratio", "فیصدی کسری", "{variance}/{sold}",
                    TankVarianceRatio("$H5", "$E5"), "Zero-guarded division; format as %."),
                P("gold_shop", "Net weight", "وزن خالص (گرام)", "{gross_weight}-{stone_weight}",
                    GoldNetWeight("$D5", "$E5"), "Stone weight excluded before pricing."),
                P("gold_shop", "Making charge total", "اجرت ساخت مجموع", "{net_weight}*{making_per_gram}",
                    GoldMakingTotal("$F5", "$G5"), "Per-gram اجرت × net grams."),
                P("gold_shop", "Gold total", "مجموع طلا", "{net_weight}*{rate_per_gram}+{making_total}",
                    GoldTotal("$F5", "$H5", "$I5"), "عیار is a choice label; purity multiplied zero times."),
                P("attendance_payroll", "Payroll net", "معاش خالص", "{base}+{overtime}-{deduction}",
                    PayrollNet("$E5", "$F5", "$G5"), "Then balance = {net}-{paid}."),
                P("attendance_payroll", "Attendance percent", "فیصدی حاضری", "{present_days}/{total_days}",
                    AttendancePercent("$P5", "$T5"), "0..1 ratio, % format; blank when total days = 0."),
                P("shop", "Reorder quantity", "مقدار سفارش مجدد", null,
                    ReorderQty("$H5", "$F5"), "MAX(0, max − on hand); no spec-formula equivalent (no MAX in spec grammar)."),
                P("shop", "Line profit", "مفاد سطر", "{qty}*({sell_price}-{buy_price})",
                    LineProfit("$D5", "$F5", "$E5"), "Parentheses are load-bearing."),
                P("summary", "Guarded average", "میانگین", null,
                    AverageGuarded("فروش", "F", 5, 204), "Blank on empty range instead of #DIV/0!."),
                P("summary", "Conditional count", "تعداد شرطی (حاضر)", null,
                    FormulaCatalog.CountIf("حاضری", "D", 5, 204, "حاضر"), "Existing FormulaCatalog; summary metric aggregate=countif."),
                P("summary", "Conditional sum", "مجموع شرطی", null,
                    FormulaCatalog.SumIf("فروش", "G", "F", 5, 204, "پرداخت‌شده"), "Existing FormulaCatalog; summary metric aggregate=sumif."),
                P("summary", "Lookup pull", "کشیدن مقدار (INDEX/MATCH)", null,
                    FormulaCatalog.LookupValue("$C5", "اجناس", "B", "E", 5, 204),
                    "IFERROR + blank-key guard; INDEX/MATCH not XLOOKUP (Office 2013)."),
            };
        }

        private static Pattern P(string domain, string en, string fa,
            string spec, string excel, string note)
        {
            return new Pattern
            {
                Domain = domain, NameEn = en, NameFa = fa,
                SpecFormula = spec, ExcelExample = excel, Note = note
            };
        }
    }
}
