using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-27 10:07): backlog --
// usage meter{}/invoice{} object shapes, camelCase
// keyring/truststore/keytab/keymaterial redaction
// guards (preview+log), Ask outline/ungroup/collapse/
// expand-this + fa clitic مرتبش/فیلترش/پاکش کن, HTTP
// 528/529/531/599 retryable pinning + Retry-After,
// 495/496/497 nginx SSL deterministic. Retryable
// statuses honor Retry-After like any
// provider_unavailable; deterministic ones never earn
// a resend, never switch model/provider.
public static class BughuntNet1007d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 usage meter{...}: token-named fields are
        // spend; bare input/output under meter is a
        // meter reading/limit, never spend; scalar is
        // a reading.
        int? p, c;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"meter\":{\"input_tokens\":150," +
            "\"output_tokens\":60}}}"), out p, out c);
        check(p == 150 && c == 60,
            "net1007d27 usage: usage.meter{input_tokens,output_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"meter\":{\"prompt_tokens\":70," +
            "\"completion_tokens\":22}}"), out p, out c);
        check(p == 70 && c == 22,
            "net1007d27 usage: top-level meter{prompt_tokens,completion_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"meter\":{\"input\":12," +
            "\"output\":3,\"remaining\":42}}}"), out p, out c);
        check(p == null && c == null,
            "net1007d27 usage guard: meter{input,output} reading ignored");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"meter\":9000}}"), out p, out c);
        check(p == null && c == null,
            "net1007d27 usage guard: scalar meter ignored");

        // G2 usage invoice{...}, same token-named rule.
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"invoice\":{\"input_tokens\":120," +
            "\"output_tokens\":50}}}"), out p, out c);
        check(p == 120 && c == 50,
            "net1007d27 usage: usage.invoice{input_tokens,output_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"invoice\":{\"prompt_tokens\":85," +
            "\"completion_tokens\":30}}"), out p, out c);
        check(p == 85 && c == 30,
            "net1007d27 usage: top-level invoice{prompt_tokens,completion_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"invoice\":{\"input\":2000," +
            "\"output\":1000}}}"), out p, out c);
        check(p == null && c == null,
            "net1007d27 usage guard: invoice{input,output} money ignored");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":10," +
            "\"completion_tokens\":5,\"meter\":{\"input_tokens\":999," +
            "\"output_tokens\":999},\"invoice\":{\"input_tokens\":888," +
            "\"output_tokens\":888}}}"), out p, out c);
        check(p == 10 && c == 5,
            "net1007d27 usage guard: canonical tokens win over meter/invoice");

        // G3 camelCase secret names keyring/truststore/
        // keytab/keymaterial leaked in preview, note
        // strings and logs; public path/name/id guards
        // must stay visible.
        var preview = J(
            "{\"keyringValue\":\"KeyringCamel123\"," +
            "\"truststoreValue\":\"TruststoreCamel123\"," +
            "\"keytabValue\":\"KeytabCamel123\"," +
            "\"keymaterialValue\":\"KeymaterialCamel123\"," +
            "\"keyringPath\":\"C:/keys/app.keyring\"," +
            "\"keyringName\":\"login\"," +
            "\"truststorePath\":\"C:/keys/trust.jks\"," +
            "\"keytabPath\":\"C:/keys/app.keytab\"," +
            "\"keymaterialId\":\"km-123\"," +
            "\"sheet\":\"Sales\"}");
        LogRedactor.RedactPreviewSecrets(preview);
        string shown = preview.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!shown.Contains("KeyringCamel123") &&
              !shown.Contains("TruststoreCamel123") &&
              !shown.Contains("KeytabCamel123") &&
              !shown.Contains("KeymaterialCamel123"),
            "net1007d27 preview: camel keyring/truststore/keytab/keymaterial redacted");
        check(shown.Contains("C:/keys/app.keyring") &&
              shown.Contains("login") &&
              shown.Contains("C:/keys/trust.jks") &&
              shown.Contains("C:/keys/app.keytab") &&
              shown.Contains("km-123") &&
              shown.Contains("Sales"),
            "net1007d27 preview guard: camel path/name/id stay");

        var note = J(
            "{\"note\":\"keyringValue=KeyringNote123 " +
            "truststoreValue=TruststoreNote123 " +
            "keytabValue=KeytabNote123 " +
            "keymaterialValue=KeymaterialNote123\"," +
            "\"plain\":\"meeting at noon\"}");
        LogRedactor.RedactPreviewSecrets(note);
        string noteShown = note.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!noteShown.Contains("KeyringNote123") &&
              !noteShown.Contains("TruststoreNote123") &&
              !noteShown.Contains("KeytabNote123") &&
              !noteShown.Contains("KeymaterialNote123"),
            "net1007d27 preview string: camel keyring/truststore/keytab/keymaterial redacted");
        check(noteShown.Contains("meeting at noon"),
            "net1007d27 preview string guard: plain note stays");
        string log = LogRedactor.Redact(
            "keyringValue=KeyringLog123 " +
            "truststoreValue=TruststoreLog123 " +
            "keytabValue=KeytabLog123 " +
            "keymaterialValue=KeymaterialLog123 " +
            "keyringPath=C:/keys/app.keyring keyringName=login " +
            "truststorePath=C:/keys/trust.jks " +
            "keytabPath=C:/keys/app.keytab " +
            "keymaterialId=km-123 author=Ali");
        check(!log.Contains("KeyringLog123") &&
              !log.Contains("TruststoreLog123") &&
              !log.Contains("KeytabLog123") &&
              !log.Contains("KeymaterialLog123"),
            "net1007d27 log: camel keyring/truststore/keytab/keymaterial redacted");
        check(log.Contains("keyringPath=C:/keys/app.keyring") &&
              log.Contains("keyringName=login") &&
              log.Contains("truststorePath=C:/keys/trust.jks") &&
              log.Contains("keytabPath=C:/keys/app.keytab") &&
              log.Contains("keymaterialId=km-123") &&
              log.Contains("author=Ali"),
            "net1007d27 log guard: camel path/name/id stay");

        // G4 Ask scope: outline/ungroup/collapse/expand
        // rows|columns and fa clitic مرتبش/فیلترش/پاکش کن
        // bypassed the redirect (only sort/filter/پاک کن
        // base forms were covered).
        check(AgentModePolicy.AskBuildRedirect(
                  "Outline rows") != null,
            "net1007d27 ask: outline rows redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Collapse this group") != null,
            "net1007d27 ask: collapse this redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Collapse rows") != null,
            "net1007d27 ask: collapse rows redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Expand the rows") != null,
            "net1007d27 ask: expand the rows redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "جدول را مرتبش کن") != null,
            "net1007d27 ask: fa مرتبش کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "داده‌ها را فیلترش کن") != null,
            "net1007d27 ask: fa فیلترش کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این سلول را پاکش کن") != null,
            "net1007d27 ask: fa پاکش کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "How do I outline rows?") == null,
            "net1007d27 ask guard: how to outline stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "What is an outline?") == null,
            "net1007d27 ask guard: outline concept stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "چطور جدول را مرتبش کنم؟") == null,
            "net1007d27 ask guard: fa چطور مرتبش کنم stays Q&A");

        // G5 HTTP 528/531 unassigned, 529 overloaded,
        // 599 connect-timeout: retryable
        // provider_unavailable, pinned; Retry-After
        // honored (short wait, long veto). 495/496/497
        // nginx SSL client-cert errors deterministic:
        // no resend even with Retry-After.
        check(ProviderProtocol.CategoryForHttpStatus(528) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(529) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(531) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(599) ==
              "provider_unavailable",
            "net1007d27 http: 528/529/531/599 stay retryable");
        check(ProviderProtocol.ServerRetryDelayMs(
                "Provider=X; HTTP=529; category=" +
                ProviderProtocol.CategoryForHttpStatus(529) +
                "; retry_after_seconds=5") == 5000 &&
              ProviderProtocol.ServerRetryDelayMs(
                "Provider=X; HTTP=599; category=" +
                ProviderProtocol.CategoryForHttpStatus(599) +
                "; retry_after_seconds=120") == -1 &&
              ProviderProtocol.UnavailableRetryDelayMs(
                "Provider=X; HTTP=528; category=" +
                ProviderProtocol.CategoryForHttpStatus(528)) == 0,
            "net1007d27 http: 528/529/599 Retry-After honored, long vetoes");
        check(ProviderProtocol.CategoryForHttpStatus(495) ==
              "provider_http_error" &&
              ProviderProtocol.CategoryForHttpStatus(496) ==
              "provider_http_error" &&
              ProviderProtocol.CategoryForHttpStatus(497) ==
              "provider_http_error" &&
              ProviderProtocol.ServerRetryDelayMs(
                "Provider=X; HTTP=495; category=" +
                ProviderProtocol.CategoryForHttpStatus(495) +
                "; retry_after_seconds=5") == 0,
            "net1007d27 http guard: 495/496/497 deterministic, no resend");
    }
}
