using System;
using System.IO;
using System.Reflection;
using OMNIX.Core.Context;

// db0637d27 (2026-12-27 06:37 Kabul, database lane). Backlog
// none-semantics, same class as highlight-none (db0607d27):
// (1) RestoreRichTextFormat wrote dormant colour RGB=0 back for
// UnderlineColor (no underline), Glow.Color (radius 0), bullet
// colour (bullet hidden / UseTextColor), Fill.BackColor (solid/
// background fill: back colour dormant), Line fore/back (line
// invisible) and Shadow.ForeColor (shadow invisible), painting
// an explicit black dormant colour where none was set; only an
// active feature or a real non-zero colour may be written, and
// the read-back capture proves the none state. A real black on
// an ACTIVE feature must still be written.
// (2) Dormant bullet particles (character, font name/size,
// relative size, start value, use-text colour/font) were
// written even when Bullet.Type is none, risking COM errors /
// dormant-state mutation on a paragraph with no bullet at all.
internal static class BughuntDb0637d27Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name,
        string detail = null)
    { _check(ok, name, detail); }

    private static bool? Call(string method, params object[] args)
    {
        MethodInfo m = typeof(PowerPointFidelity).GetMethod(
            method, BindingFlags.Public | BindingFlags.Static);
        if (m == null) return null;
        return (bool)m.Invoke(null, args);
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");

        // (1) Dormant-colour write rule.
        Check(Call("DormantColorShouldWrite", false, 0) == false,
            "db0637 colour: inactive + RGB 0 never written");
        Check(Call("DormantColorShouldWrite", false, 255) == true,
            "db0637 colour: inactive + real colour preserved");
        Check(Call("DormantColorShouldWrite", true, 0) == true,
            "db0637 colour: active black still written");
        Check(Call("DormantColorShouldWrite", true, 255) == true,
            "db0637 colour: active real colour written");
        // (2) Bullet dormant particles only with a bullet type.
        Check(Call("BulletParticlesShouldWrite", 0) == false,
            "db0637 bullet: type none skips dormant particles");
        Check(Call("BulletParticlesShouldWrite", 1) == true,
            "db0637 bullet: unnumbered writes particles");
        Check(Call("BulletParticlesShouldWrite", 2) == true,
            "db0637 bullet: numbered writes particles");

        // COM wiring (source-level; COM unproven here): every
        // dormant colour write is guarded, none unconditional.
        foreach (string guard in new[]
        {
            "DormantColorShouldWrite(\n                    int.Parse(p[7], inv) != 0",
            "DormantColorShouldWrite(num(10) > 0",
            "BulletParticlesShouldWrite(\n                    int.Parse(p[30], inv))",
            "DormantColorShouldWrite(false,",
            "DormantColorShouldWrite(\n                        int.Parse(p[44], inv) == -1",
            "DormantColorShouldWrite(\n                        int.Parse(p[50], inv) == -1"
        })
            Check(ppt.Contains(guard),
                "db0637 ppt guard: " + guard.Split('\n')[0]);
        foreach (string raw in new[]
        {
            "\n            font2.UnderlineColor.RGB = int.Parse(p[8], inv);",
            "\n            font2.Glow.Color.RGB = int.Parse(p[11], inv);",
            "\n            pf.Bullet.Font.Color.RGB = int.Parse(p[34], inv);",
            "\n                font2.Fill.BackColor.RGB = int.Parse(p[42], inv);",
            "\n                font2.Line.ForeColor.RGB = int.Parse(p[46], inv);",
            "\n                font2.Line.BackColor.RGB = int.Parse(p[47], inv);",
            "\n                font2.Shadow.ForeColor.RGB =\n                    int.Parse(p[52], inv);"
        })
            Check(!ppt.Contains(raw),
                "db0637 ppt unguarded gone: " +
                raw.Trim().Split('.')[1]);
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
