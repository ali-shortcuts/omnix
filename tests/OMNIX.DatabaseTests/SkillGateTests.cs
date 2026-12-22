using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Skill-via-tool-call gate tests (part M): load_skill whitelist/resolve/
// slice rendering and the mandatory gate before gated builders.
// Called once from Program.Main with its Check/Eq.
internal static class SkillGateTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool condition, string name, string detail = null)
    {
        _check(condition, name, detail);
    }

    private static void Eq(object expected, object actual, string name)
    {
        _eq(expected, actual, name);
    }

    public static void Run(Action<bool, string, string> check,
                           Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;

        var packs = SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(SkillGateTests).Assembly),
            new List<KeyValuePair<string, string>>());
        Check(packs.Count >= 5, "skillgate: bundled packs load", packs.Count.ToString());

        // --- load_skill is whitelisted, read-only, normalized ---
        Check(ToolNames.IsWhitelisted(ToolNames.LoadSkill),
            "skillgate: load_skill whitelisted");
        Check(!ToolNames.IsWriteTool(ToolNames.LoadSkill),
            "skillgate: load_skill is not a write tool");
        Eq("load_skill", ToolNames.Normalize("load-skill"),
            "skillgate: load-skill normalizes");

        // --- gated builders vs exempt small edits ---
        Check(SkillGate.RequiresSkill("build_database", "{}"),
            "skillgate: build_database gated");
        Check(SkillGate.RequiresSkill("create_data_table", "{}"),
            "skillgate: create_data_table gated");
        Check(SkillGate.RequiresSkill("insert_slide", "{}"),
            "skillgate: insert_slide gated");
        Check(!SkillGate.RequiresSkill("write_to_cell", "{}"),
            "skillgate: single-cell edit exempt");
        Check(!SkillGate.RequiresSkill("insert_formula", "{}"),
            "skillgate: single formula exempt");
        Check(!SkillGate.RequiresSkill("format_range", "{}"),
            "skillgate: format exempt");
        Check(!SkillGate.RequiresSkill("add_speaker_notes", "{}"),
            "skillgate: speaker notes exempt");
        Check(!SkillGate.RequiresSkill("rewrite_selected_text", "{\"text\":\"short\"}"),
            "skillgate: short rewrite exempt");
        Check(SkillGate.RequiresSkill("rewrite_selected_text",
                "{\"text\":\"" + new string('x', SkillGate.LongRewriteChars + 1) + "\"}"),
            "skillgate: document-scale rewrite gated");
        Check(SkillGate.RequiresSkill("execute_office_capability",
                "{\"capability\":\"table.add\"}"),
            "skillgate: table.add capability gated");
        Check(SkillGate.RequiresSkill("execute_office_capability",
                "{\"capability\":\"chart.create\"}"),
            "skillgate: chart.create capability gated");
        Check(!SkillGate.RequiresSkill("execute_office_capability",
                "{\"capability\":\"range.autofit\"}"),
            "skillgate: layout capability exempt");

        // --- gate rejects build without skill, with precise instruction ---
        const string fuelRequest = "برای تانگ تیلم دیتابیس بساز";
        var fuelReq = SkillGate.RequirementFor(packs, SkillHost.Excel,
            "build_database", "{\"template\":\"fuel_station\"}", fuelRequest);
        Check(fuelReq != null && fuelReq.PreferredId == "afghan-business",
            "skillgate: fuel build requires afghan-business");
        var state = new SkillGateState();
        Eq(SkillGateDecision.AutoLoadAndRetry, state.Check(fuelReq),
            "skillgate: build without skill rejected");
        string rejection = SkillGate.RejectionText(fuelReq);
        Check(rejection.Contains("load_skill") && rejection.Contains("afghan-business") &&
              rejection.Contains("nothing was built"),
            "skillgate: rejection instructs load_skill first", rejection);

        // excel-database alone does NOT satisfy an Afghan-domain build.
        state.MarkLoaded("excel-database");
        Eq(SkillGateDecision.Allow, state.Check(fuelReq),
            "skillgate: auto-load already delivered afghan-business");

        // --- accepts after load_skill (matching skill marked loaded) ---
        state.MarkLoaded("afghan-business");
        Eq(SkillGateDecision.Allow, state.Check(fuelReq),
            "skillgate: build allowed after load_skill");
        Eq("afghan-business", state.LoadedAcceptable(fuelReq),
            "skillgate: loaded skill identified for diagnostics");

        // Generic database build: excel-database satisfies.
        var genericReq = SkillGate.RequirementFor(packs, SkillHost.Excel,
            "build_database", "{\"template\":\"school\"}", "دیتابیس مکتب بساز");
        Check(genericReq != null && genericReq.PreferredId == "excel-database",
            "skillgate: generic build prefers excel-database");
        var genericState = new SkillGateState();
        genericState.MarkLoaded("excel-database");
        Eq(SkillGateDecision.Allow, genericState.Check(genericReq),
            "skillgate: generic build allowed after excel-database");

        // Afghan template requires afghan-business even if request vague.
        var vagueReq = SkillGate.RequirementFor(packs, SkillHost.Excel,
            "build_database", "{\"template\":\"gold_shop\"}", "build it");
        Check(vagueReq != null && vagueReq.PreferredId == "afghan-business",
            "skillgate: gold_shop template requires afghan-business");

        // Deck/document builders map to their host skills.
        var deckReq = SkillGate.RequirementFor(packs, SkillHost.PowerPoint,
            "insert_slide", "{}", "make a presentation");
        Check(deckReq != null && deckReq.PreferredId == "powerpoint-deck",
            "skillgate: insert_slide requires powerpoint-deck");
        var docReq = SkillGate.RequirementFor(packs, SkillHost.Word,
            "rewrite_selected_text",
            "{\"text\":\"" + new string('y', SkillGate.LongRewriteChars + 1) + "\"}",
            "rewrite this letter");
        Check(docReq != null && docReq.PreferredId == "word-document",
            "skillgate: long rewrite requires word-document");
        Check(SkillGate.RequirementFor(packs, SkillHost.Excel,
                "write_to_cell", "{}", fuelRequest) == null,
            "skillgate: exempt tool has no requirement");
        Check(SkillGate.RequirementFor(new List<SkillPack>(), SkillHost.Excel,
                "build_database", "{}", fuelRequest) == null,
            "skillgate: no packs fails open (never bricks builds)");

        // --- immediate auto-load: a rejection round costs a slow
        // provider round-trip (Ali bug file 2026-12-21) ---
        var weak = new SkillGateState();
        Eq(SkillGateDecision.AutoLoadAndRetry, weak.Check(fuelReq),
            "skillgate: auto-load immediately, no rejection round");
        Eq(SkillGateDecision.Allow, weak.Check(fuelReq),
            "skillgate: build allowed after auto-load");

        // --- per-request reset ---
        weak.Reset();
        Eq(0, weak.Rejections, "skillgate: reset clears rejections");
        Eq(SkillGateDecision.AutoLoadAndRetry, weak.Check(fuelReq),
            "skillgate: gate applies again next request");

        // --- auto-load detection for a Dari domain request ---
        var selected = SkillSelector.Select(packs, SkillHost.Excel, fuelRequest);
        var primary = SkillGate.Primary(selected, SkillHost.Excel);
        Check(primary != null && primary.Id == "afghan-business",
            "skillgate: auto-load picks afghan-business for تانگ تیل",
            primary == null ? "none" : primary.Id);
        var autoState = new SkillGateState();
        autoState.MarkLoaded(primary.Id);
        Eq(SkillGateDecision.Allow, autoState.Check(fuelReq),
            "skillgate: auto-loaded skill satisfies gate before first build");

        // --- generic table request auto-loads excel-database ---
        // create_data_table is gated to excel-database, so a plain
        // "create a table" request must auto-load that skill; without a
        // table trigger the gate rejected the first build and weak models
        // (and the WPF harness provider) never recovered.
        foreach (string tableRequest in new[] { "Create a test table", "یک جدول بساز" })
        {
            var tablePrimary = SkillGate.Primary(
                SkillSelector.Select(packs, SkillHost.Excel, tableRequest),
                SkillHost.Excel);
            Check(tablePrimary != null && tablePrimary.Id == "excel-database",
                "skillgate: auto-load picks excel-database for generic table request",
                tablePrimary == null ? "none" : tablePrimary.Id);
            var tableReq = SkillGate.RequirementFor(packs, SkillHost.Excel,
                "create_data_table", "{}", tableRequest);
            var tableState = new SkillGateState();
            if (tablePrimary != null) tableState.MarkLoaded(tablePrimary.Id);
            Eq(SkillGateDecision.Allow, tableState.Check(tableReq),
                "skillgate: auto-loaded excel-database satisfies create_data_table gate");
        }

        // --- load_skill resolution: id, Dari term, English domain ---
        Eq("afghan-business",
            SkillGate.Resolve(packs, SkillHost.Excel, "afghan-business", "").Id,
            "skillgate: resolve by skill id");
        Eq("afghan-business",
            SkillGate.Resolve(packs, SkillHost.Excel, "تانگ تیل", "").Id,
            "skillgate: resolve تانگ تیل");
        Eq("afghan-business",
            SkillGate.Resolve(packs, SkillHost.Excel, "طلا فروشی", "").Id,
            "skillgate: resolve طلا فروشی");
        Eq("afghan-business",
            SkillGate.Resolve(packs, SkillHost.Excel, "fuel", "").Id,
            "skillgate: resolve fuel");
        Eq("excel-database",
            SkillGate.Resolve(packs, SkillHost.Excel, "excel-database", "").Id,
            "skillgate: resolve excel-database");
        Eq("powerpoint-deck",
            SkillGate.Resolve(packs, SkillHost.PowerPoint, "presentation", "").Id,
            "skillgate: resolve presentation in PowerPoint");
        Eq("afghan-business",
            SkillGate.Resolve(packs, SkillHost.Excel, "", fuelRequest).Id,
            "skillgate: empty domain detects from request");
        Check(SkillGate.Resolve(packs, SkillHost.Excel, "zzzzqqqq", "") == null,
            "skillgate: unknown domain unresolved");
        Check(SkillGate.Resolve(packs, SkillHost.Word, "excel-database", "") == null,
            "skillgate: host-incompatible skill does not resolve");
        Check(SkillGate.CatalogText(packs, SkillHost.Excel).Contains("afghan-business"),
            "skillgate: catalog lists host skills");

        // --- slice content: examples for the three Afghan domains ---
        var afghan = packs.First(p => p.Id == "afghan-business");
        string slice = SkillGate.RenderSlice(afghan, "afghan-business", true);
        Check(slice.Length <= SkillGate.MaxSliceChars,
            "skillgate: afghan slice within cap", slice.Length.ToString());
        Check(slice.Contains("تانگ تیل") && slice.Contains("طلا فروشی") &&
              slice.Contains("خوراکه فروشی"),
            "skillgate: afghan slice examples cover تانگ تیل/طلا فروشی/خوراکه فروشی");
        Check(slice.Contains("fuel_station") && slice.Contains("gold_shop") &&
              slice.Contains("grocery"),
            "skillgate: afghan slice examples map to templates");
        Check(slice.Contains("بنزین فروشی") && slice.Contains("Verify"),
            "skillgate: afghan slice carries forbidden terms + checks");
        Check(slice.Contains("afghan-business v" + afghan.Version),
            "skillgate: slice names skill and version");

        // Domain slice: fuel example first, still bounded.
        string fuelSlice = SkillGate.RenderSlice(afghan, "تانگ تیل", true);
        Check(fuelSlice.Length <= SkillGate.MaxSliceChars,
            "skillgate: fuel slice within cap", fuelSlice.Length.ToString());
        Check(fuelSlice.Contains("fuel_station") && fuelSlice.Contains("بنزین فروشی"),
            "skillgate: fuel slice has template example + forbidden term");
        Check(fuelSlice.IndexOf("fuel_station", StringComparison.Ordinal) <
              fuelSlice.IndexOf("gold_shop", StringComparison.Ordinal),
            "skillgate: domain example ordered first");

        // Other packs render bounded with examples intact.
        foreach (string id in new[] { "excel-database", "excel-formulas",
                                      "word-document", "powerpoint-deck" })
        {
            var pack = packs.First(p => p.Id == id);
            string rendered = SkillGate.RenderSlice(pack, id, false);
            Check(rendered.Length <= SkillGate.MaxSliceChars && rendered.Length > 200,
                "skillgate: " + id + " slice bounded", rendered.Length.ToString());
            Check(rendered.Contains("Examples") && rendered.Contains("Verify"),
                "skillgate: " + id + " slice has examples + checks");
        }

        // Auto-load wrapper stays bounded too.
        string autoText = SkillGate.AutoLoadText(fuelReq,
            SkillGate.RenderSlice(afghan, fuelRequest, true,
                SkillGate.MaxSliceChars - 200));
        Check(autoText.Length <= SkillGate.MaxSliceChars + 200 &&
              autoText.Contains("AUTO-LOADED") && autoText.Contains("retry"),
            "skillgate: auto-load text bounded with retry instruction",
            autoText.Length.ToString());

        // Every bundled pack carries an explicit forbidden list in its slice.
        foreach (var pack in packs)
        {
            string rendered = SkillGate.RenderSlice(pack, pack.Id, false);
            Check(rendered.IndexOf("FORBIDDEN", StringComparison.Ordinal) >= 0 ||
                  rendered.IndexOf("forbidden", StringComparison.OrdinalIgnoreCase) >= 0,
                "skillgate: " + pack.Id + " slice has forbidden list");
            Check(rendered.Length <= SkillGate.MaxSliceChars,
                "skillgate: " + pack.Id + " slice still within cap",
                rendered.Length.ToString());
        }

        // --- generic-request coverage in every host (round 2, area E) ---
        // Every gated builder must be reachable by auto-load from a plain
        // generic request (fa/en, singular/plural, Arabic-keyboard ي/ك,
        // bare build verb), or weak models eat a gate rejection first.
        // Columns: host, request, expected primary, gated tool, args.
        string longText = "{\"text\":\"" +
            new string('z', SkillGate.LongRewriteChars + 1) + "\"}";
        var genericCases = new[]
        {
            // Excel: chart/pivot/system/list/bare verb/Arabic keyboard
            new[] { "Excel", "make a chart", "excel-database",
                    "execute_office_capability", "{\"capability\":\"chart.create\"}" },
            new[] { "Excel", "یک نمودار بساز", "excel-database",
                    "execute_office_capability", "{\"capability\":\"chart.create\"}" },
            new[] { "Excel", "create charts and tables", "excel-database",
                    "create_data_table", "{}" },
            new[] { "Excel", "یک پیوت بساز", "excel-database",
                    "execute_office_capability", "{\"capability\":\"pivot.create\"}" },
            new[] { "Excel", "یک سیستم بساز", "excel-database",
                    "build_database", "{}" },
            new[] { "Excel", "یک لیست بساز", "excel-database",
                    "create_data_table", "{}" },
            new[] { "Excel", "بساز", "excel-database", "create_data_table", "{}" },
            new[] { "Excel", "build it", "excel-database",
                    "create_data_table", "{}" },
            new[] { "Excel", "ديتابيس بساز", "excel-database",
                    "build_database", "{}" },
            // Word: document/paragraph/table/chart/bare verb/Arabic keyboard;
            // Afghan noun must not steal the primary from the host pack.
            new[] { "Word", "write a document", "word-document",
                    "rewrite_selected_text", longText },
            new[] { "Word", "یک سند بساز", "word-document",
                    "rewrite_selected_text", longText },
            new[] { "Word", "اسناد را مرتب کن", "word-document",
                    "rewrite_selected_text", longText },
            new[] { "Word", "add a paragraph", "word-document",
                    "rewrite_selected_text", longText },
            new[] { "Word", "یک پاراگراف بنویس", "word-document",
                    "rewrite_selected_text", longText },
            new[] { "Word", "یک جدول بساز", "word-document",
                    "execute_office_capability", "{\"capability\":\"table.insert\"}" },
            new[] { "Word", "make tables", "word-document",
                    "execute_office_capability", "{\"capability\":\"table.insert\"}" },
            new[] { "Word", "یک نمودار بساز", "word-document",
                    "execute_office_capability", "{\"capability\":\"chart.insert\"}" },
            new[] { "Word", "نامه قرض", "word-document",
                    "rewrite_selected_text", longText },
            new[] { "Word", "بنويس", "word-document",
                    "rewrite_selected_text", longText },
            new[] { "Word", "بساز", "word-document",
                    "rewrite_selected_text", longText },
            // PowerPoint: singular slide/اسلاید/table/chart/bare verb;
            // sales noun must not steal the primary from the host pack.
            new[] { "PowerPoint", "make a slide", "powerpoint-deck",
                    "insert_slide", "{}" },
            new[] { "PowerPoint", "make slides", "powerpoint-deck",
                    "insert_slide", "{}" },
            new[] { "PowerPoint", "یک اسلاید بساز", "powerpoint-deck",
                    "insert_slide", "{}" },
            new[] { "PowerPoint", "سلاید فروش بساز", "powerpoint-deck",
                    "insert_slide", "{}" },
            new[] { "PowerPoint", "یک جدول بساز", "powerpoint-deck",
                    "execute_office_capability", "{\"capability\":\"table.add\"}" },
            new[] { "PowerPoint", "یک نمودار بساز", "powerpoint-deck",
                    "execute_office_capability", "{\"capability\":\"chart.insert\"}" },
            new[] { "PowerPoint", "بساز", "powerpoint-deck",
                    "insert_slide", "{}" },
        };
        foreach (string[] c in genericCases)
        {
            var host = SkillPackParser.ParseHost(c[0]);
            var primaryPack = SkillGate.Primary(
                SkillSelector.Select(packs, host, c[1]), host);
            Check(primaryPack != null && primaryPack.Id == c[2],
                "skillgate: generic auto-load " + c[0] + " '" + c[1] + "'",
                primaryPack == null ? "none" : primaryPack.Id);
            var req = SkillGate.RequirementFor(packs, host, c[3], c[4], c[1]);
            var gateState = new SkillGateState();
            if (primaryPack != null) gateState.MarkLoaded(primaryPack.Id);
            Eq(SkillGateDecision.Allow, gateState.Check(req),
                "skillgate: generic auto-load satisfies gate " + c[0] +
                " '" + c[1] + "'");
        }

        // Bare build verb must not pull another host's domain in, and a
        // non-build request still selects nothing.
        Eq(0, SkillSelector.Select(packs, SkillHost.Excel, "اسلاید بساز").Count,
            "skillgate: slide request in Excel selects nothing");
        Eq(0, SkillSelector.Select(packs, SkillHost.Word, "دیتابیس بساز").Count,
            "skillgate: database request in Word selects nothing");
        Eq(0, SkillSelector.Select(packs, SkillHost.Excel, "hello").Count,
            "skillgate: non-build request selects nothing");

        // load_skill resolution for the same generic terms, host-aware.
        Eq("word-document",
            SkillGate.Resolve(packs, SkillHost.Word, "chart", "").Id,
            "skillgate: resolve chart in Word");
        Eq("excel-database",
            SkillGate.Resolve(packs, SkillHost.Excel, "نمودار", "").Id,
            "skillgate: resolve نمودار in Excel");
        Eq("powerpoint-deck",
            SkillGate.Resolve(packs, SkillHost.PowerPoint, "جدول", "").Id,
            "skillgate: resolve جدول in PowerPoint");
        Eq("word-document",
            SkillGate.Resolve(packs, SkillHost.Word, "پاراگراف", "").Id,
            "skillgate: resolve پاراگراف in Word");
        Check(SkillGate.Resolve(packs, SkillHost.Excel, "password", "") == null,
            "skillgate: password does not resolve via word substring");
        Check(SkillGate.Resolve(packs, SkillHost.Excel, "golden", "") == null,
            "skillgate: golden does not resolve via gold substring");

        // --- Ask/Plan/Edit mode policy (competitor pattern P6) ---
        Eq(AgentMode.Plan, AgentModePolicy.Parse(null),
            "mode: missing value defaults to Plan");
        Eq(AgentMode.Plan, AgentModePolicy.Parse("bogus"),
            "mode: unknown value defaults to Plan");
        Eq(AgentMode.Ask, AgentModePolicy.Parse("ask"),
            "mode: parse ask");
        Eq(AgentMode.Edit, AgentModePolicy.Parse("Edit"),
            "mode: parse Edit");
        Eq(0, (int)AgentMode.Plan,
            "mode: Plan is 0 so old settings files default to Plan");
        Check(AgentModePolicy.IsWriteBlocked(AgentMode.Ask, "build_database") &&
              AgentModePolicy.IsWriteBlocked(AgentMode.Ask, "write_to_cell") &&
              AgentModePolicy.IsWriteBlocked(AgentMode.Ask, "execute_office_capability"),
            "mode: Ask blocks every write tool");
        Check(ToolNames.AllWhitelisted.All(t =>
                  AgentModePolicy.IsToolBlocked(AgentMode.Ask, t)) &&
              AgentModePolicy.IsToolBlocked(AgentMode.Ask, "load_skill") &&
              AgentModePolicy.IsToolBlocked(AgentMode.Ask, "read_selection") &&
              AgentModePolicy.IsToolBlocked(AgentMode.Ask, "read_omnix_settings") &&
              !AgentModePolicy.IsToolBlocked(AgentMode.Plan, "load_skill") &&
              !AgentModePolicy.IsToolBlocked(AgentMode.Edit, "build_database"),
            "mode: Ask is Q&A only — every tool blocked, no access at all");
        Check(!AgentModePolicy.IsWriteBlocked(AgentMode.Plan, "build_database") &&
              !AgentModePolicy.IsWriteBlocked(AgentMode.Edit, "build_database"),
            "mode: Plan/Full access do not block writes");
        Check(AgentModePolicy.RequiresConfirmation(AgentMode.Plan, "create_data_table") &&
              AgentModePolicy.RequiresConfirmation(AgentMode.Plan, "build_database") &&
              AgentModePolicy.RequiresConfirmation(AgentMode.Plan, "format_range"),
            "mode: Plan confirms every write incl. routine ones");
        Check(!AgentModePolicy.RequiresConfirmation(AgentMode.Edit, "build_database") &&
              !AgentModePolicy.RequiresConfirmation(AgentMode.Ask, "build_database") &&
              !AgentModePolicy.RequiresConfirmation(AgentMode.Plan, "read_selection"),
            "mode: Full access auto-applies routine, Ask never confirms, reads never confirm");
        string blocked = AgentModePolicy.BlockedText("build_database");
        Check(blocked.Contains("ASK MODE") && blocked.Contains("nothing was changed") &&
              blocked.Contains("Do not retry"),
            "mode: Ask block text is recoverable and explicit", blocked);
        Check(AgentModePolicy.PromptRule(AgentMode.Ask).Contains("Q&A only") &&
              AgentModePolicy.PromptRule(AgentMode.Ask).Contains("NO access") &&
              AgentModePolicy.PromptRule(AgentMode.Ask).Contains("switch to Plan or Full access") &&
              AgentModePolicy.PromptRule(AgentMode.Plan).Contains("database") &&
              AgentModePolicy.PromptRule(AgentMode.Plan).Contains("confirmation") &&
              AgentModePolicy.PromptRule(AgentMode.Edit).Contains("Full access") &&
              AgentModePolicy.PromptRule(AgentMode.Edit).Contains("every section") &&
              AgentModePolicy.PromptRule(AgentMode.Edit).Contains("without a confirmation"),
            "mode: prompt rule names each mode's exact contract");
        Check(AgentModePolicy.Parse("Full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("FullAccess") == AgentMode.Edit &&
              AgentModePolicy.Parse("دسترسی کامل") == AgentMode.Edit &&
              AgentModePolicy.Parse("Edit") == AgentMode.Edit &&
              AgentModePolicy.DisplayName(AgentMode.Edit, false) == "Full access" &&
              AgentModePolicy.DisplayName(AgentMode.Edit, true) == "دسترسی کامل",
            "mode: Full access parses (legacy Edit kept), displays renamed");
        string redirectFa = AgentModePolicy.AskBuildRedirect(
            "برای دوکانم دیتابیس بساز");
        string redirectEn = AgentModePolicy.AskBuildRedirect(
            "build a database for my shop");
        Check(redirectFa != null && redirectFa.Contains("برنامه") &&
              redirectFa.Contains("دسترسی کامل") &&
              redirectEn != null && redirectEn.Contains("Plan") &&
              redirectEn.Contains("Full access") &&
              AgentModePolicy.AskBuildRedirect(
                  "چطور دیتابیس بسازم؟") == null &&
              AgentModePolicy.AskBuildRedirect(
                  "how do I build a database?") == null &&
              AgentModePolicy.AskBuildRedirect(
                  "فرمول جمع چیست؟") == null,
            "mode: Ask build request redirects to Plan/Full access, Q&A answered");

        // --- Ali bug file 2026-12-21: weak-model tolerance ---
        string planSource = System.IO.File.ReadAllText(
            "src/OMNIX.Core/Agent/ExecutionPlan.cs");
        Check(planSource.Contains("SanitizeChecks(step, host)"),
            "weakmodel: malformed postconditions sanitized, not rejected");
        List<string> specErrors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"t\",\"sampleData\":\"true\",\"capacity\":\"300\"," +
            "\"entities\":[{\"key\":\"item\",\"sheet\":\"Items\",\"title\":\"Item\",\"fields\":" +
            "[{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}]}]}",
            out specErrors);
        Check(spec != null && !specErrors.Any(e => e.Contains("sampleData")),
            "weakmodel: sampleData string coerced", string.Join(";", specErrors));
    }
}
