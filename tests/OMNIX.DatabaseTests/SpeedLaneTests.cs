using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using OMNIX.Core.AiGateway;
using OMNIX.Core.Tools;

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

        // --- activity dedupe never crosses a request boundary ---
        {
            string te = File.ReadAllText(Path.Combine(
                Directory.GetCurrentDirectory(),
                "src/OMNIX.Core/Tools/ToolExecutor.cs"));
            check(te.Contains("phase == \"context_read\"") &&
                  te.Contains("_lastActivityUiKey = terminal ? \"\" : uiKey"),
                "speed: activity dedupe resets at request/terminal");
        }

        // --- shared repair budget ---
        {
            int mutation = 0, protocol = 0, total = 0;
            check(RepairTurnBudget.TrySpend(ref mutation, 2, ref total),
                "speed: repair 1 granted");
            check(RepairTurnBudget.TrySpend(ref protocol, 3, ref total),
                "speed: repair 2 granted");
            check(RepairTurnBudget.TrySpend(ref mutation, 2, ref total),
                "speed: repair 3 granted");
            check(!RepairTurnBudget.TrySpend(ref mutation, 2, ref total),
                "speed: per-kind cap still enforced");
            check(RepairTurnBudget.TrySpend(ref protocol, 3, ref total),
                "speed: repair 4 granted");
            check(total == RepairTurnBudget.MaxTotalRepairTurns,
                "speed: shared total reached");
            check(!RepairTurnBudget.TrySpend(ref protocol, 3, ref total),
                "speed: shared budget stops stacked repair rounds");
            check(protocol == 2 && total == 4,
                "speed: refused repair spends nothing");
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
