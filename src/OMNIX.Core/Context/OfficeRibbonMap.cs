using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OMNIX.Core.Context
{
    /// <summary>One native Office Ribbon control (or Backstage/contextual
    /// surface) and its governed OMNIX wiring. This is a map, not an
    /// execution escape hatch: a control is only ever *shown* (its exact
    /// tab is activated through the real IRibbonUI) and the work itself is
    /// done by the wired catalogued capability / whitelisted tool through
    /// the Object Model, behind the normal preview/confirmation boundary.
    /// No ExecuteMso, no VBA, no simulated click is ever claimed.</summary>
    public sealed class OfficeRibbonEntry
    {
        public HostType Host;
        public string Tab;          // user-visible tab name (English Office UI)
        public string TabIdMso;     // ActivateTabMso id; "" = not activatable
                                    // directly (Backstage/contextual/absent)
        public string Group;        // Ribbon group on that tab
        public string Control;      // user-visible control name
        public string ControlIdMso; // built-in control id where known, else ""
        public string Properties;   // options/properties the control sets
        public string Wiring;       // capability ids (comma) or tool:<name>
        public string Status;       // implemented|partial|not-implemented|excluded
        public string Note;         // honest limit / reason, may be ""

        public string Location
        {
            get { return Tab + " > " + Group + " > " + Control; }
        }
    }

    /// <summary>
    /// Full Office surface map for tool-calling: every core tab, its groups
    /// and principal controls, the properties/options each control sets,
    /// and exactly how (or whether) OMNIX is wired to it. Counts are
    /// computed from the entries below — this map deliberately makes no
    /// claim beyond the 326 catalogued capabilities (163 Excel / 84 Word /
    /// 79 PowerPoint) plus the whitelisted tools; controls without wiring
    /// are labelled not-implemented or excluded, never implied available.
    /// Tab/control names follow the English desktop Office UI (2016-2024 /
    /// Microsoft 365); contextual tabs appear only when their object is
    /// selected, and Draw/Developer/Help visibility depends on the user's
    /// Office options — the map says so instead of promising presence.
    /// Sources (research 2026-12-22): Microsoft's Fluent UI control
    /// identifier spreadsheets (OfficeDev/office-fluent-ui-command-
    /// identifiers, MIT) are the idMso authority but froze 18 Mar 2024
    /// (Current Channel v2402), so later Microsoft 365/Copilot-era
    /// controls are not in any official list; there is no official
    /// ribbon-to-object-model crosswalk — the wiring below is OMNIX's own
    /// curated join to its catalogued COM capabilities. Supported floor:
    /// Microsoft 365 + Office 2024/LTSC 2024 (to 9 Oct 2029); 2016/2019
    /// support ended 14 Oct 2025 and 2021/LTSC 2021 on 13 Oct 2026, and
    /// "Office 2027" was not announced as of Dec 2026 — nothing here is
    /// coded against it. 2016/2019/2021/2024/Microsoft 365 all report
    /// Application.Version 16.0, so presence is feature-checked, never
    /// version-guessed.
    /// </summary>
    public static class OfficeRibbonMap
    {
        public const string Governance =
            "Governed access: show_office_tool activates the exact native tab " +
            "(IRibbonUI.ActivateTabMso) and returns the wired execution path; " +
            "the Ribbon button itself is never ExecuteMso-clicked and no click " +
            "is simulated. Work runs only through execute_office_capability " +
            "(catalogued ids, preview/confirmation per mode, high-risk always " +
            "confirms) or the named whitelisted tool. Ask mode blocks every " +
            "tool including this one. Trust Center, VBA/macros, arbitrary " +
            "ExecuteMso, shell/registry and arbitrary files stay excluded.";

        private static readonly List<OfficeRibbonEntry> Items = Build();

        public static IReadOnlyList<OfficeRibbonEntry> ForHost(HostType host)
        {
            return Items.Where(x => x.Host == host).ToList();
        }

        public static bool IsActivatableTabId(HostType host, string tabIdMso)
        {
            return !string.IsNullOrEmpty(tabIdMso) && Items.Any(x =>
                x.Host == host &&
                string.Equals(x.TabIdMso, tabIdMso, StringComparison.Ordinal));
        }

        public static string Describe(OfficeRibbonEntry e)
        {
            if (e == null) return "";
            var sb = new StringBuilder();
            sb.Append(e.Location);
            if (e.TabIdMso.Length > 0) sb.Append(" [tabIdMso=" + e.TabIdMso + "]");
            else sb.Append(" [tab not directly activatable]");
            if (e.ControlIdMso.Length > 0)
                sb.Append(" [controlIdMso=" + e.ControlIdMso + "]");
            sb.Append(" | status=" + e.Status);
            sb.Append(" | properties/options: " + e.Properties);
            sb.Append(" | wiring: " + (e.Wiring.Length > 0
                ? (e.Wiring.StartsWith("tool:", StringComparison.Ordinal)
                    ? e.Wiring.Substring(5) + " (whitelisted tool)"
                    : "execute_office_capability {" + e.Wiring + "}")
                : "none"));
            if (e.Note.Length > 0) sb.Append(" | note: " + e.Note);
            return sb.ToString();
        }

        /// <summary>Paged search over tab/group/control/properties/wiring.
        /// Empty query pages the whole host map.</summary>
        public static string Search(HostType host, string query, int offset)
        {
            query = (query ?? "").Trim();
            var all = ForHost(host);
            var matches = all.Where(e => query.Length == 0 ||
                    Contains(e.Tab, query) || Contains(e.Group, query) ||
                    Contains(e.Control, query) || Contains(e.Properties, query) ||
                    Contains(e.Wiring, query) || Contains(e.Status, query))
                .ToList();
            offset = Math.Max(0, offset);
            int take = Math.Min(40, Math.Max(0, matches.Count - offset));
            var sb = new StringBuilder();
            sb.AppendLine("Office map host=" + host +
                "; tabs=" + all.Select(e => e.Tab).Distinct().Count() +
                "; groups=" + all.Select(e => e.Tab + ">" + e.Group).Distinct().Count() +
                "; controls=" + all.Count +
                " (implemented=" + all.Count(e => e.Status == "implemented") +
                ", partial=" + all.Count(e => e.Status == "partial") +
                ", not-implemented=" + all.Count(e => e.Status == "not-implemented") +
                ", excluded=" + all.Count(e => e.Status == "excluded") + ")" +
                "; matches=" + matches.Count + "; offset=" + offset);
            foreach (var e in matches.Skip(offset).Take(take))
                sb.AppendLine(Describe(e));
            sb.AppendLine("nextOffset=" +
                (offset + take < matches.Count ? (offset + take).ToString() : "none"));
            sb.AppendLine(Governance);
            sb.AppendLine("Versions: map targets Microsoft 365 + Office 2024/LTSC 2024; " +
                "2016/2019 (support ended 2025) and 2021 (ended 2026) degrade gracefully; " +
                "Office 2027 is not announced (Dec 2026) and nothing is coded against it. " +
                "Official idMso datasets froze Mar 2024 (v2402), so newer Microsoft 365 " +
                "controls may exist that no official list names yet.");
            return sb.ToString();
        }

        /// <summary>Exact resolution for show_office_tool. Matches an exact
        /// tab+control, a unique exact control name, an exact capability id
        /// in the wiring, or an exact tab name (first entry of that tab).
        /// Returns null when nothing exact matches; ambiguous exact control
        /// names across tabs also return null so the caller lists candidates
        /// instead of activating a guessed tab.</summary>
        public static OfficeRibbonEntry Resolve(HostType host, string tab,
            string control, string query)
        {
            var all = ForHost(host);
            tab = (tab ?? "").Trim();
            control = (control ?? "").Trim();
            query = (query ?? "").Trim();
            if (control.Length == 0 && query.Length > 0) control = query;
            if (tab.Length > 0 && control.Length > 0)
            {
                var exact = all.Where(e => Eq(e.Tab, tab) && Eq(e.Control, control))
                    .ToList();
                if (exact.Count == 1) return exact[0];
                if (exact.Count > 1) return null;
            }
            if (control.Length > 0)
            {
                var byControl = all.Where(e => Eq(e.Control, control)).ToList();
                if (byControl.Count == 1) return byControl[0];
                if (byControl.Count > 1)
                {
                    var inTab = byControl.Where(e => Eq(e.Tab, tab)).ToList();
                    return inTab.Count == 1 ? inTab[0] : null;
                }
                var byCapability = all.Where(e => WiringIds(e).Any(
                    id => Eq(id, control))).ToList();
                if (byCapability.Count >= 1) return byCapability[0];
            }
            string tabName = tab.Length > 0 ? tab : query;
            if (tabName.Length > 0)
            {
                var byTab = all.Where(e => Eq(e.Tab, tabName) ||
                    Eq(e.TabIdMso, tabName)).ToList();
                if (byTab.Count > 0) return byTab[0];
            }
            return null;
        }

        public static List<OfficeRibbonEntry> Candidates(HostType host,
            string query)
        {
            query = (query ?? "").Trim();
            if (query.Length == 0) return new List<OfficeRibbonEntry>();
            return ForHost(host).Where(e => Eq(e.Control, query) ||
                Contains(e.Control, query)).Take(12).ToList();
        }

        /// <summary>Where a catalogued capability lives on the Ribbon:
        /// the exact wired control when the map wires it, otherwise its
        /// tab/group by capability family with an honest "no direct
        /// control" marker (Object Model only).</summary>
        public static string LocationFor(HostType host, string capabilityId)
        {
            var wired = ForHost(host).FirstOrDefault(e =>
                WiringIds(e).Any(id => Eq(id, capabilityId)));
            if (wired != null) return wired.Location;
            string tab, group;
            Fallback(host, capabilityId ?? "", out tab, out group);
            return tab + " > " + group +
                " > (no direct Ribbon control; Object Model capability)";
        }

        public static string TabIdMsoForCapability(HostType host,
            string capabilityId)
        {
            var wired = ForHost(host).FirstOrDefault(e =>
                WiringIds(e).Any(id => Eq(id, capabilityId)));
            if (wired != null && wired.TabIdMso.Length > 0)
                return wired.TabIdMso;
            string tab, group;
            Fallback(host, capabilityId ?? "", out tab, out group);
            var entry = ForHost(host).FirstOrDefault(e =>
                e.Tab == tab && e.TabIdMso.Length > 0);
            return entry != null ? entry.TabIdMso : "";
        }

        private static IEnumerable<string> WiringIds(OfficeRibbonEntry e)
        {
            if (e.Wiring.Length == 0 ||
                e.Wiring.StartsWith("tool:", StringComparison.Ordinal))
                yield break;
            foreach (string id in e.Wiring.Split(','))
                yield return id.Trim();
        }

        private static bool Eq(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(),
                StringComparison.OrdinalIgnoreCase);
        }

        private static bool Contains(string haystack, string needle)
        {
            return haystack != null && needle.Length > 0 &&
                haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static OfficeRibbonEntry E(HostType host, string tab,
            string tabId, string group, string control, string controlId,
            string properties, string wiring, string status, string note = "")
        {
            return new OfficeRibbonEntry
            {
                Host = host, Tab = tab, TabIdMso = tabId, Group = group,
                Control = control, ControlIdMso = controlId,
                Properties = properties, Wiring = wiring,
                Status = status, Note = note
            };
        }

        private static List<OfficeRibbonEntry> Build()
        {
            var x = new List<OfficeRibbonEntry>();
            BuildExcel(x);
            BuildWord(x);
            BuildPowerPoint(x);
            return x;
        }

        // ---------------- Excel ----------------
        private static void BuildExcel(List<OfficeRibbonEntry> x)
        {
            var h = HostType.Excel;
            // File (Backstage) — file-system surface, deliberately excluded.
            x.Add(E(h,"File","","Info","Protect Workbook","","password, structure/windows protection","workbook.protect_structure,workbook.unprotect","partial","Backstage is not activatable; only structure protect/unprotect is wired, passwords pass through and are never stored"));
            x.Add(E(h,"File","","Info","Properties","","title/author/company document properties","workbook.properties","partial","Backstage not activatable"));
            x.Add(E(h,"File","","Open / Save / Save As / Close","Open, Save, Save As, Close","","file path, format","", "excluded","no open/save/close: file-system side effects stay outside OMNIX"));
            x.Add(E(h,"File","","Print","Print / Print Preview","","printer, copies, pages","", "excluded","printer side effects excluded; page setup itself is wired on Page Layout"));
            x.Add(E(h,"File","","Options","Excel Options (Trust Center, Add-ins, Customize Ribbon)","","security, add-ins, ribbon customization","", "excluded","Trust Center/security settings are a safety boundary, never changed"));
            // Home
            x.Add(E(h,"Home","TabHome","Clipboard","Paste","Paste","paste values/formulas/formats","range.copy,range.copy_values","partial","bounded in-workbook copy only; no system-clipboard paste"));
            x.Add(E(h,"Home","TabHome","Clipboard","Cut / Copy / Format Painter","Cut","source range","range.copy","partial","Copy is wired as bounded range copy; Cut and Format Painter are not"));
            x.Add(E(h,"Home","TabHome","Font","Font name / size / Bold / Italic / Underline / borders / fill / font color","Bold","fontName,fontSize,bold,italic,underline,fontColor,fillColor,border","tool:format_range","implemented"));
            x.Add(E(h,"Home","TabHome","Alignment","Align / Wrap Text / Merge & Center","","horizontal/vertical alignment, wrapText, merge","range.merge,range.unmerge","partial","alignment/wrap via format_range tool; merge via capability"));
            x.Add(E(h,"Home","TabHome","Number","Number format","","numberFormat (e.g. #,##0, currency, date)","tool:format_range","implemented"));
            x.Add(E(h,"Home","TabHome","Styles","Conditional Formatting","","cell-value/between/formula/color-scale/data-bar/icon-set/top-10/duplicate rules","conditional.cell_value,conditional.between,conditional.formula,conditional.color_scale,conditional.data_bar,conditional.icon_set,conditional.top10,conditional.duplicates,conditional.clear","implemented"));
            x.Add(E(h,"Home","TabHome","Styles","Format as Table / Cell Styles","","table style, cell style name","table.create,table.style,range.style","implemented"));
            x.Add(E(h,"Home","TabHome","Cells","Insert / Delete rows & columns","","insert/delete entire rows/columns at address","range.insert_rows,range.delete_rows,range.insert_columns,range.delete_columns","implemented"));
            x.Add(E(h,"Home","TabHome","Cells","Format (row height, column width, hide, sheet tab color, rename/move/copy/delete sheet)","","row_height,column_width,hide rows/columns,tab color,sheet visibility","range.row_height,range.column_width,range.hide_rows,range.hide_columns,range.autofit,worksheet.tab_color,worksheet.rename,worksheet.move,worksheet.copy,worksheet.delete,worksheet.visibility,worksheet.add","implemented"));
            x.Add(E(h,"Home","TabHome","Editing","AutoSum / Fill / Clear / Sort & Filter / Find & Select","","fill down/right/up/left/series, clear contents/formats/all, find/replace","range.fill_down,range.fill_right,range.fill_up,range.fill_left,range.fill_series,range.clear_contents,range.clear_formats,range.clear_all,range.find_replace","partial","AutoSum is insert_formula with =SUM(...); Find is search_document (bounded, literal)"));
            // Insert
            x.Add(E(h,"Insert","TabInsert","Tables","PivotTable","","source range/table, destination, row/column/value/filter fields, aggregation","pivot.create,pivot.refresh,pivot.style,pivot.grand_totals,pivot.layout","partial","no pivot delete/grouping/calculated fields/slicers/OLAP"));
            x.Add(E(h,"Insert","TabInsert","Tables","Table","","range, name, style, totals row","table.create,table.resize,table.style,table.totals,table.rename,table.display,table.add_column,table.delete_column,table.total_function,table.calculated_column,table.delete","implemented","create_data_table also builds a new styled sheet/table"));
            x.Add(E(h,"Insert","TabInsert","Illustrations","Pictures","","local image file, anchor cell, size, alt text","picture.insert","partial","local file only (extension/size checked, embedded not linked); no online pictures/icons/3D/SmartArt"));
            x.Add(E(h,"Insert","TabInsert","Illustrations","Shapes","","shape type, position, size, text, fill/line","shape.add,shape.text,shape.format,shape.delete,shape.position,shape.rename,shape.visible,shape.zorder,shape.rotate,shape.duplicate","partial","whitelisted shape types; no freeform/grouping"));
            x.Add(E(h,"Insert","TabInsert","Charts","Insert Chart (column/bar/line/pie/area/scatter)","","source range, type, title, legend, axis titles/scales, data labels/table, trendline, series format, gap/overlap","chart.create,chart.delete,chart.title,chart.legend,chart.axis_titles,chart.data_labels,chart.type,chart.source,chart.position,chart.rename,chart.style,chart.trendline,chart.series_format,chart.axis_scale,chart.data_table,chart.gap_overlap","partial","no combo/secondary-axis/error-bars/chart sheets"));
            x.Add(E(h,"Insert","TabInsert","Sparklines","Line / Column / Win-Loss sparklines","","source range, destination, type","sparkline.add","partial","no sparkline formatting/markers/delete"));
            x.Add(E(h,"Insert","TabInsert","Links","Link","","url (https/http/mailto/#anchor), display text","hyperlink.add,hyperlink.delete","implemented"));
            x.Add(E(h,"Insert","TabInsert","Comments","Comment / Note","","cell note text, visibility","note.add,note.delete,note.visible","partial","legacy notes only; modern threaded comments not wired"));
            x.Add(E(h,"Insert","TabInsert","Text","Text Box / Header & Footer / WordArt / Symbols","","text box, header/footer text","shape.add,shape.text,page.header_footer,page.header_footer_sides","partial","no WordArt/symbol gallery"));
            // Draw (optional tab)
            x.Add(E(h,"Draw","","Tools","Draw / Ink to Shape / Ink to Math","","pen, ink strokes","", "not-implemented","Draw tab visibility depends on Office options/touch; ink is not wired"));
            // Page Layout
            x.Add(E(h,"Page Layout","TabPageLayoutExcel","Page Setup","Margins / Orientation / Size / Print Area / Breaks / Background / Print Titles","","margins, orientation, paper, fit/scale, print area/titles, page order, centering","page.setup,page.margins,page.orientation,page.paper,page.fit,page.scale,page.center,page.order,print_area.set,print_area.clear,print_titles.rows,print_titles.columns,print_titles.clear","partial","no manual page breaks/background picture"));
            x.Add(E(h,"Page Layout","TabPageLayoutExcel","Scale to Fit","Width / Height / Scale","","pagesWide,pagesTall,scale percent","page.fit,page.scale","implemented"));
            x.Add(E(h,"Page Layout","TabPageLayoutExcel","Sheet Options","Gridlines / Headings (view & print)","","visible true/false","view.gridlines,view.headings,page.paper","partial","print gridlines/headings ride on page.paper options"));
            x.Add(E(h,"Page Layout","TabPageLayoutExcel","Arrange","Bring Forward / Send Backward / Selection Pane / Align / Rotate","","z-order, position, rotation, visibility","shape.zorder,shape.position,shape.rotate,shape.visible","partial","no selection pane/align-to-objects"));
            x.Add(E(h,"Page Layout","TabPageLayoutExcel","Themes","Themes / Colors / Fonts / Effects","","theme, color/font scheme","", "not-implemented","document-wide blast radius; needs its own preview design"));
            // Formulas
            x.Add(E(h,"Formulas","TabFormulas","Function Library","Insert Function / AutoSum / Financial / Logical / Text / Date & Time / Lookup / Math / More Functions","","formula text in one cell","tool:insert_formula","partial","function names are reference (search_office_reference); availability depends on installed Excel version"));
            x.Add(E(h,"Formulas","TabFormulas","Defined Names","Name Manager / Define Name / Use in Formula / Create from Selection","","name, sheet, address, visibility","name.define,name.define_sheet,name.delete,name.visible","partial","no name list/inspect capability; read via read_document_map"));
            x.Add(E(h,"Formulas","TabFormulas","Formula Auditing","Trace Precedents/Dependents / Show Formulas / Error Checking / Evaluate Formula","","formula display on/off","view.formulas","partial","only Show Formulas is wired; tracing/evaluate are not"));
            x.Add(E(h,"Formulas","TabFormulas","Calculation","Calculation Options / Calculate Now / Calculate Sheet","","calc mode auto/manual, full recalculation","calc.mode,workbook.calculate_full,worksheet.calculate","partial","manual mode preview warns formulas go stale; no iterative-calc settings"));
            // Data
            x.Add(E(h,"Data","TabData","Get & Transform Data","Get Data / From Table/Range / Queries & Connections","","Power Query, external connections","", "excluded","external connections/credentials/SSRF risk; data arrives through bounded OMNIX tools"));
            x.Add(E(h,"Data","TabData","Sort & Filter","Sort / Filter / Clear / Reapply / Advanced","","sort keys+order+header, filter field+criteria, top/custom/by-color, advanced filter","sort.range,sort.multi,filter.apply,filter.clear,filter.remove,filter.top_items,filter.custom,filter.by_color,range.advanced_filter","implemented"));
            x.Add(E(h,"Data","TabData","Data Tools","Text to Columns / Flash Fill / Remove Duplicates / Data Validation / Consolidate / What-If Analysis","","delimiters, duplicate columns, validation type+alert, goal seek","range.text_to_columns,range.remove_duplicates,validation.list,validation.batch,validation.whole_number,validation.decimal,validation.date,validation.text_length,validation.time,validation.custom_formula,validation.alert,validation.clear,goal_seek","partial","no Flash Fill/Consolidate/Solver/scenarios/data tables"));
            x.Add(E(h,"Data","TabData","Forecast","What-If Analysis (Goal Seek)","","formulaCell, goal, changingCell","goal_seek","partial","Goal Seek only"));
            x.Add(E(h,"Data","TabData","Outline","Group / Ungroup / Subtotal / Show/Hide Detail","","group rows/columns, outline levels, summary position, subtotal function","outline.group_rows,outline.ungroup_rows,outline.group_columns,outline.ungroup_columns,outline.show_levels,outline.summary_position,range.subtotal","implemented"));
            // Review
            x.Add(E(h,"Review","TabReview","Proofing","Spelling / Thesaurus / Workbook Statistics","","proofing language","", "not-implemented","no spell-check capability"));
            x.Add(E(h,"Review","TabReview","Comments","New/Edit/Delete Comment, Show Comments","","note text, visibility","note.add,note.delete,note.visible","partial","legacy notes only"));
            x.Add(E(h,"Review","TabReview","Protect","Protect Sheet / Protect Workbook / Allow Edit Ranges / Unshare","","password (pass-through), locked cells, allow-edit ranges","worksheet.protect,worksheet.unprotect,workbook.protect_structure,workbook.unprotect,protection.allow_edit,protection.allow_edit_delete,range.locked","partial","allow-edit ranges carry no password"));
            // View
            x.Add(E(h,"View","TabView","Workbook Views","Normal / Page Break Preview / Page Layout / Custom Views","","sheet view mode","view.sheet_view","partial","no custom views"));
            x.Add(E(h,"View","TabView","Show","Gridlines / Headings / Formula Bar","","visible true/false","view.gridlines,view.headings","partial","formula bar toggle not wired"));
            x.Add(E(h,"View","TabView","Zoom","Zoom / 100% / Zoom to Selection","","percent 10..400","view.zoom","partial","zoom-to-selection not wired"));
            x.Add(E(h,"View","TabView","Window","Freeze Panes / Split / Hide / Arrange All / New Window","","freeze cell, split panes","window.freeze_panes,window.unfreeze_panes,view.split_panes","partial","no window arrangement/new window"));
            x.Add(E(h,"View","TabView","Macros","Macros / Record Macro","","VBA","", "excluded","macro/VBA execution is a safety boundary"));
            // Developer / Help (optional)
            x.Add(E(h,"Developer","","Code","Visual Basic / Macros / Add-ins","","VBA, add-ins","", "excluded","Developer tab is off by default; VBA/add-in control excluded"));
            x.Add(E(h,"Help","","Help","Help / Contact Support","","help topics","", "not-implemented","reference search is search_office_reference, not Office Help"));
            // Contextual tabs
            x.Add(E(h,"Table Design (contextual)","","Table Style Options","Header/Total Row, Banded Rows/Columns, First/Last Column","","totals, display flags, style","table.totals,table.display,table.style","partial","contextual: appears when a table is selected; not directly activatable"));
            x.Add(E(h,"Chart Design (contextual)","","Chart Layouts / Styles / Data / Type","Quick Layout, Change Colors, Select Data, Change Chart Type, Move Chart","","type, source, style, legend, labels","chart.type,chart.source,chart.style,chart.legend,chart.data_labels,chart.position","partial","contextual; no move-to-chart-sheet"));
            x.Add(E(h,"PivotTable Analyze (contextual)","","Data / Actions","Refresh, Change Data Source, Clear, Select, Move PivotTable","","refresh only","pivot.refresh","partial","contextual; source change/clear/move not wired"));
            x.Add(E(h,"Picture Format (contextual)","","Adjust / Size","Corrections, Color, Crop, Alt Text, Size","","insert size + alt text at insert time","picture.insert","partial","contextual; no crop/recolor after insert"));
            x.Add(E(h,"Shape Format (contextual)","","Shape Styles / Arrange / Size","Shape Fill/Outline/Effects, Arrange, Size","","fill/line/font, position, rotation, z-order","shape.format,shape.position,shape.rotate,shape.zorder,shape.duplicate","partial","contextual; no effects gallery"));
            x.Add(E(h,"Automate","","Office Scripts","Record Actions / All Scripts / Script Editor","","Office Scripts (TypeScript), Power Automate flows","", "excluded","Microsoft 365-only tab; script/flow execution is outside the governed catalog"));
            x.Add(E(h,"Insert","TabInsert","Add-ins / Tours","Get Add-ins / My Add-ins / 3D Map","","add-in install, 3D map tour","", "excluded","add-in installation and external content excluded"));
            x.Add(E(h,"Data","TabData","Data Types","Stocks / Geography / Wolfram data types","","linked entity data types","", "excluded","external linked-data service, Microsoft 365 only"));
            x.Add(E(h,"Review","TabReview","Accessibility / Insights / Language","Check Accessibility / Insights / Translate","","accessibility check, cloud insights, translation","", "not-implemented","cloud/analysis panes not wired"));
            // Object-Model-only families with no single Ribbon control
            x.Add(E(h,"Home","TabHome","Editing","Text transforms (trim, case, digit normalization, fill blanks, delete blank rows, transpose, copy values)","","bounded range transforms","range.trim_text,range.change_case,range.normalize_digits,range.fill_blanks,range.delete_blank_rows,range.transpose,range.copy_values,sheet.heading,worksheet.right_to_left","implemented","OMNIX Object Model operations; no single native button"));
        }

        // ---------------- Word ----------------
        private static void BuildWord(List<OfficeRibbonEntry> x)
        {
            var h = HostType.Word;
            x.Add(E(h,"File","","Info","Protect Document / Properties","","restrict editing, document properties","", "not-implemented","Backstage not activatable; Word protection/properties not wired yet"));
            x.Add(E(h,"File","","Open / Save / Save As / Close / Print","Open, Save, Save As, Close, Print","","file path, printer","", "excluded","file-system/printer side effects excluded"));
            x.Add(E(h,"File","","Options","Word Options (Trust Center, Customize Ribbon)","","security, ribbon customization","", "excluded","Trust Center/security settings never changed"));
            // Home
            x.Add(E(h,"Home","TabHome","Clipboard","Paste / Cut / Copy / Format Painter","Paste","clipboard content","", "not-implemented","no system-clipboard access; text writes go through paragraph.write/text.insert_before/text.insert_after"));
            x.Add(E(h,"Home","TabHome","Font","Font name / size / Bold / Italic / Underline / Strikethrough / Sub-Superscript / Clear Formatting / Highlight / Font Color","","name,size,bold,italic,underline,color,highlight,case,language,shading,border","selection.font,selection.case,selection.language,selection.shading,selection.border,selection.highlight,selection.clear_formatting","partial","selection-scoped; no character spacing/kerning"));
            x.Add(E(h,"Home","TabHome","Paragraph","Bullets / Numbering / Multilevel List / Decrease-Increase Indent / Sort / Alignment / Line Spacing / Shading / Borders","","bullets,numbering,alignment,spacing,indent,pagination,reading direction","selection.bullets,selection.numbering,selection.paragraph,paragraph.indent,paragraph.pagination,selection.direction","partial","no multilevel list definition, numbering restart, or sort"));
            x.Add(E(h,"Home","TabHome","Styles","Style gallery / Create a Style","","apply style, create/modify custom paragraph style","selection.style,style.create,style.modify","partial","built-in style modify and style delete refused/not wired"));
            x.Add(E(h,"Home","TabHome","Editing","Find / Replace / Select","","find,replace,matchCase,wholeWord","text.find_replace","partial","plain text only, wildcards off; Find is search_document (bounded)"));
            x.Add(E(h,"Home","TabHome","Editing","Write / insert text at selection or paragraph","","paragraph,text,expectedBefore,role,rtl","paragraph.write,text.insert_before,text.insert_after","implemented","guarded exact-paragraph write with expectedBefore; rewrite_selected_text tool replaces the exact selection"));
            // Insert
            x.Add(E(h,"Insert","TabInsert","Pages","Cover Page / Blank Page / Page Break","","page/section break type","break.page,break.section","partial","no cover-page gallery"));
            x.Add(E(h,"Insert","TabInsert","Tables","Table (insert, draw, convert, Excel spreadsheet, Quick Tables)","","rows,columns,cell text/shading/alignment,merge/split,style,repeat header,row height,column width","table.insert,table.add_row,table.add_column,table.delete_row,table.delete_column,table.delete,table.autofit,table.cell_text,table.cell_shading,table.cell_alignment,table.repeat_header,table.row_height,table.column_width,table.merge_cells,table.split_cell,table.style","partial","no draw/convert/linked Excel table, table sort/formula/borders control"));
            x.Add(E(h,"Insert","TabInsert","Illustrations","Pictures / Shapes / Icons / 3D Models / SmartArt / Chart / Screenshot","","local picture file + alt text, text box, native chart with embedded data","picture.insert,textbox.add,chart.insert","partial","inline picture only; no icons/3D/SmartArt/screenshot/floating wrap control"));
            x.Add(E(h,"Insert","TabInsert","Media","Online Video","","video embed","", "excluded","external media/embed not wired"));
            x.Add(E(h,"Insert","TabInsert","Links","Link / Bookmark / Cross-reference","","url, bookmark name, internal link","hyperlink.add,hyperlink.remove_selection,hyperlink.bookmark,bookmark.add,bookmark.delete","partial","cross-reference only via field.insert REF"));
            x.Add(E(h,"Insert","TabInsert","Comments","Comment","","comment text on selection","comment.add,comment.delete_one,comment.delete_all","partial","no reply/resolve"));
            x.Add(E(h,"Insert","TabInsert","Header & Footer","Header / Footer / Page Number","","header/footer text, first/even page, page numbers","header.set,footer.set,header.first_page,footer.first_page,header.even_page,footer.even_page,page.numbers,page.first_page_different,page.odd_even_headers","partial","text-only; no header tables/pictures/link-to-previous"));
            x.Add(E(h,"Insert","TabInsert","Text","Text Box / Quick Parts / WordArt / Drop Cap / Signature Line / Date & Time / Object","","text box, field code (PAGE/DATE/SEQ/REF...)","textbox.add,field.insert,fields.update","partial","field.insert is document-local only; no external-file/macro fields, no OLE object"));
            x.Add(E(h,"Insert","TabInsert","Symbols","Equation / Symbol","","equation/symbol insert","", "not-implemented",""));
            x.Add(E(h,"Insert","TabInsert","Content Controls (Developer group)","Rich Text / Plain Text / Picture / Combo Box / Drop-Down / Date Picker / Check Box","","type,title,tag,text","content_control.add,content_control.delete,content_control.set_text","partial","no dropdown item lists or XML data binding"));
            // Draw / Design
            x.Add(E(h,"Draw","","Tools","Draw / Ink to Shape / Ink to Math","","pen, ink","", "not-implemented","Draw tab visibility depends on Office options"));
            x.Add(E(h,"Design","","Document Formatting","Themes / Style Set / Colors / Fonts / Paragraph Spacing / Effects / Set as Default","","theme, style set","", "not-implemented","document-wide blast radius; needs its own preview design"));
            x.Add(E(h,"Design","","Page Background","Watermark / Page Color / Page Borders","","watermark, page color/border","", "not-implemented",""));
            // Layout
            x.Add(E(h,"Layout","TabPageLayoutWord","Page Setup","Margins / Orientation / Size / Columns / Breaks / Line Numbers / Hyphenation","","margins,orientation,page size,columns,section breaks","page.margins,page.orientation,page.size,page.columns,break.section","partial","no gutter/paper source/line numbering/hyphenation"));
            x.Add(E(h,"Layout","TabPageLayoutWord","Paragraph","Indent Left/Right, Spacing Before/After","","left,right,firstLine,spaceBefore,spaceAfter,lineSpacing","paragraph.indent,selection.paragraph,paragraph.pagination","implemented"));
            x.Add(E(h,"Layout","TabPageLayoutWord","Arrange","Position / Wrap Text / Bring Forward / Send Backward / Selection Pane / Align / Group / Rotate","","floating object arrange","", "not-implemented","floating placement/wrap not wired"));
            // References
            x.Add(E(h,"References","TabReferences","Table of Contents","Table of Contents / Update Table","","levels 1..9","toc.insert,toc.update","implemented"));
            x.Add(E(h,"References","TabReferences","Footnotes","Insert Footnote / Insert Endnote / Next Footnote / Show Notes","","note text","footnote.add,footnote.delete,endnote.add,endnote.delete","implemented"));
            x.Add(E(h,"References","TabReferences","Research","Researcher / Smart Lookup","","web research pane","", "excluded","external service surface not wired"));
            x.Add(E(h,"References","TabReferences","Citations & Bibliography","Insert Citation / Manage Sources / Style / Bibliography","","citation source, bibliography","", "not-implemented","field.insert can approximate only"));
            x.Add(E(h,"References","TabReferences","Captions","Insert Caption / Insert Table of Figures / Cross-reference","","label Figure|Table|Equation, title","caption.insert","partial","no table of figures/cross-reference insert"));
            x.Add(E(h,"References","TabReferences","Index","Mark Entry / Insert Index / Update Index","","index entries","", "not-implemented",""));
            x.Add(E(h,"References","TabReferences","Table of Authorities","Mark Citation / Insert Table of Authorities","","TOA entries","", "not-implemented",""));
            // Mailings
            x.Add(E(h,"Mailings","TabMailings","Create / Start Mail Merge / Write & Insert Fields / Preview Results / Finish","Envelopes, Labels, Start Mail Merge, Select Recipients, Insert Merge Field, Preview, Finish & Merge","","data source, merge fields, merge output","", "excluded","merge execution and external data sources excluded; merge-field insert is a possible future addition"));
            // Review
            x.Add(E(h,"Review","TabReview","Proofing","Spelling & Grammar / Thesaurus / Word Count / Read Aloud / Check Accessibility","","proofing language","selection.language,selection.direction","partial","only proofing language/direction wired; no spell/grammar/accessibility check"));
            x.Add(E(h,"Review","TabReview","Language","Translate / Language preferences","","proofing language id, RTL/LTR direction","selection.language,selection.direction","partial","no translation service"));
            x.Add(E(h,"Review","TabReview","Comments","New Comment / Delete / Previous / Next / Show Comments","","comment text","comment.add,comment.delete_one,comment.delete_all","partial","no reply/resolve"));
            x.Add(E(h,"Review","TabReview","Tracking","Track Changes / Display for Review / Reviewing Pane","","track changes on/off","review.track_changes","partial","no revision display options"));
            x.Add(E(h,"Review","TabReview","Changes","Accept / Reject (all, selection, one) / Previous / Next","","revision index + identity key","review.accept_all,review.reject_all,review.accept_selection,review.reject_selection,review.accept_one,review.reject_one","implemented","accept/reject consumes revision history; not journal-reversible, preview lists revisions"));
            x.Add(E(h,"Review","TabReview","Compare","Compare / Combine","","compare two documents","", "not-implemented",""));
            x.Add(E(h,"Review","TabReview","Protect","Restrict Editing / Block Authors","","editing restrictions","", "not-implemented",""));
            // View
            x.Add(E(h,"View","TabView","Views","Read Mode / Print Layout / Web Layout / Outline / Draft","","view mode","", "not-implemented","reading/navigation is read_document_map/read_document_section/search_document"));
            x.Add(E(h,"View","TabView","Show","Ruler / Gridlines / Navigation Pane","","show toggles","", "not-implemented",""));
            x.Add(E(h,"View","TabView","Zoom / Window","Zoom, One/Multiple Pages, New Window, Arrange All, Split, View Side by Side, Switch Windows","","zoom, window arrangement","", "not-implemented",""));
            x.Add(E(h,"View","TabView","Macros","Macros / Record Macro","","VBA","", "excluded","macro/VBA execution excluded"));
            x.Add(E(h,"Developer","","Code / Controls / XML","Visual Basic, Macros, Add-ins, Content Controls, XML Mapping","","VBA, add-ins, custom XML","content_control.add,content_control.delete,content_control.set_text","partial","Developer tab off by default; only content controls wired, VBA/XML excluded"));
            x.Add(E(h,"Help","","Help","Help / Contact Support","","help topics","", "not-implemented",""));
            // Contextual
            x.Add(E(h,"Table Design (contextual)","","Table Styles / Borders","Table Style Options, Shading, Borders, Style gallery","","style, cell shading","table.style,table.cell_shading","partial","contextual; no borders control"));
            x.Add(E(h,"Table Layout (contextual)","","Rows & Columns / Merge / Cell Size / Alignment","Insert/Delete rows-columns, Merge/Split Cells, Height/Width, Align, Repeat Header","","row/column ops, merge/split, sizes, alignment","table.add_row,table.add_column,table.delete_row,table.delete_column,table.merge_cells,table.split_cell,table.row_height,table.column_width,table.cell_alignment,table.repeat_header,table.autofit,table.delete","implemented","contextual: appears inside a table"));
            x.Add(E(h,"Header & Footer (contextual)","","Options / Navigation","Different First Page, Different Odd & Even, Link to Previous, Go to Header/Footer","","first/even page text, page numbers","header.first_page,footer.first_page,header.even_page,footer.even_page,page.first_page_different,page.odd_even_headers,page.numbers","partial","contextual; no link-to-previous control"));
            x.Add(E(h,"Picture Format (contextual)","","Adjust / Size","Corrections, Color, Artistic Effects, Crop, Alt Text","","insert-time alt text","picture.insert","partial","contextual; no crop/effects after insert"));
            x.Add(E(h,"Home","TabHome","Voice","Dictate","","speech dictation","", "not-implemented","Microsoft 365 group; dictation not wired"));
            x.Add(E(h,"Insert","TabInsert","Add-ins","Get Add-ins / My Add-ins","","add-in install","", "excluded","add-in installation excluded"));
            x.Add(E(h,"Review","TabReview","Speech / Accessibility / OneNote","Read Aloud / Check Accessibility / Linked Notes","","speech, accessibility, OneNote links","", "not-implemented",""));
            x.Add(E(h,"View","TabView","Immersive / Page Movement","Immersive Reader / Focus / Vertical-Horizontal Scrolling / Side to Side","","reading views","", "not-implemented",""));
            x.Add(E(h,"Home","TabHome","Editing","OMNIX templates (official letter / meeting minutes / CV / inquiry / proposal / certificate / contract / petition / introduction / leave request / invitation / notice / resignation / job application / commitment / receipt / guarantee)","","Dari/English letter, minutes, خلص سوانح, استعلام, پیشنهاد, تقدیرنامه, قرارداد, عریضه, معرفی‌نامه, درخواست رخصتی, دعوت‌نامه, اطلاعیه, استعفانامه, درخواست وظیفه, تعهدنامه, رسید پول and ضمانت‌نامه with placeholders, never invented data","document.template_letter,document.template_minutes,document.template_cv,document.template_inquiry,document.template_proposal,document.template_certificate,document.template_contract,document.template_petition,document.template_introduction,document.template_leave,document.template_invitation,document.template_notice,document.template_resignation,document.template_job_application,document.template_commitment,document.template_receipt,document.template_guarantee","implemented","OMNIX Object Model operation; no native button"));
        }

        // ---------------- PowerPoint ----------------
        private static void BuildPowerPoint(List<OfficeRibbonEntry> x)
        {
            var h = HostType.PowerPoint;
            x.Add(E(h,"File","","Info","Protect Presentation / Properties","","password, properties","", "not-implemented","Backstage not activatable"));
            x.Add(E(h,"File","","Open / Save / Save As / Close / Print / Export","Open, Save, Save As, Close, Print, Export (PDF/video/images)","","file path, printer, export format","", "excluded","file-system/printer/export side effects excluded"));
            x.Add(E(h,"File","","Options","PowerPoint Options (Trust Center, Customize Ribbon)","","security, ribbon customization","", "excluded","Trust Center/security settings never changed"));
            // Home
            x.Add(E(h,"Home","TabHome","Clipboard","Paste / Cut / Copy / Format Painter","Paste","clipboard content","shape.duplicate","partial","only shape duplicate is wired; no system-clipboard access"));
            x.Add(E(h,"Home","TabHome","Slides","New Slide / Layout / Reset / Section","","layout blank|title|text or master layout index/name, sections","slide.add,slide.layout,slide.layout_by_name,section.add,section.rename,section.delete","partial","no Reset; section reorder not wired; insert_slide tool adds a titled slide"));
            x.Add(E(h,"Home","TabHome","Font","Font name / size / Bold / Italic / Underline / Strikethrough / Font Color / Clear Formatting","","name,size,bold,italic,color","text.font","partial","shape-text scoped; no clear-formatting/strikethrough"));
            x.Add(E(h,"Home","TabHome","Paragraph","Bullets / Numbering / Alignment / Line Spacing / Columns / Text Direction","","bullets, alignment, spacing, margins, autofit, RTL/LTR direction","text.bullets,text.paragraph,text.margins,text.autofit,text.direction","partial","no numbering/columns control"));
            x.Add(E(h,"Home","TabHome","Drawing","Shapes gallery / Arrange / Quick Styles / Shape Fill / Shape Outline / Shape Effects","","whitelisted AutoShape type, fill/line, z-order, align, rotate, flip, group","shape.add,shape.textbox,line.add,connector.add,shape.format,shape.zorder,shape.align,shape.rotate,shape.flip_horizontal,shape.flip_vertical,shape.group,shape.ungroup,shape.position,shape.delete,shape.rename,shape.visible,shape.transparency,shape.line_weight,shape.shadow,shape.lock_aspect,shape.alt_text","partial","24 whitelisted AutoShapes; no freeform/SmartArt/effects gallery"));
            x.Add(E(h,"Home","TabHome","Editing","Find / Replace / Select","","find text","tool:search_document","partial","bounded literal search only; no replace/select pane"));
            // Insert
            x.Add(E(h,"Insert","TabInsert","Slides","New Slide / Reuse Slides","","slide position, layout","slide.add","partial","no reuse-slides from file; insert_slide tool adds a titled slide"));
            x.Add(E(h,"Insert","TabInsert","Tables","Table","","rows,columns,position,size,cell text/format,merge/split,banding,row height,column width","table.add,table.cell_text,table.add_row,table.add_column,table.delete_row,table.delete_column,table.cell_format,table.merge_cells,table.split_cell,table.banding,table.row_height,table.column_width","implemented"));
            x.Add(E(h,"Insert","TabInsert","Images","Pictures / Screenshot / Photo Album","","local picture file, alt text, crop","picture.insert,picture.crop","partial","local file only; no screenshot/photo album/online pictures"));
            x.Add(E(h,"Insert","TabInsert","Illustrations","Shapes / Icons / 3D Models / SmartArt / Chart","","shape type, native chart with embedded data","shape.add,chart.insert,chart.title,chart.legend,chart.type,chart.data_labels","partial","no icons/3D/SmartArt; chart series formatting/trendlines not wired"));
            x.Add(E(h,"Insert","TabInsert","Links","Link / Action / Zoom","","url (https/http/mailto/#anchor)","hyperlink.add","partial","no action settings or slide zoom"));
            x.Add(E(h,"Insert","TabInsert","Comments","Comment","","comment text","", "not-implemented","PowerPoint comments not wired"));
            x.Add(E(h,"Insert","TabInsert","Text","Text Box / Header & Footer / WordArt / Date & Time / Slide Number / Object","","text box, footer, slide number","shape.textbox,slide.footer,slide.slide_number","partial","no WordArt/OLE object"));
            x.Add(E(h,"Insert","TabInsert","Symbols","Equation / Symbol","","equation/symbol","", "not-implemented",""));
            x.Add(E(h,"Insert","TabInsert","Media","Video / Audio / Screen Recording","","media file","", "not-implemented","deferred: codec/size behaviour needs real-machine testing"));
            // Draw / Design
            x.Add(E(h,"Draw","","Tools","Draw / Ink to Shape / Ink to Math","","pen, ink","", "not-implemented","Draw tab visibility depends on Office options"));
            x.Add(E(h,"Design","TabDesign","Themes","Themes / Variants / Customize (slide size, format background)","","slide size, background color, follow-master background/graphics","presentation.size,slide.background,slide.follow_master_background,slide.follow_master_graphics","partial","no theme/variant apply or master editing"));
            x.Add(E(h,"Design","TabDesign","Designer","Design Ideas","","cloud design suggestions","", "excluded","external service surface not wired"));
            // Transitions / Animations
            x.Add(E(h,"Transitions","TabTransitions","Transition to This Slide","None/Fade/Push/Wipe/Split/Blinds/Checkerboard/Cover/Dissolve, Effect Options","","transition type, duration","transition.fade,transition.set,transition.duration,transition.apply_all","partial","whitelisted types only; no Morph/sound"));
            x.Add(E(h,"Transitions","TabTransitions","Timing","Duration / Sound / Advance Slide (on mouse click, after) / Apply To All","","duration, advance timing","transition.duration,transition.advance,transition.apply_all","partial","no transition sound"));
            x.Add(E(h,"Animations","TabAnimations","Animation","Animation gallery (entrance/emphasis/exit), Effect Options","","fade/appear/fly/wipe/blinds/checkerboard/split/spin/growShrink/teeter","animation.fade,animation.appear,animation.fly,animation.set,animation.clear","partial","whitelisted effects; no motion paths/exit catalogue"));
            x.Add(E(h,"Animations","TabAnimations","Advanced Animation","Add Animation / Animation Pane / Trigger / Animation Painter","","trigger click|with|after, duration","animation.set,animation.clear","partial","no animation pane/painter"));
            x.Add(E(h,"Animations","TabAnimations","Timing","Start / Duration / Delay / Move Earlier-Later","","start trigger, duration","animation.set","partial","no delay/reorder control"));
            // Slide Show / Recording / Review / View
            x.Add(E(h,"Slide Show","TabSlideShow","Start Slide Show","From Beginning / From Current Slide / Present Online / Custom Slide Show","","show start","", "excluded","running a show is a presentation side effect, not a document edit"));
            x.Add(E(h,"Slide Show","TabSlideShow","Set Up","Set Up Slide Show / Hide Slide / Rehearse Timings / Record Slide Show","","hidden true/false","slide.hidden","partial","only Hide Slide wired; kiosk/presenter settings excluded"));
            x.Add(E(h,"Recording","","Record","Record Slide Show / Screenshot / Audio / Video","","recording","", "not-implemented","Recording tab visibility depends on version/options"));
            x.Add(E(h,"Review","TabReview","Proofing","Spelling / Thesaurus / Check Accessibility","","proofing","", "not-implemented",""));
            x.Add(E(h,"Review","TabReview","Language","Translate / Language","","proofing language, text direction","text.direction,notes.direction","partial","direction only; no translation service"));
            x.Add(E(h,"Review","TabReview","Comments","New Comment / Delete / Previous / Next / Show Comments","","comment text","", "not-implemented",""));
            x.Add(E(h,"Review","TabReview","Compare","Compare / Accept / Reject / Reviewing Pane","","compare presentations","", "not-implemented",""));
            x.Add(E(h,"View","TabView","Presentation Views","Normal / Outline / Slide Sorter / Notes Page / Reading View","","view mode","", "not-implemented","navigation is read_document_map/read_document_section"));
            x.Add(E(h,"View","TabView","Master Views","Slide Master / Handout Master / Notes Master","","master editing","", "not-implemented","high blast radius; needs its own design"));
            x.Add(E(h,"View","TabView","Show","Ruler / Gridlines / Guides / Notes","","speaker notes text/direction","notes.set,notes.clear,notes.append,notes.direction","partial","only notes wired (add_speaker_notes tool too); no ruler/gridline/guide toggles"));
            x.Add(E(h,"View","TabView","Zoom / Color-Grayscale / Window","Zoom, Fit to Window, Color/Grayscale/Black and White, New Window, Arrange All, Cascade, Switch Windows","","zoom, window arrangement","", "not-implemented",""));
            x.Add(E(h,"View","TabView","Macros","Macros","","VBA","", "excluded","macro/VBA execution excluded"));
            x.Add(E(h,"Developer","","Code","Visual Basic / Macros / Add-ins","","VBA, add-ins","", "excluded","Developer tab off by default; VBA excluded"));
            x.Add(E(h,"Help","","Help","Help / Contact Support","","help topics","", "not-implemented",""));
            x.Add(E(h,"Insert","TabInsert","Add-ins","Get Add-ins / My Add-ins","","add-in install","", "excluded","add-in installation excluded"));
            x.Add(E(h,"Transitions","TabTransitions","Preview","Preview transition","","preview playback","", "not-implemented","preview only; transition.set applies the real transition"));
            x.Add(E(h,"Animations","TabAnimations","Preview","Preview animation","","preview playback","", "not-implemented","preview only; animation.set applies the real effect"));
            x.Add(E(h,"Slide Show","TabSlideShow","Monitors","Use Presenter View / Monitor","","presenter view, display choice","", "excluded","show-running side effect, not a document edit"));
            x.Add(E(h,"Review","TabReview","Accessibility / Insights / OneNote","Check Accessibility / Insights / Linked Notes","","accessibility, cloud insights, OneNote","", "not-implemented",""));
            // Slide operations with no single Home control + contextual
            x.Add(E(h,"Home","TabHome","Slides","Delete / Duplicate / Move slide","","slide index, target position","slide.delete,slide.duplicate,slide.move,shape.text","implemented","slide-pane context operations, Object Model executed"));
            x.Add(E(h,"Shape Format (contextual)","","Shape Styles / Arrange / Size","Shape Fill/Outline/Effects, Arrange, Align, Group, Rotate, Size","","fill/line, transparency, shadow, align, group, flip, lock aspect","shape.format,shape.transparency,shape.shadow,shape.align,shape.group,shape.ungroup,shape.flip_horizontal,shape.flip_vertical,shape.lock_aspect,shape.position,shape.zorder","partial","contextual: appears when a shape is selected"));
            x.Add(E(h,"Picture Format (contextual)","","Adjust / Picture Styles / Arrange / Size","Corrections, Color, Effects, Crop, Alt Text","","crop per edge, alt text","picture.crop,shape.alt_text","partial","contextual; no styles/background removal"));
            x.Add(E(h,"Table Design (contextual)","","Table Style Options / Styles / Borders / Effects","Header/Total Row, Banded Rows/Columns, Shading, Borders","","banding flags, cell format","table.banding,table.cell_format","partial","contextual; no borders/effects control"));
            x.Add(E(h,"Table Layout (contextual)","","Rows & Columns / Merge / Cell Size / Alignment","Insert/Delete, Merge/Split, Height/Width, Align","","row/column ops, merge/split, sizes","table.add_row,table.add_column,table.delete_row,table.delete_column,table.merge_cells,table.split_cell,table.row_height,table.column_width","implemented","contextual"));
            x.Add(E(h,"Chart Design (contextual)","","Chart Layouts / Styles / Data / Type","Quick Layout, Change Colors, Select Data, Change Chart Type","","title, legend, type, data labels","chart.title,chart.legend,chart.type,chart.data_labels","partial","contextual; no select-data/series formatting"));
        }

        /// <summary>Tab/group for a capability family when no single native
        /// control is wired. Never invents a control name.</summary>
        private static void Fallback(HostType host, string id,
            out string tab, out string group)
        {
            string p = id;
            int dot = id.IndexOf('.');
            if (dot > 0) p = id.Substring(0, dot);
            tab = "Home"; group = "Editing";
            if (host == HostType.Excel)
            {
                switch (p)
                {
                    case "chart": case "sparkline": case "picture":
                    case "shape": case "hyperlink": case "note":
                    case "table": case "pivot":
                        tab = "Insert"; group = "Illustrations / Charts / Tables"; break;
                    case "page": case "print_area": case "print_titles":
                        tab = "Page Layout"; group = "Page Setup"; break;
                    case "name": case "calc": case "workbook":
                        tab = "Formulas"; group = "Defined Names / Calculation"; break;
                    case "filter": case "sort": case "validation":
                    case "outline": case "goal_seek":
                        tab = "Data"; group = "Sort & Filter / Data Tools"; break;
                    case "conditional": group = "Styles"; break;
                    case "view": case "window":
                        tab = "View"; group = "Window / Show"; break;
                    case "protection": tab = "Review"; group = "Protect"; break;
                    case "worksheet": case "sheet": group = "Cells"; break;
                    case "range": group = "Editing / Cells"; break;
                }
            }
            else if (host == HostType.Word)
            {
                switch (p)
                {
                    case "table": case "picture": case "chart":
                    case "textbox": case "hyperlink": case "bookmark":
                    case "field": case "fields": case "content_control":
                        tab = "Insert"; group = "Tables / Illustrations / Links / Text"; break;
                    case "header": case "footer":
                        tab = "Insert"; group = "Header & Footer"; break;
                    case "page": case "break":
                        tab = "Layout"; group = "Page Setup"; break;
                    case "toc": case "caption": case "footnote": case "endnote":
                        tab = "References"; group = "Table of Contents / Footnotes / Captions"; break;
                    case "review": case "comment":
                        tab = "Review"; group = "Tracking / Changes / Comments"; break;
                    case "selection": case "paragraph": case "style":
                    case "text": case "document":
                        tab = "Home"; group = "Font / Paragraph / Styles / Editing"; break;
                }
            }
            else
            {
                switch (p)
                {
                    case "table": case "picture": case "chart":
                    case "hyperlink":
                        tab = "Insert"; group = "Tables / Images / Illustrations"; break;
                    case "transition": tab = "Transitions"; group = "Transition to This Slide"; break;
                    case "animation": tab = "Animations"; group = "Animation"; break;
                    case "presentation": tab = "Design"; group = "Themes"; break;
                    case "notes": tab = "View"; group = "Show"; break;
                    case "slide": case "section": group = "Slides"; break;
                    case "shape": case "line": case "connector": group = "Drawing"; break;
                    case "text": group = "Font / Paragraph"; break;
                }
            }
        }
    }
}
