using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// db0907d27 (2026-12-27 09:07 Kabul, database lane). Backlog:
// (1) Excel shape.format had NO journal snapshot (only
// shape.text), set line colour without Line.Visible (dormant
// line stayed invisible = silent no-op), silently skipped
// font args on a textless shape, accepted an empty no-op call,
// and never read back. (2) Slide background: reverting to
// FollowMasterBackground left the OMNIX colour parked as the
// dormant fill; gradient dormant fill claimed restorable.
// (3) Fill back-colour/theme (ObjectThemeColor/TintAndShade/
// Brightness) and line arrowheads were guard/restore-blind.
// (4) ThreeD state was fingerprint-only, never captured/
// restored. (5) Word aggregate signature still recorded "na"
// both sides. (6) Excel bullet probe signed font name/size
// but not bullet font colour/bold/italic, and read dormant
// bullet particles when Bullet.Type was none.
internal static class BughuntDb0907d27Tests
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
        string ext = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExtensions.cs");
        string journal = Source("src", "OMNIX.Core", "Tools",
            "ChangeJournal.cs");

        // (3)+(4) new state particles exist with unknown defaults.
        var state = new JournalPptShapeState();
        foreach (string f in new[]
        {
            "FillBackColorOle", "FillForeThemeColor",
            "FillForeTintAndShade", "FillForeBrightness",
            "FillBackThemeColor", "FillBackTintAndShade",
            "FillBackBrightness", "LineBeginArrowStyle",
            "LineBeginArrowLength", "LineBeginArrowWidth",
            "LineEndArrowStyle", "LineEndArrowLength",
            "LineEndArrowWidth", "ThreeDVisible",
            "ThreeDBevelTopType", "ThreeDBevelBottomType",
            "ThreeDDepth", "ThreeDExtrusionColorOle",
            "ThreeDContourColorOle", "ThreeDPresetMaterial",
            "ThreeDRotationX", "ThreeDRotationY",
            "ThreeDRotationZ"
        })
            Check(state.GetType().GetField(f) != null,
                "db0907 state field " + f);
        Check(object.Equals(Field(state, "FillForeThemeColor"), -1),
            "db0907 theme unknown default -1");
        Check(object.Equals(Field(state, "LineEndArrowStyle"), -1),
            "db0907 arrow unknown default -1");

        // (3) changed-field sets carry the new particles.
        var fill = PowerPointFidelity.ShapeChangedFields(
            "shape.format",
            JObject.Parse("{\"fillColor\":\"#112233\"}"));
        foreach (string f in new[]
        {
            "FillBackColorOle", "FillForeThemeColor",
            "FillForeTintAndShade", "FillForeBrightness",
            "FillBackThemeColor", "FillBackTintAndShade",
            "FillBackBrightness"
        })
            Check(fill.Contains(f), "db0907 fill changed " + f);
        var line = PowerPointFidelity.ShapeChangedFields(
            "shape.format",
            JObject.Parse("{\"lineColor\":\"#112233\"}"));
        foreach (string f in new[]
        {
            "LineBeginArrowStyle", "LineBeginArrowLength",
            "LineBeginArrowWidth", "LineEndArrowStyle",
            "LineEndArrowLength", "LineEndArrowWidth"
        })
            Check(line.Contains(f), "db0907 line changed " + f);
        var weight = PowerPointFidelity.ShapeChangedFields(
            "shape.line_weight", new JObject());
        Check(weight.Contains("LineEndArrowStyle"),
            "db0907 line_weight carries arrows");
        var transp = PowerPointFidelity.ShapeChangedFields(
            "shape.transparency", new JObject());
        Check(transp.Contains("FillBackColorOle") &&
              transp.Contains("FillForeThemeColor"),
            "db0907 transparency carries fill back/theme");

        // (3)+(4) guard equality: unknown never matches, known
        // equal matches, different refuses.
        var a = new JournalPptShapeState();
        var b = new JournalPptShapeState();
        Check(!PowerPointFidelity.ShapeFieldEquals(a, b,
            "FillForeThemeColor"),
            "db0907 unknown theme never matches");
        Set(a, "FillForeThemeColor", 5);
        Set(b, "FillForeThemeColor", 5);
        Check(PowerPointFidelity.ShapeFieldEquals(a, b,
            "FillForeThemeColor"), "db0907 theme equal matches");
        Set(b, "FillForeThemeColor", 6);
        Check(!PowerPointFidelity.ShapeFieldEquals(a, b,
            "FillForeThemeColor"), "db0907 theme edit refuses");
        Set(a, "LineBeginArrowStyle", 3);
        Set(b, "LineBeginArrowStyle", 3);
        Check(PowerPointFidelity.ShapeFieldEquals(a, b,
            "LineBeginArrowStyle"), "db0907 arrow equal matches");
        Set(a, "ThreeDVisible", 1);
        Set(b, "ThreeDVisible", 1);
        Check(PowerPointFidelity.ShapeFieldEquals(a, b,
            "ThreeDVisible"), "db0907 threed visible matches");
        Set(a, "FillForeTintAndShade", 0.4);
        Set(b, "FillForeTintAndShade", 0.4);
        Check(PowerPointFidelity.ShapeFieldEquals(a, b,
            "FillForeTintAndShade"), "db0907 tint equal matches");
        Set(b, "FillForeTintAndShade", -0.4);
        Check(!PowerPointFidelity.ShapeFieldEquals(a, b,
            "FillForeTintAndShade"), "db0907 tint edit refuses");

        // Clone carries new particles (expected-after path).
        Set(a, "FillBackColorOle", "12345");
        var after = PowerPointFidelity.ExpectedShapeAfter(a,
            "shape.format",
            JObject.Parse("{\"fillColor\":\"#112233\"}"));
        Check(after != null && object.Equals(
            Field(after, "FillBackColorOle"), "12345"),
            "db0907 clone carries fill back colour");

        // COM wiring (source): capture/restore/validate.
        foreach (string p in new[]
        {
            "shape.Fill.BackColor.RGB",
            "shape.Fill.ForeColor.ObjectThemeColor",
            "shape.Fill.ForeColor.TintAndShade",
            "shape.Fill.BackColor.ObjectThemeColor",
            "shape.Line.BeginArrowheadStyle",
            "shape.Line.EndArrowheadLength",
            "shape.Line.EndArrowheadWidth",
            "shape.ThreeD.Visible",
            "shape.ThreeD.BevelTopType",
            "shape.ThreeD.ExtrusionColor.RGB",
            "shape.ThreeD.PresetMaterial",
            "shape.ThreeD.RotationX"
        })
            Check(ppt.Contains(p), "db0907 ppt wiring " + p);
        Check(ppt.Contains("\"FillBackColorOle\"") &&
              ppt.Contains("\"ThreeDVisible\""),
            "db0907 ppt restore/validate cases");

        // (2) slide-bg dormant colour.
        var follow = new JournalPptSlideState
        {
            FollowMasterBackground = 1,
            BackgroundFillType = 1,
            BackgroundColorOle = "255"
        };
        Check(PowerPointFidelity.CanRestoreSlideBackground(follow),
            "db0907 follow-master solid dormant restorable");
        var followGradient = new JournalPptSlideState
        {
            FollowMasterBackground = 1,
            BackgroundFillType = 3,
            BackgroundColorOle = null
        };
        Check(!PowerPointFidelity.CanRestoreSlideBackground(
            followGradient),
            "db0907 follow-master gradient dormant refused");
        var followUnknown = new JournalPptSlideState
        {
            FollowMasterBackground = 1,
            BackgroundFillType = -1
        };
        Check(!PowerPointFidelity.CanRestoreSlideBackground(
            followUnknown),
            "db0907 follow-master unknown dormant refused");
        string slideRestore = Segment(ppt,
            "Dormant fill first",
            "case \"Hidden\":");
        Check(slideRestore.Contains("Dormant") &&
              slideRestore.IndexOf("Background.Fill",
                  StringComparison.Ordinal) >= 0 &&
              slideRestore.IndexOf("msoTrue",
                  StringComparison.Ordinal) >
              slideRestore.IndexOf("Background.Fill",
                  StringComparison.Ordinal),
            "db0907 dormant fill written before follow-master");

        // (1) Excel shape.format journal + apply hardening.
        Check(excel.Contains("\"shape.format\"") &&
              Segment(excel, "capability == \"shape.format\"",
                  "return preview").Contains("JournalSnapshot"),
            "db0907 excel shape.format journalled");
        Check(excel.Contains("ExcelShapeFormatChangedFields") ||
              fidelity.Contains("ExcelShapeFormatChangedFields"),
            "db0907 excel format changed-fields helper");
        string apply = Segment(ext, "case \"shape.format\": {",
            "case \"page.margins\":");
        Check(apply.Contains("Line.Visible"),
            "db0907 excel line colour makes line visible");
        Check(apply.Contains("at least one"),
            "db0907 excel empty shape.format refused");
        Check(apply.Contains("no text frame"),
            "db0907 excel font args on textless shape refused");
        Check(apply.Contains("read-back"),
            "db0907 excel shape.format read-back verified");
        // Excel capture/restore carry fill/line/font particles.
        string capture = Segment(excel,
            "CaptureExcelShapeFormat(", "RestoreExcelShapeFormat(");
        foreach (string p in new[]
        {
            "FillType", "FillColorOle", "LineVisible",
            "LineColorOle", "FontColorOle", "FontSize", "Bold",
            "FillBackColorOle", "LineEndArrowStyle"
        })
            Check(capture.Contains(p),
                "db0907 excel capture " + p);

        // (5) Word aggregate na fail-closed.
        Check(word.Contains("aggregate") &&
              Segment(word, "Rich runs (db0407d27)",
                  "GuardHash").Contains("\"na\""),
            "db0907 word aggregate na fail-closed");

        // (6) Excel bullet font colour + dormant skip.
        Check(excel.Contains("Bullet.Font.Fill.ForeColor.RGB"),
            "db0907 excel bullet font colour signed");
        Check(excel.Contains("Bullet.Font.Bold"),
            "db0907 excel bullet font bold signed");
        Check(excel.Contains("msoBulletNone") ||
              excel.Contains("Bullet.Type ==") ||
              excel.Contains("Bullet.Type !="),
            "db0907 excel dormant bullet skipped");

        Check(journal.Contains("FillBackColorOle"),
            "db0907 journal field declared");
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
