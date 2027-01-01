using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Tools;

// Cycle9 TOOL: dialect/envelope gaps, silent wrong writes,
// NaN spellings and address parsing beyond cycle8.
internal static class Cycle9ToolTests
{
    private static JObject Args(ToolCall call)
    {
        return call == null ? null
            : JObject.Parse(call.ArgumentsJson ?? "{}");
    }

    private static bool Valid(ToolCall call)
    {
        string error;
        return call != null &&
            ToolSchemas.ValidateArguments(call.Name,
                call.ArgumentsJson, out error);
    }

    private static bool Parses(string text)
    {
        var call = ToolCallParser.Parse(text);
        return Valid(call) &&
            Args(call)["value"] != null &&
            (int)Args(call)["value"] == 5;
    }

    private static bool Strips(string text)
    {
        return ToolCallParser.StripProtocolMarkup(text) == "";
    }

    private static bool SchemaRejects(string name, string args)
    {
        string error;
        return !ToolSchemas.ValidateArguments(name, args,
            out error);
    }

    public static void Run(Action<bool, string> check)
    {
        string a =
            "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}";
        string aEsc = a.Replace("\"", "\\\"");
        string env = "{\"tool\":\"write_to_cell\",\"args\":" +
            a + "}";

        // --- provider envelopes beyond cycle8 ---
        foreach (string envelope in new[]
        {
            // OpenAI Responses API output array
            "{\"id\":\"resp_1\",\"output\":[{\"type\":" +
                "\"function_call\",\"call_id\":\"c1\",\"name\":" +
                "\"write_to_cell\",\"arguments\":\"" + aEsc +
                "\"}]}",
            "{\"type\":\"function_call\",\"call_id\":\"c1\"," +
                "\"name\":\"write_to_cell\",\"arguments\":\"" +
                aEsc + "\"}",
            // MCP tools/call
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":" +
                "\"tools/call\",\"params\":{\"name\":" +
                "\"write_to_cell\",\"arguments\":" + a + "}}",
            // JSON-RPC method = tool
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":" +
                "\"write_to_cell\",\"params\":" + a + "}",
            // Ollama chat
            "{\"model\":\"qwen\",\"message\":{\"role\":" +
                "\"assistant\",\"content\":\"\",\"tool_calls\":" +
                "[{\"function\":{\"name\":\"write_to_cell\"," +
                "\"arguments\":" + a + "}}]},\"done\":true}",
            // Anthropic message envelope
            "{\"id\":\"msg_1\",\"type\":\"message\",\"role\":" +
                "\"assistant\",\"content\":[{\"type\":\"text\"," +
                "\"text\":\"ok\"},{\"type\":\"tool_use\"," +
                "\"id\":\"x\",\"name\":\"write_to_cell\"," +
                "\"input\":" + a + "}],\"stop_reason\":" +
                "\"tool_use\"}",
            // Cohere v1 parameters
            "{\"tool_calls\":[{\"name\":\"write_to_cell\"," +
                "\"parameters\":" + a + "}]}",
            // HF generated_text string wrapper
            "{\"generated_text\":\"" +
                env.Replace("\"", "\\\"") + "\"}"
        })
            check(Parses(envelope) && Strips(envelope),
                "cycle9 provider envelope: " +
                envelope.Substring(0, Math.Min(30,
                    envelope.Length)));

        // --- special-token / template dialects ---
        foreach (string wrapped in new[]
        {
            // Llama-3 header tokens
            "<|begin_of_text|><|start_header_id|>assistant" +
                "<|end_header_id|>\n\n" + env + "<|eot_id|>",
            // DeepSeek sentence tokens
            "<\uFF5Cbegin\u2581of\u2581sentence\uFF5C>" + env +
                "<\uFF5Cend\u2581of\u2581sentence\uFF5C>",
            // Llama-4 python tokens
            "<|python_start|>" + env + "<|python_end|>",
            // InternLM plugin
            "<|action_start|><|plugin|>\n{\"name\":" +
                "\"write_to_cell\",\"parameters\":" + a +
                "}<|action_end|>",
            // Phi/Granite tool_call array
            "<|tool_call|>[{\"name\":\"write_to_cell\"," +
                "\"arguments\":" + a + "}]<|/tool_call|>",
            // Granite function_call block
            "<function_call>{\"name\":\"write_to_cell\"," +
                "\"arguments\":" + a + "}</function_call>",
            // Mistral instruction wrapper
            "[INST]" + env + "[/INST]",
            // SSE with event line
            "event: tool_call\ndata: " + env + "\n\n",
            // Functionary: bare name line + fenced args
            "write_to_cell\n```json\n" + a + "\n```",
            // bare name line + bare args object
            "write_to_cell\n" + a
        })
            check(Parses(wrapped) && Strips(wrapped),
                "cycle9 template dialect: " +
                wrapped.Substring(0, Math.Min(30,
                    wrapped.Length)));

        // Real Harmony: channel before recipient.
        string harmony =
            "<|start|>assistant<|channel|>commentary " +
            "to=functions.write_to_cell <|constrain|>json" +
            "<|message|>" + a + "<|call|>";
        check(Parses(harmony) && Strips(harmony),
            "cycle9 harmony channel-first parses+strips");

        // --- XML respellings ---
        foreach (string xml in new[]
        {
            "<function_calls><invoke name=\"write_to_cell\">" +
                "<parameter name=\"sheet\" type=\"string\">S" +
                "</parameter><parameter name=\"address\" " +
                "type=\"string\">A1</parameter>" +
                "<parameter name=\"value\" type=\"number\">5" +
                "</parameter></invoke></function_calls>",
            "<tool_call name=\"write_to_cell\">" +
                "<param name=\"sheet\">S</param>" +
                "<param name=\"address\">A1</param>" +
                "<param name=\"value\">5</param></tool_call>",
            "<tool_call name=\"write_to_cell\">" +
                "<argument name=\"sheet\">S</argument>" +
                "<argument name=\"address\">A1</argument>" +
                "<argument name=\"value\">5</argument>" +
                "</tool_call>",
            "<tool_call name=\"write_to_cell\">" +
                "<arg name=\"sheet\" value=\"S\"/>" +
                "<arg name=\"address\" value=\"A1\"/>" +
                "<arg name=\"value\" value=\"5\"/>" +
                "</tool_call>",
            "<tool_call name=\"write_to_cell\">" +
                "<sheet type=\"string\">S</sheet>" +
                "<address type=\"string\">A1</address>" +
                "<value type=\"number\">5</value></tool_call>",
            "<toolcall>" + env + "</toolcall>",
            "<tool-call>" + env + "</tool-call>",
            "<call name=\"write_to_cell\">" + a + "</call>",
            "<tool_call name=\"write_to_cell\">" +
                "<parameter name=\"sheet\" value=\"S\"/>" +
                "<parameter name=\"address\" value=\"A1\"/>" +
                "<parameter name=\"value\" value=\"5\"/>" +
                "</tool_call>"
        })
            check(Parses(xml) && Strips(xml),
                "cycle9 xml respelling: " +
                xml.Substring(0, Math.Min(30, xml.Length)));

        // --- JSON5 / JSONC ---
        foreach (string json5 in new[]
        {
            "{tool:'write_to_cell',args:{sheet:'S'," +
                "address:'A1',value:5,}}",
            "{\"tool\":\"write_to_cell\",// write it\n" +
                "\"args\":" + a + "}",
            "{\"tool\":\"write_to_cell\",/* args */" +
                "\"args\":" + a + "}"
        })
            check(Parses(json5) && Strips(json5),
                "cycle9 json5/jsonc: " +
                json5.Substring(0, Math.Min(30,
                    json5.Length)));

        // --- function-style respellings ---
        foreach (string fn in new[]
        {
            "write_to_cell(sheet=\"S\", address=\"A1\", " +
                "value=5) # write the cell",
            "write_to_cell(sheet=\"S\", address=\"A1\", " +
                "value=1_000)",
            "write_to_cell(sheet=S, address=A1, value=5)",
            "write_to_cell(*[\"S\", \"A1\", 5])",
            "write__to__cell(sheet=\"S\", address=\"A1\", " +
                "value=5)",
            "write.to.cell(sheet=\"S\", address=\"A1\", " +
                "value=5)",
            "{\"tool\":\"write_to_cell_tool\",\"args\":" +
                a + "}"
        })
        {
            var call = ToolCallParser.Parse(fn);
            check(Valid(call) &&
                  (fn.IndexOf("1_000", StringComparison
                        .Ordinal) >= 0
                      ? (int)Args(call)["value"] == 1000
                      : (int)Args(call)["value"] == 5),
                "cycle9 function respelling: " +
                fn.Substring(0, Math.Min(30, fn.Length)) +
                " got " + (call == null ? "null"
                    : call.Name + " " + call.ArgumentsJson));
        }

        // --- echoed results: prose/wrapper/sibling forms ---
        foreach (string echo in new[]
        {
            "Done. {\"type\":\"tool_result\",\"content\":" +
                env + "}",
            "Done:\n```json\n{\"type\":\"tool_result\"," +
                "\"content\":" + env + "}\n```",
            "{\"result\":" + env + "}",
            "{\"tool_result\":" + env + "}",
            "{\"response\":" + env + "}",
            "Tool result " + env,
            "<result>" + env + "</result>",
            // valid call with an echo sibling part
            "{\"candidates\":[{\"content\":{\"parts\":[" +
                "{\"functionCall\":{\"name\":\"write_to_cell\"," +
                "\"args\":" + a + "}},{\"functionResponse\":" +
                "{\"name\":\"write_to_cell\",\"response\":" +
                a + "}}]}}]}",
            "{\"content\":[{\"type\":\"tool_use\",\"name\":" +
                "\"write_to_cell\",\"input\":" + a +
                "},{\"type\":\"tool_result\",\"content\":" +
                env + "}]}"
        })
            check(ToolCallParser.Parse(echo) == null,
                "cycle9 echoed result never re-executes: " +
                echo.Substring(0, Math.Min(30, echo.Length)) +
                " got " + (ToolCallParser.Parse(echo) == null
                    ? "null"
                    : ToolCallParser.Parse(echo).Name));

        // --- NaN / non-finite spellings ---
        foreach (string bad in new[]
        {
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":" +
                "\"S\",\"address\":\"A1\",\"value\":nan}}",
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":" +
                "\"S\",\"address\":\"A1\",\"value\":inf}}",
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":" +
                "\"S\",\"address\":\"A1\",\"value\":+Infinity}}",
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":" +
                "\"S\",\"address\":\"A1\",\"value\":-nan}}",
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":" +
                "\"S\",\"address\":\"A1\",\"value\":1e999}}"
        })
        {
            var call = ToolCallParser.Parse(bad);
            check(!Valid(call) && Strips(bad),
                "cycle9 non-finite never valid/leaks: " +
                bad.Substring(bad.Length - 24) + " got " +
                (call == null ? "null"
                    : call.Name + " " + call.ArgumentsJson) +
                " strip=[" +
                ToolCallParser.StripProtocolMarkup(bad) + "]");
        }
        check(SchemaRejects("write_to_cell",
                "{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"value\":1e999}") &&
              SchemaRejects("format_range",
                "{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"fontSize\":1e999}") &&
              SchemaRejects("create_data_table",
                "{\"sheet\":\"S\",\"headers\":[\"A\"]," +
                "\"rows\":[[1e999]]}"),
            "cycle9 overflow float schema-rejected everywhere");

        // --- silent wrong writes: schema must reject ---
        check(SchemaRejects("write_to_cell",
                "{\"sheet\":\"S\",\"address\":\"A1:B2\"," +
                "\"value\":5}"),
            "cycle9 write range address rejected");
        check(SchemaRejects("write_to_cell",
                "{\"sheet\":\"S\",\"address\":\"Other!A1\"," +
                "\"value\":5}"),
            "cycle9 write other-sheet address rejected");
        check(SchemaRejects("write_to_cell",
                "{\"sheet\":\"S\",\"address\":\"hello\"," +
                "\"value\":5}"),
            "cycle9 write invalid address rejected");
        check(SchemaRejects("format_range",
                "{\"sheet\":\"S\",\"address\":\"hello\"}"),
            "cycle9 format invalid address rejected");
        check(SchemaRejects("write_to_cell",
                "{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"value\":{\"formula\":\"=SUM(A1:A2)\"}}") &&
              SchemaRejects("write_to_cell",
                "{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"value\":[1,2]}"),
            "cycle9 write object/array value rejected");
        check(SchemaRejects("insert_formula",
                "{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"formula\":\"SUM(A1:A2)\"}"),
            "cycle9 formula without = rejected");
        check(SchemaRejects("create_data_table",
                "{\"sheet\":\"Bad/Name\",\"headers\":[\"A\"]}"),
            "cycle9 invalid sheet name rejected");
        check(SchemaRejects("write_to_cell",
                "{\"sheet\":\"S\",\"sheet\":\"Other\"," +
                "\"address\":\"A1\",\"value\":5}"),
            "cycle9 duplicate arg key rejected");

        // --- arg respellings / canonicalization ---
        var boolCall = ToolCallParser.Parse(
            "{\"tool\":\"format_range\",\"args\":{\"sheet\":" +
            "\"S\",\"address\":\"A1\",\"bold\":\"1\"," +
            "\"horizontalAlignment\":\"centre\"," +
            "\"border\":\"solid\"}}");
        check(Valid(boolCall) &&
              (bool)Args(boolCall)["bold"] &&
              (string)Args(boolCall)["horizontalAlignment"] ==
                  "center" &&
              (string)Args(boolCall)["border"] == "thin",
            "cycle9 bool/enum respellings canonicalized got " +
            (boolCall == null ? "null"
                : boolCall.ArgumentsJson));
        var padded = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":" +
            "\" S \",\"address\":\"\uFF21\uFF11\"," +
            "\"value\":5}}");
        check(Valid(padded) &&
              (string)Args(padded)["sheet"] == "S" &&
              (string)Args(padded)["address"] == "A1",
            "cycle9 padded sheet/fullwidth address got " +
            (padded == null ? "null" : padded.ArgumentsJson));
        foreach (string argsJson in new[]
        {
            "{\"sheet\":\"S\",\"target\":\"A1\",\"value\":5}",
            "{\"sheet\":\"S\",\"location\":\"A1\"," +
                "\"value\":5}",
            "{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"content\":5}"
        })
        {
            var call = ToolCallParser.Parse(
                "{\"tool\":\"write_to_cell\",\"args\":" +
                argsJson + "}");
            check(Valid(call) &&
                  (int)Args(call)["value"] == 5 &&
                  (string)Args(call)["address"] == "A1",
                "cycle9 arg alias: " + argsJson + " got " +
                (call == null ? "null" : call.ArgumentsJson));
        }

        // --- address parsing: read forms ---
        foreach (string address in new[]
        {
            "A1-B2", "A1..B2", "A1.B2", "A", "2"
        })
        {
            var call = ToolCallParser.Parse(
                "{\"tool\":\"read_range\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"" +
                address.Replace("\"", "\\\"") + "\"}}");
            check(call != null && Valid(call) &&
                  Args(call)["row"] != null,
                "cycle9 read address form: " + address +
                " got " + (call == null ? "null"
                    : call.ArgumentsJson));
        }
        // A1..B2 is the A1:B2 range, never sheet "A1." B2.
        var dotRange = ToolCallParser.Parse(
            "{\"tool\":\"read_range\",\"args\":{\"sheet\":" +
            "\"S\",\"address\":\"A1..B2\"}}");
        check(Valid(dotRange) &&
              (int)Args(dotRange)["row"] == 1 &&
              (int)Args(dotRange)["rows"] == 2 &&
              (int)Args(dotRange)["columns"] == 2 &&
              (string)Args(dotRange)["sheet"] == "S",
            "cycle9 A1..B2 exact range got " +
            (dotRange == null ? "null"
                : dotRange.ArgumentsJson));
        // Double-quoted sheet prefix matching the sheet prop.
        var quotedSheet = ToolCallParser.Parse(
            "{\"tool\":\"read_range\",\"args\":{\"sheet\":" +
            "\"My Sheet\",\"address\":\"\\\"My Sheet\\\"!" +
            "A1:B2\"}}");
        check(Valid(quotedSheet) &&
              (int)Args(quotedSheet)["rows"] == 2,
            "cycle9 double-quoted sheet prefix got " +
            (quotedSheet == null ? "null"
                : quotedSheet.ArgumentsJson));
        // Conflicting sheet prop vs address prefix and
        // conflicting address aliases never silently pick
        // one target.
        check(!Valid(ToolCallParser.Parse(
                "{\"tool\":\"read_range\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"Other!A1\"}}")) &&
              !Valid(ToolCallParser.Parse(
                "{\"tool\":\"read_range\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"range\":\"B2\"}}")) &&
              SchemaRejects("write_to_cell",
                "{\"sheet\":\"S\",\"sheetName\":\"Other\"," +
                "\"address\":\"A1\",\"value\":5}"),
            "cycle9 conflicting sheet/alias rejected");
        // Duplicate envelope keys never last-wins execute.
        check(!Valid(ToolCallParser.Parse(
                "{\"tool\":\"read_selection\",\"tool\":" +
                "\"write_to_cell\",\"args\":{\"sheet\":\"S\"," +
                "\"address\":\"A1\",\"value\":5}}")),
            "cycle9 duplicate envelope key rejected");

        // --- strip leaks ---
        check(Strips("```tool\n{\"tool\":\"bogus_tool\"," +
                "\"args\":{}}\n```"),
            "cycle9 strip unknown in tool fence");
        check(Strips("<toolcall>{\"tool\":\"bogus_tool\"," +
                "\"args\":{}}</toolcall>"),
            "cycle9 strip unknown toolcall tag");
        check(ToolCallParser.StripProtocolMarkup(
                "<think>reasoning</think>سلام") == "سلام",
            "cycle9 think block stripped, prose kept");
        check(Strips("data: [DONE]"),
            "cycle9 strip lone SSE done");
        check(Strips("write_to_cell(sheet=\"S\", " +
                "address=\"A1\", value=5"),
            "cycle9 strip truncated function call");
        check(Strips("<write_to_cell sheet=\"S\" " +
                "address=\"A1\" value=\"5\""),
            "cycle9 strip truncated named tag");

        // Coercions: numeric sheet/header, pt font size,
        // formula carried in value.
        var coerced = ToolCallParser.Parse(
            "{\"tool\":\"create_data_table\",\"args\":{" +
            "\"sheet\":123,\"headers\":[2024,\"Name\"]," +
            "\"rows\":[[5,\"x\"]]}}");
        check(Valid(coerced) &&
              (string)Args(coerced)["sheet"] == "123" &&
              (string)Args(coerced)["headers"][0] == "2024",
            "cycle9 numeric sheet/header coerced got " +
            (coerced == null ? "null" : coerced.ArgumentsJson));
        var ptCall = ToolCallParser.Parse(
            "{\"tool\":\"format_range\",\"args\":{\"sheet\":" +
            "\"S\",\"address\":\"A1\",\"fontSize\":\"12pt\"}}");
        check(Valid(ptCall) &&
              (double)Args(ptCall)["fontSize"] == 12,
            "cycle9 fontSize pt coerced got " +
            (ptCall == null ? "null" : ptCall.ArgumentsJson));
        var formulaCall = ToolCallParser.Parse(
            "{\"tool\":\"insert_formula\",\"args\":{" +
            "\"sheet\":\"S\",\"address\":\"A1\"," +
            "\"value\":\"=SUM(B1:B2)\"}}");
        check(Valid(formulaCall) &&
              (string)Args(formulaCall)["formula"] ==
                  "=SUM(B1:B2)",
            "cycle9 formula in value alias got " +
            (formulaCall == null ? "null"
                : formulaCall.ArgumentsJson));
        // Echo object embedded in prose strips, prose kept.
        check(ToolCallParser.StripProtocolMarkup(
                "Done. {\"type\":\"tool_result\",\"content\":" +
                env + "}") == "Done.",
            "cycle9 prose echo object stripped");
        // Bare non-finite identifier in function style is
        // malformed, never a literal string write.
        check(!Valid(ToolCallParser.Parse(
                "write_to_cell(sheet=\"S\", address=\"A1\", " +
                "value=nan)")),
            "cycle9 function value=nan never valid");

        // Guards: respellings never widen the surface.
        check(ToolCallParser.Parse(
                "{\"tool\":\"bogus_tool_tool\",\"args\":{}}") ==
                  null ||
              !Valid(ToolCallParser.Parse(
                "{\"tool\":\"bogus_tool_tool\",\"args\":{}}")),
            "cycle9 _tool suffix unknown stays unknown");
        check(ToolCallParser.StripProtocolMarkup(
                "The result is 5.") == "The result is 5." &&
              ToolCallParser.StripProtocolMarkup(
                  "{\"result\":5}") == "{\"result\":5}",
            "cycle9 ordinary result prose/JSON kept");
    }
}
