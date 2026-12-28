using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// db0737c (2026-12-25 07:37 Kabul): ListsStage design used entity
// capacity dataEnd (notes/print far below reference lists);
// template/spec language spellings narrower than LanguageTag
// (prs/per/farsi rejected); SUMIFS exact criteria operator-leading
// text key (">5" -> "=>5" comparison) and padded TRUE/FALSE;
// PPT chart legend read failure killed type/series capture;
// Word story read only first section segment; journal Excel range
// restore half-applied on mid-loop failure with no rollback.
internal static class BughuntDb0737cTests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static string Source(params string[] parts)
    {
        string root = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && root != null; i++)
        {
            string path = root;
            foreach (string p in parts) path = Path.Combine(path, p);
            if (File.Exists(path)) return File.ReadAllText(path);
            root = Path.GetDirectoryName(root);
        }
        return "";
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        // G1: reference-list design bounded by actual list rows.
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"en\",\"capacity\":200," +
            "\"entities\":[{\"key\":\"people\",\"sheet\":\"People\"," +
            "\"title\":\"People\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
            "{\"key\":\"province\",\"label\":\"Province\"," +
            "\"type\":\"choice\",\"choices\":\"provinces\"}]," +
            "\"rows\":[{\"name\":\"A\",\"province\":\"Kabul\"}]}]}",
            out errors);
        Check(spec != null, "db0737c: spec parses",
            string.Join("; ", errors));
        if (spec != null)
        {
            var plan = DatabaseCompiler.Compile(spec);
            var lists = plan.Stages.FirstOrDefault(s => s.Id == "db-lists");
            Check(lists != null, "db0737c: lists stage exists");
            if (lists != null)
            {
                var design = lists.Args["design"] as JObject;
                int notesRow = design == null ? -1 :
                    (int)design["notes"]["row"];
                // 34 provinces: header 4 + 34 rows = last row 38;
                // notes must sit just below, not at capacity row ~209.
                Check(notesRow > 38 && notesRow <= 44,
                    "db0737c: lists notes row near list end",
                    "notesRow=" + notesRow);
                string body = design == null ? "" :
                    (string)design["body"]["range"];
                Check(body.EndsWith("38"),
                    "db0737c: lists body range ends at list end", body);
            }
        }
        // G2: language spellings align with LanguageTag.
        foreach (string lang in new[] { "prs", "prs-AF", "per", "farsi" })
        {
            List<string> terr;
            var loaded = DatabaseTemplates.Load("school",
                new JObject { ["language"] = lang }, out terr);
            Check(loaded != null,
                "db0737c: template language " + lang + " accepted",
                string.Join("; ", terr));
            List<string> serr;
            var parsed = DatabaseSpecParser.Parse(
                "{\"title\":\"T\",\"language\":\"" + lang + "\"," +
                "\"entities\":[{\"key\":\"e\",\"sheet\":\"S\"," +
                "\"title\":\"S\",\"fields\":[{\"key\":\"name\"," +
                "\"label\":\"Name\",\"type\":\"text\"}],\"rows\":[]}]}",
                out serr);
            Check(parsed != null && parsed.IsPersian,
                "db0737c: spec language " + lang + " is Persian",
                string.Join("; ", serr));
        }
        // G3: operator-leading / padded-bool text keys use twin.
        string twin = FormulaCatalog.ExactTwinCondition("$A5");
        Check(twin.Contains("LEFT($A5,1)"),
            "db0737c: twin guards operator-leading text key", twin);
        Check(twin.Contains("TRIM(UPPER($A5))"),
            "db0737c: twin guards padded TRUE/FALSE text key", twin);
        // G4/G5/G6: COM source pins (syntax-only, unproven live).
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        Check(ppt.Contains("ChartLegendPosition = -1") ||
              ppt.Contains("legendObj != null"),
            "db0737c: PPT legend read isolated/guarded");
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        Check(word.Contains("\"segment\"") &&
              word.Contains("NextStoryRange"),
            "db0737c: Word story segment selectable");
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        Check(excel.Contains("rollbackCells") &&
              excel.Contains("rolled back"),
            "db0737c: journal range restore rolls back on failure");
    }
}
