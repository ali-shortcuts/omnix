using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Tools;

// Round-3 skills/gate correctness tests: trigger gaps that kept the
// Afghan/gov slice (and its gate) from loading, Persian substring false
// positives that auto-loaded a skill the gate cannot accept, parser
// tolerance for real user packs, and selector/cache robustness.
// Called once from Program.Main with its Check (parent wires the call).
public static class Round3SkillTests
{
    public static void Run(System.Action<bool, string> check)
    {
        var packs = SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(Round3SkillTests).Assembly),
            new List<KeyValuePair<string, string>>());
        check(packs.Count == 165, "round3: 165 bundled packs load");

        // --- Afghan/gov domains that selected only excel-database ---
        // "معاش دولتی" built gov_payroll without the gov rules slice;
        // forbidden input terms (بنزین/داروخانه/رستوران) and the تانک تیل
        // spelling never selected the pack that corrects them.
        foreach (string request in new[]
        {
            "معاش دولتی بساز",
            "پمپ بنزین دیتابیس بساز",
            "تانک تیل دیتابیس بساز",
            "داروخانه دیتابیس بساز",
            "رستوران دیتابیس بساز",
            "لیست بست و قدم کارمندان وزارت"
        })
        {
            var primary = SkillGate.Primary(
                SkillSelector.Select(packs, SkillHost.Excel, request),
                SkillHost.Excel);
            check(primary != null && primary.Id == "afghan-business",
                "round3: afghan primary for '" + request + "'");
        }
        // Generic school build stays excel-database (gate preference).
        var school = SkillGate.Primary(
            SkillSelector.Select(packs, SkillHost.Excel, "دیتابیس مکتب بساز"),
            SkillHost.Excel);
        check(school != null && school.Id == "excel-database",
            "round3: generic school primary stays excel-database");

        // --- Persian substring false positives ---
        // قدم inside مقدمه, بست inside بسته, جمع inside جمعه auto-loaded
        // afghan-business / excel-formulas for plain table builds, and
        // excel-formulas does not satisfy the create_data_table gate.
        foreach (string request in new[]
        {
            "مقدمه جدول را بساز",
            "بسته‌بندی جدول بساز",
            "برنامه روز جمعه جدول بساز"
        })
        {
            var primary = SkillGate.Primary(
                SkillSelector.Select(packs, SkillHost.Excel, request),
                SkillHost.Excel);
            check(primary != null && primary.Id == "excel-database",
                "round3: no substring false positive for '" + request + "'");
        }
        check(SkillSelector.Select(packs, SkillHost.Excel,
                "هزینه‌ها را جمع کن")
            .Any(p => p.Id == "excel-formulas"),
            "round3: جمع کن still selects excel-formulas");

        // --- normalization: madda-less typing, vowel marks, whitespace ---
        check(SkillSelector.ScoreAll(packs, SkillHost.PowerPoint, "اموزش")
                .Any(s => s.Pack.Id == "powerpoint-deck"),
            "round3: اموزش (no madda) matches آموزش trigger");
        var bareVerb = SkillSelector.Select(packs, SkillHost.Excel, "اماده کن");
        check(bareVerb.Count == 1 && bareVerb[0].Id == "excel-database",
            "round3: اماده کن counts as build verb for host fallback");
        check(SkillSelector.ScoreAll(packs, SkillHost.Excel,
                "م\u064fحاسبه").Any(s => s.Pack.Id == "excel-formulas"),
            "round3: vowel-marked مُحاسبه matches محاسبه trigger");
        foreach (string request in new[]
            { "fuel  station", "fuel\nstation", "fuel\u00a0station" })
            check(SkillSelector.ScoreAll(packs, SkillHost.Excel, request)
                    .Any(s => s.Pack.Id == "afghan-business"),
                "round3: phrase trigger matches across whitespace variant");

        // --- task-type selection must not make afghan-business primary ---
        var byTask = SkillSelector.Select(
            packs, SkillHost.Excel, "do it", "build-database");
        check(byTask.Count >= 1 && byTask[0].Id == "excel-database" &&
              byTask.All(p => p.Id != "afghan-business"),
            "round3: build-database task type selects excel-database only");

        // --- parser tolerance for real user packs ---
        string error;
        var bom = SkillPackParser.Parse(
            "\uFEFF" + PackText("bom-skill", "excel", "zebra"),
            "t", out error);
        check(bom != null && bom.Id == "bom-skill",
            "round3: BOM pack parses");
        var colon = SkillPackParser.Parse(
            "---\nid: colon-skill\ntriggers: zebra\n---\n" +
            "## Instructions:\ndo it\n## Checks:\n- verify\n",
            "t", out error);
        check(colon != null && colon.Checks.Length == 1,
            "round3: '## Instructions:' heading parses");
        var faComma = SkillPackParser.Parse(
            PackText("fa-skill", "excel", "دیتابیس، جدول"), "t", out error);
        check(faComma != null && faComma.Triggers.Length == 2,
            "round3: Persian comma separates triggers");
        var dup = SkillPackParser.Parse(
            PackText("dup-skill", "excel",
                "دیتابیس, ديتابيس, database, DATABASE"), "t", out error);
        check(dup != null && dup.Triggers.Length == 2,
            "round3: ي/ی and case trigger variants deduped");
        var dupScore = SkillSelector.ScoreAll(
            new[] { dup }, SkillHost.Excel, "دیتابیس database");
        check(dupScore.Count == 1 && dupScore[0].Score == 20,
            "round3: deduped triggers do not double-score");
        var hugeTitle = SkillPackParser.Parse(
            "---\nid: title-skill\ntitle_en: " + new string('T', 5000) +
            "\ntriggers: zebra\n---\n## Instructions\ndo\n## Checks\n- c\n",
            "t", out error);
        check(hugeTitle != null && hugeTitle.TitleEn.Length == 120,
            "round3: unbounded title truncated to slice-safe length");

        // --- version compare beyond int range ---
        check(SkillPack.CompareVersions("9999999999.0.0", "1.0.0") > 0 &&
              SkillPack.CompareVersions("1.02.0", "1.2.0") == 0 &&
              SkillPack.CompareVersions("2.0.0", "1.999.999") > 0,
            "round3: version compare handles huge parts");

        // --- selector robustness: null pack / null arrays never throw ---
        var bad = new SkillPack { Id = "bad", Host = SkillHost.Excel };
        check(SkillSelector.ScoreAll(
                new SkillPack[] { null, bad }, SkillHost.Excel, "zebra")
            .Count == 0,
            "round3: null pack / null triggers score nothing, no throw");
        check(SkillSelector.Select(
                new SkillPack[] { null }, SkillHost.Excel, "بساز")
            .Count == 0,
            "round3: null-only pack list selects nothing, no throw");

        // --- host-default fallback stays host-compatible ---
        // User override re-hosts excel-database to Word: a bare build verb
        // in Excel must not auto-load it (the gate cannot accept it there).
        var overridden = SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(Round3SkillTests).Assembly),
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("user/excel-database.md",
                    PackText("excel-database", "word", "zzz"))
            });
        var fallback = SkillSelector.Select(
            overridden, SkillHost.Excel, "بساز");
        check(fallback.Count == 1 &&
              (fallback[0].Host == SkillHost.Any ||
               fallback[0].Host == SkillHost.Excel) &&
              fallback[0].Id == "afghan-business",
            "round3: bare-verb fallback is host-compatible after override");

        // --- facade cache cannot be mutated through the returned list ---
        try
        {
            Skills.UsePacksForTesting(packs);
            var copy = Skills.Packs;
            copy.Clear();
            check(Skills.Packs.Count == packs.Count,
                "round3: Skills.Packs returns a copy, cache survives");
        }
        finally { Skills.UsePacksForTesting(null); }

        UserFolderTests(check);
        ConceptBoundaryTests(check, packs);
        ParserVariantTests(check);
    }

    // Concept routing must start at a word boundary: درس inside مدرسه
    // and صنف inside مصنف used to load powerpoint-deck, نامه رسمی
    // inside برنامه رسمی loaded word-document, petition inside
    // competition likewise. Real concept phrases still route.
    private static void ConceptBoundaryTests(
        Action<bool, string> check, List<SkillPack> packs)
    {
        var schoolPpt = SkillSelector.Select(
            packs, SkillHost.PowerPoint, "مدرسه");
        check(!schoolPpt.Any(p => p.Id == "powerpoint-deck"),
            "round3: مدرسه is not a درس concept");
        var authorPpt = SkillSelector.Select(
            packs, SkillHost.PowerPoint, "مصنف کتاب");
        check(!authorPpt.Any(p => p.Id == "powerpoint-deck"),
            "round3: مصنف is not a صنف concept");
        var programWord = SkillSelector.Select(
            packs, SkillHost.Word, "برنامه رسمی");
        check(!programWord.Any(p => p.Id == "word-document"),
            "round3: برنامه رسمی is not a نامه رسمی concept");
        var competitionWord = SkillSelector.Select(
            packs, SkillHost.Word, "competition");
        check(!competitionWord.Any(p => p.Id == "word-document"),
            "round3: competition is not a petition concept");

        var lessonPpt = SkillSelector.Select(
            packs, SkillHost.PowerPoint, "درس ریاضی بساز");
        check(lessonPpt.Any(p => p.Id == "powerpoint-deck"),
            "round3: درس still routes to powerpoint-deck");
        var lessonsPpt = SkillSelector.Select(
            packs, SkillHost.PowerPoint, "lessons plan");
        check(lessonsPpt.Any(p => p.Id == "powerpoint-deck"),
            "round3: lessons still routes to powerpoint-deck");
        var ledger = SkillSelector.Select(
            packs, SkillHost.Excel, "دفتر حسابداری");
        check(ledger.Count > 0 && ledger[0].Id == "excel-database",
            "round3: دفتر حسابداری still routes to excel-database");
        var minutes = SkillSelector.Select(
            packs, SkillHost.Word, "صورت جلسه بساز");
        check(minutes.Any(p => p.Id == "word-document"),
            "round3: صورت جلسه still routes to word-document");
        // Persian triggers also start at a word boundary: ورد buried
        // in مورد must not load word-document, نامه رسمی still does.
        var mawrid = SkillSelector.Select(
            packs, SkillHost.Word, "در مورد دکان");
        check(!mawrid.Any(p => p.Id == "word-document"),
            "round3: مورد is not a ورد trigger");
        var letter = SkillSelector.Select(
            packs, SkillHost.Word, "نامه رسمی بنویس");
        check(letter.Any(p => p.Id == "word-document"),
            "round3: نامه رسمی still routes to word-document");
    }

    // User-pack authoring variants that used to skip the whole pack or
    // install triggers that could never match.
    private static void ParserVariantTests(Action<bool, string> check)
    {
        string error;
        var flow = SkillPackParser.Parse(
            PackText("flow-pack", "excel", "[دکان, shop]"), "t", out error);
        check(flow != null && flow.Triggers.SequenceEqual(
                  new[] { "دکان", "shop" }),
            "round3: YAML flow-list triggers parse clean");

        var block = SkillPackParser.Parse(
            "---\nid: block-pack\nhost: excel\ntriggers:\n  - دکان\n" +
            "  - shop\ntask_types:\n  - build-database\n---\n" +
            "## Instructions\ndo it\n## Checks\n- verify\n", "t", out error);
        check(block != null && block.Triggers.SequenceEqual(
                  new[] { "دکان", "shop" }) &&
              block.TaskTypes.SequenceEqual(new[] { "build-database" }),
            "round3: YAML block-list triggers/task_types parse");

        var noSpace = SkillPackParser.Parse(
            "---\nid: nospace-pack\ntriggers: دکان\n---\n" +
            "##Instructions\ndo it\n##Checks\n- verify\n", "t", out error);
        check(noSpace != null,
            "round3: ##Instructions heading variant parses");

        var singleHash = SkillPackParser.Parse(
            "---\nid: single-pack\ntriggers: دکان\n---\n# My Skill\n" +
            "# Instructions\ndo it\n# Checks\n- verify\n", "t", out error);
        check(singleHash != null &&
              !singleHash.Instructions.Contains("My Skill"),
            "round3: single-# known sections parse, title ignored");

        // AttachReferences must not throw on a null / id-less pack.
        bool threw = false;
        try
        {
            SkillLoader.AttachReferences(
                new List<SkillPack> { null, new SkillPack { Id = null } },
                new Dictionary<string, Dictionary<string, string>>());
        }
        catch { threw = true; }
        check(!threw, "round3: AttachReferences tolerates id-less packs");
    }

    private static string PackText(string id, string host, string triggers)
    {
        return "---\nid: " + id + "\nversion: 1.0.0\nhost: " + host +
               "\ntriggers: " + triggers +
               "\n---\n## Instructions\ndo it\n## Checks\n- verify\n";
    }

    private static void UserFolderTests(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-round3-skills-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            // Valid near-cap pack whose UTF-8 bytes exceed chars*2
            // (3-byte filler): the old byte threshold skipped it silently.
            string bigPack = "---\nid: big-skill\ntriggers: zebra\n---\n" +
                "## Instructions\n" + new string('\u2014', 60000) +
                "\n## Checks\n- verify\n";
            File.WriteAllText(Path.Combine(dir, "big.md"), bigPack);
            var logs = new List<string>();
            var texts = SkillLoader.UserTexts(dir, logs.Add);
            check(texts.Count == 1,
                "round3: near-cap multibyte user pack is read");

            // Oversize pack: skipped, but logged (never silent).
            File.WriteAllText(Path.Combine(dir, "oversize.md"),
                new string('x', SkillPackParser.MaxPackChars * 3 + 1));
            logs.Clear();
            texts = SkillLoader.UserTexts(dir, logs.Add);
            check(texts.Count == 1 &&
                  logs.Any(l => l.Contains("oversize")),
                "round3: oversize user pack skipped with log line");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
