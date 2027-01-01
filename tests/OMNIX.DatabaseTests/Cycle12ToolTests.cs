using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Tools;

// Cycle12 TOOL: adversarial probe (~150 shapes) beyond
// cycle11 found a complete envelope followed by trailing
// prose / a second call / a fenced call with prose after
// the fence dying as malformed_arguments (sentinel
// shadowed the embedded valid call), heading/bold/Dari/
// Tool-call labels and fullwidth/entity/double-encoded
// envelopes leaking or never parsing, YAML list + flow
// args and #-comments unparsed, role/list/Thought scars
// in chat, and schema-valid respellings the executor
// silently ignored (format/highlight color, templateId,
// startCell) or repair-burned (column letters, delimited
// headers, header-keyed row objects, capability id,
// flat settings, notes/rewrite/write text aliases,
// addr). Formula-looking +SUM/-A1/@SUM write values
// stored as literal text; value+text conflict silently
// picked one. Guards: prose naming tools, quoted/entity
// prose, phone/mention values, one-column comma header,
// extra row-object key, echo-first, duplicate keys and
// truncated writes still never execute.
internal static class Cycle12ToolTests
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

    private static string Error(ToolCall call)
    {
        string error;
        if (call == null) return "null";
        return ToolSchemas.ValidateArguments(call.Name,
            call.ArgumentsJson, out error) ? "" : error;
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

        // --- complete envelope + trailing prose / second
        // call executes the first valid call (was
        // malformed_arguments, both repairs burned)
        foreach (string trailing in new[]
        {
            env + "\nDone, value written.",
            env + ".",
            env + " Done!",
            env + "\n" + env.Replace("5", "6"),
            env + "; " + env.Replace("5", "6"),
            env + "\nNow the second:\n" +
                env.Replace("5", "6"),
            env + "\n{\"tool\":\"delete_everything\"," +
                "\"args\":{}}",
            "```json\n" + env + "\n```\nDone."
        })
            check(ParsesTo5(trailing),
                "cycle12 trailing/second call first wins: " +
                trailing.Substring(0, Math.Min(30,
                    trailing.Length)));
        check(ToolCallParser.StripProtocolMarkup(
                "```json\n" + env + "\n```\nDone.") ==
                  "Done." &&
              Strips(env + "\nDone, value written.") == false,
            "cycle12 trailing prose kept in strip");
        // Sentinel still stands when nothing valid exists:
        // truncated write and duplicate keys never execute.
        var truncated = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{" +
            "\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}");
        check(truncated != null &&
              truncated.SalvagedTruncated &&
              Error(truncated) ==
                  "schema:truncated_arguments",
            "cycle12 truncated write still repair");
        var duplicate = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{" +
            "\"sheet\":\"S\",\"sheet\":\"T\"," +
            "\"address\":\"A1\",\"value\":5}}");
        check(duplicate != null &&
              Error(duplicate) == "schema:duplicate_key",
            "cycle12 duplicate key still repair");
        check(ToolCallParser.Parse(
                "[TOOL_RESULT] " + env) == null,
            "cycle12 echo-first still never re-executes");

        // --- named labels parse and strip whole
        foreach (string labelled in new[]
        {
            "### Tool: write_to_cell\n" + a,
            "## write_to_cell\n" + a,
            "**write_to_cell**\n" + a,
            "Tool call: write_to_cell\n" + a,
            "**Tool:** write_to_cell\n" + a,
            "\u0627\u0628\u0632\u0627\u0631: " +
                "write_to_cell\n" + a,
            "\u0641\u0631\u0627\u062E\u0648\u0627\u0646\u06CC " +
                "\u0627\u0628\u0632\u0627\u0631: " +
                "write_to_cell\n" + a
        })
            check(ParsesTo5(labelled) && Strips(labelled),
                "cycle12 labelled call parses+strips: " +
                labelled.Substring(0, Math.Min(24,
                    labelled.Length)) + " strip=[" +
                ToolCallParser.StripProtocolMarkup(
                    labelled) + "]");
        check(ToolCallParser.Parse(
                "### Tool: write_to_cell\n" +
                "This tool writes a cell.") == null &&
              ToolCallParser.StripProtocolMarkup(
                "### Tool: write_to_cell\n" +
                "This tool writes a cell.") ==
                  "### Tool: write_to_cell\n" +
                  "This tool writes a cell." &&
              ToolCallParser.Parse(
                "\u0627\u0628\u0632\u0627\u0631: " +
                "write_to_cell \u06CC\u06A9 " +
                "\u0627\u0628\u0632\u0627\u0631 " +
                "\u0627\u0633\u062A.") == null,
            "cycle12 label prose untouched");

        // --- encoded envelopes: fullwidth, entity,
        // double-encoded (bare and fenced)
        string fullwidth =
            "\uFF5B\"tool\"\uFF1A\"write_to_cell\"\uFF0C" +
            "\"args\"\uFF1A\uFF5B\"sheet\"\uFF1A\"S\"\uFF0C" +
            "\"address\"\uFF1A\"A1\"\uFF0C\"value\"\uFF1A5" +
            "\uFF5D\uFF5D";
        string fullwidthName =
            "{\"tool\":\"\uFF57\uFF52\uFF49\uFF54\uFF45_" +
            "\uFF54\uFF4F_\uFF43\uFF45\uFF4C\uFF4C\"," +
            "\"args\":" + a + "}";
        string entity =
            "{&quot;tool&quot;:&quot;write_to_cell&quot;," +
            "&quot;args&quot;:{&quot;sheet&quot;:" +
            "&quot;S&quot;,&quot;address&quot;:" +
            "&quot;A1&quot;,&quot;value&quot;:5}}";
        string doubleEncoded =
            "\"{\\\"tool\\\":\\\"write_to_cell\\\"," +
            "\\\"args\\\":{\\\"sheet\\\":\\\"S\\\"," +
            "\\\"address\\\":\\\"A1\\\",\\\"value\\\":5}}\"";
        foreach (string encoded in new[]
        {
            fullwidth, fullwidthName, entity,
            "```json\n" + entity + "\n```",
            doubleEncoded,
            "```json\n" + doubleEncoded + "\n```",
            "{\"tool\":\"write_to_cell\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"value\":\uFF15}}"
        })
            check(ParsesTo5(encoded) && Strips(encoded),
                "cycle12 encoded envelope parses+strips: " +
                encoded.Substring(0, Math.Min(24,
                    encoded.Length)) + " strip=[" +
                ToolCallParser.StripProtocolMarkup(
                    encoded) + "]");
        check(ToolCallParser.Parse(
                "Use &quot;hello&quot; for a quoted " +
                "word.") == null &&
              ToolCallParser.StripProtocolMarkup(
                "Use &quot;hello&quot; for a quoted " +
                "word.") ==
                  "Use &quot;hello&quot; for a quoted " +
                  "word." &&
              ToolCallParser.Parse("\"hello\"") == null &&
              ToolCallParser.StripProtocolMarkup(
                  "\"hello\"") == "\"hello\"",
            "cycle12 quoted/entity prose untouched");

        // --- YAML list + flow args, #-comments
        foreach (string yaml in new[]
        {
            "- tool: write_to_cell\n  args:\n" +
                "    sheet: S\n    address: A1\n" +
                "    value: 5",
            "- tool: write_to_cell\n" +
                "  args: {sheet: S, address: A1, " +
                "value: 5}\n- tool: write_to_cell\n" +
                "  args: {sheet: S, address: A2, " +
                "value: 6}"
        })
            check(ParsesTo5(yaml) && Strips(yaml),
                "cycle12 yaml list parses+strips");
        check(ToolCallParser.Parse(
                "- tool: hammer\n" +
                "  args: nails are useful") == null &&
              ToolCallParser.StripProtocolMarkup(
                  "- tool: hammer\n" +
                  "  args: nails are useful") ==
                      "- tool: hammer\n" +
                      "  args: nails are useful",
            "cycle12 yaml prose untouched");
        foreach (string hashed in new[]
        {
            "{\"tool\":\"write_to_cell\", # write it\n" +
                "\"args\":" + a + "}",
            "{\n# write it\n\"tool\":\"write_to_cell\"," +
                "\"args\":" + a + "}",
            "{\"tool\":\"write_to_cell\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"value\":5 # five\n}}"
        })
            check(ParsesTo5(hashed) && Strips(hashed),
                "cycle12 hash comment parses+strips");
        var hashtag = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{" +
            "\"sheet\":\"S\",\"address\":\"A1\"," +
            "\"value\":\"#hashtag\"}}");
        check(Valid(hashtag) &&
              (string)Args(hashtag)["value"] == "#hashtag",
            "cycle12 hashtag string value kept");

        // --- strip scars: role/list prefixes, ReAct Thought
        foreach (string scarred in new[]
        {
            "Assistant: " + env, "System: " + env,
            "User: " + env, "1. " + env, "- " + env,
            "- [ ] " + env,
            "\u0627\u0628\u0632\u0627\u0631:\n" + env
        })
            check(ParsesTo5(scarred) && Strips(scarred),
                "cycle12 prefix scar strips: " +
                scarred.Substring(0, Math.Min(16,
                    scarred.Length)));
        string react =
            "Thought: I need to write.\n" +
            "Action: write_to_cell\nAction Input: " + a;
        // ReAct Thought stays visible (pinned cycle3:
        // it is the model's explanation, like prose
        // before a call); Action/Input protocol strips.
        check(ParsesTo5(react) &&
              ToolCallParser.StripProtocolMarkup(react) ==
                  "Thought: I need to write.",
            "cycle12 react action strips, thought kept");
        check(ToolCallParser.StripProtocolMarkup(
                "Assistant: hello, how can I help?") ==
                  "Assistant: hello, how can I help?" &&
              ToolCallParser.StripProtocolMarkup(
                  "Thought: this is a good idea.") ==
                      "Thought: this is a good idea.",
            "cycle12 role/thought prose kept");

        // --- argument respellings land exactly
        var columnLetter = ToolCallParser.Parse(
            "{\"tool\":\"read_document_section\"," +
            "\"args\":{\"sheet\":\"S\",\"row\":1," +
            "\"column\":\"AA\",\"rows\":5}}");
        check(Valid(columnLetter) &&
              (int)Args(columnLetter)["column"] == 27,
            "cycle12 column letters canonicalize got " +
            (columnLetter == null ? "null"
                : columnLetter.ArgumentsJson));
        var addr = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{" +
            "\"addr\":\"A1\",\"val\":5,\"sheet\":\"S\"}}");
        check(Valid(addr) &&
              (string)Args(addr)["address"] == "A1",
            "cycle12 addr alias lands");
        var textValue = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{" +
            "\"sheet\":\"S\",\"address\":\"A1\"," +
            "\"text\":\"hello\"}}");
        check(Valid(textValue) &&
              (string)Args(textValue)["value"] == "hello",
            "cycle12 write text alias lands");
        var conflict = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{" +
            "\"sheet\":\"S\",\"address\":\"A1\"," +
            "\"value\":5,\"text\":\"hello\"}}");
        check(Error(conflict) ==
                  "schema:conflicting_alias:value",
            "cycle12 value/text conflict repairs got " +
            Error(conflict));
        foreach (string[] aliasCase in new[]
        {
            new[] { "format_range",
                "{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"color\":\"red\"}",
                "fontColor", "#FF0000" },
            new[] { "format_range",
                "{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"backgroundColor\":\"yellow\"}",
                "fillColor", "#FFFF00" },
            new[] { "format_range",
                "{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"fill\":\"yellow\"}",
                "fillColor", "#FFFF00" },
            new[] { "highlight_range",
                "{\"sheet\":\"S\",\"address\":\"A1:B2\"," +
                "\"color\":\"yellow\"}",
                "color", "#FFFF00" },
            new[] { "highlight_range",
                "{\"sheet\":\"S\",\"address\":\"A1:B2\"," +
                "\"fillColor\":\"red\"}",
                "color", "#FF0000" },
            new[] { "build_database",
                "{\"templateId\":\"shop\"}",
                "template", "shop" },
            new[] { "add_speaker_notes",
                "{\"slide\":1,\"text\":\"hello\"}",
                "notes", "hello" },
            new[] { "rewrite_selected_text",
                "{\"content\":\"hello\"}",
                "text", "hello" }
        })
        {
            var call = ToolCallParser.Parse(
                "{\"tool\":\"" + aliasCase[0] +
                "\",\"args\":" + aliasCase[1] + "}");
            check(Valid(call) &&
                  (string)Args(call)[aliasCase[2]] ==
                      aliasCase[3],
                "cycle12 alias lands: " + aliasCase[0] +
                " " + aliasCase[2] + " got " +
                (call == null ? "null"
                    : call.ArgumentsJson));
        }
        var capability = ToolCallParser.Parse(
            "{\"tool\":\"execute_office_capability\"," +
            "\"args\":{\"id\":\"excel.sort\"," +
            "\"arguments\":{}}}");
        check(Valid(capability) &&
              (string)Args(capability)["capability"] ==
                  "excel.sort" &&
              Args(capability)["args"] != null,
            "cycle12 capability id/arguments land got " +
            (capability == null ? "null"
                : capability.ArgumentsJson));
        var settings = ToolCallParser.Parse(
            "{\"tool\":\"update_omnix_settings\"," +
            "\"args\":{\"language\":\"fa\"}}");
        check(Valid(settings) &&
              Args(settings)["changes"] != null &&
              (string)Args(settings)["changes"]
                  ["language"] == "fa",
            "cycle12 flat settings wrap got " +
            (settings == null ? "null"
                : settings.ArgumentsJson));
        var secretSettings = ToolCallParser.Parse(
            "{\"tool\":\"update_omnix_settings\"," +
            "\"args\":{\"language\":\"fa\"," +
            "\"apiKey\":\"x\"}}");
        check(!Valid(secretSettings),
            "cycle12 flat secret settings never wrap");
        var badHighlight = ToolCallParser.Parse(
            "{\"tool\":\"highlight_range\",\"args\":{" +
            "\"sheet\":\"S\",\"address\":\"A1\"," +
            "\"color\":\"notacolor\"}}");
        check(Error(badHighlight) ==
                  "schema:bad_color:color",
            "cycle12 bad highlight color repairs got " +
            Error(badHighlight));

        // --- create_data_table respellings
        foreach (string tableArgs in new[]
        {
            "{\"sheet\":\"S\",\"headers\":\"Name,Qty\"," +
                "\"rows\":[[\"a\",1]]}",
            "{\"sheet\":\"S\",\"headers\":\"Name;Qty\"," +
                "\"rows\":[[\"a\",1]]}",
            "{\"sheet\":\"S\",\"headers\":[\"Name\"," +
                "\"Qty\"],\"rows\":[{\"Name\":\"a\"," +
                "\"Qty\":1}]}",
            "{\"sheet\":\"S\",\"headers\":[\"Name\"," +
                "\"Qty\"],\"rows\":[{\"Name\":\"a\"}]}"
        })
        {
            var call = ToolCallParser.Parse(
                "{\"tool\":\"create_data_table\"," +
                "\"args\":" + tableArgs + "}");
            check(Valid(call) &&
                  Args(call)["headers"] is JArray &&
                  Args(call)["rows"][0] is JArray,
                "cycle12 table respelling lands: " +
                tableArgs.Substring(0, Math.Min(40,
                    tableArgs.Length)) + " got " +
                (call == null ? "null"
                    : call.ArgumentsJson));
        }
        var oneColumn = ToolCallParser.Parse(
            "{\"tool\":\"create_data_table\",\"args\":{" +
            "\"sheet\":\"S\",\"headers\":\"Last, First\"," +
            "\"rows\":[[\"a\"]]}}");
        check(!Valid(oneColumn),
            "cycle12 one-column comma header not split");
        var extraKey = ToolCallParser.Parse(
            "{\"tool\":\"create_data_table\",\"args\":{" +
            "\"sheet\":\"S\",\"headers\":[\"Name\"]," +
            "\"rows\":[{\"Name\":\"a\",\"Qty\":1}]}}");
        check(Error(extraKey) == "schema:bad_rows:rows",
            "cycle12 row-object extra key repairs");
        var startCell = ToolCallParser.Parse(
            "{\"tool\":\"create_data_table\",\"args\":{" +
            "\"sheet\":\"S\",\"startCell\":\"A3\"," +
            "\"headers\":[\"Name\"],\"rows\":[[\"a\"]]}}");
        check(Valid(startCell) &&
              (int)Args(startCell)["startRow"] == 3 &&
              Args(startCell)["startCell"] == null,
            "cycle12 startCell A3 lands startRow got " +
            (startCell == null ? "null"
                : startCell.ArgumentsJson));
        var startCellB = ToolCallParser.Parse(
            "{\"tool\":\"create_data_table\",\"args\":{" +
            "\"sheet\":\"S\",\"startCell\":\"B3\"," +
            "\"headers\":[\"Name\"],\"rows\":[[\"a\"]]}}");
        check(Error(startCellB) ==
                  "schema:bad_start_cell:startCell",
            "cycle12 startCell B3 repairs got " +
            Error(startCellB));
        var startConflict = ToolCallParser.Parse(
            "{\"tool\":\"create_data_table\",\"args\":{" +
            "\"sheet\":\"S\",\"startRow\":5," +
            "\"startCell\":\"A3\",\"headers\":[\"Name\"]," +
            "\"rows\":[[\"a\"]]}}");
        check(Error(startConflict) ==
                  "schema:conflicting_alias:startRow",
            "cycle12 startCell/startRow conflict repairs");

        // --- formula-looking write values repair;
        // signed numbers/phones/mentions stay literal
        foreach (string formulaText in new[]
        {
            "+SUM(B1:B2)", "-SUM(B1:B2)", "@SUM(B1:B2)",
            "+A1", "-A1+B1"
        })
        {
            var call = ToolCallParser.Parse(
                "{\"tool\":\"write_to_cell\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"value\":\"" + formulaText + "\"}}");
            check(Error(call) ==
                      "schema:bad_value:value:" +
                      "formula_text_use_insert_formula",
                "cycle12 formula text repairs: " +
                formulaText + " got " + Error(call));
        }
        foreach (string literal in new[]
        {
            "+93700123456", "-5", "@ali", "+5 items"
        })
        {
            var call = ToolCallParser.Parse(
                "{\"tool\":\"write_to_cell\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"value\":\"" + literal + "\"}}");
            check(Valid(call) &&
                  (string)Args(call)["value"] == literal,
                "cycle12 literal value kept: " + literal);
        }
    }
}
