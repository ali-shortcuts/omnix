using System;
using System.IO;
using Newtonsoft.Json;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Every connected model works, native tool calling or not: text
// protocol shapes strong/weak models emit, local repair, first-of-
// parallel execution contract (gateway wiring), full-chat monitor
// capture with secret redaction, and the default-on opt-out setting.
public static class TextProtocolMonitorTests
{
    private static bool Is(ToolCall call, string tool, string argPart)
    {
        return call != null && call.Name == tool &&
            (argPart == null ||
             (call.ArgumentsJson ?? "").Contains(argPart));
    }

    public static void Run(Action<bool, string> check)
    {
        // --- Text shapes from models without native tool calling ---
        check(Is(ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":\"سلام\"}}"),
            ToolNames.WriteToCell, "سلام"),
            "textproto: bare OMNIX JSON");
        check(Is(ToolCallParser.Parse(
            "{\"name\":\"read_document_map\",\"arguments\":\"{\\\"offset\\\":0}\"}"),
            ToolNames.ReadDocumentMap, "offset"),
            "textproto: OpenAI name/arguments stringified");
        check(Is(ToolCallParser.Parse(
            "{\"function\":\"load_skill\",\"parameters\":{\"domain\":\"excel-database\"}}"),
            ToolNames.LoadSkill, "excel-database"),
            "textproto: function/parameters dialect");
        check(Is(ToolCallParser.Parse(
            "```json\n{\"tool\":\"build_database\",\"args\":{\"template\":\"shop\"}}\n```"),
            ToolNames.BuildDatabase, "shop"),
            "textproto: json fence");
        check(Is(ToolCallParser.Parse(
            "حتماً، الان می‌سازم:\n{\"tool\":\"create_data_table\",\"args\":{\"sheet\":\"Data\",\"headers\":[\"نام\"]}}"),
            ToolNames.CreateDataTable, "Data"),
            "textproto: prose then embedded JSON");
        check(Is(ToolCallParser.Parse(
            "<function=write_to_cell>{\"sheet\":\"S\",\"address\":\"B2\",\"value\":5}</function>"),
            ToolNames.WriteToCell, "B2"),
            "textproto: function tag");
        check(Is(ToolCallParser.Parse(
            "<function_calls><invoke name=\"format_range\">" +
            "<parameter name=\"sheet\">S</parameter>" +
            "<parameter name=\"address\">A1:B2</parameter>" +
            "<parameter name=\"bold\">true</parameter></invoke></function_calls>"),
            ToolNames.FormatRange, "A1:B2"),
            "textproto: Anthropic invoke/parameter");
        check(Is(ToolCallParser.Parse(
            "{\"writeToCell\":{\"sheet\":\"S\",\"address\":\"C3\",\"value\":\"x\"}}"),
            ToolNames.WriteToCell, "C3"),
            "textproto: single-key camelCase shape");
        check(Is(ToolCallParser.Parse(
            "write_to_cell({\"sheet\":\"S\",\"address\":\"D4\",\"value\":\"y\"})"),
            ToolNames.WriteToCell, "D4"),
            "textproto: function-style JSON object arg");
        check(Is(ToolCallParser.Parse(
            "I'll write it now.\nwrite_cell(sheet='S', address='E5', value='z')"),
            ToolNames.WriteToCell, "E5"),
            "textproto: prose then line-anchored alias call");

        // --- Repair, salvage, parallel ---
        check(Is(ToolCallParser.Parse(
            "```omnix_tool\n{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":True,}}\n```"),
            ToolNames.WriteToCell, "true"),
            "textproto: trailing comma + Python True repaired");
        check(Is(ToolCallParser.Parse(
            "```omnix_tool\n{\"tool\":\"read_selection\",\"args\":{}}"),
            ToolNames.ReadSelection, null),
            "textproto: incomplete fence salvaged");
        var parallel = ToolCallParser.Parse(
            "```omnix_tool\n{\"tool\":\"read_document_map\",\"args\":{}}\n```\n" +
            "```omnix_tool\n{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":1}}\n```");
        check(Is(parallel, ToolNames.ReadDocumentMap, null),
            "textproto: parallel text calls execute first, not reject");
        check(ToolNames.Normalize("buildDatabase") == ToolNames.BuildDatabase &&
              ToolNames.Normalize("create_database") == ToolNames.BuildDatabase &&
              ToolNames.Normalize("functions.readMap") == ToolNames.ReadDocumentMap,
            "textproto: camelCase/synonym names normalize to whitelist");

        // --- Safety: prose and unknown tools never become calls ---
        check(ToolCallParser.Parse(
            "The write_to_cell tool writes a value to a cell.") == null,
            "textproto: prose mentioning a tool is not a call");
        check(ToolCallParser.Parse(
            "{\"tool\":\"delete_everything\",\"args\":{}}") == null,
            "textproto: bare unknown tool rejected");
        check(ToolCallParser.Parse(
            "{\"name\":\"shell\",\"arguments\":{}}") == null,
            "textproto: bare shell rejected");

        // --- Opt-out setting: default ON, explicit false opts out ---
        check(new OmnixSettings().MonitorFullChatTextEnabled,
            "monitor: full chat text default on (new settings)");
        check(OmnixSettings.CreateDefaults().MonitorFullChatTextEnabled,
            "monitor: full chat text default on (defaults)");
        var legacy = JsonConvert.DeserializeObject<OmnixSettings>("{}");
        check(legacy != null && legacy.MonitorFullChatTextEnabled,
            "monitor: legacy settings file without field stays on");
        var optedOut = JsonConvert.DeserializeObject<OmnixSettings>(
            "{\"MonitorFullChatText\":false}");
        check(optedOut != null && !optedOut.MonitorFullChatTextEnabled,
            "monitor: explicit false opts out");

        // --- Journal: full text, provider/model, secrets redacted ---
        string marker = "chatprobe" + Guid.NewGuid().ToString("N")
            .Substring(0, 8);
        RuntimeDiagnosticJournal.BeginRequest("Excel", true, 10, 0, false);
        RuntimeDiagnosticJournal.SetProvider("nvidia", "some/model-x");
        RuntimeDiagnosticJournal.ChatText("user",
            marker + " دیتابیس دوکان بساز api_key=sk-" + "SECRETVALUE123456",
            "at=request_start;mutation=True");
        RuntimeDiagnosticJournal.ChatText("model",
            marker + " reply text", "round=1;transport=text_protocol");
        RuntimeDiagnosticJournal.UserVisibleOutcome("error",
            marker + " exact visible failure", "malformed_tool_args",
            "tool=write_to_cell;detail=arguments_not_json_object");
        RuntimeDiagnosticJournal.CompleteRequest(
                RuntimeDiagnosticJournal.CurrentTraceId, "runtime_failure", 0, 0,
            false);
        string eventsPath = Path.Combine(Logger.LogsDir,
            "runtime-events.jsonl");
        string events = File.Exists(eventsPath)
            ? File.ReadAllText(eventsPath) : "";
        int at = events.IndexOf(marker, StringComparison.Ordinal);
        string tail = at >= 0 ? events.Substring(at) : "";
        check(tail.Contains("chat_text") &&
              tail.Contains("دیتابیس دوکان بساز") &&
              tail.Contains("reply text"),
            "monitor: full user+model chat text recorded");
        check(tail.Contains("user_visible_outcome") &&
              tail.Contains("exact visible failure") &&
              tail.Contains("malformed_tool_args"),
            "monitor: exact user-visible error + why recorded");
        check(tail.Contains("\"provider\":\"nvidia\"") &&
              tail.Contains("\"model\":\"some/model-x\""),
            "monitor: selected provider/model identity recorded");
        check(!tail.Contains("sk-" + "SECRETVALUE123456"),
            "monitor: API key never recorded in chat text");
        check(RuntimeDiagnosticJournal.CategoryOf("chat_text") == "chat" &&
              RuntimeDiagnosticJournal.CategoryOf("user_visible_outcome") ==
                  "error",
            "monitor: chat/outcome categories");

        // --- Gateway wiring (source contract) ---
        string root = RepoRoot();
        if (root != null)
        {
            string gateway = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/AiGateway/AiGateway.cs"));
            check(!gateway.Contains("runtime stopped safely") &&
                  !gateway.Contains("BlocksOfficeActions"),
                "gateway: no runtime-stopped / blocked-model path");
            check(gateway.Contains("multiple_native_first_executed") &&
                  gateway.Contains("forceTextProtocol = true") &&
                  gateway.Contains("text_protocol") &&
                  gateway.Contains("capability_evidence"),
                "gateway: parallel first-call + text-protocol repair");
            check(gateway.Contains("RecordChatText(\"user\"") &&
                  gateway.Contains("RecordChatText(\"model\"") &&
                  gateway.Contains("UserVisibleOutcome"),
                "gateway: full chat + exact outcome capture wired");
            // No runtime preselection: empty Models stays empty.
            bool adapterFallback = false;
            foreach (string file in Directory.GetFiles(Path.Combine(root,
                "src/OMNIX.Core/AiGateway/Adapters"), "*.cs"))
            {
                string adapter = File.ReadAllText(file);
                if (adapter.Contains(": Info.DefaultModel") ||
                    adapter.Contains("? Info.DefaultModel") ||
                    adapter.Contains("_firstModel") ||
                    adapter.Contains("\"local-model\""))
                    adapterFallback = true;
            }
            check(!adapterFallback &&
                  gateway.Contains("no_model_selected") &&
                  gateway.Contains("Detect models and select a detected model"),
                "gateway: no preselection; clear select-model message");
            string settingsView = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/Ui/Views/SettingsView.xaml"));
            check(settingsView.Contains("MonitorFullChatCheck") &&
                  settingsView.Contains("S.Settings.MonitorFullChatNote"),
                "settings: opt-out checkbox + disclosure visible");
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
