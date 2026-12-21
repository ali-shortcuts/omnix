using System;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;

namespace OMNIX.Core.Tools
{
    /// <summary>
    /// Clickable citation navigation for every host: Excel sheet/range,
    /// Word paragraph, PowerPoint slide/shape. Read-only by construction —
    /// the target is validated by ReadOnlyCitations.TryParseNavigation and
    /// revealed through the adapter's existing inspect/read reveal path
    /// (highlight_range / read_document_section), never a write tool, in
    /// any Ask/Plan/Edit mode. Must be called on the Office UI thread, like
    /// all adapter calls. Returns false for a stale, malformed, qualified
    /// or other-host citation instead of guessing.
    /// </summary>
    public static class CitationNavigator
    {
        public static bool TryNavigate(IHostAdapter adapter, CellCitation citation)
        {
            if (adapter == null || citation == null) return false;
            var target = ReadOnlyCitations.TryParseNavigation(adapter.Host, citation);
            if (target == null) return false;
            var visible = adapter as IVisibleOfficeExecutionHost;
            if (visible == null) return false;
            try
            {
                visible.RevealOperation(target.ToolName,
                    ToolArguments.Parse(target.ArgumentsJson),
                    OfficeExecutionStage.Inspect);
                return true;
            }
            catch
            {
                // Navigation is UX only; a stale target must never fail the chat.
                return false;
            }
        }

        public static bool TryNavigate(IHostAdapter adapter, string sheet, string address)
        {
            return TryNavigate(adapter, new CellCitation
            {
                Sheet = sheet, Address = address, Kind = CitationKind.GeneralTarget
            });
        }
    }
}
