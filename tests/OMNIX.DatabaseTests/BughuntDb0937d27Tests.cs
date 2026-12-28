using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// db0937d27 (2026-12-27 09:37 Kabul, database lane). Backlog:
// (1) PowerPoint shape.format apply lacked the Excel db0907d27
// hardening: empty call and font args on a textless shape were
// silent no-ops reported as success, and nothing read back.
// (2) Theme Brightness live semantics: ColorFormat.Brightness
// is derived from the RGB value, so an RGB fill write moves it,
// but ExpectedShapeAfter/ExpectedExcelShapeFormatAfter cloned
// the before brightness -- the revert guard then saw a third
// value and refused every fill revert whose brightness moved.
// (3) Line cap/join (Line.Cap/Join, already slide-fingerprinted)
// were journal guard/restore-blind. (4) Shape-level glow /
// reflection / soft-edge (also fingerprinted) were journal
// guard/restore-blind. (5) PPT journal: shape.format font args
// on a textless shape (or an empty call) produced a non-
// truncated snapshot whose guard could never match.
// Word has no shape.format capability (checked registry), so
// Word parity is N/A this cycle.
internal static class BughuntDb0937d27Tests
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
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");

        // (3)+(4) new state particles, unknown defaults.
        var state = new JournalPptShapeState();
        foreach (string f in new[]
        {
            "LineCap", "LineJoin", "GlowRadius", "GlowColorOle",
            "GlowTransparency", "ReflectionType",
            "ReflectionSize", "ReflectionTransparency",
            "ReflectionOffset", "ReflectionBlur",
            "SoftEdgeRadius"
        })
            Check(state.GetType().GetField(f) != null,
                "db0937 state field " + f);
        Check(object.Equals(Field(state, "LineCap"), -1),
            "db0937 LineCap unknown default -1");
        Check(object.Equals(Field(state, "ReflectionType"), -1),
            "db0937 ReflectionType unknown default -1");

        // (3)+(4) changed fields ride along with line/fill writes.
        var lineFields = PowerPointFidelity.ShapeChangedFields(
            "shape.format",
            JObject.Parse("{\"lineColor\":\"#112233\"}"));
        Check(lineFields.Contains("LineCap") &&
              lineFields.Contains("LineJoin"),
            "db0937 shape.format line cap/join fields");
        var weightFields = PowerPointFidelity.ShapeChangedFields(
            "shape.line_weight",
            JObject.Parse("{\"weight\":2}"));
        Check(weightFields.Contains("LineCap") &&
              weightFields.Contains("LineJoin"),
            "db0937 line_weight cap/join fields");
        var fillFields = PowerPointFidelity.ShapeChangedFields(
            "shape.format",
            JObject.Parse("{\"fillColor\":\"#112233\"}"));
        foreach (string f in new[]
        {
            "GlowRadius", "GlowColorOle", "GlowTransparency",
            "ReflectionType", "ReflectionSize",
            "ReflectionTransparency", "ReflectionOffset",
            "ReflectionBlur", "SoftEdgeRadius"
        })
            Check(fillFields.Contains(f),
                "db0937 shape.format effect field " + f);
        // Font-only call must not drag effect fields in.
        var fontFields = PowerPointFidelity.ShapeChangedFields(
            "shape.format",
            JObject.Parse("{\"fontSize\":20}"));
        Check(!fontFields.Contains("GlowRadius") &&
              !fontFields.Contains("LineCap"),
            "db0937 font-only no effect/line fields");

        // (3)+(4) equality + clone completeness.
        var a = new JournalPptShapeState();
        var b = new JournalPptShapeState();
        Set(a, "LineCap", 2); Set(b, "LineCap", 2);
        Set(a, "LineJoin", 1); Set(b, "LineJoin", 3);
        Set(a, "GlowRadius", 5.0); Set(b, "GlowRadius", 5.0);
        Set(a, "GlowColorOle", "255"); Set(b, "GlowColorOle", "255");
        Set(a, "ReflectionType", 4); Set(b, "ReflectionType", 4);
        Set(a, "SoftEdgeRadius", 2.5); Set(b, "SoftEdgeRadius", 9.0);
        Check(PowerPointFidelity.ShapeFieldEquals(a, b, "LineCap"),
            "db0937 LineCap equals");
        Check(!PowerPointFidelity.ShapeFieldEquals(a, b, "LineJoin"),
            "db0937 LineJoin differs");
        Check(PowerPointFidelity.ShapeFieldEquals(a, b, "GlowRadius"),
            "db0937 GlowRadius equals");
        Check(PowerPointFidelity.ShapeFieldEquals(
                a, b, "GlowColorOle"),
            "db0937 GlowColorOle equals");
        Check(!PowerPointFidelity.ShapeFieldEquals(
                a, b, "SoftEdgeRadius"),
            "db0937 SoftEdgeRadius differs");
        Check(!PowerPointFidelity.ShapeFieldEquals(
                new JournalPptShapeState(),
                new JournalPptShapeState(), "LineCap"),
            "db0937 unknown LineCap never equals");
        var clone = PowerPointFidelity.CloneShape(a);
        Check(object.Equals(Field(clone, "LineCap"), 2) &&
              object.Equals(Field(clone, "GlowRadius"), 5.0) &&
              object.Equals(Field(clone, "ReflectionType"), 4),
            "db0937 clone carries new particles");

        // (2) brightness expectation follows the written RGB:
        // #336699 -> max channel 0x99=153 -> 153/255=0.6.
        var before = new JournalPptShapeState
        {
            FillType = 1, FillColorOle = "0",
            FillForeThemeColor = 5,
            FillForeTintAndShade = 0.4,
            FillForeBrightness = 0.1
        };
        var after = PowerPointFidelity.ExpectedShapeAfter(
            before, "shape.format",
            JObject.Parse("{\"fillColor\":\"#336699\"}"));
        Check(after.FillForeBrightness.HasValue &&
              Math.Abs(after.FillForeBrightness.Value - 0.6) < 0.001,
            "db0937 ppt expected brightness from RGB",
            "got " + after.FillForeBrightness);
        var cellAfter = PowerPointFidelity.ExpectedShapeAfter(
            before, "table.cell_format",
            JObject.Parse("{\"fillColor\":\"#FF0000\"}"));
        Check(cellAfter.FillForeBrightness.HasValue &&
              Math.Abs(cellAfter.FillForeBrightness.Value - 1.0) < 0.001,
            "db0937 cell expected brightness from RGB",
            "got " + cellAfter.FillForeBrightness);
        // Excel: OLE for #336699 = 0x33 + 0x66<<8 + 0x99<<16.
        int ole = 0x33 + (0x66 << 8) + (0x99 << 16);
        var xlAfter = PowerPointFidelity
            .ExpectedExcelShapeFormatAfter(before,
                JObject.Parse("{\"fillColor\":\"#336699\"}"),
                ole.ToString(), null, null);
        Check(xlAfter.FillForeBrightness.HasValue &&
              Math.Abs(xlAfter.FillForeBrightness.Value - 0.6) < 0.001,
            "db0937 excel expected brightness from OLE",
            "got " + xlAfter.FillForeBrightness);
        // Guard accepts the live post-write brightness.
        var live = PowerPointFidelity.CloneShape(after);
        live.FillType = 1;
        live.FillColorOle = ole.ToString();
        Check(PowerPointFidelity.GuardMatchesShape(live, before,
                after, new List<string>
                { "FillForeBrightness" }, "shape.format"),
            "db0937 guard accepts moved brightness");

        // (1) PPT apply parity (source-level, COM unproven).
        Check(engine.Contains(
                "set at least one of fillColor, lineColor, " +
                "fontColor, fontSize, bold"),
            "db0937 ppt shape.format empty no-op fail-closed");
        Check(engine.Contains(
                "Shape has no text frame; font formatting " +
                "cannot apply"),
            "db0937 ppt shape.format textless font fail-closed");
        Check(engine.Contains(
                "shape.format fill read-back verification failed") &&
              engine.Contains(
                  "shape.format line read-back verification failed") &&
              engine.Contains(
                  "shape.format font read-back verification failed"),
            "db0937 ppt shape.format read-back verification");

        // (5) PPT journal truncation for textless/empty format.
        Check(ppt.Contains("db0937d27") &&
              ppt.Contains("HasTextFrame"),
            "db0937 ppt journal textless truncation wired");

        // (3)+(4) capture/validate/restore wiring both hosts.
        foreach (string src in new[] { ppt, excel })
        {
            Check(src.Contains(".Line.Cap") &&
                  src.Contains(".Line.Join"),
                "db0937 cap/join capture+restore wired");
            Check(src.Contains(".Glow.Radius") &&
                  src.Contains(".Reflection.Type") &&
                  src.Contains(".SoftEdge.Radius"),
                "db0937 glow/reflection/softedge wired");
        }
        Check(ppt.Contains("case \"LineCap\":") &&
              ppt.Contains("case \"GlowRadius\":") &&
              ppt.Contains("case \"ReflectionType\":") &&
              ppt.Contains("case \"SoftEdgeRadius\":"),
            "db0937 ppt validate/restore cases");
        Check(fidelity.Contains("case \"LineCap\":") &&
              fidelity.Contains("case \"GlowRadius\":"),
            "db0937 fidelity equality cases");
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
