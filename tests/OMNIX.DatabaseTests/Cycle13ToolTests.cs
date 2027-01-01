using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Tools;

// Cycle13 TOOL: adversarial probe (~110 shapes) beyond
// cycle12 found harmony recipient-first transcripts
// stripping to scaffolding+args, console.log/emoji-label/
// TOML/URL-encoded/call+params/method+args/flat-call
// envelopes parsing to null and leaking, homoglyph tool
// names silently empty (strip ate the envelope, no
// repair) and homoglyph/fullwidth/ZW keys burning repair
// or polluting args, double/triple-wrapped envelopes
// repair-burning, tool_output/output/result fences and
// Example/Sample/e.g./Do-not-run/Previous quoted calls
// RE-EXECUTING (an example before the real call shadowed
// it), HTML wrappers leaving empty tags, typo keys beside
// their exact prop and dryRun/overwrite/confirm safety
// keys silently ignored while the write landed, empty
// highlight color, and self-referencing formulas writing
// a circular-reference cell. Guards: prose examples,
// ordinary TOML/HTML/URL text, benign extra keys,
// highlight default color, other-sheet/string-literal
// formula refs and markdown-table args untouched.
internal static class Cycle13ToolTests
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

    private static bool SchemaError(string name, string args,
        string expected)
    {
        string error;
        return !ToolSchemas.ValidateArguments(name, args,
            out error) && error == expected;
    }

    public static void Run(Action<bool, string> check)
    {
        string a =
            "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}";
        string env = "{\"tool\":\"write_to_cell\",\"args\":" +
            a + "}";

        // --- harmony recipient-first / analysis / final
        string harmony =
            "<|start|>assistant to=functions.write_to_cell" +
            " <|channel|>commentary <|message|>" + a +
            "<|call|>";
        check(ParsesTo5(harmony) && Strips(harmony),
            "cycle13 harmony recipient-first parses+strips");
        string harmonyAnalysis =
            "<|channel|>analysis<|message|>thinking<|end|>" +
            "<|start|>assistant to=functions.write_to_cell" +
            " <|channel|>commentary <|message|>" + a +
            "<|call|>";
        check(ParsesTo5(harmonyAnalysis) &&
              Strips(harmonyAnalysis),
            "cycle13 harmony analysis+call parses+strips");
        check(ToolCallParser.Parse(
                "<|start|>assistant<|channel|>final" +
                "<|message|>Hello there<|end|>") == null &&
              ToolCallParser.StripProtocolMarkup(
                "<|start|>assistant<|channel|>final" +
                "<|message|>Hello there<|end|>") ==
                  "Hello there",
            "cycle13 harmony final answer kept clean");

        // --- console.log / emoji label / print scar
        foreach (string wrapped in new[]
        {
            "console.log(write_to_cell(" + a + "))",
            "console.log(write_to_cell(sheet=\"S\", " +
                "address=\"A1\", value=5))",
            "\U0001F6E0\uFE0F write_to_cell\n" + a,
            "\U0001F527 write_to_cell\n" + a,
            "\U0001F6E0\uFE0F " + env,
            "print(" + env + ")"
        })
            check(ParsesTo5(wrapped) && Strips(wrapped),
                "cycle13 wrapped/labelled call parses+strips: " +
                wrapped.Substring(0, Math.Min(24,
                    wrapped.Length)) + " strip=[" +
                ToolCallParser.StripProtocolMarkup(
                    wrapped) + "]");

        // --- HTML wrappers around one call
        foreach (string html in new[]
        {
            "<details><summary>Tool</summary>\n" + env +
                "\n</details>",
            "<pre><code>" + env + "</code></pre>",
            "<div class=\"tool-call\">" + env + "</div>"
        })
            check(ParsesTo5(html) && Strips(html),
                "cycle13 html-wrapped call parses+strips");
        check(ToolCallParser.Parse(
                "<details><summary>More</summary>hello" +
                "</details>") == null &&
              ToolCallParser.StripProtocolMarkup(
                "<pre><code>hello world</code></pre>") ==
                  "<pre><code>hello world</code></pre>" &&
              ToolCallParser.StripProtocolMarkup(
                "<div class=\"note\">hello</div>") ==
                  "<div class=\"note\">hello</div>",
            "cycle13 ordinary html untouched");

        // --- TOML / URL-encoded envelopes
        string toml = "[tool]\nname = \"write_to_cell\"\n" +
            "[args]\nsheet = \"S\"\naddress = \"A1\"\n" +
            "value = 5";
        check(ParsesTo5(toml) && Strips(toml) &&
              ParsesTo5("```toml\n" + toml + "\n```") &&
              Strips("```toml\n" + toml + "\n```"),
            "cycle13 toml envelope parses+strips");
        check(ToolCallParser.Parse(
                "The config is:\n[tool]\nname = \"hammer\"") ==
                  null &&
              ToolCallParser.StripProtocolMarkup(
                "The config is:\n[tool]\nname = \"hammer\"") ==
                  "The config is:\n[tool]\nname = \"hammer\"",
            "cycle13 toml prose untouched");
        string urlEncoded =
            "%7B%22tool%22%3A%22write_to_cell%22%2C%22args" +
            "%22%3A%7B%22sheet%22%3A%22S%22%2C%22address" +
            "%22%3A%22A1%22%2C%22value%22%3A5%7D%7D";
        check(ParsesTo5(urlEncoded) && Strips(urlEncoded),
            "cycle13 url-encoded envelope parses+strips");
        check(ToolCallParser.Parse(
                "See https://example.com/?q=%7B%22a%22%3A1" +
                "%7D for details") == null &&
              ToolCallParser.StripProtocolMarkup(
                "See https://example.com/?q=%7B%22a%22%3A1" +
                "%7D for details") ==
                  "See https://example.com/?q=%7B%22a%22" +
                  "%3A1%7D for details",
            "cycle13 url prose untouched");
        check(ToolCallParser.Parse(
                "write_to_cell\n| sheet | address | value |" +
                "\n|---|---|---|\n| S | A1 | 5 |") == null,
            "cycle13 markdown table args not guessed");

        // --- homoglyph names/keys, fullwidth/ZW keys
        foreach (string folded in new[]
        {
            "{\"tool\":\"wr\u0456te_to_cell\",\"args\":" +
                a + "}",
            "{\"tool\":\"write_t\u03BF_cell\",\"args\":" +
                a + "}",
            "{\"tool\":\"write_to_cell\",\"\u0430rgs\":" +
                a + "}",
            "{\"tool\":\"write_to_cell\",\"args\":{" +
                "\"sh\u0435et\":\"S\",\"address\":\"A1\"," +
                "\"value\":5}}",
            "{\"tool\":\"write_to_cell\",\"\uFF41\uFF52" +
                "\uFF47\uFF53\":" + a + "}",
            "{\"tool\":\"write_to_cell\",\"ar\u200Bgs\":" +
                a + "}",
            "{\"to\u200Bol\":\"write_to_cell\",\"args\":" +
                a + "}"
        })
        {
            var call = ToolCallParser.Parse(folded);
            check(ParsesTo5(folded) && Strips(folded) &&
                  Args(call)["tool"] == null &&
                  Args(call)["args"] == null,
                "cycle13 folded name/key lands clean: " +
                (call == null ? "null"
                    : call.ArgumentsJson));
        }

        // --- nested envelopes unwrap; pollution dropped
        check(ParsesTo5(
                "{\"tool\":\"write_to_cell\",\"args\":" +
                env + "}") &&
              ParsesTo5(
                "{\"tool\":\"write_to_cell\",\"args\":{" +
                "\"tool\":\"write_to_cell\",\"args\":{" +
                "\"tool\":\"write_to_cell\",\"args\":" +
                a + "}}}"),
            "cycle13 double/triple nested envelope unwraps");
        var nestedDiff = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{" +
            "\"tool\":\"read_selection\",\"args\":{}}}");
        check(Valid(nestedDiff) &&
              nestedDiff.Name == "read_selection",
            "cycle13 nested different tool unwraps inner");
        var flatNested = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{" +
            "\"tool\":\"write_to_cell\",\"sheet\":\"S\"," +
            "\"address\":\"A1\",\"value\":5}}");
        check(Valid(flatNested) &&
              Args(flatNested)["tool"] == null,
            "cycle13 flat-nested tool key dropped");
        var rpc = ToolCallParser.Parse(
            "{\"jsonrpc\":\"2.0\",\"method\":" +
            "\"write_to_cell\",\"params\":" + a +
            ",\"id\":1}");
        check(Valid(rpc) &&
              Args(rpc)["jsonrpc"] == null &&
              (int)Args(rpc)["value"] == 5,
            "cycle13 jsonrpc key dropped from args");

        // --- weak name-word envelopes (whitelist-guarded)
        foreach (string weak in new[]
        {
            "{\"call\":\"write_to_cell\",\"params\":" +
                a + "}",
            "{\"method\":\"write_to_cell\",\"args\":" +
                a + "}",
            "{\"call\":\"write_to_cell\",\"sheet\":\"S\"," +
                "\"address\":\"A1\",\"value\":5}"
        })
            check(ParsesTo5(weak) && Strips(weak),
                "cycle13 weak envelope parses+strips: " +
                weak.Substring(0, Math.Min(28,
                    weak.Length)));
        check(ToolCallParser.Parse(
                "{\"method\":\"GET\",\"args\":{\"url\":" +
                "\"https://example.com\"}}") == null &&
              ToolCallParser.StripProtocolMarkup(
                "{\"method\":\"GET\",\"args\":{\"url\":" +
                "\"https://example.com\"}}") ==
                  "{\"method\":\"GET\",\"args\":{\"url\":" +
                  "\"https://example.com\"}}",
            "cycle13 method GET answer json untouched");

        // --- echo fences + quoted examples never execute
        foreach (string echo in new[]
        {
            "```tool_output\n" + env + "\n```",
            "```output\n" + env + "\n```",
            "```result\n" + env + "\n```",
            "```tool_result\n" + env + "\n```",
            "Previous tool call: " + env,
            "Example tool call: " + env,
            "Example:\n```json\n" + env + "\n```",
            "e.g. " + env,
            "Sample call: " + env,
            "Do not run this: " + env,
            "For example, a call looks like " + env +
                " in JSON."
        })
            check(ToolCallParser.Parse(echo) == null,
                "cycle13 echo/example never executes: " +
                echo.Substring(0, Math.Min(28,
                    echo.Length)));
        check(Strips("```tool_output\n" + env + "\n```") &&
              Strips("Example:\n```json\n" + env + "\n```") &&
              Strips("Previous tool call: " + env),
            "cycle13 echo/example strips whole");
        // Example before the real call: real call wins,
        // example value never executes.
        check(ParsesTo5("Example: " +
                  env.Replace("5", "6") + "\nNow:\n" + env),
            "cycle13 example-then-call executes real call");
        check(ParsesTo5(env + "\nExample: " +
                  env.Replace("5", "6")),
            "cycle13 call-then-example executes call");
        check(ToolCallParser.Parse(
                "For example, shops sell goods and " +
                "services.") == null &&
              ToolCallParser.StripProtocolMarkup(
                "For example, shops sell goods and " +
                "services.") ==
                  "For example, shops sell goods and " +
                  "services.",
            "cycle13 prose example untouched");

        // --- typo keys: instead-of lands, beside repairs
        foreach (string typo in new[]
        {
            "{\"tool\":\"write_to_cell\",\"args\":{" +
                "\"sheet\":\"S\",\"adress\":\"A1\"," +
                "\"value\":5}}",
            "{\"tool\":\"write_to_cell\",\"args\":{" +
                "\"shet\":\"S\",\"address\":\"A1\"," +
                "\"value\":5}}",
            "{\"tool\":\"write_to_cell\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"valu\":5}}"
        })
            check(ParsesTo5(typo),
                "cycle13 typo key lands: " +
                typo.Substring(0, Math.Min(40,
                    typo.Length)));
        foreach (string[] beside in new[]
        {
            new[] { "adress", "B2" },
            new[] { "shet", "T" },
            new[] { "valu", "6" }
        })
        {
            string argsJson = beside[0] == "valu"
                ? "{\"sheet\":\"S\",\"address\":\"A1\"," +
                  "\"value\":5,\"valu\":6}"
                : "{\"sheet\":\"S\",\"address\":\"A1\"," +
                  "\"value\":5,\"" + beside[0] + "\":\"" +
                  beside[1] + "\"}";
            var call = ToolCallParser.Parse(
                "{\"tool\":\"write_to_cell\",\"args\":" +
                argsJson + "}");
            check(Error(call) ==
                      "schema:unknown_key:" + beside[0],
                "cycle13 typo beside exact repairs: " +
                beside[0] + " got " + Error(call));
        }
        // Safety-intent keys never silently ignored;
        // benign extras stay permissive.
        foreach (string safety in new[]
        {
            "\"dryRun\":true", "\"overwrite\":false",
            "\"confirm\":false", "\"previewOnly\":true"
        })
        {
            var call = ToolCallParser.Parse(
                "{\"tool\":\"write_to_cell\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"value\":5," + safety + "}}");
            check(Error(call).StartsWith(
                      "schema:unknown_key:",
                      StringComparison.Ordinal),
                "cycle13 safety key repairs: " + safety +
                " got " + Error(call));
        }
        check(ParsesTo5(
                "{\"tool\":\"write_to_cell\",\"args\":{" +
                "\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"value\":5,\"note\":\"hi\"}}"),
            "cycle13 benign extra key still permissive");

        // --- silent no-op format / empty highlight color
        check(SchemaError("highlight_range",
                  "{\"sheet\":\"S\",\"address\":\"A1\"," +
                  "\"color\":\"\"}",
                  "schema:bad_color:color"),
            "cycle13 empty highlight color repairs");
        string formatError;
        check(ToolSchemas.ValidateArguments(
                  "format_range",
                  "{\"sheet\":\"S\",\"address\":\"A1\"," +
                  "\"bold\":true}", out formatError) &&
              ToolSchemas.ValidateArguments(
                  "highlight_range",
                  "{\"sheet\":\"S\",\"address\":\"A1\"}",
                  out formatError),
            "cycle13 real format/default highlight valid");

        // --- circular formulas repair; safe refs valid
        foreach (string circular in new[]
        {
            "=A1+1", "=SUM(A1:A10)", "=SUM(A:A)",
            "=SUM(1:1)", "=S!A1+1", "=$A$1*2"
        })
            check(SchemaError("insert_formula",
                      "{\"sheet\":\"S\",\"address\":\"A1\"," +
                      "\"formula\":\"" + circular + "\"}",
                      "schema:bad_formula:formula:circular"),
                "cycle13 circular formula repairs: " +
                circular);
        foreach (string safe in new[]
        {
            "=SUM(B1:B10)", "=T!A1+1", "=LOG10(B1)",
            "=\"A1\"", "=SUM(A2:A10)"
        })
        {
            string safeError;
            check(ToolSchemas.ValidateArguments(
                      "insert_formula",
                      "{\"sheet\":\"S\",\"address\":\"A1\"," +
                      "\"formula\":\"" +
                      safe.Replace("\"", "\\\"") + "\"}",
                      out safeError),
                "cycle13 safe formula valid: " + safe +
                " err " + safeError);
        }
    }
}
