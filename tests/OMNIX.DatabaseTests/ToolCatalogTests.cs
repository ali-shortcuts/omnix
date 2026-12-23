using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Tools;

// Pure tests for the Tools-page catalog (ToolCatalog.cs): grouping order,
// en/fa/id/category search, empty/null handling, icon mapping, counts and
// display-description fallback. No Office required; the UI feeds entries
// copied from OfficeCapabilityRegistry descriptors plus built-in sections.
public static class ToolCatalogTests
{
    public static void Run(Action<bool, string> check)
    {
        GroupingOrderTests(check);
        SearchTests(check);
        EmptyAndNullTests(check);
        IconTests(check);
        CountTests(check);
        DisplayDescriptionTests(check);
    }

    private static ToolCatalogEntry E(string host, string id, string category,
        string description = null, string descriptionFa = null, string arguments = null)
    {
        return new ToolCatalogEntry(host, id, category,
            description ?? ("Does " + id), descriptionFa, arguments ?? string.Empty);
    }

    private static List<ToolCatalogEntry> Sample()
    {
        // Deliberately shuffled: grouping must impose catalog order.
        return new List<ToolCatalogEntry>
        {
            E("PowerPoint", "slide.add", "Slides", "Add a slide."),
            E("Word", "table.add", "Tables", "Add a table to the document."),
            E("Excel", "worksheet.add", "Worksheet",
                "Add a new worksheet.", "افزودن برگهٔ تازه"),
            E("Skills", "skill.database", "Skills", "Build a shop database."),
            E("Excel", "chart.create", "Chart", "Create a chart from a range."),
            E("Database", "database.build", "Database", "Build a database."),
            E("Word", "comment.add", "Review", "Add a review comment."),
            E("Excel", "range.merge", "Range", "Merge a bounded range."),
            E("Excel", "chart.delete", "Chart", "Delete a chart."),
            E("PowerPoint", "shape.add", "Shapes", "Add a shape to a slide."),
            E("Formulas", "formula.sum", "Formulas", "Sum a column."),
            E("Word", "bookmark.add", "Bookmarks", "Add a bookmark."),
        };
    }

    private static void GroupingOrderTests(Action<bool, string> check)
    {
        var groups = ToolCatalog.Group(Sample(), null, "en");

        // Host order: Excel, Word, PowerPoint, then built-in sections
        // alphabetically (Database, Formulas, Skills).
        check(groups.Select(g => g.Host).Distinct().SequenceEqual(new[]
            { "Excel", "Word", "PowerPoint", "Database", "Formulas", "Skills" }),
            "toolcatalog: host order Excel/Word/PowerPoint then others alphabetical");

        // Categories alphabetical within a host.
        check(groups.Where(g => g.Host == "Excel").Select(g => g.Title)
                .SequenceEqual(new[] { "Chart", "Range", "Worksheet" }),
            "toolcatalog: Excel categories alphabetical");
        check(groups.Where(g => g.Host == "Word").Select(g => g.Title)
                .SequenceEqual(new[] { "Bookmarks", "Review", "Tables" }),
            "toolcatalog: Word categories alphabetical");

        // Entries ordered by Id within a category; Category aliases Title.
        var chart = groups.First(g => g.Host == "Excel" && g.Title == "Chart");
        check(chart.Entries.Select(e => e.Id)
                .SequenceEqual(new[] { "chart.create", "chart.delete" }),
            "toolcatalog: entries ordered by Id");
        check(chart.Category == "Chart" && chart.Count == 2,
            "toolcatalog: group Category alias and Count");

        // Every entry lands in exactly one group.
        check(ToolCatalog.MatchedCount(groups) == Sample().Count,
            "toolcatalog: grouping keeps every entry once");

        // Host/category grouping is case-insensitive, known hosts get
        // canonical casing, entries themselves are not mutated.
        var mixed = new List<ToolCatalogEntry>
        {
            E("excel", "a.one", "range"),
            E("EXCEL", "a.two", "Range"),
            E("My Section", "b.one", "Misc"),
        };
        var mixedGroups = ToolCatalog.Group(mixed, "", "en");
        check(mixedGroups.Count == 2 &&
              mixedGroups[0].Host == "Excel" && mixedGroups[0].Count == 2 &&
              mixedGroups[1].Host == "My Section",
            "toolcatalog: case-insensitive host/category grouping, canonical casing");
        check(mixed[0].Host == "excel",
            "toolcatalog: grouping does not mutate entries");

        // Arbitrary hosts sort after PowerPoint, alphabetically among
        // themselves, regardless of input order.
        var arbitrary = ToolCatalog.Group(new List<ToolCatalogEntry>
        {
            E("Zeta", "z.one", "Misc"),
            E("PowerPoint", "slide.add", "Slides"),
            E("alpha", "a.one", "Misc"),
        }, null, "en");
        check(arbitrary.Select(g => g.Host)
                .SequenceEqual(new[] { "PowerPoint", "alpha", "Zeta" }),
            "toolcatalog: arbitrary hosts after Office hosts, alphabetical");
    }

    private static void SearchTests(Action<bool, string> check)
    {
        var sample = Sample();

        // English description substring, case-insensitive.
        var byDescription = ToolCatalog.Group(sample, "CHART", "en");
        check(ToolCatalog.MatchedCount(byDescription) == 2 &&
              byDescription.All(g => g.Title == "Chart"),
            "toolcatalog: search English description case-insensitive");

        // Id substring.
        var byId = ToolCatalog.Group(sample, "worksheet.", "en");
        check(ToolCatalog.MatchedCount(byId) == 1 &&
              byId[0].Entries[0].Id == "worksheet.add",
            "toolcatalog: search by id");

        // Category substring (matches the whole category).
        var byCategory = ToolCatalog.Group(sample, "slides", "en");
        check(byCategory.Count == 1 && byCategory[0].Title == "Slides" &&
              byCategory[0].Count == 1,
            "toolcatalog: search by category");

        // Persian description substring.
        var byFa = ToolCatalog.Group(sample, "برگه", "fa");
        check(ToolCatalog.MatchedCount(byFa) == 1 &&
              byFa[0].Entries[0].Id == "worksheet.add",
            "toolcatalog: search Persian description substring");

        // Host name finds the whole host/section.
        var byHost = ToolCatalog.Group(sample, "powerpoint", "en");
        check(ToolCatalog.MatchedCount(byHost) == 2 &&
              byHost.All(g => g.Host == "PowerPoint"),
            "toolcatalog: search by host");

        // Query is trimmed; no match yields no groups (not an error).
        check(ToolCatalog.MatchedCount(ToolCatalog.Group(sample, "  chart  ", "en")) == 2,
            "toolcatalog: query trimmed");
        check(ToolCatalog.Group(sample, "no-such-tool-xyz", "en").Count == 0,
            "toolcatalog: no match yields empty groups");

        // Matches() agrees with Group() for a single entry.
        check(ToolCatalog.Matches(sample[2], "برگه") &&
              !ToolCatalog.Matches(sample[2], "chart") &&
              ToolCatalog.Matches(sample[2], null) &&
              !ToolCatalog.Matches(null, "chart"),
            "toolcatalog: Matches single-entry semantics");
    }

    private static void EmptyAndNullTests(Action<bool, string> check)
    {
        var sample = Sample();
        check(ToolCatalog.MatchedCount(ToolCatalog.Group(sample, "", "en")) == sample.Count,
            "toolcatalog: empty query matches all");
        check(ToolCatalog.MatchedCount(ToolCatalog.Group(sample, "   ", null)) == sample.Count,
            "toolcatalog: whitespace query / null language matches all");
        check(ToolCatalog.Group(null, "chart", "en").Count == 0,
            "toolcatalog: null entries yields empty groups");
        check(ToolCatalog.Group(new List<ToolCatalogEntry>(), null, null).Count == 0,
            "toolcatalog: empty entries yields empty groups");

        // Null items are skipped; missing host/category get Other/General.
        var sparse = new List<ToolCatalogEntry>
        {
            null,
            new ToolCatalogEntry(),
            E(null, "x.one", null),
            E("Excel", "a.one", "Range"),
        };
        var groups = ToolCatalog.Group(sparse, null, "en");
        check(ToolCatalog.MatchedCount(groups) == 3 &&
              groups.Any(g => g.Host == ToolCatalog.OtherHost &&
                              g.Title == ToolCatalog.GeneralCategory &&
                              g.Count == 2) &&
              groups[0].Host == "Excel",
            "toolcatalog: null items skipped, Other/General fallback group");

        // Search still works when description fields are null.
        check(ToolCatalog.MatchedCount(ToolCatalog.Group(sparse, "x.one", "en")) == 1,
            "toolcatalog: search tolerates null descriptions");
    }

    private static void IconTests(Action<bool, string> check)
    {
        // Known registry categories (sampled across all three hosts plus
        // shared and built-in categories).
        check(ToolCatalog.CategoryIcon("Range", "Excel") == "▦",
            "toolcatalog: icon Range");
        check(ToolCatalog.CategoryIcon("Formula", "Excel") == "ƒ" &&
              ToolCatalog.CategoryIcon("Formulas", "Formulas") == "ƒ",
            "toolcatalog: icon Formula/Formulas");
        check(ToolCatalog.CategoryIcon("Calculation", "Excel") == "Σ",
            "toolcatalog: icon Calculation");
        check(ToolCatalog.CategoryIcon("Chart", "Excel") == "▂▄▆",
            "toolcatalog: icon Chart");
        check(ToolCatalog.CategoryIcon("Tables", "Word") == "⊞" &&
              ToolCatalog.CategoryIcon("Table", "Excel") == "⊞",
            "toolcatalog: icon Table/Tables");
        check(ToolCatalog.CategoryIcon("Slides", "PowerPoint") == "▭" &&
              ToolCatalog.CategoryIcon("Shapes", "PowerPoint") == "◆" &&
              ToolCatalog.CategoryIcon("Animations", "PowerPoint") == "▶",
            "toolcatalog: icon PowerPoint categories");
        check(ToolCatalog.CategoryIcon("Database", "Database") == "⛁" &&
              ToolCatalog.CategoryIcon("Skills", "Skills") == "★",
            "toolcatalog: icon built-in sections");

        // Category lookup is case-insensitive and trimmed.
        check(ToolCatalog.CategoryIcon("  range ", "Excel") == "▦",
            "toolcatalog: icon lookup case/space-insensitive");

        // Unknown category falls back to the host glyph; unknown host to
        // the generic diamond. Null-safe throughout.
        check(ToolCatalog.CategoryIcon("No Such Category", "Word") == "¶" &&
              ToolCatalog.CategoryIcon(null, "Excel") == "▦" &&
              ToolCatalog.CategoryIcon("No Such Category", "Whatever") == "◆" &&
              ToolCatalog.CategoryIcon(null, null) == "◆",
            "toolcatalog: icon fallback category -> host -> generic");

        // Groups carry icon + accent key from their category/host.
        var groups = ToolCatalog.Group(Sample(), null, "en");
        var chart = groups.First(g => g.Title == "Chart");
        var database = groups.First(g => g.Host == "Database");
        check(chart.IconGlyph == "▂▄▆" && chart.AccentKey == "excel" &&
              database.IconGlyph == "⛁" && database.AccentKey == "database",
            "toolcatalog: group icon glyph and accent key");
        check(ToolCatalog.AccentKeyForHost("PowerPoint") == "powerpoint" &&
              ToolCatalog.AccentKeyForHost("My Section!") == "my-section" &&
              ToolCatalog.AccentKeyForHost(null) == "other",
            "toolcatalog: accent key slugging");
    }

    private static void CountTests(Action<bool, string> check)
    {
        var sample = Sample();
        check(ToolCatalog.TotalCount(sample) == 12,
            "toolcatalog: TotalCount");
        check(ToolCatalog.CountForHost(sample, "Excel") == 4 &&
              ToolCatalog.CountForHost(sample, "word") == 3 &&
              ToolCatalog.CountForHost(sample, "PowerPoint") == 2 &&
              ToolCatalog.CountForHost(sample, "Database") == 1 &&
              ToolCatalog.CountForHost(sample, "Nope") == 0,
            "toolcatalog: CountForHost per host, case-insensitive");
        check(ToolCatalog.TotalCount(null) == 0 &&
              ToolCatalog.CountForHost(null, "Excel") == 0 &&
              ToolCatalog.MatchedCount(null) == 0,
            "toolcatalog: counts null-safe");
        check(ToolCatalog.Hosts(sample).SequenceEqual(new[]
                { "Excel", "Word", "PowerPoint", "Database", "Formulas", "Skills" }) &&
              ToolCatalog.Hosts(null).Count == 0,
            "toolcatalog: Hosts in catalog order, null-safe");
    }

    private static void DisplayDescriptionTests(Action<bool, string> check)
    {
        var bilingual = E("Excel", "worksheet.add", "Worksheet",
            "Add a new worksheet.", "افزودن برگهٔ تازه");
        check(bilingual.DisplayDescription("fa") == "افزودن برگهٔ تازه" &&
              bilingual.DisplayDescription("fa-AF") == "افزودن برگهٔ تازه" &&
              bilingual.DisplayDescription("en") == "Add a new worksheet." &&
              bilingual.DisplayDescription(null) == "Add a new worksheet.",
            "toolcatalog: display description fa/en");

        // Persian selected but no Persian text: fall back to English.
        var englishOnly = E("Word", "bookmark.add", "Bookmarks", "Add a bookmark.");
        check(englishOnly.DisplayDescription("fa") == "Add a bookmark.",
            "toolcatalog: display description fa falls back to English");
        var blankFa = E("Word", "bookmark.add", "Bookmarks", "Add a bookmark.", "  ");
        check(blankFa.DisplayDescription("fa") == "Add a bookmark.",
            "toolcatalog: blank Persian description falls back to English");

        // Both missing: empty string, never null.
        check(new ToolCatalogEntry().DisplayDescription("fa") == string.Empty,
            "toolcatalog: display description never null");
        check(ToolCatalog.IsPersian("fa") && ToolCatalog.IsPersian("fa-AF") &&
              ToolCatalog.IsPersian("Dari") && !ToolCatalog.IsPersian("en") &&
              !ToolCatalog.IsPersian(null) && !ToolCatalog.IsPersian("fr"),
            "toolcatalog: IsPersian language detection");
    }
}
