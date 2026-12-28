using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-27 06:07): fresh hunt --
// preview passcode/pin/hmac/jwt/connection-string names and
// passphrase/totp/master/ssh/authkey string markers, log
// passcode/pin/hmac/jwt/authkey, Ask sort/filter/merge/copy
// + fa مرتب/فیلتر/ادغام/کپی/پاک/بسازش, Anthropic string input
// and Gemini string args tool shapes.
public static class BughuntNet0607d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 preview names: passcode, pin (segment), hmac, jwt
        // (segment), connection_string and bare signing leaked;
        // shipping/pinned lookalikes must stay visible.
        var preview = J(
            "{\"passcode\":\"PassCode123\"," +
            "\"pin_code\":\"PinCode123\"," +
            "\"hmac\":\"HmacValue123\"," +
            "\"jwt\":\"JwtValue123\"," +
            "\"connection_string\":\"Server=db;User Id=sa\"," +
            "\"signing\":\"SignBare123\"," +
            "\"shipping\":\"Express\",\"pinned\":\"yes\"," +
            "\"sheet\":\"Sales\"}");
        LogRedactor.RedactPreviewSecrets(preview);
        string shown = preview.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!shown.Contains("PassCode123") &&
              !shown.Contains("PinCode123"),
            "net0607d27 preview: passcode/pin_code redacted");
        check(!shown.Contains("HmacValue123") &&
              !shown.Contains("JwtValue123"),
            "net0607d27 preview: hmac/jwt redacted");
        check(!shown.Contains("Server=db") &&
              !shown.Contains("SignBare123"),
            "net0607d27 preview: connection_string/signing redacted");
        check(shown.Contains("Express") && shown.Contains("yes") &&
              shown.Contains("Sales"),
            "net0607d27 preview guard: shipping/pinned stay visible");

        // G2 preview plain-string markers: passphrase=/totp=/
        // master_key=/ssh_key=/authkey=/verification_code=
        // inside a note string leaked (no marker matched).
        var note = J(
            "{\"note\":\"passphrase=NotePass123 totp=NoteTotp123 " +
            "master_key=NoteMast123 ssh_key=NoteSsh123 " +
            "authkey=NoteAuth123 " +
            "verification_code=NoteVerif123\"," +
            "\"plain\":\"meeting at noon\"}");
        LogRedactor.RedactPreviewSecrets(note);
        string noteShown = note.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!noteShown.Contains("NotePass123") &&
              !noteShown.Contains("NoteTotp123"),
            "net0607d27 preview string: passphrase/totp redacted");
        check(!noteShown.Contains("NoteMast123") &&
              !noteShown.Contains("NoteSsh123") &&
              !noteShown.Contains("NoteAuth123"),
            "net0607d27 preview string: master/ssh/authkey redacted");
        check(!noteShown.Contains("NoteVerif123"),
            "net0607d27 preview string: verification_code redacted");
        check(noteShown.Contains("meeting at noon"),
            "net0607d27 preview string guard: plain note stays");

        // G3 log redaction: passcode=/pin=/hmac=/jwt=/authkey=
        // assignments leaked; shipping=/pinned= prose stays.
        string log = LogRedactor.Redact(
            "passcode=PassLog123 pin=PinLog123 hmac=HmacLog123 " +
            "jwt=JwtLog123 authkey=AuthLog123 " +
            "shipping=Express pinned=yes author=Ali");
        check(!log.Contains("PassLog123") &&
              !log.Contains("PinLog123"),
            "net0607d27 log: passcode/pin redacted");
        check(!log.Contains("HmacLog123") &&
              !log.Contains("JwtLog123") &&
              !log.Contains("AuthLog123"),
            "net0607d27 log: hmac/jwt/authkey redacted");
        check(log.Contains("shipping=Express") &&
              log.Contains("pinned=yes") &&
              log.Contains("author=Ali"),
            "net0607d27 log guard: lookalike prose stays");

        // G4 Ask scope: sort/filter/merge/copy imperatives and
        // fa مرتب کن/فیلتر کن/ادغام کن/کپی کن/پاک کن/بسازش
        // bypassed redirect; how-to stays Q&A.
        check(AgentModePolicy.AskBuildRedirect(
                  "Sort the table by date") != null,
            "net0607d27 ask: sort the table redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Filter rows where amount is positive") != null,
            "net0607d27 ask: filter rows redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Merge cells A1 to C1") != null,
            "net0607d27 ask: merge cells redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Copy this sheet to a new workbook") != null,
            "net0607d27 ask: copy this sheet redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "جدول را مرتب کن") != null,
            "net0607d27 ask: fa مرتب کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "ردیف‌ها را فیلتر کن") != null,
            "net0607d27 ask: fa فیلتر کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این سلول‌ها را ادغام کن") != null,
            "net0607d27 ask: fa ادغام کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این شیت را کپی کن") != null,
            "net0607d27 ask: fa کپی کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این جدول را پاک کن") != null,
            "net0607d27 ask: fa پاک کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "دیتابیس فروش را بسازش") != null,
            "net0607d27 ask: fa بسازش redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "How do I sort a table?") == null,
            "net0607d27 ask guard: how to sort stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "Explain how filtering works") == null,
            "net0607d27 ask guard: explain filtering stays Q&A");

        // G5 tool shapes: Anthropic input as a JSON string and
        // Gemini functionCall args as a JSON string are the
        // same call; dropping them lost the arguments.
        var blocks = ProviderProtocol.ParseAnthropicToolCallParts(J(
            "{\"content\":[{\"type\":\"tool_use\",\"id\":\"t1\"," +
            "\"name\":\"gamma\",\"input\":\"{\\\"z\\\":3}\"}]}"));
        check(blocks.Count == 1 && blocks[0].Name == "gamma" &&
              blocks[0].Arguments != null &&
              blocks[0].Arguments.Contains("\"z\":3"),
            "net0607d27 anthropic: string input kept as arguments");
        var gem = ProviderProtocol.ParseGeminiFunctionCalls(J(
            "{\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"functionCall\":{\"name\":\"delta\"," +
            "\"args\":\"{\\\"w\\\":4}\"}}]}}]}"));
        check(gem.Count == 1 && gem[0].Key == "delta" &&
              gem[0].Value != null &&
              gem[0].Value.Contains("\"w\":4"),
            "net0607d27 gemini: string args kept as arguments");
        var gemObj = ProviderProtocol.ParseGeminiFunctionCalls(J(
            "{\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"functionCall\":{\"name\":\"delta\"," +
            "\"args\":{\"w\":4}}}]}}]}"));
        check(gemObj.Count == 1 && gemObj[0].Key == "delta" &&
              gemObj[0].Value.Contains("\"w\":4"),
            "net0607d27 gemini guard: object args still parsed");

        // G6 usage dialects: Ollama prompt_eval_count/eval_count
        // and Cohere-style tokens{input,output} are the same
        // spend; reading only OpenAI names reported zero.
        int? p, c;
        ProviderProtocol.ExtractUsage(J(
            "{\"prompt_eval_count\":120,\"eval_count\":45}"),
            out p, out c);
        check(p == 120 && c == 45,
            "net0607d27 usage: ollama eval counts read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"tokens\":{\"input\":80," +
            "\"output\":20}}}"), out p, out c);
        check(p == 80 && c == 20,
            "net0607d27 usage: cohere tokens input/output read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"input_tokens\":10," +
            "\"output_tokens\":5}}"), out p, out c);
        check(p == 10 && c == 5,
            "net0607d27 usage guard: anthropic input/output read");
    }
}
