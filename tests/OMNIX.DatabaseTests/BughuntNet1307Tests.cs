using System;
using System.IO;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;

// Provider/agent/settings fresh hunt (net1307, 2026-12-24 13:07).
// Mocked/source shapes only; no live provider, no real Windows.
public static class BughuntNet1307Tests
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
        // 1. Settings diagnostics classified failures by substring:
        //    a nested "note=payment_required" or a lookalike value
        //    steered the connection/model test verdict, and
        //    HttpStatusOf read "note=HTTP=401" / "HTTP=401x" as a
        //    real 401. Exact-field parsing only (net1237 class,
        //    remaining site).
        {
            check(ProviderProtocol.ProviderCategory(
                    "Provider=X; note=category=payment_required; " +
                    "category=provider_unavailable") ==
                    "provider_unavailable",
                "net1307: nested payment category ignored");
            check(ProviderProtocol.ProviderCategory(
                    "Provider=X; category=payment_required_but_free") !=
                    "payment_required",
                "net1307: payment lookalike value not exact");
            check(ProviderProtocol.DetailFieldValue(
                    "Provider=X; note=HTTP=401; HTTP=503", "HTTP") ==
                    "503",
                "net1307: nested HTTP does not beat real field");
            check(ProviderProtocol.DetailFieldValue(
                    "Provider=X; x_HTTP=401", "HTTP") == null,
                "net1307: suffixed HTTP field ignored");
            check(ProviderProtocol.DetailFieldValue(
                    "Provider=X; HTTP=401; HTTP=403", "HTTP") == null,
                "net1307: conflicting HTTP duplicates fail closed");
            string diag = ReadSource("src", "OMNIX.Core",
                "AiGateway", "ProviderDiagnostics.cs");
            check(diag.Contains("ProviderCategory(technical)") &&
                  diag.Contains("DetailFieldValue(") &&
                  !diag.Contains("IndexOf(\"payment_required\"") &&
                  !diag.Contains("IndexOf(\"rate_limit_or_quota\"") &&
                  !diag.Contains("IndexOf(\"request_rejected\"") &&
                  !diag.Contains("IndexOf(\"HTTP=\""),
                "net1307: diagnostics classify by exact fields only");
        }

        // 2. Selected model stays: Settings test summaries advised
        //    switching/picking another model on 402/429, and the
        //    monitor guard did not flag "switch model" / "pick a
        //    free ..." wording at all.
        {
            check(ActivityMonitorGuard.IsForbiddenSwitchText(
                    "rate/quota limited — wait or switch model"),
                "net1307: guard flags switch model");
            check(ActivityMonitorGuard.IsForbiddenSwitchText(
                    "Top up, or pick a free provider/model."),
                "net1307: guard flags pick a free provider/model");
            check(ActivityMonitorGuard.IsForbiddenSwitchText(
                    "payment required — pick a free model"),
                "net1307: guard flags pick a free model");
            check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                    "Rate/quota limit reached (429). Wait a little, " +
                    "then test again."),
                "net1307: wait-and-retest text is allowed");
            string diag = ReadSource("src", "OMNIX.Core",
                "AiGateway", "ProviderDiagnostics.cs");
            check(!diag.Contains("switch provider/model") &&
                  !diag.Contains("switch model") &&
                  !diag.Contains("pick a free"),
                "net1307: diagnostics keep selected model");
        }
    }
}
