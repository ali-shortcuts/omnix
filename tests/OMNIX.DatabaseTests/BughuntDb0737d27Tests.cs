using System;
using System.IO;
using OMNIX.Core.Context;

// db0737d27 (2026-12-27 07:37 Kabul, database lane). Backlog
// Glow/Reflection/SoftEdge dormant restore semantics:
// (1) Font2 Glow.Transparency and Reflection Size/Transparency/
// Offset/Blur were never captured: glow/reflection text probed
// reversible, restore left the mutated particles and the
// read-back (also blind to them) claimed success. Particles
// 60-64 appended; legacy 40- and 60-particle entries decode.
// (2) Restore wrote Glow.Radius (the activation particle)
// BEFORE Glow.Color: radius 0 deactivated then a dormant
// colour write could re-create the glow, radius >0 activated
// with the stale colour. Dormant colour/transparency first,
// Radius asserted last; same for Reflection particles before
// Type. Reflection.Type=none and SoftEdge.Radius=0 are sole
// activation particles and must ALWAYS be written, else a
// mutated active reflection/soft-edge survives Reject.
// (3) Probe signature lacked SoftEdge (and the new particles):
// mixed soft-edge runs probed uniform. Fingerprint lacked
// glow-transparency/reflection particles.
// (4) Encode accepted negative Glow/SoftEdge radius: a corrupt
// journal entry restored a negative radius into COM mid-restore
// instead of refusing before mutation.
internal static class BughuntDb0737d27Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name,
        string detail = null)
    { _check(ok, name, detail); }

    private static string[] Particles()
    {
        var p = new string[PowerPointFidelity
            .RichTextFormatParticleCount];
        for (int i = 0; i < p.Length; i++) p[i] = "0";
        p[9] = "65535"; p[21] = ""; p[32] = "Calibri";
        p[40] = "1"; p[41] = "255"; p[44] = "-1";
        p[45] = "1.50"; p[48] = "4"; p[50] = "-1";
        p[51] = "21"; p[54] = "6.00"; p[57] = "-1";
        p[58] = "100.00";
        if (p.Length > 64)
        {
            p[10] = "8.00"; p[11] = "255"; p[12] = "2";
            p[16] = "3.00"; p[60] = "0.400"; p[61] = "50.00";
            p[62] = "0.300"; p[63] = "4.00"; p[64] = "2.00";
        }
        return p;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");

        Check(PowerPointFidelity.RichTextFormatParticleCount
                == 65,
            "db0737 rich: 65 particles incl glow/refl tail");
        string encoded = PowerPointFidelity
            .RichTextFormatEncode(Particles());
        string[] back;
        Check(encoded != null && PowerPointFidelity
                .TryRichTextFormatDecode(encoded, out back) &&
                back.Length == 65 && back[60] == "0.400" &&
                back[61] == "50.00" && back[64] == "2.00",
            "db0737 rich: glow/refl tail round-trips");
        foreach (int legacyCount in new[] { 40, 60 })
        {
            var legacy = new string[legacyCount];
            for (int i = 0; i < legacyCount; i++)
                legacy[i] = "0";
            legacy[21] = ""; legacy[32] = "Calibri";
            if (legacyCount == 60) legacy[40] = "1";
            string legacyEncoded = PowerPointFidelity
                .RichTextFormatEncode(legacy);
            Check(legacyEncoded != null && PowerPointFidelity
                    .TryRichTextFormatDecode(legacyEncoded,
                        out back) && back.Length == legacyCount,
                "db0737 rich: legacy " + legacyCount +
                "-particle entry decodes");
        }
        var negGlow = Particles(); negGlow[10] = "-1.00";
        Check(PowerPointFidelity.RichTextFormatEncode(negGlow)
                == null,
            "db0737 rich: negative glow radius refused");
        var negSoft = Particles(); negSoft[16] = "-0.50";
        Check(PowerPointFidelity.RichTextFormatEncode(negSoft)
                == null,
            "db0737 rich: negative soft-edge radius refused");
        if (Particles().Length > 64)
        {
            var nanT = Particles(); nanT[60] = "NaN";
            Check(PowerPointFidelity
                    .RichTextFormatEncode(nanT) == null,
                "db0737 rich: NaN glow transparency refused");
            var negSize = Particles(); negSize[61] = "-5.00";
            Check(PowerPointFidelity
                    .RichTextFormatEncode(negSize) == null,
                "db0737 rich: negative reflection size refused");
        }

        // COM wiring + dormant order (source-level; COM
        // unproven here). Capture/probe/fingerprint see the
        // particles; restore writes dormant before activation.
        foreach (string particle in new[]
        {
            "font2.Glow.Transparency",
            "font2.Reflection.Size",
            "font2.Reflection.Transparency",
            "font2.Reflection.Offset",
            "font2.Reflection.Blur",
            "font2.SoftEdgeFormat"
        })
            Check(Count(ppt, particle) >= 4,
                "db0737 ppt capture+probe+fingerprint: " +
                particle + " x" + Count(ppt, particle));
        int glowRadius = ppt.IndexOf(
            "font2.Glow.Radius = num(10);",
            StringComparison.Ordinal);
        int glowColor = ppt.IndexOf(
            "font2.Glow.Color.RGB =",
            StringComparison.Ordinal);
        int glowTransp = ppt.IndexOf(
            "font2.Glow.Transparency = num(60);",
            StringComparison.Ordinal);
        Check(glowColor >= 0 && glowRadius > glowColor,
            "db0737 glow colour before Radius (asserted last)");
        Check(glowTransp >= 0 && glowRadius > glowTransp,
            "db0737 glow transparency before Radius");
        int reflType = ppt.IndexOf(
            "font2.Reflection.Type =",
            StringComparison.Ordinal);
        foreach (string particle in new[]
        {
            "font2.Reflection.Size = num(61);",
            "font2.Reflection.Transparency = num(62);",
            "font2.Reflection.Offset = num(63);",
            "font2.Reflection.Blur = num(64);"
        })
        {
            int at = ppt.IndexOf(particle,
                StringComparison.Ordinal);
            Check(at >= 0 && reflType > at,
                "db0737 reflection dormant before Type: " +
                particle.Split('=')[0].Trim());
        }
        // Sole activation particles always written (none/0
        // must undo a mutated active effect), never guarded
        // by a dormant-particle skip.
        Check(ppt.Contains(
                "\n            font2.Reflection.Type =") ||
              ppt.Contains("font2.Reflection.Type =\n"),
            "db0737 reflection Type always written");
        Check(ppt.Contains(
                "\n            font2.SoftEdgeFormat = (Office.MsoSoftEdgeType)(int)num(16);"),
            "db0737 soft-edge Radius always written");
        Check(ppt.Contains(
                "\n            font2.Glow.Radius = num(10);"),
            "db0737 glow Radius always written");
    }

    private static int Count(string haystack, string needle)
    {
        int n = 0, at = 0;
        while ((at = haystack.IndexOf(needle, at,
                StringComparison.Ordinal)) >= 0)
        { n++; at += needle.Length; }
        return n;
    }

    private static string Source(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            if (File.Exists(Path.Combine(cwd, "src",
                    "OMNIX.Core", "Tools", "Tools.cs")))
                break;
            cwd = Path.GetDirectoryName(cwd);
        }
        string path = cwd ?? Directory.GetCurrentDirectory();
        foreach (string part in parts)
            path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }
}
