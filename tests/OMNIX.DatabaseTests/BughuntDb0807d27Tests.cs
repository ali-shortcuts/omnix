using System;
using System.IO;
using System.Reflection;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// db0807d27 (2026-12-27 08:07 Kabul, database lane). Backlog:
// LanguageID, shape-level Glow/Reflection/SoftEdge, WordArt/
// Kerning/Spacing dormant order, Excel dormant analogue.
// (1) RestoreRichTextFormat's only caller was a bogus duplicate
// "RichTextFormat" case inside ValidateRestoreShapeFields
// referencing an undefined `shape` (duplicate-case + undefined
// name: the COM file does not compile), and RestoreShapeFields
// had no RichTextFormat case at all, so rich particles were
// never written back; RestoreTextFormat then compared the
// re-capture and honestly failed every flattened restore.
// Legacy 40/60-particle entries also never matched the 65-
// particle re-capture in the guard/read-back exact compares.
// (2) LanguageID: PPT unrestorable probe never signed
// font2.LanguageID (fingerprint/capture did), so mixed-
// language runs probed uniform and Reject flattened them.
// Word header/footer captured LanguageID but never
// LanguageIDBi (Dari/Arabic proofing), its mixed probe signed
// neither language nor NoProofing, and its encode validated
// nothing: garbage particles encoded and threw mid-restore
// after earlier particles had already mutated the range.
// (3) WordArtFormat is a preset: writing it after Kerning/
// Spacing/Glow/Reflection/SoftEdge can reset those particles;
// preset first, particles override. Shape-level restore wrote
// LineVisible before the dormant LineColorOle (re-activating
// an invisible line), wrote dormant FillTransparency 0 over a
// background fill, and never re-asserted an invisible line
// after a weight/colour-only restore. Shape fingerprint
// signed shadow type/blur/offset/transparency but not its
// colour/size/rotate/style.
// (4) Rich encode accepted out-of-range enums/transparencies
// and inconsistent caps/strike particles, which throw into
// COM mid-restore instead of refusing before mutation.
// (5) Excel shape-text probe signed only a thin Font2 subset
// (no LanguageID/Kerning/Spacing/WordArt/Glow/Reflection/
// SoftEdge/Highlight/UnderlineColor/Caps/DoubleStrike/
// Equalize/script names/fill back+transparency/line/shadow)
// and recorded "?" for an unreadable fill colour on both
// sides, so mixed/unreadable runs probed uniform; its format
// restore swallowed every field failure and the caller only
// read back the text, claiming success blind.
internal static class BughuntDb0807d27Tests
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
        p[40] = "1"; p[41] = "255"; p[45] = "1.50";
        p[48] = "4"; p[51] = "21"; p[54] = "6.00";
        p[57] = "-1"; p[58] = "100.00"; p[15] = "1065";
        return p;
    }

    private static string[] HeaderFooterParticles()
    {
        // Valid 50-particle set (49 legacy + LanguageIDBi);
        // sized from the constant so this compiles pre-fix,
        // where the count check below fails instead.
        int n = Math.Max(50,
            WordReview.HeaderFooterFormatParticleCount);
        var p = new string[n];
        for (int i = 0; i < p.Length; i++) p[i] = "0";
        p[0] = "Header"; p[1] = "2"; p[3] = "6.00";
        p[6] = "12.00"; p[14] = "10";
        p[17] = "Calibri"; p[18] = "Calibri";
        p[19] = "Calibri"; p[20] = "Calibri";
        p[21] = "Calibri";
        p[22] = "11.00"; p[23] = "11.00";
        p[28] = "-16777216"; p[30] = "-16777216";
        p[43] = "12.00"; p[45] = "100";
        p[47] = "1033"; p[49] = "1065";
        return p;
    }

    private static bool MatchesViaReflection(Type type,
        string method, string live, string expected)
    {
        MethodInfo m = type.GetMethod(method,
            BindingFlags.Public | BindingFlags.Static);
        if (m == null) return false;
        object result = m.Invoke(null,
            new object[] { live, expected });
        return result is bool && (bool)result;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");

        // (1) Rich restore wiring + legacy match.
        string validator = Segment(ppt,
            "private static string ValidateRestoreShapeFields",
            "private static string ValidateRestoreSlideFields");
        Check(Count(validator, "case \"RichTextFormat\":") == 1,
            "db0807 ppt: one RichTextFormat validator case");
        Check(!validator.Contains("RestoreRichTextFormat("),
            "db0807 ppt: validator never restores/mutates");
        string restoreFields = Segment(ppt,
            "private static void RestoreShapeFields",
            "private static bool TextFormatGuardAllows");
        Check(restoreFields.Contains(
                "case \"RichTextFormat\":") &&
              restoreFields.Contains(
                "RestoreRichTextFormat(shape,"),
            "db0807 ppt: RestoreShapeFields writes rich back");
        string encoded = PowerPointFidelity
            .RichTextFormatEncode(Particles());
        var legacyParts = new string[60];
        Array.Copy(Particles(), legacyParts, 60);
        string legacy = PowerPointFidelity
            .RichTextFormatEncode(legacyParts);
        Check(encoded != null && legacy != null &&
              MatchesViaReflection(
                  typeof(PowerPointFidelity),
                  "RichTextFormatMatches", encoded, legacy),
            "db0807 rich: legacy 60 matches 65 re-capture");
        var edited = Particles(); edited[5] = "9.99";
        Check(!MatchesViaReflection(
                  typeof(PowerPointFidelity),
                  "RichTextFormatMatches",
                  PowerPointFidelity.RichTextFormatEncode(
                      edited), legacy),
            "db0807 rich: edited prefix does not match legacy");
        var liveState = new JournalPptShapeState
            { RichTextFormat = encoded };
        var beforeState = new JournalPptShapeState
            { RichTextFormat = legacy };
        Check(PowerPointFidelity.ShapeFieldEquals(
                liveState, beforeState, "RichTextFormat"),
            "db0807 rich: guard equals is legacy-aware");
        string restoreText = Segment(ppt,
            "private static bool RestoreTextFormat",
            "public bool TryRevertChange");
        Check(restoreText.Contains("ShapeFieldEquals") &&
              restoreText.Contains("CaptureShapeState(target)"),
            "db0807 ppt: text restore reads back every field");

        // (2) LanguageID probe/capture/restore.
        string probe = Segment(ppt,
            "private static bool TextRangeUnrestorable",
            "private static bool LayoutPlaceholderUnrestorable");
        Check(probe.Contains("font2).LanguageID"),
            "db0807 ppt probe signs LanguageID");
        Check(WordReview.HeaderFooterFormatParticleCount == 50,
            "db0807 word-hf: 50 particles incl LanguageIDBi");
        string hfEncoded = WordReview
            .HeaderFooterFormatEncode(
                HeaderFooterParticles());
        string[] hfBack;
        Check(hfEncoded != null && WordReview
                .TryHeaderFooterFormatDecode(hfEncoded,
                    out hfBack) && hfBack.Length == 50 &&
                hfBack[47] == "1033" && hfBack[49] == "1065",
            "db0807 word-hf: LanguageID/Bi round-trip");
        var hfLegacyParts = new string[49];
        Array.Copy(HeaderFooterParticles(), hfLegacyParts, 49);
        string hfLegacy = WordReview
            .HeaderFooterFormatEncode(hfLegacyParts);
        Check(hfLegacy != null && WordReview
                .TryHeaderFooterFormatDecode(hfLegacy,
                    out hfBack) && hfBack.Length == 49,
            "db0807 word-hf: legacy 49-particle entry decodes");
        Check(MatchesViaReflection(typeof(WordReview),
                  "HeaderFooterFormatMatches",
                  hfEncoded, hfLegacy),
            "db0807 word-hf: legacy 49 matches 50 re-capture");
        foreach (var bad in new[]
        {
            new[] { "47", "9999999" }, new[] { "49", "-1" },
            new[] { "48", "5" }, new[] { "24", "5" },
            new[] { "22", "9999999.00" },
            new[] { "1", "9999999" }, new[] { "31", "99" },
            new[] { "43", "-1.00" }, new[] { "45", "0" },
            new[] { "14", "99" }, new[] { "3", "-6.00" },
            new[] { "28", "9999999" }
        })
        {
            var p = HeaderFooterParticles();
            p[int.Parse(bad[0])] = bad[1];
            Check(WordReview.HeaderFooterFormatEncode(p)
                    == null,
                "db0807 word-hf: invalid particle " + bad[0] +
                "=" + bad[1] + " refused");
        }
        Check(engine.Contains("range).LanguageIDBi"),
            "db0807 word-hf: capture/restore LanguageIDBi");
        string hfProbe = Segment(engine,
            "string firstKey = null;",
            "public static string HeaderFooterUniformFormat");
        Check(hfProbe.Contains("character.LanguageID") &&
              hfProbe.Contains("character).LanguageIDBi") &&
              hfProbe.Contains("character.NoProofing"),
            "db0807 word-hf probe signs language/proofing");
        Check(word.Contains("range).LanguageIDBi"),
            "db0807 word signature signs LanguageIDBi");
        Check(word.Contains("HeaderFooterFormatMatches"),
            "db0807 word-hf guard/read-back legacy-aware");

        // (3) Dormant/preset order + shape fingerprint.
        string restoreRich = Segment(ppt,
            "private static bool RestoreRichTextFormat",
            "private static JournalPptShapeState CaptureShapeState");
        int wordArt = restoreRich.IndexOf(
            "font2.WordArtformat =", StringComparison.Ordinal);
        foreach (string particle in new[]
        {
            "font2.Kerning =", "font2.Spacing =",
            "font2.Glow.Color.RGB =", "font2.Glow.Radius =",
            "font2.Reflection.Size =",
            "font2.SoftEdgeFormat =",
            "font2.Fill.Background()", "font2.Line.Weight =",
            "font2.Shadow.Type ="
        })
        {
            int at = restoreRich.IndexOf(particle,
                StringComparison.Ordinal);
            Check(wordArt >= 0 && at > wordArt,
                "db0807 wordart preset before " +
                particle.Split('=')[0].Trim());
        }
        Check(restoreFields.Contains(
                "DormantParticleShouldWrite"),
            "db0807 shape: dormant fill transparency skipped");
        int lineColourOrder = restoreFields.IndexOf(
            "\"LineColorOle\"", StringComparison.Ordinal);
        int lineVisibleOrder = restoreFields.LastIndexOf(
            "\"LineVisible\"", StringComparison.Ordinal);
        Check(lineColourOrder >= 0 &&
              lineVisibleOrder > lineColourOrder,
            "db0807 shape: dormant line colour before Visible");
        Check(restoreFields.Contains(
                "shape.Line.Visible =") &&
              restoreFields.Contains("before.LineVisible == 0"),
            "db0807 shape: invisible line re-asserted last");
        foreach (string particle in new[]
        {
            "shape.Shadow.ForeColor.RGB",
            "shape.Shadow.Size",
            "shape.Shadow.RotateWithShape",
            "shape.Shadow.Style"
        })
            Check(ppt.Contains(particle),
                "db0807 shape fingerprint: " + particle);

        // (4) Rich encode range/consistency refusals.
        foreach (var bad in new[]
        {
            new[] { "15", "9999999" }, new[] { "13", "31" },
            new[] { "12", "10" }, new[] { "2", "3" },
            new[] { "7", "18" }, new[] { "30", "4" },
            new[] { "24", "-1.00" }, new[] { "60", "1.500" },
            new[] { "62", "2.000" }
        })
        {
            var p = Particles();
            p[int.Parse(bad[0])] = bad[1];
            Check(PowerPointFidelity.RichTextFormatEncode(p)
                    == null,
                "db0807 rich: invalid particle " + bad[0] +
                "=" + bad[1] + " refused");
        }
        var caps = Particles(); caps[0] = "-1"; caps[2] = "0";
        Check(PowerPointFidelity.RichTextFormatEncode(caps)
                == null,
            "db0807 rich: Allcaps/Caps inconsistency refused");
        var strike = Particles();
        strike[3] = "-1"; strike[4] = "-1";
        Check(PowerPointFidelity.RichTextFormatEncode(strike)
                == null,
            "db0807 rich: strike+double-strike refused");
        var fillT = Particles(); fillT[43] = "-0.100";
        Check(PowerPointFidelity.RichTextFormatEncode(fillT)
                == null,
            "db0807 rich: negative fill transparency refused");
        var shadowT = Particles(); shadowT[53] = "2.000";
        Check(PowerPointFidelity.RichTextFormatEncode(shadowT)
                == null,
            "db0807 rich: shadow transparency >1 refused");

        // (5) Excel dormant analogue.
        string xlProbe = Segment(excel,
            "internal static bool ShapeTextRunsUnrestorable",
            "internal static bool ShapeHyperlinkUnrestorable");
        foreach (string particle in new[]
        {
            "font).LanguageID", "font.Kerning", "font.Spacing",
            "font.WordArtformat", "font.Glow.Radius",
            "font.Glow.Transparency", "font.Reflection.Type",
            "font.Reflection.Size", "font.SoftEdgeFormat",
            "font.Highlight.RGB", "font.UnderlineColor.RGB",
            "font.Allcaps", "font.Smallcaps", "font.Caps",
            "font.DoubleStrikeThrough", "font.Equalize",
            "font.NameComplexScript", "font.NameFarEast",
            "font.Fill.BackColor.RGB",
            "font.Fill.Transparency", "font.Line.Visible",
            "font.Shadow.Visible"
        })
            Check(xlProbe.Contains(particle),
                "db0807 excel probe signs " + particle);
        Check(!xlProbe.Contains("colour = \"?\""),
            "db0807 excel probe: unreadable colour fails closed");
        Check(excel.Contains(
                "internal static bool RestoreExcelShapeFormat"),
            "db0807 excel: format restore reports failure");
        Check(excel.Contains(
                "!RestoreExcelShapeFormat(shape, snapshot)"),
            "db0807 excel: revert checks format restore");
    }

    private static string Segment(string text, string start,
        string end)
    {
        int from = text.IndexOf(start,
            StringComparison.Ordinal);
        if (from < 0) return "";
        int to = text.IndexOf(end, from + start.Length,
            StringComparison.Ordinal);
        return to < 0 ? text.Substring(from)
            : text.Substring(from, to - from);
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
