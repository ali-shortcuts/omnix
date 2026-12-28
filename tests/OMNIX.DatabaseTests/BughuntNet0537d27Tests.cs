using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-27 05:37): fresh hunt --
// preview array-string/secret-name redaction, log otp/signature/
// master-key + XML/escaped auth/session, dict-of-calls tool_calls
// and dict-of-blocks Anthropic content, Ask design/setup/fa
// clitic imperatives, usage scientific/Persian-digit strings.
public static class BughuntNet0537d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 preview: strings inside arrays were never redacted
        // (only object property strings recursed), and signing/
        // encryption/master/ssh/authkey/sessionkey/otp names and
        // auth=/session=/pwd= plain-string markers leaked.
        var preview = J(
            "{\"headers\":[\"Authorization: Bearer HeadValue123\"," +
            "\"auth=SessHead123\"]," +
            "\"nested\":[\"{\\\"password\\\":\\\"NestArr123\\\"}\"]," +
            "\"signing_key\":\"SignValue123\"," +
            "\"encryptionKey\":\"EncValue123\"," +
            "\"master_key\":\"MastValue123\"," +
            "\"ssh_key\":\"SshValue123\"," +
            "\"authkey\":\"AuthKey123\"," +
            "\"sessionkey\":\"SessKey123\"," +
            "\"otp\":\"OtpValue123\"," +
            "\"note\":\"auth=NoteAuth123 session=NoteSess123 " +
            "pwd=NotePwd123\"," +
            "\"author\":\"Ali\",\"sheet\":\"Sales\"," +
            "\"labels\":[\"Sales\",\"Q1\"]}");
        LogRedactor.RedactPreviewSecrets(preview);
        string shown = preview.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!shown.Contains("HeadValue123") &&
              !shown.Contains("SessHead123"),
            "net0537d27 preview: array header strings redacted");
        check(!shown.Contains("NestArr123"),
            "net0537d27 preview: nested JSON in array redacted");
        check(!shown.Contains("SignValue123") &&
              !shown.Contains("EncValue123") &&
              !shown.Contains("MastValue123") &&
              !shown.Contains("SshValue123"),
            "net0537d27 preview: signing/encryption/master/ssh key redacted");
        check(!shown.Contains("AuthKey123") &&
              !shown.Contains("SessKey123") &&
              !shown.Contains("OtpValue123"),
            "net0537d27 preview: authkey/sessionkey/otp redacted");
        check(!shown.Contains("NoteAuth123") &&
              !shown.Contains("NoteSess123") &&
              !shown.Contains("NotePwd123"),
            "net0537d27 preview: auth/session/pwd string markers redacted");
        check(shown.Contains("Ali") && shown.Contains("Sales") &&
              shown.Contains("Q1"),
            "net0537d27 preview guard: ordinary values stay visible");

        // G2 log redaction: otp/totp/verification_code/signature/
        // master_key/ssh_key assignments, XML <auth>/<session>/
        // <otp> bodies and escaped-JSON auth/session keys leaked.
        string log = LogRedactor.Redact(
            "otp=OtpLog123 totp=TotpLog123 " +
            "verification_code=VerifLog123 signature=SigLog123 " +
            "master_key=MastLog123 ssh_key=SshLog123 " +
            "<auth>XmlAuth123</auth> <session>XmlSess123</session> " +
            "<otp>XmlOtp123</otp> " +
            "{\\\"auth\\\":\\\"EscAuth123\\\"} " +
            "{\\\"session\\\":\\\"EscSess123\\\"} " +
            "author=Ali sessionless=plain signatureless=plain");
        check(!log.Contains("OtpLog123") &&
              !log.Contains("TotpLog123") &&
              !log.Contains("VerifLog123"),
            "net0537d27 log: otp/totp/verification_code redacted");
        check(!log.Contains("SigLog123") &&
              !log.Contains("MastLog123") &&
              !log.Contains("SshLog123"),
            "net0537d27 log: signature/master_key/ssh_key redacted");
        check(!log.Contains("XmlAuth123") &&
              !log.Contains("XmlSess123") &&
              !log.Contains("XmlOtp123"),
            "net0537d27 log: XML auth/session/otp redacted");
        check(!log.Contains("EscAuth123") &&
              !log.Contains("EscSess123"),
            "net0537d27 log: escaped JSON auth/session redacted");
        check(log.Contains("author=Ali") &&
              log.Contains("sessionless=plain") &&
              log.Contains("signatureless=plain"),
            "net0537d27 log guard: lookalike prose stays");

        // G3 dict-of-calls: JS gateways serialise tool_calls /
        // Anthropic content as index-keyed objects; reading the
        // dict as one entry dropped every call (empty name).
        var calls = ProviderProtocol.ParseOpenAiToolCallParts(J(
            "{\"choices\":[{\"message\":{\"tool_calls\":{" +
            "\"0\":{\"id\":\"c1\",\"function\":{\"name\":\"alpha\"," +
            "\"arguments\":\"{\\\"x\\\":1}\"}}," +
            "\"1\":{\"id\":\"c2\",\"function\":{\"name\":\"beta\"," +
            "\"arguments\":\"{\\\"y\\\":2}\"}}}}}]}"));
        check(calls.Count == 2 && calls[0].Name == "alpha" &&
              calls[1].Name == "beta" &&
              calls[0].Arguments.Contains("\"x\":1"),
            "net0537d27 tool_calls: dict-of-calls parsed in order");
        var blocks = ProviderProtocol.ParseAnthropicToolCallParts(J(
            "{\"content\":{\"0\":{\"type\":\"text\",\"text\":\"hi\"}," +
            "\"1\":{\"type\":\"tool_use\",\"id\":\"t1\"," +
            "\"name\":\"gamma\",\"input\":{\"z\":3}}}}"));
        check(blocks.Count == 1 && blocks[0].Name == "gamma" &&
              blocks[0].Arguments.Contains("\"z\":3"),
            "net0537d27 anthropic: dict-of-blocks parsed");
        var single = ProviderProtocol.ParseOpenAiToolCallParts(J(
            "{\"choices\":[{\"message\":{\"tool_calls\":" +
            "{\"id\":\"c9\",\"function\":{\"name\":\"solo\"," +
            "\"arguments\":\"{}\"}}}}]}"));
        check(single.Count == 1 && single[0].Name == "solo",
            "net0537d27 tool_calls guard: single object still one call");

        // G4 Ask scope: design/set up/prepare/write-formula and
        // Persian clitic imperatives (درستش کن) bypassed redirect;
        // how-to questions about them stay Q&A.
        check(AgentModePolicy.AskBuildRedirect(
                  "Design a sales database") != null,
            "net0537d27 ask: design a database redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Set up a sales table") != null,
            "net0537d27 ask: set up a table redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Prepare a monthly report") != null,
            "net0537d27 ask: prepare a report redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Write a formula for totals") != null,
            "net0537d27 ask: write a formula redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این جدول را درستش کن") != null,
            "net0537d27 ask: fa clitic درستش کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این ردیف را حذفش کن") != null,
            "net0537d27 ask: fa clitic حذفش کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "How do I design a database?") == null,
            "net0537d27 ask guard: how to design stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "Explain how to set up a table") == null,
            "net0537d27 ask guard: explain set up stays Q&A");

        // G5 usage counts: scientific-notation and Persian-digit
        // strings are the same spend; fractional/negative forms
        // stay null.
        int? p, c;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":\"1.2e3\"," +
            "\"completion_tokens\":\"5e2\"}}"), out p, out c);
        check(p == 1200 && c == 500,
            "net0537d27 usage: scientific string counts read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":\"۱۰۰\"," +
            "\"completion_tokens\":\"٥٠\"}}"), out p, out c);
        check(p == 100 && c == 50,
            "net0537d27 usage: Persian/Arabic digit counts read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":\"1.2345e3\"," +
            "\"completion_tokens\":\"-5e2\"}}"), out p, out c);
        check(p == null && c == null,
            "net0537d27 usage guard: fractional/negative sci stays null");
    }
}
