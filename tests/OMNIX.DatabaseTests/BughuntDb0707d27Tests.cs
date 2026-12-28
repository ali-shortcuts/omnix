using System;
using System.IO;
using System.Reflection;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// db0707d27 (2026-12-27 07:07 Kabul, database lane). Backlog
// dormant non-colour particles, same none-semantics class as
// db0637d27 dormant colours:
// (1) PPT RestoreRichTextFormat wrote Line.Visible=false FIRST
// then dormant Weight/DashStyle/Style, and Shadow.Visible=false
// first then dormant Type/Transparency/Blur/Offset/Rotate/Size/
// Style: writing a type/weight/style particle on an inactive
// feature can re-activate it in Office, so the restored text
// gained a line/shadow the capture never had (or read-back
// failed). Dormant particles must be written BEFORE the Visible
// flag, which is asserted last; active values are preserved.
// Fill.Transparency was written unconditionally after
// Fill.Background(): a captured 0 on a background fill is the
// none/default state and must not be written back (a real
// non-zero dormant transparency, or any solid-fill value, is).
// (2) Word header/footer RestoreHeaderFooterFormat wrote
// Font.UnderlineColor unconditionally: wdColorBlack (0) captured
// with Underline=none is dormant/none, not an explicit black
// underline colour; writing it paints dormant black. Automatic
// (-16777216, the explicit none), a real dormant colour, and
// black on an ACTIVE underline must still be written; the
// caller's exact re-capture read-back proves the none state.
internal static class BughuntDb0707d27Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name,
        string detail = null)
    { _check(ok, name, detail); }

    private static bool? Call(Type type, string method,
        params object[] args)
    {
        MethodInfo m = type.GetMethod(method,
            BindingFlags.Public | BindingFlags.Static);
        if (m == null) return null;
        return (bool)m.Invoke(null, args);
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        string word = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");

        // (1) Dormant non-colour particle write rule.
        Check(Call(typeof(PowerPointFidelity),
                "DormantParticleShouldWrite", false, 0.0) == false,
            "db0707 particle: inactive + 0 never written");
        Check(Call(typeof(PowerPointFidelity),
                "DormantParticleShouldWrite", false, 0.5) == true,
            "db0707 particle: inactive + real value preserved");
        Check(Call(typeof(PowerPointFidelity),
                "DormantParticleShouldWrite", true, 0.0) == true,
            "db0707 particle: active zero still written");
        Check(Call(typeof(PowerPointFidelity),
                "DormantParticleShouldWrite", true, 0.5) == true,
            "db0707 particle: active real value written");

        // Visible asserted AFTER dormant line/shadow particles.
        int lineVisible = ppt.IndexOf(
            "font2.Line.Visible = tri(44);",
            StringComparison.Ordinal);
        foreach (string particle in new[]
        {
            "font2.Line.Weight = num(45);",
            "font2.Line.DashStyle =",
            "font2.Line.Style ="
        })
        {
            int at = ppt.IndexOf(particle,
                StringComparison.Ordinal);
            Check(at >= 0 && lineVisible > at,
                "db0707 line dormant before Visible: " +
                particle.Split('=')[0].Trim());
        }
        int shadowVisible = ppt.IndexOf(
            "font2.Shadow.Visible = tri(50);",
            StringComparison.Ordinal);
        foreach (string particle in new[]
        {
            "font2.Shadow.Type =",
            "font2.Shadow.Transparency = num(53);",
            "font2.Shadow.Blur = num(54);",
            "font2.Shadow.OffsetX = num(55);",
            "font2.Shadow.OffsetY = num(56);",
            "font2.Shadow.RotateWithShape = tri(57);",
            "font2.Shadow.Size = num(58);",
            "font2.Shadow.Style ="
        })
        {
            int at = ppt.IndexOf(particle,
                StringComparison.Ordinal);
            Check(at >= 0 && shadowVisible > at,
                "db0707 shadow dormant before Visible: " +
                particle.Split('=')[0].Trim());
        }
        // Fill transparency guarded, never unconditional.
        Check(ppt.Contains("DormantParticleShouldWrite("),
            "db0707 fill transparency guard present");
        Check(!ppt.Contains(
                "\n                font2.Fill.Transparency = num(43);"),
            "db0707 fill transparency unguarded gone");

        // (2) Word underline-colour none semantics.
        Check(Call(typeof(WordReview),
                "UnderlineColorShouldWrite", 0, 0) == false,
            "db0707 word: no underline + black never written");
        Check(Call(typeof(WordReview),
                "UnderlineColorShouldWrite", 0, -16777216) == true,
            "db0707 word: automatic (explicit none) written");
        Check(Call(typeof(WordReview),
                "UnderlineColorShouldWrite", 0, 255) == true,
            "db0707 word: dormant real colour preserved");
        Check(Call(typeof(WordReview),
                "UnderlineColorShouldWrite", 1, 0) == true,
            "db0707 word: active underline black written");
        Check(Call(typeof(WordReview),
                "UnderlineColorShouldWrite", 1, 255) == true,
            "db0707 word: active underline colour written");
        Check(word.Contains("UnderlineColorShouldWrite(i(29), i(30))"),
            "db0707 word guard wired in header/footer restore");
        Check(!word.Contains(
                "\n                font.UnderlineColor = (Word.WdColor)i(30);"),
            "db0707 word unguarded UnderlineColor gone");
    }

    private static string Source(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            if (File.Exists(Path.Combine(cwd, "src", "OMNIX.Core",
                    "Tools", "Tools.cs")))
                break;
            cwd = Path.GetDirectoryName(cwd);
        }
        string path = cwd ?? Directory.GetCurrentDirectory();
        foreach (string part in parts)
            path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }
}
