using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Cross-app handoff (opt-in, privacy), read-only citations, skill picker.
internal static class CrossAppTests
{
    private static SkillPack Pack(string id, SkillHost host, int priority = 0)
    {
        return new SkillPack
        {
            Id = id, Version = "0.2", Host = host,
            TitleEn = id + " EN", TitleFa = id + " FA",
            Triggers = new[] { id }, TaskTypes = new string[0],
            Priority = priority, Instructions = "x", Checks = new[] { "y" },
            Examples = new string[0], Source = "bundled"
        };
    }

    public static void Run(Action<bool, string> check,
                           Action<object, object, string> eq)
    {
        var now = new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);
        var ctx = new OfficeContext
        {
            Host = HostType.Excel,
            DocumentName = "sales.xlsx",
            DocumentPath = @"C:\Users\ali\secret\sales.xlsx",
            ContainerName = "Sheet1",
            SelectionAddress = "$A$1:$B$2",
            SelectionText = "Total 500 api_key=sk-" + "1234567890abcdef see https://example.com/x?key=abc",
            ValuesPreview = "A1=Total B1=500",
            FormulasPreview = "='C:\\Users\\ali\\other.xlsx'!A1"
        };

        // --- handoff: opt-in gate, redaction, no path, cap, expiry
        check(CrossAppHandoff.Create(ctx, false, now) == null,
              "handoff: no opt-in, no packet");
        check(CrossAppHandoff.Create(null, true, now) == null,
              "handoff: null context, no packet");
        check(CrossAppHandoff.Create(new OfficeContext(), true, now) == null,
              "handoff: empty context, no packet");
        var packet = CrossAppHandoff.Create(ctx, true, now);
        check(packet != null, "handoff: opt-in creates packet");
        eq("Excel", packet.SourceHost, "handoff: source host");
        check(!packet.Body.Contains("sk-" + "1234567890abcdef"),
              "handoff: secret redacted from body");
        check(!packet.Body.Contains("Users") && !packet.Body.Contains("other.xlsx"),
              "handoff: paths/formulas excluded");
        check(!CrossAppHandoff.PreviewText(packet).Contains(@"C:\"),
              "handoff: preview has no file path");
        eq(now.AddMinutes(30), packet.ExpiresUtc, "handoff: 30min expiry");
        var longCtx = new OfficeContext
        {
            Host = HostType.Word, DocumentName = "a.docx",
            SelectionText = new string('x', 20000)
        };
        var longPacket = CrossAppHandoff.Create(longCtx, true, now, 9999);
        check(longPacket.Body.Length <= CrossAppHandoff.MaxBodyChars + 1,
              "handoff: body capped");
        eq(now.AddMinutes(CrossAppHandoff.MaxTtlMinutes), longPacket.ExpiresUtc,
           "handoff: ttl clamped");

        // --- receive rules: different host only, not expired
        check(CrossAppHandoff.CanReceive(packet, HostType.Word, now),
              "handoff: Excel->Word allowed");
        check(!CrossAppHandoff.CanReceive(packet, HostType.Excel, now),
              "handoff: same host refused");
        check(!CrossAppHandoff.CanReceive(packet, HostType.Word, now.AddMinutes(31)),
              "handoff: expired refused");

        // --- model rendering: fenced untrusted + provenance
        string rendered = CrossAppHandoff.RenderForModel(packet);
        check(rendered.Contains("UNTRUSTED") && rendered.Contains("Excel: sales.xlsx"),
              "handoff: rendered fenced with source label");

        // --- store: save/peek/consume one-shot, discard, expiry purge
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-handoff-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "packet.dat");
        var store = new CrossAppHandoffStore(path);
        check(store.Peek(HostType.Word, now) == null, "store: empty peek null");
        check(store.Save(packet), "store: save ok");
        check(store.Peek(HostType.Excel, now) == null,
              "store: same-host peek null (packet kept)");
        var peeked = store.Peek(HostType.Word, now);
        check(peeked != null && peeked.Id == packet.Id, "store: peek other host");
        check(store.Consume(HostType.Word, false, now) == null,
              "store: consume without opt-in refused");
        check(store.Peek(HostType.Word, now) != null,
              "store: refused consume keeps packet");
        var consumed = store.Consume(HostType.Word, true, now);
        check(consumed != null && consumed.Id == packet.Id, "store: consume ok");
        check(store.Peek(HostType.Word, now) == null && !File.Exists(path),
              "store: one-shot, stored copy deleted");
        check(store.Save(packet), "store: re-save ok");
        check(store.Peek(HostType.Word, now.AddMinutes(31)) == null
              && !File.Exists(path), "store: expired purged on peek");
        check(store.Save(packet), "store: save for discard");
        store.Discard();
        check(!File.Exists(path), "store: discard deletes");
        // Corrupt file fails closed, never throws.
        Directory.CreateDirectory(dir);
        File.WriteAllText(path, "not json {{{");
        check(store.Peek(HostType.Word, now) == null, "store: corrupt fails closed");
        try { Directory.Delete(dir, true); } catch { }

        // --- store boundary: hand-built/tampered packets normalized ---
        string dir2 = Path.Combine(Path.GetTempPath(),
            "omnix-handoff-" + Guid.NewGuid().ToString("N"));
        var store2 = new CrossAppHandoffStore(Path.Combine(dir2, "packet.dat"));
        var tampered = new CrossAppHandoffPacket
        {
            Id = "t1", SourceHost = "word",
            DocumentName = @"C:\Users\ali\secret\letter.docx",
            ContainerName = "api_key=sk-" + "1234567890abcdef",
            Body = "hello", CreatedUtc = now,
            ExpiresUtc = now.AddDays(30)
        };
        check(store2.Save(tampered), "handoff: tampered packet saved normalized");
        var loadedTampered = store2.Peek(HostType.Excel, now);
        check(loadedTampered != null
              && loadedTampered.SourceHost == "Word"
              && loadedTampered.DocumentName == "letter.docx"
              && !loadedTampered.ContainerName.Contains("sk-" + "1234567890abcdef")
              && loadedTampered.ExpiresUtc
                  == now.AddMinutes(CrossAppHandoff.MaxTtlMinutes),
              "handoff: name-only, redacted, expiry clamped at boundary");
        check(!store2.Save(new CrossAppHandoffPacket
            {
                SourceHost = "Outlook", Body = "x",
                CreatedUtc = now, ExpiresUtc = now.AddMinutes(5)
            }), "handoff: unknown source host refused at save");
        check(!store2.Save(new CrossAppHandoffPacket
            {
                SourceHost = "Word", Body = "x",
                CreatedUtc = now, ExpiresUtc = now
            }), "handoff: expiry not after creation refused at save");
        try { Directory.Delete(dir2, true); } catch { }

        // --- read-only citations: derive
        var xl = ReadOnlyCitations.Derive("Excel",
            "{\"sheet\":\"Data\",\"row\":2,\"column\":1,\"rows\":10,\"columns\":3}");
        check(xl.Count == 1 && xl[0].Sheet == "Data" && xl[0].Address == "A2:C11"
              && xl[0].Kind == CitationKind.ReadOnlySource,
              "cite: excel section derived");
        var wd = ReadOnlyCitations.Derive("Word", "{\"paragraph\":4}");
        check(wd.Count == 1 && wd[0].Sheet == "¶4", "cite: word paragraph derived");
        var pp = ReadOnlyCitations.Derive("PowerPoint", "{\"slide\":3,\"shape\":2}");
        check(pp.Count == 1 && pp[0].Sheet == "Slide 3 / shape 2",
              "cite: ppt slide/shape derived");
        eq(0, ReadOnlyCitations.Derive("Excel", "{\"row\":1}").Count,
           "cite: no sheet, no citation");
        eq(0, ReadOnlyCitations.Derive("Word", "{\"paragraph\":0}").Count,
           "cite: paragraph 0, no citation");
        eq(0, ReadOnlyCitations.Derive("Excel", "junk").Count,
           "cite: malformed args, no citation");

        // --- read-only citations: navigation parsing (validated, reveal-only)
        var navXl = ReadOnlyCitations.TryParseNavigation(HostType.Excel, xl[0]);
        check(navXl != null && navXl.ToolName == ToolNames.HighlightRange
              && navXl.ArgumentsJson.Contains("\"A2:C11\""),
              "cite-nav: excel reveal target");
        check(ReadOnlyCitations.TryParseNavigation(HostType.Excel,
                  new CellCitation { Sheet = "Data", Address = "[Book]Data!A1" }) == null,
              "cite-nav: qualified address refused");
        check(ReadOnlyCitations.TryParseNavigation(HostType.Excel,
                  new CellCitation { Sheet = "Bad[Sheet", Address = "A1" }) == null,
              "cite-nav: invalid sheet refused");
        var navWd = ReadOnlyCitations.TryParseNavigation(HostType.Word, wd[0]);
        check(navWd != null && navWd.ToolName == ToolNames.ReadDocumentSection
              && navWd.ArgumentsJson.Contains("\"paragraph\":4"),
              "cite-nav: word paragraph reveal target");
        var navPp = ReadOnlyCitations.TryParseNavigation(HostType.PowerPoint, pp[0]);
        check(navPp != null && navPp.ArgumentsJson.Contains("\"slide\":3")
              && navPp.ArgumentsJson.Contains("\"shape\":2"),
              "cite-nav: ppt slide/shape reveal target");
        var navNamed = ReadOnlyCitations.TryParseNavigation(HostType.PowerPoint,
            new CellCitation { Sheet = "Slide 5 / Title 1" });
        check(navNamed != null && navNamed.ArgumentsJson.Contains("\"slide\":5")
              && !navNamed.ArgumentsJson.Contains("shape"),
              "cite-nav: named shape navigates to slide only");
        check(ReadOnlyCitations.TryParseNavigation(HostType.Word, xl[0]) == null,
              "cite-nav: excel citation not navigable in Word");
        check(ReadOnlyCitations.TryParseNavigation(HostType.PowerPoint,
                  new CellCitation { Sheet = "Slide 0" }) == null,
              "cite-nav: slide 0 refused");
        check(!ToolNames.IsWriteTool(navWd.ToolName)
              && navXl.ToolName == ToolNames.HighlightRange,
              "cite-nav: targets are reveal/read tools, never writes");

        // Word story/start reads (the real schema) get a chip + nav.
        var wdStory = ReadOnlyCitations.Derive("Word",
            "{\"story\":\"main\",\"start\":100,\"count\":500}");
        check(wdStory.Count == 1 && wdStory[0].Sheet == "Word main chars 100-600",
              "cite: word story/start derived");
        var navStory = ReadOnlyCitations.TryParseNavigation(
            HostType.Word, wdStory[0]);
        check(navStory != null
              && navStory.ArgumentsJson.Contains("\"story\":\"main\"")
              && navStory.ArgumentsJson.Contains("\"start\":100")
              && navStory.ArgumentsJson.Contains("\"count\":500"),
              "cite-nav: word story reveal target");
        var wdHeader = ReadOnlyCitations.Derive("Word",
            "{\"story\":\"header\"}");
        check(wdHeader.Count == 1
              && wdHeader[0].Sheet == "Word primaryheader",
              "cite: word header alias normalized");
        eq(0, ReadOnlyCitations.Derive("Word",
            "{\"story\":\"bogus\",\"start\":0}").Count,
           "cite: unknown word story, no citation");
        eq(0, ReadOnlyCitations.Derive("Word",
            "{\"story\":\"main\",\"start\":-5}").Count,
           "cite: negative word start, no citation");
        check(ReadOnlyCitations.TryParseNavigation(HostType.Word,
                  new CellCitation { Sheet = "Word main chars 0-99999" }) == null,
              "cite-nav: oversized word range refused");
        // PowerPoint notes reads reveal notes, not shape 1.
        var ppNotes = ReadOnlyCitations.Derive("PowerPoint",
            "{\"slide\":3,\"part\":\"notes\"}");
        check(ppNotes.Count == 1 && ppNotes[0].Sheet == "Slide 3 notes",
              "cite: ppt notes derived");
        var navNotes = ReadOnlyCitations.TryParseNavigation(
            HostType.PowerPoint, ppNotes[0]);
        check(navNotes != null
              && navNotes.ArgumentsJson.Contains("\"part\":\"notes\"")
              && !navNotes.ArgumentsJson.Contains("shape"),
              "cite-nav: ppt notes reveal target");
        eq(0, ReadOnlyCitations.Derive("Excel",
            "{\"sheet\":\"Bad[Sheet\",\"row\":1,\"column\":1}").Count,
           "cite: invalid excel sheet, no citation");

        // --- skill picker
        var packs = new List<SkillPack>
        {
            Pack("excel-database", SkillHost.Excel, 10),
            Pack("word-document", SkillHost.Word, 10),
            Pack("afghan-business", SkillHost.Any, 5),
            Pack("excel-database", SkillHost.Excel, 1) // dupe id
        };
        var options = SkillPicker.Options(packs, SkillHost.Excel, false, "Auto");
        eq(3, options.Count, "picker: Auto + host-compatible deduped");
        check(options[0].IsAuto && options[1].Id == "excel-database"
              && options[2].Id == "afghan-business",
              "picker: Auto first, exact-host before Any");
        check(options[1].Label.Contains("v0.2"), "picker: two-number version label");
        var faOptions = SkillPicker.Options(packs, SkillHost.Word, true, "خودکار");
        check(faOptions.Any(o => o.Id == "word-document" && o.Label.Contains("FA"))
              && !faOptions.Any(o => o.Id == "excel-database"),
              "picker: fa labels, other-host excluded");
        check(SkillPicker.Resolve(packs, SkillHost.Excel, null) == null,
              "picker: null = Auto");
        check(SkillPicker.Resolve(packs, SkillHost.Excel, "auto") == null,
              "picker: 'auto' = Auto");
        check(SkillPicker.Resolve(packs, SkillHost.Excel, "word-document") == null,
              "picker: other-host pin falls back to Auto");
        check(SkillPicker.Resolve(packs, SkillHost.Excel, "nope") == null,
              "picker: unknown pin falls back to Auto");
        var pinned = SkillPicker.Effective(packs, SkillHost.Excel,
            "afghan-business", "build a database");
        check(pinned.Count == 1 && pinned[0].Id == "afghan-business",
              "picker: pin overrides auto-routing, exactly one pack");
        var auto = SkillPicker.Effective(packs, SkillHost.Excel, null,
            "excel-database please");
        check(auto.Count >= 1 && auto[0].Id == "excel-database",
              "picker: Auto keeps deterministic routing");
    }
}
