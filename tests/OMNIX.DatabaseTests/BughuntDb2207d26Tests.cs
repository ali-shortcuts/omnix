using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;

// db2207d26: data-bar identity particles (fill/border, negative
// bar, axis, direction, margins), page.numbers restart/startAt/
// format. A solid, bordered, RTL or margined bar with the same
// colour/min/max was called "already applied"; page numbers could
// not restart or change format at all, so a roman-numeral front
// section silently kept arabic continuing numbers.
internal static class BughuntDb2207d26Tests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }
    private static void Eq(object expected, object actual, string name)
    { _eq(expected, actual, name); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check; _eq = eq;
        DataBarIdentity(); PageNumberArgs();
    }

    private static bool HostOk(string host, string id, JObject args)
    {
        try { return ExcelCapabilityPlan.ValidateHostArgs(host, id, args); }
        catch (ArgumentException) { return false; }
    }

    private static string Bar(int[] particles)
    {
        // AutomaticMin=6, AutomaticMax=7.
        return ExcelCapabilityPlan.CfDataBarSignature(
            12951078, 6, 0, 7, 0, false, false, particles);
    }

    private static void DataBarIdentity()
    {
        int[] wanted = ExcelCapabilityPlan.CfDataBarWantedParticles();
        Eq(12, wanted.Length, "db2207 bar: 12 style particles");
        Eq(Bar(wanted), Bar((int[])wanted.Clone()),
            "db2207 bar: identical particles match");
        string[] names =
        {
            "solid fill", "border type", "border colour",
            "negative colour type", "negative colour",
            "negative border type", "negative border colour",
            "axis position", "axis colour", "RTL direction",
            "percentMin margin", "percentMax margin"
        };
        for (int i = 0; i < wanted.Length; i++)
        {
            int[] flipped = (int[])wanted.Clone();
            flipped[i] = flipped[i] == -5002 ? -5004
                : flipped[i] + 1;
            Check(Bar(wanted) != Bar(flipped),
                "db2207 bar: " + names[i] + " differs");
        }
        // The pre-particle signature must not collide with the
        // full one, or an old wanted string could match a bar
        // whose style was never checked.
        Check(ExcelCapabilityPlan.CfDataBarSignature(
                12951078, 6, 0, 7, 0, false, false) != Bar(wanted),
            "db2207 bar: style-less signature differs from full");
    }

    private static void PageNumberArgs()
    {
        Check(HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "center" }),
            "db2207 numbers: alignment alone kept");
        Check(HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "center",
                    ["restart"] = true, ["startAt"] = 1 }),
            "db2207 numbers: restart at 1 kept");
        Check(HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "outside",
                    ["startAt"] = 0 }),
            "db2207 numbers: startAt 0 implies restart, kept");
        Check(HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "center",
                    ["restart"] = false }),
            "db2207 numbers: continue previous kept");
        Check(!HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "center",
                    ["restart"] = false, ["startAt"] = 5 }),
            "db2207 numbers: startAt with restart=false refused");
        Check(!HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "center",
                    ["startAt"] = -1 }),
            "db2207 numbers: negative startAt refused");
        Check(!HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "center",
                    ["startAt"] = 100000 }),
            "db2207 numbers: oversized startAt refused");
        Check(!HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "center",
                    ["restart"] = "yes" }),
            "db2207 numbers: non-bool restart refused");
        foreach (string f in new[] { "arabic", "romanUpper",
            "romanLower", "letterUpper", "letterLower" })
            Check(HostOk("word", "page.numbers",
                    new JObject { ["alignment"] = "center",
                        ["format"] = f }),
                "db2207 numbers: format " + f + " kept");
        Check(!HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "center",
                    ["format"] = "chinese" }),
            "db2207 numbers: unknown format refused");
        // WdPageNumberStyle values.
        Eq(0, ExcelCapabilityPlan.PageNumberStyleId("arabic"),
            "db2207 numbers: arabic style id");
        Eq(1, ExcelCapabilityPlan.PageNumberStyleId("romanUpper"),
            "db2207 numbers: romanUpper style id");
        Eq(2, ExcelCapabilityPlan.PageNumberStyleId(" RomanLower "),
            "db2207 numbers: romanLower style id, trimmed");
        Eq(3, ExcelCapabilityPlan.PageNumberStyleId("letterUpper"),
            "db2207 numbers: letterUpper style id");
        Eq(4, ExcelCapabilityPlan.PageNumberStyleId("letterLower"),
            "db2207 numbers: letterLower style id");
        Eq(-1, ExcelCapabilityPlan.PageNumberStyleId(""),
            "db2207 numbers: empty format unknown");
        Eq(-1, ExcelCapabilityPlan.PageNumberStyleId(null),
            "db2207 numbers: null format unknown");
    }
}
