using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;

// Providers bug-hunt lane (2026-12-26 22:07): backlog --
// 3+ pre-existing embedded-classification failures
// (suffix classes shadowing money/credential subjects),
// {value} finish-reason/stream-tracker, Gemini bare
// content {value}, response.usage cache breakdown;
// fresh -- {value} delta/message/feedback containers,
// {value} usage under response/message.
public static class BughuntNet2207d26Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }
    private static int? E(string json)
    {
        return ProviderProtocol.EmbeddedErrorStatus(J(json));
    }

    public static void Run(Action<bool, string> check)
    {
        // G1 (backlog, pre-existing on base b321c7d):
        // generic suffix classes ran before the exact
        // verdicts and shadowed money/credential
        // subjects: wallet/credits/balance depleted and
        // credit/prepaid exhausted read 429 not 402,
        // api_key_disabled read 403 not 401. Subject
        // now beats suffix; other subjects keep the
        // suffix verdict.
        check(E("{\"error\":{\"code\":\"wallet_depleted\"}}") == 402 &&
              E("{\"error\":{\"code\":\"credits_depleted\"}}") == 402 &&
              E("{\"error\":{\"code\":\"balance_depleted\"}}") == 402 &&
              E("{\"error\":{\"code\":\"funds_depleted\"}}") == 402 &&
              E("{\"error\":{\"type\":\"credit_exhausted\"}}") == 402 &&
              E("{\"error\":{\"code\":\"prepaid_balance_exhausted\"}}") == 402 &&
              E("{\"error\":{\"code\":\"api_key_disabled\"}}") == 401 &&
              E("{\"error\":{\"code\":\"token_suspended\"}}") == 401 &&
              E("{\"error\":{\"code\":\"session_locked\"}}") == 401,
            "net2207d26 embedded: money/credential subject beats suffix");
        check(E("{\"error\":{\"code\":\"hourly_depleted\"}}") == 429 &&
              E("{\"error\":{\"code\":\"resource_exhausted\"}}") == 429 &&
              E("{\"error\":{\"code\":\"account_disabled\"}}") == 403 &&
              E("{\"error\":{\"code\":\"account_suspended\"}}") == 403 &&
              E("{\"error\":{\"code\":\"rate_limit_exceeded\"}}") == 429,
            "net2207d26 embedded: other subjects keep suffix (guard)");

        // G2 (backlog): {value} finish reason in the
        // stream tracker. The verdict was captured but
        // IsTerminalChunk read only bare strings, so a
        // clean EOF after it read as truncation; same
        // for {value} type message_stop/error, done,
        // and blockReason.
        JObject ignored;
        var wrapped = new ProviderStreamTracker();
        check(wrapped.Observe(
                  "{\"choices\":[{\"delta\":{\"content\":\"hi\"}," +
                  "\"finish_reason\":{\"value\":\"length\"}}]}",
                  out ignored) == ProviderStreamEvent.Terminal &&
              wrapped.IsComplete &&
              wrapped.FinishReason ==
                  ProviderProtocol.FinishLength,
            "net2207d26 tracker: {value} finish_reason terminal");
        var stop = new ProviderStreamTracker();
        var done = new ProviderStreamTracker();
        var err = new ProviderStreamTracker();
        var blocked = new ProviderStreamTracker();
        check(stop.Observe("{\"type\":{\"value\":\"message_stop\"}}",
                  out ignored) == ProviderStreamEvent.Terminal &&
              done.Observe("{\"done\":{\"value\":true}}",
                  out ignored) == ProviderStreamEvent.Terminal &&
              err.Observe("{\"type\":{\"value\":\"error\"}," +
                  "\"error\":{\"code\":429}}",
                  out ignored) == ProviderStreamEvent.Error &&
              err.LastErrorStatus == 429 &&
              blocked.Observe("{\"promptFeedback\":{\"blockReason\":" +
                  "{\"value\":\"SAFETY\"}}}",
                  out ignored) == ProviderStreamEvent.Terminal &&
              blocked.FinishReason ==
                  ProviderProtocol.FinishContentFilter,
            "net2207d26 tracker: {value} type/done/block read");
        var open = new ProviderStreamTracker();
        check(open.Observe(
                  "{\"choices\":[{\"delta\":{\"content\":\"a\"}," +
                  "\"finish_reason\":{\"value\":\"in_progress\"}}]}",
                  out ignored) == ProviderStreamEvent.Chunk &&
              !open.IsComplete &&
              new ProviderStreamTracker().Observe(
                  "{\"done\":\"true\"}", out ignored) ==
                  ProviderStreamEvent.Chunk,
            "net2207d26 tracker: placeholder/quoted done open (guard)");

        // G3 (backlog): Gemini bare content {value} and
        // sibling containers read as an empty turn.
        check(ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[{\"content\":" +
                  "{\"value\":\"hi\"}}]}")) == "hi" &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[{\"content\":{\"value\":" +
                  "{\"parts\":[{\"text\":\"yo\"}]}}}]}")) == "yo" &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":{\"value\":[{\"content\":" +
                  "{\"parts\":{\"value\":[{\"text\":\"hey\"}]}}}]}}")) ==
                  "hey" &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[{\"content\":{\"parts\":[" +
                  "{\"value\":{\"text\":\"part\"}}]}}]}")) == "part" &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"content\":{\"value\":\"root\"}}")) == "root",
            "net2207d26 gemini: bare content {value} read");
        check(ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[{\"content\":{\"parts\":[" +
                  "{\"text\":\"keep\",\"value\":\"drop\"}]}}]}")) ==
                  "keep" &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[{\"content\":" +
                  "{\"value\":42}}]}")) == "",
            "net2207d26 gemini: value beside text/numeric kept (guard)");

        // G4 (backlog): response.usage cache breakdown
        // (ephemeral split) and {value} cache_creation
        // reported cache creation as free; usage
        // {value} under response/message read zero.
        int? p, c;
        ProviderProtocol.ExtractUsage(J(
            "{\"response\":{\"usage\":{\"input_tokens\":10," +
            "\"cache_read_input_tokens\":100," +
            "\"cache_creation\":{\"ephemeral_5m_input_tokens\":30," +
            "\"ephemeral_1h_input_tokens\":20}," +
            "\"output_tokens\":5}}}"), out p, out c);
        check(p == 160 && c == 5,
            "net2207d26 usage: response cache breakdown read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"input_tokens\":10," +
            "\"cache_creation\":{\"value\":" +
            "{\"ephemeral_5m_input_tokens\":30}}," +
            "\"output_tokens\":5}}"), out p, out c);
        int? p2, c2;
        ProviderProtocol.ExtractUsage(J(
            "{\"message\":{\"usage\":{\"value\":" +
            "{\"input_tokens\":7,\"output_tokens\":3}}}}"),
            out p2, out c2);
        check(p == 40 && c == 5 && p2 == 7 && c2 == 3,
            "net2207d26 usage: {value} cache_creation/message read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":100," +
            "\"prompt_tokens_details\":{\"cached_tokens\":80}," +
            "\"completion_tokens\":5}}"), out p, out c);
        check(p == 100 && c == 5,
            "net2207d26 usage: cached subset not re-added (guard)");

        // G5 (fresh): finish verdict inside {value}
        // delta/message/promptFeedback containers was
        // invisible, so truncated/refused text passed
        // as complete.
        check(ProviderProtocol.ExtractFinishReason(J(
                  "{\"choices\":[{\"delta\":{\"value\":" +
                  "{\"finish_reason\":\"length\"}}}]}")) ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.ExtractFinishReason(J(
                  "{\"delta\":{\"value\":" +
                  "{\"stop_reason\":\"max_tokens\"}}}")) ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.ExtractFinishReason(J(
                  "{\"promptFeedback\":{\"value\":" +
                  "{\"blockReason\":\"SAFETY\"}}}")) ==
                  ProviderProtocol.FinishContentFilter,
            "net2207d26 finish: {value} delta/feedback read");
        check(ProviderProtocol.ExtractFinishReason(J(
                  "{\"choices\":[{\"delta\":{\"value\":" +
                  "{\"content\":\"hi\"}}}]}")) == null,
            "net2207d26 finish: content-only delta null (guard)");
    }
}
