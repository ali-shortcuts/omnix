using System;
using System.IO;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 08:07): Ask/Plan/
// Full enforcement first (backlog from 07:37). Gateway wiring is
// source-asserted (AiGateway not compiled into this test project);
// policy/settings/protocol logic runs for real.
public static class BughuntNet0807Tests
{
    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            dir = dir.Parent;
        string path = dir != null ? dir.FullName : Directory.GetCurrentDirectory();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    public static void Run(Action<bool, string> check)
    {
        // G1 (source-assert): Ask is Q&A only, but the gateway still
        // parsed text-protocol tool blocks and accepted native
        // tool_calls in Ask, feeding executor-block/repair loops that
        // instruct the model to emit tool calls; cross-app handoff
        // (other document's content) was appended to the Ask prompt.
        string gateway = Source("src", "OMNIX.Core", "AiGateway", "AiGateway.cs");
        check(gateway.Contains("askMode ? null : ToolCallParser.Parse"),
            "net0807 ask: text tool blocks not parsed in Ask (source)");
        check(gateway.Contains("ask_tool_calls_dropped"),
            "net0807 ask: native tool calls dropped in Ask (source)");
        check(gateway.Contains("!askMode && !string.IsNullOrEmpty(request.CrossAppHandoffText)"),
            "net0807 ask: cross-app handoff not sent in Ask (source)");

        // G2: mode-name variants must not loosen Ask to Plan.
        check(AgentModePolicy.Parse("حالت پرسش") == AgentMode.Ask &&
              AgentModePolicy.Parse("دسترسی‌کامل") == AgentMode.Edit &&
              AgentModePolicy.Parse("full_access") == AgentMode.Edit &&
              AgentModePolicy.Parse("حالت برنامه") == AgentMode.Plan,
            "net0807 mode parse: fa phrase/ZWNJ/full_access variants");

        // G3: Ask build redirect vs genuine questions.
        check(AgentModePolicy.AskBuildRedirect(
                  "Explain inventory, then build a database for it") != null,
            "net0807 ask redirect: explain-then-build still redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "دیتابیس را بساز و توضیح بده") != null,
            "net0807 ask redirect: fa build-then-explain redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Should I format the disk before installing?") == null &&
              AgentModePolicy.AskBuildRedirect(
                  "How do I build a database?") == null,
            "net0807 ask redirect: genuine questions answered (guard)");

        // G4: no confirmation can exist from Ask; a stale Ask-era
        // auto-apply must never validate a later Edit write.
        check(!AgentModePolicy.ConfirmationStillValid(AgentMode.Ask,
                  AgentMode.Edit, ToolNames.WriteToCell, "{}") &&
              AgentModePolicy.ConfirmationStillValid(AgentMode.Plan,
                  AgentMode.Edit, ToolNames.WriteToCell, "{}") &&
              !AgentModePolicy.ConfirmationStillValid(AgentMode.Edit,
                  AgentMode.Plan, ToolNames.WriteToCell, "{}"),
            "net0807 confirmation: Ask-era approval never valid");

        // G5: password-setting capability args under variant names
        // confirm even in Full access.
        check(AgentModePolicy.IsHighRisk(ToolNames.ExecuteOfficeCapability,
                  "{\"capability\":\"cell.set_value\",\"args\":{\"newPassword\":\"x\"}}") &&
              AgentModePolicy.IsHighRisk(ToolNames.ExecuteOfficeCapability,
                  "{\"capability\":\"cell.set_value\",\"args\":{\"pwd\":\"x\"}}") &&
              !AgentModePolicy.IsHighRisk(ToolNames.ExecuteOfficeCapability,
                  "{\"capability\":\"cell.set_value\",\"args\":{\"value\":\"x\"}}"),
            "net0807 high-risk: newPassword/pwd args confirm in Edit");

        // G6: namespaced camelCase / backslash tool names normalize
        // onto the whitelist (gating sees the same tool dispatch does);
        // unknown names stay unwhitelisted.
        check(ToolNames.Normalize("functions.writeToCell") == ToolNames.WriteToCell &&
              ToolNames.Normalize("functions\\write_to_cell") == ToolNames.WriteToCell &&
              !ToolNames.IsWhitelisted(ToolNames.Normalize("evil.delete_everything")),
            "net0807 tool names: namespaced camelCase/backslash normalize");

        // G7: key-like values in provider/language fields must not
        // leak through read_omnix_settings; a key pasted as
        // businessLocale is rejected at parse (it rides the prompt).
        string keyLike = "sk-" + "proj-abcdefghijklmnopqrstuvwxyz0123456789ABCD";
        var settings = OmnixSettings.CreateDefaults();
        settings.SelectedProviderId = keyLike;
        settings.PendingProviderId = keyLike;
        string read = ModelSelfAccess.ReadSettings(settings, id => false, "Excel", null);
        check(!read.Contains(keyLike),
            "net0807 settings read: key-like provider ids redacted");
        string error;
        var badLocale = ModelSelfAccess.Parse(
            "{\"changes\":{\"businessLocale\":\"" + keyLike + "\"}}",
            OmnixSettings.CreateDefaults(), "Excel", out error);
        check(badLocale == null && error != null,
            "net0807 settings parse: key-like businessLocale rejected");

        // G8: corrupt/key-like pending model must drop the whole
        // pending switch, never switch provider alone (that silently
        // replaces the selected model with the provider's saved one).
        var pending = OmnixSettings.CreateDefaults();
        pending.SelectedProviderId = "kilo";
        pending.PendingProviderId = "groq";
        pending.PendingModel = keyLike;
        ModelSelfAccess.ApplyPending(pending);
        check(pending.SelectedProviderId == "kilo" &&
              pending.PendingProviderId == null && pending.PendingModel == null,
            "net0807 pending: invalid pending model drops whole switch");

        // G9: signature scan error fields: errorMessage is an error
        // field; echoed choices/message content is not.
        check(!ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"errorMessage\":\"invalid temperature\",\"request\":{\"tools\":[{\"type\":\"function\"}],\"note\":\"tools not supported\"}}"),
            "net0807 signature: errorMessage scanned, echo ignored");
        check(!ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"error\":{\"message\":\"invalid temperature\"},\"response\":{\"message\":\"tools not supported\"}}"),
            "net0807 signature: echoed response content ignored");
        check(ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"errorMessage\":\"tools not supported for this model\"}"),
            "net0807 signature: real errorMessage rejection detected (guard)");

        // G10: clause tying across sentence/clause boundaries.
        check(!ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"error\":{\"message\":\"tools are available. temperature is invalid\"}}"),
            "net0807 signature: sentence boundary breaks clause");
        check(!ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "{\"error\":{\"message\":\"max_tokens: 99999; temperature unsupported\"}}"),
            "net0807 signature: max_tokens value + unrelated unsupported");
        check(ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "{\"error\":{\"message\":\"'max_tokens' is not supported with this model. Use 'max_completion_tokens' instead.\"}}"),
            "net0807 signature: real max_tokens rejection detected (guard)");
    }
}
