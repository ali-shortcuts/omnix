using System;
using System.IO;
using System.Text.RegularExpressions;

// Bug hunt db1937 lane C (Word/PowerPoint capability): the apply files
// are COM-bound and not compiled into this suite, so pin the source
// contracts (same style as BughuntWordPpt1107Tests). Real Word/
// PowerPoint behaviour remains unproven on Linux.
internal static class BughuntDb1937cTests
{
    public static void Run(Action<bool, string> check)
    {
        string root = null;
        for (var dir = new DirectoryInfo(
                AppDomain.CurrentDomain.BaseDirectory);
             dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            { root = dir.FullName; break; }
        check(root != null, "db1937c repo root found for source pins");
        if (root == null) return;

        Func<string, string> read = rel => File.ReadAllText(Path.Combine(
            root, rel.Replace('/', Path.DirectorySeparatorChar)));
        string word = read(
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");
        string ext = read(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        string ppt = read(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        Func<string, string, int> count = (src, needle) =>
            Regex.Matches(src, Regex.Escape(needle)).Count;

        // 7: writable/protected precheck for every Word write, at
        // preview and apply (lane) and at Extensions apply entry.
        check(count(word, "RequireWritable(doc);") >= 3,
            "db1937c word lane RequireWritable at preview+apply+template");
        check(ext.IndexOf("OfficeCapabilityWordLane.RequireWritable(doc)",
                StringComparison.Ordinal) >= 0,
            "db1937c extensions word writable/protected precheck");
        // Template numeric dates/times validated before mutate;
        // drop-down value must be a list entry, locked control refused.
        check(count(word, "ValidateTemplateDates(a);") == 2 &&
            word.IndexOf("is not a possible calendar date",
                StringComparison.Ordinal) >= 0 &&
            word.IndexOf("is not a possible time of day",
                StringComparison.Ordinal) >= 0,
            "db1937c template date/time validated at preview+apply");
        check(count(word, "ValidateContentControlText(control") == 2 &&
            word.IndexOf("wdContentControlDropdownList",
                StringComparison.Ordinal) >= 0 &&
            word.IndexOf("not one of that drop-down",
                StringComparison.Ordinal) >= 0 &&
            word.IndexOf("LockContents", StringComparison.Ordinal) >= 0,
            "db1937c dropdown outside-list and locked control refused");

        // 10: content_control.delete ambiguity, header/footer cleaning.
        check(ext.IndexOf("refusing an ambiguous delete",
                StringComparison.Ordinal) >= 0 &&
            ext.IndexOf("titleOrTag is required",
                StringComparison.Ordinal) >= 0,
            "db1937c content_control.delete ambiguous/empty refused");
        // Provenance (DB4): the pin spelled the call
        // Tools.WordReview.…; the file now imports
        // OMNIX.Core.Tools, so the same
        // WordReview.AppliedHeaderFooterText (CleanField inside)
        // is written unqualified at both first-page sites.
        check(count(ext, "WordReview.AppliedHeaderFooterText(id,CapabilityArgs.RequiredText(a))") == 2,
            "db1937c first-page header/footer text CleanField-cleaned");

        // 9: invalid Word enums error instead of silent defaults.
        // Provenance (DB4): PPT text.paragraph alignment gained
        // justify (catalog, plan RequireChoice and apply all
        // list left|center|right|justify), so the rejection
        // message names all four; invalid values still throw.
        foreach (string needle in new[] {
            "case must be upper, lower, title or sentence",
            "color must be none, yellow",
            "alignment must be top, center or bottom",
            "alignment must be left, center, right or justify" })
            check(ext.IndexOf(needle, StringComparison.Ordinal) >= 0,
                "db1937c invalid enum rejected: " + needle);
        check(ext.IndexOf("CapabilityArgs.S(a,\"case\",\"upper\")",
                StringComparison.Ordinal) < 0 &&
            ext.IndexOf("CapabilityArgs.S(a,\"color\",\"yellow\")",
                StringComparison.Ordinal) < 0,
            "db1937c no silent upper/yellow enum defaults remain");
        // Validate-all-before-mutate particles.
        check(ext.IndexOf("float? li=CapabilityArgs.Has(a,\"left\")?(float)CapabilityArgs.D(a,\"left\",0,-1000,1000):(float?)null;",
                StringComparison.Ordinal) >= 0 &&
            ext.IndexOf("int? ole=co.Length>0?(int?)CapabilityArgs.ColorOle(co):null",
                StringComparison.Ordinal) >= 0 &&
            ext.IndexOf("int fillOle=fill.Length>0?CapabilityArgs.ColorOle(fill):0",
                StringComparison.Ordinal) >= 0 &&
            ext.IndexOf("double seconds=CapabilityArgs.D(a,\"seconds\",5,0,3600)",
                StringComparison.Ordinal) >= 0,
            "db1937c indent/text.font/cell_format/advance validate before mutate");

        // 8: numeric shape-name ambiguity + duplicate names, both
        // resolvers; rename cannot create numeric/duplicate names.
        check(ppt.IndexOf("is ambiguous: index",
                StringComparison.Ordinal) >= 0 &&
            ppt.IndexOf("ResolveShapeChecked",
                StringComparison.Ordinal) >= 0 &&
            ext.IndexOf("ResolveShapeChecked",
                StringComparison.Ordinal) >= 0,
            "db1937c numeric/duplicate shape ambiguity refused both resolvers");
        check(ext.IndexOf("purely numeric shape name would be ambiguous",
                StringComparison.Ordinal) >= 0,
            "db1937c shape.rename refuses numeric/duplicate names");
        // Preview target validation overload + apply-time ValidateTarget.
        check(ppt.IndexOf("public static string DescribePreview(Ppt.Presentation pres,",
                StringComparison.Ordinal) >= 0 &&
            count(ppt, "ValidateTarget(activePres, id, a") == 1 &&
            count(ppt, "ValidateTarget(pres, id, a") == 1,
            "db1937c ppt preview overload and apply validate live target");
        // Rollback on verify failure for multi-field/loop applies.
        foreach (string needle in new[] {
            "footer.Text = oldText", "targetShape.AlternativeText = oldAlt",
            "format.CropLeft = oldLeft", "table.HorizBanding = oldH",
            "series.Item(i).HasDataLabels = oldLabels[i]",
            "notes.TextFrame.TextRange.Text = before",
            "oldTransitions[i].Key", "added.Delete()",
            "ChartSet(chart, \"HasLegend\", oldHasLegend)" })
            check(ppt.IndexOf(needle, StringComparison.Ordinal) >= 0,
                "db1937c ppt rollback on verify failure: " + needle);
        // Animation seconds/effect parsed before AddEffect mutates.
        check(ppt.IndexOf("float? seconds = CapabilityArgs.Has(a, \"seconds\")",
                StringComparison.Ordinal) >= 0 &&
            ppt.IndexOf("float? seconds", StringComparison.Ordinal) <
            ppt.IndexOf("sequence.AddEffect", StringComparison.Ordinal),
            "db1937c animation.set validates before adding effect");
    }
}
