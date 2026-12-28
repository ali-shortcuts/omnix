using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// db0837d27 (2026-12-27 08:37 Kabul, database lane). Backlog:
// shape.shadow capture/restore, dormant fill colour under
// background, shape line dash/style/back/transparency, Excel
// paragraph probe + Line.Visible dormant, Word rich run
// signature, ThreeD fingerprint.
// (1) shape.shadow journalled only ShadowVisible: toggling a
// custom shadow off/on (or a user shadow edit after apply)
// was invisible to guard/restore; type/style/colour/size/
// blur/offsets/transparency/rotate never captured.
// (2) Dormant fill colour: capture read Fill.ForeColor only
// for solid fill and the fingerprint hashed it only then, so
// shape.format over a background fill destroyed the dormant
// colour and Reject could not restore it (restore also
// Solid()-ed any captured colour, re-activating background).
// (3) Shape line journalled only visible/colour/weight:
// dash/style/back-colour/transparency edits after apply were
// guard-invisible and a colour restore could leave them
// normalised away; fingerprint hashed them only when visible.
// (4) Excel shape-text probe signed paragraph alignment/
// direction only (mixed indents/spacing/bullets/tab stops
// flattened) and font line/shadow thinly (dormant dash/style/
// back/transparency, shadow blur/offset/size/style unsigned).
// (5) Word rich-run key missed ItalicBi/DoubleStrike/SmallCaps/
// Emboss/Engrave/Outline/Shadow/UnderlineColor/Kerning/
// Spacing/Scaling/Position/script names/language per char,
// and a throwing particle recorded "na" on both sides.
// (6) ThreeD fingerprint missed bevel insets/bottom depth,
// extrusion colour type/direction, lighting direction/angle,
// field of view, Z; TextFrame2.ThreeD signed 2 particles.
internal static class BughuntDb0837d27Tests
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
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        string journal = Source("src", "OMNIX.Core", "Tools",
            "ChangeJournal.cs");

        // (1)+(3) changed-field sets (pure).
        var shadow = PowerPointFidelity.ShapeChangedFields(
            "shape.shadow", new JObject());
        foreach (string f in new[]
        {
            "ShadowVisible", "ShadowType", "ShadowStyle",
            "ShadowColorOle", "ShadowBlur", "ShadowOffsetX",
            "ShadowOffsetY", "ShadowTransparency", "ShadowSize",
            "ShadowRotateWithShape"
        })
            Check(shadow.Contains(f),
                "db0837 shadow changed field " + f);
        var format = PowerPointFidelity.ShapeChangedFields(
            "shape.format",
            JObject.Parse("{\"lineColor\":\"#112233\"}"));
        foreach (string f in new[]
        {
            "LineVisible", "LineColorOle", "LineDashStyle",
            "LineStyle", "LineBackColorOle", "LineTransparency"
        })
            Check(format.Contains(f),
                "db0837 line changed field " + f);
        var weight = PowerPointFidelity.ShapeChangedFields(
            "shape.line_weight",
            JObject.Parse("{\"weight\":2}"));
        foreach (string f in new[]
        {
            "LineWeight", "LineDashStyle", "LineStyle",
            "LineBackColorOle", "LineTransparency"
        })
            Check(weight.Contains(f),
                "db0837 line_weight changed field " + f);

        // Clone/equality carry the new particles (reflection so
        // this compiles pre-fix and fails instead).
        var state = new JournalPptShapeState();
        foreach (string f in new[]
        {
            "ShadowType", "ShadowStyle", "ShadowColorOle",
            "ShadowBlur", "ShadowOffsetX", "ShadowOffsetY",
            "ShadowTransparency", "ShadowSize",
            "ShadowRotateWithShape", "LineDashStyle",
            "LineStyle", "LineBackColorOle", "LineTransparency"
        })
            Check(Field(state, f) != null ||
                  state.GetType().GetField(f) != null,
                "db0837 journal field " + f);
        Check(journal.Contains("ShadowTransparency"),
            "db0837 journal declares shadow particles");
        Check(fidelity.Contains("case \"ShadowType\":") &&
              fidelity.Contains("case \"LineDashStyle\":") &&
              fidelity.Contains("ShadowType = s.ShadowType") &&
              fidelity.Contains("LineDashStyle = s.LineDashStyle"),
            "db0837 fidelity equals+clone new particles");

        // Capture/restore/validate wiring.
        string capture = Segment(ppt,
            "private static JournalPptShapeState CaptureShapeState",
            "private static object ChartMember");
        foreach (string p in new[]
        {
            "shape.Shadow.Type", "shape.Shadow.Style",
            "shape.Shadow.ForeColor.RGB", "shape.Shadow.Blur",
            "shape.Shadow.OffsetX", "shape.Shadow.OffsetY",
            "shape.Shadow.Transparency", "shape.Shadow.Size",
            "shape.Shadow.RotateWithShape",
            "shape.Line.DashStyle", "shape.Line.Style",
            "shape.Line.BackColor.RGB",
            "shape.Line.Transparency"
        })
            Check(capture.Contains(p),
                "db0837 capture reads " + p);
        string restore = Segment(ppt,
            "private static void RestoreShapeFields",
            "private static bool TextFormatGuardAllows");
        foreach (string p in new[]
        {
            "shape.Shadow.Type =", "shape.Shadow.Style =",
            "shape.Shadow.ForeColor.RGB =",
            "shape.Shadow.Transparency =",
            "shape.Line.DashStyle =", "shape.Line.Style =",
            "shape.Line.BackColor.RGB =",
            "shape.Line.Transparency ="
        })
            Check(restore.Contains(p),
                "db0837 restore writes " + p);
        // Dormant order: shadow preset before its particles,
        // line particles before LineVisible asserted last.
        Check(restore.IndexOf("\"ShadowType\"",
                  StringComparison.Ordinal) >= 0 &&
              restore.IndexOf("\"ShadowType\"",
                  StringComparison.Ordinal) <
              restore.IndexOf("\"ShadowVisible\"",
                  StringComparison.Ordinal),
            "db0837 restore: shadow particles before visible");
        string validator = Segment(ppt,
            "private static string ValidateRestoreShapeFields",
            "private static string ValidateRestoreSlideFields");
        foreach (string f in new[]
        {
            "ShadowType", "ShadowTransparency", "LineDashStyle",
            "LineStyle", "LineBackColorOle", "LineTransparency"
        })
            Check(validator.Contains("case \"" + f + "\":"),
                "db0837 validator case " + f);

        // (2) Dormant fill colour capture + restore + hash.
        Check(!capture.Contains(
                "msoFillSolid)\n                    state.FillColorOle"),
            "db0837 capture: dormant fill colour read always");
        Check(restore.Contains("msoFillBackground") &&
              Segment(restore, "case \"FillColorOle\":",
                  "case \"FillTransparency\":")
                  .Contains("msoFillBackground"),
            "db0837 restore: background fill colour stays dormant");
        string fingerprint = Segment(ppt, "sb.Append(\"fill|\")",
            "string text = \"\";");
        Check(fingerprint.Contains("fill.ForeColor.RGB") &&
              !fingerprint.Contains(
                  "msoFillSolid)\n                    sb.Append('|').Append("),
            "db0837 fingerprint: dormant fill colour hashed");
        Check(fingerprint.Contains("line.DashStyle") &&
              fingerprint.IndexOf("line.DashStyle",
                  StringComparison.Ordinal) <
              fingerprint.IndexOf("msoTrue)",
                  StringComparison.Ordinal),
            "db0837 fingerprint: dormant line particles hashed");

        // (4) Excel paragraph + dormant line/shadow probe.
        string xlProbe = Segment(excel,
            "internal static bool ShapeTextRunsUnrestorable",
            "internal static bool ShapeHyperlinkUnrestorable");
        foreach (string p in new[]
        {
            "pf.FirstLineIndent",
            "pf.LeftIndent",
            "pf.RightIndent",
            "pf.SpaceBefore",
            "pf.SpaceAfter",
            "pf.SpaceWithin",
            "pf.LineRuleWithin",
            "pf.Bullet.Type",
            "pf.Bullet.Character",
            "pf.TabStops",
            "font.Line.BackColor.RGB",
            "font.Line.DashStyle", "font.Line.Style",
            "font.Line.Transparency",
            "font.Shadow.Transparency", "font.Shadow.Blur",
            "font.Shadow.OffsetX", "font.Shadow.OffsetY",
            "font.Shadow.Size", "font.Shadow.Style",
            "font.Shadow.RotateWithShape"
        })
            Check(xlProbe.Contains(p),
                "db0837 excel probe signs " + p);

        // (5) Word rich-run particles + na fail-closed.
        string rich = Segment(word,
            "private static string WordRichRunSignature",
            "private static string WordSafeText");
        foreach (string p in new[]
        {
            "font.ItalicBi", "font.DoubleStrikeThrough",
            "font.SmallCaps", "font.Emboss", "font.Engrave",
            "font.Outline", "font.Shadow",
            "font.UnderlineColor", "font.Kerning",
            "font.Spacing", "font.Scaling", "font.Position",
            "font.NameAscii", "font.NameOther",
            "font.NameFarEast", "character.LanguageID",
            "character.LanguageIDBi", "character.NoProofing"
        })
            Check(rich.Contains(p),
                "db0837 word rich signs " + p);
        Check(rich.Contains("return null") &&
              rich.Contains("\"na\""),
            "db0837 word rich: unreadable particle fails closed");

        // (6) ThreeD fingerprint completeness.
        string threeD = Segment(ppt, "sb.Append(\"threed|\")",
            "// Run-level font");
        foreach (string p in new[]
        {
            "shape.ThreeD.BevelTopInset",
            "shape.ThreeD.BevelBottomDepth",
            "shape.ThreeD.BevelBottomInset",
            "shape.ThreeD.ExtrusionColorType",
            "shape.ThreeD.PresetExtrusionDirection",
            "shape.ThreeD.PresetLightingDirection",
            "shape.ThreeD.LightingAngle",
            "shape.ThreeD.FieldOfView", "shape.ThreeD.Z"
        })
            Check(threeD.Contains(p),
                "db0837 threed fingerprint " + p);
        string textThreeD = Segment(ppt,
            "sb.Append(\"textframe2|\")",
            "sb.Append(\"threed|\")");
        foreach (string p in new[]
        {
            "TextFrame2.ThreeD.BevelBottomType",
            "TextFrame2.ThreeD.BevelTopInset",
            "TextFrame2.ThreeD.ContourColor.RGB",
            "TextFrame2.ThreeD.ExtrusionColor.RGB",
            "TextFrame2.ThreeD.RotationX"
        })
            Check(textThreeD.Contains(p),
                "db0837 text threed fingerprint " + p);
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
