using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Old-code audit lane B regressions (core/agent/tools): exact high-risk
// capability confirmation, native schema completeness, capture cap,
// diagnostic whitelist drift, bug-monitor canary, NaN bounds, preview
// secret redaction. COM/WPF-only paths are pinned by source contract
// (same precedent as InstallerContractTests); pure paths run directly.
internal static class OldCoreAuditTests
{
    private static Action<bool, string> _check;

    private static void Check(bool condition, string name)
    {
        _check(condition, name);
    }

    private static string RepoRoot()
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            if (File.Exists(Path.Combine(cwd, "src", "OMNIX.Core", "Tools", "Tools.cs")))
                return cwd;
            cwd = Path.GetDirectoryName(cwd);
        }
        return Directory.GetCurrentDirectory();
    }

    private static string Source(params string[] parts)
    {
        string path = RepoRoot();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private static bool EditConfirms(string capability, string argsJson)
    {
        return AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
            "execute_office_capability",
            "{\"capability\":\"" + capability + "\",\"args\":" +
            (argsJson ?? "{}") + "}");
    }

    public static void Run(Action<bool, string> check)
    {
        _check = check;
        RiskTests();
        SchemaTests();
        CaptureTests();
        DiagnosticWhitelistTests();
        BugMonitorCanaryTests();
        CapabilityArgContractTests();
    }

    private static void RiskTests()
    {
        // Destructive / document-wide capabilities that the old substring
        // markers missed must confirm in Edit mode.
        string[] destructive =
        {
            "range.clear_contents", "range.clear_formats", "range.clear_all",
            "range.merge", "range.unmerge", "range.hide_rows",
            "range.hide_columns", "range.remove_duplicates",
            "range.delete_rows", "range.delete_columns", "range.fill_down",
            "range.fill_right", "range.copy", "range.copy_values",
            "range.find_replace", "sort.range", "validation.clear",
            "filter.clear", "conditional.clear", "selection.clear_formatting",
            "hyperlink.remove_selection", "animation.clear", "notes.clear",
            "print_area.clear", "comment.delete_all", "chart.delete",
            "shape.delete", "table.delete", "table.delete_row",
            "table.delete_column", "table.merge_cells", "table.resize",
            "bookmark.delete", "name.delete", "note.delete",
            "content_control.delete", "worksheet.delete",
            "worksheet.visibility", "workbook.protect_structure",
            "workbook.unprotect", "worksheet.protect", "worksheet.unprotect",
            "review.accept_all", "review.reject_all",
            "review.accept_selection", "review.reject_selection",
            "review.track_changes", "text.find_replace", "header.set",
            "footer.set", "header.first_page", "footer.first_page",
            "page.header_footer", "picture.insert", "slide.delete",
            "slide.layout", "presentation.size", "goal_seek"
        };
        foreach (string id in destructive)
            Check(EditConfirms(id, null),
                "oldcore risk: Edit confirms " + id);

        // Capability ids match exactly and case-insensitively.
        Check(EditConfirms("Range.Clear_Contents", null),
            "oldcore risk: capability id case-insensitive");

        // A password argument confirms whatever the capability.
        Check(EditConfirms("worksheet.rename",
                "{\"name\":\"Data\",\"password\":\"x\"}"),
            "oldcore risk: password arg confirms");

        // Routine capabilities auto-apply in Edit even when user text in
        // the arguments contains old marker words (false positives).
        Check(!EditConfirms("shape.text",
                "{\"slide\":1,\"shape\":1,\"text\":\"delete the password note\"}"),
            "oldcore risk: marker words in text do not confirm");
        Check(!EditConfirms("range.style",
                "{\"address\":\"A1\",\"style\":\"clear_all\"}"),
            "oldcore risk: marker word in style name does not confirm");
        Check(!AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                "write_to_cell",
                "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":\"delete password\"}"),
            "oldcore risk: marker words in cell value do not confirm");
        Check(!EditConfirms("selection.font", "{\"bold\":true}"),
            "oldcore risk: routine capability no confirm");

        // Unparseable capability JSON fails closed (confirm), never
        // silently auto-applies an unknown write.
        Check(AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                "execute_office_capability", "{not json"),
            "oldcore risk: unparseable capability args confirm");
        Check(AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                "execute_office_capability", "{}"),
            "oldcore risk: missing capability id confirms");

        // Plan still confirms everything; Ask still blocks (no confirm).
        Check(AgentModePolicy.RequiresConfirmation(AgentMode.Plan,
                "execute_office_capability",
                "{\"capability\":\"selection.font\",\"args\":{}}"),
            "oldcore risk: Plan confirms routine capability");
        Check(!AgentModePolicy.RequiresConfirmation(AgentMode.Ask,
                "execute_office_capability",
                "{\"capability\":\"slide.delete\",\"args\":{}}"),
            "oldcore risk: Ask does not confirm (blocked instead)");
    }

    private static JObject OpenAiTool(string name)
    {
        foreach (JObject tool in ToolSchemas.BuildOpenAiTools())
        {
            var fn = (JObject)tool["function"];
            if ((string)fn["name"] == name) return fn;
        }
        return null;
    }

    private static bool HasProp(JObject fn, string prop, string type)
    {
        if (fn == null) return false;
        var props = (JObject)((JObject)fn["parameters"])["properties"];
        var schema = props[prop] as JObject;
        return schema != null && (string)schema["type"] == type;
    }

    private static bool IsRequired(JObject fn, string prop)
    {
        if (fn == null) return false;
        var required = ((JObject)fn["parameters"])["required"] as JArray;
        return required != null && required.Any(t => (string)t == prop);
    }

    private static void SchemaTests()
    {
        // submit_execution_plan supports append:true (ExecutionPlan +
        // playbooks); the native schema must declare it.
        var submit = OpenAiTool("submit_execution_plan");
        Check(HasProp(submit, "append", "boolean") &&
              !IsRequired(submit, "append"),
            "oldcore schema: submit_execution_plan declares optional append");

        // get_office_template compiler inputs (DocumentCompiler via
        // OfficePlaybooks.Template) must be declared, and name is not
        // required on the compiler path.
        var template = OpenAiTool("get_office_template");
        Check(HasProp(template, "paragraphs", "array") &&
              HasProp(template, "sections", "array") &&
              HasProp(template, "slides", "array"),
            "oldcore schema: get_office_template declares compiler inputs");
        Check(!IsRequired(template, "name"),
            "oldcore schema: get_office_template name optional");

        // Word paragraph-targeted reads (ReadOnlyCitations) must be
        // declared on read_document_section.
        var section = OpenAiTool("read_document_section");
        Check(HasProp(section, "paragraph", "integer"),
            "oldcore schema: read_document_section declares paragraph");

        // Gemini dialect carries the same declarations (uppercase types).
        string gemini = ToolSchemas.BuildGeminiTools().ToString();
        Check(gemini.Contains("\"append\"") && gemini.Contains("\"paragraphs\"") &&
              gemini.Contains("\"paragraph\""),
            "oldcore schema: Gemini dialect declares append/compiler/paragraph");
    }

    private static void CaptureTests()
    {
        // Explicit Vision captures obey the same hard cap as automatic
        // ones; the executor must route through the pure helper.
        Check(VisualLoop.OversizedCaptureMessage(VisualLoop.MaxCapturePngBytes) == null,
            "oldcore capture: at-cap capture acceptable");
        string over = VisualLoop.OversizedCaptureMessage(
            VisualLoop.MaxCapturePngBytes + 1);
        Check(over != null && over.Contains("too large"),
            "oldcore capture: over-cap capture rejected with reason");
        Check(VisualLoop.OversizedCaptureMessage(0) != null,
            "oldcore capture: empty capture rejected");
        string executor = Source("src", "OMNIX.Core", "Tools", "ToolExecutor.cs");
        Check(executor.Contains("OversizedCaptureMessage"),
            "oldcore capture: executor enforces cap on explicit captures");
    }

    private static void DiagnosticWhitelistTests()
    {
        // Every journal event/status the code emits must survive the
        // DiagnosticReport export whitelist (source contract: the file
        // itself needs WPF-adjacent ErrorCode, so it is not compiled here).
        string report = Source("src", "OMNIX.Core", "Logging", "DiagnosticReport.cs");
        string[] events = { "duplicate_breaker", "provider_failover", "provider_finish" };
        foreach (string e in events)
            Check(report.Contains("\"" + e + "\""),
                "oldcore diag: event whitelisted " + e);
        string[] statuses =
        {
            "approved", "ask_blocked_write", "ask_mode_blocked", "auto_loaded",
            "auto_loaded_after_gate", "auto_loaded_composition",
            "auto_loaded_pinned", "content_filter",
            "continue_verified_progress", "edit_mode_auto_apply", "empty",
            "finish_length", "journal_failed", "journalled", "loaded",
            "loaded_composition", "oversized_dropped", "pass", "reject",
            "rejected_reverted", "revert_failed", "skipped_no_vision",
            "switch_and_retry", "switch_only", "tripped", "unresolved",
            "warn_blocked"
        };
        foreach (string s in statuses)
            Check(report.Contains("\"" + s + "\""),
                "oldcore diag: status whitelisted " + s);
    }

    private static void BugMonitorCanaryTests()
    {
        // The self-check canary must feed real (fake) secrets through
        // redaction and assert none survive — not redact an already
        // redacted string and search for absent canaries.
        string monitor = Source("src", "OMNIX.Core", "Logging", "BugMonitor.cs");
        Check(!monitor.Contains("\"api_key=<redacted>\""),
            "oldcore bugmonitor: canary is not pre-redacted");
        Check(monitor.Contains("canary123") && monitor.Contains("example.invalid"),
            "oldcore bugmonitor: canary input carries fake secrets");

        // And the redactor really does strip that shape of input.
        string redacted = LogRedactor.RedactForExport(
            "api_" + "key=" + "can" + "ary123 url=https://exam" + "ple.invalid/x?k=can" + "ary123 " +
            "path=C:\\Users\\canary\\file.txt mail=canary@example.invalid");
        Check(!redacted.Contains("canary123") &&
              !redacted.Contains("example.invalid") &&
              !redacted.Contains("canary\\file"),
            "oldcore bugmonitor: export redaction strips canary secrets");
    }

    private static void CapabilityArgContractTests()
    {
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        // CapabilityArgs.D must reject NaN (bounds comparisons are false
        // for NaN, so "NaN" used to pass straight to COM).
        Check(engine.Contains("double.IsNaN"),
            "oldcore capargs: D rejects NaN");
        // PreviewDetail must redact secret keys case-insensitively and
        // nested, not only top-level exact "password".
        Check(engine.Contains("RedactPreviewSecrets"),
            "oldcore capargs: preview redacts nested/cased secret keys");
    }
}
