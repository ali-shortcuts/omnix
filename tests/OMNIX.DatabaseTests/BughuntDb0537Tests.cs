using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Security;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base 0567142, cycle
// 2026-12-24 05:07 Kabul): backlog Jalali cell validation, explicit
// null tool args, journal guard parser divergence; shared aggregate
// terms poisoned later parses, renamed movements downgraded stock,
// template synonyms rejected, blank اجرت blanked gold totals, money
// formats mislabelled دلار/یورو, Word ^_ / ^digits caret bypass,
// high-risk hide/overwrite ops, journal table snapshot untrimmed.
internal static class BughuntDb0537Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        JalaliValidation();
        NullArgs();
        JournalTarget();
        AggregateSharing();
        TemplateNames();
        OptionalZeroAndFormats();
        WordParticles();
        JournalTableTrim();
    }

    private static void JalaliValidation()
    {
        // MOD-33 residue set equals the real leap rule for the range.
        var residues = new HashSet<int> { 1, 5, 9, 13, 17, 22, 26, 30 };
        bool allMatch = true;
        for (int y = 1200; y <= 1600; y++)
        {
            bool predicted = (residues.Contains(y % 33) &&
                              y != 1502 && y != 1535) ||
                             y == 1503 || y == 1536;
            if (JalaliCalendar.IsLeapYear(y) != predicted)
                allMatch = false;
        }
        Check(allMatch, "bughunt-db0537: MOD-33 residues = Jalali leap");
        Check(!JalaliCalendar.IsValid(1404, 12, 30) &&
              JalaliCalendar.IsValid(1403, 12, 30),
            "bughunt-db0537: حوت 30 leap-only");

        List<string> errors;
        var grocery = DatabaseTemplates.Load("grocery", new JObject(),
            out errors, fileName =>
            {
                using (var stream = typeof(BughuntDb0537Tests).Assembly
                           .GetManifestResourceStream("OMNIX.Agent." + fileName))
                using (var reader = new StreamReader(stream))
                    return reader.ReadToEnd();
            });
        Check(grocery != null, "bughunt-db0537: grocery loads",
            string.Join("; ", errors));
        if (grocery == null) return;
        var plan = DatabaseCompiler.Compile(grocery);
        var stage = StageLookup.ValidationItem(plan, grocery,
            "sales", "date");
        Check(stage != null, "bughunt-db0537: jalali stage exists");
        if (stage == null) return;
        // db0607: the readable exact check (~5,400 chars) exceeds
        // Excel's 255-char validation Formula1 cap; the union keeps
        // HEAD's compact <=255 rule (no helper column/stages).
        string formula = (string)stage["formula"];
        // e211 compact rule: bitmask leap (exact 1200..1600, pinned
        // in db2207) + digit-exact TEXT round-trip fits Excel's
        // 255-char validation cap; Dari/Arabic digits are normalised
        // by the paired highlight rule and kept via warning alert.
        Check(formula.Contains("MOD(1145184802/") &&
              formula.Contains("TEXT(--SUBSTITUTE(") &&
              formula.Length <= 255,
            "bughunt-db0537: jalali formula leap-exact, digit-exact, <=255",
            formula);
        var highlight = plan.Stages.FirstOrDefault(
            s => s.Id == "db-jalali-sales-date" ||
                 s.Id.StartsWith("db-jalali-batch-"));
        string highlightArgs = highlight == null ? ""
            : highlight.Args.ToString();
        Check(highlightArgs.Contains("۰") &&
              highlightArgs.Contains("٠"),
            "bughunt-db0537: jalali highlight normalises Dari/Arabic digits",
            highlightArgs);
        Check(!formula.Contains("VALUE(") &&
              !formula.Contains("SEARCH("),
            "bughunt-db0537: jalali formula no ASCII-only VALUE");
    }

    private static void NullArgs()
    {
        Check(ToolArguments.Parse("{\"row\":null}")
                .Integer("row", 1, 1, 10) == 1,
            "bughunt-db0537: ToolArguments null integer = fallback");
        Check(ToolArguments.Parse("{\"sheet\":null}").Get("sheet", "x") == "x",
            "bughunt-db0537: ToolArguments null string = fallback");
        var a = JObject.Parse(
            "{\"stop\":null,\"min\":null,\"bandedRows\":null,\"midColor\":null}");
        Check(ExcelCapabilityPlan.D(a, "stop", 9, 0, 100) == 9 &&
              ExcelCapabilityPlan.B(a, "bandedRows", true),
            "bughunt-db0537: plan readers null = fallback");
        var stripped = ExcelCapabilityPlan.StripNullArgs(
            JObject.Parse("{\"min\":null,\"max\":5,\"nested\":{\"x\":null}}"));
        Check(stripped["min"] == null && stripped["max"] != null &&
              stripped["nested"]["x"].Type == JTokenType.Null,
            "bughunt-db0537: strip top-level nulls only");
        // Presence gate: axis_scale min:null must not set min 0.
        bool ok = true;
        try
        {
            // min:null omitted (not applied as 0); max still applies.
            ExcelCapabilityPlan.Validate("chart.axis_scale",
                JObject.Parse("{\"name\":\"c\",\"axis\":\"value\"," +
                    "\"min\":null,\"max\":10}"));
        }
        catch (Exception ex) { ok = false; Check(false, "axis", ex.Message); }
        Check(ok, "bughunt-db0537: chart.axis_scale min:null omitted");
        ok = true;
        try
        {
            ExcelCapabilityPlan.Validate("range.fill_series",
                JObject.Parse("{\"sheet\":\"S\",\"address\":\"A1:A10\"," +
                    "\"type\":\"linear\",\"step\":5,\"stop\":null}"));
        }
        catch (Exception ex) { ok = false; Check(false, "fill", ex.Message); }
        Check(ok, "bughunt-db0537: fill_series stop:null omitted");
    }

    private static void JournalTarget()
    {
        var t = ExcelJournalTarget.Resolve(JObject.Parse(
            "{\"capability\":\"range.fill_down\",\"args\":{\"sheet\":\"Sales\"," +
            "\"address\":\"B۲:D۹\",\"destinationAddress\":\"Z1\"}}"));
        Check(t.Address == "B2:D9" && t.Sheet == "Sales",
            "bughunt-db0537: journal Persian digits, stray destination ignored",
            t.Address + "/" + t.Sheet);
        t = ExcelJournalTarget.Resolve(JObject.Parse(
            "{\"capability\":\" Worksheet.Add \",\"args\":{\"name\":\" New \"}}"));
        Check(t.Capability == "worksheet.add" && t.NewSheetName == "New",
            "bughunt-db0537: journal spaced/cased worksheet.add");
        t = ExcelJournalTarget.Resolve(JObject.Parse(
            "{\"capability\":\" range.copy_values \",\"args\":{\"sheet\":\" Sales \"," +
            "\"address\":\"A۱:B۲\",\"destinationAddress\":\"D۴\"}}"));
        Check(t.Address == "D4" && t.SourceAddress == "A1:B2" &&
              t.SourceSheet == "Sales",
            "bughunt-db0537: journal copy_values destination + source");
        t = ExcelJournalTarget.Resolve(JObject.Parse(
            "{\"capability\":\"range.fill_down\",\"sheet\":\"Sales\",\"address\":\"B2:B9\"}"));
        Check(t.Address == null,
            "bughunt-db0537: journal flattened args not snapshotted");
        t = ExcelJournalTarget.Resolve(JObject.Parse(
            "{\"capability\":\"range.fill_down\",\"args\":{\"sheet\":123,\"address\":\"B2:B9\"}}"));
        Check(t.Sheet == "123" && t.Address == "B2:B9",
            "bughunt-db0537: journal numeric sheet name coerced");
    }

    private static void AggregateSharing()
    {
        var renamed = Parse(
            "{\"title\":\"رخصتی\",\"language\":\"fa\",\"compose\":" +
            "[{\"primitive\":\"leave\",\"key\":\"my_leave\"},\"gov_employee\"]}",
            "bughunt-db0537: renamed leave parses");
        if (renamed != null)
        {
            var leave = renamed.Entity("my_leave");
            Check(leave != null && leave.Field("remaining") != null &&
                  leave.Field("remaining").IsAggregate,
                "bughunt-db0537: renamed leave remaining aggregate");
        }
        // Second parse in the same process must not be poisoned.
        var plain = Parse(
            "{\"title\":\"رخصتی\",\"language\":\"fa\",\"compose\":" +
            "[\"leave\",\"gov_employee\"]}",
            "bughunt-db0537: plain leave parses after renamed");
        if (plain != null)
        {
            var leave = plain.Entities.FirstOrDefault(
                e => e.Field("remaining") != null);
            Check(leave != null && leave.Field("remaining").IsAggregate,
                "bughunt-db0537: plain leave not poisoned by earlier parse");
        }
        var shop = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"compose\":" +
            "[\"product\",{\"primitive\":\"sale\",\"key\":\"sales2\"}," +
            "{\"primitive\":\"purchase\",\"key\":\"purchases2\"}]}",
            "bughunt-db0537: renamed movements parse");
        if (shop != null)
        {
            var product = shop.Entities.FirstOrDefault(
                e => e.Field("stock") != null);
            Check(product != null && product.Field("stock").IsAggregate,
                "bughunt-db0537: renamed sale/purchase keep derived stock");
        }
    }

    private static void TemplateNames()
    {
        foreach (string name in new[]
                 { "attendance", "payroll", "maash", "mobile", "store" })
            Check(AfghanIntent.ResolveTemplateName(name) != null,
                "bughunt-db0537: template synonym resolves " + name,
                AfghanIntent.ResolveTemplateName(name));
    }

    private static void OptionalZeroAndFormats()
    {
        foreach (string key in new[]
                 { "making_per_gram", "labour", "parts", "transport",
                   "lodging", "food" })
            Check(DatabaseSpecParser.IsOptionalZeroKey(key),
                "bughunt-db0537: optional-zero " + key);
        var spec = new DatabaseSpec { Language = "fa" };
        string dollar = DesignSystem.NumberFormatFor(spec, new DbField
        { Key = "amount", Label = "مبلغ (دلار)", Type = "money" });
        Check(dollar.Contains("دالر"),
            "bughunt-db0537: دلار spelling wears dollar format", dollar);
        string euro = DesignSystem.NumberFormatFor(spec, new DbField
        { Key = "amount", Label = "مبلغ (یورو)", Type = "money" });
        Check(!euro.Contains("افغانی"),
            "bughunt-db0537: یورو not labelled افغانی", euro);
        string qty = DesignSystem.NumberFormatFor(spec, new DbField
        { Key = "qty", Label = "مقدار", Type = "number" });
        Check(qty.Contains("0.00"),
            "bughunt-db0537: مقدار keeps decimals", qty);
        string stock = DesignSystem.NumberFormatFor(spec, new DbField
        { Key = "stock", Label = "موجودی فعلی", Type = "formula",
          Formula = "{a}" });
        Check(stock.Contains("0.00"),
            "bughunt-db0537: موجودی keeps decimals", stock);
    }

    private static void WordParticles()
    {
        Check(Throws(() => OfficeWriteSafety.ValidateWordFindReplace(
                "x", "^13")),
            "bughunt-db0537: Word ^13 ANSI code refused");
        Check(Throws(() => OfficeWriteSafety.ValidateWordFindReplace(
                "x", "a^_b")),
            "bughunt-db0537: Word ^_ nonbreaking hyphen refused");
        Check(!Throws(() => OfficeWriteSafety.ValidateWordFindReplace(
                "a^^b", "c^^d")),
            "bughunt-db0537: Word ^^ literal caret allowed");
        foreach (string id in new[]
                 { "slide.hidden", "shape.visible", "notes.set",
                   "hyperlink.add", "bookmark.add", "table.split_cell",
                   "shape.group", "shape.ungroup", "slide.move" })
            Check(AgentModePolicy.IsHighRisk(
                    ToolNames.ExecuteOfficeCapability,
                    "{\"capability\":\"" + id + "\",\"args\":{}}"),
                "bughunt-db0537: high-risk confirms " + id);
        // style.modify validation: null optional, Persian digits, bold 1.
        bool ok = true;
        try
        {
            WordLane.ValidateStyleChanges(JObject.Parse(
                "{\"fontSize\":null,\"bold\":1,\"color\":\" #112233 \"}"));
            WordLane.ValidateStyleChanges(JObject.Parse(
                "{\"fontSize\":\"۱۴\"}"));
        }
        catch (Exception ex) { ok = false; Check(false, "style", ex.Message); }
        Check(ok, "bughunt-db0537: style.modify null/۱٤/bold-1 validate");
    }

    private static void JournalTableTrim()
    {
        var entry = new JournalEntry
        {
            Id = "x",
            Snapshot = new JournalSnapshot
            {
                TableBefore = new JournalPptTableState
                {
                    CellTexts = Enumerable.Range(0, 500)
                        .Select(i => new string('a', 100)).ToList()
                }
            }
        };
        var prepared = ChangeJournalStore.Prepare(entry);
        Check(prepared.Snapshot.TableBefore.CellTexts.Count <= 400 &&
              prepared.Snapshot.TableBefore.CellTexts.Sum(t => t.Length) <= 20000 &&
              prepared.Snapshot.Truncated,
            "bughunt-db0537: journal table CellTexts trimmed + truncated",
            prepared.Snapshot.TableBefore.CellTexts.Count.ToString());
    }
}
