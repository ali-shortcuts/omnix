using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Localization;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;

// Residual round (Ali real-Excel): NVIDIA payload cap/max_tokens,
// fa/en activity labels, instant Stop visual, busy composer no clip,
// default black theme, bigger Arial settings/activity fonts, monitor
// click particles + distinct rootCauses, docs failover removed.
internal static class ResidualFixTests
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
    private static string Read(string root, string rel)
    {
        string p = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(p) ? File.ReadAllText(p) : "";
    }

    public static void Run(Action<bool, string> check)
    {
        string root = Root();

        // NVIDIA: compact payload + max_tokens, model preserved
        // (source-pinned: client/models pull WPF-bound Errors into
        // the net8 test project; behaviour is in BuildPayload).
        string client = Read(root,
            "src/OMNIX.Core/AiGateway/Http/OpenAiCompatibleClient.cs");
        string models = Read(root,
            "src/OMNIX.Core/AiGateway/Models/Models.cs");
        check(client.Contains("integrate.api.nvidia.com") &&
              client.Contains("payload[\"max_tokens\"] = NvidiaMaxTokens") &&
              client.Contains("NvidiaMaxTokens = 2048") &&
              client.Contains("ChatRequestBudgeter.Apply(request, IsNvidia)"),
            "residual: NVIDIA payload max_tokens cap");
        check(models.Contains("Apply(ChatRequest source, bool compact)") &&
              models.Contains("compact ? 12 * 1024") &&
              models.Contains("compact ? 16 * 1024") &&
              models.Contains("compact ? 8 * 1024"),
            "residual: NVIDIA compact payload budget");

        // Activity labels fa/en, exact tool/target preserved.
        check(ActivityLabels.Localize("waiting for model · round 2", "en")
                == "Waiting for model · Round 2",
            "residual: activity label en");
        string fa = ActivityLabels.Localize(
            "3/109 · ساخت · Sheet1!A1 · tool=create_data_table · ribbon=Home · action=apply", "fa");
        check(fa.Contains("ابزار=create_data_table") &&
              fa.Contains("روبان=Home") && fa.Contains("عمل=اجرا") &&
              fa.Contains("Sheet1!A1"),
            "residual: activity stage label fa, target exact");
        check(ActivityLabels.Localize("load_skill · afghan-business", "fa")
                .StartsWith("مهارت"),
            "residual: activity skill label fa");
        check(ActivityLabels.Localize("read_range · Sheet1!A1", "fa")
                == "read_range · Sheet1!A1",
            "residual: exact tool label unchanged");
        // Tool lifecycle phases are distinct chronological lines.
        check(ActivityLabels.Localize("build_database · inspect", "fa")
                == "build_database · بررسی مقصد" &&
              ActivityLabels.Localize("build_database · preview", "fa")
                == "build_database · پیش‌نمایش" &&
              ActivityLabels.Localize("build_database · complete", "en")
                == "build_database · complete" &&
              ActivityLabels.Localize("build_database · cancelled", "fa")
                == "build_database · لغو شد",
            "residual: activity tool-phase labels fa/en distinct");

        // Where/why/scope + per-step speed (Ali: show where the
        // model/OMNIX goes, what it calls/reads/searches and why,
        // and the speed of each step; counts only, never values).
        check(ActivityLabels.WhereWhy("search_document")
                == "at=document · why=find_in_document" &&
              ActivityLabels.WhereWhy("search_conversation")
                == "at=conversation · why=find_in_conversation" &&
              ActivityLabels.WhereWhy("build_database")
                == "at=database · why=build_database" &&
              ActivityLabels.WhereWhy("unknown_tool")
                == "at=office · why=run_tool",
            "activity: where/why tokens per tool");
        check(ActivityLabels.Localize(
                "search_document · at=document · why=find_in_document · queryChars=12 · inspect", "en")
                == "search_document · at=document · why=find in document · qChars=12 · inspect" &&
              ActivityLabels.Localize(
                "read_selection · Sheet1!A1 · at=selection · why=inspect_selection", "fa")
                .Contains("در=انتخاب فعلی") &&
              ActivityLabels.Localize(
                "read_selection · Sheet1!A1 · at=selection · why=inspect_selection", "fa")
                .Contains("برای=بررسی انتخاب"),
            "activity: where/why/scope localized fa/en, target exact");
        check(ActivityLabels.FormatStepTiming(
                TimeSpan.FromMilliseconds(3200),
                TimeSpan.FromSeconds(12), "en")
                == "+3.2s/12s" &&
              ActivityLabels.FormatDuration(
                TimeSpan.FromMilliseconds(400), "en") == "400ms" &&
              ActivityLabels.FormatDuration(
                TimeSpan.FromSeconds(65), "en") == "1:05m",
            "activity: per-step timing format");
        string executorSrc = Read(root,
            "src/OMNIX.Core/Tools/ToolExecutor.cs");
        string gatewaySrc = Read(root,
            "src/OMNIX.Core/AiGateway/AiGateway.cs");
        check(executorSrc.Contains("SafeScopeDetail(call)") &&
              executorSrc.Contains("\"queryChars=\"") &&
              executorSrc.Contains("stepMs=") &&
              executorSrc.Contains("totalMs=") &&
              gatewaySrc.Contains("why=await_reply") &&
              gatewaySrc.Contains("provider.Info.DisplayName"),
            "activity: scope counts + monitor stepMs + provider destination");
        string chatSrc = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        check(chatSrc.Contains("FormatStepTiming(") &&
              chatSrc.Contains("_lastStepStartElapsed") &&
              chatSrc.Contains("DateTime.Now.ToString(\"HH:mm\")"),
            "activity: chronological minute + step/total lines");

        // Exact error/refusal evidence: provider/model + why +
        // safe evidence fields, localized, no response text.
        check(ActivityLabels.Localize(
                "no valid answer · NVIDIA · model-x · why=provider_error · evidence=error=PROVIDER_ERROR · HTTP=429 · category=quota", "en")
                .Contains("No valid answer · NVIDIA · model-x") &&
              ActivityLabels.Localize(
                "no valid answer · NVIDIA · model-x · why=provider_error · evidence=error=PROVIDER_ERROR · HTTP=429", "fa")
                .Contains("پاسخ معتبر نیامد") &&
              ActivityLabels.Localize(
                "no valid answer · P · m · why=provider_refusal · evidence=finish=content_filter · chars=0", "en")
                .Contains("why=model refused (content filter)"),
            "activity: exact error/refusal evidence localized");
        check(gatewaySrc.Contains("ReportNoValidAnswer(toolExecutor, provider,") &&
              gatewaySrc.Contains("capability_evidence") &&
              gatewaySrc.Contains("\"provider_refusal\"") &&
              gatewaySrc.Contains("\"text_without_tool\"") &&
              gatewaySrc.Contains("SafeProviderErrorFields(ex.TechnicalDetails)"),
            "activity: no-valid-answer evidence wired at failure exits");

        // Default black theme.
        check(OmnixSettings.CreateDefaults().Theme == ThemeMode.Dark,
            "residual: default theme Dark/black");
        check(Read(root, "src/OMNIX.Core/Theming/Themes/Dark.xaml")
                .Contains("C.Background\">#000000"),
            "residual: dark background pure black");

        // Stop instant visual + busy composer no clip + fonts.
        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string xaml = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        check(chat.Contains("_stopRequested = true") &&
              chat.Contains("StopButton.IsEnabled = false") &&
              chat.Contains("S.Chat.Stopping"),
            "residual: Stop instant visual in same click");
        check(chat.Contains("ApplyComposerMaxHeight") &&
              chat.Contains("Math.Max(210, Math.Min(248") &&
              xaml.Contains("MaxHeight=\"62\""),
            "residual: busy composer cannot clip Stop/activity");
        // Dense edge-to-edge activity box (Ali): tiny timestamp/
        // clock, small one-line entries, no left/right frame.
        check(xaml.Contains("ExecutionElapsed\" Grid.Column=\"0\" FontSize=\"9\"") &&
              xaml.Contains("ExecutionDetails\" Grid.Row=\"4\" Visibility=\"Collapsed\" Margin=\"0,1,0,1\" Padding=\"0\" CornerRadius=\"0\" BorderThickness=\"0,1,0,1\"") &&
              xaml.Contains("TextWrapping=\"NoWrap\" HorizontalScrollBarVisibility=\"Hidden\"") &&
              xaml.Contains("FontSize=\"9.5\" Padding=\"4,1\" Block.LineHeight=\"12\""),
            "residual: activity dense one-line edge-to-edge, tiny clock");
        string settings = Read(root, "src/OMNIX.Core/Ui/Views/SettingsView.xaml");
        check(settings.Contains("FontFamily=\"Arial, Tahoma\" FontSize=\"14.5\"") &&
              settings.Contains("<Setter Property=\"FontSize\" Value=\"13.5\" />"),
            "residual: settings Arial bigger");

        // Monitor: every real click + distinct rootCauses.
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-residual-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            for (int i = 0; i < 3; i++)
                BugMonitor.RecordStructured("warning", "provider",
                    "provider_call_end", "error", "provider timeout",
                    "error=TIMEOUT", 50000, null, "Excel", "16.0",
                    "trace-residual", true);
            BugMonitor.RecordStructured("warning", "tool",
                "executor_result", "failed", "tool failed",
                "failure=sheet missing", 10, null, "Excel", "16.0",
                "trace-residual", true);
            BugMonitor.FlushPending();
            JObject doc;
            using (var reader = new JsonTextReader(new StringReader(
                File.ReadAllText(BugMonitor.BugFilePath)))
                { DateParseHandling = DateParseHandling.None })
                doc = JObject.Load(reader);
            string journal = Read(root,
                "src/OMNIX.Core/Logging/RuntimeDiagnosticJournal.cs");
            check(journal.Contains("\"click=\" + click") &&
                  journal.Contains("a.StartsWith(\"show_\"") &&
                  journal.Contains("Every real click is recorded"),
                "residual: every real click particle, show_* dedupe only");
            var causes = (JArray)doc["summary"]["rootCauses"];
            int timeoutCauses = 0;
            foreach (JObject c in causes)
                if (((string)c["detail"] ?? "").Contains("TIMEOUT"))
                    timeoutCauses++;
            check(timeoutCauses == 1 && causes.Count == 2,
                "residual: rootCauses distinct");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
        }

        // PR220 Windows harness must match the shipped UI semantics:
        // eye is a ToggleButton (Button cast throws on Windows),
        // activity header is Waiting-only (stage in history), and
        // the model combo holds kept/current only (discovered
        // models stay in the list). Stale assertions failed CI
        // while every Linux test stayed green.
        string harness = Read(root,
            "build/workspace-startup-acceptance.ps1");
        check(harness.Contains(
                  "(ToggleButton)settings.FindName(\"ApiKeyEyeButton\")") &&
              !harness.Contains(
                  "(Button)settings.FindName(\"ApiKeyEyeButton\")") &&
              harness.Contains(
                  "liveText.Text==\"Waiting for model\"") &&
              !harness.Contains("liveText.Text.Contains(\"3/12\")") &&
              harness.Contains(
                  "!model.Items.Contains(\"CaseModel\")"),
            "residual: Windows harness matches eye/header/combo UI");

        // Docs: failover/switch dialog removed from current docs.
        string docs = Read(root, "docs/PROVIDER_MATRIX.md") +
            Read(root, "docs/ARCHITECTURE.md") +
            Read(root, "OMNIX-MASTER-SPEC.md");
        check(!docs.Contains("suggest* a usable alternative") &&
              !docs.Contains("FailoverPolicy (≥3") &&
              docs.Contains("no switch dialog") &&
              docs.Contains("دیالوگ تعویض Provider وجود ندارد"),
            "residual: docs failover removed");
    }
}
