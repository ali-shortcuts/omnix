using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-27 07:37): backlog --
// usage credits shape, preview+log vault/keystore/mnemonic
// redaction (vault_url/keystore_path guards), Ask rename/
// protect/unhide + fa تغییر نام/محافظت/قفل/آشکار, HTTP
// 509/525 deterministic (520-524 stay retryable).
public static class BughuntNet0737d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 usage credits object shape was missed entirely
        // (only tokens/billed_units containers read), so a
        // credits-metered gateway reported spend as zero.
        int? p, c;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"credits\":{\"input_tokens\":140," +
            "\"output_tokens\":55}}}"), out p, out c);
        check(p == 140 && c == 55,
            "net0737d27 usage: usage.credits{input_tokens,output_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"credits\":{\"input\":90," +
            "\"output\":30}}}"), out p, out c);
        check(p == 90 && c == 30,
            "net0737d27 usage: usage.credits{input,output} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"credits\":{\"prompt\":70,\"completion\":25}}"),
            out p, out c);
        check(p == 70 && c == 25,
            "net0737d27 usage: top-level credits{prompt,completion} read");
        // Guards: a scalar credits is money, not tokens;
        // canonical token fields stay authoritative.
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"credits\":12.5}}"), out p, out c);
        check(p == null && c == null,
            "net0737d27 usage guard: scalar credits (money) ignored");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":10," +
            "\"completion_tokens\":5,\"credits\":{\"input\":999," +
            "\"output\":999}}}"), out p, out c);
        check(p == 10 && c == 5,
            "net0737d27 usage guard: canonical tokens win over credits");

        // G2 preview names vault/keystore/mnemonic leaked;
        // segment guards keep vault_url/keystore_path and
        // the lookalike vaulted visible.
        var preview = J(
            "{\"vault\":\"VaultSecret123\"," +
            "\"vault_token\":\"VaultTok12345\"," +
            "\"keystore\":\"KeystoreBlob123\"," +
            "\"mnemonic\":\"MnemonicWords123\"," +
            "\"mnemonic_phrase\":\"PhraseWords123\"," +
            "\"vault_url\":\"https://vault.example.com\"," +
            "\"keystore_path\":\"C:/keys/app.jks\"," +
            "\"vaulted\":\"ceiling\"," +
            "\"sheet\":\"Sales\"}");
        LogRedactor.RedactPreviewSecrets(preview);
        string shown = preview.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!shown.Contains("VaultSecret123") &&
              !shown.Contains("VaultTok12345"),
            "net0737d27 preview: vault/vault_token redacted");
        check(!shown.Contains("KeystoreBlob123") &&
              !shown.Contains("MnemonicWords123") &&
              !shown.Contains("PhraseWords123"),
            "net0737d27 preview: keystore/mnemonic redacted");
        check(shown.Contains("https://vault.example.com") &&
              shown.Contains("C:/keys/app.jks") &&
              shown.Contains("ceiling") &&
              shown.Contains("Sales"),
            "net0737d27 preview guard: vault_url/keystore_path/vaulted stay");

        // G2b preview plain-string + log parity (no other
        // marker in the string to trigger Redact).
        var note = J(
            "{\"note\":\"vault=VaultNote123 " +
            "keystore=KeystoreNote123 mnemonic=MnemonicNote123\"," +
            "\"plain\":\"meeting at noon\"}");
        LogRedactor.RedactPreviewSecrets(note);
        string noteShown = note.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!noteShown.Contains("VaultNote123") &&
              !noteShown.Contains("KeystoreNote123") &&
              !noteShown.Contains("MnemonicNote123"),
            "net0737d27 preview string: vault/keystore/mnemonic redacted");
        check(noteShown.Contains("meeting at noon"),
            "net0737d27 preview string guard: plain note stays");
        string log = LogRedactor.Redact(
            "vault=VaultLog123 keystore=KeystoreLog123 " +
            "mnemonic=MnemonicLog123 db_vault=DbVaultLog123 " +
            "vault_url=https://vault.example.com " +
            "keystore_path=C:/keys/app.jks vaulted=ceiling");
        check(!log.Contains("VaultLog123") &&
              !log.Contains("KeystoreLog123") &&
              !log.Contains("MnemonicLog123") &&
              !log.Contains("DbVaultLog123"),
            "net0737d27 log: vault/keystore/mnemonic/db_vault redacted");
        check(log.Contains("vault_url=https://vault.example.com") &&
              log.Contains("keystore_path=C:/keys/app.jks") &&
              log.Contains("vaulted=ceiling"),
            "net0737d27 log guard: vault_url/keystore_path/vaulted stay");

        // G3 Ask scope: rename/protect/unprotect/unhide
        // imperatives + fa equivalents bypassed the redirect
        // (only "rename sheet" was covered).
        check(AgentModePolicy.AskBuildRedirect(
                  "Rename this sheet to Sales") != null,
            "net0737d27 ask: rename this sheet redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Rename the column to Price") != null,
            "net0737d27 ask: rename the column redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Protect this sheet") != null,
            "net0737d27 ask: protect this sheet redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Protect the workbook") != null,
            "net0737d27 ask: protect the workbook redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Unprotect this sheet") != null,
            "net0737d27 ask: unprotect this sheet redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Unhide rows 5 to 9") != null,
            "net0737d27 ask: unhide rows redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Unhide the hidden columns") != null,
            "net0737d27 ask: unhide the columns redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این شیت را تغییر نام بده") != null,
            "net0737d27 ask: fa تغییر نام بده redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این شیت را محافظت کن") != null,
            "net0737d27 ask: fa محافظت کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این ستون را قفل کن") != null,
            "net0737d27 ask: fa قفل کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "ردیف‌های پنهان را آشکار کن") != null,
            "net0737d27 ask: fa آشکار کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "ستون پنهان را نمایان کن") != null,
            "net0737d27 ask: fa نمایان کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "How do I rename a sheet in Excel?") == null,
            "net0737d27 ask guard: how to rename stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "Explain how sheet protection works") == null,
            "net0737d27 ask guard: explain protection stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "چطور این شیت را محافظت کنم؟") == null,
            "net0737d27 ask guard: fa چطور محافظت stays Q&A");

        // G4 HTTP 509 (bandwidth limit exceeded) and 525
        // (SSL handshake failed, Cloudflare) are
        // deterministic: resending the same heavy request
        // cannot heal a quota/TLS-config failure, so they
        // must surface exactly, not retry as
        // provider_unavailable (never switch provider).
        // 520-524 are transient origin failures and stay
        // retryable.
        check(ProviderProtocol.CategoryForHttpStatus(509) ==
              "provider_http_error",
            "net0737d27 http: 509 deterministic, not retryable");
        check(ProviderProtocol.CategoryForHttpStatus(525) ==
              "provider_http_error",
            "net0737d27 http: 525 deterministic, not retryable");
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
              ProviderProtocol.CategoryForHttpStatus(503) ==
              "provider_unavailable",
            "net0737d27 http guard: 520-524/503 stay retryable");
    }
}
