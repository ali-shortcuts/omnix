using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;

namespace OMNIX.Core.Tools
{
    /// <summary>
    /// Clickable citation navigation: selecting a cited sheet/range in Excel.
    /// Reuses the existing visible-execution reveal hook — the Excel adapter
    /// already activates the sheet and selects the range for highlight_range
    /// arguments ({sheet, address}) — so no new Office code path is introduced
    /// and nothing is written. UI wiring: render ToolResult.Citations (or
    /// WritePreview.Diff entries) as chips; on click call TryNavigate with the
    /// current host adapter. Must be called on the Office UI thread, like all
    /// adapter calls. Returns false when the host cannot reveal ranges
    /// (Word/PowerPoint) or the citation is incomplete.
    /// </summary>
    public static class CitationNavigator
    {
        public static bool TryNavigate(IHostAdapter adapter, CellCitation citation)
        {
            if (citation == null) return false;
            return TryNavigate(adapter, citation.Sheet, citation.Address);
        }

        public static bool TryNavigate(IHostAdapter adapter, string sheet, string address)
        {
            if (adapter == null || adapter.Host != HostType.Excel) return false;
            if (string.IsNullOrWhiteSpace(sheet) || string.IsNullOrWhiteSpace(address)) return false;
            var visible = adapter as IVisibleOfficeExecutionHost;
            if (visible == null) return false;
            try
            {
                var args = new JObject { ["sheet"] = sheet, ["address"] = address };
                visible.RevealOperation(ToolNames.HighlightRange,
                    ToolArguments.Parse(args.ToString(Newtonsoft.Json.Formatting.None)),
                    OfficeExecutionStage.Inspect);
                return true;
            }
            catch
            {
                // Navigation is UX only; a stale sheet name must never fail the chat.
                return false;
            }
        }
    }
}
