using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Tools;

// Cycle10 TOOL: echo respellings that re-executed, strip
// leaks (python_tag/YAML/fences/truncation/prose-embedded),
// and schema gaps that threw after confirmation or wrote
// silently wrong (sheet legality, font/color bounds,
// formula safety/balance, table shape, read coordinates).
internal static class Cycle10ToolTests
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
        string env = "{\"tool\":\"write_to_cell\",\"args\":" +
            a + "}";
        string fn = "write_to_cell(sheet=\"S\", " +
            "address=\"A1\", value=5)";

        // --- dialects that parsed but leaked / never parsed ---
        foreach (string wrapped in new[]
        {
            "<|python_tag|>" + fn,
            "<|python_tag|>" + env,
            "<\uFF5Ctool\u2581call\uFF5C>" + env +
                "<\uFF5C/tool\u2581call\uFF5C>",
            "<?xml version=\"1.0\"?>" +
                "<tool_call name=\"write_to_cell\">" + a +
                "</tool_call>",
            "name: write_to_cell\narguments:\n  sheet: S\n" +
                "  address: A1\n  value: 5",
            "print(" + fn + ")",
            "await " + fn,
            "return " + fn
        })
            check(Parses(wrapped) && Strips(wrapped),
                "cycle10 dialect parses+strips: " +
                wrapped.Substring(0, Math.Min(30,
                    wrapped.Length)));

        // --- echoed results: singular/bracket/tag forms ---
        foreach (string echo in new[]
        {
            "[TOOL_RESULT] " + env,
            "[TOOL_RESPONSE] " + env,
            "[FUNCTION_RESULT] " + env,
            "<tool_result>" + env + "</tool_result>",
            "<tool_response>" + env + "</tool_response>",
            "<function_results>" + env +
                "</function_results>",
            "{\"type\":\"function_result\",\"content\":" +
                env + "}",
            "Observation: " + env,
            "Tool output: " + env
        })
            check(ToolCallParser.Parse(echo) == null &&
                  Strips(echo),
                "cycle10 echoed result never re-executes: " +
                echo.Substring(0, Math.Min(30, echo.Length)) +
                " strip=[" +
                ToolCallParser.StripProtocolMarkup(echo) + "]");

        // --- strip leaks: whole-reply protocol shapes ---
        foreach (string leak in new[]
        {
            "Action: " + fn,
            "```python\n" + fn + "\n```",
            "tool: write_to_cell\nargs:\n  sheet: S\n" +
                "  address: A1\n  value: 5",
            "```json\n" + env,
            env.Substring(0, env.Length - 1),
            "{\"tool\":\"write_to_cell\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"value\":5}"
        })
            check(Strips(leak),
                "cycle10 strip whole-reply protocol: " +
                leak.Substring(0, Math.Min(30, leak.Length)) +
                " strip=[" +
                ToolCallParser.StripProtocolMarkup(leak) + "]");
        // Prose-embedded envelope: prose kept, call removed.
        check(ToolCallParser.StripProtocolMarkup(
                "I will write it. " + env) ==
                  "I will write it." &&
              ToolCallParser.StripProtocolMarkup(
                "Writing now. {\"name\":\"write_to_cell\"," +
                "\"args\":" + a + "}") == "Writing now.",
            "cycle10 prose-embedded call stripped, prose kept");

        // --- guards: ordinary text/code/JSON untouched ---
        check(ToolCallParser.StripProtocolMarkup(
                "Observation: the total is 5.") ==
                  "Observation: the total is 5." &&
              ToolCallParser.StripProtocolMarkup(
                "name: Ali\nage: 5") == "name: Ali\nage: 5" &&
              ToolCallParser.StripProtocolMarkup(
                "```python\nprint('hello')\n```") ==
                  "```python\nprint('hello')\n```" &&
              ToolCallParser.StripProtocolMarkup(
                "{\"result\":5") == "{\"result\":5" &&
              ToolCallParser.StripProtocolMarkup(
                "Done. {\"name\":\"Ali\",\"args\":{}}") ==
                  "Done. {\"name\":\"Ali\",\"args\":{}}",
            "cycle10 ordinary prose/code/JSON kept");

        // --- sheet legality on every Excel sheet tool ---
        check(SchemaRejects("write_to_cell",
                "{\"sheet\":\"12345678901234567890123456789012\"," +
                "\"address\":\"A1\",\"value\":5}") &&
              SchemaRejects("format_range",
                "{\"sheet\":\"'S\",\"address\":\"A1\"}") &&
              SchemaRejects("highlight_range",
                "{\"sheet\":\"S'\",\"address\":\"A1\"}") &&
              SchemaRejects("insert_formula",
                "{\"sheet\":\"Bad/Name\",\"address\":\"A1\"," +
                "\"formula\":\"=1+1\"}"),
            "cycle10 illegal sheet name rejected everywhere");

        // --- write value / formula safety ---
        check(SchemaRejects("write_to_cell",
                "{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"value\":\"=SUM(B1:B2)\"}"),
            "cycle10 formula-looking write value rejected");
        foreach (string formula in new[]
        {
            "=SUM(B1:B2", "=[Book.xlsx]Sheet!A1",
            "=SUM(B1:B2)+", "=SUM(B1:B2))",
            "=WEBSERVICE(\"https://example.com\")"
        })
            check(SchemaRejects("insert_formula",
                    "{\"sheet\":\"S\",\"address\":\"A1\"," +
                    "\"formula\":\"" +
                    formula.Replace("\"", "\\\"") + "\"}"),
                "cycle10 bad formula rejected: " + formula);
        foreach (string formula in new[]
        {
            "=TODAY()", "=IF(A1>0,\"x\",\"y\")",
            "='My Sheet'!A1", "=SUM(B1:B2)",
            "=IF(A1>0,1,)",
            "=A1&\"(\""
        })
        {
            var call = ToolCallParser.Parse(
                "{\"tool\":\"insert_formula\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"Z9\"," +
                "\"formula\":\"" +
                formula.Replace("\"", "\\\"") + "\"}}");
            check(Valid(call),
                "cycle10 good formula valid: " + formula +
                " got " + (call == null ? "null"
                    : call.ArgumentsJson));
        }

        // --- format bounds + color canonicalization ---
        foreach (string fontSize in new[]
                 { "0", "-3", "73", "10000" })
            check(SchemaRejects("format_range",
                    "{\"sheet\":\"S\",\"address\":\"A1\"," +
                    "\"fontSize\":" + fontSize + "}"),
                "cycle10 fontSize out of range: " + fontSize);
        check(!SchemaRejects("format_range",
                "{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"fontSize\":72,\"fontColor\":\"#FF0000\"}") &&
              SchemaRejects("format_range",
                "{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"fontColor\":\"#ZZZZZZ\"}") &&
              SchemaRejects("format_range",
                "{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"fillColor\":\"not-a-color\"}"),
            "cycle10 color bounds schema-judged");
        foreach (string[] color in new[]
        {
            new[] { "red", "#FF0000" },
            new[] { "قرمز", "#FF0000" },
            new[] { "FF0000", "#FF0000" },
            new[] { "#F00", "#FF0000" },
            new[] { "rgb(255, 0, 0)", "#FF0000" },
            new[] { "آبی", "#0000FF" }
        })
        {
            var call = ToolCallParser.Parse(
                "{\"tool\":\"format_range\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"fontColor\":\"" + color[0] + "\"}}");
            check(Valid(call) &&
                  (string)Args(call)["fontColor"] == color[1],
                "cycle10 color canonicalized: " + color[0] +
                " got " + (call == null ? "null"
                    : call.ArgumentsJson));
        }

        var noFill = ToolCallParser.Parse(
            "{\"tool\":\"format_range\",\"args\":{" +
            "\"sheet\":\"S\",\"address\":\"A1\"," +
            "\"fillColor\":\"none\"}}");
        check(Valid(noFill) &&
              Args(noFill)["fillColor"] == null,
            "cycle10 fillColor none = omitted got " +
            (noFill == null ? "null" : noFill.ArgumentsJson));

        // --- table shape mirrors plan validator ---
        check(SchemaRejects("create_data_table",
                "{\"sheet\":\"S\",\"headers\":[\"A\",\"a\"]," +
                "\"rows\":[[1,2]]}") &&
              SchemaRejects("create_data_table",
                "{\"sheet\":\"S\",\"headers\":[\"\",\"B\"]," +
                "\"rows\":[[1,2]]}") &&
              SchemaRejects("create_data_table",
                "{\"sheet\":\"S\",\"headers\":[]," +
                "\"rows\":[]}") &&
              SchemaRejects("create_data_table",
                "{\"sheet\":\"S\",\"headers\":[\"A\"]," +
                "\"rows\":[[1,2,3]]}") &&
              SchemaRejects("create_data_table",
                "{\"sheet\":\"S\",\"headers\":[\"A\"]," +
                "\"rows\":[[\"=SUM(B1:B2)\"]]}") &&
              SchemaRejects("create_data_table",
                "{\"sheet\":\"S\",\"headers\":[\"A\"]," +
                "\"startRow\":0}"),
            "cycle10 table shape schema-rejected");
        var table = ToolCallParser.Parse(
            "{\"tool\":\"create_data_table\",\"args\":{" +
            "\"sheet\":\"S\",\"headers\":[\"A\",\"B\"]," +
            "\"rows\":[[1,\"x\"],[2,{\"formula\":\"=A1+B1\"}]]}}");
        check(Valid(table),
            "cycle10 good table valid got " +
            (table == null ? "null" : table.ArgumentsJson));

        // --- read coordinates ---
        check(SchemaRejects("read_document_section",
                "{\"sheet\":\"S\",\"row\":1,\"column\":1," +
                "\"rows\":-5}") &&
              SchemaRejects("read_document_section",
                "{\"sheet\":\"S\",\"row\":0,\"column\":1}") &&
              SchemaRejects("read_document_section",
                "{\"sheet\":\"S\",\"row\":1," +
                "\"column\":16385}") &&
              SchemaRejects("read_document_section",
                "{\"sheet\":\"S\",\"offset\":-1}"),
            "cycle10 read coordinates bounded");
        // Page-size clamp stays the reader's: a large rows
        // request pages instead of burning repair.
        check(!SchemaRejects("read_document_section",
                "{\"sheet\":\"S\",\"row\":1,\"column\":1," +
                "\"rows\":99999999,\"columns\":999999}"),
            "cycle10 read page clamp not schema-rejected");
    }
}
