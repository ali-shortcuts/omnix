using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Security;
using OMNIX.Core.Tools;

// Focus-2 provider hardening (v0.2): header/API-key CR-LF validation,
// transport-error redaction, IPv6 transition SSRF classification, Gemini
// typed-schema parity, native-tool fallback narrowing, empty Anthropic/
// Gemini text parts, mode-aware custom base URL. Pure components only;
// adapter wiring is covered by contract gates + real-Office proof.
public static class Focus2ProviderTests
{
    public static void Run(Action<bool, string> check)
    {
        // ---- Header / API-key validation ----
        string cleaned;
        check(ProviderProtocol.TryCleanApiKey("  sk-abc_123  ", out cleaned) &&
              cleaned == "sk-abc_123",
            "focus2: api key trimmed and accepted");
        check(ProviderProtocol.TryCleanApiKey("", out cleaned) && cleaned == null &&
              ProviderProtocol.TryCleanApiKey(null, out cleaned) && cleaned == null &&
              ProviderProtocol.TryCleanApiKey("   ", out cleaned) && cleaned == null,
            "focus2: empty api key means keyless, not invalid");
        check(!ProviderProtocol.TryCleanApiKey("sk-abc\r\nX-Injected: 1", out cleaned) &&
              cleaned == null,
            "focus2: api key with CR/LF header injection rejected");
        check(!ProviderProtocol.TryCleanApiKey("Bearer sk-abc", out cleaned),
            "focus2: pasted whole Authorization line rejected (space)");
        check(!ProviderProtocol.TryCleanApiKey("sk-abc\tdef", out cleaned) &&
              !ProviderProtocol.TryCleanApiKey("sk-کلید", out cleaned) &&
              !ProviderProtocol.TryCleanApiKey(new string('a', 8193), out cleaned),
            "focus2: api key tab/non-ASCII/overlong rejected");

        check(ProviderProtocol.IsValidExtraHeaderName("X-Title") &&
              ProviderProtocol.IsValidExtraHeaderName("HTTP-Referer"),
            "focus2: ordinary extra header names accepted");
        check(!ProviderProtocol.IsValidExtraHeaderName("Authorization") &&
              !ProviderProtocol.IsValidExtraHeaderName("x-api-key") &&
              !ProviderProtocol.IsValidExtraHeaderName("Host") &&
              !ProviderProtocol.IsValidExtraHeaderName("Content-Length") &&
              !ProviderProtocol.IsValidExtraHeaderName("Bad Name") &&
              !ProviderProtocol.IsValidExtraHeaderName("Bad:Name") &&
              !ProviderProtocol.IsValidExtraHeaderName("") &&
              !ProviderProtocol.IsValidExtraHeaderName(null),
            "focus2: auth/framing/malformed extra header names rejected");
        check(ProviderProtocol.IsValidHeaderValue("OMNIX") &&
              !ProviderProtocol.IsValidHeaderValue("a\r\nInjected: 1") &&
              !ProviderProtocol.IsValidHeaderValue("a\nb") &&
              !ProviderProtocol.IsValidHeaderValue("") &&
              !ProviderProtocol.IsValidHeaderValue(null),
            "focus2: header values reject CR/LF and empty");

        // ---- Transport-error redaction ----
        string transport = ProviderProtocol.TransportErrorDetails(
            "Custom\r\nInjected",
            new System.Net.Http.HttpRequestException("secret",
                new System.Net.Sockets.SocketException(
                    (int)System.Net.Sockets.SocketError.ConnectionRefused)));
        check(transport.IndexOf("category=transport_failure", StringComparison.Ordinal) >= 0 &&
              transport.IndexOf("exception=HttpRequestException", StringComparison.Ordinal) >= 0 &&
              transport.IndexOf("provider_response_body=REDACTED", StringComparison.Ordinal) >= 0 &&
              transport.IndexOf("\r", StringComparison.Ordinal) < 0 &&
              transport.IndexOf("\n", StringComparison.Ordinal) < 0,
            "focus2: transport details carry type only, label sanitized");
        check(ProviderProtocol.TransportErrorDetails(null, (Exception)null)
                .IndexOf("Provider=UnknownProvider", StringComparison.Ordinal) >= 0,
            "focus2: transport details default provider label");

        // ---- IPv6 transition SSRF classification ----
        // Metadata embedded in every transition form is blocked.
        check(EndpointPolicy.IsMetadataHost("64:ff9b::a9fe:a9fe") &&
              EndpointPolicy.IsMetadataHost("64:ff9b:1:a9fe:fe:a900::") &&
              EndpointPolicy.IsMetadataHost("2002:a9fe:a9fe::1") &&
              EndpointPolicy.IsMetadataHost("2001:0:a9fe:a9fe::1") &&
              EndpointPolicy.IsMetadataHost("::169.254.169.254") &&
              EndpointPolicy.IsMetadataHost("::ffff:0:a9fe:a9fe"),
            "focus2: metadata blocked in NAT64/6to4/Teredo/compatible/translated forms");
        // Teredo client address is XOR-obfuscated: 169.254.169.254 ^ FFFFFFFF
        // = 86.1.86.1, in the last 32 bits.
        check(EndpointPolicy.IsMetadataHost("2001:0:808:808::5601:5601"),
            "focus2: Teredo obfuscated client metadata blocked");
        check(EndpointPolicy.IsMetadataHost("ff02::1") &&
              EndpointPolicy.IsMetadataHost("224.0.0.1"),
            "focus2: multicast targets blocked");
        check(!EndpointPolicy.IsMetadataHost("64:ff9b::808:808") &&
              !EndpointPolicy.IsMetadataHost("2002:808:808::1") &&
              !EndpointPolicy.IsMetadataHost("::8.8.8.8"),
            "focus2: public embedded addresses not blocked");
        // Embedded private/loopback classifies PrivateLan, never Loopback
        // (traffic leaves via translator/relay) and never Public.
        check(EndpointPolicy.Classify("64:ff9b::c0a8:101") == EndpointClass.PrivateLan &&
              EndpointPolicy.Classify("64:ff9b::7f00:1") == EndpointClass.PrivateLan &&
              EndpointPolicy.Classify("2002:c0a8:101::1") == EndpointClass.PrivateLan &&
              EndpointPolicy.Classify("::192.168.1.1") == EndpointClass.PrivateLan &&
              EndpointPolicy.Classify("::ffff:0:c0a8:101") == EndpointClass.PrivateLan,
            "focus2: embedded private/loopback classifies PrivateLan");
        check(EndpointPolicy.Classify("64:ff9b::808:808") == EndpointClass.Public &&
              EndpointPolicy.Classify("::1") == EndpointClass.Loopback &&
              EndpointPolicy.Classify("::ffff:127.0.0.1") == EndpointClass.Loopback,
            "focus2: embedded public stays Public, real loopback stays Loopback");
        Uri uri; EndpointClass cls; EndpointError err;
        check(!EndpointPolicy.TryValidateCustomEndpoint(
                "https://[64:ff9b::a9fe:a9fe]/v1", out uri, out cls, out err) &&
              err == EndpointError.MetadataBlocked,
            "focus2: NAT64 metadata endpoint rejected at validation");
        check(!EndpointPolicy.TryValidateCustomEndpoint(
                "http://[64:ff9b::c0a8:101]/v1", out uri, out cls, out err) &&
              err == EndpointError.HttpsRequired &&
              EndpointPolicy.TryValidateCustomEndpoint(
                "https://[64:ff9b::c0a8:101]/v1", out uri, out cls, out err) &&
              cls == EndpointClass.PrivateLan,
            "focus2: NAT64 private endpoint is PrivateLan but HTTPS-only (translator)");

        // ---- Gemini typed-schema parity ----
        var whitelist = new HashSet<string>(ToolNames.AllWhitelisted);
        var gemini = ToolSchemas.BuildGeminiTools();
        check(gemini.Count == whitelist.Count &&
              whitelist.SetEquals(gemini.OfType<JObject>()
                  .Select(t => (string)t["name"]).ToList()),
            "focus2: one Gemini declaration per whitelisted tool, no wrapper");
        check(gemini.OfType<JObject>().All(t =>
                (string)t.SelectToken("parameters.type") == "OBJECT" &&
                t.SelectToken("parameters.properties") is JObject &&
                t.ToString().IndexOf("additionalProperties", StringComparison.Ordinal) < 0 &&
                t.ToString().IndexOf("args_json", StringComparison.Ordinal) < 0),
            "focus2: Gemini schemas use Gemini dialect, no wrapper args_json");
        var writeCell = gemini.OfType<JObject>().First(t =>
            (string)t["name"] == "write_to_cell");
        var valueAnyOf = writeCell.SelectToken("parameters.properties.value.anyOf") as JArray;
        check(valueAnyOf != null && valueAnyOf.Count == 3 &&
              (bool)writeCell.SelectToken("parameters.properties.value.nullable") &&
              writeCell.SelectToken("parameters.required").Values<string>()
                  .Contains("value"),
            "focus2: write_to_cell value keeps JSON types via anyOf+nullable");
        var table = gemini.OfType<JObject>().First(t =>
            (string)t["name"] == "create_data_table");
        check((string)table.SelectToken(
                "parameters.properties.headers.items.type") == "STRING" &&
              (string)table.SelectToken(
                "parameters.properties.rows.items.type") == "ARRAY" &&
              table.SelectToken("parameters.properties.rows.items.items.anyOf") is JArray,
            "focus2: create_data_table rows are arrays of any-typed cells");
        var format = gemini.OfType<JObject>().First(t =>
            (string)t["name"] == "format_range");
        check(format.SelectToken("parameters.properties.horizontalAlignment.enum")
                .Values<string>().Contains("center") &&
              (string)format.SelectToken("parameters.properties.fontSize.type") == "NUMBER" &&
              (string)format.SelectToken("parameters.properties.bold.type") == "BOOLEAN",
            "focus2: Gemini enums and scalar types match the catalog");
        // Same required sets as the OpenAI dialect for every tool.
        var openAi = ToolSchemas.BuildOpenAiTools();
        bool requiredParity = true;
        foreach (var tool in gemini.OfType<JObject>())
        {
            var twin = openAi.OfType<JObject>().First(t =>
                (string)t.SelectToken("function.name") == (string)tool["name"]);
            var g = tool.SelectToken("parameters.required");
            var o = twin.SelectToken("function.parameters.required");
            string gs = g == null ? "" : string.Join(",", g.Values<string>().OrderBy(x => x));
            string os = o == null ? "" : string.Join(",", o.Values<string>().OrderBy(x => x));
            if (gs != os) requiredParity = false;
        }
        check(requiredParity, "focus2: Gemini required args match OpenAI dialect");

        // ---- Native-tool fallback narrowing ----
        check(ProviderProtocol.LooksLikeNativeToolRejection(400,
                "{\"error\":{\"message\":\"tools are not supported for this model\"}}") &&
              ProviderProtocol.LooksLikeNativeToolRejection(422,
                "Unknown parameter: tools") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                "Invalid value for functionDeclarations[0].parameters schema") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                "parallel_tool_calls is not supported") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                "tool_choice: only 'auto' is allowed"),
            "focus2: tool-blaming 400/422 earns text-protocol fallback");
        check(!ProviderProtocol.LooksLikeNativeToolRejection(400,
                "{\"error\":{\"message\":\"model not found\"}}") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(400,
                "context length exceeded: 200000 tokens") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(422,
                "temperature must be between 0 and 2") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(400, "") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(400, null) &&
              !ProviderProtocol.LooksLikeNativeToolRejection(500,
                "tools are not supported") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(401,
                "invalid api key for tools"),
            "focus2: unrelated/non-400-422 errors never earn fallback resend");
        check(ProviderProtocol.IsNativeToolRejectionDetails(
                "Provider=X; HTTP=400; category=native_tools_unsupported; provider_response_body=REDACTED") &&
              !ProviderProtocol.IsNativeToolRejectionDetails(
                "Provider=X; HTTP=400; category=provider_http_error; provider_response_body=REDACTED") &&
              !ProviderProtocol.IsNativeToolRejectionDetails(
                "Provider=X; HTTP=422; category=request_rejected") &&
              !ProviderProtocol.IsNativeToolRejectionDetails(null),
            "focus2: fallback gate requires native_tools_unsupported category");
        // ---- Empty Anthropic/Gemini text parts ----
        check(ProviderProtocol.IsEmptyTurn("", false) &&
              ProviderProtocol.IsEmptyTurn("   ", false) &&
              ProviderProtocol.IsEmptyTurn(null, false) &&
              !ProviderProtocol.IsEmptyTurn("", true) &&
              !ProviderProtocol.IsEmptyTurn("hello", false),
            "focus2: empty turns dropped, image turns kept");

        // ---- Mode-aware custom base URL ----
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                "https://api.example.com", CustomApiMode.OpenAi) ==
              "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                "https://api.example.com", CustomApiMode.Anthropic) ==
              "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                "https://generativelanguage.googleapis.com", CustomApiMode.Gemini) ==
              "https://generativelanguage.googleapis.com/v1beta",
            "focus2: bare host gets dialect version segment");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                "https://api.example.com/v1/chat/completions", CustomApiMode.OpenAi) ==
              "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                "https://api.example.com/v1/messages", CustomApiMode.Anthropic) ==
              "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                "https://api.example.com/v1beta/models/gemini-x:generateContent",
                CustomApiMode.Gemini) ==
              "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                "https://api.example.com/v1beta/models", CustomApiMode.Gemini) ==
              "https://api.example.com/v1beta",
            "focus2: pasted dialect endpoint reduces to base");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                "https://api.example.com/v1/messages", CustomApiMode.OpenAi) ==
              "https://api.example.com/v1/messages" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                "https://api.example.com/v1/chat/completions", CustomApiMode.Anthropic) ==
              "https://api.example.com/v1/chat/completions" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                "https://api.example.com/v1/messages", CustomApiMode.Gemini) ==
              "https://api.example.com/v1/messages",
            "focus2: wrong-mode suffix is not silently stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                "https://proxy.example.com/team/v1/", CustomApiMode.OpenAi) ==
              "https://proxy.example.com/team/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                "http://localhost:11434", CustomApiMode.OpenAi) ==
              "http://localhost:11434/v1",
            "focus2: proxy path and loopback port preserved");
    }
}
