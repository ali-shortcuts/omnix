using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Security;
using OMNIX.Core.Tools;
using OMNIX.Core.Agent;

// Bug hunt 2026-12-23 22:07 (database/Excel/Word/PPT lane): 21:07
// backlog (qty totals without unit helper, pasted-invalid Jalali
// highlight + Persian-digit rejection, leave-days mismatch flag,
// same-IMEI resale, Word dropdown Value-vs-Text, irreversible
// deletes) + new finds (Jalali validation formula 2,422 chars vs
// Excel's 255 Formula1 cap, inline validation list >255, mobile
// price snapshot by model instead of IMEI, bookmark.add silent
// replace, 10k guards throwing after deleting, animation.clear
// slide-1 default). COM apply paths are source-pinned; compiler/
// formula logic is exercised directly. Real Office unproven.
internal static class BughuntDb2207Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null) { _check(ok, name, detail); }

    public static void Run(Action<bool, string> check)
    {
        _check = (ok, n, d) => check(ok, n);
        TwinTypeAndEscapedLength();
        CurrencyUnitSynonymTotals();
        UnknownSpecKeys();
        GluedForbiddenWords();
        PhoneFoldStorage();
        TemplateParamKeys();
        EscapedCriteriaCap();
        WordJournalIdentity();
        WordGuardFailClosed();
        WordTemplateParamKeys();
        WordSourceContracts();
        DocumentCompilerKeys();
        PptTemplateAndGuards();
        JalaliCapsAndHighlight();
        LeaveMismatch();
        UnitHelperTotals();
        ImeiResale();
        DropdownCanonical();
        IrreversibleGuards();
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    { Run((ok, name) => check(ok, name, null)); }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name + " (" + string.Join("; ", errors) + ")");
        return spec;
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch { return true; }
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(
                AppDomain.CurrentDomain.BaseDirectory);
             dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
        return null;
    }

    private static void JalaliCapsAndHighlight()
    {
        // Every column up to AAA fits Excel's 255-char Formula1 cap.
        foreach (string col in new[] { "B", "Z", "AA", "AZ", "AAA" })
        {
            string rule = FormulaCatalog.JalaliDateValidationRule(col, 5);
            Check(rule.Length <= 255,
                "db2207 jalali: rule <=255 for column " + col +
                " (" + rule.Length + ")");
        }
        // Leap bitmask + 1502/1535 shift pinned for every year:
        // replicate the formula's arithmetic in C#.
        bool leapOk = true;
        for (int y = 1200; y <= 1600; y++)
        {
            bool bit = Math.Floor(1145184802d /
                Math.Pow(2, y % 33)) % 2 >= 1;
            bool exc = Math.Pow(Math.Abs(y - 1519) - 16.5, 2) < 1;
            if ((bit != exc) != JalaliCalendar.IsLeapYear(y))
                leapOk = false;
        }
        Check(leapOk, "db2207 jalali: bitmask leap exact 1200-1600");

        string cf = FormulaCatalog.JalaliInvalidHighlightRule("B", 5);
        Check(cf.Length <= 8192 && cf.Contains("SUBSTITUTE(") &&
              cf.Contains("۰") && cf.Contains("٠") &&
              cf.StartsWith("=AND($B5<>\"\",NOT(IFERROR(AND("),
            "db2207 jalali: paste highlight normalises fa/ar digits (" +
            cf.Length + " chars)");

        // Compiled: warning alert (Persian digits keepable) +
        // highlight stage per jalali-date column.
        var spec = Parse(
            "{\"title\":\"t\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"date\",\"label\":\"تاریخ\",\"type\":\"jalali-date\",\"required\":true}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}]," +
            "\"rows\":[{\"date\":\"1403/07/15\",\"amount\":5}]}]}",
            "db2207 jalali spec parses");
        if (spec != null)
        {
            var plan = DatabaseCompiler.Compile(spec);
            var args = StageLookup.ValidationItem(plan, spec,
                "sales", "date");
            Check(args != null &&
                  (string)args["alertStyle"] == "warning" &&
                  ((string)args["formula"]).Length <= 255 &&
                  ((string)args["errorMessage"]).Contains("رقم فارسی"),
                "db2207 jalali: warning alert, Persian digits accepted");
            Check(plan.Stages.Any(s => (s.Id == "db-jalali-sales-date" ||
                      s.Id.StartsWith("db-jalali-batch-")) &&
                      (string)s.Args["capability"] ==
                          "conditional.formula"),
                "db2207 jalali: invalid-highlight stage emitted");
        }

        // Direct capability guards: >255 custom formula and inline
        // list refuse at preview instead of throwing inside COM.
        string longFormula = "=AND(" + string.Join(",",
            Enumerable.Repeat("$A5>0", 60)) + ")";
        Check(Throws(() => ExcelCapabilityPlan.Validate(
                "validation.custom_formula",
                JObject.Parse("{\"sheet\":\"S\",\"address\":\"A5:A9\"," +
                    "\"formula\":\"" + longFormula + "\"}"))),
            "db2207 validation: custom formula >255 refused at preview");
        Check(!Throws(() => ExcelCapabilityPlan.Validate(
                "validation.custom_formula",
                JObject.Parse("{\"sheet\":\"S\",\"address\":\"A5:A9\"," +
                    "\"formula\":\"=$A5>0\",\"alertStyle\":\"warning\"}"))),
            "db2207 validation: short formula + warning style accepted");
        Check(Throws(() => ExcelCapabilityPlan.Validate(
                "validation.custom_formula",
                JObject.Parse("{\"sheet\":\"S\",\"address\":\"A5:A9\"," +
                    "\"formula\":\"=$A5>0\",\"alertStyle\":\"bogus\"}"))),
            "db2207 validation: bogus alertStyle refused");
        Check(Throws(() => OfficeWriteSafety.ValidateValidationListSource(
                string.Join(",", Enumerable.Repeat("گزینه", 80)))) &&
              !Throws(() => OfficeWriteSafety.ValidateValidationListSource(
                  "=Lists!$A$2:$A$200")),
            "db2207 validation: inline list >255 refused, range ok");
    }

    private static void LeaveMismatch()
    {
        // Ordinal arithmetic pinned: year lengths for every year.
        bool ok = true;
        for (int y = 1200; y < 1600; y++)
        {
            int length = Ordinal(y + 1, 1, 1) - Ordinal(y, 1, 1);
            if (length != (JalaliCalendar.IsLeapYear(y) ? 366 : 365))
                ok = false;
        }
        Check(ok && Ordinal(1403, 7, 5) - Ordinal(1403, 7, 1) + 1 == 5 &&
              Ordinal(1404, 1, 1) - Ordinal(1403, 12, 30) + 1 == 2 &&
              Ordinal(1405, 1, 1) - Ordinal(1404, 12, 29) + 1 == 2,
            "db2207 leave: ordinal spans exact incl. leap حوت");
        for (int digitSet = 0; digitSet < 3; digitSet++)
        {
            string rule = FormulaCatalog.LeaveDaysMismatchRule(
                "B", "C", "D", 5, digitSet);
            Check(rule.Length <= 8192 &&
                  rule.Contains("ISNUMBER($D5)"),
                "db2207 leave: mismatch rule digitSet " + digitSet +
                " fits CF cap (" + rule.Length + ")");
        }
        var spec = Parse(
            "{\"title\":\"دفتر\",\"language\":\"fa\",\"compose\":" +
            "[\"gov_employee\",\"leave\"]}",
            "db2207 leave compose parses");
        if (spec != null)
        {
            var plan = DatabaseCompiler.Compile(spec);
            Check(plan.Stages.Count(s =>
                      s.Id.StartsWith("db-leave-")) == 3,
                "db2207 leave: ascii/fa/ar mismatch stages emitted");
        }
    }

    private static int Ordinal(int y, int m, int d)
    {
        int[] residues = { 1, 5, 9, 13, 17, 22, 26, 30 };
        int leaps = (y - 1) / 33 * 8 +
            residues.Count(r => r <= (y - 1) % 33) -
            (y > 1502 ? 1 : 0) - (y > 1535 ? 1 : 0) +
            (y > 1503 ? 1 : 0) + (y > 1536 ? 1 : 0);
        int[] monthOffset =
            { 0, 31, 62, 93, 124, 155, 186, 216, 246, 276, 306, 336 };
        return 365 * (y - 1) + leaps + monthOffset[m - 1] + d;
    }

    private static void UnitHelperTotals()
    {
        var spec = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"compose\":" +
            "[\"product\",\"sale\",\"purchase\",\"inventory\",\"delivery\"]}",
            "db2207 unit-helper compose parses");
        if (spec == null) return;
        foreach (string key in new[] { "sale", "purchase", "inventory",
                                       "delivery" })
        {
            var entity = spec.Entities.FirstOrDefault(
                e => e.Primitive == key);
            var unit = entity == null ? null : entity.Field("unit");
            Check(unit != null && unit.AutoFromEntity != null &&
                  AccountingSemantics.UnitField(entity) == unit,
                "db2207 unit: " + key + " helper pulls product unit");
        }
        var sale = spec.Entities.First(e => e.Primitive == "sale");
        Check(spec.Summary.Metrics.Any(m =>
                  m.Entity == sale.Key && m.Aggregate == "sumif" &&
                  m.Field == "unit" && m.SumField == "qty") &&
              !spec.Summary.Metrics.Any(m =>
                  m.Entity == sale.Key && m.Aggregate == "sum" &&
                  m.Field == "qty"),
            "db2207 unit: sale qty summary splits per unit");
        // Five-digit composition still compiles inside the stage
        // cap (summary metrics trimmed, design tiers shed).
        var bigPlan = DatabaseCompiler.Compile(spec);
        Check(bigPlan.Stages.Count <=
                  DatabaseCompiler.MaxCompiledStages &&
              bigPlan.Stages.Any(s => s.Id == "db-summary"),
            "db2207 unit: five-digit compose compiles (" +
            bigPlan.Stages.Count + " stages)");
        var small = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"compose\":" +
            "[\"product\",\"sale\"]}",
            "db2207 unit small compose parses");
        if (small == null) return;
        var plan = DatabaseCompiler.Compile(small);
        string stages = string.Join("\n",
            plan.Stages.Select(s => s.Id + " " + s.Args));
        Check(stages.Contains("مجموع دانه") &&
              plan.Stages.Any(s => s.Id.Contains("ds-totals") &&
                  s.Args.ToString().Contains("SUMIFS")),
            "db2207 unit: totals rows split per unit");
        // Totals postcondition expected value resolves the helper:
        // sample sale qty 2 of a دانه product, not 0.
        var totals = plan.Stages.Where(s =>
            s.Id.Contains("ds-totals") &&
            s.Args["cells"] is JArray &&
            ((JArray)s.Args["cells"]).OfType<JObject>()
                .Any(c => (string)c["field"] == "qty" &&
                    c["formula"] != null)).ToList();
        Check(totals.Any(s => s.Checks != null &&
                  s.Checks.ToString().Contains("\"value\": 2")),
            "db2207 unit: per-unit expected total resolves lookup");
        // Lone sale digit: helper removed, still builds.
        var lone = Parse(
            "{\"title\":\"t\",\"language\":\"fa\",\"compose\":[\"sale\"]}",
            "db2207 lone sale parses");
        if (lone != null)
            Check(lone.Entities.Where(e => e.Primitive != "product")
                      .All(e => e.Field("unit") == null ||
                      e.Field("unit").AutoFromEntity != null),
                "db2207 unit: helper downgrades without product (" +
                string.Join(",", lone.Entities.Select(e => e.Key + ":" +
                    (e.Field("unit") == null ? "none"
                        : e.Field("unit").AutoFromEntity ?? "unresolved"))) +
                ")");
    }

    private static void ImeiResale()
    {
        List<string> errors;
        var spec = DatabaseTemplates.Load("mobile_shop",
            new JObject { ["organization"] = "نمونه" }, out errors);
        Check(spec != null, "db2207 mobile template loads");
        if (spec == null) return;
        var price = spec.Entity("sales").Field("price");
        Check(price.SnapshotFromMatchField == "imei",
            "db2207 imei: price snapshot matches device, not model");
        var plan = DatabaseCompiler.Compile(spec);
        var salesUniq = plan.Stages.FirstOrDefault(
            s => s.Id == "db-uniq-sales-imei" ||
                 s.Id.StartsWith("db-uniq-batch-"));
        string formula = salesUniq == null ? ""
            : salesUniq.Args.ToString();
        Check((formula.Contains("COUNTIFS(") || formula.Contains("SUMPRODUCT(")) &&
              formula.Contains("برگشتی") && formula.Contains("لغو"),
            "db2207 imei: active-duplicate sale highlight, returns exempt");
        // Sample resale rejected; resale after return accepted.
        string head =
            "{\"title\":\"t\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"phones\",\"sheet\":\"موبایل‌ها\",\"title\":\"موبایل‌ها\",\"fields\":[" +
            "{\"key\":\"imei\",\"label\":\"IMEI\",\"type\":\"text\",\"required\":true}]," +
            "\"rows\":[{\"imei\":\"111\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"imei\",\"label\":\"IMEI\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"phones\",\"field\":\"imei\"}}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\",\"choices\":[\"تکمیل\",\"برگشتی\",\"لغو\"]}],\"rows\":[";
        List<string> errs;
        var dup = DatabaseSpecParser.Parse(head +
            "{\"imei\":\"111\",\"status\":\"تکمیل\"}," +
            "{\"imei\":\"111\",\"status\":\"تکمیل\"}]}]}", out errs);
        Check(dup == null &&
              string.Join("; ", errs).Contains("second time"),
            "db2207 imei: sample double-sale rejected");
        var resale = DatabaseSpecParser.Parse(head +
            "{\"imei\":\"111\",\"status\":\"برگشتی\"}," +
            "{\"imei\":\"111\",\"status\":\"تکمیل\"}]}]}", out errs);
        Check(resale != null,
            "db2207 imei: resale after return accepted (" +
            string.Join("; ", errs) + ")");
    }

    private static void DropdownCanonical()
    {
        var entries = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("کابل", "KBL"),
            new KeyValuePair<string, string>("هرات", "HEA"),
            new KeyValuePair<string, string>("KBL", "X")
        };
        Check(WordLane.ResolveDropdownEntryText(entries, "KBL") == "KBL" &&
              WordLane.ResolveDropdownEntryText(entries, "HEA") == "هرات" &&
              WordLane.ResolveDropdownEntryText(entries, "هرات") == "هرات" &&
              WordLane.ResolveDropdownEntryText(entries, "nope") == null,
            "db2207 dropdown: Value resolves to Text, Text wins ties");
        string root = RepoRoot();
        Check(root != null, "db2207 repo root found");
        if (root == null) return;
        string lane = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs"
                .Replace('/', Path.DirectorySeparatorChar)));
        Check(lane.Contains("ResolveDropdownEntryText") &&
              lane.Contains("string text = ValidateContentControlText"),
            "db2207 dropdown: apply writes canonical text");
    }

    private static void IrreversibleGuards()
    {
        foreach (string id in new[] { "bookmark.add", "comment.delete_one",
                                      "footnote.delete", "endnote.delete" })
            Check(AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                    ToolNames.ExecuteOfficeCapability,
                    "{\"capability\":\"" + id + "\",\"args\":{}}"),
                "db2207 risk: Edit confirms " + id);
        string root = RepoRoot();
        if (root == null) return;
        Func<string, string> read = rel => File.ReadAllText(Path.Combine(
            root, rel.Replace('/', Path.DirectorySeparatorChar)));
        string engine = read(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(engine.Contains("cannot be journal-reverted") &&
              engine.Contains("animation.clear requires an explicit slide") &&
              engine.Contains("ValidateBookmarkName") &&
              engine.Contains("bookmark.delete read-back"),
            "db2207 irreversible: preview disclosure + bookmark guards");
        string ext = read(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        int commentPre = ext.IndexOf(
            "if(doc.Comments.Count>10000)", StringComparison.Ordinal);
        int commentLoop = ext.IndexOf(
            "while(doc.Comments.Count>0)", StringComparison.Ordinal);
        int animPre = ext.IndexOf(
            "if(seq.Count>10000)", StringComparison.Ordinal);
        int animLoop = ext.IndexOf(
            "while(seq.Count>0)", StringComparison.Ordinal);
        Check(commentPre >= 0 && commentPre < commentLoop &&
              animPre >= 0 && animPre < animLoop &&
              ext.Contains("sel.Rows.Count!=1") &&
              ext.Contains("last row") &&
              ext.Contains("table.delete_row requires an explicit row"),
            "db2207 irreversible: pre-count refusal + table guards");
        // Kind 13 WordBookmark: guarded snapshot stays reversible
        // after a partial failure; unguarded becomes evidence only.
        var guarded = new JournalSnapshot
        {
            Kind = JournalRevertKind.WordBookmark,
            BookmarkName = "Chapter1", WordStart = 10, WordEnd = 25,
            WordGuardHash = "abc", WordGuardLength = 100
        };
        var unguarded = new JournalSnapshot
        {
            Kind = JournalRevertKind.WordBookmark,
            BookmarkName = "Chapter1", WordStart = 10, WordEnd = 25
        };
        Check(!guarded.ForPartialFailure().Truncated &&
              guarded.ForPartialFailure().BookmarkName == "Chapter1" &&
              guarded.ForPartialFailure().WordEnd == 25 &&
              unguarded.ForPartialFailure().Truncated,
            "db2207 journal: kind13 bookmark partial-failure guard");
        string wordAdapter = read(
            "src/OMNIX.Core/Context/WordHostAdapter.cs");
        Check(wordAdapter.Contains("JournalRevertKind.WordBookmark") &&
              wordAdapter.Contains("TryRevertBookmark") &&
              wordAdapter.Contains("doc.Bookmarks.Add(snapshot.BookmarkName"),
            "db2207 journal: kind13 capture + revert wired");
        string excel = read(
            "src/OMNIX.Core/Context/OfficeCapabilityExcel.cs");
        Check(excel.Contains("xlValidAlertWarning") &&
              excel.Contains("\"alertStyle\""),
            "db2207 validation: warning alert style applied in COM");
    }

    private static void PptTemplateAndGuards()
    {
        // Mistyped/conflicting template options were silently
        // ignored (canned title, rtl dropped, name+slides).
        // OfficePlaybooks/OfficeCapabilityMedia are not compiled
        // into this harness (COM), so these are source contracts.
        string playbooks = Source("src", "OMNIX.Core", "Agent",
            "OfficePlaybooks.cs");
        Check(playbooks.Contains("unknown template option") &&
              playbooks.Contains("not both"),
            "bughunt-db2207: template options whitelist+conflicts");
        string media = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityMedia.cs");
        Check(media.Contains("categories must be text labels"),
            "bughunt-db2207: chart object category refused");
        // Revert gate: decided/host-mismatched/keyless entries
        // must refuse in the adapter, not only in the bubble.
        var entry = new JournalEntry
        {
            Host = "PowerPoint",
            DocumentKey = JournalEntry.DocumentKeyFor(
                @"C:\Docs\Deck.pptx"),
            State = JournalState.PendingReview,
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.PowerPointNewSlide,
                SlideId = 257, PptCreatedContentHash = "abc" // db0507
            }
        };
        Check(entry.CanRevert("PowerPoint"),
            "bughunt-db2207: pending PPT entry can revert");
        entry.State = JournalState.Accepted;
        Check(!entry.CanRevert("PowerPoint"),
            "bughunt-db2207: accepted entry cannot revert");
        entry.State = JournalState.PendingReview;
        Check(!entry.CanRevert("Word"),
            "bughunt-db2207: host-mismatched entry cannot revert");
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        Check(ppt.Contains("CanRevert"),
            "bughunt-db2207: PPT TryRevertChange checks CanRevert");
        Check(ppt.Contains("before.HorzBanding < 0"),
            "bughunt-db2207: partial table stamp truncates snapshot");
    }

    private static void DocumentCompilerKeys()
    {
        // Mistyped content keys silently dropped title/body/notes.
        Check(ThrowsArg(() => DocumentCompiler.CompileDeck(
                JArray.Parse("[{\"titel\":\"x\",\"body\":\"y\"}]"), 1)),
            "bughunt-db2207: slide titel typo refused");
        Check(ThrowsArg(() => DocumentCompiler.CompileDeck(
                JArray.Parse("[{\"title\":\"x\",\"note\":\"n\"}]"), 1)),
            "bughunt-db2207: slide note typo refused");
        Check(ThrowsArg(() => DocumentCompiler.CompileWordSections(
                "گزارش",
                JArray.Parse("[{\"heading\":\"h\",\"bodi\":\"b\"}]"),
                true)),
            "bughunt-db2207: section bodi typo refused");
        Check(ThrowsArg(() => DocumentCompiler.CompileWordParagraphs(
                JArray.Parse("[{\"text\":\"t\",\"rol\":\"body\"}]"),
                true)),
            "bughunt-db2207: paragraph rol typo refused");
    }

    private static bool ThrowsArg(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
        catch (InvalidOperationException) { return true; }
    }

    private static string Source(params string[] parts)
    {
        string cwd = System.IO.Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            string path = cwd;
            foreach (string part in parts)
                path = System.IO.Path.Combine(path, part);
            if (System.IO.File.Exists(path))
                return System.IO.File.ReadAllText(path);
            cwd = System.IO.Directory.GetParent(cwd) == null
                ? null : System.IO.Directory.GetParent(cwd).FullName;
        }
        return "";
    }

    private static void WordJournalIdentity()
    {
        // Unsaved doc FullName is the bare name (Document1): keying
        // the persistent journal on it let a later, different
        // Document1 match and revert into the wrong document.
        Check(JournalEntry.DocumentKeyFor("Document1") == null,
            "bughunt-db2207: bare unsaved name has no journal key");
        Check(JournalEntry.DocumentKeyFor(@"C:\Docs\Letter.docx") != null,
            "bughunt-db2207: saved path keeps journal key");
        var entry = new JournalEntry
        {
            DocumentKey = JournalEntry.DocumentKeyFor(
                @"C:\Docs\Letter.docx")
        };
        Check(!entry.MatchesDocument("Document1"),
            "bughunt-db2207: unsaved active doc never matches journal");
        Check(entry.MatchesDocument(@"c:\docs\letter.docx"),
            "bughunt-db2207: saved doc still matches journal");
        // Session pin (preview->apply) may use the bare name: names
        // are unique inside one Office session.
        Check(JournalEntry.SessionPinKeyFor("Document1") != null &&
              JournalEntry.SessionPinKeyFor("Document1") !=
              JournalEntry.SessionPinKeyFor("Document2"),
            "bughunt-db2207: session pin distinguishes unsaved docs");
    }

    private static void WordGuardFailClosed()
    {
        var revision = new WordRevisionInfo
        {
            Index = 2, Type = "insert", Author = "Ali",
            DateText = "2026-12-24 10:00:00", Start = 5, End = 10,
            Story = "main", StoryType = 1, Text = "hello"
        };
        string key = WordReview.RevisionKey(revision);
        Check(!WordReview.MatchesKey(revision, null) &&
              !WordReview.MatchesKey(revision, "  "),
            "bughunt-db2207: absent revision key fails closed");
        Check(WordReview.MatchesKey(revision, key),
            "bughunt-db2207: exact revision key still matches");
        // Format revisions: bold vs italic, same author/range/text.
        var bold = new WordRevisionInfo
        {
            Index = 2, Type = "property", Author = "Ali",
            DateText = revision.DateText, Start = 5, End = 10,
            Story = "main", StoryType = 1, Text = "hello",
            FormatDescription = "Bold"
        };
        var italic = new WordRevisionInfo
        {
            Index = 2, Type = "property", Author = "Ali",
            DateText = revision.DateText, Start = 5, End = 10,
            Story = "main", StoryType = 1, Text = "hello",
            FormatDescription = "Italic"
        };
        Check(WordReview.RevisionKey(bold) !=
              WordReview.RevisionKey(italic),
            "bughunt-db2207: format description separates revision keys");
        // Unmapped story must not collapse onto main.
        var unmapped = new WordRevisionInfo
        {
            Index = 2, Type = "insert", Author = "Ali",
            DateText = revision.DateText, Start = 5, End = 10,
            Story = null, StoryType = 99, Text = "hello"
        };
        Check(WordReview.RevisionKey(unmapped) != key,
            "bughunt-db2207: unmapped story does not collapse to main");
        // Degraded re-read (COM failures left type-?/empty) must
        // never match, even its own key.
        var degraded = new WordRevisionInfo
        { Index = 1, Type = "type-?", Start = 0, End = 0, Text = "" };
        Check(!WordReview.MatchesKey(degraded,
                WordReview.RevisionKey(degraded)),
            "bughunt-db2207: degraded revision read fails closed");
        // Comment/revision guards: no expected value = no guard.
        Check(ThrowsArg(() => WordLane.CheckCommentGuard(
                new JObject(), "Ali", "a note")),
            "bughunt-db2207: comment guard without expected refuses");
        Check(ThrowsArg(() => WordLane.CheckRevisionGuard(
                new JObject(), revision)),
            "bughunt-db2207: revision guard without expected refuses");
    }

    private static void WordTemplateParamKeys()
    {
        // Mistyped keys silently produced a Persian letter with
        // placeholders / dropped owner+due.
        Check(ThrowsArg(() => WordLane.PlanLetter(JObject.Parse(
                "{\"lang\":\"en\",\"subject\":\"x\"," +
                "\"body\":\"y\"}"))),
            "bughunt-db2207: letter lang typo refused");
        Check(ThrowsArg(() => WordLane.PlanLetter(JObject.Parse(
                "{\"subject\":\"x\",\"body\":\"y\"," +
                "\"organisation\":\"Ministry\"}"))),
            "bughunt-db2207: letter organisation typo refused");
        Check(ThrowsArg(() => WordLane.PlanMinutes(JObject.Parse(
                "{\"agenda\":[\"a\"],\"attendee\":[\"Ali\"]}"))),
            "bughunt-db2207: minutes attendee typo refused");
        Check(ThrowsArg(() => WordLane.PlanMinutes(JObject.Parse(
                "{\"decisions\":[{\"text\":\"t\"," +
                "\"ownr\":\"Ali\"}]}"))),
            "bughunt-db2207: decision ownr typo refused");
    }

    private static void WordSourceContracts()
    {
        string writer = Source("src", "OMNIX.Core", "Tools",
            "WordParagraphWriter.cs");
        Check(writer.Contains("InlineShapes") &&
              writer.Contains("Endnotes") &&
              writer.Contains("Comments") &&
              writer.Contains("Footnotes"),
            "bughunt-db2207: paragraph.write refuses embedded objects");
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        Check(!engine.Contains("(int)args[\"paragraph\"]"),
            "bughunt-db2207: paragraph preview uses ParagraphIndex");
        Check(engine.Contains("MatchAlefHamza") &&
              engine.Contains("MatchDiacritics") &&
              engine.Contains("MatchKashida") &&
              engine.Contains("IgnoreSpace") &&
              engine.Contains("IgnorePunct"),
            "bughunt-db2207: find/replace resets Arabic match options");
        Check(engine.Contains("MaxReplaceChars"),
            "bughunt-db2207: replace length capped at Word limit");
        Check(engine.Contains("_expectedCount"),
            "bughunt-db2207: accept/reject-all pins revision count");
        Check(engine.Contains("FormatDescription") &&
              engine.Contains("HH:mm:ss"),
            "bughunt-db2207: revision reader captures format+seconds");
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        Check(!ppt.Contains("snapshot.AfterText != null &&"),
            "bughunt-db2207: PPT revert refuses missing after-text guard");
        Check(ppt.Contains("snapshot.SlideId == 0"),
            "bughunt-db2207: PPT new-slide revert requires stable id");
        string executor = Source("src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");
        Check(executor.Contains("NOT journalled") ||
              executor.Contains("not journalled"),
            "bughunt-db2207: journal save failure surfaced in result");
    }

    private static void EscapedCriteriaCap()
    {
        // Metric criteria cap is 200 chars, but escaping doubles
        // wildcard chars: 200 asterisks escape to 401, past Excel's
        // 255 criteria limit — Compile threw instead of a repair
        // hint at validation time.
        string stars = new string('*', 200);
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"دکان\",\"entities\":[{\"key\":\"a\"," +
            "\"sheet\":\"الف\",\"title\":\"الف\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"note\",\"label\":\"یادداشت\",\"type\":\"text\"}]}]," +
            "\"summary\":{\"metrics\":[{\"label\":\"تعداد\"," +
            "\"entity\":\"a\",\"field\":\"note\",\"criteria\":\"" +
            stars + "\",\"aggregate\":\"countif\"}]}}",
            out errors);
        Check(spec != null,
            "bughunt-db2207: over-escaped metric criteria twin",
            string.Join("; ", errors));
    }

    private static void TwinTypeAndEscapedLength()
    {
        // SUMIFS/COUNTIF criteria are type-loose both ways: a NUMERIC
        // key cell (code 123, a date serial, TRUE) as criteria also
        // matches TEXT "123"/"TRUE" rows, while the code mirror
        // (KeyEquals) is type-sensitive — stock merged two distinct
        // codes and the unique guard flagged false duplicates. And
        // the LEN>240 twin trigger ignored escaping: a 200-char key
        // of asterisks escapes to 401 chars, past Excel's 255
        // criteria limit, so SUMIFS #VALUE! was swallowed blank.
        var spec = Parse(
            "{\"title\":\"دفتر نقدی\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"cash_book\",\"sheet\":\"دفتر نقدی\",\"title\":\"دفتر نقدی\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"account\",\"label\":\"صندوق\",\"type\":\"text\",\"unique\":true}," +
            "{\"key\":\"received\",\"label\":\"دریافت (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"balance\",\"label\":\"مانده نقدی (افغانی)\",\"type\":\"formula\"," +
            "\"aggregate\":{\"selfMatchField\":\"account\",\"terms\":[" +
            "{\"entity\":\"cash_book\",\"matchField\":\"account\",\"valueField\":\"received\",\"sign\":1}]}}]," +
            "\"rows\":[{\"account\":\"صندوق اصلی\",\"received\":7000}]}]}",
            "bughunt-db2207: cash book parses");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        string formula = StageLookup.CellFormula(plan, "balance", "db-aggregate-") ?? "";
        Check(formula.Contains("ISNUMBER($B5)") &&
              formula.Contains("ISLOGICAL($B5)"),
            "bughunt-db2207: numeric/bool key takes exact SUMPRODUCT twin",
            formula);
        Check(formula.Contains("SUBSTITUTE($B5,\"*\",\"\")") &&
              formula.Contains("SUBSTITUTE($B5,\"?\",\"\")") &&
              formula.Contains("SUBSTITUTE($B5,\"~\",\"\")"),
            "bughunt-db2207: escaped criteria length triggers twin",
            formula);
        var unique = plan.Stages.Where(
            s => s.Id.Contains("ds-unique")).ToList();
        string args = string.Join(" ", unique.Select(
            s => s.Args.ToString(Newtonsoft.Json.Formatting.None)));
        Check(args.Contains("SUMPRODUCT(--((") &&
              !args.Contains("COUNTIF("),
            "bughunt-db2207: unique guard twin covers type/escaped length",
            args);
    }

    private static string MoneySpec(string currencyChoices, string rows)
    {
        return "{\"title\":\"فروشگاه\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\",\"choices\":[" +
            currencyChoices + "]}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\",\"total\":true}]," +
            "\"rows\":[" + rows + "]}]}";
    }

    private static void CurrencyUnitSynonymTotals()
    {
        // Choices افغانی/AFN/دالر: the dimension split made one
        // metric per SPELLING, so the افغانی total silently missed
        // AFN rows (partial total). Synonym spellings must collapse
        // to one choice and sample rows remap to the kept spelling.
        var spec = Parse(MoneySpec("\"افغانی\",\"AFN\",\"دالر\"",
            "{\"currency\":\"AFN\",\"amount\":100}," +
            "{\"currency\":\"افغانی\",\"amount\":50}," +
            "{\"currency\":\"دالر\",\"amount\":10}"),
            "bughunt-db2207: synonym currency spec parses");
        if (spec != null)
        {
            var field = spec.Entity("sales").Field("currency");
            Check(field.Choices.Count == 2 &&
                  field.Choices.Contains("افغانی") &&
                  field.Choices.Contains("دالر"),
                "bughunt-db2207: AFN synonym choice collapsed",
                string.Join(",", field.Choices));
            Check(spec.Entity("sales").Rows.All(r =>
                    (string)r["currency"] != "AFN"),
                "bughunt-db2207: AFN sample rows remapped to افغانی");
            var metrics = spec.Summary.Metrics.Where(m =>
                m.Entity == "sales" && m.SumField == "amount").ToList();
            Check(metrics.Count(m => m.Criteria == "افغانی") == 1 &&
                  !metrics.Any(m => m.Criteria == "AFN"),
                "bughunt-db2207: one افغانی total, no AFN partial",
                string.Join(",", metrics.Select(m => m.Criteria)));
        }
        // تومان and ریال are NOT synonyms (1 تومان = 10 ریال):
        // collapsing them summed two denominations in one total.
        spec = Parse(MoneySpec("\"تومان\",\"ریال\"",
            "{\"currency\":\"تومان\",\"amount\":100}," +
            "{\"currency\":\"ریال\",\"amount\":1000}"),
            "bughunt-db2207: toman/rial spec parses");
        if (spec != null)
        {
            var metrics = spec.Summary.Metrics.Where(m =>
                m.Entity == "sales" && m.SumField == "amount").ToList();
            Check(metrics.Any(m => m.Criteria == "تومان") &&
                  metrics.Any(m => m.Criteria == "ریال"),
                "bughunt-db2207: تومان/ریال split, never one sum",
                string.Join(",", metrics.Select(m =>
                    m.Aggregate + ":" + m.Criteria)));
        }
        // Unit synonyms beside another unit: کیلو/kg/کارتن split
        // the کیلو quantity total per spelling the same way.
        spec = Parse(
            "{\"title\":\"گدام\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\"," +
            "\"choices\":[\"کیلو\",\"kg\",\"کارتن\"]}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\",\"total\":true}]," +
            "\"rows\":[{\"unit\":\"kg\",\"qty\":5},{\"unit\":\"کیلو\",\"qty\":7}," +
            "{\"unit\":\"کارتن\",\"qty\":2}]}]}",
            "bughunt-db2207: synonym unit spec parses");
        if (spec != null)
        {
            var field = spec.Entity("goods").Field("unit");
            Check(field.Choices.Count == 2 &&
                  spec.Entity("goods").Rows.All(r =>
                      (string)r["unit"] != "kg"),
                "bughunt-db2207: kg synonym collapsed and rows remapped",
                string.Join(",", field.Choices));
        }
        // Payment kinds naming one currency are NOT synonyms:
        // نقد افغانی / قرضی افغانی must stay distinct choices.
        spec = Parse(MoneySpec("\"نقد افغانی\",\"قرضی افغانی\",\"دالر\"",
            "{\"currency\":\"نقد افغانی\",\"amount\":100}"),
            "bughunt-db2207: payment-kind spec parses");
        if (spec != null)
            Check(spec.Entity("sales").Field("currency").Choices.Count == 3,
                "bughunt-db2207: نقد/قرضی افغانی stay distinct");
    }

    private static void UnknownSpecKeys()
    {
        // A mistyped key was silently ignored: "totla" lost the
        // total, "capactiy" lost the capacity, "choice" lost the
        // drop-down (لغو rows then entered totals). Unknown keys at
        // every level must be a repair hint naming the key.
        string[] badSpecs =
        {
            // root typo
            "{\"title\":\"دکان\",\"capactiy\":500,\"entities\":[{\"key\":\"a\",\"sheet\":\"الف\",\"title\":\"الف\",\"fields\":[{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}]}]}",
            // entity typo
            "{\"title\":\"دکان\",\"entities\":[{\"key\":\"a\",\"sheet\":\"الف\",\"title\":\"الف\",\"rowz\":[],\"fields\":[{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}]}]}",
            // field typo (total)
            "{\"title\":\"دکان\",\"entities\":[{\"key\":\"a\",\"sheet\":\"الف\",\"title\":\"الف\",\"fields\":[{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"},{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\",\"totla\":true}]}]}",
            // field typo (choices singular)
            "{\"title\":\"دکان\",\"entities\":[{\"key\":\"a\",\"sheet\":\"الف\",\"title\":\"الف\",\"fields\":[{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"},{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\",\"choice\":[\"تکمیل\",\"لغو\"]}]}]}",
            // metric typo
            "{\"title\":\"دکان\",\"entities\":[{\"key\":\"a\",\"sheet\":\"الف\",\"title\":\"الف\",\"fields\":[{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}]}],\"summary\":{\"metrics\":[{\"label\":\"تعداد\",\"entity\":\"a\",\"aggregate\":\"count\",\"critera\":\"x\"}]}}",
            // aggregate term typo
            "{\"title\":\"دکان\",\"entities\":[{\"key\":\"a\",\"sheet\":\"الف\",\"title\":\"الف\",\"fields\":[{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"},{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"},{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"formula\",\"aggregate\":{\"selfMatchField\":\"name\",\"terms\":[{\"entity\":\"a\",\"matchField\":\"name\",\"valuefield\":\"qty\",\"sign\":-1}]}}]}]}",
        };
        foreach (string json in badSpecs)
        {
            List<string> errors;
            var spec = DatabaseSpecParser.Parse(json, out errors);
            Check(spec == null && errors.Any(e =>
                    e.Contains("unknown key")),
                "bughunt-db2207: unknown spec key refused",
                string.Join("; ", errors));
        }
        // The full known vocabulary still parses (no false refusals).
        var ok = Parse(
            "{\"kind\":\"custom\",\"title\":\"دکان\",\"language\":\"fa\",\"rtl\":true," +
            "\"capacity\":200,\"sampleData\":true,\"entities\":[{\"key\":\"a\"," +
            "\"sheet\":\"الف\",\"title\":\"الف\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\",\"required\":true," +
            "\"choices\":[\"تکمیل\",\"لغو\"]}],\"rows\":[{\"status\":\"تکمیل\"}]}]," +
            "\"summary\":{\"sheet\":\"گزارش\",\"title\":\"خلاصه\",\"metrics\":[" +
            "{\"label\":\"تعداد\",\"entity\":\"a\",\"aggregate\":\"count\"}]}}",
            "bughunt-db2207: known keys still parse");
        Check(ok != null, "bughunt-db2207: known-key spec non-null");
    }

    private static void GluedForbiddenWords()
    {
        // Glued compounds (no space/ZWNJ) escaped the forbidden-term
        // guard: بنزینفروشی, پمپبنزین, خودروسازی, مغازهدار shipped
        // Iranian terms in Dari output.
        string replacement;
        Check(AfghanIntent.ForbiddenTermIn("دیتابیس بنزینفروشی",
                out replacement) != null,
            "bughunt-db2207: glued بنزینفروشی flagged");
        Check(AfghanIntent.ForbiddenTermIn("پمپبنزین شهر",
                out replacement) != null,
            "bughunt-db2207: glued پمپبنزین flagged");
        Check(AfghanIntent.ForbiddenTermIn("خودروسازی",
                out replacement) == "خودرو",
            "bughunt-db2207: خودروسازی flagged");
        Check(AfghanIntent.ForbiddenTermIn("مغازهدار",
                out replacement) == "مغازه",
            "bughunt-db2207: مغازهدار flagged");
        Check(AfghanIntent.ForbiddenTermIn("دانشگاهیان",
                out replacement) == "دانشگاه",
            "bughunt-db2207: دانشگاهیان flagged");
        // Correct Dari stays unflagged.
        Check(AfghanIntent.ForbiddenTermIn("دیتابیس رستورانت و دکان",
                out replacement) == null,
            "bughunt-db2207: رستورانت/دکان still clean");
        Check(AfghanIntent.ForbiddenTermIn("تانگ تیل و موتر",
                out replacement) == null,
            "bughunt-db2207: تانگ تیل/موتر still clean");
    }

    private static void PhoneFoldStorage()
    {
        // IsPhone accepts Persian digits / +93 / 0093 / separators,
        // but the sample row was stored verbatim: the same customer
        // as ۰۷۰۰۱۲۳۴۵۶ and +93 700 123 456 never matched in lookup
        // or the unique guard. Stored form must be canonical local.
        Check(AfghanReference.CanonicalPhone("۰۷۰۰۱۲۳۴۵۶") == "0700123456",
            "bughunt-db2207: Persian-digit phone canonicalized");
        Check(AfghanReference.CanonicalPhone("+93 700 123 456") == "0700123456",
            "bughunt-db2207: +93 phone canonicalized to local");
        Check(AfghanReference.CanonicalPhone("0093700123456") == "0700123456",
            "bughunt-db2207: 0093 phone canonicalized to local");
        Check(AfghanReference.CanonicalPhone("700123456") == "0700123456",
            "bughunt-db2207: bare 7xx phone canonicalized to local");
        Check(AfghanReference.CanonicalPhone("12345") == null,
            "bughunt-db2207: non-phone canonicalizes to null");
        var spec = Parse(
            "{\"title\":\"مشتریان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"customers\",\"sheet\":\"مشتریان\",\"title\":\"مشتریان\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"phone\",\"label\":\"شماره تماس\",\"type\":\"phone\"}]," +
            "\"rows\":[{\"name\":\"احمد\",\"phone\":\"+93 700 123 456\"}," +
            "{\"name\":\"محمود\",\"phone\":\"۰۷۹۹۱۲۳۴۵۶\"}]}]}",
            "bughunt-db2207: phone spec parses");
        if (spec != null)
        {
            var rows = spec.Entity("customers").Rows;
            Check((string)rows[0]["phone"] == "0700 123 456" &&
                  (string)rows[1]["phone"] == "0799 123 456",
                "bughunt-db2207: stored sample phones canonical",
                rows[0]["phone"] + "/" + rows[1]["phone"]);
        }
        // Arabic-keyboard choice spelling (ك/ي) is the same choice:
        // validation rejected it / stored a non-dropdown spelling.
        spec = Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"city\",\"label\":\"شهر\",\"type\":\"choice\"," +
            "\"choices\":[\"کابل\",\"هرات\"]}]," +
            "\"rows\":[{\"city\":\"كابل\"}]}]}",
            "bughunt-db2207: Arabic-fold choice row parses");
        if (spec != null)
            Check((string)spec.Entity("sales").Rows[0]["city"] == "کابل",
                "bughunt-db2207: choice row stored in dropdown spelling");
    }

    private static void TemplateParamKeys()
    {
        // Mistyped template parameters were silently dropped:
        // "organzation" lost the org name, "sampledata" kept sample
        // rows the model asked to omit.
        List<string> errors;
        var spec = DatabaseTemplates.Load("shop",
            new JObject { ["organzation"] = "دکان نور" }, out errors);
        Check(spec == null && errors.Any(e => e.Contains("organzation")),
            "bughunt-db2207: mistyped organization param refused",
            string.Join("; ", errors));
        spec = DatabaseTemplates.Load("shop",
            new JObject { ["template"] = "shop", ["sampledata"] = false },
            out errors);
        Check(spec == null && errors.Any(e => e.Contains("sampledata")),
            "bughunt-db2207: mistyped sampleData param refused",
            string.Join("; ", errors));
        spec = DatabaseTemplates.Load("shop",
            new JObject
            {
                ["template"] = "shop",
                ["organization"] = "دکان نور",
                ["sampleData"] = false,
                ["capacity"] = 200,
                ["language"] = "fa"
            }, out errors);
        Check(spec != null,
            "bughunt-db2207: known template params still load",
            string.Join("; ", errors));
    }
}
