using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-27 09:07): backlog --
// usage balance{}/wallet{} object shapes, keychain
// camelCase + cert/pfx redaction (preview+log), Ask hide
// columns + fa پنهان کن, HTTP 512/513/516-519 pinning,
// Retry-After on 514/515. 512-519 are IANA-unassigned
// with no vendor meaning: an unknown 5xx is treated as
// its x00 equivalent (RFC 9110), so retryable
// provider_unavailable, and its Retry-After is honored
// like any provider_unavailable -- pinned, never an
// invented deterministic meaning, never switch model.
public static class BughuntNet0907d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 usage balance{...} object: token-named
        // fields are spend; bare input/output under
        // balance is money/remaining, never spend, and
        // a scalar balance is money.
        int? p, c;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"balance\":{\"input_tokens\":130," +
            "\"output_tokens\":50}}}"), out p, out c);
        check(p == 130 && c == 50,
            "net0907d27 usage: usage.balance{input_tokens,output_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"balance\":{\"prompt_tokens\":60," +
            "\"completion_tokens\":18}}"), out p, out c);
        check(p == 60 && c == 18,
            "net0907d27 usage: top-level balance{prompt_tokens,completion_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"balance\":{\"input\":12," +
            "\"output\":3,\"remaining\":42}}}"), out p, out c);
        check(p == null && c == null,
            "net0907d27 usage guard: balance{input,output} money ignored");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"balance\":9000}}"), out p, out c);
        check(p == null && c == null,
            "net0907d27 usage guard: scalar balance ignored");

        // G2 usage wallet{...} object, same rule.
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"wallet\":{\"input_tokens\":100," +
            "\"output_tokens\":40}}}"), out p, out c);
        check(p == 100 && c == 40,
            "net0907d27 usage: usage.wallet{input_tokens,output_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"wallet\":{\"prompt_tokens\":75," +
            "\"completion_tokens\":22}}"), out p, out c);
        check(p == 75 && c == 22,
            "net0907d27 usage: top-level wallet{prompt_tokens,completion_tokens} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"wallet\":{\"input\":2000," +
            "\"output\":1000}}}"), out p, out c);
        check(p == null && c == null,
            "net0907d27 usage guard: wallet{input,output} money ignored");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":10," +
            "\"completion_tokens\":5,\"balance\":{\"input_tokens\":999," +
            "\"output_tokens\":999},\"wallet\":{\"input_tokens\":888," +
            "\"output_tokens\":888}}}"), out p, out c);
        check(p == 10 && c == 5,
            "net0907d27 usage guard: canonical tokens win over balance/wallet");

        // G3 preview camelCase names leaked: segments
        // split only on -_./space, so keychainPath /
        // certificateThumbprint / sessionId matched no
        // segment, and cert/pfx were not secret names at
        // all (a bare cert/pfx value may bundle a
        // private key). Public camel metadata stays.
        var preview = J(
            "{\"keychainValue\":\"KeychainCamel123\"," +
            "\"certificateValue\":\"CertCamel123\"," +
            "\"cert\":\"CertBare123\"," +
            "\"tlsCert\":\"TlsCertCamel123\"," +
            "\"pfx\":\"PfxBare123\"," +
            "\"pfxValue\":\"PfxCamel123\"," +
            "\"sessionId\":\"SessionCamel123\"," +
            "\"keychainPath\":\"C:/keys/login.keychain\"," +
            "\"keychainName\":\"login\"," +
            "\"certificateId\":\"cert-123\"," +
            "\"certificatePath\":\"C:/certs/app.pfx\"," +
            "\"certificateThumbprint\":\"AB12CD34\"," +
            "\"certPath\":\"C:/certs/app.crt\"," +
            "\"certThumbprint\":\"CD34EF56\"," +
            "\"pfxPath\":\"C:/certs/app.pfx\"," +
            "\"certified\":\"yes\"," +
            "\"authorName\":\"Ali\"," +
            "\"sheet\":\"Sales\"}");
        LogRedactor.RedactPreviewSecrets(preview);
        string shown = preview.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!shown.Contains("KeychainCamel123") &&
              !shown.Contains("CertCamel123") &&
              !shown.Contains("CertBare123") &&
              !shown.Contains("TlsCertCamel123") &&
              !shown.Contains("PfxBare123") &&
              !shown.Contains("PfxCamel123") &&
              !shown.Contains("SessionCamel123"),
            "net0907d27 preview: camel keychain/certificate/cert/pfx/sessionId redacted");
        check(shown.Contains("C:/keys/login.keychain") &&
              shown.Contains("cert-123") &&
              shown.Contains("C:/certs/app.pfx") &&
              shown.Contains("AB12CD34") &&
              shown.Contains("C:/certs/app.crt") &&
              shown.Contains("CD34EF56") &&
              shown.Contains("certified") &&
              shown.Contains("Ali") &&
              shown.Contains("Sales"),
            "net0907d27 preview guard: camel path/name/id/thumbprint/certified/author stay");

        var note = J(
            "{\"note\":\"keychainValue=KeychainNote123 " +
            "cert=CertNote123 pfx=PfxNote123\"," +
            "\"plain\":\"meeting at noon\"}");
        LogRedactor.RedactPreviewSecrets(note);
        string noteShown = note.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!noteShown.Contains("KeychainNote123") &&
              !noteShown.Contains("CertNote123") &&
              !noteShown.Contains("PfxNote123"),
            "net0907d27 preview string: camel keychain/cert/pfx redacted");
        check(noteShown.Contains("meeting at noon"),
            "net0907d27 preview string guard: plain note stays");
        string log = LogRedactor.Redact(
            "keychainValue=KeychainLog123 certificateValue=CertLog123 " +
            "cert=CertBareLog123 tls_cert=TlsCertLog123 " +
            "pfx=PfxLog123 pfxValue=PfxCamelLog123 " +
            "keychainPath=C:/keys/login.keychain keychainName=login " +
            "certificateId=cert-123 certificatePath=C:/certs/app.pfx " +
            "certificateThumbprint=AB12CD34 cert_path=C:/certs/app.crt " +
            "certThumbprint=CD34EF56 pfx_path=C:/certs/app.pfx " +
            "certified=yes author=Ali certificates=3");
        check(!log.Contains("KeychainLog123") &&
              !log.Contains("CertLog123") &&
              !log.Contains("CertBareLog123") &&
              !log.Contains("TlsCertLog123") &&
              !log.Contains("PfxLog123") &&
              !log.Contains("PfxCamelLog123"),
            "net0907d27 log: camel keychain/certificate/cert/pfx redacted");
        check(log.Contains("keychainPath=C:/keys/login.keychain") &&
              log.Contains("keychainName=login") &&
              log.Contains("certificateId=cert-123") &&
              log.Contains("certificatePath=C:/certs/app.pfx") &&
              log.Contains("certificateThumbprint=AB12CD34") &&
              log.Contains("cert_path=C:/certs/app.crt") &&
              log.Contains("certThumbprint=CD34EF56") &&
              log.Contains("pfx_path=C:/certs/app.pfx") &&
              log.Contains("certified=yes") &&
              log.Contains("author=Ali") &&
              log.Contains("certificates=3"),
            "net0907d27 log guard: camel path/name/id/thumbprint/certified/author stay");

        // G4 Ask scope: hide columns / hide this / fa
        // clitic پنهانش کن bypassed the redirect (only
        // hide rows / پنهان کن were covered).
        check(AgentModePolicy.AskBuildRedirect(
                  "Hide columns C to E") != null,
            "net0907d27 ask: hide columns redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Hide the columns") != null,
            "net0907d27 ask: hide the columns redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Hide this sheet") != null,
            "net0907d27 ask: hide this sheet redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "ستون‌های اضافی را پنهان کن") != null,
            "net0907d27 ask: fa پنهان کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این ستون را پنهانش کن") != null,
            "net0907d27 ask: fa پنهانش کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "How do I hide columns?") == null,
            "net0907d27 ask guard: how to hide columns stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "What is a hidden column?") == null,
            "net0907d27 ask guard: hidden column concept stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "چطور ستون را پنهان کنم؟") == null,
            "net0907d27 ask guard: fa چطور پنهان کنم stays Q&A");

        // G5 HTTP 512/513/516-519: IANA-unassigned, no
        // vendor meaning; unknown 5xx = x00 equivalent
        // (RFC 9110), retryable provider_unavailable,
        // pinned. Retry-After on 514/515 is honored
        // like any provider_unavailable (short wait,
        // long veto), never a model switch.
        check(ProviderProtocol.CategoryForHttpStatus(512) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(513) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(516) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(517) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(518) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(519) ==
              "provider_unavailable",
            "net0907d27 http: 512/513/516-519 unassigned stay retryable");
        check(ProviderProtocol.ServerRetryDelayMs(
                "Provider=X; HTTP=514; category=" +
                ProviderProtocol.CategoryForHttpStatus(514) +
                "; retry_after_seconds=5") == 5000 &&
              ProviderProtocol.ServerRetryDelayMs(
                "Provider=X; HTTP=515; category=" +
                ProviderProtocol.CategoryForHttpStatus(515) +
                "; retry_after_seconds=120") == -1 &&
              ProviderProtocol.UnavailableRetryDelayMs(
                "Provider=X; HTTP=514; category=" +
                ProviderProtocol.CategoryForHttpStatus(514)) == 0,
            "net0907d27 http: 514/515 Retry-After honored, long vetoes");
        check(ProviderProtocol.CategoryForHttpStatus(511) ==
              "provider_http_error" &&
              ProviderProtocol.CategoryForHttpStatus(520) ==
              "provider_unavailable",
            "net0907d27 http guard: 511 deterministic, 520 retryable");
    }
}
