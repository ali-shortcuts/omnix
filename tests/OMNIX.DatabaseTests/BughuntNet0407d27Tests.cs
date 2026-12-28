using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-27 04:07): fresh redaction of
// non-HTTP DSN credentials + credential/pass_word assignments,
// dict-of-models catalogs keyed by model id.
public static class BughuntNet0407d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 redaction: URL userinfo/query redaction only knew
        // http(s)/ws(s). A provider/database error echoing a DSN
        // (postgres/mongodb/amqp/redis connection string) kept
        // its password verbatim in local logs and previews.
        string pg = LogRedactor.Redact(
            "connect failed postgres://dbuser:" + "DbPass123@db.example.com:5432/app");
        check(!pg.Contains("DbPass123") &&
              pg.Contains("postgres://<redacted>@db.example.com"),
            "net0407d27 redact: postgres DSN password removed");
        string mongo = LogRedactor.Redact(
            "mongodb+srv://admin:" + "MongoPass9@cluster.example.net/db retry");
        check(!mongo.Contains("MongoPass9") &&
              mongo.Contains("mongodb+srv://<redacted>@"),
            "net0407d27 redact: mongodb+srv DSN password removed");
        string redis = LogRedactor.Redact(
            "redis://:" + "RedisPass7@127.0.0.1:6379/0 down");
        check(!redis.Contains("RedisPass7"),
            "net0407d27 redact: redis password-only userinfo removed");
        string amqp = LogRedactor.Redact(
            "amqp://guest:" + "AmqpPass5@mqhost/vhost?x=AmqpTok6");
        check(!amqp.Contains("AmqpPass5") &&
              !amqp.Contains("AmqpTok6"),
            "net0407d27 redact: amqp DSN password and query removed");
        string plain = LogRedactor.Redact(
            "GET https://api.example.com/v1/models ok");
        check(plain.Contains("https://api.example.com/v1/models"),
            "net0407d27 redact guard: plain https URL kept in local log");
        string prose = LogRedactor.Redact("ratio a://b is fine");
        check(prose.Contains("a://b"),
            "net0407d27 redact guard: one-letter scheme prose untouched");

        // G2 redaction: credential(s) and pass_word assignments
        // matched no secret-name pattern (preview redaction
        // learned pass_word last cycle, the log redactor did
        // not), so short values leaked verbatim.
        check(!LogRedactor.Redact("pass_word=Hunter2xyz")
                  .Contains("Hunter2xyz"),
            "net0407d27 redact: pass_word assignment removed");
        string credQuoted = LogRedactor.Redact(
            "{\"credentials\": \"CredValue99 with space\"}");
        check(!credQuoted.Contains("CredValue99") &&
              !credQuoted.Contains("with space"),
            "net0407d27 redact: quoted credentials value removed whole");
        check(!LogRedactor.Redact("credential: CredValue88")
                  .Contains("CredValue88"),
            "net0407d27 redact: credential assignment removed");
        check(LogRedactor.Redact("see the credentials-guide page")
                  .Contains("credentials-guide"),
            "net0407d27 redact guard: credentials-guide prose kept");
        check(LogRedactor.Redact("passwordless login enabled")
                  .Contains("passwordless"),
            "net0407d27 redact guard: passwordless prose kept");

        // G3 catalog: dict-of-models catalogs key entries by
        // model id with metadata-only values (no id/name inside);
        // reading only the values dropped every model.
        var dict = ProviderProtocol.ParseDataModels(J(
            "{\"data\":{\"gpt-x\":{\"context_length\":128000}," +
            "\"gpt-y\":{\"context_length\":8192}}}"));
        check(dict.Count == 2 && dict[0] == "gpt-x" &&
              dict[1] == "gpt-y",
            "net0407d27 catalog: dict-of-models keys are ids");
        var dictModels = ProviderProtocol.ParseDataModels(J(
            "{\"models\":{\"llama-z\":{\"owned_by\":\"meta\"}}}"));
        check(dictModels.Count == 1 && dictModels[0] == "llama-z",
            "net0407d27 catalog: single dict model key is id");
        var geminiDict = ProviderProtocol.ParseGeminiModels(J(
            "{\"models\":{\"models/gem-a\":{\"displayName\":\"A\"}," +
            "\"models/gem-b\":{\"displayName\":\"B\"}}}"));
        check(geminiDict.Count == 2 && geminiDict[0] == "gem-a" &&
              geminiDict[1] == "gem-b",
            "net0407d27 catalog: gemini dict keys are resource names");
        var meta = ProviderProtocol.ParseDataModels(J(
            "{\"data\":{\"object\":\"list\",\"total\":3}}"));
        check(meta.Count == 0,
            "net0407d27 catalog guard: scalar metadata map is no model");
        var paging = ProviderProtocol.ParseDataModels(J(
            "{\"data\":{\"pagination\":{\"next\":\"cursor1\"}}}"));
        check(paging.Count == 0,
            "net0407d27 catalog guard: pagination object is no model");
        var identityWins = ProviderProtocol.ParseDataModels(J(
            "{\"data\":{\"alias-key\":{\"id\":\"real-id\"}}}"));
        check(identityWins.Count == 1 &&
              identityWins[0] == "real-id",
            "net0407d27 catalog guard: entry id wins over dict key");
        // G4 catalog: nested envelope (data.models /
        // result.data) read as a dict-of-models whose array
        // values carry no identity, so Load Models emptied;
        // a dict string value is a display name, the key is
        // the callable id; Gemini string entries dropped.
        var nested = ProviderProtocol.ParseDataModels(J(
            "{\"data\":{\"models\":[{\"id\":\"gpt-x\"}],\"total\":1}}"));
        check(nested.Count == 1 && nested[0] == "gpt-x",
            "net0407d27 catalog: data.models envelope read");
        var nested2 = ProviderProtocol.ParseDataModels(J(
            "{\"result\":{\"data\":[{\"id\":\"gpt-y\"}]}}"));
        check(nested2.Count == 1 && nested2[0] == "gpt-y",
            "net0407d27 catalog: result.data envelope read");
        var display = ProviderProtocol.ParseDataModels(J(
            "{\"data\":{\"gpt-x\":\"GPT X\"}}"));
        check(display.Count == 1 && display[0] == "gpt-x",
            "net0407d27 catalog: dict key wins over display string");
        var geminiStrings = ProviderProtocol.ParseGeminiModels(J(
            "{\"models\":[\"models/gemini-x\",\"gemini-y\"]}"));
        check(geminiStrings.Count == 2 &&
              geminiStrings[0] == "gemini-x" &&
              geminiStrings[1] == "gemini-y",
            "net0407d27 catalog: gemini string entries read");

        // G5 error verdicts: *Exception type names not
        // enumerated fell through to null (generic error, no
        // 429 retry/cooldown); the bare form was known.
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"__type\":\"TooManyRequestsException\"}")) == 429,
            "net0407d27 verdict: TooManyRequestsException is 429");
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"type\":\"LimitExceededException\"}}")) == 429,
            "net0407d27 verdict: LimitExceededException is 429");
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"type\":\"ProvisionedThroughputExceededException\"}}")) == 429,
            "net0407d27 verdict: ProvisionedThroughputExceededException is 429");
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"type\":\"RequestThrottledException\"}}")) == 429,
            "net0407d27 verdict: RequestThrottledException is 429");
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"type\":\"ValidationException\"}}")) == 400,
            "net0407d27 verdict guard: ValidationException stays 400");
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"type\":\"AccessDeniedException\"}}")) == 403,
            "net0407d27 verdict guard: AccessDeniedException stays 403");

        // G6 embedded error under a data/result envelope was
        // invisible (empty catalog / generic empty_response,
        // retry wait dropped) although usage/finish readers
        // honour those wrappers.
        var wrapped = J(
            "{\"data\":{\"error\":{\"code\":429," +
            "\"retry_after\":10}}}");
        check(ProviderProtocol.EmbeddedErrorStatus(wrapped) == 429 &&
              ProviderProtocol.HasEmbeddedError(wrapped),
            "net0407d27 verdict: data.error envelope read");
        check(ProviderProtocol.EmbeddedRetryAfterSeconds(wrapped) == 10,
            "net0407d27 verdict: data.error retry-after read");
        var wrappedResult = J(
            "{\"result\":{\"error\":{\"code\":402}}}");
        check(ProviderProtocol.EmbeddedErrorStatus(wrappedResult) == 402,
            "net0407d27 verdict: result.error envelope read");
        var clean = J("{\"data\":{\"choices\":[{\"text\":\"hi\"}]}}");
        check(ProviderProtocol.EmbeddedErrorStatus(clean) == null &&
              !ProviderProtocol.HasEmbeddedError(clean),
            "net0407d27 verdict guard: clean data envelope no error");

        // G7 Ask guard: Persian imperatives joined by ZWNJ
        // instead of a space (ایجاد\u200cکن) matched no build
        // marker, so the build request was answered as Q&A
        // and the model attempted blocked tools.
        check(AgentModePolicy.AskBuildRedirect(
                  "یک جدول فروش ایجاد\u200cکن") != null,
            "net0407d27 ask: ZWNJ ایجاد\u200cکن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "ستون قیمت را اضافه\u200cکن") != null,
            "net0407d27 ask: ZWNJ اضافه\u200cکن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "ردیف‌های خالی را حذف\u200cکن") != null,
            "net0407d27 ask: ZWNJ حذف\u200cکن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "چطور یک جدول ایجاد\u200cکنم؟") == null,
            "net0407d27 ask guard: ZWNJ how-to question answered");
        check(AgentModePolicy.AskBuildRedirect(
                  "نمی\u200cخواهم جدول بسازی، مرتب‌سازی را توضیح بده") == null,
            "net0407d27 ask guard: ZWNJ negation answered");

    }
}