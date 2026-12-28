using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Tools;

// Provider/mode/settings bug-hunt lane (2026-12-25 05:37): 05:07
// backlog (gateway Configure race, PrivacyGate path label, rejection
// signature beyond scan cap) + fresh hunt. Mocked shapes only.
public static class BughuntNet0537Tests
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

    private static string ReadError(string body)
    {
        using (var response = new HttpResponseMessage(
                   System.Net.HttpStatusCode.BadRequest))
        {
            response.Content = new StringContent(body, Encoding.UTF8);
            return SseLineReader.ReadErrorBodyAsync(
                response, CancellationToken.None)
                .GetAwaiter().GetResult();
        }
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- Backlog: rejection signature in the middle / beyond
        // the 1MB scan cap. A gateway echoing a huge request puts
        // the real error after hundreds of KB; head+tail retention
        // of only the first 1MB lost it, so no text-protocol resend
        // and the model was branded broken instead.
        string pad600k = new string('x', 600 * 1024);
        string mid = ReadError(pad600k +
            " tools are not supported by this model " + pad600k);
        check(ProviderProtocol.LooksLikeNativeToolRejection(400, mid),
            "net0537 tool rejection signature at 600k middle retained");

        string pad2m = new string('y', 2 * 1024 * 1024);
        string beyond = ReadError(pad2m +
            " tools are not supported by this model " + pad600k);
        check(ProviderProtocol.LooksLikeNativeToolRejection(400, beyond),
            "net0537 tool rejection signature beyond 1mb retained");

        string capMid = ReadError(pad600k +
            " 'max_tokens' is not supported, use 'max_completion_tokens' " +
            pad600k);
        check(ProviderProtocol.LooksLikeMaxTokensRejection(400, capMid),
            "net0537 max_tokens rejection at 600k middle retained");

        string benign = ReadError(pad600k + " context length exceeded " +
            pad600k);
        check(!ProviderProtocol.LooksLikeNativeToolRejection(400, benign) &&
              benign.Length < 200 * 1024,
            "net0537 benign huge error body bounded, no false signature");

        // ---- Fresh: learned max-tokens flip keyed by endpoint.
        // URL paths are case-sensitive: /TenantA and /tenanta are
        // different tenants on one host; lowercasing the whole URL
        // poisoned the other tenant with the learned flip.
        MaxTokensParamMemory.ForgetAll();
        MaxTokensParamMemory.Flip("https://gw.example/TenantA/v1", "m1");
        check(MaxTokensParamMemory.UseCompletionTokens(
                  "https://GW.EXAMPLE/TenantA/v1", "m1") &&
              !MaxTokensParamMemory.UseCompletionTokens(
                  "https://gw.example/tenanta/v1", "m1"),
            "net0537 max-tokens memory host-insensitive path-sensitive");
        MaxTokensParamMemory.ForgetAll();

        // ---- Fresh: reasoning/thought payload after terminal.
        // HasPayload missed reasoning_content and Gemini thought
        // parts, so a second answer's reasoning spliced in after
        // finish_reason instead of failing as post-terminal data.
        var tracker = new ProviderStreamTracker();
        Newtonsoft.Json.Linq.JObject chunk;
        tracker.Observe(
            "{\"choices\":[{\"delta\":{\"content\":\"hi\"}," +
            "\"finish_reason\":\"stop\"}]}", out chunk);
        var afterReasoning = tracker.Observe(
            "{\"choices\":[{\"delta\":{\"reasoning_content\":\"more\"}}]}",
            out chunk);
        check(afterReasoning == ProviderStreamEvent.Malformed,
            "net0537 reasoning after terminal is malformed");

        var tracker2 = new ProviderStreamTracker();
        tracker2.Observe(
            "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"hi\"}]}," +
            "\"finishReason\":\"STOP\"}]}", out chunk);
        var afterThought = tracker2.Observe(
            "{\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"text\":\"secret\",\"thought\":true}]}}]}", out chunk);
        check(afterThought == ProviderStreamEvent.Malformed,
            "net0537 gemini thought after terminal is malformed");

        // ---- Backlog: gateway Configure race. The shared registry
        // adapter was Configured, then privacy dialog/checks ran,
        // then SendAsync captured adapter state: another pane's
        // Configure in between swapped key/model/endpoint under an
        // approval granted for the pinned destination. The gateway
        // must pin a per-request instance.
        string registry = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderRegistry.cs");
        string gateway = Source("src", "OMNIX.Core", "AiGateway",
            "AiGateway.cs");
        check(registry.Contains("CreateRequestInstance") &&
              gateway.Contains("CreateRequestInstance"),
            "net0537 gateway pins per-request adapter instance");

        // ---- Backlog: PrivacyGate destination label hid URL path.
        // Identity re-asked per full URL, but the prompt showed
        // only scheme://host:port, so two tenants/paths on one
        // host were indistinguishable consent.
        string privacy = Source("src", "OMNIX.Core", "AiGateway",
            "PrivacyGate.cs");
        check(privacy.Contains("DestinationPathLabel"),
            "net0537 privacy label includes destination path");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://gw.example/TenantA/v1?key=secret#frag") ==
                  "/TenantA/v1" &&
              ProviderProtocol.DestinationPathLabel(
                  "https://gw.example/v1/0123456789abcdef0123456789abcdef") !=
                  "/v1/0123456789abcdef0123456789abcdef" &&
              ProviderProtocol.DestinationPathLabel(
                  "https://gw.example") == "",
            "net0537 path label strips query and masks opaque segment");

        // ---- Modes/settings guards (healthy = disproven backlog).
        check(AgentModePolicy.IsToolBlocked(AgentMode.Ask, "anything") &&
              !AgentModePolicy.IsToolBlocked(AgentMode.Plan, "anything") &&
              AgentModePolicy.Parse("2") == AgentMode.Plan &&
              AgentModePolicy.MoreRestrictive(AgentMode.Edit,
                  AgentMode.Ask) == AgentMode.Ask,
            "net0537 ask blocks all tools, numeric mode fails to plan");
        string chatView = Source("src", "OMNIX.Core", "Ui", "Views",
            "ChatView.xaml.cs");
        check(chatView.Contains("OnCtrlCStop") &&
              chatView.Contains("RequestStop()") &&
              !chatView.Contains("Switch provider"),
            "net0537 ctrl+c stop wired, no switch-provider dialog");
    }
}
