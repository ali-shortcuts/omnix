using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Cycle7 TOOL/RETRIEVAL: malformed tool-call variants and
// Dari/Pashto/English retrieval misses not covered by
// cycle2-6 (Mistral [ARGS], Llama .call, named-tag-as-tool,
// fn/argv + call/with + tool_args envelopes, provider-response
// echoes, fullwidth/space/dot/book addresses, pair-string
// args, Dari/Pashto booleans; watch/optical/carpet/coffee/
// kindergarten/law/real-estate/welding/carpentry/travel/
// tyre/pharmacy-Pashto retrieval).
internal static class Cycle7ToolTests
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

    private static string TopKind(string hint)
    {
        if (hint == null) return null;
        int bestAt = int.MaxValue;
        string best = null;
        foreach (string kind in CatalogueRecipes.Kinds)
        {
            int at = hint.IndexOf(" " + kind + ":",
                StringComparison.Ordinal);
            if (at >= 0 && at < bestAt)
            { bestAt = at; best = kind; }
        }
        return best;
    }

    public static void Run(Action<bool, string> check)
    {
        string a =
            "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}";

        // --- Mistral native [TOOL_CALLS]name[ARGS]{args} ---
        var call = ToolCallParser.Parse(
            "[TOOL_CALLS]write_to_cell[ARGS]" + a);
        check(Valid(call) && (int)Args(call)["value"] == 5 &&
              ToolCallParser.StripProtocolMarkup(
                  "[TOOL_CALLS]write_to_cell[ARGS]" + a) == "" &&
              ToolCallParser.StripProtocolMarkup(
                  "می‌نویسم [TOOL_CALLS]bogus[ARGS]{} تمام")
                  .IndexOf("bogus", StringComparison.Ordinal) < 0,
            "cycle7 mistral [ARGS] parses and strips");
        call = ToolCallParser.Parse(
            "[TOOL_CALLS]write_to_cell[ARGS][\"S\",\"A1\",5]");
        check(Valid(call) &&
              (string)Args(call)["address"] == "A1",
            "cycle7 mistral [ARGS] positional maps");
        check(ToolCallParser.Parse(
                "[TOOL_CALLS]bogus_tool[ARGS]{}") == null,
            "cycle7 mistral unknown tool never executes");

        // --- Llama .call invocation suffix ---
        call = ToolCallParser.Parse(
            "<|python_tag|>write_to_cell.call(sheet=\"S\", " +
            "address=\"A1\", value=5)");
        check(Valid(call),
            "cycle7 llama python_tag .call parses");
        call = ToolCallParser.Parse(
            "write_to_cell.call(sheet='S', address='A1', value=5)");
        check(Valid(call), "cycle7 bare .call function parses");
        check(ToolNames.Normalize("write_to_cell.call") ==
              "write_to_cell" &&
              ToolNames.Normalize("bogus.call") == "bogus",
            "cycle7 .call suffix only onto whitelist");

        // --- Cohere / Phi markers: parse + strip ---
        foreach (string marked in new[]
        {
            "<|START_ACTION|>[{\"tool_name\":\"write_to_cell\"," +
                "\"parameters\":" + a + "}]<|END_ACTION|>",
            "<|tool|>{\"name\":\"write_to_cell\"," +
                "\"arguments\":" + a + "}<|/tool|>"
        })
        {
            call = ToolCallParser.Parse(marked);
            check(Valid(call) &&
                  ToolCallParser.StripProtocolMarkup(marked) == "",
                "cycle7 cohere/phi marker parses+strips: " +
                marked.Substring(0, 16));
        }

        // --- provider-response envelopes echoed as text ---
        foreach (string envelope in new[]
        {
            "{\"functionCall\":{\"name\":\"write_to_cell\"," +
                "\"args\":" + a + "}}",
            "{\"toolUse\":{\"toolUseId\":\"x\"," +
                "\"name\":\"write_to_cell\",\"input\":" + a + "}}",
            "{\"choices\":[{\"message\":{\"tool_calls\":" +
                "[{\"function\":{\"name\":\"write_to_cell\"," +
                "\"arguments\":" + a + "}}]}}]}",
            "{\"message\":{\"tool_calls\":[{\"function\":" +
                "{\"name\":\"write_to_cell\",\"arguments\":" +
                a + "}}]}}"
        })
        {
            call = ToolCallParser.Parse(envelope);
            check(Valid(call) &&
                  ToolCallParser.StripProtocolMarkup(envelope)
                      == "",
                "cycle7 provider envelope parses+strips: " +
                envelope.Substring(0, 20));
        }

        // --- fn/argv, call/with, invoke, tool_args ---
        foreach (string envelope in new[]
        {
            "{\"fn\":\"write_to_cell\",\"argv\":" + a + "}",
            "{\"call\":\"write_to_cell\",\"with\":" + a + "}",
            "{\"invoke\":\"write_to_cell\",\"arguments\":" +
                a + "}",
            "{\"tool_name\":\"write_to_cell\",\"tool_args\":" +
                a + "}"
        })
        {
            call = ToolCallParser.Parse(envelope);
            check(Valid(call) && Args(call)["fn"] == null &&
                  Args(call)["with"] == null &&
                  ToolCallParser.StripProtocolMarkup(envelope)
                      == "",
                "cycle7 envelope respelling: " +
                envelope.Substring(0, 20));
        }
        check(ToolCallParser.Parse(
                "{\"fn\":\"write_to_cell\"}") == null &&
              ToolCallParser.Parse(
                "{\"call\":\"me\",\"with\":\"x\"}") == null &&
              ToolCallParser.Parse(
                "{\"invoke\":\"write_to_cell\"}") == null,
            "cycle7 bare fn/call/invoke answer JSON not a call");

        // --- named-tag-as-tool ---
        foreach (string xml in new[]
        {
            "<write_to_cell sheet=\"S\" address=\"A1\" " +
                "value=\"5\"/>",
            "<write_to_cell><sheet>S</sheet>" +
                "<address>A1</address><value>5</value>" +
                "</write_to_cell>",
            "<write_to_cell>" + a + "</write_to_cell>",
            "&lt;write_to_cell sheet=&quot;S&quot; " +
                "address=&quot;A1&quot; value=&quot;5&quot;/&gt;"
        })
        {
            call = ToolCallParser.Parse(xml);
            check(Valid(call) && (int)Args(call)["value"] == 5 &&
                  ToolCallParser.StripProtocolMarkup(xml) == "",
                "cycle7 named-tag tool parses+strips: " +
                xml.Substring(0, 18));
        }
        check(ToolCallParser.Parse(
                "<bogus_tool sheet=\"S\"/>") == null &&
              ToolCallParser.Parse(
                "<write_to_cell sheet=\"S\"/>") == null &&
              ToolCallParser.StripProtocolMarkup(
                  "<p>سلام</p><img src=\"x.png\"/>") ==
                  "<p>سلام</p><img src=\"x.png\"/>",
            "cycle7 named-tag guards: unknown/invalid/HTML kept");

        // --- echoed results never re-execute ---
        foreach (string echo in new[]
        {
            "Tool output: {\"tool\":\"write_to_cell\"," +
                "\"args\":" + a + "}",
            "<function_results><result>" +
                "{\"tool\":\"write_to_cell\",\"args\":" + a +
                "}</result></function_results>",
            "{\"type\":\"tool_result\",\"content\":\"" +
                "{\\\"tool\\\":\\\"write_to_cell\\\"}\"}",
            "{\"functionResponse\":{\"name\":\"write_to_cell\"," +
                "\"response\":" + a + "}}",
            "{\"role\":\"tool\",\"content\":\"done\"}"
        })
            check(ToolCallParser.Parse(echo) == null,
                "cycle7 echoed result never re-executes: " +
                echo.Substring(0, 20));

        // --- address respellings ---
        foreach (string[] row in new[]
        {
            new[] { "Ａ１：Ｂ２", "S" },
            new[] { "A 1 : B 2", "S" },
            new[] { "اجناس.A1:B2", "اجناس" },
            new[] { "[Book1]اجناس!A1:B2", "اجناس" },
            new[] { "'[Book1]اجناس'!A1:B2", "اجناس" }
        })
        {
            // Explicit sheet wins over the address sheet, so
            // sheet-carrying addresses are sent without one.
            call = ToolCallParser.Parse(
                "{\"tool\":\"read_range\",\"args\":{" +
                (row[1] == "S" ? "\"sheet\":\"S\"," : "") +
                "\"address\":\"" + row[0] + "\"}}");
            check(call != null &&
                  (string)Args(call)["sheet"] == row[1] &&
                  (int)Args(call)["rows"] == 2 &&
                  (int)Args(call)["columns"] == 2,
                "cycle7 address respelling: " + row[0]);
        }

        // --- pair-string args ---
        foreach (string pairArgs in new[]
        {
            "sheet=S;address=A1;value=5",
            "sheet: S, address: A1, value: 5",
            "sheet=S,address=A1,value=5"
        })
        {
            call = ToolCallParser.Parse(
                "{\"tool\":\"write_to_cell\",\"args\":\"" +
                pairArgs + "\"}");
            check(Valid(call) && (int)Args(call)["value"] == 5,
                "cycle7 pair-string args: " + pairArgs);
        }
        call = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":{\"sheet\":\"S\"," +
            "\"address\":\"A1\",\"value\":\"a;b:c\"}}");
        check(call != null &&
              (string)Args(call)["value"] == "a;b:c",
            "cycle7 literal separator value untouched");

        // --- Dari/Pashto booleans ---
        call = ToolCallParser.NormalizeCall(new ToolCall
        {
            Name = "format_range",
            ArgumentsJson = "{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"bold\":\"بلی\",\"italic\":\"نخیر\"}"
        });
        check(Valid(call) && (bool)Args(call)["bold"] &&
              !(bool)Args(call)["italic"],
            "cycle7 Dari بلی/نخیر booleans canonicalized");
        call = ToolCallParser.NormalizeCall(new ToolCall
        {
            Name = "format_range",
            ArgumentsJson = "{\"sheet\":\"S\",\"address\":\"A1\"," +
                "\"bold\":\"هو\",\"italic\":\"نی\"}"
        });
        check(Valid(call) && (bool)Args(call)["bold"] &&
              !(bool)Args(call)["italic"],
            "cycle7 Pashto هو/نی booleans canonicalized");

        // --- retrieval misses (Dari/Pashto/English) ---
        var pack = KnowledgePack.BundledPack();
        string[][] cases =
        {
            new[] { "ساعت فروشی بند ساعت باتری", "shop" },
            new[] { "watch repair straps batteries", "shop" },
            new[] { "د ساعتونو دوکان ترمیم", "shop" },
            new[] { "آژانس مسافرتی تکت هواپیما ویزه هوتل",
                "transport" },
            new[] { "travel agency flight tickets visa",
                "transport" },
            new[] { "د سفر اجنسي ټکټونه ویزه", "transport" },
            new[] { "د ګاډو کرایه چلوونکی", "transport" },
            new[] { "تایر فروشی تایر موتر پنچرگیری",
                "auto_parts" },
            new[] { "tyre shop tyres puncture", "auto_parts" },
            new[] { "عینک فروشی عینک طبی لنز", "shop" },
            new[] { "optical shop glasses lenses", "shop" },
            new[] { "فرش فروشی قالین گلیم", "shop" },
            new[] { "د قالینو دوکان", "shop" },
            new[] { "کافی شاپ قهوه چای کیک", "restaurant" },
            new[] { "coffee shop espresso cakes", "restaurant" },
            new[] { "کودکستان اطفال فیس ماهانه",
                "university_exams" },
            new[] { "د ماشومانو وړکتون فیس",
                "university_exams" },
            new[] { "kindergarten children monthly fees",
                "university_exams" },
            new[] { "دفتر وکالت موکل پرونده محکمه",
                "correspondence" },
            new[] { "د وکالت دفتر موکلان قضیې",
                "correspondence" },
            new[] { "املاک خانه فروشی زمین کرایه",
                "rent_real_estate" },
            new[] { "real estate houses land rent",
                "rent_real_estate" },
            new[] { "ترمیم یخچال و کولر تخنیکر", "maintenance" },
            new[] { "ولدینگ کاری دروازه آهنی جوشکاری",
                "workshop" },
            new[] { "نجاری چوب دروازه الماری", "workshop" },
            new[] { "carpentry wood doors wardrobes",
                "workshop" },
            new[] { "د درملو دوکان نسخه", "pharmacy" },
            new[] { "باغ سیب حاصلات فروش", "farming" },
            new[] { "قرطاسیه کتابچه قلم", "shop" },
            // Unknown / idiom: no hint, never a wrong structure.
            new[] { "هواشناسی درجه حرارت کابل", null },
            new[] { "ترجمه متن انگلیسی به دری", null },
            new[] { "ساعت چند است", null },
            new[] { "قهوه می‌خورم", null }
        };
        foreach (string[] row in cases)
        {
            string hint = RecipeAdvisor.CatalogueHint(
                row[0], null, pack);
            check(TopKind(hint) == row[1],
                "cycle7 retr top1 [" + row[0] + "] -> " +
                (row[1] ?? "none") + " got " +
                (TopKind(hint) ?? "none"));
        }
    }
}
