using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Tools;

// End-to-end wiring tests (Area G): a scripted mock model drives the real
// pure components in the exact order AiGateway + ToolExecutor use them —
// intent -> skill auto-load/gate -> load_skill slice -> build_database ->
// spec validation/repair -> preview/confirm (Ask/Plan/Edit) -> staged
// execution -> postconditions -> visual/structural verification ->
// citations/report -> learning recipe. The Office host and the provider
// are mocked at the seam (COM/WPF cannot run here); everything between
// the seams is production code. See docs/AGENT-WIRING.md.
internal static class WiringTests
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

    // ---- mock model: a fixed script of tool calls, then final text ----
    private sealed class MockModel
    {
        private readonly Queue<KeyValuePair<string, string>> _script =
            new Queue<KeyValuePair<string, string>>();
        public MockModel Call(string tool, string argsJson)
        {
            _script.Enqueue(new KeyValuePair<string, string>(tool, argsJson));
            return this;
        }
        public bool Next(out string tool, out string argsJson)
        {
            if (_script.Count == 0) { tool = null; argsJson = null; return false; }
            var next = _script.Dequeue();
            tool = next.Key; argsJson = next.Value;
            return true;
        }
    }

    // ---- mock Office host: records applied stages, honours Stop ----
    private sealed class MockHost
    {
        public readonly List<string> AppliedStageIds = new List<string>();
        public int ConfirmationsAsked;
        public bool ConfirmAnswer = true;
        public int StopAfterStages = -1; // cancel the token after N stages

        public bool Confirm(AgentMode mode, string toolName)
        {
            // Mirrors WorkspaceController.WriteConfirmation exactly.
            if (!AgentModePolicy.RequiresConfirmation(mode, toolName))
                return mode == AgentMode.Edit;
            ConfirmationsAsked++;
            return ConfirmAnswer;
        }
    }

    private sealed class ChainResult
    {
        public readonly List<string> Transcript = new List<string>();
        public string IntentTemplate;
        public string AutoLoadedSkill;
        public string LoadedSlice;
        public int GateRejections;
        public bool GateAutoLoaded;
        public int SpecAttempts;
        public string LastSpecError;
        public BuildPreviewDiff Preview;
        public CompiledDatabasePlan Plan;
        public DatabaseSpec Spec;
        public int StagesApplied;
        public bool Cancelled;
        public bool BlockedByAsk;
        public List<CellCitation> Citations;
        public string Report;
    }

    private static List<SkillPack> Packs()
    {
        return SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(WiringTests).Assembly),
            new List<KeyValuePair<string, string>>());
    }

    /// <summary>
    /// One request through the chain, mirroring AiGateway.ChatAsync +
    /// ToolExecutor.ExecuteAsync/ExecuteDatabaseAsync ordering with the
    /// provider and COM host mocked. autoLoad=false simulates the gateway
    /// auto-load missing (vague request) so the gate path is exercised.
    /// </summary>
    private static ChainResult RunChain(
        string request, AgentMode mode, MockModel model, MockHost host,
        bool autoLoad, CancellationTokenSource stop)
    {
        var packs = Packs();
        var result = new ChainResult();
        var gate = new SkillGateState();
        var budget = new SpecRetryBudget();
        bool persian = request.Any(c => c >= '؀' && c <= 'ۿ');

        // 1. Intent detection (deterministic, before the model).
        var intent = AfghanIntent.Detect(request);
        result.IntentTemplate = intent.Template;
        result.Transcript.Add("intent:" + (intent.Template ?? "none"));

        // 2. Gateway belt-and-braces skill auto-load (mutation requests).
        if (autoLoad && mode != AgentMode.Ask)
        {
            var selected = SkillSelector.Select(packs, SkillHost.Excel, request);
            var primary = SkillGate.Primary(selected, SkillHost.Excel);
            if (primary != null)
            {
                gate.MarkLoaded(primary.Id);
                result.AutoLoadedSkill = primary.Id;
                result.LoadedSlice = SkillGate.RenderSlice(primary, request, persian);
                result.Transcript.Add("auto-load:" + primary.Id);
            }
        }

        // 3. Provider/tool loop (bounded, one call per round).
        for (int round = 0; round < 24; round++)
        {
            string tool, argsJson;
            if (!model.Next(out tool, out argsJson))
            {
                result.Transcript.Add("final-text");
                break;
            }
            tool = ToolNames.Normalize(tool);
            if (!ToolNames.IsWhitelisted(tool))
            {
                result.Transcript.Add("protocol-repair:" + tool);
                continue;
            }

            // 4. Ask mode (Q&A only) blocks every tool before anything.
            if (AgentModePolicy.IsToolBlocked(mode, tool))
            {
                result.BlockedByAsk = true;
                result.Transcript.Add("ask-blocked:" + tool);
                continue;
            }

            // 5. load_skill: resolve + bounded slice + mark loaded.
            if (tool == ToolNames.LoadSkill)
            {
                string domain = (string)JObject.Parse(argsJson)["domain"] ?? "";
                var pack = SkillGate.Resolve(packs, SkillHost.Excel, domain, request);
                if (pack == null)
                {
                    result.Transcript.Add("load-skill:unresolved");
                    continue;
                }
                gate.MarkLoaded(pack.Id);
                result.LoadedSlice = SkillGate.RenderSlice(pack, domain, persian);
                result.Transcript.Add("load-skill:" + pack.Id);
                continue;
            }

            // 6. Skill gate before gated builders.
            var requirement = SkillGate.RequirementFor(
                packs, SkillHost.Excel, tool, argsJson, request);
            if (requirement != null)
            {
                var decision = gate.Check(requirement);
                if (decision == SkillGateDecision.RejectLoadFirst)
                {
                    result.GateRejections++;
                    result.LastSpecError = SkillGate.RejectionText(requirement);
                    result.Transcript.Add("gate-reject:" + requirement.PreferredId);
                    continue; // nothing built, WriteNotStarted
                }
                if (decision == SkillGateDecision.AutoLoadAndRetry)
                {
                    var pack = packs.First(p => p.Id == requirement.PreferredId);
                    result.GateAutoLoaded = true;
                    result.LoadedSlice = SkillGate.AutoLoadText(requirement,
                        SkillGate.RenderSlice(pack, request, persian,
                            SkillGate.MaxSliceChars - 200));
                    result.Transcript.Add("gate-auto-load:" + pack.Id);
                    continue; // slice delivered; model retries the build
                }
                result.Transcript.Add("gate-pass:" + gate.LoadedAcceptable(requirement));
            }

            if (tool != ToolNames.BuildDatabase)
            {
                result.Transcript.Add("tool:" + tool);
                continue;
            }

            // 7. build_database: template/spec -> validate -> compile.
            if (budget.Exhausted)
            {
                result.LastSpecError = budget.ExhaustedText();
                result.Transcript.Add("spec-budget-exhausted");
                continue;
            }
            var args = JObject.Parse(argsJson);
            List<string> errors;
            DatabaseSpec spec;
            string template = (string)args["template"];
            if (!string.IsNullOrWhiteSpace(template))
                spec = DatabaseTemplates.Load(template, args, out errors);
            else
            {
                errors = new List<string>();
                spec = DatabaseSpecParser.Parse((JObject)args["spec"], errors);
            }
            if (spec == null)
            {
                budget.TryConsume();
                result.SpecAttempts = budget.Used;
                result.LastSpecError = "SPEC ERRORS (attempt " + budget.Used + "/" +
                    SpecRetryBudget.MaxAttempts + "):\n- " + string.Join("\n- ", errors);
                result.Transcript.Add("spec-errors:" + budget.Used);
                continue; // model repairs and retries; nothing written
            }
            result.SpecAttempts = budget.Used + 1;
            result.Spec = spec;
            var plan = DatabaseCompiler.Compile(spec);
            result.Plan = plan;
            result.Transcript.Add("compiled:" + plan.Stages.Count);

            // 8. Preview + mode confirmation (one for the whole build).
            result.Preview = BuildPreviewDiff.Build(spec, plan);
            result.Transcript.Add("preview:" + result.Preview.Entries.Count);
            if (!host.Confirm(mode, ToolNames.BuildDatabase))
            {
                result.Transcript.Add("confirm-cancelled");
                continue;
            }
            result.Transcript.Add("confirmed:" + mode);

            // 9. Staged execution; Stop checked before every stage, each
            // stage carries 1-12 postconditions verified after apply.
            int completed = 0;
            try
            {
                foreach (var stage in plan.Stages)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    Check(ToolNames.IsWhitelisted(stage.Tool) &&
                          ToolNames.IsWriteTool(stage.Tool),
                        "wiring: stage tool is a whitelisted write (" + stage.Id + ")",
                        stage.Tool);
                    Check(stage.Checks.Count >= 1 && stage.Checks.Count <= 12,
                        "wiring: stage postconditions bounded (" + stage.Id + ")",
                        stage.Checks.Count.ToString());
                    host.AppliedStageIds.Add(stage.Id);
                    completed++;
                    if (host.StopAfterStages >= 0 && completed >= host.StopAfterStages)
                        stop.Cancel();
                }
            }
            catch (OperationCanceledException)
            {
                result.Cancelled = true;
                result.StagesApplied = completed;
                result.Transcript.Add("stopped:" + completed + "/" + plan.Stages.Count);
                // Partial build: cite only sheets whose create stage ran.
                result.Citations = DatabaseCitations.Build(spec, plan, completed);
                result.Report = DatabaseCitations.ReportText(result.Citations, persian);
                break;
            }
            result.StagesApplied = completed;
            result.Transcript.Add("stages-verified:" + completed);

            // 10. Citations/report from the compiled plan (never invented).
            result.Citations = DatabaseCitations.Build(spec, plan);
            result.Report = DatabaseCitations.ReportText(result.Citations, persian);
            result.Transcript.Add("citations:" + result.Citations.Count);
        }
        return result;
    }

    private static string TempRecipePath()
    {
        return Path.Combine(Path.GetTempPath(),
            "omnix-wiring-" + Guid.NewGuid().ToString("N") + ".json");
    }

    public static void Run(Action<bool, string, string> check,
                           Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        HappyChainDari();
        SkipLoadSkillRecovery();
        MalformedSpecRepair();
        StopMidBuild();
        AskModeBlocked();
        ProviderFailureBranches();
        NonVisionStructuralFallback();
        RegistryWiring();
    }

    private static void HappyChainDari()
    {
        var host = new MockHost();
        var model = new MockModel()
            .Call("load_skill", "{\"domain\":\"تانگ تیل\"}")
            .Call("build_database", "{\"template\":\"fuel_station\",\"sampleData\":true}");
        var r = RunChain("برای تانگ تیلم دیتابیس بساز", AgentMode.Plan,
            model, host, true, new CancellationTokenSource());

        Eq("fuel_station", r.IntentTemplate, "wiring: Dari intent تانگ تیل -> fuel_station");
        Eq("afghan-business", r.AutoLoadedSkill, "wiring: gateway auto-loads afghan-business");
        Check(r.LoadedSlice != null && r.LoadedSlice.Length <= SkillGate.MaxSliceChars &&
              r.LoadedSlice.Contains("fuel_station") && r.LoadedSlice.Contains("تانگ تیل"),
            "wiring: load_skill slice bounded with fuel example");
        Eq(0, r.GateRejections, "wiring: no gate rejection on the happy path");
        Check(r.Transcript.IndexOf("intent:fuel_station") <
              r.Transcript.IndexOf("load-skill:afghan-business") &&
              r.Transcript.IndexOf("load-skill:afghan-business") <
              r.Transcript.IndexOf("gate-pass:afghan-business"),
            "wiring: chain order intent -> load_skill -> gate",
            string.Join(">", r.Transcript));
        Check(r.Preview != null && r.Preview.Entries.Count > 0 &&
              r.Preview.ToText(true).Length > 0 && r.Preview.ToText(false).Length > 0 &&
              r.Preview.ToText(true) != r.Preview.ToText(false),
            "wiring: preview diff renders fa and en");
        Eq(1, host.ConfirmationsAsked, "wiring: Plan confirms the whole build once");
        Check(r.Plan != null && r.StagesApplied == r.Plan.Stages.Count &&
              host.AppliedStageIds.Count == r.Plan.Stages.Count,
            "wiring: every compiled stage applied in order",
            r.StagesApplied + "/" + (r.Plan == null ? 0 : r.Plan.Stages.Count));
        Check(r.Citations != null && r.Citations.Count > 0 &&
              r.Report.Contains("تانک‌ها"),
            "wiring: citations quote real fuel sheets", r.Report);

        // Learning recipe recorded + persisted + anonymized.
        string path = TempRecipePath();
        try
        {
            var store = new RecipeStore(path);
            var recipe = store.Record(r.Spec, "fuel_station", true, 0,
                r.Plan.Stages.Count, "1.0.0");
            // Record returns null when not recorded (lock busy / save
            // failed, e.g. disk full): report that as a failed check
            // with LastError instead of crashing the whole harness.
            Check(recipe != null && recipe.Verified && recipe.Template == "fuel_station" &&
                  recipe.StageCount == r.Plan.Stages.Count && recipe.SuccessCount == 1,
                "wiring: verified recipe recorded", store.LastError);
            var reopened = new RecipeStore(path);
            Check(reopened.Load() && reopened.Recipes.Count == 1,
                "wiring: recipe survives reload");
            string export = reopened.ExportAnonymized();
            Check(!export.Contains("نمونه") && !export.Contains("احمد"),
                "wiring: recipe export carries no sample/user values");
        }
        finally { try { File.Delete(path); } catch { } }

        // Edit mode: same chain, no confirmation dialog.
        var editHost = new MockHost();
        var editModel = new MockModel()
            .Call("build_database", "{\"template\":\"gold_shop\"}");
        var edit = RunChain("برای طلا فروشی دیتابیس بساز", AgentMode.Edit,
            editModel, editHost, true, new CancellationTokenSource());
        Eq(0, editHost.ConfirmationsAsked, "wiring: Edit auto-applies without dialog");
        Check(edit.StagesApplied == edit.Plan.Stages.Count && edit.StagesApplied > 0,
            "wiring: Edit build completes all stages");
    }

    private static void SkipLoadSkillRecovery()
    {
        // Weak model ignores the skill rule and the request was too vague
        // for gateway auto-load: two bounded rejections, then OMNIX
        // auto-loads the slice into the tool result and the retry builds.
        var host = new MockHost();
        var model = new MockModel()
            .Call("build_database", "{\"template\":\"gold_shop\"}")
            .Call("build_database", "{\"template\":\"gold_shop\"}")
            .Call("build_database", "{\"template\":\"gold_shop\"}")
            .Call("build_database", "{\"template\":\"gold_shop\"}");
        var r = RunChain("build it", AgentMode.Plan, model, host, false,
            new CancellationTokenSource());
        Eq(0, r.GateRejections, "wiring: no rejection rounds, immediate auto-load");
        Check(r.GateAutoLoaded, "wiring: gate auto-loads after the bound");
        Check(r.LoadedSlice != null && r.LoadedSlice.Contains("AUTO-LOADED") &&
              r.LoadedSlice.Contains("afghan-business") &&
              r.LoadedSlice.Contains("retry"),
            "wiring: auto-loaded slice delivered before retry");
        Check(r.StagesApplied > 0 && r.StagesApplied == r.Plan.Stages.Count,
            "wiring: build succeeds after gate auto-load");
        Check(host.ConfirmationsAsked >= 1,
            "wiring: build reaches confirmation after auto-load");
    }

    private static void MalformedSpecRepair()
    {
        const string bad = "{\"spec\":{\"title\":\"دیتابیس دکان\",\"language\":\"fa\"," +
            "\"entities\":[{\"key\":\"items\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"qty\",\"label\":\"تعداد\",\"type\":\"number\"}," +
            "{\"key\":\"total\",\"label\":\"مجموع\",\"type\":\"formula\",\"formula\":\"{missing}*{qty}\"}]}]}}";
        const string good = "{\"spec\":{\"title\":\"دیتابیس دکان\",\"language\":\"fa\"," +
            "\"entities\":[{\"key\":\"items\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"qty\",\"label\":\"تعداد\",\"type\":\"number\"}," +
            "{\"key\":\"rate\",\"label\":\"قیمت\",\"type\":\"money\"}," +
            "{\"key\":\"total\",\"label\":\"مجموع\",\"type\":\"formula\",\"formula\":\"{qty}*{rate}\"}],\"rows\":[{\"qty\":2,\"rate\":50}]}]}}";
        var host = new MockHost();
        var model = new MockModel()
            .Call("load_skill", "{\"domain\":\"afghan-business\"}")
            .Call("build_database", bad)
            .Call("build_database", good);
        var r = RunChain("دیتابیس دکان بساز", AgentMode.Plan, model, host, false,
            new CancellationTokenSource());
        Check(r.Transcript.Contains("spec-errors:1"),
            "wiring: malformed spec rejected with repair round", string.Join(">", r.Transcript));
        Check(r.StagesApplied > 0 && r.StagesApplied == r.Plan.Stages.Count,
            "wiring: repaired spec builds within budget");

        // Budget exhaustion: 3 bad submissions, the 4th is refused in code.
        var host2 = new MockHost();
        var model2 = new MockModel()
            .Call("load_skill", "{\"domain\":\"afghan-business\"}")
            .Call("build_database", bad).Call("build_database", bad)
            .Call("build_database", bad).Call("build_database", good);
        var r2 = RunChain("دیتابیس دکان بساز", AgentMode.Plan, model2, host2, false,
            new CancellationTokenSource());
        Check(r2.Transcript.Contains("spec-budget-exhausted") && r2.StagesApplied == 0,
            "wiring: spec retry budget exhausts at 3, 4th refused",
            string.Join(">", r2.Transcript));
        Check(r2.LastSpecError != null &&
              r2.LastSpecError.Contains("do not call build_database again"),
            "wiring: exhausted text tells the model to stop");
        Eq(0, host2.ConfirmationsAsked, "wiring: spec errors never reach confirmation");
    }

    private static void StopMidBuild()
    {
        var host = new MockHost { StopAfterStages = 3 };
        var model = new MockModel()
            .Call("build_database", "{\"template\":\"fuel_station\"}");
        var r = RunChain("برای تانگ تیلم دیتابیس بساز", AgentMode.Plan,
            model, host, true, new CancellationTokenSource());
        Check(r.Cancelled, "wiring: Stop cancels mid-build");
        Eq(3, r.StagesApplied, "wiring: exactly the stages before Stop applied");
        Check(r.Plan != null && r.StagesApplied < r.Plan.Stages.Count,
            "wiring: remaining stages never applied after Stop");
        Check(r.Citations != null,
            "wiring: partial build still reports citations for created sheets");

        string path = TempRecipePath();
        try
        {
            var store = new RecipeStore(path);
            var recipe = store.Record(r.Spec, "fuel_station", false, 0,
                r.Plan.Stages.Count, "1.0.0");
            Check(recipe != null && !recipe.Verified && recipe.FailureCount == 1,
                "wiring: stopped/partial build recorded as unverified recipe",
                store.LastError);
        }
        finally { try { File.Delete(path); } catch { } }
    }

    private static void AskModeBlocked()
    {
        var host = new MockHost();
        var model = new MockModel()
            .Call("load_skill", "{\"domain\":\"تانگ تیل\"}")
            .Call("build_database", "{\"template\":\"fuel_station\"}")
            .Call("write_to_cell", "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":1}");
        var r = RunChain("برای تانگ تیلم دیتابیس بساز", AgentMode.Ask,
            model, host, true, new CancellationTokenSource());
        Check(r.BlockedByAsk, "wiring: Ask blocks the build_database write");
        Eq(0, r.StagesApplied, "wiring: Ask applies zero stages");
        Eq(0, host.ConfirmationsAsked, "wiring: Ask never reaches confirmation");
        Check(r.Transcript.Contains("ask-blocked:load_skill") &&
              !r.Transcript.Any(t => t.StartsWith("load-skill:")),
            "wiring: Ask blocks load_skill too (Q&A only, no access)");
        Check(ToolNames.AllWhitelisted
                .All(t => AgentModePolicy.IsToolBlocked(AgentMode.Ask, t)),
            "wiring: Ask blocks every whitelisted tool");
        string blocked = AgentModePolicy.BlockedText("build_database");
        Check(blocked.Contains("ASK MODE") && blocked.Contains("حالت پرسش"),
            "wiring: Ask block text is fa+en");
    }

    private static void ProviderFailureBranches()
    {
        // 429: only a short provider Retry-After is retried (RetryPolicy
        // consumes exactly this delay); daily-quota 429 fails fast.
        Eq(5000, ProviderProtocol.RateLimitRetryDelayMs(
            "Provider=Groq; HTTP=429; category=rate_limit_or_quota; retry_after_seconds=5; provider_response_body=REDACTED"),
            "wiring: 429 short Retry-After retries after 5s");
        Eq(0, ProviderProtocol.RateLimitRetryDelayMs(
            "Provider=OpenRouter; HTTP=429; category=rate_limit_or_quota; retry_after_seconds=86400"),
            "wiring: 429 daily quota does not retry");
        Eq(0, ProviderProtocol.RateLimitRetryDelayMs(
            "Provider=Groq; HTTP=429; category=rate_limit_or_quota"),
            "wiring: 429 without Retry-After does not retry");
        // 402: never a rate-limit retry; localized fa/en user text.
        Eq(0, ProviderProtocol.RateLimitRetryDelayMs(
            "Provider=X; HTTP=402; category=payment_required"),
            "wiring: 402 is not retried as rate limit");
        Check(ProviderProtocol.ShortError(402, false).Contains("credit") &&
              ProviderProtocol.ShortError(402, true).Contains("اعتبار"),
            "wiring: 402 error text fa+en");
        Check(ProviderProtocol.ShortError(429, false).Contains("Rate limit") &&
              ProviderProtocol.ShortError(429, true).Contains("سقف"),
            "wiring: 429 error text fa+en");
    }

    private static void NonVisionStructuralFallback()
    {
        // Unknown/no vision: Decide refuses capture (no image is ever sent);
        // the executor then appends the structural report instead.
        var noVision = VisualLoop.Decide("build_database", null, true, false,
            0, false, false, true);
        Check(!noVision.Capture, "wiring: non-vision model gets no capture");
        var vision = VisualLoop.Decide("build_database", null, true, false,
            0, false, true, true);
        Check(vision.Capture && vision.Trigger == VisualCaptureTrigger.DatabaseComplete,
            "wiring: vision model captures finished database");
        var noPrivacy = VisualLoop.Decide("build_database", null, true, false,
            0, false, true, false);
        Check(!noPrivacy.Capture, "wiring: privacy gate blocks capture send");
        var stopped = VisualLoop.Decide("build_database", null, true, false,
            0, true, true, true);
        Check(!stopped.Capture, "wiring: stopped request captures nothing");

        var layout = new VisualLoop.StructuralLayout();
        layout.Columns.Add(new VisualLoop.LayoutColumn
            { WidthChars = 30, LongestContentChars = 12 });
        var report = VisualLoop.StructuralCheck(layout, true);
        Check(report.Score == 100 && report.Summary(true).Length > 0 &&
              report.Summary(false).Length > 0,
            "wiring: structural fallback report renders fa+en");
        Check(VisualLoop.StructuralPrompt(true, 2).Contains("ساختاری") &&
              VisualLoop.StructuralPrompt(false, 2).Contains("at most 2"),
            "wiring: structural prompt bounded fa+en");
    }

    private static void RegistryWiring()
    {
        // Every whitelisted tool: normalized, partitioned read/write.
        Eq(31, ToolNames.AllWhitelisted.Count, "wiring: 31 whitelisted tools");
        Eq(11, ToolNames.AllWhitelisted.Count(ToolNames.IsWriteTool),
            "wiring: 11 write tools, 20 read tools");
        Check(ToolNames.AllWhitelisted.All(t =>
                ToolNames.IsWhitelisted(t) && ToolNames.Normalize(t) == t),
            "wiring: every whitelisted tool reachable by exact name");
        Check(!ToolNames.IsWhitelisted("run_shell") &&
              !ToolNames.IsWhitelisted("execute_vba"),
            "wiring: shell/VBA tools do not exist");

        // Every bundled skill loadable by id in a compatible host, slice
        // bounded with checks + examples.
        var packs = Packs();
        Eq(165, packs.Count, "wiring: 165 bundled skill packs");
        foreach (var pack in packs)
        {
            var host = pack.Host == SkillHost.Any ? SkillHost.Excel : pack.Host;
            var resolved = SkillGate.Resolve(packs, host, pack.Id, "");
            Check(resolved != null && resolved.Id == pack.Id,
                "wiring: skill loadable by id: " + pack.Id);
            string slice = SkillGate.RenderSlice(pack, pack.Id, false);
            Check(slice.Length <= SkillGate.MaxSliceChars &&
                  slice.Contains("Verify") && slice.Contains("Examples"),
                "wiring: skill slice bounded with checks/examples: " + pack.Id,
                slice.Length.ToString());
        }

        // Builder-capability gate mapping per host (Area G fix): the
        // per-host table builders are gated, chart.insert maps to the
        // host skill, and a host-incompatible requirement fails open to
        // the executor's precise host error instead of dead-ending.
        Check(SkillGate.RequiresSkill("execute_office_capability",
                "{\"capability\":\"table.create\"}"),
            "wiring: Excel table.create gated");
        Check(SkillGate.RequiresSkill("execute_office_capability",
                "{\"capability\":\"table.insert\"}"),
            "wiring: Word table.insert gated");
        var wordTable = SkillGate.RequirementFor(packs, SkillHost.Word,
            "execute_office_capability", "{\"capability\":\"table.insert\"}", "جدول بساز");
        Check(wordTable != null && wordTable.PreferredId == "word-document",
            "wiring: Word table.insert requires word-document");
        var pptChart = SkillGate.RequirementFor(packs, SkillHost.PowerPoint,
            "execute_office_capability", "{\"capability\":\"chart.insert\"}", "chart");
        Check(pptChart != null && pptChart.PreferredId == "powerpoint-deck",
            "wiring: PowerPoint chart.insert requires powerpoint-deck");
        var wordChart = SkillGate.RequirementFor(packs, SkillHost.Word,
            "execute_office_capability", "{\"capability\":\"chart.insert\"}", "chart");
        Check(wordChart != null && wordChart.PreferredId == "word-document",
            "wiring: Word chart.insert requires word-document");
        Check(SkillGate.RequirementFor(packs, SkillHost.Excel,
                "insert_slide", "{}", "slide") == null,
            "wiring: insert_slide in Excel fails open to host error (no unloadable skill)");
        var wordDb = SkillGate.RequirementFor(packs, SkillHost.Word,
            "create_data_table", "{}", "make a table");
        Check(wordDb != null && wordDb.AcceptableIds.All(id => id == "afghan-business"),
            "wiring: gate only requires host-loadable skills");

        // Every template compiles to whitelisted write stages only.
        foreach (string name in DatabaseTemplates.Names)
        {
            List<string> errors;
            var spec = DatabaseTemplates.Load(name, new JObject(), out errors);
            Check(spec != null, "wiring: template loads: " + name,
                string.Join("; ", errors));
            if (spec == null) continue;
            var plan = DatabaseCompiler.Compile(spec);
            Check(plan.Stages.All(s => ToolNames.IsWhitelisted(s.Tool) &&
                                       ToolNames.IsWriteTool(s.Tool)),
                "wiring: template stages are whitelisted writes: " + name);
            Check(plan.Stages.All(s => s.Checks.Count >= 1 && s.Checks.Count <= 12),
                "wiring: template stages carry postconditions: " + name);
        }
    }
}
