using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Lane TOOLCALL (weak-model tool calling): envelope key casing,
// JSON comments / unquoted keys, fence-in-string values, a valid
// call after an invalid one, date-like strings in schema
// validation, stringified nested props, whitespace arg keys,
// duplicate-fingerprint respelling, parallel native choice.
public static class ToolCallLaneTests
{
    private static JObject Args(ToolCall call)
    {
        return call == null ? null
            : JObject.Parse(call.ArgumentsJson ?? "{}");
    }

    public static void Run(Action<bool, string> check)
    {
        string error;

        // --- envelope keys are case-insensitive like arg keys ---
        var call = ToolCallParser.Parse(
            "{\"Tool\":\"write_to_cell\",\"Args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}}");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              (int)Args(call)["value"] == 5,
            "toolcall: capitalized Tool/Args envelope parses");
        call = ToolCallParser.Parse(
            "```omnix_tool\n{\"TOOL\":\"read_selection\",\"ARGUMENTS\":{}}\n```");
        check(call != null && call.Name == ToolNames.ReadSelection,
            "toolcall: uppercase TOOL/ARGUMENTS fenced parses");
        call = ToolCallParser.Parse(
            "می‌خوانم:\n```json\n{\"Name\":\"read_selection\",\"Arguments\":{}}\n```");
        check(call != null && call.Name == ToolNames.ReadSelection,
            "toolcall: prose + json fence + Name/Arguments parses");
        check(ToolCallParser.StripProtocolMarkup(
                "{\"Tool\":\"read_range\",\"Args\":{\"address\":\"B1\"}}") == "",
            "toolcall: capitalized bare tool JSON stripped from chat");

        // --- JSON comments / unquoted keys (JS-style weak output) ---
        call = ToolCallParser.Parse(
            "```omnix_tool\n{\"tool\":\"read_selection\", /* now */ \"args\":{}}\n```");
        check(call != null && call.Name == ToolNames.ReadSelection,
            "toolcall: block comment inside call JSON repaired");
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\", // target\n\"address\":\"A1\",\"value\":\"http://x\"}}");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              (string)Args(call)["value"] == "http://x",
            "toolcall: line comment repaired, URL value untouched");
        call = ToolCallParser.Parse(
            "{tool:\"read_selection\",args:{}}");
        check(call != null && call.Name == ToolNames.ReadSelection,
            "toolcall: unquoted keys repaired");
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":\"a /* b */ c\"}}");
        check(call != null &&
              (string)Args(call)["value"] == "a /* b */ c",
            "toolcall: comment markers inside string value preserved");

        // --- fence sequence inside a string value ---
        call = ToolCallParser.Parse(
            "```omnix_tool\n{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":\"```code```\"}}\n```");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              (string)Args(call)["value"] == "```code```",
            "toolcall: triple-backtick inside value does not cut call");

        // --- valid call after an invalid/unknown one ---
        call = ToolCallParser.Parse(
            "{\"tool\":\"bogus_tool\",\"args\":{}} {\"tool\":\"read_selection\",\"args\":{}}");
        check(call != null && call.Name == ToolNames.ReadSelection,
            "toolcall: second bare call used when first unknown");
        call = ToolCallParser.Parse(
            "```omnix_tool\n{\"tool\":\"bogus_tool\",\"args\":{}}\n```\n```omnix_tool\n{\"tool\":\"read_selection\",\"args\":{}}\n```");
        check(call != null && call.Name == ToolNames.ReadSelection,
            "toolcall: second fenced call used when first unknown");

        // --- double-encoded args string ---
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":\"\\\"{\\\\\\\"sheet\\\\\\\":\\\\\\\"S\\\\\\\",\\\\\\\"address\\\\\\\":\\\\\\\"A1\\\\\\\",\\\\\\\"value\\\\\\\":5}\\\"\"}");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall: double-encoded args string unwrapped");

        // --- whitespace-padded arg keys ---
        call = ToolCallParser.NormalizeCall(new ToolCall
        {
            Name = "write_to_cell",
            ArgumentsJson =
                "{\" sheet \":\"S\",\" address\":\"A1\",\"value\":5}"
        });
        check(ToolSchemas.ValidateArguments(call.Name,
                call.ArgumentsJson, out error) &&
              (string)Args(call)["sheet"] == "S",
            "toolcall: whitespace arg keys canonicalized");

        // --- date-like strings stay strings in schema validation ---
        check(ToolSchemas.ValidateArguments(ToolNames.WriteToCell,
                "{\"sheet\":\"2024-01-01\",\"address\":\"A1\",\"value\":\"2024-01-01\"}",
                out error),
            "toolcall: date-like sheet name passes schema");
        check(ToolSchemas.ValidateArguments(ToolNames.CreateDataTable,
                "{\"sheet\":\"S\",\"headers\":[\"2024-01-01\",\"نام\"]}",
                out error),
            "toolcall: date-like header passes schema");

        // --- stringified nested object/array props ---
        call = ToolCallParser.NormalizeCall(new ToolCall
        {
            Name = "submit_execution_plan",
            ArgumentsJson = "{\"steps\":\"[{\\\"id\\\":\\\"a\\\"}]\"}"
        });
        check(ToolSchemas.ValidateArguments(call.Name,
                call.ArgumentsJson, out error),
            "toolcall: stringified steps array unwrapped");
        call = ToolCallParser.NormalizeCall(new ToolCall
        {
            Name = "update_omnix_settings",
            ArgumentsJson = "{\"changes\":\"{\\\"language\\\":\\\"fa\\\"}\"}"
        });
        check(ToolSchemas.ValidateArguments(call.Name,
                call.ArgumentsJson, out error),
            "toolcall: stringified changes object unwrapped");

        // --- optional enum empty/whitespace means omitted ---
        check(ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"sheet\":\"S\",\"part\":\"\"}", out error) &&
              ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"sheet\":\"S\",\"part\":\" cells \"}", out error),
            "toolcall: optional enum empty/padded accepted");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"sheet\":\"S\",\"part\":\"bogus\"}", out error),
            "toolcall: optional enum bogus still rejected");

        // --- duplicate fingerprint respelling ---
        string fp = DuplicateCallBreaker.Fingerprint("write_to_cell",
            "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}");
        check(fp == DuplicateCallBreaker.Fingerprint("write_to_cell",
                "{\"sheet\":\"s\",\"address\":\"$a$1\",\"value\":5}") &&
              fp == DuplicateCallBreaker.Fingerprint("write_to_cell",
                "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5,\"note\":null}"),
            "toolcall: fingerprint address/sheet/null respelling same");
        check(fp != DuplicateCallBreaker.Fingerprint("write_to_cell",
                "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":\"5\"}") &&
              fp != DuplicateCallBreaker.Fingerprint("write_to_cell",
                "{\"sheet\":\"S\",\"address\":\"A2\",\"value\":5}"),
            "toolcall: fingerprint still distinguishes value type/cell");

        // --- more text-protocol wrappers weak models emit ---
        call = ToolCallParser.Parse(
            "~~~omnix_tool\n{\"tool\":\"read_selection\",\"args\":{}}\n~~~");
        check(call != null && call.Name == ToolNames.ReadSelection,
            "toolcall: tilde omnix_tool fence parses");
        call = ToolCallParser.Parse(
            "[tool_call]{\"tool\":\"read_selection\",\"args\":{}}[/tool_call]");
        check(call != null && call.Name == ToolNames.ReadSelection,
            "toolcall: bracket tool_call wrapper parses");
        call = ToolCallParser.Parse(
            "<tool_call name=\"read_selection\">{}</tool_call>");
        check(call != null && call.Name == ToolNames.ReadSelection,
            "toolcall: tool_call name attribute parses");
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell()\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}}");
        check(call != null && call.Name == ToolNames.WriteToCell,
            "toolcall: tool name trailing parens normalized");

        // --- positional args array maps by required schema order ---
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":[\"S\",\"A1\",5]}");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error) &&
              (string)Args(call)["address"] == "A1",
            "toolcall: positional args array mapped");
        call = ToolCallParser.NormalizeCall(new ToolCall
        {
            Name = "add_speaker_notes",
            ArgumentsJson = "[2,\"یادداشت\"]"
        });
        check(ToolSchemas.ValidateArguments(call.Name,
                call.ArgumentsJson, out error),
            "toolcall: native positional args array mapped");
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":[\"S\"]}");
        check(call == null ||
              !ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall: short positional array never guessed");

        // --- unambiguous wrong-type coercions ---
        call = ToolCallParser.NormalizeCall(new ToolCall
        {
            Name = "format_range",
            ArgumentsJson =
                "{\"sheet\":\"S\",\"address\":\"A1\",\"bold\":1,\"italic\":\"yes\",\"wrapText\":\"no\"}"
        });
        check(ToolSchemas.ValidateArguments(call.Name,
                call.ArgumentsJson, out error) &&
              (bool)Args(call)["bold"] &&
              (bool)Args(call)["italic"] &&
              !(bool)Args(call)["wrapText"],
            "toolcall: boolean 1/yes/no canonicalized");

        // --- gateway parallel choice is schema-aware (source) ---
        string root = FindRoot();
        string gateway = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/AiGateway/AiGateway.cs"));
        int parallelAt = gateway.IndexOf(
            "multiple_native_first_executed",
            StringComparison.Ordinal);
        string parallelSlice = parallelAt < 0 ? "" :
            gateway.Substring(Math.Max(0, parallelAt - 1600),
                Math.Min(1600, parallelAt));
        check(parallelSlice.Contains("ValidateArguments"),
            "toolcall: parallel native choice checks schema");

        // --- cycle2: fence body suffixes/prose/two objects ---
        foreach (string reply in new[]
        {
            "```omnix_tool json\n{\"tool\":\"read_selection\",\"args\":{}}\n```",
            "```omnix_tool:\n{\"tool\":\"read_selection\",\"args\":{}}\n```",
            "```omnix_tool\n{\"tool\":\"read_selection\",\"args\":{}};\n```",
            "```omnix_tool\n{\"tool\":\"read_selection\",\"args\":{}}\nDone.\n```",
            "```omnix_tool\n{\"tool\":\"bogus\",\"args\":{}}\n{\"tool\":\"read_selection\",\"args\":{}}\n```",
            "```omnix_tool\n<invoke name=\"read_selection\"></invoke>\n```"
        })
        {
            call = ToolCallParser.Parse(reply);
            check(call != null &&
                  call.Name == ToolNames.ReadSelection,
                "toolcall cycle2: fence body variant parses: " +
                reply.Substring(0, Math.Min(24, reply.Length)));
        }

        // --- cycle2: split/flat/single-key envelopes ---
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\"},\"value\":5}");
        check(call != null && (int)Args(call)["value"] == 5 &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall cycle2: flat field beside args fills gap");
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":1},\"value\":5}");
        check(call != null && (int)Args(call)["value"] == 1,
            "toolcall cycle2: args win over flat conflict");
        call = ToolCallParser.Parse("{\"write_to_cell\":[\"S\",\"A1\",5]}");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall cycle2: single-key positional array parses");
        call = ToolCallParser.Parse(
            "{\"write_to_cell\":\"{\\\"sheet\\\":\\\"S\\\",\\\"address\\\":\\\"A1\\\",\\\"value\\\":5}\"}");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall cycle2: single-key stringified args parses");
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}}}");
        check(call != null &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall cycle2: nested args.args unwrapped");
        call = ToolCallParser.NormalizeCall(new ToolCall
        {
            Name = "write_to_cell",
            ArgumentsJson = "{\"value\":5}"
        });
        check(!ToolSchemas.ValidateArguments(call.Name,
                call.ArgumentsJson, out error),
            "toolcall cycle2: sole legitimate value not unwrapped");

        // --- cycle2: XML body dialects ---
        call = ToolCallParser.Parse(
            "<invoke name=\"write_to_cell\">{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}</invoke>");
        check(call != null &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall cycle2: invoke JSON body parses");
        call = ToolCallParser.Parse(
            "<tool name=\"write_to_cell\"><sheet>S</sheet><address>A1</address><value>5</value></tool>");
        check(call != null && (int)Args(call)["value"] == 5 &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall cycle2: named-tag child elements parse");
        call = ToolCallParser.Parse(
            "<｜tool▁calls▁begin｜><｜tool▁call▁begin｜>function<｜tool▁sep｜>write_to_cell\n```json\n{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}\n```<｜tool▁call▁end｜><｜tool▁calls▁end｜>");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall cycle2: DeepSeek special-token call parses");
        check(ToolCallParser.StripProtocolMarkup(
                "<｜tool▁call▁begin｜>function<｜tool▁sep｜>bogus\n{}\n<｜tool▁call▁end｜>") == "",
            "toolcall cycle2: DeepSeek markup stripped from chat");

        // --- cycle2: address string / R1C1 / bad address ---
        call = ToolCallParser.Parse(
            "{\"tool\":\"read_range\",\"args\":\"اجناس!A4:I4\"}");
        check(call != null &&
              call.Name == ToolNames.ReadDocumentSection &&
              (string)Args(call)["sheet"] == "اجناس" &&
              (int)Args(call)["columns"] == 9,
            "toolcall cycle2: read_range bare address string");
        call = ToolCallParser.Parse(
            "{\"tool\":\"read_range\",\"args\":{\"sheet\":\"S\",\"address\":\"R4C1:R4C9\"}}");
        check(call != null && (int)Args(call)["row"] == 4 &&
              (int)Args(call)["columns"] == 9,
            "toolcall cycle2: R1C1 address converted");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"sheet\":\"S\",\"address\":\"MyRange\"}",
                out error) && error == "schema:bad_address:address",
            "toolcall cycle2: unparseable sole address rejected, no silent A1 read");
        check(ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"sheet\":\"S\",\"row\":2,\"column\":1,\"address\":\"MyRange\"}",
                out error),
            "toolcall cycle2: address beside coordinates stays extra");

        // --- cycle2: native args cleanup + repair ---
        call = ToolCallParser.NormalizeCall(new ToolCall
        {
            Name = "write_to_cell",
            ArgumentsJson =
                "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}; done"
        });
        check(ToolSchemas.ValidateArguments(call.Name,
                call.ArgumentsJson, out error),
            "toolcall cycle2: native args trailing prose extracted");
        call = ToolCallParser.NormalizeCall(new ToolCall
        {
            Name = "write_to_cell",
            ArgumentsJson =
                "[{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}]"
        });
        check(ToolSchemas.ValidateArguments(call.Name,
                call.ArgumentsJson, out error),
            "toolcall cycle2: native one-object array unwrapped");
        call = ToolCallParser.NormalizeCall(new ToolCall
        {
            Name = "write_to_cell",
            ArgumentsJson = "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5"
        });
        check(!ToolSchemas.ValidateArguments(call.Name,
                call.ArgumentsJson, out error),
            "toolcall cycle2: truncated native write never salvaged");
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":+5}}");
        check(call != null && (int)Args(call)["value"] == 5,
            "toolcall cycle2: unary-plus number repaired");
        call = ToolCallParser.Parse("read_selection();");
        check(call != null && call.Name == ToolNames.ReadSelection,
            "toolcall cycle2: function call trailing semicolon");
        call = ToolCallParser.Parse(
            "write_to_cell(sheet: 'S', address: 'A1', value: 5)");
        check(call != null &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall cycle2: colon kwargs parse");

        // --- cycle2: whole-reply strip variants ---
        foreach (string reply in new[]
        {
            "{\"tool\":\"read_selection\",\"args\":{}};",
            "\uFEFF{\"tool\":\"read_selection\",\"args\":{}}",
            "\u202A{\"tool\":\"read_selection\",\"args\":{}}\u202C",
            "{\"tool\":123,\"args\":{}}",
            "[{\"tool\":\"read_selection\",\"args\":{}}]",
            "[TOOL_CALLS] {\"tool\":\"read_selection\",\"args\":{}}",
            "{“tool”:“read_selection”,“args”:{}}",
            "{\"write_to_cell\":[\"S\",\"A1\",5]}"
        })
            check(ToolCallParser.StripProtocolMarkup(reply) == "",
                "toolcall cycle2: whole-reply protocol stripped: " +
                reply.Substring(0, Math.Min(20, reply.Length)));
        check(ToolCallParser.StripProtocolMarkup(
                "{\"address\":\"A1\",\"value\":5}") != "",
            "toolcall cycle2: answer JSON still not eaten");

        // --- cycle2: host-scoped native schemas (prompt size) ---
        int fullChars = ToolSchemas.BuildOpenAiTools()
            .ToString(Newtonsoft.Json.Formatting.None).Length;
        foreach (HostType host in new[]
                 { HostType.Excel, HostType.Word,
                   HostType.PowerPoint })
        {
            List<string> names = ToolSchemas.NamesForHost(host);
            int chars = ToolSchemas.BuildOpenAiTools(names)
                .ToString(Newtonsoft.Json.Formatting.None).Length;
            check(chars < fullChars && names.Count >= 18,
                "toolcall cycle2: " + host + " schemas " + chars +
                " < full " + fullChars + " chars");
        }
        check(ToolSchemas.NamesForHost(HostType.Excel)
                .Contains(ToolNames.WriteToCell) &&
              !ToolSchemas.NamesForHost(HostType.Excel)
                .Contains(ToolNames.InsertSlide) &&
              ToolSchemas.NamesForHost(HostType.Word)
                .Contains(ToolNames.RewriteSelectedText) &&
              !ToolSchemas.NamesForHost(HostType.Word)
                .Contains(ToolNames.BuildDatabase) &&
              ToolSchemas.NamesForHost(HostType.PowerPoint)
                .Contains(ToolNames.InsertSlide) &&
              ToolSchemas.NamesForHost(HostType.Excel)
                .Contains(ToolNames.SubmitExecutionPlan),
            "toolcall cycle2: host schema scoping exact");
        string gatewayText = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/AiGateway/AiGateway.cs"));
        check(gatewayText.Contains("NamesForHost(hostAdapter.Host)"),
            "toolcall cycle2: gateway offers host-scoped schemas");

        // --- cycle3: GLM / Qwen-Coder / Kimi / ReAct / Harmony ---
        call = ToolCallParser.Parse(
            "<tool_call>write_to_cell\n<arg_key>sheet</arg_key>\n<arg_value>S</arg_value>\n<arg_key>address</arg_key>\n<arg_value>A1</arg_value>\n<arg_key>value</arg_key>\n<arg_value>5</arg_value>\n</tool_call>");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall cycle3: GLM arg_key/arg_value parses");
        call = ToolCallParser.Parse(
            "<function=write_to_cell>\n<parameter=sheet>S</parameter>\n<parameter=address>A1</parameter>\n<parameter=value>5</parameter>\n</function>");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall cycle3: Qwen-Coder parameter=key parses");
        call = ToolCallParser.Parse(
            "<|tool_calls_section_begin|><|tool_call_begin|> functions.write_to_cell:0 <|tool_call_argument_begin|> {\"sheet\":\"S\",\"address\":\"A1\",\"value\":5} <|tool_call_end|><|tool_calls_section_end|>");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error) &&
              ToolCallParser.StripProtocolMarkup(
                  "متن <|tool_calls_section_begin|><|tool_call_begin|> functions.write_to_cell:0 <|tool_call_argument_begin|> {\"sheet\":\"S\"} <|tool_call_end|><|tool_calls_section_end|> پایان")
                  .IndexOf("tool_call") < 0,
            "toolcall cycle3: Kimi section parses and strips");
        call = ToolCallParser.Parse(
            "Thought: write it.\nAction: write_to_cell\nAction Input: {\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error) &&
              ToolCallParser.StripProtocolMarkup(
                  "Thought: write it.\nAction: write_to_cell\nAction Input: {\"sheet\":\"S\"}")
                  == "Thought: write it.",
            "toolcall cycle3: ReAct text parses, strip keeps thought");
        call = ToolCallParser.Parse(
            "{\"action\":\"write_to_cell\",\"action_input\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}}");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error) &&
              ToolCallParser.StripProtocolMarkup(
                  "{\"action\":\"write_to_cell\",\"action_input\":{}}") == "",
            "toolcall cycle3: ReAct action/action_input object");
        check(ToolCallParser.Parse(
                "{\"action\":\"delete\",\"price\":5}") == null,
            "toolcall cycle3: bare action answer JSON not a call");
        call = ToolCallParser.Parse(
            "<|channel|>commentary<|message|>Writing.<|end|><|start|>assistant to=functions.write_to_cell<|channel|>commentary<|message|>{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}<|call|>");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall cycle3: Harmony recipient call parses");

        // --- cycle3: nested envelopes parse + strip whole reply ---
        foreach (string reply in new[]
        {
            "{\"function_call\":{\"name\":\"write_to_cell\",\"arguments\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}}}",
            "{\"tool_call\":{\"name\":\"write_to_cell\",\"arguments\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}}}",
            "{\"tool_calls\":[{\"name\":\"write_to_cell\",\"arguments\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}}]}",
            "{\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":\"write_to_cell\",\"arguments\":\"{\\\"sheet\\\":\\\"S\\\",\\\"address\\\":\\\"A1\\\",\\\"value\\\":5}\"}}"
        })
        {
            call = ToolCallParser.Parse(reply);
            check(call != null &&
                  call.Name == ToolNames.WriteToCell &&
                  ToolSchemas.ValidateArguments(call.Name,
                      call.ArgumentsJson, out error) &&
                  ToolCallParser.StripProtocolMarkup(reply) == "",
                "toolcall cycle3: nested envelope parses+strips: " +
                reply.Substring(0, Math.Min(24, reply.Length)));
        }

        // --- cycle3: sheet-qualified range ends + fullwidth ---
        call = ToolCallParser.Parse(
            "{\"tool\":\"read_range\",\"args\":{\"address\":\"اجناس!A4:اجناس!I4\"}}");
        check(call != null &&
              (string)Args(call)["sheet"] == "اجناس" &&
              (int)Args(call)["column"] == 1 &&
              (int)Args(call)["columns"] == 9,
            "toolcall cycle3: Sheet!A4:Sheet!I4 exact range");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"address\":\"اجناس!A4:فروش!I4\"}", out error),
            "toolcall cycle3: two-sheet 3-D range rejected");
        call = ToolCallParser.Parse(
            "{\"tool\":\"read_range\",\"args\":{\"sheet\":\"S\",\"address\":\"A1：B2\"}}");
        check(call != null && (int)Args(call)["rows"] == 2 &&
              (int)Args(call)["columns"] == 2,
            "toolcall cycle3: fullwidth colon address");

        // --- cycle3: bare NaN/Infinity never literal text ---
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":NaN}}");
        check(call == null || string.IsNullOrEmpty(call.Name) ||
              !ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall cycle3: bare NaN rejected into repair");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.WriteToCell,
                "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":-Infinity}",
                out error) &&
              ToolSchemas.ValidateArguments(
                ToolNames.WriteToCell,
                "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":\"NaN\"}",
                out error),
            "toolcall cycle3: native -Infinity rejected, quoted NaN literal");

        // --- cycle3: host-scoped schema props (prompt size) ---
        string excelSchemas = ToolSchemas.BuildOpenAiTools(
                ToolSchemas.NamesForHost(HostType.Excel))
            .ToString(Newtonsoft.Json.Formatting.None);
        string wordSchemas = ToolSchemas.BuildOpenAiTools(
                ToolSchemas.NamesForHost(HostType.Word))
            .ToString(Newtonsoft.Json.Formatting.None);
        check(excelSchemas.Length < 14500 &&
              !excelSchemas.Contains("\"paragraphs\"") &&
              !excelSchemas.Contains("\"slides\"") &&
              !excelSchemas.Contains("\"story\"") &&
              wordSchemas.Contains("\"paragraphs\"") &&
              !wordSchemas.Contains("\"sheet\""),
            "toolcall cycle3: Excel schemas " +
            excelSchemas.Length + " chars, host props only");
        check(ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"story\":\"main\",\"start\":0}",
                out error),
            "toolcall cycle3: validation still sees full catalog");

        // --- cycle4: ReAct nested/same-line, new markers ---
        string flatArgs =
            "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}";
        call = ToolCallParser.Parse(
            "Thought: x\nAction: write_to_cell\n" +
            "Action Input: {\"sheet\":\"S\"," +
            "\"address\":\"A1\",\"value\":{\"a\":1}}");
        check(call != null &&
              call.Name == ToolNames.WriteToCell &&
              Args(call)["value"]["a"] != null,
            "toolcall cycle4: ReAct nested args balanced");
        call = ToolCallParser.Parse(
            "Action: write_to_cell Action Input: " + flatArgs);
        check(call != null &&
              call.Name == ToolNames.WriteToCell,
            "toolcall cycle4: ReAct same-line parses");
        foreach (string marked in new[]
        {
            "<|tool_call|>[{\"name\":\"write_to_cell\"," +
                "\"arguments\":" + flatArgs + "}]",
            "<|action_start|><|plugin|>{\"name\":" +
                "\"write_to_cell\",\"parameters\":" +
                flatArgs + "}<|action_end|>",
            "```tool_code\nwrite_to_cell(sheet='S', " +
                "address='A1', value=5)\n```",
            "<|tool_calls_start|>[{\"name\":" +
                "\"write_to_cell\",\"arguments\":" +
                flatArgs + "}]<|tool_calls_end|>",
            "Action: ```json\n[{\"tool_name\":" +
                "\"write_to_cell\",\"parameters\":" +
                flatArgs + "}]\n```"
        })
        {
            call = ToolCallParser.Parse(marked);
            check(call != null &&
                  call.Name == ToolNames.WriteToCell &&
                  (int)Args(call)["value"] == 5,
                "toolcall cycle4: marked dialect parses " +
                marked.Substring(0, 18));
            check(ToolCallParser.StripProtocolMarkup(
                    marked.Replace("write_to_cell", "bogus"))
                    .IndexOf("bogus",
                        StringComparison.Ordinal) < 0,
                "toolcall cycle4: marked dialect stripped " +
                marked.Substring(0, 18));
        }

        // --- cycle4: envelope/args respellings ---
        foreach (string envelope in new[]
        {
            "{\"tool\":\"write_to_cell\",\"kwargs\":" +
                flatArgs + "}",
            "{\"tool\":\"write_to_cell\",\"payload\":" +
                flatArgs + "}",
            "{\"tool\":\"write_to_cell\",\"args\":" +
                "[[\"sheet\",\"S\"],[\"address\",\"A1\"]," +
                "[\"value\",5]]}",
            "{\"tool\":\"write_to_cell\",\"args\":" +
                "\"sheet=S&address=A1&value=5\"}",
            "{\"type\":\"tool_use\",\"id\":\"x\"," +
                "\"name\":\"write_to_cell\",\"input\":" +
                flatArgs + "}"
        })
        {
            call = ToolCallParser.Parse(envelope);
            check(call != null &&
                  call.Name == ToolNames.WriteToCell &&
                  ToolSchemas.ValidateArguments(call.Name,
                      call.ArgumentsJson, out error) &&
                  Args(call)["type"] == null &&
                  Args(call)["id"] == null,
                "toolcall cycle4: envelope respelling " +
                envelope.Substring(0, 24));
        }
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":" +
            "{\"sheetName\":\"S\",\"cellAddress\":\"A1\"," +
            "\"cellValue\":5}}");
        check(call != null &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall cycle4: camel arg keys canonicalized");
        call = ToolCallParser.Parse(
            "{\"tool\":\"read_range\",\"args\":" +
            "{\"sheetName\":\"S\"," +
            "\"rangeAddress\":\"A1:B2\"}}");
        check(call != null &&
              call.Name == ToolNames.ReadDocumentSection &&
              (int)Args(call)["rows"] == 2 &&
              (string)Args(call)["sheet"] == "S",
            "toolcall cycle4: rangeAddress read coordinates");

        // --- cycle4: XML attribute/child args ---
        foreach (string xml in new[]
        {
            "<tool_call name=\"write_to_cell\" sheet=\"S\" " +
                "address=\"A1\" value=\"5\"/>",
            "<invoke name=\"write_to_cell\" sheet=\"S\" " +
                "address=\"A1\" value=\"5\"></invoke>",
            "<tool_call><name>write_to_cell</name>" +
                "<sheet>S</sheet><address>A1</address>" +
                "<value>5</value></tool_call>"
        })
        {
            call = ToolCallParser.Parse(xml);
            check(call != null &&
                  call.Name == ToolNames.WriteToCell &&
                  (int)Args(call)["value"] == 5,
                "toolcall cycle4: XML args form " +
                xml.Substring(0, 18));
        }

        // --- cycle4: function-style respellings ---
        call = ToolCallParser.Parse(
            "write_to_cell(sheet='S', address='A1', " +
            "value='''hello''')");
        check(call != null &&
              (string)Args(call)["value"] == "hello",
            "toolcall cycle4: triple-quoted value unmangled");
        call = ToolCallParser.Parse(
            "write_to_cell(**" + flatArgs + ")");
        check(call != null && (int)Args(call)["value"] == 5,
            "toolcall cycle4: **dict unpack parses");
        call = ToolCallParser.Parse(
            "[[write_to_cell(sheet='S', address='A1', value=5)]]");
        check(call != null && call.Name == ToolNames.WriteToCell,
            "toolcall cycle4: double-bracket call parses");
        check(ToolCallParser.Parse(
                "write_to_cell(sheet='S', address='A1', " +
                "value=f'{5}')") == null,
            "toolcall cycle4: f-string interpolation rejected");

        // --- cycle4: YAML / named-JSON / prose prefix ---
        call = ToolCallParser.Parse(
            "tool: write_to_cell\nargs:\n  sheet: S\n" +
            "  address: A1\n  value: 5");
        check(call != null && (int)Args(call)["value"] == 5,
            "toolcall cycle4: YAML call parses");
        call = ToolCallParser.Parse(
            "**write_to_cell** " + flatArgs);
        check(call != null && call.Name == ToolNames.WriteToCell,
            "toolcall cycle4: bold named-JSON parses");
        call = ToolCallParser.Parse(
            "## Tool: write_to_cell\n```json\n" +
            flatArgs + "\n```");
        check(call != null && call.Name == ToolNames.WriteToCell,
            "toolcall cycle4: heading named-JSON parses");
        call = ToolCallParser.Parse(
            "tool=write_to_cell args=" + flatArgs);
        check(call != null && call.Name == ToolNames.WriteToCell,
            "toolcall cycle4: equals envelope parses");
        call = ToolCallParser.Parse(
            "حالا می‌نویسم: write_to_cell(sheet='S', " +
            "address='A1', value=5)");
        check(call != null && call.Name == ToolNames.WriteToCell,
            "toolcall cycle4: Dari prose-colon call parses");

        // --- cycle4: JSON respellings ---
        call = ToolCallParser.Parse(
            "｛\"tool\"：\"write_to_cell\",\"args\":" +
            flatArgs + "｝");
        check(call != null && call.Name == ToolNames.WriteToCell,
            "toolcall cycle4: fullwidth JSON punctuation");
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\";\"args\":" +
            "{\"sheet\":\"S\",\"address\":\"A1\"," +
            "\"value\":1_000}}");
        check(call != null && (int)Args(call)["value"] == 1000,
            "toolcall cycle4: semicolon + underscore number");

        // --- cycle4: whole-reply protocol strip ---
        check(ToolCallParser.StripProtocolMarkup(
                "write_to_cell(sheet='S', address='A1', " +
                "value=5)") == "" &&
              ToolCallParser.StripProtocolMarkup(
                "{\"tool\":\"bogus\",\"args\":{}} " +
                "{\"tool\":\"write_to_cell\",\"args\":" +
                flatArgs + "}") == "" &&
              ToolCallParser.StripProtocolMarkup(
                "{\"answer\":42}") == "{\"answer\":42}",
            "toolcall cycle4: whole-reply call stripped, " +
            "answer JSON kept");

        // --- cycle5: tool_input envelope, Dari digits, ZWNJ name ---
        var ti = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"tool_input\":" +
            "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}}");
        check(ti != null && ti.Name == "write_to_cell" &&
              ti.ArgumentsJson.Contains("\"value\":5") &&
              !ti.ArgumentsJson.Contains("tool_input"),
            "toolcall cycle5: LangChain tool_input unwrapped");
        var dari = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":" +
            "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":۵۰۰۰}}");
        check(dari != null &&
              dari.ArgumentsJson.Contains("5000"),
            "toolcall cycle5: bare Dari digits parse as number");
        check(ToolNames.Normalize("write\u200c_to_cell") ==
              "write_to_cell",
            "toolcall cycle5: ZWNJ in tool name normalized");
        // --- cycle4: schema size ratchet ---
        check(excelSchemas.Length < 13000 &&
              !excelSchemas.Contains("One call per turn"),
            "toolcall cycle4: Excel schemas " +
            excelSchemas.Length + " chars");
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null &&
               !File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            dir = dir.Parent;
        if (dir == null)
            throw new InvalidOperationException("repo root not found");
        return dir.FullName;
    }
}
