using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Tools;

// Cycle8 TOOL: malformed tool-call dialects / envelope
// respellings / echo guards not covered by cycle2-7.
internal static class Cycle8ToolTests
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
            (int)Args(call)["value"] == 5;
    }

    private static bool Strips(string text)
    {
        return ToolCallParser.StripProtocolMarkup(text) == "";
    }

    public static void Run(Action<bool, string> check)
    {
        string a =
            "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}";
        string env = "{\"tool\":\"write_to_cell\",\"args\":" +
            a + "}";

        // --- chat-template wrappers around a call ---
        foreach (string wrapped in new[]
        {
            "<|im_start|>assistant\n" + env + "<|im_end|>",
            "<|begin_of_text|>" + env + "<|end_of_text|>",
            "<start_of_turn>model\n" + env + "<end_of_turn>",
            "<|assistant|>" + env + "<|end|>",
            "<｜Assistant｜>" + env,
            "<|START_OF_TURN_TOKEN|><|CHATBOT_TOKEN|>" + env,
            "data: " + env,
            "data:" + env + "\n\ndata: [DONE]"
        })
            check(Parses(wrapped) && Strips(wrapped),
                "cycle8 chat-template wrapper: " +
                wrapped.Substring(0, Math.Min(24,
                    wrapped.Length)));

        // --- provider response envelopes, other vendors ---
        foreach (string envelope in new[]
        {
            // Gemini generateContent echo
            "{\"candidates\":[{\"content\":{\"role\":\"model\"," +
                "\"parts\":[{\"functionCall\":{\"name\":" +
                "\"write_to_cell\",\"args\":" + a + "}}]}}]}",
            // Bedrock Converse echo
            "{\"output\":{\"message\":{\"role\":\"assistant\"," +
                "\"content\":[{\"toolUse\":{\"toolUseId\":\"x\"," +
                "\"name\":\"write_to_cell\",\"input\":" + a +
                "}}]}}}",
            // Anthropic content-block array echo
            "[{\"type\":\"tool_use\",\"id\":\"x\",\"name\":" +
                "\"write_to_cell\",\"input\":" + a + "}]",
            // OpenAI streaming delta echo
            "{\"choices\":[{\"delta\":{\"tool_calls\":[{" +
                "\"function\":{\"name\":\"write_to_cell\"," +
                "\"arguments\":" + a + "}}]}}]}",
            "{\"delta\":{\"tool_calls\":[{\"function\":{" +
                "\"name\":\"write_to_cell\",\"arguments\":" +
                a + "}}]}}",
            // Cohere v2 content echo
            "{\"message\":{\"role\":\"assistant\",\"tool_calls\":" +
                "[{\"id\":\"x\",\"type\":\"function\",\"function\":" +
                "{\"name\":\"write_to_cell\",\"arguments\":\"" +
                a.Replace("\"", "\\\"") + "\"}}]}}"
        })
            check(Parses(envelope) && Strips(envelope),
                "cycle8 provider envelope: " +
                envelope.Substring(0, 24));

        // --- envelope key respellings ---
        foreach (string envelope in new[]
        {
            "{\"function_name\":\"write_to_cell\"," +
                "\"function_args\":" + a + "}",
            "{\"tool\":\"write_to_cell\",\"args_json\":\"" +
                a.Replace("\"", "\\\"") + "\"}",
            "{\"tool\":\"write_to_cell\",\"arguments_json\":\"" +
                a.Replace("\"", "\\\"") + "\"}",
            "{\"tool\":\"write_to_cell\",\"tool_arguments\":" +
                a + "}",
            "{\"tool\":\"write_to_cell\",\"input_json\":\"" +
                a.Replace("\"", "\\\"") + "\"}",
            "{\"tool\":\"write_to_cell\",\"data\":" + a + "}",
            "{\"tool\":\"write_to_cell\",\"body\":" + a + "}",
            "{\"tool\":\"write_to_cell\",\"request\":" + a + "}",
            "{\"tool\":\"`write_to_cell`\",\"args\":" + a + "}",
            "{\"tool\":\"\\\"write_to_cell\\\"\",\"args\":" +
                a + "}",
            "{\"tool\":\"write_to_cell_v2\",\"args\":" + a + "}"
        })
            check(Parses(envelope) && Strips(envelope),
                "cycle8 envelope respelling: " +
                envelope.Substring(0, 30));
        check(ToolCallParser.Parse(
                "{\"tool\":\"write_to_cell\",\"data\":" +
                "{\"unrelated\":1}}") == null ||
              !Valid(ToolCallParser.Parse(
                "{\"tool\":\"write_to_cell\",\"data\":" +
                "{\"unrelated\":1}}")),
            "cycle8 data wrapper still schema-gated");

        // --- name-line / CDATA / parameter-attr XML ---
        foreach (string xml in new[]
        {
            "<tool_call>write_to_cell\n" + a + "</tool_call>",
            "<tool_call>write_to_cell(" + a + ")</tool_call>",
            "<tool_call><![CDATA[" + env + "]]></tool_call>",
            "<tool_call name=\"write_to_cell\">" +
                "<parameter name=\"sheet\">S</parameter>" +
                "<parameter name=\"address\">A1</parameter>" +
                "<parameter name=\"value\">5</parameter>" +
                "</tool_call>",
            "<function_call name=\"write_to_cell\">" + a +
                "</function_call>",
            "<tool name=\"write_to_cell\">" +
                "<parameter name=\"sheet\">S</parameter>" +
                "<parameter name=\"address\">A1</parameter>" +
                "<parameter name=\"value\">5</parameter></tool>"
        })
            check(Parses(xml) && Strips(xml),
                "cycle8 xml dialect: " +
                xml.Substring(0, Math.Min(30, xml.Length)));

        // --- function-style respellings ---
        foreach (string fn in new[]
        {
            "functions.write_to_cell(sheet=\"S\", " +
                "address=\"A1\", value=5)",
            "tools.write_to_cell(sheet=\"S\", address=\"A1\", " +
                "value=5)",
            "omnix.write_to_cell(sheet=\"S\", address=\"A1\", " +
                "value=5)",
            "write_to_cell(sheet: \"S\", address: \"A1\", " +
                "value: 5)",
            "write_to_cell(sheet=\"S\"; address=\"A1\"; " +
                "value=5)",
            "write_to_cell(sheet=\u201CS\u201D, " +
                "address=\u201CA1\u201D, value=5)",
            "```python\nwrite_to_cell(sheet=\"S\", " +
                "address=\"A1\", value=5)\n```",
            "```tool\n" + env + "\n```",
            "```function\n" + env + "\n```"
        })
            check(Parses(fn),
                "cycle8 function respelling: " +
                fn.Substring(0, Math.Min(30, fn.Length)));

        // --- Harmony without functions. prefix ---
        string harmony = "to=write_to_cell<|channel|>" +
            "commentary<|message|>" + a + "<|call|>";
        check(Parses(harmony) && Strips(harmony),
            "cycle8 harmony bare recipient parses+strips");

        // --- echoed results: other vendors / prose prefix ---
        foreach (string echo in new[]
        {
            "[TOOL_RESULTS]{\"name\":\"write_to_cell\"," +
                "\"content\":" + a + "}[/TOOL_RESULTS]",
            "{\"type\":\"function_call_output\",\"output\":\"" +
                env.Replace("\"", "\\\"") + "\"}",
            "{\"type\":\"tool_output\",\"content\":" + a + "}",
            "<tool_output>" + env + "</tool_output>",
            "Function result: " + env,
            "Here is the tool output: " + env,
            "Thought: done\nObservation: " + env,
            "نتیجه ابزار: " + env,
            "{\"candidates\":[{\"content\":{\"parts\":[{" +
                "\"functionResponse\":{\"name\":\"write_to_cell\"," +
                "\"response\":" + a + "}}]}}]}"
        })
            check(ToolCallParser.Parse(echo) == null,
                "cycle8 echoed result never re-executes: " +
                echo.Substring(0, Math.Min(26, echo.Length)));

        // --- address respellings: absolute / whole column ---
        foreach (string[] row in new[]
        {
            new[] { "$A$1:$B$2", "2" },
            new[] { "S!$A$1:$B$2", "2" },
            new[] { "A:B", "2" },
            new[] { "1:2", "2" }
        })
        {
            var call = ToolCallParser.Parse(
                "{\"tool\":\"read_range\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"" + row[0] +
                "\"}}");
            check(call != null && Valid(call) &&
                  (int)Args(call)["rows"] >= 1 &&
                  ((int)Args(call)["columns"] == 2 ||
                   (int)Args(call)["rows"] == 2),
                "cycle8 address respelling: " + row[0] +
                " got " + (call == null ? "null"
                    : call.ArgumentsJson));
        }

        // --- arg key / value respellings ---
        foreach (string argsJson in new[]
        {
            "{\"worksheet_name\":\"S\",\"cell_ref\":\"A1\"," +
                "\"new_value\":5}",
            "{\"tab\":\"S\",\"target_cell\":\"A1\",\"val\":5}",
            "{\"sheet\":\"S\",\"address\":\"A۱\"," +
                "\"value\":5}"
        })
        {
            var call = ToolCallParser.Parse(
                "{\"tool\":\"write_to_cell\",\"args\":" +
                argsJson + "}");
            check(Valid(call) &&
                  Args(call)["value"].ToString() == "5" &&
                  (string)Args(call)["sheet"] == "S",
                "cycle8 arg respelling: " + argsJson +
                " got " + (call == null ? "null"
                    : call.ArgumentsJson));
        }
        // Dari digit as a bare JSON number token.
        var dariNum = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":" +
            "\"S\",\"address\":\"A1\",\"value\":۵}}");
        check(Valid(dariNum) &&
              (int)Args(dariNum)["value"] == 5,
            "cycle8 bare Dari digit number repaired");

        // Quoted Dari digit stays literal text (only a bare
        // digit token is a number).
        var literal = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{" +
            "\"sheet\":\"S\",\"address\":\"A1\"," +
            "\"value\":\"۵\"}}");
        check(literal != null &&
              (string)Args(literal)["value"] == "۵",
            "cycle8 quoted Dari digit stays literal");
        // Guards: wrapper/alias respellings never widen the
        // surface or steal a real prop.
        check(ToolCallParser.Parse(
                "<|im_start|>assistant\n{\"tool\":" +
                "\"bogus_tool\",\"args\":{}}<|im_end|>") == null &&
              ToolCallParser.StripProtocolMarkup(
                  "data: hello world") == "data: hello world" &&
              ToolCallParser.StripProtocolMarkup(
                  "<|im_start|>assistant\nسلام<|im_end|>") ==
                  "سلام",
            "cycle8 wrapper guards: unknown/prose kept");
        var slide = ToolCallParser.Parse(
            "{\"tool\":\"insert_slide\",\"title\":\"T\"," +
            "\"body\":\"متن\"}");
        check(Valid(slide) &&
              (string)Args(slide)["body"] == "متن",
            "cycle8 flattened string body not unwrapped");
        var tabCall = ToolCallParser.NormalizeCall(
            new ToolCall
            {
                Name = "show_office_tool",
                ArgumentsJson = "{\"tab\":\"Data\"}"
            });
        check(Valid(tabCall) &&
              (string)Args(tabCall)["tab"] == "Data",
            "cycle8 real tab prop not stolen as sheet");

        // --- zero-width / smart-quote JSON keys ---
        foreach (string weird in new[]
        {
            "{\"\u200btool\":\"write_to_cell\",\"args\":" +
                a + "}",
            "{\u201Ctool\u201D:\u201Cwrite_to_cell\u201D," +
                "\u201Cargs\u201D:" + a + "}"
        })
            check(Parses(weird),
                "cycle8 weird-key JSON parses");
    }
}
