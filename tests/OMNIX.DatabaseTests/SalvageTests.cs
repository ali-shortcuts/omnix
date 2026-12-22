using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Tools;

// Salvage lane tests (v0.1): the two ideas recovered from the audit
// branches, adapted to main.
//  1) search_document inside the shipped host adapters (the audit branch
//     used decorator adapters; main must not grow that layer), bounded by
//     the pure DocumentSearchPolicy and fenced as untrusted data.
//  2) Privacy runtime evidence bound to exact source + Core (schema 2),
//     passed by the final gate into the binding guard, which validates
//     schema/freshness/source/Core and fails closed. (The audit branch
//     passed -PrivacyReport to a guard that did not accept the parameter;
//     these tests pin both halves.)
// COM behaviour itself needs real Office (issue #53); here the pure policy
// runs for real and the adapter/guard wiring is pinned by source needles,
// mirroring build/search-retrieval-contract-gates.ps1.
internal static class SalvageTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")) &&
                File.Exists(Path.Combine(dir.FullName, "README.md")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "OMNIX.sln")) ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;
        PolicyTests(check);
        WiringTests(check);
        PrivacyTests(check);
    }

    private static void PolicyTests(Action<bool, string> check)
    {
        // Caps are the contract: query <=200, results <=20 default 8,
        // output <=6000.
        check(DocumentSearchPolicy.QueryMaxChars == 200,
            "salvage: query cap is 200");
        check(DocumentSearchPolicy.ResultMaxCount == 20,
            "salvage: result cap is 20");
        check(DocumentSearchPolicy.ResultDefaultCount == 8,
            "salvage: default result count is 8");
        check(DocumentSearchPolicy.OutputMaxChars == 6000,
            "salvage: output cap is 6000");

        check(DocumentSearchPolicy.NormalizeQuery(null) == "",
            "salvage: null query normalizes to empty");
        check(DocumentSearchPolicy.NormalizeQuery("  طلا  ") == "طلا",
            "salvage: query is trimmed, Dari preserved");
        check(DocumentSearchPolicy.QueryError("") != null,
            "salvage: empty query rejected");
        check(DocumentSearchPolicy.QueryError("   ") != null,
            "salvage: whitespace query rejected");
        check(DocumentSearchPolicy.QueryError(new string('a', 200)) == null,
            "salvage: 200-char query accepted");
        check(DocumentSearchPolicy.QueryError(new string('a', 201)) != null,
            "salvage: 201-char query rejected");

        check(DocumentSearchPolicy.ClampResults(0) == 8,
            "salvage: missing result count defaults to 8");
        check(DocumentSearchPolicy.ClampResults(-5) == 8,
            "salvage: negative result count defaults to 8");
        check(DocumentSearchPolicy.ClampResults(1) == 1,
            "salvage: result count 1 kept");
        check(DocumentSearchPolicy.ClampResults(20) == 20,
            "salvage: result count 20 kept");
        check(DocumentSearchPolicy.ClampResults(100) == 20,
            "salvage: result count clamped to 20");

        check(DocumentSearchPolicy.ClampOutputChars(6000, 6000) == 6000,
            "salvage: output cap 6000 kept");
        check(DocumentSearchPolicy.ClampOutputChars(99999, 99999) == 6000,
            "salvage: output never above 6000");
        check(DocumentSearchPolicy.ClampOutputChars(6000, 2000) == 2000,
            "salvage: host context budget respected");
        check(DocumentSearchPolicy.ClampOutputChars(500, 6000) == 500,
            "salvage: smaller requested cap respected");
        check(DocumentSearchPolicy.ClampOutputChars(0, 0) == 6000,
            "salvage: unset caps fall back to 6000");

        // Excel literal escaping: ~ first, then * and ?.
        check(DocumentSearchPolicy.EscapeExcelFindText("a*b?c~d") == "a~*b~?c~~d",
            "salvage: Excel wildcards escaped literally");
        check(DocumentSearchPolicy.EscapeExcelFindText("~*") == "~~~*",
            "salvage: escape character itself escaped first");
        check(DocumentSearchPolicy.EscapeExcelFindText("plain") == "plain",
            "salvage: plain query unchanged");
        check(DocumentSearchPolicy.EscapeExcelFindText(null) == "",
            "salvage: null escape input is empty");

        // Snippets cannot forge extra result lines.
        string inline = DocumentSearchPolicy.NormalizeInline(
            "line1\r\nline2\t• fake!A1", 420);
        check(!inline.Contains("\n") && !inline.Contains("\r") &&
              !inline.Contains("\t"),
            "salvage: snippet normalized to one line");
        check(DocumentSearchPolicy.NormalizeInline(
                  new string('x', 500), 240).Length == 240,
            "salvage: snippet length capped");
        check(DocumentSearchPolicy.Header("Workbook", "a\nb") ==
              "Workbook search: \"a b\"",
            "salvage: header query cannot break its line");

        // Bounded append + honest footer, hard cap always holds.
        var sb = new StringBuilder();
        sb.AppendLine(DocumentSearchPolicy.Header("Document", "q"));
        for (int i = 0; i < 20; i++)
            DocumentSearchPolicy.AppendBoundedLine(sb,
                "• hit " + i + " " + new string('y', 400), 6000);
        string finished = DocumentSearchPolicy.Finish(sb, 20, 20, 6000);
        check(finished.Length <= 6000,
            "salvage: finished output within 6000 chars");
        var empty = new StringBuilder();
        empty.AppendLine(DocumentSearchPolicy.Header("Document", "zzz"));
        check(DocumentSearchPolicy.Finish(empty, 0, 8, 6000)
                  .Contains("No matches found."),
            "salvage: no-match footer is honest");
        var limited = new StringBuilder();
        limited.AppendLine("h");
        check(DocumentSearchPolicy.Finish(limited, 8, 8, 6000)
                  .Contains("result limit reached: 8"),
            "salvage: limit footer names the cap");
        var tiny = new StringBuilder();
        DocumentSearchPolicy.AppendBoundedLine(tiny, new string('z', 500), 64);
        check(tiny.Length <= 64,
            "salvage: bounded line never exceeds a tiny cap");
    }

    private static void WiringTests(Action<bool, string> check)
    {
        // Whitelist/schema: read-only, typed, exactly one new tool.
        check(ToolNames.SearchDocument == "search_document",
            "salvage: canonical tool name search_document");
        check(ToolNames.IsWhitelisted(ToolNames.SearchDocument),
            "salvage: search_document whitelisted");
        check(!ToolNames.IsWriteTool(ToolNames.SearchDocument),
            "salvage: search_document is not a write tool (Ask blocks it anyway)");
        check(ToolNames.Normalize("search-document") == "search_document",
            "salvage: hyphenated name normalizes to the whitelist");
        check(ToolSchemas.Names.Contains(ToolNames.SearchDocument),
            "salvage: typed schema catalog includes search_document");
        var openAi = ToolSchemas.BuildOpenAiTools()
            .OfType<JObject>()
            .FirstOrDefault(t => (string)t["function"]?["name"] ==
                                 "search_document");
        check(openAi != null, "salvage: OpenAI schema for search_document");
        if (openAi != null)
        {
            var props = (JObject)openAi["function"]["parameters"]["properties"];
            check(props["query"] != null && props["max_results"] != null,
                "salvage: schema names query + max_results");
            var required = (JArray)openAi["function"]["parameters"]["required"];
            check(required != null && required.Any(r => (string)r == "query"),
                "salvage: schema requires query");
        }
        check(ToolSchemas.BuildGeminiTools().ToString()
                  .Contains("search_document"),
            "salvage: Gemini schema includes search_document");

        string root = RepoRoot();
        check(root != null, "salvage: repo root located");
        if (root == null) return;

        string contracts = Read(root, "src/OMNIX.Core/Context/IHostAdapter.cs");
        string executor = Read(root, "src/OMNIX.Core/Tools/ToolExecutor.cs");
        string gateway = Read(root, "src/OMNIX.Core/AiGateway/AiGateway.cs");
        string excel = Read(root, "src/OMNIX.Core/Context/ExcelHostAdapter.cs");
        string word = Read(root, "src/OMNIX.Core/Context/WordHostAdapter.cs");
        string ppt = Read(root, "src/OMNIX.Core/Context/PowerPointHostAdapter.cs");
        string coreProject = Read(root, "src/OMNIX.Core/OMNIX.Core.csproj");

        check(contracts.Contains("interface IDocumentSearchProvider"),
            "salvage: IDocumentSearchProvider capability interface exists");
        check(executor.Contains("case ToolNames.SearchDocument:"),
            "salvage: executor dispatches search_document");
        check(executor.Contains("adapter as IDocumentSearchProvider"),
            "salvage: executor fails closed without a search adapter");
        check(executor.Contains("DocumentSearchPolicy.QueryError(query)"),
            "salvage: executor validates query bounds before COM");
        check(executor.Contains("\"SEARCH_DOCUMENT RESULT\", text"),
            "salvage: results fenced as untrusted document data");
        check(gateway.Contains("search_document {query,max_results}"),
            "salvage: system prompt advertises search_document");
        check(coreProject.Contains("Tools\\DocumentSearch.cs"),
            "salvage: policy compiles into OMNIX.Core");

        // Inside the shipped adapters, native search per host, no decorator.
        check(excel.Contains("IDocumentSearchProvider") &&
              excel.Contains("used.Find(") &&
              excel.Contains("Excel.XlFindLookIn.xlValues") &&
              excel.Contains("Excel.XlFindLookIn.xlFormulas"),
            "salvage: Excel Range.Find over values and formulas");
        check(excel.Contains("EscapeExcelFindText(query)") &&
              excel.Contains("seen.Add(sheetName"),
            "salvage: Excel query escaped and hits deduplicated");
        check(word.Contains("IDocumentSearchProvider") &&
              word.Contains("Word.WdFindWrap.wdFindStop") &&
              word.Contains("finder.MatchWildcards = false") &&
              word.Contains("doc.Range(nextStart, documentEnd)"),
            "salvage: Word Range.Find stops, literal, advances");
        check(ppt.Contains("IDocumentSearchProvider") &&
              ppt.Contains("range.Find(query, after,") &&
              ppt.Contains("shape.HasTable") &&
              ppt.Contains("speaker notes") &&
              ppt.Contains("msoGroup"),
            "salvage: PowerPoint TextRange.Find shapes/groups/tables/notes");
        check(!excel.Contains("SearchableExcelHostAdapter") &&
              !word.Contains("SearchableWordHostAdapter") &&
              !ppt.Contains("SearchablePowerPointHostAdapter") &&
              !File.Exists(Path.Combine(root,
                  "src/OMNIX.Core/Context/SearchableOfficeAdapters.cs")),
            "salvage: no decorator adapter layer resurrected");
    }

    private static void PrivacyTests(Action<bool, string> check)
    {
        string root = RepoRoot();
        if (root == null) return;
        string producer = Read(root, "tools/privacy-acceptance.ps1");
        string helper = Read(root, "tools/real-evidence-binding.ps1");
        string guard = Read(root,
            "tools/final-production-evidence-binding-guard.ps1");
        string gate = Read(root, "tools/final-production-gate.ps1");
        string readiness = Read(root, "tools/release-readiness.ps1");
        string acceptance = Read(root,
            "tools/final-evidence-binding-guard-acceptance.ps1");

        // Producer: schema 2, timestamp, source/Core binding.
        check(producer.Contains("EvidenceSchema = 2"),
            "salvage: privacy producer emits evidence schema 2");
        check(producer.Contains("TimestampUtc") &&
              producer.Contains("CoreEvidenceBinding") &&
              producer.Contains("BindingSchema = 1"),
            "salvage: privacy report carries timestamp + CoreEvidenceBinding");
        check(producer.Contains("Get-OmnixCoreSha256") &&
              producer.Contains("Resolve-OmnixSourceCommit"),
            "salvage: privacy binding hashes the executed Core and source");

        // Helper validates binding + freshness.
        check(helper.Contains("function Test-OmnixCoreEvidenceBinding"),
            "salvage: core-evidence binding helper exists");
        check(helper.Contains("CoreEvidenceBinding is missing") &&
              helper.Contains("does not match the installed release candidate"),
            "salvage: helper rejects missing/mismatched Core binding");

        // Guard accepts -PrivacyReport (the audit-branch break) and
        // validates schema/freshness/source/Core fail-closed.
        check(guard.Contains("[string]$PrivacyReport"),
            "salvage: binding guard accepts -PrivacyReport");
        check(guard.Contains("PRIVACY-GATE-RUNTIME-001") &&
              guard.Contains("EvidenceSchema -lt 2") &&
              guard.Contains("Test-OmnixCoreEvidenceBinding") &&
              guard.Contains("-MaxAgeHours 72 -Label 'Privacy'"),
            "salvage: guard validates privacy schema/binding/freshness");
        check(gate.Contains("-PrivacyReport $PrivacyReport"),
            "salvage: final gate passes -PrivacyReport to the guard");
        check(readiness.Contains("EvidenceSchema -lt 2") &&
              readiness.Contains("CoreEvidenceBinding is missing"),
            "salvage: release readiness also requires schema 2 binding");

        // Behavior acceptance covers the rejection cases.
        foreach (string name in new[]
                 {
                     "MissingPrivacyReport", "MissingPrivacyBinding",
                     "OldPrivacySchema", "WrongPrivacySource",
                     "WrongPrivacyCore", "StalePrivacy", "FuturePrivacy",
                     "PrivacyNotPassed"
                 })
            check(acceptance.Contains("'" + name + "'"),
                "salvage: guard acceptance case " + name);
        check(acceptance.Contains("-PrivacyReport $paths.Privacy"),
            "salvage: guard acceptance invokes guard with -PrivacyReport");
    }
}
