using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-27 08:37): backlog --
// usage quota/allowance-object shapes, keychain/
// certificate redaction, Ask unfreeze + fa ثابت/آزاد کن,
// HTTP 514/515 classification (IANA unassigned: unknown
// 5xx is treated as its x00 equivalent, RFC 9110, so it
// stays retryable provider_unavailable -- pinned, no
// invented vendor meaning).
public static class BughuntNet0837d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 usage quota{...} object: token-named fields
        // are spend; bare input/output under quota is a
        // limit/remaining allowance, never spend, and a
        // scalar quota is a balance.
        int? p, c;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"quota\":{\"input_tokens\":140," +
            "\"output_tokens\":55}}}"), out p, out c);
        check(p == 140 && c == 55,
            "net0837d27 usage: usage.quota{input_tokens,output_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"quota\":{\"prompt_tokens\":65," +
            "\"completion_tokens\":20}}"), out p, out c);
        check(p == 65 && c == 20,
            "net0837d27 usage: top-level quota{prompt_tokens,completion_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"quota\":{\"input\":1000," +
            "\"output\":500,\"remaining\":42}}}"), out p, out c);
        check(p == null && c == null,
            "net0837d27 usage guard: quota{input,output} limits ignored");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"quota\":9000}}"), out p, out c);
        check(p == null && c == null,
            "net0837d27 usage guard: scalar quota ignored");

        // G2 usage allowance{...} object, same rule.
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"allowance\":{\"input_tokens\":110," +
            "\"output_tokens\":45}}}"), out p, out c);
        check(p == 110 && c == 45,
            "net0837d27 usage: usage.allowance{input_tokens,output_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"allowance\":{\"prompt_tokens\":70," +
            "\"completion_tokens\":25}}"), out p, out c);
        check(p == 70 && c == 25,
            "net0837d27 usage: top-level allowance{prompt_tokens,completion_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"allowance\":{\"input\":2000," +
            "\"output\":1000}}}"), out p, out c);
        check(p == null && c == null,
            "net0837d27 usage guard: allowance{input,output} limits ignored");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":10," +
            "\"completion_tokens\":5,\"quota\":{\"input_tokens\":999," +
            "\"output_tokens\":999},\"allowance\":{\"input_tokens\":888," +
            "\"output_tokens\":888}}}"), out p, out c);
        check(p == 10 && c == 5,
            "net0837d27 usage guard: canonical tokens win over quota/allowance");

        // G3 preview names keychain/certificate leaked;
        // segment guards keep public path/name/id/
        // thumbprint names and plurals visible. A bare
        // certificate value may bundle a private key
        // (PFX), a keychain value is secret material.
        var preview = J(
            "{\"keychain\":\"KeychainBlob123\"," +
            "\"db_keychain\":\"DbKeychain123\"," +
            "\"certificate\":\"CertBlob123\"," +
            "\"tls_certificate\":\"TlsCert123\"," +
            "\"keychain_path\":\"C:/keys/login.keychain\"," +
            "\"keychain_name\":\"login\"," +
            "\"certificate_id\":\"cert-123\"," +
            "\"certificate_path\":\"C:/certs/app.pfx\"," +
            "\"certificate_thumbprint\":\"AB12CD34\"," +
            "\"certificates\":\"3\"," +
            "\"sheet\":\"Sales\"}");
        LogRedactor.RedactPreviewSecrets(preview);
        string shown = preview.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!shown.Contains("KeychainBlob123") &&
              !shown.Contains("DbKeychain123") &&
              !shown.Contains("CertBlob123") &&
              !shown.Contains("TlsCert123"),
            "net0837d27 preview: keychain/certificate redacted");
        check(shown.Contains("C:/keys/login.keychain") &&
              shown.Contains("cert-123") &&
              shown.Contains("C:/certs/app.pfx") &&
              shown.Contains("AB12CD34") &&
              shown.Contains("Sales"),
            "net0837d27 preview guard: keychain_path/certificate_id/path/thumbprint stay");

        var note = J(
            "{\"note\":\"keychain=KeychainNote123 " +
            "certificate=CertNote123\"," +
            "\"plain\":\"meeting at noon\"}");
        LogRedactor.RedactPreviewSecrets(note);
        string noteShown = note.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!noteShown.Contains("KeychainNote123") &&
              !noteShown.Contains("CertNote123"),
            "net0837d27 preview string: keychain/certificate redacted");
        check(noteShown.Contains("meeting at noon"),
            "net0837d27 preview string guard: plain note stays");
        string log = LogRedactor.Redact(
            "keychain=KeychainLog123 db_keychain=DbKeychainLog123 " +
            "certificate=CertLog123 tls_certificate=TlsCertLog123 " +
            "keychain_path=C:/keys/login.keychain keychain_name=login " +
            "certificate_id=cert-123 certificate_path=C:/certs/app.pfx " +
            "certificate_thumbprint=AB12CD34 certificates=3 keychains=2");
        check(!log.Contains("KeychainLog123") &&
              !log.Contains("DbKeychainLog123") &&
              !log.Contains("CertLog123") &&
              !log.Contains("TlsCertLog123"),
            "net0837d27 log: keychain/certificate redacted");
        check(log.Contains("keychain_path=C:/keys/login.keychain") &&
              log.Contains("keychain_name=login") &&
              log.Contains("certificate_id=cert-123") &&
              log.Contains("certificate_path=C:/certs/app.pfx") &&
              log.Contains("certificate_thumbprint=AB12CD34") &&
              log.Contains("certificates=3") &&
              log.Contains("keychains=2"),
            "net0837d27 log guard: path/name/id/thumbprint/plurals stay");

        // G4 Ask scope: unfreeze (and freeze rows/columns)
        // + fa ثابت کن / آزاد کن bypassed the redirect
        // (only "freeze panes" was covered). fa ثابت alone
        // (دارایی ثابت, fixed asset) must not redirect.
        check(AgentModePolicy.AskBuildRedirect(
                  "Unfreeze panes") != null,
            "net0837d27 ask: unfreeze panes redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Unfreeze the rows") != null,
            "net0837d27 ask: unfreeze the rows redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Freeze the top row") != null,
            "net0837d27 ask: freeze the top row redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Freeze rows 1 to 3") != null,
            "net0837d27 ask: freeze rows redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "ردیف اول را ثابت کن") != null,
            "net0837d27 ask: fa ثابت کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "ستون‌ها را ثابتش کن") != null,
            "net0837d27 ask: fa ثابتش کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "ردیف‌های ثابت را آزاد کن") != null,
            "net0837d27 ask: fa آزاد کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "آزادش کن") != null,
            "net0837d27 ask: fa آزادش کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "How do I unfreeze panes?") == null,
            "net0837d27 ask guard: how to unfreeze stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "Explain fixed assets and depreciation") == null,
            "net0837d27 ask guard: fixed assets stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "دارایی ثابت چیست؟") == null,
            "net0837d27 ask guard: fa دارایی ثابت stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "چطور ردیف اول را ثابت کنم؟") == null,
            "net0837d27 ask guard: fa چطور ثابت کنم stays Q&A");

        // G5 HTTP 514/515: IANA-unassigned (512-599), no
        // vendor meaning found; unknown 5xx is treated as
        // its x00 equivalent (RFC 9110), so retryable
        // provider_unavailable is correct and pinned --
        // never invent a deterministic meaning, never
        // switch provider/model.
        check(ProviderProtocol.CategoryForHttpStatus(514) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(515) ==
              "provider_unavailable",
            "net0837d27 http: 514/515 unassigned stay retryable");
        check(ProviderProtocol.CategoryForHttpStatus(530) ==
              "provider_http_error" &&
              ProviderProtocol.CategoryForHttpStatus(503) ==
              "provider_unavailable",
            "net0837d27 http guard: 530 deterministic, 503 retryable");
    }
}
