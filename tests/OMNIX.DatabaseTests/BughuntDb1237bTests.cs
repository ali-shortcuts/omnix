using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// db1237b (2026-12-25 12:37 Kabul, database/Word/PPT lane; the
// db1237 name was already used by the 2026-12-24 cycle):
// backlog attack — multi-paragraph/mixed-format header reversible
// claim, content_control dropdown preview validation, style.modify
// preview requested values, PPT preview target existence — plus
// fresh QAR/SGD/CNY currency qualifiers and departed/pending
// status vocabulary. COM-bound fixes are source contracts, as in
// previous shards; pure helpers are tested behaviourally.
internal static class BughuntDb1237bTests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static string Src(string path)
    {
        foreach (string prefix in new[]
                 { "", "../../", "../../../", "../../../../" })
            if (File.Exists(prefix + path))
                return File.ReadAllText(prefix + path);
        return "";
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        HeaderBlocker();
        ContentControlPreview();
        StylePreview();
        PptPreviewTargets();
        Currencies();
        StatusVocabulary();
    }

    private static void HeaderBlocker()
    {
        // Reject restores Range.Text only: a multi-paragraph or
        // mixed-format header flattened to one paragraph/format
        // while preview/journal claimed journal-reversible.
        Check(WordReview.HeaderFooterTextBlocker("line one\rline two") != null,
            "db1237b: multi-paragraph header not reversible");
        Check(WordReview.HeaderFooterTextBlocker("a\vb") != null,
            "db1237b: manual-break header not reversible");
        Check(WordReview.HeaderFooterTextBlocker("single line") == null,
            "db1237b: single-line header stays reversible");
        Check(WordReview.HeaderFooterTextBlocker("") == null &&
              WordReview.HeaderFooterTextBlocker(null) == null,
            "db1237b: empty header stays reversible");
        string engine = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        int at = engine.IndexOf("HeaderFooterSnapshotBlocker",
            StringComparison.Ordinal);
        string body = at < 0 ? "" : engine.Substring(at,
            Math.Min(3000, engine.Length - at));
        Check(body.Contains("HeaderFooterTextBlocker") &&
              body.Contains("Paragraphs.Count") &&
              body.Contains("9999999"),
            "db1237b: COM blocker checks paragraphs + mixed format");
    }

    private static void ContentControlPreview()
    {
        // Preview showed any text as settable; apply then refused
        // a value outside the drop-down list after confirmation.
        var texts = new List<string> { "کابل", "هرات" };
        var values = new List<string> { "KBL", "HEA" };
        Check(WordLane.PreviewDropdownText(texts, values, "HEA", false)
                == "هرات",
            "db1237b: dropdown preview resolves stored value");
        bool threw = false;
        try { WordLane.PreviewDropdownText(texts, values, "قندهار", false); }
        catch (ArgumentException) { threw = true; }
        Check(threw,
            "db1237b: dropdown preview refuses unlisted value");
        Check(WordLane.PreviewDropdownText(texts, values, "قندهار", true)
                == "قندهار",
            "db1237b: combo preview allows typed value");
        string lane = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");
        int at = lane.IndexOf("case \"content_control.set_text\":",
            StringComparison.Ordinal);
        string preview = at < 0 ? "" : lane.Substring(at,
            Math.Min(1600, lane.Length - at));
        Check(preview.Contains("PreviewDropdownText") &&
              preview.Contains("DropdownListEntries"),
            "db1237b: content-control preview validates the list");
    }

    private static void StylePreview()
    {
        // Preview named the style but none of the requested
        // values, so the approver could not see what would change.
        string preview = WordLane.PreviewText("style.modify",
            JObject.Parse("{\"name\":\"متن اصلی\",\"fontName\":\"B Nazanin\"," +
                "\"fontSize\":14,\"bold\":true,\"color\":\"#FF0000\"," +
                "\"spaceAfter\":6}"));
        Check(preview.Contains("B Nazanin") && preview.Contains("14") &&
              preview.Contains("bold") && preview.Contains("#FF0000") &&
              preview.Contains("6"),
            "db1237b: style preview shows requested values", preview);
        string partial = WordLane.PreviewText("style.modify",
            JObject.Parse("{\"name\":\"متن اصلی\",\"fontSize\":\"۱۶\"}"));
        Check(partial.Contains("16") && !partial.Contains("#") &&
              !partial.Contains("bold="),
            "db1237b: style preview shows only requested values",
            partial);
    }

    private static void PptPreviewTargets()
    {
        // Only table/chart previews resolved their target; a
        // preview naming slide 99 / a missing shape / section 9
        // was shown for confirmation and failed only at apply.
        Check(PowerPointFidelity.PreviewTargetKind("slide.footer") == "slide" &&
              PowerPointFidelity.PreviewTargetKind("slide.add") == "slide-add" &&
              PowerPointFidelity.PreviewTargetKind("slide.layout_by_name") == "layout" &&
              PowerPointFidelity.PreviewTargetKind("section.delete") == "section" &&
              PowerPointFidelity.PreviewTargetKind("shape.ungroup") == "shape" &&
              PowerPointFidelity.PreviewTargetKind("shape.group") == "group" &&
              PowerPointFidelity.PreviewTargetKind("shape.add") == "slide" &&
              PowerPointFidelity.PreviewTargetKind("picture.crop") == "shape" &&
              PowerPointFidelity.PreviewTargetKind("animation.set") == "shape" &&
              PowerPointFidelity.PreviewTargetKind("notes.append") == "notes" &&
              PowerPointFidelity.PreviewTargetKind("transition.apply_all") == "none" &&
              PowerPointFidelity.PreviewTargetKind("presentation.size") == "none" &&
              PowerPointFidelity.PreviewTargetKind("picture.insert") == "slide" &&
              PowerPointFidelity.PreviewTargetKind("chart.insert") == "slide" &&
              PowerPointFidelity.PreviewTargetKind("section.add") == "slide",
            "db1237b: ppt preview target classification");
        string ppt = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        int at = ppt.IndexOf("public static void ValidatePreviewTarget",
            StringComparison.Ordinal);
        string body = at < 0 ? "" : ppt.Substring(at,
            Math.Min(6000, ppt.Length - at));
        Check(body.Contains("PreviewTargetKind") &&
              body.Contains("SectionProperties") &&
              body.Contains("CustomLayouts") &&
              body.Contains("NotesBodyShape") &&
              body.Contains("msoGroup") &&
              body.Contains("msoPicture"),
            "db1237b: ppt preview resolves slide/shape/section/layout");
    }

    private static void Currencies()
    {
        // ریال قطری collapsed into IRR, دالر سنگاپور into USD and
        // یوان چین named no currency at all (not money-like).
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (ریال قطری)")
                .SequenceEqual(new[] { "QAR" }),
            "db1237b: Qatari riyal is QAR, not IRR");
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (ریال ایرانی)")
                .Contains("IRR"),
            "db1237b: Iranian riyal stays IRR");
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (دالر سنگاپور)")
                .SequenceEqual(new[] { "SGD" }),
            "db1237b: Singapore dollar is SGD, not USD");
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (یوان چین)")
                .SequenceEqual(new[] { "CNY" }),
            "db1237b: Chinese yuan is CNY");
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (QAR)")
                .Contains("QAR") &&
              AccountingSemantics.CurrenciesNamedInLabel("Amount (SGD)")
                .Contains("SGD") &&
              AccountingSemantics.CurrenciesNamedInLabel("Amount (CNY)")
                .Contains("CNY"),
            "db1237b: explicit QAR/SGD/CNY codes recognised");
        // Cents: a QAR/SGD/CNY formula total rounded whole-unit.
        var entity = new DbEntity { Key = "ex" };
        var rate = new DbField
        {
            Key = "rate", Label = "نرخ (ریال قطری)", Type = "money"
        };
        var total = new DbField
        {
            Key = "total", Label = "مجموع (ریال قطری)",
            Type = "formula", Formula = "{qty}*{rate}"
        };
        entity.Fields = new List<DbField>
        {
            new DbField { Key = "qty", Label = "تعداد", Type = "number" },
            rate, total
        };
        Check(AccountingSemantics.MoneyDecimals(entity, total) == 2,
            "db1237b: QAR total keeps cents");
    }

    private static void StatusVocabulary()
    {
        // Departed staff beyond منفک/تقاعدی: استعفا/بازنشسته/برکنار/
        // وفات salaries entered مجموع معاش; منتظر تأیید / در حال
        // بررسی pending rows entered approval totals.
        var staff = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "استعفا داده", "بازنشسته", "برکنار شده",
                "وفات نموده", "resigned", "terminated"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(staff);
        Check(excluded.Contains("استعفا داده") &&
              excluded.Contains("بازنشسته") &&
              excluded.Contains("برکنار شده") &&
              excluded.Contains("وفات نموده") &&
              excluded.Contains("resigned") &&
              excluded.Contains("terminated") &&
              !excluded.Contains("فعال"),
            "db1237b: departed staff excluded from totals",
            string.Join(",", excluded));
        var approval = new DbField
        {
            Key = "status", Label = "وضعیت", Type = "choice",
            Choices = new List<string>
            {
                "تأیید شده", "رد شده", "منتظر تأیید",
                "در حال بررسی", "awaiting approval"
            }
        };
        var pending = AccountingSemantics.ExcludedValuesFor(approval);
        Check(pending.Contains("منتظر تأیید") &&
              pending.Contains("در حال بررسی") &&
              pending.Contains("awaiting approval") &&
              !pending.Contains("تأیید شده"),
            "db1237b: pending forms excluded in approval flow",
            string.Join(",", pending));
        // Plain order flow keeps counting its in-progress rows.
        var order = new DbField
        {
            Key = "status", Label = "حالت سفارش", Type = "choice",
            Choices = new List<string>
            { "جدید", "در حال بررسی", "تکمیل شده" }
        };
        Check(AccountingSemantics.ExcludedValuesFor(order).Length == 0,
            "db1237b: plain order in-progress still counts");
    }
}
