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
              xaml.Contains("MaxHeight=\"114\""),
            "residual: busy composer cannot clip Stop/activity");
        check(xaml.Contains("ExecutionText\" Grid.Column=\"1\" FontFamily=\"Arial, Tahoma\" FontSize=\"13.5\"") &&
              xaml.Contains("FontSize=\"13\" Padding=\"2,1\" Block.LineHeight=\"19\""),
            "residual: activity Arial bigger");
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
