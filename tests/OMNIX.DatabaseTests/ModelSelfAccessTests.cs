using System;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

internal static class ModelSelfAccessTests
    {
        public static void Run(Action<bool, string> check)
        {
            check(ToolNames.IsWhitelisted(ToolNames.ListOmnixTools) &&
                  ToolNames.IsWhitelisted(ToolNames.ReadOmnixSettings) &&
                  ToolNames.IsWhitelisted(ToolNames.UpdateOmnixSettings),
                "self-access: tools whitelisted");
            check(!ToolNames.IsWriteTool(ToolNames.ListOmnixTools) &&
                  !ToolNames.IsWriteTool(ToolNames.ReadOmnixSettings) &&
                  ToolNames.IsWriteTool(ToolNames.UpdateOmnixSettings),
                "self-access: reads vs governed write");
            check(AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                    ToolNames.UpdateOmnixSettings, "{}") &&
                  AgentModePolicy.IsWriteBlocked(AgentMode.Ask,
                    ToolNames.UpdateOmnixSettings),
                "self-access: confirmation even in Edit, blocked in Ask");
            string tools = ModelSelfAccess.ListTools("settings");
            check(tools.Contains("read_omnix_settings") &&
                  tools.Contains("update_omnix_settings"),
                "self-access: list/inspect tools");

            var settings = OmnixSettings.CreateDefaults();
            settings.SelectedProviderId = "kilo";
            string read = ModelSelfAccess.ReadSettings(settings,
                id => id == "groq", "Excel", null);
            check(read.Contains("\"apiKeyConfigured\":true") &&
                  !read.Contains("sk-") && read.Contains("\"providers\"") &&
                  read.Contains("\"skills\""),
                "self-access: settings redacted, providers/skills visible");

            string error;
            var secret = ModelSelfAccess.Parse(
                "{\"changes\":{\"apiKey\":\"sk-secret\"}}", settings, "Excel", out error);
            check(secret == null && error.Contains("never"),
                "self-access: secret change rejected");
            var unknown = ModelSelfAccess.Parse(
                "{\"changes\":{\"shell\":\"calc\"}}", settings, "Excel", out error);
            check(unknown == null, "self-access: unknown field rejected");

            string selectedSkill = "unset";
            var change = ModelSelfAccess.Parse(
                "{\"changes\":{\"providerId\":\"groq\",\"model\":\"openai/gpt-oss-120b\"," +
                "\"language\":\"fa\",\"agentMode\":\"Edit\",\"speed\":\"Fast\"," +
                "\"skillId\":\"auto\"}}", settings, "Excel", out error);
            check(change != null && error == null, "self-access: valid change parses");
            ModelSelfAccess.Apply(change, settings, id => selectedSkill = id);
            check(settings.SelectedProviderId == "kilo" &&
                  settings.PendingProviderId == "groq" &&
                  settings.UiLanguage == "fa" &&
                  settings.AgentMode == AgentMode.Plan &&
                  settings.PendingAgentMode == "Edit" &&
                  settings.ExecutionStepDelayMs == 100 &&
                  selectedSkill == null,
                "self-access: provider/mode-loosening pending, general applied");
            check(ModelSelfAccess.ApplyPending(settings) &&
                  settings.SelectedProviderId == "groq" &&
                  settings.Models["groq"] == "openai/gpt-oss-120b" &&
                  settings.AgentMode == AgentMode.Edit &&
                  settings.PendingProviderId == null &&
                  settings.PendingAgentMode == null,
                "self-access: pending applies at next request");
        }
    }
