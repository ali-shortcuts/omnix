using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// db1007d27 (2026-12-27 10:07 Kabul, database lane). Backlog:
// next shape/table/text-frame particles + dormant restore.
// (1) Line fore/back theme+tint+brightness journal-blind
// (fill parity db0907/0937): a lineColor RGB write severs
// the theme link and moves derived Brightness, but neither
// was captured/guarded/restored nor expected-after.
// (2) Font colour theme+tint+brightness same class.
// (3) TextFrame orientation/vertical-anchor/word-wrap/
// columns fingerprinted but journal-blind.
// (4) ThreeD particles captured/restored since db0907 but
// never in ShapeChangedFields (guard/restore dead code),
// and bevel depth/inset, contour width, extrusion type,
// camera/lighting/perspective/FOV/Z/project-text missing.
// (5) Shape Title/Decorative fingerprinted, journal-blind.
internal static class BughuntDb1007d27Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name,
        string detail = null)
    { _check(ok, name, detail); }

    private static object Field(object target, string name)
    {
        FieldInfo f = target.GetType().GetField(name);
        return f == null ? null : f.GetValue(target);
    }

    private static void Set(object target, string name, object v)
    {
        FieldInfo f = target.GetType().GetField(name);
        if (f != null) f.SetValue(target, v);
    }

    private static readonly string[] LineTheme =
    {
        "LineForeThemeColor", "LineForeTintAndShade",
        "LineForeBrightness", "LineBackThemeColor",
        "LineBackTintAndShade", "LineBackBrightness"
    };
    private static readonly string[] FontTheme =
    {
        "FontThemeColor", "FontTintAndShade", "FontBrightness"
    };
    private static readonly string[] TextFrame =
    {
        "TextOrientation", "TextVerticalAnchor",
        "TextWordWrap", "TextColumnCount", "TextColumnSpacing"
    };
    private static readonly string[] ThreeDExtra =
    {
        "ThreeDBevelTopDepth", "ThreeDBevelTopInset",
        "ThreeDBevelBottomDepth", "ThreeDBevelBottomInset",
        "ThreeDContourWidth", "ThreeDExtrusionColorType",
        "ThreeDPresetCamera", "ThreeDPresetLighting",
        "ThreeDPresetLightingDirection",
        "ThreeDPresetExtrusionDirection", "ThreeDProjectText",
        "ThreeDPerspective", "ThreeDFieldOfView",
        "ThreeDLightingAngle", "ThreeDZ"
    };
    private static readonly string[] ThreeDAll =
    {
        "ThreeDVisible", "ThreeDBevelTopType",
        "ThreeDBevelBottomType", "ThreeDDepth",
        "ThreeDExtrusionColorOle", "ThreeDContourColorOle",
        "ThreeDPresetMaterial", "ThreeDRotationX",
        "ThreeDRotationY", "ThreeDRotationZ"
    };

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        string fidelity = Source("src", "OMNIX.Core", "Context",
            "PowerPointFidelity.cs");
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");

        var state = new JournalPptShapeState();
        foreach (string[] group in new[]
            { LineTheme, FontTheme, TextFrame, ThreeDExtra })
            foreach (string f in group)
                Check(state.GetType().GetField(f) != null,
                    "db1007 state field " + f);
        Check(state.GetType().GetField("ShapeTitle") != null &&
              state.GetType().GetField("ShapeDecorative") != null,
            "db1007 title/decorative fields");
        Check(object.Equals(Field(state, "LineForeThemeColor"), -1) &&
              object.Equals(Field(state, "TextOrientation"), -1) &&
              object.Equals(Field(state, "ShapeTitle"), -1),
            "db1007 unknown defaults -1");

        // (1) line theme rides lineColor + line_weight.
        var lineFields = PowerPointFidelity.ShapeChangedFields(
            "shape.format",
            JObject.Parse("{\"lineColor\":\"#112233\"}"));
        foreach (string f in LineTheme)
            Check(lineFields.Contains(f),
                "db1007 lineColor field " + f);
        var weightFields = PowerPointFidelity.ShapeChangedFields(
            "shape.line_weight", JObject.Parse("{\"weight\":2}"));
        foreach (string f in LineTheme)
            Check(weightFields.Contains(f),
                "db1007 line_weight field " + f);
        // (2) font theme rides every font-colour write.
        foreach (string[] cap in new[]
        {
            new[] { "shape.format", "{\"fontColor\":\"#112233\"}" },
            new[] { "text.font", "{\"color\":\"#112233\"}" },
            new[] { "table.cell_format",
                "{\"fontColor\":\"#112233\"}" }
        })
        {
            var ff = PowerPointFidelity.ShapeChangedFields(
                cap[0], JObject.Parse(cap[1]));
            foreach (string f in FontTheme)
                Check(ff.Contains(f),
                    "db1007 " + cap[0] + " field " + f);
        }
        // Font-size-only must not drag theme fields in.
        var sizeFields = PowerPointFidelity.ShapeChangedFields(
            "shape.format", JObject.Parse("{\"fontSize\":20}"));
        Check(!sizeFields.Contains("FontThemeColor") &&
              !sizeFields.Contains("LineForeThemeColor"),
            "db1007 fontSize-only no theme fields");

        // (3) text-frame particles ride text layout writes.
        foreach (string cap in new[]
            { "text.autofit", "text.margins", "text.direction",
              "text.paragraph" })
        {
            var tf = PowerPointFidelity.ShapeChangedFields(
                cap, JObject.Parse("{\"left\":1}"));
            foreach (string f in TextFrame)
                Check(tf.Contains(f),
                    "db1007 " + cap + " field " + f);
        }

        // (4) all ThreeD (old + extra) rides fill writes.
        var fillFields = PowerPointFidelity.ShapeChangedFields(
            "shape.format",
            JObject.Parse("{\"fillColor\":\"#112233\"}"));
        foreach (string f in ThreeDAll)
            Check(fillFields.Contains(f),
                "db1007 fill ThreeD field " + f);
        foreach (string f in ThreeDExtra)
            Check(fillFields.Contains(f),
                "db1007 fill ThreeD extra " + f);

        // (5) title/decorative ride alt-text + rename.
        foreach (string cap in new[]
            { "shape.alt_text", "shape.rename" })
        {
            var af = PowerPointFidelity.ShapeChangedFields(
                cap, JObject.Parse("{}"));
            Check(af.Contains("ShapeTitle") &&
                  af.Contains("ShapeDecorative"),
                "db1007 " + cap + " title/decorative");
        }

        // Equality + clone completeness, unknown never equals.
        var a = new JournalPptShapeState();
        var b = new JournalPptShapeState();
        Set(a, "LineForeThemeColor", 5);
        Set(b, "LineForeThemeColor", 5);
        Set(a, "LineForeBrightness", 0.6);
        Set(b, "LineForeBrightness", 0.2);
        Set(a, "TextColumnCount", 2); Set(b, "TextColumnCount", 2);
        Set(a, "ThreeDFieldOfView", 45.0);
        Set(b, "ThreeDFieldOfView", 45.0);
        Set(a, "ShapeDecorative", 1); Set(b, "ShapeDecorative", 0);
        Check(PowerPointFidelity.ShapeFieldEquals(
                a, b, "LineForeThemeColor"),
            "db1007 LineForeThemeColor equals");
        Check(!PowerPointFidelity.ShapeFieldEquals(
                a, b, "LineForeBrightness"),
            "db1007 LineForeBrightness differs");
        Check(PowerPointFidelity.ShapeFieldEquals(
                a, b, "TextColumnCount"),
            "db1007 TextColumnCount equals");
        Check(PowerPointFidelity.ShapeFieldEquals(
                a, b, "ThreeDFieldOfView"),
            "db1007 ThreeDFieldOfView equals");
        Check(!PowerPointFidelity.ShapeFieldEquals(
                a, b, "ShapeDecorative"),
            "db1007 ShapeDecorative differs");
        Check(!PowerPointFidelity.ShapeFieldEquals(
                new JournalPptShapeState(),
                new JournalPptShapeState(), "LineForeThemeColor"),
            "db1007 unknown LineForeThemeColor never equals");
        var clone = PowerPointFidelity.CloneShape(a);
        Check(object.Equals(Field(clone, "LineForeThemeColor"), 5) &&
              object.Equals(Field(clone, "TextColumnCount"), 2) &&
              object.Equals(Field(clone, "ThreeDFieldOfView"), 45.0),
            "db1007 clone carries new particles");

        // (1)+(2) expected-after: RGB write severs theme,
        // zeroes tint, brightness derived from written RGB
        // (#336699 -> 0x99/255 = 0.6).
        var before = new JournalPptShapeState();
        Set(before, "LineForeThemeColor", 5);
        Set(before, "LineForeTintAndShade", 0.4);
        Set(before, "LineForeBrightness", 0.1);
        Set(before, "FontThemeColor", 3);
        Set(before, "FontTintAndShade", -0.2);
        Set(before, "FontBrightness", 0.9);
        var after = PowerPointFidelity.ExpectedShapeAfter(
            before, "shape.format", JObject.Parse(
                "{\"lineColor\":\"#336699\"," +
                "\"fontColor\":\"#336699\"}"));
        Check(object.Equals(Field(after, "LineForeThemeColor"), 0) &&
              object.Equals(Field(after, "LineForeTintAndShade"), 0.0),
            "db1007 line expected theme severed");
        object lb = Field(after, "LineForeBrightness");
        Check(lb is double && Math.Abs((double)lb - 0.6) < 0.001,
            "db1007 line expected brightness from RGB",
            "got " + lb);
        Check(object.Equals(Field(after, "FontThemeColor"), 0) &&
              object.Equals(Field(after, "FontTintAndShade"), 0.0),
            "db1007 font expected theme severed");
        object fb = Field(after, "FontBrightness");
        Check(fb is double && Math.Abs((double)fb - 0.6) < 0.001,
            "db1007 font expected brightness from RGB",
            "got " + fb);
        var fontAfter = PowerPointFidelity.ExpectedShapeAfter(
            before, "text.font",
            JObject.Parse("{\"color\":\"#FF0000\"}"));
        object fb2 = Field(fontAfter, "FontBrightness");
        Check(fb2 is double && Math.Abs((double)fb2 - 1.0) < 0.001,
            "db1007 text.font expected brightness", "got " + fb2);
        // Excel expected from OLE stamps.
        int ole = 0x33 + (0x66 << 8) + (0x99 << 16);
        var xlAfter = PowerPointFidelity
            .ExpectedExcelShapeFormatAfter(before,
                JObject.Parse("{}"), null,
                ole.ToString(), ole.ToString());
        object xlb = Field(xlAfter, "LineForeBrightness");
        object xfb = Field(xlAfter, "FontBrightness");
        Check(xlb is double && Math.Abs((double)xlb - 0.6) < 0.001 &&
              xfb is double && Math.Abs((double)xfb - 0.6) < 0.001,
            "db1007 excel line/font brightness from OLE",
            "got " + xlb + "/" + xfb);
        Check(object.Equals(Field(xlAfter, "LineForeThemeColor"), 0) &&
              object.Equals(Field(xlAfter, "FontThemeColor"), 0),
            "db1007 excel theme severed");

        // Capture/validate/restore wiring (source, COM unproven).
        foreach (string src in new[] { ppt, excel })
        {
            Check(src.Contains(".Line.ForeColor.ObjectThemeColor") &&
                  src.Contains(".Line.BackColor.ObjectThemeColor"),
                "db1007 line theme capture+restore wired");
            Check(src.Contains("ThreeD.BevelTopDepth") &&
                  src.Contains("ThreeD.PresetCamera") &&
                  src.Contains("ThreeD.FieldOfView"),
                "db1007 ThreeD extra wired");
        }
        Check(ppt.Contains("Font.Color.ObjectThemeColor") &&
              excel.Contains("Font.Fill.ForeColor.ObjectThemeColor"),
            "db1007 font theme capture wired");
        Check(ppt.Contains(".TextFrame.Orientation") &&
              ppt.Contains(".TextFrame.VerticalAnchor") &&
              ppt.Contains(".TextFrame.WordWrap") &&
              ppt.Contains("TextFrame2.Column.Count"),
            "db1007 text-frame capture+restore wired");
        Check(ppt.Contains("shape.Title") &&
              ppt.Contains("shape.Decorative"),
            "db1007 title/decorative wired");
        Check(ppt.Contains("case \"LineForeThemeColor\":") &&
              ppt.Contains("case \"FontThemeColor\":") &&
              ppt.Contains("case \"TextOrientation\":") &&
              ppt.Contains("case \"ThreeDFieldOfView\":") &&
              ppt.Contains("case \"ShapeTitle\":"),
            "db1007 ppt validate/restore cases");
        Check(fidelity.Contains("case \"LineForeThemeColor\":") &&
              fidelity.Contains("case \"TextColumnCount\":") &&
              fidelity.Contains("case \"ThreeDZ\":"),
            "db1007 fidelity equality cases");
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
