using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// db0537d27 (2026-12-27 05:37 Kabul, database lane). Backlog:
// ParagraphFormat2 particles + uniform Font2 capture/restore.
// Pre-fix: the unrestorable probe signed legacy ParagraphFormat
// only (indents/tab stops/default tab/bullet use-text invisible),
// and a UNIFORM rich shape (all highlighted/all-caps, indented,
// tab stops) probed reversible while Reject rewrote plain text
// and restored only legacy name/size/bold/alignment, flattening
// Font2/ParagraphFormat2 while claiming success. notes.clear
// captured no format at all.
internal static class BughuntDb0537d27Tests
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
        p[0] = "-1";            // Allcaps tri
        p[2] = "1";             // Caps=all (consistent, db0807d27)
        p[5] = "1.20";          // Kerning
        p[9] = "65535";         // Highlight RGB
        p[17] = "18.00";        // FirstLineIndent
        p[21] = "72.00:1;144.00:2"; // tab stops
        p[32] = "Calibri";      // bullet font name
        p[39] = "-1";           // bullet visible tri
        p[40] = "1";            // Font2 fill solid (db0607d27)
        return p;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        string journal = Source("src", "OMNIX.Core", "Tools",
            "ChangeJournal.cs");

        // Pure encode/decode: exact count, tri/enum/float/tab
        // validation; mixed (-2) never encodes as restorable.
        string encoded = PowerPointFidelity
            .RichTextFormatEncode(Particles());
        Check(encoded != null, "db0537 rich: uniform encodes");
        string[] back;
        Check(PowerPointFidelity.TryRichTextFormatDecode(
                encoded, out back) && back.Length ==
                PowerPointFidelity.RichTextFormatParticleCount &&
                back[21] == "72.00:1;144.00:2",
            "db0537 rich: round-trips tab stops");
        var mixed = Particles(); mixed[0] = "-2";
        Check(PowerPointFidelity.RichTextFormatEncode(mixed)
                == null,
            "db0537 rich: mixed tri refused");
        var badEnum = Particles(); badEnum[30] = "-1";
        Check(PowerPointFidelity.RichTextFormatEncode(badEnum)
                == null,
            "db0537 rich: negative bullet type refused");
        var badTab = Particles(); badTab[21] = "72.00";
        Check(PowerPointFidelity.RichTextFormatEncode(badTab)
                == null,
            "db0537 rich: malformed tab stop refused");
        var nan = Particles(); nan[18] = "NaN";
        Check(PowerPointFidelity.RichTextFormatEncode(nan)
                == null,
            "db0537 rich: NaN indent refused");
        Check(PowerPointFidelity.RichTextFormatEncode(
                new string[3]) == null &&
            !PowerPointFidelity.TryRichTextFormatDecode(
                "0\u001f0", out back),
            "db0537 rich: wrong count refused");

        // Changed-fields/guard/clone wiring.
        var before = new JournalPptShapeState
        {
            Alignment = 1, TextDirection = 0,
            RichTextFormat = encoded
        };
        var fields = PowerPointFidelity
            .TextDesignChangedFields(before, false);
        Check(fields.Contains("RichTextFormat"),
            "db0537 rich: text design captures rich field");
        var noRich = new JournalPptShapeState
        { Alignment = 1, TextDirection = 0 };
        Check(!PowerPointFidelity.TextDesignChangedFields(
                noRich, false).Contains("RichTextFormat"),
            "db0537 rich: absent rich not claimed");
        var after = PowerPointFidelity
            .ExpectedTextDesignAfter(before, false, "Calibri");
        Check(after.RichTextFormat == null,
            "db0537 rich: after is stamp-pending sentinel");
        var liveAfter = PowerPointFidelity.CloneShape(before);
        liveAfter.RichTextFormat = PowerPointFidelity
            .RichTextFormatEncode(Particles());
        var p2 = Particles(); p2[0] = "0"; p2[2] = "0";
        string flat = PowerPointFidelity
            .RichTextFormatEncode(p2);
        var stamped = PowerPointFidelity.CloneShape(after);
        stamped.RichTextFormat = flat;
        var liveFlat = PowerPointFidelity.CloneShape(before);
        liveFlat.RichTextFormat = flat;
        Check(PowerPointFidelity.TextFormatGuardAllows(
                liveFlat, before, stamped, fields),
            "db0537 rich: guard allows stamped after");
        Check(PowerPointFidelity.TextFormatGuardAllows(
                liveAfter, before, stamped, fields),
            "db0537 rich: guard allows before (retry)");
        var p3 = Particles(); p3[9] = "255";
        var liveEdited = PowerPointFidelity.CloneShape(before);
        liveEdited.RichTextFormat = PowerPointFidelity
            .RichTextFormatEncode(p3);
        Check(!PowerPointFidelity.TextFormatGuardAllows(
                liveEdited, before, stamped, fields),
            "db0537 rich: guard refuses third value");
        Check(PowerPointFidelity.CloneShape(before)
                .RichTextFormat == encoded &&
            PowerPointFidelity.ShapeFieldEquals(before,
                liveAfter, "RichTextFormat") &&
            !PowerPointFidelity.ShapeFieldEquals(before,
                liveEdited, "RichTextFormat"),
            "db0537 rich: clone + field equality");

        // COM wiring (source-level; COM itself unproven here):
        // probe + fingerprint sign ParagraphFormat2, capture
        // reads Font2/Para2, restore writes them back with
        // read-back, apply stamps the after rich format.
        foreach (string particle in new[]
        {
            "pf2.FirstLineIndent",
            "pf2.LeftIndent",
            "pf2.RightIndent",
            "pf2.TabStops.DefaultSpacing",
            "pf2.TabStops",
            "Bullet.UseTextColor", "Bullet.UseTextFont",
            "BaseLineAlignment", "HangingPunctuation",
            "CaptureRichTextFormat", "RestoreRichTextFormat",
            "_pendingTextSnapshot", "StampTextRichFormat"
        })
            Check(ppt.Contains(particle),
                "db0537 ppt: " + particle);
        Check(journal.Contains("RichTextFormat") &&
              journal.Contains("shape.RichTextFormat"),
            "db0537 journal: rich field + sanitize cap");
        int notesAt = ppt.IndexOf("NotesSnapshot(Ppt.Slide",
            StringComparison.Ordinal);
        string notes = notesAt < 0 ? "" : ppt.Substring(notesAt,
            Math.Min(3500, ppt.Length - notesAt));
        Check(!notes.Contains("if (applyDesign && shape"),
            "db0537 notes.clear: format captured too");
        Check(ppt.Contains("RichTextFormat == null"),
            "db0537 rich: uncaptured rich truncates snapshot");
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
