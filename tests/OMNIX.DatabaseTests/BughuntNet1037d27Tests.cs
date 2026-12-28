using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-27 10:37): backlog --
// usage statement{}/receipt{} object shapes, camelCase
// keyblob/keyshare/keyseed/privkey redaction guards
// (preview+log), Ask subtotal + fa clitic
// ادغامش/کپیش/چاپش کن, HTTP 532/598 retryable pinning
// + Retry-After, 494/498/499 deterministic. Retryable
// statuses honor Retry-After like any
// provider_unavailable; deterministic ones never earn
// a resend, never switch model/provider.
public static class BughuntNet1037d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 usage statement{...}: token-named fields
        // are spend; bare input/output under statement
        // is money, never spend; scalar is money.
        int? p, c;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"statement\":{\"input_tokens\":150," +
            "\"output_tokens\":60}}}"), out p, out c);
        check(p == 150 && c == 60,
            "net1037d27 usage: usage.statement{input_tokens,output_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"statement\":{\"prompt_tokens\":70," +
            "\"completion_tokens\":22}}"), out p, out c);
        check(p == 70 && c == 22,
            "net1037d27 usage: top-level statement{prompt_tokens,completion_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"statement\":{\"input\":12," +
            "\"output\":3,\"remaining\":42}}}"), out p, out c);
        check(p == null && c == null,
            "net1037d27 usage guard: statement{input,output} money ignored");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"statement\":9000}}"), out p, out c);
        check(p == null && c == null,
            "net1037d27 usage guard: scalar statement ignored");

        // G2 usage receipt{...}, same token-named rule.
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"receipt\":{\"input_tokens\":120," +
            "\"output_tokens\":50}}}"), out p, out c);
        check(p == 120 && c == 50,
            "net1037d27 usage: usage.receipt{input_tokens,output_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"receipt\":{\"prompt_tokens\":85," +
            "\"completion_tokens\":30}}"), out p, out c);
        check(p == 85 && c == 30,
            "net1037d27 usage: top-level receipt{prompt_tokens,completion_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"receipt\":{\"input\":2000," +
            "\"output\":1000}}}"), out p, out c);
        check(p == null && c == null,
            "net1037d27 usage guard: receipt{input,output} money ignored");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":10," +
            "\"completion_tokens\":5,\"statement\":{\"input_tokens\":999," +
            "\"output_tokens\":999},\"receipt\":{\"input_tokens\":888," +
            "\"output_tokens\":888}}}"), out p, out c);
        check(p == 10 && c == 5,
            "net1037d27 usage guard: canonical tokens win over statement/receipt");

        // G3 camelCase secret names keyblob/keyshare/
        // keyseed/privkey leaked in preview, note
        // strings and logs; public path/name/id guards
        // must stay visible.
        var preview = J(
            "{\"keyblobValue\":\"KeyblobCamel123\"," +
            "\"keyshareValue\":\"KeyshareCamel123\"," +
            "\"keyseedValue\":\"KeyseedCamel123\"," +
            "\"privkeyValue\":\"PrivkeyCamel123\"," +
            "\"keyblobId\":\"kb-123\"," +
            "\"keyshareName\":\"share-a\"," +
            "\"keyseedId\":\"ks-123\"," +
            "\"privkeyPath\":\"C:/keys/app.pem\"," +
            "\"sheet\":\"Sales\"}");
        LogRedactor.RedactPreviewSecrets(preview);
        string shown = preview.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!shown.Contains("KeyblobCamel123") &&
              !shown.Contains("KeyshareCamel123") &&
              !shown.Contains("KeyseedCamel123") &&
              !shown.Contains("PrivkeyCamel123"),
            "net1037d27 preview: camel keyblob/keyshare/keyseed/privkey redacted");
        check(shown.Contains("kb-123") &&
              shown.Contains("share-a") &&
              shown.Contains("ks-123") &&
              shown.Contains("C:/keys/app.pem") &&
              shown.Contains("Sales"),
            "net1037d27 preview guard: camel path/name/id stay");

        var note = J(
            "{\"note\":\"keyblobValue=KeyblobNote123 " +
            "keyshareValue=KeyshareNote123 " +
            "keyseedValue=KeyseedNote123 " +
            "privkeyValue=PrivkeyNote123\"," +
            "\"plain\":\"meeting at noon\"}");
        LogRedactor.RedactPreviewSecrets(note);
        string noteShown = note.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!noteShown.Contains("KeyblobNote123") &&
              !noteShown.Contains("KeyshareNote123") &&
              !noteShown.Contains("KeyseedNote123") &&
              !noteShown.Contains("PrivkeyNote123"),
            "net1037d27 preview string: camel keyblob/keyshare/keyseed/privkey redacted");
        check(noteShown.Contains("meeting at noon"),
            "net1037d27 preview string guard: plain note stays");
        string log = LogRedactor.Redact(
            "keyblobValue=KeyblobLog123 " +
            "keyshareValue=KeyshareLog123 " +
            "keyseedValue=KeyseedLog123 " +
            "privkeyValue=PrivkeyLog123 " +
            "keyblobId=kb-123 keyshareName=share-a " +
            "keyseedId=ks-123 " +
            "privkeyPath=C:/keys/app.pem author=Ali");
        check(!log.Contains("KeyblobLog123") &&
              !log.Contains("KeyshareLog123") &&
              !log.Contains("KeyseedLog123") &&
              !log.Contains("PrivkeyLog123"),
            "net1037d27 log: camel keyblob/keyshare/keyseed/privkey redacted");
        check(log.Contains("keyblobId=kb-123") &&
              log.Contains("keyshareName=share-a") &&
              log.Contains("keyseedId=ks-123") &&
              log.Contains("privkeyPath=C:/keys/app.pem") &&
              log.Contains("author=Ali"),
            "net1037d27 log guard: camel path/name/id stay");

        // G4 Ask scope: subtotal imperatives and
        // fa clitic ادغامش/کپیش/چاپش کن bypassed the
        // redirect (only group and ادغام/کپی/چاپ کن
        // base forms were covered).
        check(AgentModePolicy.AskBuildRedirect(
                  "Add subtotals") != null,
            "net1037d27 ask: add subtotals redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Subtotal the rows") != null,
            "net1037d27 ask: subtotal the rows redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Insert a subtotal") != null,
            "net1037d27 ask: insert a subtotal redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این سلول‌ها را ادغامش کن") != null,
            "net1037d27 ask: fa ادغامش کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این شیت را کپیش کن") != null,
            "net1037d27 ask: fa کپیش کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این گزارش را چاپش کن") != null,
            "net1037d27 ask: fa چاپش کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "How do I add subtotals?") == null,
            "net1037d27 ask guard: how to subtotal stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "What is a subtotal?") == null,
            "net1037d27 ask guard: subtotal concept stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "چطور سلول‌ها را ادغامش کنم؟") == null,
            "net1037d27 ask guard: fa چطور ادغامش کنم stays Q&A");

        // G5 HTTP 532 unassigned, 598 network read
        // timeout: retryable provider_unavailable,
        // pinned; Retry-After honored (short wait,
        // long veto). 494 nginx header-too-large,
        // 498 token expired/invalid, 499 client
        // closed: deterministic, no resend even
        // with Retry-After.
        check(ProviderProtocol.CategoryForHttpStatus(532) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(598) ==
              "provider_unavailable",
            "net1037d27 http: 532/598 stay retryable");
        check(ProviderProtocol.ServerRetryDelayMs(
                "Provider=X; HTTP=598; category=" +
                ProviderProtocol.CategoryForHttpStatus(598) +
                "; retry_after_seconds=5") == 5000 &&
              ProviderProtocol.ServerRetryDelayMs(
                "Provider=X; HTTP=532; category=" +
                ProviderProtocol.CategoryForHttpStatus(532) +
                "; retry_after_seconds=120") == -1 &&
              ProviderProtocol.UnavailableRetryDelayMs(
                "Provider=X; HTTP=532; category=" +
                ProviderProtocol.CategoryForHttpStatus(532)) == 0,
            "net1037d27 http: 532/598 Retry-After honored, long vetoes");
        check(ProviderProtocol.CategoryForHttpStatus(494) ==
              "provider_http_error" &&
              ProviderProtocol.CategoryForHttpStatus(498) ==
              "provider_http_error" &&
              ProviderProtocol.CategoryForHttpStatus(499) ==
              "provider_http_error" &&
              ProviderProtocol.ServerRetryDelayMs(
                "Provider=X; HTTP=499; category=" +
                ProviderProtocol.CategoryForHttpStatus(499) +
                "; retry_after_seconds=5") == 0,
            "net1037d27 http guard: 494/498/499 deterministic, no resend");
    }
}
