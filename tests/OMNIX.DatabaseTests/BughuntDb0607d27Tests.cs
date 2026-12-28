using System;
using System.IO;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// db0607d27 (2026-12-27 06:07 Kabul, database lane). Backlog:
// (1) add_speaker_notes never stamped the rich after-format:
// PrepareWrite built NotesSnapshot but set no pending text
// snapshot and ApplyWrite never called StampTextRichFormat, so
// ShapeAfter.RichTextFormat stayed the null sentinel and the
// revert guard refused every Reject whose apply flattened rich
// format. (2) Font2 Fill/Line/Shadow were invisible to probe,
// fingerprint, capture and restore: gradient-fill / outlined /
// shadowed text probed reversible and Reject flattened it.
// (3) Highlight RGB 0 means NO highlight (Microsoft Q&A:
// Highlight.RGB <> 0 detects highlighted text; VBA cannot
// remove highlight correctly), yet restore wrote RGB=0 back,
// risking a black highlight where none existed.
internal static class BughuntDb0607d27Tests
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
        p[9] = "65535";         // Highlight RGB (yellow)
        p[21] = "";             // no tab stops
        p[32] = "Calibri";      // bullet font name
        p[40] = "1";            // Font2 Fill.Type solid
        p[41] = "255";          // Fill fore RGB
        p[44] = "-1";           // Line visible tri
        p[45] = "1.50";         // Line weight
        p[48] = "4";            // Line dash style
        p[50] = "-1";           // Shadow visible tri
        p[51] = "21";           // Shadow type
        p[54] = "6.00";         // Shadow blur
        p[57] = "-1";           // Shadow rotate-with-shape tri
        p[58] = "100.00";       // Shadow size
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
            "db0607 rich: 65 particles incl Fill/Line/Shadow");
        string encoded = PowerPointFidelity
            .RichTextFormatEncode(Particles());
        Check(encoded != null, "db0607 rich: Fill/Line/Shadow encodes");
        string[] back;
        Check(PowerPointFidelity.TryRichTextFormatDecode(
                encoded, out back) && back.Length == 65 &&
                back[40] == "1" && back[51] == "21",
            "db0607 rich: round-trips Fill/Line/Shadow");
        var gradient = Particles(); gradient[40] = "3";
        Check(PowerPointFidelity.RichTextFormatEncode(gradient)
                == null,
            "db0607 rich: gradient fill refused (unrestorable)");
        var mixedLine = Particles(); mixedLine[44] = "-2";
        Check(PowerPointFidelity.RichTextFormatEncode(mixedLine)
                == null,
            "db0607 rich: mixed line-visible refused");
        var badDash = Particles(); badDash[48] = "-2";
        Check(PowerPointFidelity.RichTextFormatEncode(badDash)
                == null,
            "db0607 rich: mixed dash style refused");
        var nanBlur = Particles(); nanBlur[54] = "NaN";
        Check(PowerPointFidelity.RichTextFormatEncode(nanBlur)
                == null,
            "db0607 rich: NaN shadow blur refused");
        // Legacy 40-particle journal entries still decode.
        var legacy = new string[40];
        for (int i = 0; i < 40; i++) legacy[i] = "0";
        legacy[21] = ""; legacy[32] = "Calibri";
        string legacyEncoded = PowerPointFidelity
            .RichTextFormatEncode(legacy);
        Check(legacyEncoded != null &&
            PowerPointFidelity.TryRichTextFormatDecode(
                legacyEncoded, out back) && back.Length == 40,
            "db0607 rich: legacy 40-particle entry decodes");

        // Highlight-none semantics.
        Check(!PowerPointFidelity.HighlightShouldWrite(0),
            "db0607 highlight: RGB 0 = none, never written");
        Check(PowerPointFidelity.HighlightShouldWrite(65535),
            "db0607 highlight: real colour written");
        var none = Particles(); none[9] = "0";
        Check(PowerPointFidelity.RichTextFormatEncode(none)
                != null,
            "db0607 highlight: none still captures");

        // COM wiring (source-level; COM unproven here).
        foreach (string particle in new[]
        {
            "font2.Fill.Type", "font2.Fill.ForeColor.RGB",
            "font2.Fill.BackColor.RGB", "font2.Fill.Transparency",
            "font2.Line.Visible", "font2.Line.Weight",
            "font2.Line.ForeColor.RGB", "font2.Line.DashStyle",
            "font2.Line.Style", "font2.Shadow.Visible",
            "font2.Shadow.Type", "font2.Shadow.ForeColor.RGB",
            "font2.Shadow.Blur", "font2.Shadow.OffsetX",
            "font2.Shadow.RotateWithShape", "font2.Shadow.Size",
            "font2.Shadow.Style", "Font2FillLineShadowSignature",
            "HighlightShouldWrite"
        })
            Check(ppt.Contains(particle),
                "db0607 ppt: " + particle);
        // add_speaker_notes: pending snapshot set in PrepareWrite
        // and stamped in ApplyWrite (both occurrences beyond the
        // capability path).
        int stampUses = Count(ppt, "StampTextRichFormat(");
        Check(stampUses >= 3,
            "db0607 notes: stamp called from ApplyWrite too",
            "uses=" + stampUses);
        int notesPrepare = ppt.IndexOf(
            "JournalSnapshot = NotesSnapshot(slide, notes)",
            StringComparison.Ordinal);
        Check(notesPrepare < 0,
            "db0607 notes: snapshot kept for pending stamp");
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
