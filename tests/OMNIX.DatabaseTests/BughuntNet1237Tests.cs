using System;
using System.IO;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Provider/agent/settings fresh hunt (net1237, 2026-12-24 12:37).
// Mocked/source shapes only; no live provider, no real Windows.
public static class BughuntNet1237Tests
{
    private static string ReadSource(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            string candidate = cwd;
            foreach (string part in parts)
                candidate = Path.Combine(candidate, part);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            cwd = Path.GetDirectoryName(cwd);
        }
        return "";
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Retry gate must match the transport_phase field exactly:
        //    a lookalike value ("pre_send_but_billed") or a suffixed
        //    field name must never earn a resend of a possibly-billed
        //    turn (fail closed, like the exact-category decision).
        {
            check(ProviderProtocol.HasExactDetailField(
                    "Provider=X; category=transport_failure; " +
                    "transport_phase=pre_send; exception=SocketException",
                    "transport_phase", "pre_send"),
                "net1237: exact pre_send field matches");
            check(!ProviderProtocol.HasExactDetailField(
                    "Provider=X; transport_phase=pre_send_but_billed; " +
                    "exception=SocketException",
                    "transport_phase", "pre_send"),
                "net1237: pre_send lookalike value does not match");
            check(!ProviderProtocol.HasExactDetailField(
                    "Provider=X; x_transport_phase=pre_send; " +
                    "exception=SocketException",
                    "transport_phase", "pre_send"),
                "net1237: suffixed field name does not match");
            check(!ProviderProtocol.HasExactDetailField(
                    "Provider=X; transport_phase=uncertain; " +
                    "note=transport_phase=pre_send",
                    "transport_phase", "pre_send"),
                "net1237: nested note field does not match");
            check(ProviderProtocol.ProviderCategory(
                    "Provider=X; note=category=payment_required; " +
                    "category=provider_unavailable") ==
                    "provider_unavailable",
                "net1237: nested category does not beat real field");
            check(ProviderProtocol.ProviderCategory(
                    "Provider=X; x_category=payment_required") == "",
                "net1237: suffixed category field ignored");
            check(ProviderProtocol.RetryAfterSecondsFromDetails(
                    "Provider=X; category=rate_limit_or_quota; " +
                    "retry_after_seconds=45x") == -1,
                "net1237: retry_after with junk suffix rejected");
            check(ProviderProtocol.RetryAfterSecondsFromDetails(
                    "Provider=X; x_retry_after_seconds=9999; " +
                    "retry_after_seconds=7") == 7,
                "net1237: suffixed retry_after field ignored");
            string resilience = ReadSource("src", "OMNIX.Core",
                "AiGateway", "Resilience.cs");
            check(resilience.Contains("HasExactDetailField") &&
                  !resilience.Contains("IndexOf(\"transport_phase=pre_send\""),
                "net1237: retry gate uses exact field match");
        }

        // 2. Selected model stays: terminal texts must not advise
        //    switching model/provider, and the monitor guard must
        //    flag every such wording (fa+en) if one reappears.
        {
            check(ActivityMonitorGuard.IsForbiddenSwitchText(
                    "Try again or choose another model."),
                "net1237: guard flags choose-another-model");
            check(ActivityMonitorGuard.IsForbiddenSwitchText(
                    "then resend or try another model/provider."),
                "net1237: guard flags another model/provider");
            check(ActivityMonitorGuard.IsForbiddenSwitchText(
                    "دوباره تلاش کنید یا مدل دیگری انتخاب کنید."),
                "net1237: guard flags fa another-model");
            check(ActivityMonitorGuard.IsForbiddenSwitchText(
                    "یا مدل/ارائه‌دهنده دیگری را امتحان کنید."),
                "net1237: guard flags fa another model/provider");
            check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                    DuplicateCallBreaker.TripText("write_cells", 1, 0)),
                "net1237: trip text en has no switch advice");
            check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                    DuplicateCallBreaker.TripText("write_cells", 1, 0, true)),
                "net1237: trip text fa has no switch advice");
            string gateway = ReadSource("src", "OMNIX.Core",
                "AiGateway", "AiGateway.cs");
            string executor = ReadSource("src", "OMNIX.Core",
                "Tools", "ToolExecutor.cs");
            check(!gateway.Contains("choose another model") &&
                  !gateway.Contains("another model/provider") &&
                  !gateway.Contains("مدل دیگری") &&
                  !gateway.Contains("ارائه‌دهنده دیگری") &&
                  !gateway.Contains("Try a model with") &&
                  !gateway.Contains("Try a model verified"),
                "net1237: gateway terminal texts keep selected model");
            check(!executor.Contains("choose another model") &&
                  !executor.Contains("مدل دیگری"),
                "net1237: executor terminal texts keep selected model");
        }
    }
}
