using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Tools;

// Lane 5 model alignment / executor speed: regression replays of the
// exact real-Excel failure patterns — capabilities listed 23x without
// building, load_skill then no build, text-only answers, raw invoke
// XML, truncated/length finishes, pending-step mismatch, PLAN
// REQUIRED loops, strong models demoted from native tool calling.
// Pure logic (parser/router/guard) plus source contracts for the
// gateway/executor wiring that cannot compile without Office.
public static class ModelAlignmentTests
{
    private static bool Is(ToolCall call, string tool, string argPart)
    {
        return call != null && call.Name == tool &&
            (argPart == null ||
             (call.ArgumentsJson ?? "").Contains(argPart));
    }

    public static void Run(Action<bool, string> check)
    {
        // --- Raw invoke XML dialects ---
        check(Is(ToolCallParser.Parse(
            "<function_calls><antml:invoke name=\"build_database\">" +
            "<antml:parameter name=\"template\">shop</antml:parameter>" +
            "</antml:invoke></function_calls>"),
            ToolNames.BuildDatabase, "shop"),
            "align: antml invoke/parameter namespace");
        check(Is(ToolCallParser.Parse(
            "<invoke name='write_to_cell'>" +
            "<parameter name='sheet'>Data</parameter>" +
            "<parameter name='address'>B2</parameter>" +
            "<parameter name='value'>سلام</parameter></invoke>"),
            ToolNames.WriteToCell, "سلام"),
            "align: invoke single quotes");
        check(Is(ToolCallParser.Parse(
            "<invoke name=\"read_document_map\">" +
            "<parameter name=\"offset\">0</parameter>"),
            ToolNames.ReadDocumentMap, "offset"),
            "align: invoke missing closing tag salvaged");
        var cutParam = ToolCallParser.Parse(
            "<invoke name=\"list_office_capabilities\">" +
            "<parameter name=\"query\">chart</parameter>" +
            "<parameter name=\"offset\">2");
        check(Is(cutParam, ToolNames.ListOfficeCapabilities, "chart") &&
              !(cutParam.ArgumentsJson ?? "").Contains("offset"),
            "align: invoke cut last parameter dropped, complete kept");
        check(Is(ToolCallParser.Parse(
            "<invoke name=\"read_selection\"/>"),
            ToolNames.ReadSelection, null),
            "align: self-closing invoke");
        check(Is(ToolCallParser.Parse(
            "<tool_use name=\"load_skill\">" +
            "{\"domain\":\"excel-database\"}</tool_use>"),
            ToolNames.LoadSkill, "excel-database"),
            "align: tool_use name tag");
        check(Is(ToolCallParser.Parse(
            "<function name='format_range'>" +
            "{\"sheet\":\"S\",\"address\":\"A1:B2\",\"bold\":true}"),
            ToolNames.FormatRange, "A1:B2"),
            "align: function name tag, truncated close");
        check(Is(ToolCallParser.Parse(
            "[TOOL_CALLS] [{\"name\":\"read_selection\",\"arguments\":{}}," +
            "{\"name\":\"write_to_cell\",\"arguments\":{}}]"),
            ToolNames.ReadSelection, null),
            "align: [TOOL_CALLS] array first call");
        check(Is(ToolCallParser.Parse(
            "<|python_tag|>write_to_cell(sheet='S', address='C3', value='x')<|eom_id|>"),
            ToolNames.WriteToCell, "C3"),
            "align: python_tag function call");
        check(ToolCallParser.Parse(
            "<invoke name=\"shell\"><parameter name=\"cmd\">rm</parameter></invoke>") == null,
            "align: invoke unknown tool rejected");

        // --- Truncated-output recovery ---
        var salvaged = ToolCallParser.Parse(
            "{\"tool\":\"load_skill\",\"args\":{\"domain\":\"excel-database\"}");
        check(Is(salvaged, ToolNames.LoadSkill, "excel-database") &&
              salvaged.SalvagedTruncated,
            "align: truncated read JSON salvaged (missing closers)");
        check(Is(ToolCallParser.Parse(
            "حتماً:\n{\"tool\":\"list_office_capabilities\",\"args\":{\"query\":\"chart\"}"),
            ToolNames.ListOfficeCapabilities, "chart"),
            "align: prose + truncated read JSON salvaged");
        // Cycle11: truncated write/plan/mid-string calls
        // return named + SalvagedTruncated with sentinel
        // args (schema-invalid, never execute) so the
        // gateway repair turn runs; null was a silent
        // empty final answer with no repair.
        var truncWrite = ToolCallParser.Parse(
            "{\"tool\":\"create_data_table\",\"args\":{\"sheet\":\"Data\",\"headers\":[\"نام\"]}");
        string truncError;
        check(truncWrite != null &&
              truncWrite.Name == "create_data_table" &&
              truncWrite.SalvagedTruncated &&
              !ToolSchemas.ValidateArguments(truncWrite.Name,
                  truncWrite.ArgumentsJson, out truncError),
            "align: truncated WRITE JSON flagged, never executes");
        var truncPlan = ToolCallParser.Parse(
            "{\"tool\":\"submit_execution_plan\",\"args\":{\"steps\":[{\"id\":\"s1\"}");
        check(truncPlan != null &&
              truncPlan.Name == "submit_execution_plan" &&
              truncPlan.SalvagedTruncated &&
              !ToolSchemas.ValidateArguments(truncPlan.Name,
                  truncPlan.ArgumentsJson, out truncError),
            "align: truncated plan submit flagged, never executes");
        var truncMid = ToolCallParser.Parse(
            "{\"tool\":\"load_skill\",\"args\":{\"domain\":\"excel-datab");
        check(truncMid != null &&
              truncMid.Name == "load_skill" &&
              truncMid.SalvagedTruncated &&
              !ToolSchemas.ValidateArguments(truncMid.Name,
                  truncMid.ArgumentsJson, out truncError),
            "align: mid-string truncation flagged, never executes");
        check(ToolCallParser.CloseTruncatedJson(
            "{\"a\":1} trailing prose") == null,
            "align: complete JSON + prose is not truncation");

        // --- Capability-list loop replay (23x in real Excel) ---
        var guard = new AlignmentLoopGuard();
        int allowed = 0, guided = 0;
        AlignmentDecision last = AlignmentDecision.Allow;
        for (int i = 0; i < 23; i++)
        {
            last = guard.Note(ToolNames.ListOfficeCapabilities, true);
            if (last == AlignmentDecision.Allow ||
                last == AlignmentDecision.AllowWithDirective) allowed++;
            if (last == AlignmentDecision.InterceptGuide) guided++;
            if (last == AlignmentDecision.Exhausted) break;
        }
        check(allowed == 2 && guided == 2 &&
              last == AlignmentDecision.Exhausted &&
              guard.DiscoveryCount == 5,
            "align: 23x capability list bounded at 2 exec + 2 guided");
        // Varying query/offset and mixing discovery tools still counts.
        var mixed = new AlignmentLoopGuard();
        mixed.Note(ToolNames.ListOfficeCapabilities, true);
        mixed.Note(ToolNames.ShowOfficeTool, true);
        check(mixed.Note(ToolNames.ListOmnixTools, true) ==
              AlignmentDecision.InterceptGuide,
            "align: mixed discovery tools share one budget");
        // Skill-load loop: 1 free, 2nd directive, then intercept.
        var skill = new AlignmentLoopGuard();
        check(skill.Note(ToolNames.LoadSkill, true) ==
              AlignmentDecision.Allow &&
              skill.Note(ToolNames.LoadSkill, true) ==
              AlignmentDecision.AllowWithDirective &&
              skill.Note(ToolNames.LoadSkill, true) ==
              AlignmentDecision.InterceptGuide,
            "align: load_skill loop bounded, never terminal at load");
        // Write progress refills; questions list freely.
        skill.NoteWriteProgress();
        check(skill.Note(ToolNames.LoadSkill, true) ==
              AlignmentDecision.Allow,
            "align: write progress resets loop budget");
        var qa = new AlignmentLoopGuard();
        bool qaFree = true;
        for (int i = 0; i < 10; i++)
            qaFree &= qa.Note(ToolNames.ListOfficeCapabilities, false) ==
                      AlignmentDecision.Allow;
        check(qaFree, "align: non-mutation capability listing free");
        check(guard.Directive("Section: Insert tab.", "NEXT ACTION: x")
                  .Contains("Do NOT call list_office_capabilities"),
            "align: directive names exact forbidden loop + next action");

        // --- Known-intent deterministic routing ---
        var route = IntentRouter.TryRoute("Excel",
            "write \"سلام\" in B2", "Data", null, 0);
        check(route != null && route.Tool == ToolNames.WriteToCell &&
              route.ArgumentsJson.Contains("\"address\":\"B2\"") &&
              route.ArgumentsJson.Contains("سلام") &&
              route.Section == "Home",
            "align: route write literal to cell (en)");
        route = IntentRouter.TryRoute("Excel",
            "در سلول B۲ بنویس «قیمت»", "Data", null, 0);
        check(route != null && route.Tool == ToolNames.WriteToCell &&
              route.ArgumentsJson.Contains("\"address\":\"B2\""),
            "align: route write literal to cell (fa, Persian digit)");
        route = IntentRouter.TryRoute("Excel",
            "مجموع A1:A10 را در A11 بنویس", "Data", null, 0);
        check(route != null && route.Tool == ToolNames.InsertFormula &&
              route.ArgumentsJson.Contains("=SUM(A1:A10)") &&
              route.Section == "Formulas",
            "align: route sum range into cell (fa)");
        route = IntentRouter.TryRoute("Excel",
            "write the average of C2:C9 in C10", "Data", null, 0);
        check(route != null &&
              route.ArgumentsJson.Contains("=AVERAGE(C2:C9)"),
            "align: route average range into cell (en)");
        route = IntentRouter.TryRoute("Excel",
            "A1:B2 را بولد کن", "Data", null, 0);
        check(route != null && route.Tool == ToolNames.FormatRange &&
              route.ArgumentsJson.Contains("\"bold\":true"),
            "align: route bold range (fa)");
        route = IntentRouter.TryRoute("Excel",
            "highlight A1:C5", "Data", null, 0);
        check(route != null && route.Tool == ToolNames.HighlightRange,
            "align: route highlight range (en)");
        route = IntentRouter.TryRoute("PowerPoint",
            "یک اسلاید با عنوان «گزارش فروش» اضافه کن", null, null, 3);
        check(route != null && route.Tool == ToolNames.InsertSlide &&
              route.ArgumentsJson.Contains("\"index\":4") &&
              route.ArgumentsJson.Contains("گزارش فروش"),
            "align: route add slide titled (fa, exact index)");
        route = IntentRouter.TryRoute("PowerPoint",
            "add speaker notes to slide 2: \"شروع ارائه\"", null, null, 1);
        check(route != null &&
              route.Tool == ToolNames.AddSpeakerNotes &&
              route.ArgumentsJson.Contains("\"slide\":2"),
            "align: route speaker notes (en)");
        // Ambiguous / question / negated / custom never hijacked.
        check(IntentRouter.TryRoute("Excel",
                  "how do I write \"x\" in B2?", "Data", null, 0) == null &&
              IntentRouter.TryRoute("Excel",
                  "در B2 چیزی ننویس", "Data", null, 0) == null &&
              IntentRouter.TryRoute("Excel",
                  "یک دیتابیس دکان بساز", "Data", null, 0) == null &&
              IntentRouter.TryRoute("Excel",
                  "write something nice in B2", "Data", null, 0) == null &&
              IntentRouter.TryRoute("Word",
                  "write \"x\" in B2", null, null, 0) == null &&
              IntentRouter.TryRoute("Excel",
                  "write \"x\" in B2", null, null, 0) == null,
            "align: ambiguous/question/negated intents not routed");

        // --- Section alignment hints ---
        string hint = IntentRouter.SectionHint("Excel",
            "برای این جدول یک نمودار بساز");
        check(hint != null && hint.Contains("Insert") &&
              hint.Contains("'chart'"),
            "align: chart intent -> Insert section + exact query");
        hint = IntentRouter.SectionHint("Excel", "داده‌ها را مرتب کن");
        check(hint != null && hint.Contains("Data") &&
              hint.Contains("'sort'"),
            "align: sort intent -> Data section + exact query");
        check(IntentRouter.SectionHint("Excel", "سلام، خوبی؟") == null,
            "align: no section hint for small talk");

        // --- Audit replay 1: varying-args discovery/read loops ---
        // 23x list_office_capabilities with varying query/offset:
        // the guard counts calls, not fingerprints, so it still trips.
        var varying = new AlignmentLoopGuard();
        AlignmentDecision varyingLast = AlignmentDecision.Allow;
        int varyingExecuted = 0;
        for (int i = 0; i < 23; i++)
        {
            varyingLast = varying.Note(
                ToolNames.ListOfficeCapabilities, true);
            if (varyingLast == AlignmentDecision.Allow ||
                varyingLast == AlignmentDecision.AllowWithDirective)
                varyingExecuted++;
            if (varyingLast == AlignmentDecision.Exhausted) break;
        }
        check(varyingExecuted == 2 &&
              varyingLast == AlignmentDecision.Exhausted &&
              varying.DiscoveryCount == 5,
            "align-audit: varying query/offset capability loop bounded");
        // Per-tool no-progress: same read tool, varying sections.
        var readLoop = new AlignmentLoopGuard();
        AlignmentDecision readLast = AlignmentDecision.Allow;
        for (int i = 0; i < 20; i++)
        {
            readLast = readLoop.Note(
                ToolNames.ReadDocumentSection, true);
            if (readLast == AlignmentDecision.Exhausted) break;
        }
        check(readLast == AlignmentDecision.Exhausted &&
              readLoop.CountFor(ToolNames.ReadDocumentSection) ==
                  AlignmentLoopGuard.MaxSameReadToolCalls + 3,
            "align-audit: per-tool read loop bounded (varying args)");
        // Total no-progress across different read tools.
        var mixedReads = new AlignmentLoopGuard();
        string[] readTools =
        {
            ToolNames.ReadDocumentMap, ToolNames.ReadSelection,
            ToolNames.ReadDocument, ToolNames.SearchDocument,
            ToolNames.ReadOfficeAccess, ToolNames.GetOfficeTemplate
        };
        AlignmentDecision mixedLast = AlignmentDecision.Allow;
        for (int i = 0; i < 30; i++)
        {
            mixedLast = mixedReads.Note(
                readTools[i % readTools.Length], true);
            if (mixedLast == AlignmentDecision.Exhausted) break;
        }
        check(mixedLast == AlignmentDecision.Exhausted &&
              mixedReads.ReadsWithoutWrite ==
                  AlignmentLoopGuard.MaxReadsWithoutWrite + 3,
            "align-audit: total reads-without-write budget bounded");
        // Plan submit/verify and writes are progress, never looped.
        var progress = new AlignmentLoopGuard();
        bool progressFree = true;
        for (int i = 0; i < 10; i++)
            progressFree &= progress.Note(
                    ToolNames.SubmitExecutionPlan, true) ==
                AlignmentDecision.Allow &&
                progress.Note(ToolNames.WriteToCell, true) ==
                AlignmentDecision.Allow;
        check(progressFree && progress.ReadsWithoutWrite == 0,
            "align-audit: plan submit/write never counted as loop");
        readLoop.NoteWriteProgress();
        check(readLoop.Note(ToolNames.ReadDocumentSection, true) ==
              AlignmentDecision.Allow &&
              readLoop.ReadsWithoutWrite == 1,
            "align-audit: verified write refills read budget");

        // --- Audit replay 2: Dari mutation phrases ---
        check(MutationIntentDetector.IsLikelyMutation(
                  "برای این جدول یک چارت بزن") &&
              MutationIntentDetector.IsLikelyMutation(
                  "این سلول‌ها را رنگش کن") &&
              MutationIntentDetector.IsLikelyMutation(
                  "عنوان را بولد کن و هایلایت کن") &&
              MutationIntentDetector.IsLikelyMutation(
                  "نمودار بساز و چاپ کن") &&
              MutationIntentDetector.IsLikelyMutation(
                  "make a chart and color it"),
            "align-audit: Dari chart/color/bold phrases are mutation");
        check(!MutationIntentDetector.IsLikelyMutation(
                  "چارت نزن، فقط توضیح بده") &&
              !MutationIntentDetector.IsLikelyMutation(
                  "how do I make a chart?") &&
              !MutationIntentDetector.IsLikelyMutation(
                  "فقط بررسی کن و هیچ تغییری نده"),
            "align-audit: negated/question phrases stay non-mutation");

        // --- Audit replay 3: synthesized check targets real sheet ---
        var derived = PlanCheckSynthesis.DeriveExcelCheck(
            ToolNames.WriteToCell,
            JObject.Parse("{\"sheet\":\"فروش\",\"address\":\"B2\",\"value\":\"سلام\"}"));
        check(derived != null &&
              (string)derived["kind"] == "cell_value" &&
              (string)derived["sheet"] == "فروش" &&
              (string)derived["address"] == "B2" &&
              (string)derived["value"] == "سلام",
            "align-audit: synthesized check = exact cell_value");
        derived = PlanCheckSynthesis.DeriveExcelCheck(
            ToolNames.ExecuteOfficeCapability,
            JObject.Parse("{\"capability\":\"chart.add\",\"args\":{\"sheet\":\"گزارش\",\"address\":\"D5\"}}"));
        check(derived != null &&
              (string)derived["sheet"] == "گزارش" &&
              (string)derived["address"] == "D5",
            "align-audit: nested capability args sheet/address derived");
        derived = PlanCheckSynthesis.DeriveExcelCheck(
            ToolNames.FormatRange,
            JObject.Parse("{\"address\":\"Data!A1:B2\",\"bold\":true}"));
        check(derived != null &&
              (string)derived["kind"] == "format" &&
              (string)derived["sheet"] == "Data" &&
              (string)derived["address"] == "A1:B2",
            "align-audit: Sheet!Address split, format check derived");
        check(PlanCheckSynthesis.DeriveExcelCheck(
                  ToolNames.ExecuteOfficeCapability,
                  JObject.Parse("{\"capability\":\"chart.add\",\"args\":{}}")) == null,
            "align-audit: underivable target returns null, never Sheet1");

        // --- Audit replay 4: raw XML variants + leak suppression ---
        check(Is(ToolCallParser.Parse(
            "&lt;function_calls&gt;&lt;antml:invoke name=&quot;read_selection&quot;&gt;" +
            "&lt;/antml:invoke&gt;&lt;/function_calls&gt;"),
            ToolNames.ReadSelection, null),
            "align-audit: entity-escaped antml invoke parsed");
        check(Is(ToolCallParser.Parse(
            "<invoke name=\u201cwrite_to_cell\u201d>" +
            "<parameter name=\u2018sheet\u2019>Data</parameter>" +
            "<parameter name=value>سلام</parameter></invoke>"),
            ToolNames.WriteToCell, "سلام"),
            "align-audit: smart-quote + unquoted invoke/parameter");
        check(Is(ToolCallParser.Parse(
            "<invoke name=\"write_to_cell\">" +
            "<parameter name=\"value\">a &amp; b</parameter></invoke>"),
            ToolNames.WriteToCell, "a & b"),
            "align-audit: parameter entity value decoded");
        check(Is(ToolCallParser.Parse(
            "<invoke name=\"read_selection\""),
            ToolNames.ReadSelection, null),
            "align-audit: truncated invoke opening salvaged (read)");
        check(ToolCallParser.Parse(
            "<invoke name=\"write_to_cell\"") == null &&
              ToolCallParser.ContainsRawToolXml(
                  "<invoke name=\"write_to_cell\""),
            "align-audit: truncated write invoke not half-executed");
        string stripped = ToolCallParser.StripRawToolXml(
            "انجام شد.\n<function_calls><invoke name=\"shell\">" +
            "<parameter name=\"cmd\">rm</parameter></invoke>" +
            "</function_calls>");
        check(stripped == "انجام شد." &&
              !ToolCallParser.ContainsRawToolXml(stripped),
            "align-audit: raw XML stripped, prose kept");
        check(ToolCallParser.StripRawToolXml(
                  "&lt;invoke name=&quot;x&quot;&gt;") == "" &&
              ToolCallParser.StripRawToolXml(
                  "متن عادی بدون XML") == "متن عادی بدون XML",
            "align-audit: entity XML stripped, plain text untouched");

        // --- Gateway/executor wiring (source contracts) ---
        string root = RepoRoot();
        if (root != null)
        {
            string gateway = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/AiGateway/AiGateway.cs"));
            check(gateway.Contains("new AlignmentLoopGuard()") &&
                  gateway.Contains("alignment_guard") &&
                  gateway.Contains("InterceptGuide") &&
                  gateway.Contains("discovery_loop"),
                "align: gateway bounds discovery/skill loops");
            check(gateway.Contains("TryKnownIntentRouteAsync") &&
                  gateway.Contains("known intent deterministic-first") &&
                  gateway.Contains("intent_route"),
                "align: known-intent deterministic-first + rescue wired");
            check(gateway.Contains("finish_length_read_executed") &&
                  gateway.Contains("forceTextProtocol = true"),
                "align: truncated read executes; truncated write repairs via text protocol");
            check(gateway.Contains("SectionHint") &&
                  gateway.Contains("sectionHint"),
                "align: repair turns name exact section");
            string executor = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/Tools/ToolExecutor.cs"));
            check(executor.Contains("ExecutePendingPlanStepsAsync") &&
                  executor.Contains("pending_step_mismatch") &&
                  executor.Contains("NextPendingStartedOrApplied"),
                "align: pending-step mismatch executes plan itself");
            check(executor.Contains("Exact auto-plan rejection"),
                "align: PLAN REQUIRED carries exact auto-plan reason");
            string evidence = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/AiGateway/ModelCapabilityEvidence.cs"));
            int workingAt = evidence.IndexOf(
                "ModelVerificationState.Working",
                StringComparison.Ordinal);
            int blanketAt = evidence.IndexOf(
                "No measured evidence", StringComparison.Ordinal);
            check(workingAt >= 0 && blanketAt > workingAt,
                "align: verified native model beats provider text blanket");
            string plan = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/Agent/ExecutionPlan.cs"));
            check(plan.Contains("NextPendingStartedOrApplied") &&
                  plan.Contains("placeholder"),
                "align: plan exposes pending state + slide checks");
            check(gateway.Contains("raw_tool_xml_unparsed") &&
                  gateway.Contains("StripRawToolXml") &&
                  gateway.Contains("failed_write_text") &&
                  gateway.Contains("plan_required_recovery"),
                "align-audit: gateway raw-XML/failed-write/plan recovery");
            check(gateway.Contains("forceTextProtocol = true") &&
                  gateway.Contains("failedWriteRepairTurns"),
                "align-audit: repair escalation to text protocol");
            check(executor.Contains("PLAN REQUIRED is a real gate") &&
                  executor.Contains("Recovery: call submit_execution_plan") &&
                  !executor.Contains("(!Execution.HasPlan || Execution.Complete)"),
                "align-audit: no auto-plan for no-plan case");
            check(plan.Contains("DeriveExcelCheck") &&
                  !plan.Contains("? \"Sheet1\""),
                "align-audit: synthesized check never invents Sheet1");
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "OMNIX.sln")) ? cwd : null;
    }
}
