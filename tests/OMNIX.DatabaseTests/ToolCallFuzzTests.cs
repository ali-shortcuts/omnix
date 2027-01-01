using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Tools;

// Lane TOOLCALL FUZZ: deterministic malformed-variant fuzz over the
// weak-model text tool-call parser/repair/schema path. Invariants for
// every generated input: Parse/Normalize/Strip/Validate never throw,
// never hang (whole sweep time-boxed), a whitelisted schema-valid
// call always carries a bounded JSON-object ArgumentsJson, and a
// salvaged-truncated write is always flagged (gateway rejects it).
// Plus targeted regressions for the bugs the sweep found.
public static class ToolCallFuzzTests
{
    private static int _count;
    private static int _violations;
    private static string _firstViolation;

    private static void Invariant(string input)
    {
        _count++;
        try
        {
            ToolCall call = ToolCallParser.Parse(input);
            string stripped = ToolCallParser.StripProtocolMarkup(input);
            string rawStripped = ToolCallParser.StripRawToolXml(input);
            ToolCallParser.ContainsRawToolXml(input);
            if (stripped == null || rawStripped == null)
                Violate(input, "strip returned null");
            if (call == null) return;
            call = ToolCallParser.NormalizeCall(call);
            if (call == null) { Violate(input, "normalize null"); return; }
            if (!ToolNames.IsWhitelisted(call.Name)) return;
            string error;
            bool valid = ToolSchemas.ValidateArguments(
                call.Name, call.ArgumentsJson, out error);
            if (!valid) return;
            // Schema-valid whitelisted call: args must be a JSON
            // object the executor can read identically.
            JObject args = JObject.Parse(call.ArgumentsJson ?? "{}");
            if (args == null) Violate(input, "valid but args not object");
            if ((call.ArgumentsJson ?? "").Length > 64 * 1024 &&
                !call.SalvagedTruncated)
            {
                // Gateway caps at 64K and repairs; parser must not
                // hand it an unbounded blob to copy around either.
                Violate(input, "valid args over gateway cap");
            }
        }
        catch (Exception ex)
        {
            Violate(input, "threw " + ex.GetType().Name);
        }
    }

    private static void Violate(string input, string why)
    {
        _violations++;
        if (_firstViolation == null)
            _firstViolation = why + " :: " +
                (input.Length <= 160 ? input
                    : input.Substring(0, 160) + "...len=" + input.Length);
    }

    public static void Run(Action<bool, string> check)
    {
        _count = 0; _violations = 0; _firstViolation = null;
        var watch = Stopwatch.StartNew();
        var rng = new Random(20270101);

        string[] seeds =
        {
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"گزارش\",\"address\":\"B2\",\"value\":42}}",
            "{\"tool\":\"read_selection\",\"args\":{}}",
            "{\"name\":\"create_data_table\",\"arguments\":{\"sheet\":\"S\",\"headers\":[\"نام\",\"قیمت\"],\"rows\":[[\"a\",1],[\"b\",2]]}}",
            "{\"address\":\"B1:B16\"}",
            "{\"sheet\":\"گزارش\",\"range\":\"A1:C9\"}",
            "write_to_cell(sheet='S', address='A1', value='کد محصول')",
            "<invoke name=\"write_to_cell\"><parameter name=\"sheet\">S</parameter><parameter name=\"address\">A1</parameter><parameter name=\"value\">5</parameter></invoke>",
            "<function=read_selection>{}</function>",
            "[TOOL_CALLS] [{\"name\":\"read_selection\",\"arguments\":{}}]",
            "{\"tool\":\"format_range\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"bold\":true,\"fontSize\":12}}",
        };
        string[] wrappers =
        {
            "{0}",
            "```omnix_tool\n{0}\n```",
            "```json\n{0}\n```",
            "```\n{0}\n```",
            "~~~omnix_tool\n{0}\n~~~",
            "<tool_call>{0}</tool_call>",
            "[tool_call]{0}[/tool_call]",
            "حتماً، این کار را انجام می‌دهم:\n{0}\nتمام شد.",
            "در حال نوشتن در سلول هستم {0} لطفاً صبر کنید",
            "Here is the call:\n{0}",
            "```omnix_tool\n{0}",
            "{0}\n```",
        };

        foreach (string seed in seeds)
        foreach (string wrapper in wrappers)
            Invariant(string.Format(wrapper, seed));

        // Truncation at every 3rd position, plain and fenced.
        foreach (string seed in seeds)
        {
            for (int cut = 0; cut <= seed.Length; cut += 3)
            {
                Invariant(seed.Substring(0, cut));
                Invariant("```omnix_tool\n" + seed.Substring(0, cut));
                Invariant("متن دری پیش از فراخوانی " +
                    seed.Substring(0, cut));
            }
        }

        // Random single/multi mutations of seeds.
        const string alphabet =
            "{}[]\",:'`<>|=\\/ \n\t0123456789truefalsn._-گزارشab";
        for (int i = 0; i < 6000; i++)
        {
            string seed = seeds[rng.Next(seeds.Length)];
            var sb = new StringBuilder(seed);
            int edits = 1 + rng.Next(6);
            for (int e = 0; e < edits && sb.Length > 0; e++)
            {
                int pos = rng.Next(sb.Length);
                switch (rng.Next(5))
                {
                    case 0: sb.Remove(pos, 1); break;
                    case 1: sb.Insert(pos, alphabet[rng.Next(alphabet.Length)]); break;
                    case 2: sb[pos] = alphabet[rng.Next(alphabet.Length)]; break;
                    case 3:
                        int len = Math.Min(1 + rng.Next(12), sb.Length - pos);
                        sb.Insert(pos, sb.ToString(pos, len));
                        break;
                    default:
                        if (pos + 1 < sb.Length)
                        { char t = sb[pos]; sb[pos] = sb[pos + 1]; sb[pos + 1] = t; }
                        break;
                }
            }
            string mutated = sb.ToString();
            if (i % 3 == 0)
                mutated = "```omnix_tool\n" + mutated + "\n```";
            else if (i % 3 == 1)
                mutated = "انجام می‌شود: " + mutated;
            Invariant(mutated);
        }

        // Wrong types / duplicate keys / nested / bare shapes.
        string[] shapes =
        {
            "{\"tool\":123,\"args\":{}}",
            "{\"tool\":null,\"args\":{}}",
            "{\"tool\":[\"write_to_cell\"],\"args\":{}}",
            "{\"tool\":{\"name\":\"write_to_cell\"},\"args\":{}}",
            "{\"tool\":\"write_to_cell\",\"args\":\"S,A1,5\"}",
            "{\"tool\":\"write_to_cell\",\"args\":5}",
            "{\"tool\":\"write_to_cell\",\"args\":true}",
            "{\"tool\":\"write_to_cell\",\"args\":[[\"S\",\"A1\",5]]}",
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":[\"S\"],\"address\":{\"cell\":\"A1\"},\"value\":{\"x\":1}}}",
            "{\"tool\":\"write_to_cell\",\"tool\":\"read_selection\",\"args\":{}}",
            "{\"tool\":\"read_selection\",\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}}",
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"sheet\":\"T\",\"address\":\"A1\",\"value\":1,\"value\":2}}",
            "{\"tool\":\"write_to_cell\",\"args\":{\"Sheet\":\"A\",\"SHEET\":\"B\",\"address\":\"A1\",\"value\":5}}",
            "{\"address\":\"A1\",\"range\":\"B2\",\"sheet\":\"S\"}",
            "{\"address\":123}",
            "{\"address\":\"A1\",\"sheet\":123}",
            "{\"address\":\"\"}",
            "{\"address\":\"XFE1048577\"}",
            "{\"address\":\"B۱۶\"}",
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":1e999}}",
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":NaN}}",
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":Infinity}}",
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":-0.0}}",
            "{\"tool\":\"format_range\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"fontSize\":\"۱۲\"}}",
            "{\"tool\":\"format_range\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"bold\":\"بله\"}}",
            "{'tool':'write_to_cell','args':{'sheet':'S','address':'A1','value':'don\\'t'}}",
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":don't}}",
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":True}}",
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":None}}",
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":undefined}}",
            "write_to_cell('S', 'A1', 5)",
            "write_to_cell(sheet='S', sheet='T', address='A1', value=5)",
            "write_to_cell(sheet='S', address='A1', value=[1,[2,[3]]])",
            "<tool name=\"write_to_cell\">{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5",
            "<function name=\"write_to_cell\">{\"sheet\":\"S\"",
            "<tool_use name=\"read_selection\">{\"sheet\":\"S\"",
            "&lt;invoke name=&quot;read_selection&quot;&gt;&lt;/invoke&gt;",
            "{\"tool\":\"write_to_cell\",\"args\":\"[\\\"S\\\",\\\"A1\\\",5]\"}",
            "{\"tool\":\"write_to_cell\",\"args\":\"{\\\"sheet\\\":\\\"S\\\",\\\"address\\\":\\\"A1\\\",\\\"value\\\":5}\"}",
            "\uFEFF{\"tool\":\"read_selection\",\"args\":{}}",
            "{\"tool\":\"read\u200b_selection\",\"args\":{}}",
            "{\"tool\":\"functions.write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}}",
            "{\"tool\":\"writeToCell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}}",
            "{\"tool\":\"WRITE-TO-CELL\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}}",
        };
        foreach (string shape in shapes) Invariant(shape);

        // Depth / size stress (must stay bounded, never crash/hang).
        Invariant("write_to_cell(sheet='S', address='A1', value=" +
            new string('[', 2000) + new string(']', 2000) + ")");
        Invariant("write_to_cell(sheet='S', address='A1', value=" +
            NestedDict(2000) + ")");
        Invariant("[TOOL_CALLS] [" + new string('[', 5000) +
            new string(']', 5000) + "]");
        Invariant("{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":\"" +
            new string('x', 200000) + "\"}}");
        Invariant(new string('{', 100000));
        Invariant(new string('[', 100000));
        Invariant(Repeat("<invoke name=\"read_selection\">", 5000));
        Invariant(Repeat("```omnix_tool\n{\"tool\":\"bogus\",\"args\":{}}\n", 2000));
        Invariant(Repeat("<parameter name=\"x\">v", 5000));
        Invariant("{\"tool\":\"" + new string('a', 100000) +
            "\",\"args\":{}}");
        var manyParams = new StringBuilder(
            "<invoke name=\"write_to_cell\">");
        for (int i = 0; i < 20000; i++)
            manyParams.Append("<parameter name=\"k").Append(i)
                .Append("\">v</parameter>");
        manyParams.Append("</invoke>");
        Invariant(manyParams.ToString());

        watch.Stop();
        Console.WriteLine("toolcall-fuzz: " + _count +
            " inputs, " + _violations + " violations, " +
            watch.ElapsedMilliseconds + "ms" +
            (_firstViolation == null ? "" : " first: " + _firstViolation));
        check(_violations == 0,
            "toolcall-fuzz: " + _count + " malformed variants, no crash/hang/silent-write invariant violation" +
            (_firstViolation == null ? "" : " (" + _firstViolation + ")"));
        check(watch.ElapsedMilliseconds < 30000,
            "toolcall-fuzz: sweep time-boxed (" +
            watch.ElapsedMilliseconds + "ms)");

        Targeted(check);
    }

    private static string Repeat(string text, int times)
    {
        var sb = new StringBuilder(text.Length * times);
        for (int i = 0; i < times; i++) sb.Append(text);
        return sb.ToString();
    }

    private static string NestedDict(int depth)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < depth; i++) sb.Append("{'a':");
        sb.Append("1");
        for (int i = 0; i < depth; i++) sb.Append('}');
        return sb.ToString();
    }

    private static void Targeted(Action<bool, string> check)
    {
        string error;

        // Positional function-style call maps by required schema
        // order, exactly like positional args arrays.
        var call = ToolCallParser.Parse("write_to_cell('S', 'A1', 5)");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall-fuzz: positional function-style call mapped");
        call = ToolCallParser.Parse("write_to_cell('S', 'A1')");
        check(call == null ||
              !ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall-fuzz: short positional function call never guessed");

        // Stringified positional args array unwraps + maps, both
        // text protocol and native NormalizeCall.
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":\"[\\\"S\\\",\\\"A1\\\",5]\"}");
        check(call != null &&
              ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall-fuzz: stringified positional args mapped (text)");
        call = ToolCallParser.NormalizeCall(new ToolCall
        {
            Name = "write_to_cell",
            ArgumentsJson = "\"[\\\"S\\\",\\\"A1\\\",5]\""
        });
        check(ToolSchemas.ValidateArguments(call.Name,
                call.ArgumentsJson, out error),
            "toolcall-fuzz: stringified positional args mapped (native)");
        call = ToolCallParser.NormalizeCall(new ToolCall
        {
            Name = "write_to_cell",
            ArgumentsJson =
                "\"{\\\"sheet\\\":\\\"S\\\",\\\"address\\\":\\\"A1\\\",\\\"value\\\":5}\""
        });
        check(ToolSchemas.ValidateArguments(call.Name,
                call.ArgumentsJson, out error),
            "toolcall-fuzz: stringified args object unwrapped (native)");

        // Truncated named-tag write: salvaged + flagged so the
        // gateway repair turn runs; never null-and-leaked to chat.
        call = ToolCallParser.Parse(
            "<tool name=\"write_to_cell\">{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              call.SalvagedTruncated,
            "toolcall-fuzz: truncated named-tag write flagged salvaged");
        check(ToolCallParser.StripProtocolMarkup(
                "<tool name=\"write_to_cell\">{\"sheet\":\"S\"}</tool>") == "",
            "toolcall-fuzz: named-tag tool block stripped from chat");

        // Repair must never invent a value out of an apostrophe:
        // value:don't is malformed, not a write of a mangled string.
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":don't}}");
        check(call == null ||
              !ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall-fuzz: apostrophe value never repaired into a write");

        // [TOOL_CALLS] keeps date-like strings literal.
        call = ToolCallParser.Parse(
            "[TOOL_CALLS] [{\"name\":\"write_to_cell\",\"arguments\":{\"sheet\":\"2024-01-01\",\"address\":\"A1\",\"value\":\"2024-01-01\"}}]");
        check(call != null &&
              (string)JObject.Parse(call.ArgumentsJson)["value"] ==
                  "2024-01-01",
            "toolcall-fuzz: TOOL_CALLS date-like value stays literal");

        // Unknown-tool schema error is bounded (name is model text).
        string hugeName = new string('a', 100000);
        check(!ToolSchemas.ValidateArguments(hugeName, "{}", out error) &&
              error.Length < 200,
            "toolcall-fuzz: unknown-tool error bounded");

        // Executor arg reader is depth-bounded like every other
        // model-JSON path.
        var deep = ToolArguments.Parse(
            "{\"value\":" + new string('[', 5000) +
            new string(']', 5000) + "}");
        check(deep.Token("value") == null,
            "toolcall-fuzz: ToolArguments depth-bounded");

        // Strip passes stay fast on marker floods (no quadratic
        // regex backtracking over unclosed blocks).
        var watch = Stopwatch.StartNew();
        string flood = Repeat("<invoke name=\"read_selection\">", 20000);
        ToolCallParser.StripProtocolMarkup(flood);
        ToolCallParser.StripRawToolXml(flood);
        ToolCallParser.StripProtocolMarkup(
            Repeat("```omnix_tool\n{\"tool\":\"bogus\"}\n", 20000));
        watch.Stop();
        check(watch.ElapsedMilliseconds < 5000,
            "toolcall-fuzz: strip marker flood time-boxed (" +
            watch.ElapsedMilliseconds + "ms)");

        // Deep native literals are rejected, never a stack
        // overflow; mixed positional/named is malformed.
        call = ToolCallParser.Parse(
            "write_to_cell(sheet='S', address='A1', value=" +
            new string('[', 20000) + new string(']', 20000) + ")");
        check(call == null ||
              !ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall-fuzz: deep native literal rejected safely");
        call = ToolCallParser.Parse(
            "write_to_cell('S', address='A1', value=5)");
        check(call == null ||
              !ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall-fuzz: mixed positional/named never guessed");

        // Huge args: bounded sentinel, tool name kept for repair.
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\",\"address\":\"A1\",\"value\":\"" +
            new string('x', 200000) + "\"}}");
        check(call != null && call.Name == ToolNames.WriteToCell &&
              call.ArgumentsJson.Length < 1024 &&
              !ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall-fuzz: huge args capped, name kept for repair");

        // Invoke parameter flood is malformed, not a giant call.
        var paramFlood = new StringBuilder(
            "<invoke name=\"write_to_cell\">");
        for (int i = 0; i < 5000; i++)
            paramFlood.Append("<parameter name=\"k").Append(i)
                .Append("\">v</parameter>");
        paramFlood.Append("</invoke>");
        call = ToolCallParser.Parse(paramFlood.ToString());
        check(call == null ||
              !ToolSchemas.ValidateArguments(call.Name,
                  call.ArgumentsJson, out error),
            "toolcall-fuzz: invoke parameter flood rejected");
    }
}
