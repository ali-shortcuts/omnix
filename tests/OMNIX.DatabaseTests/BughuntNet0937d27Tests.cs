using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-27 09:37): backlog --
// usage budget{}/billing{} object shapes, camelCase
// keystore/keyfile/passkey/wallet/keypair/vault/webhook
// redaction guards (preview+log), Ask unhide-this/show-
// hidden + fa آشکارش/نمایانش کن, HTTP 520-524/527
// Cloudflare origin pinning + Retry-After. 520-524/527
// are transient origin failures (retryable
// provider_unavailable, Retry-After honored like any
// provider_unavailable); 525/526/530 stay deterministic
// and never earn a resend, never switch model.
public static class BughuntNet0937d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 usage budget{...}: token-named fields are
        // spend; bare input/output under budget is a
        // limit/money, never spend; scalar is money.
        int? p, c;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"budget\":{\"input_tokens\":140," +
            "\"output_tokens\":55}}}"), out p, out c);
        check(p == 140 && c == 55,
            "net0937d27 usage: usage.budget{input_tokens,output_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"budget\":{\"prompt_tokens\":65," +
            "\"completion_tokens\":20}}"), out p, out c);
        check(p == 65 && c == 20,
            "net0937d27 usage: top-level budget{prompt_tokens,completion_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"budget\":{\"input\":12," +
            "\"output\":3,\"remaining\":42}}}"), out p, out c);
        check(p == null && c == null,
            "net0937d27 usage guard: budget{input,output} limit/money ignored");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"budget\":9000}}"), out p, out c);
        check(p == null && c == null,
            "net0937d27 usage guard: scalar budget ignored");

        // G2 usage billing{...}, same token-named rule.
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"billing\":{\"input_tokens\":110," +
            "\"output_tokens\":45}}}"), out p, out c);
        check(p == 110 && c == 45,
            "net0937d27 usage: usage.billing{input_tokens,output_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"billing\":{\"prompt_tokens\":80," +
            "\"completion_tokens\":25}}"), out p, out c);
        check(p == 80 && c == 25,
            "net0937d27 usage: top-level billing{prompt_tokens,completion_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"billing\":{\"input\":2000," +
            "\"output\":1000}}}"), out p, out c);
        check(p == null && c == null,
            "net0937d27 usage guard: billing{input,output} money ignored");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":10," +
            "\"completion_tokens\":5,\"budget\":{\"input_tokens\":999," +
            "\"output_tokens\":999},\"billing\":{\"input_tokens\":888," +
            "\"output_tokens\":888}}}"), out p, out c);
        check(p == 10 && c == 5,
            "net0937d27 usage guard: canonical tokens win over budget/billing");

        // G3 camelCase secret names: preview split now
        // covers segments, but preview-string markers
        // missed keystoreValue= etc (leaked in a note),
        // and log camel suffixes ate public guards
        // (keystorePath/walletAddress/passkeyId/vaultUrl/
        // webhookUrl redacted though public metadata).
        var preview = J(
            "{\"keystoreValue\":\"KeystoreCamel123\"," +
            "\"keyfileValue\":\"KeyfileCamel123\"," +
            "\"passkeyValue\":\"PasskeyCamel123\"," +
            "\"walletValue\":\"WalletCamel123\"," +
            "\"keypairValue\":\"KeypairCamel123\"," +
            "\"vaultValue\":\"VaultCamel123\"," +
            "\"webhookValue\":\"WebhookCamel123\"," +
            "\"mnemonicValue\":\"MnemonicCamel123\"," +
            "\"keystorePath\":\"C:/keys/app.jks\"," +
            "\"keyfilePath\":\"C:/keys/app.key\"," +
            "\"passkeyId\":\"pk-123\"," +
            "\"passkeyEnabled\":\"yes\"," +
            "\"walletAddress\":\"bc1qexample\"," +
            "\"keypairId\":\"kp-123\"," +
            "\"vaultUrl\":\"https://vault.example\"," +
            "\"webhookUrl\":\"https://hooks.example/x\"," +
            "\"sheet\":\"Sales\"}");
        LogRedactor.RedactPreviewSecrets(preview);
        string shown = preview.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!shown.Contains("KeystoreCamel123") &&
              !shown.Contains("KeyfileCamel123") &&
              !shown.Contains("PasskeyCamel123") &&
              !shown.Contains("WalletCamel123") &&
              !shown.Contains("KeypairCamel123") &&
              !shown.Contains("VaultCamel123") &&
              !shown.Contains("WebhookCamel123") &&
              !shown.Contains("MnemonicCamel123"),
            "net0937d27 preview: camel keystore/keyfile/passkey/wallet/keypair/vault/webhook/mnemonic redacted");
        check(shown.Contains("C:/keys/app.jks") &&
              shown.Contains("C:/keys/app.key") &&
              shown.Contains("pk-123") &&
              shown.Contains("bc1qexample") &&
              shown.Contains("kp-123") &&
              shown.Contains("https://vault.example") &&
              shown.Contains("https://hooks.example/x") &&
              shown.Contains("Sales"),
            "net0937d27 preview guard: camel path/id/enabled/address/url stay");

        var note = J(
            "{\"note\":\"keystoreValue=KeystoreNote123 " +
            "walletValue=WalletNote123 webhookValue=WebhookNote123 " +
            "mnemonicValue=MnemonicNote123\"," +
            "\"plain\":\"meeting at noon\"}");
        LogRedactor.RedactPreviewSecrets(note);
        string noteShown = note.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!noteShown.Contains("KeystoreNote123") &&
              !noteShown.Contains("WalletNote123") &&
              !noteShown.Contains("WebhookNote123") &&
              !noteShown.Contains("MnemonicNote123"),
            "net0937d27 preview string: camel keystore/wallet/webhook/mnemonic redacted");
        check(noteShown.Contains("meeting at noon"),
            "net0937d27 preview string guard: plain note stays");
        string log = LogRedactor.Redact(
            "keystoreValue=KeystoreLog123 keyfileValue=KeyfileLog123 " +
            "passkeyValue=PasskeyLog123 walletValue=WalletLog123 " +
            "keypairValue=KeypairLog123 vaultValue=VaultLog123 " +
            "webhookValue=WebhookLog123 mnemonicValue=MnemonicLog123 " +
            "keystorePath=C:/keys/app.jks keyfilePath=C:/keys/app.key " +
            "passkeyId=pk-123 passkeyEnabled=yes " +
            "walletAddress=bc1qexample keypairId=kp-123 " +
            "vaultUrl=https://vault.example " +
            "webhookUrl=https://hooks.example/x author=Ali");
        check(!log.Contains("KeystoreLog123") &&
              !log.Contains("KeyfileLog123") &&
              !log.Contains("PasskeyLog123") &&
              !log.Contains("WalletLog123") &&
              !log.Contains("KeypairLog123") &&
              !log.Contains("VaultLog123") &&
              !log.Contains("WebhookLog123") &&
              !log.Contains("MnemonicLog123"),
            "net0937d27 log: camel keystore/keyfile/passkey/wallet/keypair/vault/webhook/mnemonic redacted");
        check(log.Contains("keystorePath=C:/keys/app.jks") &&
              log.Contains("keyfilePath=C:/keys/app.key") &&
              log.Contains("passkeyId=pk-123") &&
              log.Contains("passkeyEnabled=yes") &&
              log.Contains("walletAddress=bc1qexample") &&
              log.Contains("keypairId=kp-123") &&
              log.Contains("vaultUrl=https://vault.example") &&
              log.Contains("webhookUrl=https://hooks.example/x") &&
              log.Contains("author=Ali"),
            "net0937d27 log guard: camel path/id/enabled/address/url stay");

        // G4 Ask scope: unhide this / show hidden
        // rows|columns and fa clitic آشکارش/نمایانش کن
        // bypassed the redirect (only unhide the/rows/
        // columns and آشکار/نمایان کن were covered).
        check(AgentModePolicy.AskBuildRedirect(
                  "Unhide this sheet") != null,
            "net0937d27 ask: unhide this redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Show hidden rows") != null,
            "net0937d27 ask: show hidden rows redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Show the hidden columns") != null,
            "net0937d27 ask: show the hidden columns redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این ستون را آشکارش کن") != null,
            "net0937d27 ask: fa آشکارش کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "ردیف‌ها را نمایانش کن") != null,
            "net0937d27 ask: fa نمایانش کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "How do I show hidden rows?") == null,
            "net0937d27 ask guard: how to show hidden stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "What is a hidden row?") == null,
            "net0937d27 ask guard: hidden row concept stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "چطور ردیف پنهان را آشکار کنم؟") == null,
            "net0937d27 ask guard: fa چطور آشکار کنم stays Q&A");

        // G5 HTTP 520-524/527: Cloudflare transient
        // origin failures, retryable
        // provider_unavailable, pinned; Retry-After
        // honored (short wait, long veto). 525/526/530
        // deterministic: no resend even with Retry-After.
        check(ProviderProtocol.CategoryForHttpStatus(520) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(521) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(522) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(523) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(524) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(527) ==
              "provider_unavailable",
            "net0937d27 http: 520-524/527 origin stay retryable");
        check(ProviderProtocol.ServerRetryDelayMs(
                "Provider=X; HTTP=520; category=" +
                ProviderProtocol.CategoryForHttpStatus(520) +
                "; retry_after_seconds=5") == 5000 &&
              ProviderProtocol.ServerRetryDelayMs(
                "Provider=X; HTTP=524; category=" +
                ProviderProtocol.CategoryForHttpStatus(524) +
                "; retry_after_seconds=120") == -1 &&
              ProviderProtocol.UnavailableRetryDelayMs(
                "Provider=X; HTTP=527; category=" +
                ProviderProtocol.CategoryForHttpStatus(527)) == 0,
            "net0937d27 http: 520/524/527 Retry-After honored, long vetoes");
        check(ProviderProtocol.CategoryForHttpStatus(525) ==
              "provider_http_error" &&
              ProviderProtocol.CategoryForHttpStatus(526) ==
              "provider_http_error" &&
              ProviderProtocol.CategoryForHttpStatus(530) ==
              "provider_http_error" &&
              ProviderProtocol.ServerRetryDelayMs(
                "Provider=X; HTTP=530; category=" +
                ProviderProtocol.CategoryForHttpStatus(530) +
                "; retry_after_seconds=5") == 0,
            "net0937d27 http guard: 525/526/530 deterministic, no resend");
    }
}
