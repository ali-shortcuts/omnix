using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-27 08:07): backlog --
// usage points/cost-object shapes (scalar + money-field
// guards), preview+log keyfile/passkey/wallet/keypair
// redaction (keyfile_path/passkey_id/passkey_enabled/
// wallet_address/keypair_id guards), Ask lock/unlock +
// fa قفلش کن / قفل ... باز کن with how-to guards intact,
// HTTP 530 deterministic (527 stays retryable).
public static class BughuntNet0807d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 usage points/cost object shapes were missed
        // entirely (only tokens/billed_units/credits
        // containers read), so a points-metered gateway
        // reported spend as zero.
        int? p, c;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"points\":{\"input_tokens\":140," +
            "\"output_tokens\":55}}}"), out p, out c);
        check(p == 140 && c == 55,
            "net0807d27 usage: usage.points{input_tokens,output_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"points\":{\"input\":90," +
            "\"output\":30}}}"), out p, out c);
        check(p == 90 && c == 30,
            "net0807d27 usage: usage.points{input,output} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"points\":{\"prompt\":70,\"completion\":25}}"),
            out p, out c);
        check(p == 70 && c == 25,
            "net0807d27 usage: top-level points{prompt,completion} read");
        // Cost object: only explicitly token-named fields
        // are spend; bare input/output under cost is money.
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"cost\":{\"input_tokens\":110," +
            "\"output_tokens\":45}}}"), out p, out c);
        check(p == 110 && c == 45,
            "net0807d27 usage: usage.cost{input_tokens,output_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"cost\":{\"prompt_tokens\":65," +
            "\"completion_tokens\":20}}"), out p, out c);
        check(p == 65 && c == 20,
            "net0807d27 usage: top-level cost{prompt_tokens,completion_tokens} read");
        // Guards: scalar points/cost are money/units, not
        // tokens; bare money fields under cost stay money;
        // canonical token fields stay authoritative.
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"points\":12.5}}"), out p, out c);
        check(p == null && c == null,
            "net0807d27 usage guard: scalar points ignored");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"cost\":0.42}}"), out p, out c);
        check(p == null && c == null,
            "net0807d27 usage guard: scalar cost (money) ignored");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"cost\":{\"input\":2,\"output\":3}}}"),
            out p, out c);
        check(p == null && c == null,
            "net0807d27 usage guard: cost{input,output} money ignored");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":10," +
            "\"completion_tokens\":5,\"points\":{\"input\":999," +
            "\"output\":999},\"cost\":{\"input_tokens\":888," +
            "\"output_tokens\":888}}}"), out p, out c);
        check(p == 10 && c == 5,
            "net0807d27 usage guard: canonical tokens win over points/cost");

        // G2 preview names keyfile/passkey/wallet/keypair
        // leaked; segment guards keep the public
        // path/id/enabled/address names and lookalikes
        // visible.
        var preview = J(
            "{\"keyfile\":\"KeyfileBlob123\"," +
            "\"db_keyfile\":\"DbKeyfile123\"," +
            "\"passkey\":\"PasskeyBlob123\"," +
            "\"wallet\":\"WalletBlob123\"," +
            "\"wallet_seed\":\"WalletSeed123\"," +
            "\"keypair\":\"KeypairBlob123\"," +
            "\"keyfile_path\":\"C:/keys/app.key\"," +
            "\"passkey_id\":\"cred-123\"," +
            "\"passkey_enabled\":\"true\"," +
            "\"wallet_address\":\"0x1234abcd\"," +
            "\"keypair_id\":\"kp-9\"," +
            "\"keyfiles\":\"3\"," +
            "\"sheet\":\"Sales\"}");
        LogRedactor.RedactPreviewSecrets(preview);
        string shown = preview.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!shown.Contains("KeyfileBlob123") &&
              !shown.Contains("DbKeyfile123") &&
              !shown.Contains("PasskeyBlob123"),
            "net0807d27 preview: keyfile/passkey redacted");
        check(!shown.Contains("WalletBlob123") &&
              !shown.Contains("WalletSeed123") &&
              !shown.Contains("KeypairBlob123"),
            "net0807d27 preview: wallet/wallet_seed/keypair redacted");
        check(shown.Contains("C:/keys/app.key") &&
              shown.Contains("cred-123") &&
              shown.Contains("0x1234abcd") &&
              shown.Contains("kp-9") &&
              shown.Contains("Sales"),
            "net0807d27 preview guard: keyfile_path/passkey_id/wallet_address/keypair_id stay");

        // G2b preview plain-string + log parity (no other
        // marker in the string to trigger Redact).
        var note = J(
            "{\"note\":\"keyfile=KeyfileNote123 " +
            "passkey=PasskeyNote123 wallet=WalletNote123 " +
            "keypair=KeypairNote123\"," +
            "\"plain\":\"meeting at noon\"}");
        LogRedactor.RedactPreviewSecrets(note);
        string noteShown = note.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!noteShown.Contains("KeyfileNote123") &&
              !noteShown.Contains("PasskeyNote123") &&
              !noteShown.Contains("WalletNote123") &&
              !noteShown.Contains("KeypairNote123"),
            "net0807d27 preview string: keyfile/passkey/wallet/keypair redacted");
        check(noteShown.Contains("meeting at noon"),
            "net0807d27 preview string guard: plain note stays");
        string log = LogRedactor.Redact(
            "keyfile=KeyfileLog123 passkey=PasskeyLog123 " +
            "wallet=WalletLog123 db_wallet=DbWalletLog123 " +
            "keypair=KeypairLog123 " +
            "keyfile_path=C:/keys/app.key passkey_id=cred-123 " +
            "passkey_enabled=true wallet_address=0x1234abcd " +
            "keypair_id=kp-9 keyfiles=3 passkeys=2");
        check(!log.Contains("KeyfileLog123") &&
              !log.Contains("PasskeyLog123") &&
              !log.Contains("WalletLog123") &&
              !log.Contains("DbWalletLog123") &&
              !log.Contains("KeypairLog123"),
            "net0807d27 log: keyfile/passkey/wallet/db_wallet/keypair redacted");
        check(log.Contains("keyfile_path=C:/keys/app.key") &&
              log.Contains("passkey_id=cred-123") &&
              log.Contains("passkey_enabled=true") &&
              log.Contains("wallet_address=0x1234abcd") &&
              log.Contains("keypair_id=kp-9") &&
              log.Contains("keyfiles=3") &&
              log.Contains("passkeys=2"),
            "net0807d27 log guard: path/id/enabled/address/plurals stay");

        // G3 Ask scope: lock/unlock imperatives + fa
        // قفلش کن / قفل ... باز کن bypassed the redirect
        // (only قفل کن / protect forms were covered).
        check(AgentModePolicy.AskBuildRedirect(
                  "Lock this sheet") != null,
            "net0807d27 ask: lock this sheet redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Lock the cells in column A") != null,
            "net0807d27 ask: lock the cells redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Unlock this sheet") != null,
            "net0807d27 ask: unlock this sheet redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Unlock the workbook") != null,
            "net0807d27 ask: unlock the workbook redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این شیت را قفلش کن") != null,
            "net0807d27 ask: fa قفلش کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "قفل این شیت را باز کن") != null,
            "net0807d27 ask: fa قفل شیت را باز کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "قفل ستون‌ها را باز کن") != null,
            "net0807d27 ask: fa قفل ستون‌ها را باز کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "قفلش را باز کن") != null,
            "net0807d27 ask: fa قفلش را باز کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "How do I unlock this sheet?") == null,
            "net0807d27 ask guard: how to unlock stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "Explain how to lock the cells") == null,
            "net0807d27 ask guard: explain lock stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "چطور قفل این شیت را باز کنم؟") == null,
            "net0807d27 ask guard: fa چطور قفل باز کنم stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "چطور این شیت را قفل کنم؟") == null,
            "net0807d27 ask guard: fa چطور قفل کنم stays Q&A");

        // G4 HTTP 530 (Cloudflare origin DNS error) is
        // deterministic: resending the same heavy request
        // cannot heal a DNS/config failure, so it must
        // surface exactly, not retry as
        // provider_unavailable (never switch provider).
        // 527 (Railgun listener connection failure) is a
        // transient origin-connectivity failure like
        // 521 and stays retryable.
        check(ProviderProtocol.CategoryForHttpStatus(530) ==
              "provider_http_error",
            "net0807d27 http: 530 deterministic, not retryable");
        check(ProviderProtocol.CategoryForHttpStatus(527) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(521) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(503) ==
              "provider_unavailable",
            "net0807d27 http guard: 527/521/503 stay retryable");
    }
}
