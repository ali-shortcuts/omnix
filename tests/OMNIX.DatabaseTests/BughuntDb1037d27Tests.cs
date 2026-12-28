using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// db1037d27 (2026-12-27 10:37 Kabul, database lane). Backlog:
// table cell fill/border journal particles, connector/tags.
// (1) table.cell_format fillColor journal-blind to
// FillTransparency, shadow, glow/reflection/soft-edge and
// ThreeD (shape.format parity db0937/db1007): a later user
// edit of those was invisible to the guard and Reject
// restored the fill colour claiming success over it.
// (2) Created-table fingerprint: cell fill signed only
// type/transparency/solid fore RGB (dormant fore under a
// background fill, back colour and theme/tint/brightness
// invisible); cell borders signed only visible + visible
// fore RGB/weight/dash (style, transparency, back colour,
// theme/tint/brightness, cap/join and every dormant
// particle of a hidden border invisible).
// (3) Connector fingerprint signed only connected shape
// ids/sites: changing connector Type (straight/elbow/
// curve) or connected state kept the hash. Shape/slide
// tags joined name=value with commas unescaped:
// {a="b,c=d"} collided with {a="b",c="d"}.
// (4) Shape fill fingerprint failed closed on EVERY solid
// fill (exemption listed background/mixed only), so a
// created solid shape's hash was always null and Reject
// never offered, though solid fore RGB is signed.
internal static class BughuntDb1037d27Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name,
        string detail = null)
    { _check(ok, name, detail); }

    private static readonly string[] CellFillRide =
    {
        "FillTransparency",
        "ShadowVisible", "ShadowType", "ShadowStyle",
        "ShadowColorOle", "ShadowBlur", "ShadowOffsetX",
        "ShadowOffsetY", "ShadowTransparency", "ShadowSize",
        "ShadowRotateWithShape",
        "GlowRadius", "GlowColorOle", "GlowTransparency",
        "ReflectionType", "ReflectionSize",
        "ReflectionTransparency", "ReflectionOffset",
        "ReflectionBlur", "SoftEdgeRadius",
        "ThreeDVisible", "ThreeDBevelTopType",
        "ThreeDBevelBottomType", "ThreeDDepth",
        "ThreeDExtrusionColorOle", "ThreeDContourColorOle",
        "ThreeDPresetMaterial", "ThreeDRotationX",
        "ThreeDRotationY", "ThreeDRotationZ",
        "ThreeDBevelTopDepth", "ThreeDBevelTopInset",
        "ThreeDBevelBottomDepth", "ThreeDBevelBottomInset",
        "ThreeDContourWidth", "ThreeDExtrusionColorType",
        "ThreeDPresetCamera", "ThreeDPresetLighting",
        "ThreeDPresetLightingDirection",
        "ThreeDPresetExtrusionDirection", "ThreeDProjectText",
        "ThreeDPerspective", "ThreeDFieldOfView",
        "ThreeDLightingAngle", "ThreeDZ"
    };

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");

        // (1) cell fill write guards every ride-along particle.
        var fields = PowerPointFidelity.ShapeChangedFields(
            "table.cell_format",
            JObject.Parse("{\"fillColor\":\"#112233\"}"));
        foreach (string f in CellFillRide)
            Check(fields.Contains(f),
                "db1037 cell fill field " + f);
        // Font-only cell format must not drag fill particles in.
        var fontFields = PowerPointFidelity.ShapeChangedFields(
            "table.cell_format",
            JObject.Parse("{\"fontSize\":20}"));
        Check(!fontFields.Contains("FillTransparency") &&
              !fontFields.Contains("ShadowVisible") &&
              !fontFields.Contains("ThreeDVisible"),
            "db1037 cell fontSize-only no fill fields");
        // Unknown ride-along particle truncates (evidence only),
        // never a guard that can never match.
        Check(ppt.Contains("field.StartsWith(\"Shadow\")") &&
              ppt.Contains("field == \"FillTransparency\""),
            "db1037 unknown shadow/transparency truncates");
        // Equality: unknown never equals, real values compare.
        var a = new JournalPptShapeState();
        var b = new JournalPptShapeState();
        Check(!PowerPointFidelity.ShapeFieldEquals(
                a, b, "FillTransparency"),
            "db1037 unknown FillTransparency never equals");
        a.FillTransparency = 0.25; b.FillTransparency = 0.25;
        a.ShadowVisible = 1; b.ShadowVisible = 0;
        Check(PowerPointFidelity.ShapeFieldEquals(
                a, b, "FillTransparency"),
            "db1037 FillTransparency equals");
        Check(!PowerPointFidelity.ShapeFieldEquals(
                a, b, "ShadowVisible"),
            "db1037 ShadowVisible differs");

        // (2) cell fill/border fingerprint particles (source;
        // COM unproven on Linux).
        foreach (string needle in new[]
        {
            "cellFill.BackColor.RGB",
            "cellFill.ForeColor.ObjectThemeColor",
            "cellFill.ForeColor.TintAndShade",
            "cellFill.ForeColor.Brightness",
            "cellFill.BackColor.ObjectThemeColor",
            "cellFill.BackColor.TintAndShade",
            "cellFill.BackColor.Brightness",
            "border.Style", "border.Transparency",
            "border.BackColor.RGB",
            "border.ForeColor.ObjectThemeColor",
            "border.ForeColor.TintAndShade",
            "border.ForeColor.Brightness",
            "border.BackColor.ObjectThemeColor",
            "border.Cap", "border.Join"
        })
            Check(ppt.Contains(needle),
                "db1037 cell fingerprint " + needle);

        // (3) connector type/connected state + length-prefixed
        // tags for shape and slide.
        foreach (string needle in new[]
        {
            "ConnectorFormat.Type",
            "ConnectorFormat.BeginConnected",
            "ConnectorFormat.EndConnected",
            "TagsFingerprint(shape.Tags",
            "TagsFingerprint(slide.Tags"
        })
            Check(ppt.Contains(needle),
                "db1037 connector/tags " + needle);
        Check(!ppt.Contains("tags.Add(shape.Tags.Name") &&
              !ppt.Contains("tags.Add(slide.Tags.Name"),
            "db1037 no unescaped tag join");
        Check(ppt.Contains("name.Length.ToString(inv)") &&
              ppt.Contains("value.Length.ToString(inv)"),
            "db1037 tags length-prefixed");

        // (4) solid fill is fingerprinted, not fail-closed.
        Check(ppt.Contains(
                "fill.Type !=\n                        " +
                "Office.MsoFillType.msoFillSolid &&"),
            "db1037 solid fill exempt from fail-closed");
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
