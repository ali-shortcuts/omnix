using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.AiGateway;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;
using OMNIX.Core.Ui;

// Speed lane (Ali: work slow; 33 models probed, 10 cancelled at
// ~15 s, one request 165 s with no verified progress, activity
// events 1136/3116 log lines). Guards: wider bounded probing,
// shorter non-selected timeout, probe cache skip, one-tool probe
// schema diet, instant pace truly instant, shared repair budget.
internal static class SpeedLaneTests
{
    public static void Run(Action<bool, string> check)
    {
        // --- probing defaults ---
        check(ModelTestPipeline.DefaultMaxConcurrency == 6,
            "speed: probe concurrency 6 (was 3)");
        check(ModelTestPipeline.TimeoutFor("sel", "sel",
                TimeSpan.FromSeconds(15)) == TimeSpan.FromSeconds(15),
            "speed: selected model keeps full 15s timeout");
        check(ModelTestPipeline.TimeoutFor("other", "sel",
                TimeSpan.FromSeconds(15)) == TimeSpan.FromSeconds(8),
            "speed: non-selected model capped at 8s");
        check(ModelTestPipeline.TimeoutFor("other", "sel",
                TimeSpan.FromSeconds(5)) == TimeSpan.FromSeconds(5),
            "speed: shorter explicit timeout never raised");

        // --- hanging non-selected models finish sooner, selected
        //     still gets its full budget (scaled-down times) ---
        {
            var models = Enumerable.Range(0, 12).Select(i => "m" + i).ToList();
            int probes = 0;
            var sw = Stopwatch.StartNew();
            var run = ModelTestPipeline.RunAsync(models, "m0",
                ct => Task.FromResult(new ConnectionTestResult
                {
                    State = ConnectionTestState.Connected,
                    DiscoveredModels = models
                }),
                async (model, ct) =>
                {
                    Interlocked.Increment(ref probes);
                    await Task.Delay(60000, ct).ConfigureAwait(false);
                    return Working(model);
                },
                null, null, ModelTestPipeline.DefaultMaxConcurrency,
                TimeSpan.FromMilliseconds(900), CancellationToken.None)
                .GetAwaiter().GetResult();
            sw.Stop();
            // 12 hanging / 6-wide: two waves. Non-selected cap is
            // min(900ms, 8s)=900ms here, so ~1.8s, never 12*900/3.
            check(run.Results.Count(r =>
                    r.State == ModelVerificationState.TimedOut) == 12,
                "speed: all hanging models classified TimedOut");
            check(sw.ElapsedMilliseconds < 4000,
                "speed: 12 hanging models bounded by waves (" +
                sw.ElapsedMilliseconds + "ms)");
        }

        // --- probe cache: fresh Working/TextOnly rows skip the
        //     request; selected always fresh; failures never cached ---
        {
            var models = new List<string> { "sel", "cached-ok", "cached-text", "cached-fail", "fresh" };
            var probed = new List<string>();
            var run = ModelTestPipeline.RunAsync(models, "sel",
                ct => Task.FromResult(new ConnectionTestResult
                {
                    State = ConnectionTestState.Connected,
                    DiscoveredModels = models
                }),
                (model, ct) =>
                {
                    lock (probed) probed.Add(model);
                    return Task.FromResult(Working(model));
                },
                null, null, 6, TimeSpan.FromSeconds(15),
                CancellationToken.None,
                model =>
                {
                    if (model == "sel") return Working(model);
                    if (model == "cached-ok") return Working(model);
                    if (model == "cached-text")
                        return new ModelVerificationResult
                        {
                            ModelId = model,
                            State = ModelVerificationState.TextOnly,
                            Summary = "text only"
                        };
                    if (model == "cached-fail")
                        return new ModelVerificationResult
                        {
                            ModelId = model,
                            State = ModelVerificationState.Failed,
                            Summary = "failed"
                        };
                    return null;
                }).GetAwaiter().GetResult();
            check(run.CachedCount == 2, "speed: two rows served from probe cache");
            check(!probed.Contains("cached-ok") && !probed.Contains("cached-text"),
                "speed: cached models not re-probed");
            check(probed.Contains("sel"),
                "speed: selected model always probed fresh");
            check(probed.Contains("cached-fail") && probed.Contains("fresh"),
                "speed: cached failure and uncached model probed live");
            check(run.Results.First(r => r.ModelId == "cached-ok").FromCache &&
                  !run.Results.First(r => r.ModelId == "sel").FromCache,
                "speed: FromCache flag honest per row");
            check(run.Results.First(r => r.ModelId == "cached-text").State ==
                    ModelVerificationState.TextOnly,
                "speed: cached TextOnly stays TextOnly (not Working)");
        }

        // --- one-tool probe schema diet ---
        {
            var all = ToolSchemas.BuildOpenAiTools();
            var one = ToolSchemas.BuildOpenAiTools(
                new[] { ToolNames.ReadOfficeAccess });
            check(one.Count == 1, "speed: filtered tools = 1 schema");
            int allChars = all.ToString(Formatting.None).Length;
            int oneChars = one.ToString(Formatting.None).Length;
            check(oneChars * 8 < allChars,
                "speed: probe schema diet " + allChars + " -> " + oneChars + " chars");
            check(ToolSchemas.BuildAnthropicTools(
                    new[] { ToolNames.ReadOfficeAccess }).Count == 1 &&
                  ToolSchemas.BuildGeminiTools(
                    new[] { ToolNames.ReadOfficeAccess }).Count == 1,
                "speed: anthropic/gemini probe schemas filtered too");
            check(ToolSchemas.BuildOpenAiTools(
                    new[] { "not_a_real_tool" }).Count == 0,
                "speed: unknown tool filter matches nothing (no widening)");
            check(ToolSchemas.BuildOpenAiTools(null).Count == all.Count,
                "speed: null filter keeps full catalog for real turns");
        }

        // --- instant pace is instant ---
        check(VisualLoop.EffectivePaceMs(0, false) == 0,
            "speed: Instant pace 0ms (was hidden 120ms floor)");
        check(VisualLoop.EffectivePaceMs(-5, false) == 0,
            "speed: negative pace clamps to instant");
        check(VisualLoop.EffectivePaceMs(0, true) == 700,
            "speed: teaching pace floor unchanged");

        // --- pacing is a per-request budget, not 250ms x stages ---
        // Default Normal charged Task.Delay(250) before every
        // stage (plus the inspect pace): shop/fuel builds paid
        // tens of seconds of pure delay on top of COM work.
        // Now the preset spends from one 2s budget; after that
        // PaceAsync yields via UiPump (Background) with no timer.
        {
            check(VisualLoop.MaxTotalPaceMsPerRequest == 2000,
                "pace: total budget pinned at 2000ms/request");
            var budget = new PaceBudget();
            int total = 0, full = 0;
            for (int i = 0; i < 200; i++)
            {
                int granted = budget.Grant(
                    VisualLoop.EffectivePaceMs(250, false), false);
                total += granted;
                if (granted == 250) full++;
            }
            check(total == 2000 && full == 8 &&
                  budget.SpentMs == 2000,
                "pace: 200 stages x Normal grants 8x250=2000 total, " +
                "then 0 (was 50000)");
            check(budget.Grant(250, false) == 0,
                "pace: spent budget grants no fixed per-stage delay");
            budget.Reset();
            check(budget.SpentMs == 0 &&
                  budget.Grant(250, false) == 250,
                "pace: reset restores budget for next request");
            var slow = new PaceBudget();
            check(slow.Grant(700, false) == 700 &&
                  slow.Grant(700, false) == 700 &&
                  slow.Grant(700, false) == 600 &&
                  slow.Grant(700, false) == 0 &&
                  slow.SpentMs == 2000,
                "pace: Slow partial final grant caps total at 2000");
            var instant = new PaceBudget();
            check(instant.Grant(0, false) == 0 &&
                  instant.Grant(-5, false) == 0 &&
                  instant.SpentMs == 0,
                "pace: Instant/negative grants and spends nothing");
            var teaching = new PaceBudget();
            int teachTotal = 0;
            for (int i = 0; i < 200; i++)
                teachTotal += teaching.Grant(
                    VisualLoop.EffectivePaceMs(250, true), true);
            check(teachTotal == 200 * 700 &&
                  teaching.SpentMs == 0,
                "pace: teaching (explicit opt-in) exempt, spends 0");
            // Real compiled plans: paces = stages + 1 inspect
            // pace (PaceVerify is yield-only outside teaching).
            foreach (string tpl in new[] { "shop", "fuel_station" })
            {
                List<string> errors;
                var spec = DatabaseTemplates.Load(tpl,
                    new JObject(), out errors);
                var plan = spec == null ? null
                    : DatabaseCompiler.Compile(spec);
                int paces = plan == null ? 0 : plan.Stages.Count + 1;
                var planBudget = new PaceBudget();
                int after = 0;
                for (int i = 0; i < paces; i++)
                    after += planBudget.Grant(250, false);
                // Cycle13 header batching: shop 38 stages
                // (was 42+); budget still caps total pace.
                check(plan != null && plan.Stages.Count > 35 &&
                      after == 2000 && paces * 250 > after * 4,
                    "pace: " + tpl + " " + (plan == null ? 0
                        : plan.Stages.Count) + " stages Normal " +
                    paces * 250 + "ms -> " + after + "ms");
            }
            // Stage-count ceilings for EVERY template, not just
            // shop/fuel: stage count is the build-time multiplier
            // (one apply + reveal + journal pair per stage), and
            // per-column/per-sheet stage explosion is exactly how
            // v0.2 reached 133-240 stages and 312 s. Ceilings sit
            // ~25% above today's counts so a legitimate new
            // batched stage passes but an unbatched per-column
            // regression (which multiplies by columns x sheets)
            // fails here, not on Ali's Excel. Deferred share and
            // full-calc count are pinned in the same check:
            // cosmetic/format/validation must stay verify-once,
            // and CalculateNow must stay rare.
            {
                var ceilings = new Dictionary<string, int>
                {
                    { "school", 42 }, { "clinic", 53 },
                    { "attendance_payroll", 37 }, { "shop", 55 },
                    { "fuel_station", 95 }, { "gold_shop", 72 },
                    { "grocery", 67 }, { "pharmacy", 69 },
                    { "mobile_shop", 79 }, { "restaurant", 60 },
                    { "gov_payroll", 52 },
                    { "correspondence", 33 }, { "warehouse", 48 }
                };
                var report = new List<string>();
                bool ok = ceilings.Count ==
                    DatabaseTemplates.Names.Length;
                foreach (string tpl in DatabaseTemplates.Names)
                {
                    List<string> errors;
                    var spec = DatabaseTemplates.Load(tpl,
                        new JObject(), out errors);
                    var plan = spec == null ? null
                        : DatabaseCompiler.Compile(spec);
                    if (plan == null) { ok = false; continue; }
                    int deferred = plan.Stages.Count(s =>
                        StageRunner.CanDeferVerification(s));
                    int calcs = plan.Stages.Count(s =>
                        !StageRunner.CanDeferVerification(s) &&
                        StageRunner.NeedsFullCalculation(s));
                    report.Add(tpl + "=" + plan.Stages.Count +
                        "(def" + deferred + ",calc" + calcs + ")");
                    int ceiling;
                    // CalculateNow in manual mode recalcs only
                    // dirty cells, so its cost tracks dirtied
                    // cells, not stage count -- but a calc per
                    // stage would still mean verification reads
                    // computed state everywhere. Bound: at most
                    // one calc stage in three.
                    if (!ceilings.TryGetValue(tpl, out ceiling) ||
                        plan.Stages.Count > ceiling ||
                        deferred * 3 < plan.Stages.Count ||
                        calcs * 3 > plan.Stages.Count + 6)
                        ok = false;
                }
                check(ok, "stage ceilings: " +
                    string.Join(" ", report));
            }
            // Monitor no-drop scope must not depend on caller
            // order: dialect tool names normalize before the
            // write-tool session check, and the smoke workflow
            // triggers on source changes (payload identity), not
            // only csproj/installer edits.
            {
                string root = Directory.GetCurrentDirectory();
                string executor = File.ReadAllText(Path.Combine(
                    root, "src/OMNIX.Core/Tools/ToolExecutor.cs"));
                string smoke = File.ReadAllText(Path.Combine(
                    root, ".github/workflows/windows-smoke.yml"));
                check(executor.Contains(
                        "ToolNames.IsWriteTool(\n" +
                        "                    ToolNames.Normalize(call.Name))") &&
                      smoke.Contains("- 'src/**'") &&
                      smoke.Contains("- 'install.ps1'"),
                    "monitor/CI: dialect writes spool, smoke " +
                    "covers src + install.ps1");
            }
            string te = File.ReadAllText(Path.Combine(
                Directory.GetCurrentDirectory(),
                "src/OMNIX.Core/Tools/ToolExecutor.cs"));
            check(te.Contains("_paceBudget.Grant(") &&
                  te.Contains("_paceBudget.Reset()") &&
                  te.Contains("await UiPump.YieldAsync(ct)") &&
                  te.Contains("await Task.Delay(delay, ct)"),
                "pace: executor grants from budget, yields when spent");
        }

        // --- activity dedupe never crosses a request boundary ---
        {
            string te = File.ReadAllText(Path.Combine(
                Directory.GetCurrentDirectory(),
                "src/OMNIX.Core/Tools/ToolExecutor.cs"));
            check(te.Contains("phase == \"context_read\"") &&
                  te.Contains("_lastActivityUiKey = terminal ? \"\" : uiKey"),
                "speed: activity dedupe resets at request/terminal");
        }

        // --- UI pump: build yields below Input priority ---
        // Ali v0.3: clicking Chat/Templates/Settings while the
        // model/build worked hung the pane. Task.Yield resumes at
        // Normal priority, ahead of Input, so stage continuations
        // starved every click. Pace/verify must go through UiPump
        // (Background), never a bare Task.Yield.
        {
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 200; i++)
                OMNIX.Core.Util.UiPump.YieldAsync()
                    .GetAwaiter().GetResult();
            sw.Stop();
            check(sw.ElapsedMilliseconds < 5000,
                "speed: UiPump yield completes promptly x200");
            string root = Directory.GetCurrentDirectory();
            string pump = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/Util/UiPump.cs"));
            check(pump.Contains("DispatcherPriority.Background") &&
                  pump.Contains("DispatcherSynchronizationContext"),
                "speed: UiPump posts below Input, dispatcher-thread only");
            string te = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/Tools/ToolExecutor.cs"));
            check(te.Contains("UiPump.YieldAsync(ct)") &&
                  !te.Contains("await Task.Yield()"),
                "speed: stage pace/verify yields via UiPump, no bare Yield");
            string ep = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/Agent/ExecutionPlan.cs"));
            check(ep.Contains("UiPump.YieldAsync(ct)") &&
                  !ep.Contains("await Task.Yield()"),
                "speed: verify checks yield via UiPump, no bare Yield");
        }

        // --- pacing/monitor hardening lane ---
        {
            // Concurrent grants never overspend the budget
            // (cancelled request unwinding while the next
            // grants): 16 threads x 100 Normal grants.
            var shared = new PaceBudget();
            int grantedTotal = 0;
            Parallel.For(0, 1600, i =>
            {
                int g = shared.Grant(250, false);
                Interlocked.Add(ref grantedTotal, g);
            });
            check(grantedTotal == 2000 &&
                  shared.SpentMs == 2000,
                "pace: concurrent grants cap at budget exactly");
            check(new PaceBudget().Grant(100000, true) ==
                      PaceBudget.MaxGrantMs &&
                  new PaceBudget().Grant(int.MaxValue, false) ==
                      2000,
                "pace: single grant clamped, corrupt setting " +
                "cannot hang a stage");
            // Cancellable yield: Stop lands instead of
            // waiting for a flooded Background queue.
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                bool cancelled = false;
                try
                {
                    OMNIX.Core.Util.UiPump
                        .YieldAsync(cts.Token)
                        .GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                { cancelled = true; }
                check(cancelled,
                    "pace: UiPump yield honours cancellation");
            }
            string pumpSrc = File.ReadAllText(Path.Combine(
                Directory.GetCurrentDirectory(),
                "src/OMNIX.Core/Util/UiPump.cs"));
            check(pumpSrc.Contains("ShutdownStarted") &&
                  pumpSrc.Contains("operation.Aborted") &&
                  pumpSrc.Contains("TrySetCanceled"),
                "pace: UiPump shutdown/abort cannot hang build");
            // Failed/skipped reveal must not suppress retry.
            var gate = new FollowAlongGate();
            check(gate.ShouldReveal("Sales", "D2", 1000) &&
                  !gate.ShouldReveal("Sales", "D2", 1100),
                "reveal: duplicate inside window throttled");
            gate.Forget("Other", "D2");
            check(!gate.ShouldReveal("Sales", "D2", 1200),
                "reveal: forget of other target keeps gate");
            gate.Forget("Sales", "D2");
            check(gate.ShouldReveal("Sales", "D2", 1300),
                "reveal: failed reveal retry shows immediately");
        }

        // --- shared repair budget ---
        {
            int mutation = 0, protocol = 0, total = 0;
            check(RepairTurnBudget.TrySpend(ref mutation, 2, ref total),
                "speed: repair 1 granted");
            check(RepairTurnBudget.TrySpend(ref protocol, 2, ref total),
                "speed: repair 2 granted");
            check(total == RepairTurnBudget.MaxTotalRepairTurns &&
                  RepairTurnBudget.MaxTotalRepairTurns == 2,
                "speed: shared total reached at max 2");
            check(!RepairTurnBudget.TrySpend(ref mutation, 2, ref total) &&
                  !RepairTurnBudget.TrySpend(ref protocol, 2, ref total),
                "speed: third repair round refused (fail fast)");
            check(mutation == 1 && protocol == 1 && total == 2,
                "speed: refused repair spends nothing");
        }

        // --- selection-refresh coalescing (dispatcher gap) ---
        // Every Office selection event ran a full synchronous
        // ReadContext on the UI thread. Burst of 100 events in
        // 100 ms must collapse to leading + one trailing run;
        // the final selection is still read (trailing), and an
        // immediate Send/open refresh cancels the owed trailing.
        {
            var gate = new ContextRefreshGate();
            int runs = 0;
            for (int i = 0; i < 100; i++)
                if (gate.Request(i)) runs++;
            check(runs == 1,
                "speed: 100 selection events/100ms = 1 leading run");
            check(gate.TrailingPending &&
                  gate.TrailingDelayMs(100) == 50,
                "speed: burst owes one trailing run at window end");
            check(!gate.ConsumeTrailing(149) &&
                  gate.ConsumeTrailing(150) &&
                  !gate.ConsumeTrailing(150),
                "speed: trailing runs exactly once, not early");
            check(gate.Request(300) && gate.Request(450),
                "speed: spaced selection events still run live");
            gate.Request(460);
            gate.NoteImmediateRun(470);
            check(!gate.TrailingPending &&
                  !gate.ConsumeTrailing(1000),
                "speed: immediate refresh cancels owed trailing");
            string root = Directory.GetCurrentDirectory();
            foreach (string host in new[] { "Excel", "Word",
                    "PowerPoint" })
            {
                string svc = File.ReadAllText(Path.Combine(root,
                    "src/OMNIX." + host + "/" + host +
                    "TaskPaneService.cs"));
                check(svc.Contains("RefreshContextBarCoalesced()") &&
                      svc.Contains("controller.RefreshContextBar();"),
                    "speed: " + host + " selection coalesced, " +
                    "window-activate immediate");
            }
        }

        // --- PageSetup: already-equal skips write+readback ---
        // PageSetup COM legs hit the printer driver; a fresh
        // sheet already at A4/portrait/gridlines-off paid
        // read+write+read per property for no change.
        {
            int reads = 0, writes = 0;
            var values = new Dictionary<string, object>
            {
                { "PaperSize", 9 }, { "Orientation", 1 },
                { "PrintGridlines", false },
                { "FitToPagesWide", 2 }
            };
            Func<string, int, PageSetupSpec> spec =
                (name, expected) => new PageSetupSpec(name,
                    PageSetupValue.Int, expected,
                    () => { reads++; return values[name]; },
                    v => { writes++; values[name] = v; });
            var specs = new List<PageSetupSpec>
            {
                spec("PaperSize", 9), spec("Orientation", 1),
                new PageSetupSpec("PrintGridlines",
                    PageSetupValue.Bool, false,
                    () => { reads++; return values["PrintGridlines"]; },
                    v => { writes++; values["PrintGridlines"] = v; }),
                spec("FitToPagesWide", 1)
            };
            List<string> failed;
            bool ok = PageSetupGuard.ExecuteCosmeticBatched(
                "build_database", "create_sheet_print_setup",
                "Sheet1", "A1", specs, out failed);
            check(ok && failed.Count == 0,
                "speed: cosmetic pagesetup all verified");
            check(writes == 1,
                "speed: only changed property written (was 4)");
            check(reads == 5,
                "speed: already-equal = snapshot read only " +
                "(3x1 + changed 2 = 5, was 12)");
            check((int)values["FitToPagesWide"] == 1,
                "speed: changed property still applied+verified");

            // Explicit path: write skipped, readback retained,
            // and a later failure does not roll back (rewrite)
            // the already-equal property.
            int writes2 = 0;
            var values2 = new Dictionary<string, object>
                { { "A", 10 }, { "B", 2 } };
            var specs2 = new List<PageSetupSpec>
            {
                new PageSetupSpec("A", PageSetupValue.Int, 10,
                    () => values2["A"],
                    v => { writes2++; values2["A"] = v; }),
                new PageSetupSpec("B", PageSetupValue.Int, 20,
                    () => values2["B"],
                    v => { throw new InvalidOperationException("no"); })
            };
            bool threw = false;
            try
            {
                PageSetupGuard.Execute("page_setup", "apply",
                    "Sheet1", "", "page.setup", true, specs2);
            }
            catch { threw = true; }
            check(threw && writes2 == 0 &&
                  (int)values2["A"] == 10,
                "speed: explicit already-equal never written/" +
                "rolled back");
        }

        // --- follow-along: gate before COM, pure address ---
        {
            check(LiveFollow.AddressFor(1, 1, 1, 1) == "A1" &&
                  LiveFollow.AddressFor(2, 2, 10, 8) == "B2:I11" &&
                  LiveFollow.AddressFor(5, 27, 1, 1) == "AA5" &&
                  LiveFollow.AddressFor(1, 16384, 1, 1) == "XFD1" &&
                  LiveFollow.AddressFor(1048576, 1, 100, 1) ==
                      "A1048576",
                "speed: AddressFor matches Range.Address shape");
            string root = Directory.GetCurrentDirectory();
            string adapter = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/Context/ExcelHostAdapter.cs"));
            int gateAt = adapter.IndexOf(
                "hasAddress ? address",
                StringComparison.Ordinal);
            int findAt = gateAt < 0 ? -1 : adapter.IndexOf(
                "var ws = FindWorksheet(wb,",
                gateAt, StringComparison.Ordinal);
            check(gateAt >= 0 && findAt > gateAt &&
                  adapter.Contains("dedupeIfSame") &&
                  adapter.Contains("_sheetHashName"),
                "speed: reveal gates before worksheet COM, " +
                "ribbon dedupe + hash cache wired");
        }

        // --- neon: cached layers, no brush-opacity invalidation ---
        {
            var glyphs = NeonBirdLayout.Glyphs();
            var perGroup = new int[3];
            foreach (var g in glyphs) perGroup[g.TwinkleGroup]++;
            check(glyphs.Count <= NeonBirdLayout.MaxGlyphs &&
                  perGroup[0] > 0 && perGroup[1] > 0 &&
                  perGroup[2] > 0,
                "speed: neon glyphs bounded, all twinkle " +
                "groups populated");
            string hero = File.ReadAllText(Path.Combine(
                Directory.GetCurrentDirectory(),
                "src/OMNIX.Core/Ui/Views/ChatView.HeroTools.cs"));
            check(hero.Contains("BitmapCache(1.5)") &&
                  hero.Contains("_twinkleLayers[i].Opacity") &&
                  !hero.Contains("_twinkleBrushes") &&
                  hero.Contains("brushes[i].Freeze()"),
                "speed: neon twinkle composites cached layers, " +
                "glyphs never re-rasterized per tick");
            string chat = File.ReadAllText(Path.Combine(
                Directory.GetCurrentDirectory(),
                "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs"));
            check(chat.Contains(
                    "ExecutionElapsed.Text != localized"),
                "speed: elapsed clock skips identical text set");
        }

        // --- verify yield: time-sliced, not per check ---
        // Final VerifyAll runs hundreds of checks; yielding
        // before every one paid a Background dispatcher round
        // trip per check. Gate: first yield immediate, then at
        // most once per interval (input latency bounded by
        // interval + one check; Stop stays per-check).
        {
            var gate = new OMNIX.Core.Util.UiYieldGate();
            check(gate.ShouldYield(1000),
                "speed: yield gate first call yields (paint now)");
            check(!gate.ShouldYield(1001) &&
                  !gate.ShouldYield(1039),
                "speed: yield gate slices inside interval");
            check(gate.ShouldYield(1040),
                "speed: yield gate yields at interval");
            int yields = 0;
            var burst = new OMNIX.Core.Util.UiYieldGate();
            for (int i = 0; i < 1000; i++)
                if (burst.ShouldYield(i / 10)) yields++;
            check(yields <= 4,
                "speed: 1000 checks/100ms yield <=4x (was 1000)");
            burst.Reset();
            check(burst.ShouldYield(50),
                "speed: yield gate reset yields immediately");
            string ep = File.ReadAllText(Path.Combine(
                Directory.GetCurrentDirectory(),
                "src/OMNIX.Core/Agent/ExecutionPlan.cs"));
            check(ep.Contains("_verifyYieldGate.ShouldYield") &&
                  ep.Contains("ct.ThrowIfCancellationRequested()"),
                "speed: CheckAsync slices yield, Stop per-check");
        }

        // --- formula check: table headers only for structured
        //     references; direct worksheet lookup ---
        // Every formula check enumerated ListObjects + Intersect
        // + every ListColumn name, and every check enumerated
        // all worksheets reading each Name — plain A1 totals
        // paid ~10 unused COM calls per check in the final pass.
        {
            check(!OMNIX.Core.Agent.OfficePostconditions
                    .NeedsTableHeaders("=SUM(D5:D104)") &&
                  !OMNIX.Core.Agent.OfficePostconditions
                    .NeedsTableHeaders(
                        "=SUMIFS(D5:D104,B5:B104,\"x\")") &&
                  !OMNIX.Core.Agent.OfficePostconditions
                    .NeedsTableHeaders("") &&
                  !OMNIX.Core.Agent.OfficePostconditions
                    .NeedsTableHeaders(null),
                "speed: plain A1 formula needs no table headers");
            check(OMNIX.Core.Agent.OfficePostconditions
                    .NeedsTableHeaders("=[@price]*[@qty]") &&
                  OMNIX.Core.Agent.OfficePostconditions
                    .NeedsTableHeaders("=Table1[@[price]]") &&
                  OMNIX.Core.Agent.OfficePostconditions
                    .NeedsTableHeaders(
                        "=Table1[[#This Row],[price]]"),
                "speed: structured refs still fetch headers");
            string root = Directory.GetCurrentDirectory();
            string post = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/Agent/OfficePostconditions.cs"));
            check(post.Contains(
                      "workbook.Worksheets[(string)c[\"sheet\"]]") &&
                  post.Contains("NeedsTableHeaders(actualFormula)"),
                "speed: check lookup direct, headers gated");
            string adapter = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/Context/ExcelHostAdapter.cs"));
            check(adapter.Contains("font ?? (font = target.Font)") &&
                  adapter.Contains("var borders = target.Borders"),
                "speed: ApplyFormatting caches Font/Borders COM");
        }
        // --- cycle8: pace/verify yield slicing, Send diet ---
        // Every stage paid TWO Background round trips (pace
        // before apply + yield before verify) even at Instant
        // pace: 148-stage fuel = 296 queued continuations
        // behind rendering/elapsed work, itself a dispatcher
        // gap. Shared gate: one yield per interval.
        {
            var gate = new OMNIX.Core.Util.UiYieldGate();
            int yields = 0;
            // 148 stages x pace+verify, 1ms of COM each.
            for (int i = 0; i < 296; i++)
                if (gate.ShouldYield(i)) yields++;
            check(yields <= 9,
                "cycle8: 296 pace/verify calls/296ms yield " +
                yields + "x (was 296)");
            // A pacing delay already yielded: NoteYield
            // suppresses the immediately following gated yield.
            var noted = new OMNIX.Core.Util.UiYieldGate();
            check(noted.ShouldYield(1000),
                "cycle8: gate first yield immediate");
            noted.NoteYield(2000);
            check(!noted.ShouldYield(2010) &&
                  noted.ShouldYield(2040),
                "cycle8: NoteYield slices after a real delay");
            // Clock regression must not freeze yields.
            var regressed = new OMNIX.Core.Util.UiYieldGate();
            check(regressed.ShouldYield(100000) &&
                  regressed.ShouldYield(5) &&
                  !regressed.ShouldYield(6) &&
                  regressed.ShouldYield(45),
                "cycle8: clock regression yields + re-anchors");
            string root8 = Directory.GetCurrentDirectory();
            string te8 = File.ReadAllText(Path.Combine(root8,
                "src/OMNIX.Core/Tools/ToolExecutor.cs"));
            check(te8.Contains("_paceYieldGate") &&
                  te8.Contains("await PaceYieldAsync(ct)") &&
                  te8.Contains("_paceYieldGate.Reset()") &&
                  te8.Contains("_paceYieldGate.NoteYield("),
                "cycle8: pace+verify share sliced yield gate");
            // Send: one full context read, not two.
            string wc = File.ReadAllText(Path.Combine(root8,
                "src/OMNIX.Core/Ui/WorkspaceController.cs"));
            check(wc.Contains("var promptContext = _lastContext") &&
                  wc.Contains("BuildSystemPrompt(_adapter, promptContext)") &&
                  !wc.Contains("BuildSystemPrompt(_adapter, _adapter.ReadContext())"),
                "cycle8: Send reuses Send-time context snapshot");
            // Reveal/apply worksheet lookup: direct, not
            // enumerate-every-sheet-reading-Name per stage.
            string adapter8 = File.ReadAllText(Path.Combine(
                root8,
                "src/OMNIX.Core/Context/ExcelHostAdapter.cs"));
            check(adapter8.Contains("wb.Worksheets[name]") &&
                  !adapter8.Contains("foreach (object item in wb.Worksheets)"),
                "cycle8: FindWorksheet direct lookup, no enumeration");
        }

        // --- cycle9: sheet-batch finishers + reveal diet ---
        // Tab/print/band/freeze were one stage per sheet
        // (39 of fuel's 128). One items stage per finisher
        // now; validation/preview/apply must treat items
        // exactly, never silently.
        {
            Func<string, string, bool> batchValid = (id, json) =>
            {
                try
                {
                    return OMNIX.Core.Context.ExcelCapabilityPlan
                        .ValidateFeatureArgs(id,
                            JObject.Parse(json));
                }
                catch { return false; }
            };
            check(batchValid("worksheet.tab_color",
                    "{\"sheet\":\"A\",\"address\":\"A1:B2\"," +
                    "\"items\":[{\"sheet\":\"A\",\"color\":\"#112233\"}," +
                    "{\"sheet\":\"B\",\"color\":\"#445566\"}]}") &&
                  batchValid("window.freeze_panes",
                    "{\"items\":[{\"sheet\":\"A\",\"address\":\"B5\"}]}") &&
                  batchValid("page.setup",
                    "{\"items\":[{\"sheet\":\"A\",\"fitWide\":1}," +
                    "{\"sheet\":\"B\",\"orientation\":\"landscape\"}]}") &&
                  batchValid("conditional.formula",
                    "{\"items\":[{\"sheet\":\"A\",\"address\":\"A5:B9\"," +
                    "\"formula\":\"=ROW()/2=ROUND(ROW()/2,0)\"}]}"),
                "cycle9: sheet-batch items validate per capability");
            check(!batchValid("worksheet.tab_color",
                    "{\"items\":[{\"color\":\"#112233\"}]}") &&
                  !batchValid("worksheet.tab_color",
                    "{\"items\":[{\"sheet\":\"A\",\"color\":\"red\"}]}") &&
                  !batchValid("worksheet.tab_color",
                    "{\"color\":\"#112233\",\"items\":" +
                    "[{\"sheet\":\"A\",\"color\":\"#112233\"}]}") &&
                  !batchValid("window.freeze_panes",
                    "{\"items\":[{\"sheet\":\"A\",\"address\":\"B5\"}," +
                    "{\"sheet\":\"a\",\"address\":\"B5\"}]}") &&
                  !batchValid("conditional.formula",
                    "{\"items\":[{\"sheet\":\"A\",\"address\":\"A5:B9\"," +
                    "\"formula\":\"=WEBSERVICE(\\\"x\\\")\"}]}") &&
                  !batchValid("page.setup",
                    "{\"items\":[{\"sheet\":\"A\"}]}") &&
                  !batchValid("page.setup",
                    "{\"items\":[{\"sheet\":\"A\",\"fitWide\":1," +
                    "\"items\":[]}]}") &&
                  !batchValid("page.setup", "{\"items\":[]}"),
                "cycle9: batch rejects missing sheet/bad item/" +
                "ambiguous top-level/duplicate/nested/empty");
            check(OMNIX.Core.Context.ExcelCapabilityPlan
                    .IsSheetBatchCapability("page.setup") &&
                  !OMNIX.Core.Context.ExcelCapabilityPlan
                    .IsSheetBatchCapability("validation.batch") &&
                  !OMNIX.Core.Context.ExcelCapabilityPlan
                    .IsSheetBatchCapability("range.clear_contents"),
                "cycle9: only the four finishers batch by sheet");
            // Safety preview names every banding target and
            // validates every formula before confirmation
            // (engine is COM-side, outside the pure test
            // slice: source check + validation proof above).
            {
                string engineSrc = File.ReadAllText(Path.Combine(
                    Directory.GetCurrentDirectory(),
                    "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs"));
                check(engineSrc.Contains("cfItems") &&
                      engineSrc.Contains("sheets: ") &&
                      engineSrc.Contains(
                          "ValidateConditionalFormula("),
                    "cycle9: banding preview names every sheet");
            }
            string printPreview = OMNIX.Core.Context
                .ExcelCapabilityPlan.Validate("page.setup",
                    JObject.Parse(
                        "{\"sheet\":\"A\",\"items\":" +
                        "[{\"sheet\":\"A\",\"fitWide\":1}," +
                        "{\"sheet\":\"B\",\"fitWide\":1}]}"))
                .Preview;
            check(printPreview != null &&
                  printPreview.Contains("2 sheets") &&
                  printPreview.Contains("A, B"),
                "cycle9: print preview names every sheet");
            // Compiled finishers: exactly one stage each on
            // shop/fuel, items cover every sheet.
            foreach (string tpl in new[] { "shop", "fuel_station" })
            {
                List<string> tplErrors;
                var tplSpec = DatabaseTemplates.Load(tpl,
                    new JObject(), out tplErrors);
                var tplPlan = DatabaseCompiler.Compile(tplSpec);
                int finishers = tplPlan.Stages.Count(s =>
                    s.Id.StartsWith("ds-tab-",
                        StringComparison.Ordinal) ||
                    s.Id.StartsWith("ds-print-",
                        StringComparison.Ordinal) ||
                    s.Id.StartsWith("ds-band-",
                        StringComparison.Ordinal) ||
                    s.Id.StartsWith("db-freeze-",
                        StringComparison.Ordinal));
                check(finishers == 4,
                    "cycle9: " + tpl + " finishers 4 stages (" +
                    tplPlan.Stages.Count + " total, was " +
                    (tpl == "shop" ? "65" : "128") + ")");
            }
            string root9 = Directory.GetCurrentDirectory();
            string engine9 = File.ReadAllText(Path.Combine(
                root9,
                "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs"));
            check(engine9.Contains("sheetBatchItems") &&
                  engine9.Contains("batch failed for") &&
                  engine9.Contains("The other sheets were applied"),
                "cycle9: batch apply per-item best effort, " +
                "aggregate failure names sheets");
            string te9 = File.ReadAllText(Path.Combine(root9,
                "src/OMNIX.Core/Tools/ToolExecutor.cs"));
            check(te9.Contains("StageItemsDetail(stage)") &&
                  !te9.Contains("ParseObjectBounded(stageCall.ArgumentsJson)"),
                "cycle9: reveal tiny args, journal items count");
        }

        // --- cycle10: guard CF batches across sheets ---
        // Blank-required / duplicate-IMEI / invalid-Jalali /
        // negative-balance rules were one stage per entity
        // run (fuel: req 9 + neg 9 + jalali 4 = 22 of 93),
        // each paying reveal + pace yield + ~10 journal
        // particles + deferred verify for one
        // FormatConditions.Add. Same-kind guards now ride
        // conditional.formula / conditional.cell_value items
        // stages; every item keeps exact args + checks.
        {
            check(OMNIX.Core.Context.ExcelCapabilityPlan
                    .IsSheetBatchCapability(
                        "conditional.cell_value") &&
                  !OMNIX.Core.Context.ExcelCapabilityPlan
                    .IsSheetBatchCapability(
                        "conditional.clear"),
                "cycle10: conditional.cell_value sheet-batches, " +
                "clear does not");
            Func<string, string, bool> batchValid10 =
                (id, json) =>
                {
                    try
                    {
                        return OMNIX.Core.Context
                            .ExcelCapabilityPlan
                            .ValidateFeatureArgs(id,
                                JObject.Parse(json));
                    }
                    catch { return false; }
                };
            check(batchValid10("conditional.cell_value",
                    "{\"sheet\":\"A\",\"address\":\"A5:A9\"," +
                    "\"items\":[{\"sheet\":\"A\"," +
                    "\"address\":\"A5:A9\"," +
                    "\"operator\":\"lessThan\"," +
                    "\"minOrValue\":\"0\"," +
                    "\"fillColor\":\"#F8CBAD\"}," +
                    "{\"sheet\":\"B\",\"address\":\"C5:C9\"," +
                    "\"operator\":\"lessThan\"," +
                    "\"minOrValue\":\"0\"}]}") &&
                  !batchValid10("conditional.cell_value",
                    "{\"items\":[{\"sheet\":\"A\"," +
                    "\"address\":\"A5:A9\"," +
                    "\"operator\":\"lessThan\"}," +
                    "{\"sheet\":\"a\",\"address\":\"B5:B9\"," +
                    "\"operator\":\"lessThan\"}]}") &&
                  !batchValid10("conditional.cell_value",
                    "{\"items\":[{\"sheet\":\"A\"," +
                    "\"address\":\"A5:A9\"," +
                    "\"operator\":\"sideways\"}]}"),
                "cycle10: cell_value items validate, duplicate " +
                "sheet / bad operator refused");
            foreach (string tpl in new[] { "shop", "fuel_station" })
            {
                List<string> tplErrors;
                var tplSpec = DatabaseTemplates.Load(tpl,
                    new JObject(), out tplErrors);
                var tplPlan = DatabaseCompiler.Compile(tplSpec);
                foreach (string prefix in new[]
                    { "db-req-", "db-jalali-", "ds-neg-" })
                {
                    var guardStages = tplPlan.Stages.Where(s =>
                        s.Id.StartsWith(prefix,
                            StringComparison.Ordinal)).ToList();
                    int guardItems = guardStages.Sum(s =>
                        s.Args["args"]["items"] is JArray items
                            ? items.Count : 1);
                    int guardChecks = guardStages.Sum(
                        s => s.Checks.Count);
                    check(guardStages.Count >= 1 &&
                          guardStages.Count <= 3 &&
                          guardStages.All(s => s.Cosmetic &&
                              s.Checks.Count >= 1 &&
                              s.Checks.Count <= 12),
                        "cycle10: " + tpl + " " + prefix +
                        guardItems + " rules in " +
                        guardStages.Count + " stage(s), " +
                        guardChecks + " checks kept");
                    foreach (var guardStage in guardStages)
                    {
                        bool validGuard = true;
                        try
                        {
                            OMNIX.Core.Context
                                .ExcelCapabilityPlan
                                .ValidateFeatureArgs(
                                    (string)guardStage
                                        .Args["capability"],
                                    (JObject)guardStage
                                        .Args["args"]);
                        }
                        catch { validGuard = false; }
                        check(validGuard,
                            "cycle10: " + tpl + " " +
                            guardStage.Id +
                            " passes feature-arg validation");
                    }
                }
                check(tplPlan.Stages.Count <=
                          (tpl == "shop" ? 44 : 79),
                    "cycle10: " + tpl + " total stages " +
                    tplPlan.Stages.Count + " (was " +
                    (tpl == "shop" ? "46" : "93") + ")");
                // Guard batches land only after every entity
                // sheet exists.
                int lastCreate = tplPlan.Stages.FindLastIndex(
                    s => s.Tool == "create_data_table");
                check(tplPlan.Stages
                        .Select((s, idx) => new { s, idx })
                        .Where(x => x.s.Id.Contains("-batch-") &&
                            (x.s.Id.StartsWith("db-req-",
                                 StringComparison.Ordinal) ||
                             x.s.Id.StartsWith("db-jalali-",
                                 StringComparison.Ordinal)))
                        .All(x => x.idx > lastCreate),
                    "cycle10: " + tpl +
                    " guard batches after last create");
            }
            // Single-entity spec compiles guards exactly as
            // before (original stage, no items wrapper).
            {
                var errors = new List<string>();
                var spec = DatabaseSpecParser.Parse(
                    JObject.Parse(
                        "{\"title\":\"t\",\"language\":\"en\"," +
                        "\"capacity\":50,\"entities\":[{" +
                        "\"key\":\"e\",\"sheet\":\"S\"," +
                        "\"title\":\"S\",\"fields\":[" +
                        "{\"key\":\"id\",\"label\":\"Id\"," +
                        "\"type\":\"id\"}," +
                        "{\"key\":\"name\",\"label\":\"Name\"," +
                        "\"type\":\"text\",\"required\":true}," +
                        "{\"key\":\"when\",\"label\":\"When\"," +
                        "\"type\":\"jalali-date\"}]," +
                        "\"rows\":[]}]}"), errors);
                var plan = DatabaseCompiler.Compile(spec);
                check(plan.Stages.Any(s =>
                          s.Id == "db-req-e-name" &&
                          s.Args["args"]["items"] == null) &&
                      plan.Stages.Any(s =>
                          s.Id == "db-jalali-e-when" &&
                          s.Args["args"]["items"] == null),
                    "cycle10: single-entity guards keep " +
                    "original stage shape");
            }
            // Journal: batched detail names every target.
            {
                string detail = RuntimeDiagnosticJournal
                    .StageItemsDetail(JObject.Parse(
                        "{\"capability\":\"page.setup\"," +
                        "\"args\":{\"sheet\":\"A\"," +
                        "\"address\":\"A1:B2\",\"items\":[" +
                        "{\"sheet\":\"A\",\"address\":\"A1:B2\"}," +
                        "{\"sheet\":\"B;evil=1\"," +
                        "\"address\":\"C1:D2\"}," +
                        "{\"address\":\"E1:F2\"}]}}"));
                check(detail ==
                      ";items=3;targets=A!A1:B2," +
                      "Bevil1!C1:D2,A!E1:F2",
                    "cycle10: journal targets exact per item, " +
                    "separators stripped (" + detail + ")");
                check(RuntimeDiagnosticJournal
                        .StageItemsDetail(null) == "" &&
                      RuntimeDiagnosticJournal.StageItemsDetail(
                          JObject.Parse("{\"sheet\":\"A\"}")) == "",
                    "cycle10: journal detail empty without items");
                string engine10 = File.ReadAllText(Path.Combine(
                    Directory.GetCurrentDirectory(),
                    "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs"));
                check(engine10.Contains(
                          "conditional.cell_value items must be objects") &&
                      engine10.Contains("cvTargets"),
                    "cycle10: cell_value batch preview names " +
                    "every sheet");
            }
        }

        // --- cycle12: validation batches across sheets ---
        // Typed validation was one validation.batch stage
        // per entity although every item already names its
        // sheet; each stage paid reveal + pace yield +
        // journal particles + deferred-verify bookkeeping.
        // Items now pack into 12-item/12-check chunks
        // across sheets, authored order and every check
        // kept, landing only after every sheet exists.
        {
            foreach (string tpl in new[] { "shop",
                    "fuel_station" })
            {
                List<string> tplErrors;
                var tplSpec = DatabaseTemplates.Load(tpl,
                    new JObject(), out tplErrors);
                var tplPlan = DatabaseCompiler.Compile(tplSpec);
                var valStages = tplPlan.Stages.Where(s =>
                    s.Id.StartsWith("db-validate-",
                        StringComparison.Ordinal)).ToList();
                int valItems = valStages.Sum(s =>
                    ((JArray)s.Args["args"]["items"]).Count);
                int valChecks = valStages.Sum(
                    s => s.Checks.Count);
                var valSheets = valStages
                    .SelectMany(s => ((JArray)
                        s.Args["args"]["items"])
                        .OfType<JObject>()
                        .Select(i => (string)i["sheet"]))
                    .Distinct(
                        StringComparer.OrdinalIgnoreCase)
                    .Count();
                check(valStages.Count >= 1 &&
                      valStages.Count <=
                          (valItems + 11) / 12 &&
                      valStages.All(s =>
                          s.Id.StartsWith(
                              "db-validate-batch-",
                              StringComparison.Ordinal) &&
                          ((JArray)s.Args["args"]["items"])
                              .Count <= 12 &&
                          s.Checks.Count ==
                              ((JArray)s.Args["args"]
                                  ["items"]).Count &&
                          StageRunner
                              .CanDeferVerification(s) &&
                          StageRunner.IsReplaySafe(s)),
                    "cycle12: " + tpl + " validation " +
                    valItems + " items/" + valChecks +
                    " checks in " + valStages.Count +
                    " cross-sheet stage(s), was one per entity");
                check(valChecks == valItems &&
                      valSheets > 1 &&
                      valStages.Any(s => ((JArray)
                              s.Args["args"]["items"])
                          .OfType<JObject>()
                          .Select(i => (string)i["sheet"])
                          .Distinct(StringComparer
                              .OrdinalIgnoreCase)
                          .Count() > 1),
                    "cycle12: " + tpl + " validation spans " +
                    valSheets + " sheets, checks kept 1:1");
                foreach (var valStage in valStages)
                {
                    bool validVal = true;
                    try
                    {
                        OMNIX.Core.Context
                            .ExcelCapabilityPlan
                            .ValidateFeatureArgs(
                                "validation.batch",
                                (JObject)valStage
                                    .Args["args"]);
                    }
                    catch { validVal = false; }
                    check(validVal,
                        "cycle12: " + tpl + " " +
                        valStage.Id +
                        " passes feature-arg validation");
                }
                int lastCreate12 = tplPlan.Stages
                    .FindLastIndex(s =>
                        s.Tool == "create_data_table");
                check(tplPlan.Stages
                        .Select((s, idx) => new { s, idx })
                        .Where(x => x.s.Id.StartsWith(
                            "db-validate-",
                            StringComparison.Ordinal))
                        .All(x => x.idx > lastCreate12),
                    "cycle12: " + tpl +
                    " validation after last create " +
                    "(lookup sources exist)");
            }
            // Single-entity spec keeps the original stage
            // shape (no batch rename, no reordering).
            {
                var errors = new List<string>();
                var spec = DatabaseSpecParser.Parse(
                    JObject.Parse(
                        "{\"title\":\"t\",\"language\":\"en\"," +
                        "\"capacity\":50,\"entities\":[{" +
                        "\"key\":\"e\",\"sheet\":\"S\"," +
                        "\"title\":\"S\",\"fields\":[" +
                        "{\"key\":\"id\",\"label\":\"Id\"," +
                        "\"type\":\"id\"}," +
                        "{\"key\":\"price\",\"label\":\"Price\"," +
                        "\"type\":\"money\"}]," +
                        "\"rows\":[]}]}"), errors);
                var plan = DatabaseCompiler.Compile(spec);
                check(plan.Stages.Any(s =>
                          s.Id == "db-validate-e"),
                    "cycle12: single-entity validation " +
                    "keeps original stage id");
            }
            // Engine: per-item best effort, aggregate names
            // sheet!address, preview names every sheet;
            // UI activity posts below Input; smoke paths
            // cover embedded payload; orphan gates wired.
            {
                string root12 = Directory
                    .GetCurrentDirectory();
                string engine12 = File.ReadAllText(
                    Path.Combine(root12,
                        "src/OMNIX.Core/Context/" +
                        "OfficeCapabilityEngine.cs"));
                check(engine12.Contains(
                          "validationFailures") &&
                      engine12.Contains(
                          "The other validations were " +
                          "applied") &&
                      engine12.Contains("itemSheet"),
                    "cycle12: validation batch best-effort, " +
                    "preview names sheet!address");
                string chat12 = File.ReadAllText(
                    Path.Combine(root12,
                        "src/OMNIX.Core/Ui/Views/" +
                        "ChatView.xaml.cs"));
                check(chat12.Contains(
                          "DispatcherPriority.Background,\n" +
                          "                        new Action" +
                          "(() => ShowOperation(") &&
                      chat12.Contains(
                          "DispatcherPriority.Background,\n" +
                          "                        new Action" +
                          "(() => SetExecutionProvider("),
                    "cycle12: activity/provider posts below " +
                    "Input priority");
                string smoke12 = File.ReadAllText(
                    Path.Combine(root12,
                        ".github/workflows/" +
                        "windows-smoke.yml"));
                string gates12 = File.ReadAllText(
                    Path.Combine(root12,
                        ".github/workflows/" +
                        "database-tests.yml"));
                check(smoke12.Contains(
                          "- 'knowledge/**'") &&
                      smoke12.Contains("- 'skills/**'") &&
                      smoke12.Contains("- 'OMNIX.sln'") &&
                      gates12.Contains(
                          "check-acceptance-scripts.py") &&
                      gates12.Contains(
                          "check-test-coverage.py"),
                    "cycle12: smoke covers embedded payload, " +
                    "orphan gates run in CI");
            }
        }

        // --- cycle13: header design batches across sheets ---
        // ds-hdr was the last one-stage-per-sheet cosmetic
        // band; ranges items now name their sheet and pack
        // under the 12-check/32-item/cell bounds. Bubble
        // streaming/result posts, theme re-render, probe
        // callbacks and download progress queue below
        // Input; the stage journal names ranges/cells
        // targets like items.
        {
            foreach (string tpl in new[] { "shop",
                    "fuel_station" })
            {
                List<string> tplErrors;
                var tplSpec = DatabaseTemplates.Load(tpl,
                    new JObject(), out tplErrors);
                var tplPlan = DatabaseCompiler.Compile(tplSpec);
                var hdrStages = tplPlan.Stages.Where(s =>
                    s.Id.StartsWith("ds-hdr-",
                        StringComparison.Ordinal)).ToList();
                var hdrItems = hdrStages
                    .SelectMany(s => ((JArray)
                        s.Args["ranges"]).OfType<JObject>()
                        .Select(i => new { s, i })).ToList();
                var hdrSheets = hdrItems
                    .Select(x => (string)x.i["sheet"] ??
                        (string)x.s.Args["sheet"])
                    .Distinct(
                        StringComparer.OrdinalIgnoreCase)
                    .Count();
                check(hdrStages.Count >= 1 &&
                      hdrStages.Count < tplPlan.Sheets.Count &&
                      hdrSheets == tplPlan.Sheets.Count &&
                      hdrStages.All(s =>
                          s.Checks.Count <= 12 &&
                          ((JArray)s.Args["ranges"]).Count
                              <= 32 &&
                          StageRunner
                              .CanDeferVerification(s) &&
                          StageRunner.IsReplaySafe(s)),
                    "cycle13: " + tpl + " header design " +
                    hdrStages.Count + " stage(s) for " +
                    tplPlan.Sheets.Count +
                    " sheets, every sheet covered, total " +
                    tplPlan.Stages.Count + " stages");
                check(hdrStages.Any(s => ((JArray)
                              s.Args["ranges"])
                          .OfType<JObject>()
                          .Select(i => (string)i["sheet"])
                          .Distinct(StringComparer
                              .OrdinalIgnoreCase)
                          .Count() > 1) &&
                      hdrItems.All(x =>
                          !string.IsNullOrEmpty(
                              (string)x.i["sheet"]) &&
                          !string.IsNullOrEmpty(
                              (string)x.i["address"])),
                    "cycle13: " + tpl +
                    " header chunk spans sheets, every " +
                    "item names sheet+address");
                check(hdrStages.All(s =>
                      {
                          var first = ((JArray)
                              s.Args["ranges"])[0]
                              as JObject;
                          return first != null &&
                              (string)s.Args["sheet"] ==
                                  (string)first["sheet"] &&
                              (string)s.Args["address"] ==
                                  (string)first["address"] &&
                              s.RevealSheet ==
                                  (string)first["sheet"] &&
                              s.RevealAddress ==
                                  (string)first["address"];
                      }),
                    "cycle13: " + tpl +
                    " header reveal/top mirror first item");
            }
            // Single-sheet spec keeps the original stage.
            {
                var errors = new List<string>();
                var spec = DatabaseSpecParser.Parse(
                    JObject.Parse(
                        "{\"title\":\"t\",\"language\":\"en\"," +
                        "\"capacity\":50,\"entities\":[{" +
                        "\"key\":\"e\",\"sheet\":\"S\"," +
                        "\"title\":\"S\",\"fields\":[" +
                        "{\"key\":\"id\",\"label\":\"Id\"," +
                        "\"type\":\"id\"}," +
                        "{\"key\":\"price\",\"label\":\"Price\"," +
                        "\"type\":\"text\"}],"+
                        "\"rows\":[]}]}"), errors);
                spec.Summary = null; // true single-sheet spec
                var plan = DatabaseCompiler.Compile(spec);
                var hdr = plan.Stages.Where(s =>
                    s.Id.StartsWith("ds-hdr-",
                        StringComparison.Ordinal)).ToList();
                check(hdr.Count == 1 &&
                      hdr[0].Id == "ds-hdr-0" &&
                      ((JArray)hdr[0].Args["ranges"])
                          .OfType<JObject>()
                          .All(i => i["sheet"] == null),
                    "cycle13: single-sheet header keeps " +
                    "original stage shape (" + hdr.Count +
                    " hdr, sheets=" + plan.Sheets.Count +
                    ", id=" + (hdr.Count > 0
                        ? hdr[0].Id : "-") + ")");
            }
            // Journal: ranges/cells targets exact per item.
            check(RuntimeDiagnosticJournal
                      .StageItemsDetail(JObject.Parse(
                          "{\"sheet\":\"A\",\"ranges\":[" +
                          "{\"sheet\":\"A\",\"address\":\"A4:G4\"}," +
                          "{\"sheet\":\"B\",\"address\":\"A1:B1\"}]}"))
                      == ";items=2;targets=A!A4:G4,B!A1:B1",
                "cycle13: journal ranges targets exact");
            check(RuntimeDiagnosticJournal
                      .StageItemsDetail(JObject.Parse(
                          "{\"sheet\":\"A\",\"cells\":[" +
                          "{\"address\":\"C5\"}," +
                          "{\"sheet\":\"B\",\"address\":\"D5\"}]}"))
                      == ";items=2;targets=A!C5,B!D5",
                "cycle13: journal cells targets exact");
            // UI posts below Input + per-item sheet apply.
            {
                string root13 = Directory
                    .GetCurrentDirectory();
                string bubble = File.ReadAllText(
                    Path.Combine(root13,
                        "src/OMNIX.Core/Ui/ChatBubble.cs"));
                string settings = File.ReadAllText(
                    Path.Combine(root13,
                        "src/OMNIX.Core/Ui/Views/" +
                        "SettingsView.xaml.cs"));
                string update = File.ReadAllText(
                    Path.Combine(root13,
                        "src/OMNIX.Core/Ui/Views/" +
                        "WorkspaceView.Update.cs"));
                string chat13 = File.ReadAllText(
                    Path.Combine(root13,
                        "src/OMNIX.Core/Ui/Views/" +
                        "ChatView.xaml.cs"));
                check(bubble.Contains(
                          "DispatcherPriority.Background, action") &&
                      settings.Contains(
                          "DispatcherPriority.Background") &&
                      update.Contains(
                          "DispatcherPriority.Background") &&
                      chat13.Contains(
                          "RefreshConversationTheme") &&
                      !bubble.Contains(
                          "Dispatcher.BeginInvoke(action)"),
                    "cycle13: bubble/probe/progress/theme " +
                    "posts below Input priority");
                string adapter = File.ReadAllText(
                    Path.Combine(root13,
                        "src/OMNIX.Core/Context/" +
                        "ExcelHostAdapter.cs"));
                check(adapter.Contains("sheetFor") &&
                      adapter.Contains(
                          "itemArgs.Get(\"sheet\""),
                    "cycle13: batch apply/preview honour " +
                    "per-item sheet");
                // CI-predict: no orphan python gate, smoke
                // paths cover every payload input.
                string gates13 = File.ReadAllText(
                    Path.Combine(root13,
                        ".github/workflows/" +
                        "database-tests.yml"));
                bool allGatesWired = Directory
                    .GetFiles(Path.Combine(root13, "build"),
                        "check-*.py")
                    .All(f => gates13.Contains(
                        Path.GetFileName(f)));
                string smoke13 = File.ReadAllText(
                    Path.Combine(root13,
                        ".github/workflows/" +
                        "windows-smoke.yml"));
                check(allGatesWired &&
                      smoke13.Contains("- 'installer/**'") &&
                      smoke13.Contains("- 'build/**'") &&
                      smoke13.Contains("- 'src/**'"),
                    "cycle13: every check-*.py gate runs " +
                    "in CI, smoke covers payload inputs");
            }
        }

        // --- ReDoS: dialect/provider/router regexes time-boxed ---
        {
            var sw2 = Stopwatch.StartNew();
            string flood = new string('a', 60000) + "!";
            var m = OMNIX.Core.Util.RegexGuard.Match(flood,
                @"^(a+)+$");
            check(!m.Success && sw2.ElapsedMilliseconds < 5000,
                "redos: catastrophic pattern fails closed fast");
            check(OMNIX.Core.Util.RegexGuard.IsMatch(
                      "write_to_cell", @"^[A-Za-z_][A-Za-z0-9_]*$"),
                "redos: legitimate match still works");
            check(OMNIX.Core.Util.RegexGuard.MatchList(
                      "<parameter=a>1</parameter><parameter=b>2</parameter>",
                      @"<parameter=([A-Za-z_]*)>(.*?)</parameter\s*>",
                      System.Text.RegularExpressions.RegexOptions
                          .Singleline).Count == 2,
                "redos: MatchList returns all matches");
            string invokeFlood = string.Concat(
                Enumerable.Repeat("<invoke name=\"x\" ", 4000));
            sw2.Restart();
            var parsed = ToolCallParser.Parse(invokeFlood);
            check(sw2.ElapsedMilliseconds < 10000,
                "redos: invoke flood parse bounded");
            string root2 = Directory.GetCurrentDirectory();
            string tools = File.ReadAllText(Path.Combine(root2,
                "src/OMNIX.Core/Tools/Tools.cs"));
            check(!tools.Contains(
                      "Regex.Match(text,") &&
                  tools.Contains("RegexGuard.Match"),
                "redos: dialect matches go through RegexGuard");
        }
    }

    private static ModelVerificationResult Working(string model)
    {
        return new ModelVerificationResult
        {
            ModelId = model,
            State = ModelVerificationState.Working,
            ToolCallingVerified = true,
            ToolTransport = "native",
            Summary = "Working"
        };
    }
}
