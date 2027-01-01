using System;
using System.Collections.Generic;
using OMNIX.Core.Tools;
using Office = Microsoft.Office.Core;

namespace OMNIX.Core.Context
{
    /// <summary>
    /// One adapter per Office host (spec Section 3, Layer 3). Implemented per host inside
    /// OMNIX.Core so the thin host projects only wire the Application object in.
    /// </summary>
    /// <summary>Optional bounded navigation; every call stays in the request's document scope.</summary>
    public interface IRequestScopeIdentityHost
    {
        // Identity only; must not scan selections, tables, formulas or slide contents.
        OfficeContext ReadScopeIdentity();
    }

    public interface IIndexedHostAdapter
    {
        string ReadDocumentMap(int offset);
        string ReadDocumentSection(ToolArguments arguments);
    }

    /// <summary>
    /// Optional targeted retrieval capability (search_document): a bounded,
    /// read-only, literal lookup across the active workbook/document/
    /// presentation. Each shipped host adapter implements it directly with
    /// its native search (Excel Range.Find, Word Range.Find, PowerPoint
    /// TextRange.Find) — no decorator layer. Implementations must honour
    /// DocumentSearchPolicy caps (query/result/output bounds are enforced
    /// again by the executor), must not materialize the whole Office file
    /// merely to search it, and return locations/snippets only: a search
    /// result is never proof the whole file was inspected. Called on the
    /// Office UI thread, inside the request's document scope.
    /// </summary>
    public interface IDocumentSearchProvider
    {
        string SearchDocument(string query, int maxResults, int maxChars);
    }


    /// <summary>
    /// Visible execution is deliberately separate from chat status text. Implementations move the
    /// real Office UI to the object being inspected/changed and may activate the relevant native
    /// Ribbon tab. They must never simulate a click for a command that was not actually invoked.
    /// </summary>
    public enum OfficeExecutionStage
    {
        Inspect,
        Preview,
        Apply,
        Verify
    }

    public interface IVisibleOfficeExecutionHost
    {
        /// <summary>Called by the host Ribbon once Office has supplied its real IRibbonUI instance.</summary>
        void BindRibbon(Office.IRibbonUI ribbonUi);

        /// <summary>
        /// Bring the actual target into view: workbook/sheet/range, Word range, or slide/shape.
        /// This is presentation of the real operation, not an animation in the OMNIX chat pane.
        /// </summary>
        void RevealOperation(string toolName, ToolArguments arguments, OfficeExecutionStage stage);

        /// <summary>Truthful summary of executable host capabilities exposed to the current model.</summary>
        string CapabilitySummary { get; }
    }

    /// <summary>Live follow-along display owned by the host
    /// (Excel status bar: tool · sheet!cell · ribbon while OMNIX
    /// works). Cleared at request end so no stale OMNIX line
    /// survives into the user's own work.</summary>
    public interface ILiveFollowDisplay
    {
        void ClearLiveFollow();
    }

    /// <summary>
    /// Real layout metrics for the no-vision structural check
    /// (VisualLoop.StructuralCheck): column widths/row heights/merged
    /// title/print area (Excel), paragraph/table metrics (Word), shape
    /// bounds/overflow (PowerPoint). Bounded reads; only lengths, counts
    /// and positions leave the adapter — never cell/paragraph values.
    /// Unknown metrics stay 0 and their checks skip, never guess.
    /// </summary>
    public interface IStructuralLayoutHost
    {
        VisualLoop.StructuralLayout ReadStructuralLayout();
    }

    public interface IOfficeAccessHost
    {
        string ReadOfficeAccess();
    }

    /// <summary>Governed exact-tab navigation (show_office_tool): activate
    /// one mapped native Ribbon tab through the real IRibbonUI. Only
    /// OfficeRibbonMap tab ids for this host may be activated; the Ribbon
    /// control itself is never ExecuteMso-clicked. Returns false with a
    /// reason instead of pretending the tab was shown.</summary>
    public interface IOfficeRibbonHost
    {
        bool TryActivateRibbonTab(string tabIdMso, out string error);
    }

    public interface IOfficeCapabilityHost
    {
        string ListCapabilities(string query, int offset);
        WritePreview PrepareCapability(string argumentsJson);
        void ApplyCapability(string argumentsJson);
    }

    /// <summary>Optional undo-journal revert: undo exactly one journalled
    /// change from its before-snapshot. Must fail (false + error) rather
    /// than guess when the document no longer matches the snapshot.
    /// Called on the Office UI thread, like all adapter calls.</summary>
    public interface IChangeReverter
    {
        bool TryRevertChange(JournalEntry entry, out string error);
    }

    /// <summary>Optional Word tracked-changes review list for the pane:
    /// read the bounded revision list, then accept/reject ONE revision
    /// guarded by its identity key (WordReview.RevisionKey). Deciding is
    /// destructive (revision history is consumed), so the UI confirms
    /// first; the adapter must fail rather than decide a shifted index.
    /// Called on the Office UI thread, like all adapter calls.</summary>
    public interface IWordReviewHost
    {
        WordReviewSnapshot ReadTrackedChanges();
        bool TryDecideRevision(int index, string expectedKey, bool accept,
            out string error);
    }

    public interface IHostAdapter
    {
        HostType Host { get; }
        string HostDisplayName { get; }

        /// <summary>Current document state (called on the Office UI thread).</summary>
        OfficeContext ReadContext();

        /// <summary>Raw text of the current selection (read tool: read_selection).</summary>
        string ReadSelection();

        /// <summary>Whole document/workbook/presentation text, capped (read tool).</summary>
        string ReadDocument(int maxChars);

        /// <summary>Excel only: PNG bytes of a chart (by name, or the active chart).</summary>
        byte[] CaptureChartAsImage(string chartName);

        /// <summary>PowerPoint only: PNG bytes of a slide (by index, or the current one).</summary>
        byte[] CaptureSlideAsImage(int slideIndexOneBased);

        /// <summary>Current slide/document as an image when the selection itself is visual (attach-from-document).</summary>
        byte[] CaptureCurrentViewAsImage();

        // ---- write tools (spec Layer 7 whitelist; always previewed + user-confirmed) ----
        WritePreview PrepareWrite(string toolName, string argumentsJson);
        void ApplyWrite(string toolName, string argumentsJson);
    }
}
