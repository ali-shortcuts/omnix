using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Tools;

// Cycle11 TOOL: malformed weak-model shapes that silently
// did nothing or leaked -- truncated/mid-string/deep JSON
// write envelopes (null + empty final answer, no repair),
// a valid call before a trailing echoed result (null, write
// never happened), key=value/colon call dialect, MiniMax
// wrapper + bracket-echo strip leaks, blockquote/comment
// prefixed calls, formula respellings (missing '=', "'=",
// ';' separators, Dari function names/digits) and scalar
// value wrappers. Guards: echo-only still never executes,
// ordinary prose/JSON/formulas untouched.
internal static class Cycle11ToolTests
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

    private static bool ParsesTo5(string text)
    {
        var call = ToolCallParser.Parse(text);
        return Valid(call) && call.Name == "write_to_cell" &&
            Args(call)["value"] != null &&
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

        // --- truncated write: named + flagged for gateway
        // repair, never null (silent empty answer) and
        // never schema-valid (never executes half-specified)
        foreach (string truncated in new[]
        {
            "{\"tool\":\"write_to_cell\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}",
            "{\"tool\":\"write_to_cell\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"value\":\"hel",
            "```omnix_tool\n{\"tool\":\"write_to_cell\"," +
                "\"args\":{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"value\":5}\n```",
            "Writing it. {\"tool\":\"write_to_cell\"," +
                "\"args\":{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"value\":5}"
        })
        {
            var call = ToolCallParser.Parse(truncated);
            check(call != null &&
                  call.Name == "write_to_cell" &&
                  call.SalvagedTruncated && !Valid(call),
                "cycle11 truncated write flagged for repair: " +
                truncated.Substring(0, Math.Min(30,
                    truncated.Length)) + " got " +
                (call == null ? "null"
                    : call.Name + " " + call.ArgumentsJson +
                      " salvaged=" + call.SalvagedTruncated));
        }
        // Truncated read still salvages and executes.
        var truncRead = ToolCallParser.Parse(
            "{\"tool\":\"read_document_section\",\"args\":{" +
            "\"sheet\":\"S\",\"row\":1,\"column\":1}");
        check(Valid(truncRead) && truncRead.SalvagedTruncated,
            "cycle11 truncated read salvaged valid");

        // --- deep/malformed envelope: named sentinel with
        // exact schema error, stripped from chat
        string deep = "{\"tool\":\"write_to_cell\",\"args\":{" +
            "\"sheet\":\"S\",\"address\":\"A1\",\"value\":" +
            new string('[', 200) + "5" +
            new string(']', 200) + "}}";
        var deepCall = ToolCallParser.Parse(deep);
        string deepError;
        check(deepCall != null &&
              deepCall.Name == "write_to_cell" &&
              !ToolSchemas.ValidateArguments(deepCall.Name,
                  deepCall.ArgumentsJson, out deepError) &&
              deepError == "schema:malformed_arguments" &&
              Strips(deep),
            "cycle11 deep envelope named+stripped got " +
            (deepCall == null ? "null"
                : deepCall.Name + " " +
                  deepCall.ArgumentsJson));

        // --- sentinel args teach the exact repair error
        string sentinelError;
        check(!ToolSchemas.ValidateArguments("write_to_cell",
                "{\"__duplicate_key\":true}",
                out sentinelError) &&
              sentinelError == "schema:duplicate_key" &&
              !ToolSchemas.ValidateArguments("write_to_cell",
                  "{\"__truncated\":true}",
                  out sentinelError) &&
              sentinelError == "schema:truncated_arguments",
            "cycle11 sentinel schema errors exact");

        // --- valid call before trailing echo executes;
        // echo-only / echo-first still never executes
        check(ParsesTo5(env + "\n[TOOL_RESULT] " + env) &&
              Strips(env + "\n[TOOL_RESULT] " + env),
            "cycle11 valid call before echo executes+strips");
        check(ToolCallParser.Parse(
                "[TOOL_RESULT] " + env) == null &&
              ToolCallParser.Parse(
                "[TOOL_RESULT] " + env + "\n" + env) == null &&
              ToolCallParser.Parse(
                "Observation: " + env) == null,
            "cycle11 echo-first never re-executes");

        // --- key=value / colon dialect
        foreach (string kv in new[]
        {
            "tool=write_to_cell sheet=S address=A1 value=5",
            "tool = write_to_cell sheet=\"S\", " +
                "address=\"A1\", value=5",
            "write_to_cell: sheet=S, address=A1, value=5",
            "write_to_cell: sheetName=S, cell=A1, value=5"
        })
            check(ParsesTo5(kv) && Strips(kv),
                "cycle11 key=value dialect parses+strips: " +
                kv);
        // Prose guards: tool name + equals/colon in an
        // ordinary sentence is not a call.
        check(ToolCallParser.Parse(
                "write_to_cell: this tool writes a value " +
                "to a cell, e.g. value=5.") == null &&
              ToolCallParser.Parse(
                "The formula tool=write_to_cell is " +
                "documented in the guide.") == null &&
              ToolCallParser.StripProtocolMarkup(
                "write_to_cell: this tool writes a value.") ==
                  "write_to_cell: this tool writes a value.",
            "cycle11 prose naming a tool untouched");

        // --- MiniMax wrapper parses and strips whole
        string minimax =
            "<minimax:tool_call>" +
            "<invoke name=\"write_to_cell\">" +
            "<parameter name=\"sheet\">S</parameter>" +
            "<parameter name=\"address\">A1</parameter>" +
            "<parameter name=\"value\">5</parameter>" +
            "</invoke></minimax:tool_call>";
        check(ParsesTo5(minimax) && Strips(minimax),
            "cycle11 minimax wrapper parses+strips strip=[" +
            ToolCallParser.StripProtocolMarkup(minimax) + "]");

        // --- blockquote / comment prefixed whole-reply call
        check(ParsesTo5("> " + env) && Strips("> " + env) &&
              ParsesTo5("/* call */ " + env) &&
              Strips("/* call */ " + env),
            "cycle11 blockquote/comment call strips");
        check(ToolCallParser.StripProtocolMarkup(
                "> quoted answer text") ==
                  "> quoted answer text" &&
              ToolCallParser.StripProtocolMarkup(
                  "/* note */ plain answer") ==
                  "/* note */ plain answer",
            "cycle11 blockquote/comment prose kept");

        // --- empty-fence scar after embedded removal
        check(ToolCallParser.StripProtocolMarkup(
                "**Tool call:**\n```json\n" + env +
                "\n```") == "**Tool call:**",
            "cycle11 empty fence scar removed strip=[" +
            ToolCallParser.StripProtocolMarkup(
                "**Tool call:**\n```json\n" + env +
                "\n```") + "]");

        // --- formula respellings canonicalize
        foreach (string[] formula in new[]
        {
            new[] { "SUM(B1:B2)", "=SUM(B1:B2)" },
            new[] { "'=SUM(B1:B2)", "=SUM(B1:B2)" },
            new[] { "=SUM(B1;B2)", "=SUM(B1,B2)" },
            new[] { "=IF(A1>0;\"x;y\";\"z\")",
                    "=IF(A1>0,\"x;y\",\"z\")" },
            new[] { "=\u062C\u0645\u0639(B1:B2)",
                    "=SUM(B1:B2)" },
            new[] { "=\u0627\u06AF\u0631(A1>0,1,0)",
                    "=IF(A1>0,1,0)" },
            new[] { "=SUM(B\u06F1:B\u06F2)",
                    "=SUM(B1:B2)" },
            new[] { "A1+B1", "=A1+B1" },
            new[] { "=SUM({1;2})", "=SUM({1;2})" },
            new[] { "='My;Sheet'!A1", "='My;Sheet'!A1" }
        })
        {
            var call = ToolCallParser.Parse(
                "{\"tool\":\"insert_formula\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"Z9\"," +
                "\"formula\":\"" +
                formula[0].Replace("\"", "\\\"") + "\"}}");
            check(Valid(call) &&
                  (string)Args(call)["formula"] ==
                      formula[1],
                "cycle11 formula canonicalized: " +
                formula[0] + " got " +
                (call == null ? "null"
                    : call.ArgumentsJson));
        }
        // Plain text is not a formula: still repair.
        string formulaError;
        var textFormula = ToolCallParser.Parse(
            "{\"tool\":\"insert_formula\",\"args\":{" +
            "\"sheet\":\"S\",\"address\":\"A1\"," +
            "\"formula\":\"hello world\"}}");
        check(textFormula != null &&
              !ToolSchemas.ValidateArguments(
                  textFormula.Name,
                  textFormula.ArgumentsJson,
                  out formulaError),
            "cycle11 text formula still rejected");

        // --- scalar value wrappers unwrap
        foreach (string wrapped in new[]
        {
            "{\"value\":5}", "[5]",
            "{\"text\":5}", "{\"content\":5}"
        })
        {
            var call = ToolCallParser.Parse(
                "{\"tool\":\"write_to_cell\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"value\":" + wrapped + "}}");
            check(Valid(call) &&
                  (int)Args(call)["value"] == 5,
                "cycle11 value wrapper unwrapped: " +
                wrapped + " got " +
                (call == null ? "null"
                    : call.ArgumentsJson));
        }
        // A real object value stays rejected.
        var objectValue = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{" +
            "\"sheet\":\"S\",\"address\":\"A1\"," +
            "\"value\":{\"a\":1,\"b\":2}}}");
        check(objectValue != null && !Valid(objectValue),
            "cycle11 real object value still rejected");

        // --- regression guards from the probe sweep:
        // dialects that already worked keep working
        foreach (string wrapped in new[]
        {
            "<\uFF5Ctool\u2581call\u2581begin\uFF5C>function" +
                "<\uFF5Ctool\u2581sep\uFF5C>write_to_cell\n" +
                a + "<\uFF5Ctool\u2581call\u2581end\uFF5C>",
            "<function=write_to_cell>" +
                "<parameter=sheet>S</parameter>" +
                "<parameter=address>A1</parameter>" +
                "<parameter=value>5</parameter></function>",
            "{'tool': 'write_to_cell', 'args': " +
                "{'sheet': 'S', 'address': 'A1', 'value': 5}}",
            "{\"tool\":\"write_to_cell\", // write it\n" +
                "\"args\":" + a + "}"
        })
            check(ParsesTo5(wrapped),
                "cycle11 prior dialect still parses: " +
                wrapped.Substring(0, Math.Min(30,
                    wrapped.Length)));
    }
}
