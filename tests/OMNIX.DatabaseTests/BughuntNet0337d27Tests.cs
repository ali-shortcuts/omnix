using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-27 03:37): backlog Ask/Plan/Full
// guards, timeout/Stop, no-switch; fresh catalog + preview redaction.
public static class BughuntNet0337d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }
    private static string Source(params string[] parts)
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = Path.Combine(dir,
                Path.Combine(parts));
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            dir = Path.GetDirectoryName(dir);
        }
        return "";
    }

    public static void Run(Action<bool, string> check)
    {
        // G1 mode guard: bare imperatives (no article) in Ask are
        // the same build/change request; answering them as Q&A
        // left the model to attempt blocked tools. Questions and
        // negations stay answered.
        check(AgentModePolicy.AskBuildRedirect(
                  "add column to the sales sheet") != null,
            "net0337d27 ask: bare add column redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "delete rows 2 to 5") != null,
            "net0337d27 ask: bare delete rows redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "insert row above the total") != null,
            "net0337d27 ask: bare insert row redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "remove sheet Archive") != null,
            "net0337d27 ask: bare remove sheet redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "how do I add column to a sheet?") == null,
            "net0337d27 ask guard: how-to question answered");
        check(AgentModePolicy.AskBuildRedirect(
                  "do not delete rows, explain sorting") == null,
            "net0337d27 ask guard: negated imperative answered");

        // G2 merge: null AgentMode is the field default Plan (0),
        // not Ask (1): SafetyDefault wrote 1, locking a cleared
        // mode into Ask in a both-changed race.
        var merged = SettingsMerge.MergeSettings(
            J("{\"AgentMode\":2}"),
            J("{\"AgentMode\":null}"),
            J("{\"AgentMode\":0}"));
        check(merged != null && merged["AgentMode"] != null &&
              merged["AgentMode"].Type == JTokenType.Integer &&
              (int)merged["AgentMode"] == 0,
            "net0337d27 merge: null AgentMode defaults Plan not Ask");
        var mergedPrivacy = SettingsMerge.MergeSettings(
            J("{\"Privacy\":1}"),
            J("{\"Privacy\":null}"),
            J("{\"Privacy\":0}"));
        check(mergedPrivacy != null &&
              (int)mergedPrivacy["Privacy"] == 0,
            "net0337d27 merge guard: null Privacy vs LocalOnly keeps LocalOnly");

        // G3 timeout/Stop: an OperationCanceledException the
        // caller's token did not cause (adapter/HttpClient inner
        // timeout, privacy revalidation) is a timeout, never the
        // user's Stop: RetryPolicy rethrew it raw, so the gateway
        // labelled it cancelled, skipped health/rescue, and the
        // selected model looked user-stopped. Source pin: the
        // file is outside the pure-test slice.
        string resilience = Source("src", "OMNIX.Core",
            "AiGateway", "Resilience.cs");
        check(resilience.Contains("if (ct.IsCancellationRequested) throw;") &&
              resilience.Contains("OmnixException.Timeout"),
            "net0337d27 timeout: non-ct cancellation converts to Timeout");
        check(resilience.Contains("ct.ThrowIfCancellationRequested();"),
            "net0337d27 timeout guard: real Stop still cancels");

        // G4 security: capability preview text is journalled/
        // exported; secret-shaped arg names beyond password/
        // api_key/token/secret (pwd, passphrase, pass_word,
        // credential, authorization, cookie, private_key,
        // access_key, bearer) leaked verbatim. Source pin
        // refreshed net0507d27: logic moved to LogRedactor
        // (behaviour covered there), names flattened.
        string engine = Source("src", "OMNIX.Core", "Logging",
            "LogRedactor.cs");
        int redactAt = engine.IndexOf("RedactPreviewSecrets",
            StringComparison.Ordinal);
        string redact = redactAt < 0 ? "" :
            engine.Substring(redactAt,
                Math.Min(5200, engine.Length - redactAt));
        check(redact.Contains("\"pwd\"") &&
              redact.Contains("passphrase") &&
              redact.Contains("password") &&
              redact.Contains("credential") &&
              redact.Contains("authorization") &&
              redact.Contains("cookie") &&
              redact.Contains("privatekey") &&
              redact.Contains("accesskey") &&
              redact.Contains("bearer"),
            "net0337d27 redact: preview secret name shapes covered");
        check(!redact.Contains("Contains(\"key\")"),
            "net0337d27 redact guard: bare key substring not redacted (monkey)");

        // G5 catalog: weak catalogs key entries by model_id /
        // model_name (snake_case id/name); reading only id/name/
        // modelId dropped every row from Load Models.
        var byModelId = ProviderProtocol.ParseDataModels(J(
            "{\"data\":[{\"model_id\":\"m-1\"},{\"model_name\":\"m-2\"}]}"));
        check(byModelId.Count == 2 && byModelId[0] == "m-1" &&
              byModelId[1] == "m-2",
            "net0337d27 catalog: model_id/model_name entries read");
        var idWins = ProviderProtocol.ParseDataModels(J(
            "{\"data\":[{\"id\":\"real\",\"model_id\":\"other\"}]}"));
        check(idWins.Count == 1 && idWins[0] == "real",
            "net0337d27 catalog guard: id wins over model_id");
        var singleMap = ProviderProtocol.ParseDataModels(J(
            "{\"data\":{\"model_id\":\"solo\"}}"));
        check(singleMap.Count == 1 && singleMap[0] == "solo",
            "net0337d27 catalog: single model_id object entry");
    }
}
