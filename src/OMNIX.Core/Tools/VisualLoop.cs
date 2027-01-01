using System;
using System.Collections.Generic;
using System.Threading;

namespace OMNIX.Core.Tools
{
    /// <summary>
    /// Pure decision logic for the visual verification loop (docs/VISUAL-LOOP.md).
    /// No COM, WPF, settings or JSON dependency: every rule here is unit-testable
    /// off-Windows. The loop is hybrid by design — actions stay exact COM
    /// object-model calls; vision only *sees* the result. Nothing here can click,
    /// type, or reach outside Office.
    ///
    /// Tool-name literals mirror ToolNames (Tools.cs) on purpose so this file
    /// compiles standalone in the pure-logic test project.
    /// </summary>
    public enum VisualCaptureTrigger
    {
        None = 0,
        DatabaseComplete,
        LayoutWriteComplete,
        Failure,
        /// <summary>Whole job finished and verified (verify_execution_plan):
        /// one screenshot of the finished result, not per-step captures.</summary>
        FinalResult
    }

    /// <summary>User override in Settings: Auto = table/flags, Yes/No = user knows better.</summary>
    public enum VisionOverride
    {
        Auto = 0,
        Yes = 1,
        No = 2
    }

    public sealed class VisionRouting
    {
        public bool SupportsVision { get; set; }
        /// <summary>override_yes | override_no | provider_flag | known_model |
        /// known_no_vision | provider_no_vision | unknown_no_vision</summary>
        public string Source { get; set; }
    }

    /// <summary>One known-model pattern. Provider "*" = any provider.
    /// Pattern is a lowercase substring of the model id; first match wins,
    /// so specific vision patterns precede broad text-only ones.</summary>
    public sealed class VisionModelPattern
    {
        public string Provider;
        public string Pattern;
        public bool Vision;
        public VisionModelPattern(string provider, string pattern, bool vision)
        { Provider = provider; Pattern = pattern; Vision = vision; }
    }

    public enum VisualFixKind
    {
        None = 0,
        AutofitColumns,
        AutofitRows,
        WrapText,
        Alignment
    }

    public sealed class VisualDecision
    {
        public bool Capture { get; set; }
        public VisualCaptureTrigger Trigger { get; set; }
        public string Reason { get; set; }
    }

    /// <summary>What must happen to the user's clipboard after a capture
    /// that had to go through it (Excel CopyPicture / Word CopyAsPicture).</summary>
    public enum ClipboardRestoreAction
    {
        None = 0,
        /// <summary>Clipboard was empty before: clear the capture image so
        /// the user does not paste OMNIX's screenshot by accident.</summary>
        Clear,
        /// <summary>Put the snapshotted user data back, all formats.</summary>
        RestoreSnapshot
    }

    public sealed class ClipboardCaptureDecision
    {
        public bool MayCapture { get; set; }
        public ClipboardRestoreAction Restore { get; set; }
        public string Reason { get; set; }
    }

    public static class VisualLoop
    {
        /// <summary>Hard cap on automatic captures per request. Never loop forever.</summary>
        public const int MaxCapturesPerRequest = 3;

        /// <summary>Hard cap on visual layout repairs per request.</summary>
        public const int MaxVisualRepairsPerRequest = 2;

        // Writes whose result is layout-sensitive: a picture can reveal overlap,
        // cut-off text or misalignment that structured re-read cannot.
        private static readonly HashSet<string> LayoutSensitiveTools =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "create_data_table",
                "format_range",
                "insert_slide",
                "rewrite_selected_text"
            };

        // execute_office_capability ids whose result is a visible object
        // or a layout change a picture/structural read can judge. Every
        // id here must exist in the capability registry (the old list
        // carried the dead id "image.insert" and missed the real
        // shape.textbox / table.add / chart.insert / pivot.create).
        // Deliberately NOT here: paragraph.write, shape.text and
        // table.cell_text — document/deck builds repeat them per
        // paragraph/slide, per-step captures would burn the whole
        // budget on step 3, and the finished result is captured once
        // at verify_execution_plan (FinalResult) instead.
        private static readonly string[] LayoutCapabilityIds =
        {
            "chart.create", "chart.insert", "table.create", "table.insert",
            "table.add", "textbox.add", "shape.textbox", "shape.add",
            "shape.duplicate", "line.add", "connector.add",
            "picture.insert", "pivot.create", "sparkline.add",
            "slide.add", "slide.duplicate", "slide.layout",
            "slide.background", "toc.insert", "caption.insert",
            "content_control.add", "header.set", "footer.set"
        };

        public static bool IsLayoutSensitiveCapability(string capabilityId)
        {
            if (string.IsNullOrEmpty(capabilityId)) return false;
            foreach (string id in LayoutCapabilityIds)
                if (string.Equals(id, capabilityId.Trim(), StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        public static bool IsLayoutSensitiveTool(string toolName)
        {
            return toolName != null && LayoutSensitiveTools.Contains(toolName);
        }

        /// <summary>
        /// Decide whether to capture the current Office view after a tool result.
        /// Capture is document content, so it happens ONLY when the image will
        /// actually be sent to a model already known to support vision
        /// (visionKnownCapable) and the caller confirms the privacy gate allows
        /// sending it to that provider (privacyAllowsImageSend). Unknown vision
        /// support means no capture at all — never capture "just in case".
        /// </summary>
        public static VisualDecision Decide(
            string toolName,
            bool success,
            bool writeNotStarted,
            int capturesAlreadyUsed,
            bool stopped,
            bool visionKnownCapable,
            bool privacyAllowsImageSend)
        {
            return Decide(toolName, null, success, writeNotStarted, capturesAlreadyUsed,
                stopped, visionKnownCapable, privacyAllowsImageSend);
        }

        public static VisualDecision Decide(
            string toolName,
            string capabilityId,
            bool success,
            bool writeNotStarted,
            int capturesAlreadyUsed,
            bool stopped,
            bool visionKnownCapable,
            bool privacyAllowsImageSend)
        {
            if (stopped) return No("stopped");
            if (!visionKnownCapable) return No("vision_unknown_or_unsupported");
            if (!privacyAllowsImageSend) return No("privacy_gate");
            if (capturesAlreadyUsed >= MaxCapturesPerRequest) return No("capture_budget_exhausted");
            if (string.IsNullOrEmpty(toolName)) return No("no_tool");

            // Nothing was written (spec error, plan rejection, user cancel):
            // there is no new layout to inspect.
            if (writeNotStarted) return No("write_not_started");

            if (toolName == "build_database")
            {
                return success
                    ? Yes(VisualCaptureTrigger.DatabaseComplete)
                    : Yes(VisualCaptureTrigger.Failure);
            }

            if (toolName == "verify_execution_plan")
            {
                // The whole multi-step job just verified: capture the finished
                // result once (Excel built range / slide / Word view, whatever
                // the selection now shows). A failed verify shows the state
                // that still needs repair.
                return success
                    ? Yes(VisualCaptureTrigger.FinalResult)
                    : Yes(VisualCaptureTrigger.Failure);
            }

            if (IsLayoutSensitiveTool(toolName) ||
                (toolName == "execute_office_capability" &&
                 IsLayoutSensitiveCapability(capabilityId)))
            {
                if (!success) return Yes(VisualCaptureTrigger.Failure);
                // Reserve the last capture for the finished result
                // (verify_execution_plan FinalResult) or a failure: a
                // deck/doc build repeats layout writes per slide, and
                // spending all 3 on the first slides left nothing to
                // look at the completed job with.
                if (capturesAlreadyUsed >= MaxCapturesPerRequest - 1)
                    return No("capture_reserved_for_final");
                return Yes(VisualCaptureTrigger.LayoutWriteComplete);
            }

            return No("not_layout_sensitive");
        }

        private static VisualDecision No(string reason)
        {
            return new VisualDecision { Capture = false, Trigger = VisualCaptureTrigger.None, Reason = reason };
        }

        private static VisualDecision Yes(VisualCaptureTrigger trigger)
        {
            return new VisualDecision { Capture = true, Trigger = trigger, Reason = trigger.ToString() };
        }

        /// <summary>
        /// Short verdict instruction appended to the tool result that carries the
        /// capture. The model answers in the user's language, briefly, and may
        /// apply at most MaxVisualRepairsPerRequest safe layout fixes. Structured
        /// verification stays authoritative; the image only judges layout.
        /// </summary>
        public static string VerdictPrompt(bool persian, VisualCaptureTrigger trigger, int repairsRemaining)
        {
            string remaining = Math.Max(0, repairsRemaining).ToString(
                System.Globalization.CultureInfo.InvariantCulture);
            if (persian)
            {
                return "\nبررسی چشمی خودکار OMNIX: تصویر پیوست نمای فعلی Office است. فقط چیدمان را بسنج: " +
                    "هم‌پوشانی، متن بریده، ناهم‌ترازی، قاب/خط و ظاهر جدول یا نمودار سالم است؟ اگر سالم است کوتاه بگو و تمام کن. " +
                    "اگر نیست، حداکثر " + remaining + " اصلاح امن چیدمان انجام بده (فقط format_range با " +
                    "autofitColumns/autofitRows/wrapText/ترازبندی روی همان محدوده) و بعد متوقف شو و گزارش بده. " +
                    "داده یا فرمول را به‌خاطر تصویر تغییر نده؛ بررسی ساختاری معتبرتر است.";
            }
            return "\nOMNIX automatic visual check: the attached image is the current Office view. Judge layout only: " +
                "any overlap, cut-off text, misalignment, broken frame/line, or odd chart/table look? If it looks fine, say so briefly and finish. " +
                "If not, apply at most " + remaining + " safe layout fix(es) (format_range with only " +
                "autofitColumns/autofitRows/wrapText/alignment on that same range), then stop and report. " +
                "Never change data or formulas because of the image; structured verification is authoritative.";
        }

        /// <summary>
        /// A visual repair is safe only when format_range carries nothing beyond
        /// target + column width / row height / wrap / alignment keys. Any other
        /// key (font, fill, number format, border, value...) makes it a normal
        /// write, not an automatic visual repair.
        /// </summary>
        public static bool IsSafeVisualRepair(string toolName, IEnumerable<string> argumentKeys)
        {
            if (toolName != "format_range" || argumentKeys == null) return false;
            bool hasFix = false;
            foreach (string key in argumentKeys)
            {
                switch (key)
                {
                    case "sheet":
                    case "address":
                    case "range":
                        break;
                    case "autofitColumns":
                    case "autofitRows":
                    case "wrapText":
                    case "horizontalAlignment":
                    case "verticalAlignment":
                        hasFix = true;
                        break;
                    default:
                        return false;
                }
            }
            return hasFix;
        }

        /// <summary>
        /// Whether another visual repair may run. Bounded and deduplicated by
        /// fix kind + target so the same fix is never replayed in a loop.
        /// </summary>
        public static bool MayRepair(int repairsAlreadyUsed, bool sameFixAlreadyTried, bool stopped)
        {
            if (stopped) return false;
            if (sameFixAlreadyTried) return false;
            return repairsAlreadyUsed < MaxVisualRepairsPerRequest;
        }

        public static VisualFixKind FixKindOf(IEnumerable<string> argumentKeys)
        {
            if (argumentKeys == null) return VisualFixKind.None;
            foreach (string key in argumentKeys)
            {
                if (key == "autofitColumns") return VisualFixKind.AutofitColumns;
                if (key == "autofitRows") return VisualFixKind.AutofitRows;
                if (key == "wrapText") return VisualFixKind.WrapText;
                if (key == "horizontalAlignment" || key == "verticalAlignment")
                    return VisualFixKind.Alignment;
            }
            return VisualFixKind.None;
        }

        /// <summary>
        /// Effective artificial pacing delay. Build-speed presets:
        /// Instant 0, Fast 100, Normal 250, Slow 700 (teaching).
        /// This controls only visible stage pacing, never model speed.
        /// </summary>
        public static int EffectivePaceMs(int settingMs, bool teachingMode)
        {
            if (teachingMode) return Math.Max(700, Math.Min(2000, settingMs));
            // Instant means instant: 0 used to become a hidden 120 ms
            // floor, so a 109-stage build paid ~13 s of pure delay
            // even on the Instant preset (Ali: work is slow).
            if (settingMs <= 0) return 0;
            return Math.Max(1, Math.Min(2000, settingMs));
        }

        /// <summary>Total artificial pacing allowed per request
        /// outside teaching mode. The per-stage preset multiplied
        /// by stage count was the cost: default Normal 250 ms ×
        /// every stage (plus the inspect pace) meant ~20 s of pure
        /// Task.Delay on a shop build and ~37 s on fuel_station,
        /// on top of the real COM work — the build looked slow
        /// even when every stage itself was fast. Pacing exists
        /// only so the first reveals can paint and be seen; after
        /// this budget the executor still yields at Background
        /// dispatcher priority between stages (UiPump), so input
        /// and rendering stay ahead of the build, but no further
        /// timer wait is charged. Teaching mode is the explicit
        /// opt-in to watch every stage slowly and is exempt.</summary>
        public const int MaxTotalPaceMsPerRequest = 2000;

        /// <summary>
        /// Short local status target label, e.g. "Sheet1!A1:F20" or "Slide 3".
        /// Metadata only (sheet/range names the user already sees), sanitized
        /// and length-capped; shown in the pane, never sent to a provider.
        /// Returns "" when there is no concrete target.
        /// </summary>
        public static string TargetLabel(string sheet, string address, string slide)
        {
            string cleanSheet = Sanitize(sheet, 31);
            string cleanAddress = Sanitize(address, 24);
            if (cleanSheet.Length > 0 && cleanAddress.Length > 0)
                return cleanSheet + "!" + cleanAddress;
            if (cleanAddress.Length > 0) return cleanAddress;
            if (cleanSheet.Length > 0) return cleanSheet;
            string cleanSlide = Sanitize(slide, 6);
            int slideNumber;
            if (int.TryParse(cleanSlide, out slideNumber) && slideNumber > 0)
                return "Slide " + slideNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return "";
        }


        // ---- Clipboard preservation for capture ----
        // Excel Range.CopyPicture and Word Range.CopyAsPicture both write to
        // the Windows clipboard, which belongs to the user: whatever they
        // copied (text, an image, files, an Excel range) must survive an
        // OMNIX capture byte-for-byte, or the capture must not happen.
        // PowerPoint Slide.Export and Excel Chart.Export never touch the
        // clipboard and need no guard. Pure decision; the WPF snapshot /
        // restore mechanics live in Context/ClipboardGuard.cs.

        /// <summary>Snapshot size cap. Above this, restoring would mean
        /// holding (and re-rendering) a huge payload on the Office UI
        /// thread; skip the capture instead of risking the user's data.</summary>
        public const long MaxClipboardSnapshotBytes = 32L * 1024L * 1024L;

        /// <summary>Formats that carry no user payload of their own (OLE
        /// bookkeeping / duplicate wrappers). Failing to snapshot one of
        /// these does not block capture; every other format must be
        /// restorable or capture is skipped.</summary>
        public static bool IsTransientClipboardFormat(string format)
        {
            if (string.IsNullOrEmpty(format)) return true;
            switch (format)
            {
                case "Ole Private Data":
                case "DataObject":
                case "System.Windows.DataObject":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Decide whether a clipboard-mediated capture may proceed.
        /// snapshotRead=false covers a locked clipboard (another app holds
        /// it open) and any read failure: unknown contents must never be
        /// overwritten, so capture is skipped and the structural check
        /// runs instead. wasEmpty: capture, then clear. Non-text data is
        /// fine as long as every format was snapshotted restorable.
        /// </summary>
        public static ClipboardCaptureDecision DecideClipboardCapture(
            bool snapshotRead, bool wasEmpty,
            int restorableFormats, int unrestorableFormats, bool oversized)
        {
            if (!snapshotRead)
                return new ClipboardCaptureDecision { MayCapture = false,
                    Restore = ClipboardRestoreAction.None, Reason = "clipboard_locked_or_unreadable" };
            if (oversized)
                return new ClipboardCaptureDecision { MayCapture = false,
                    Restore = ClipboardRestoreAction.None, Reason = "clipboard_snapshot_oversized" };
            // Unrestorable wins over wasEmpty: contradictory inputs must
            // fail closed, never clear data that could not be snapshotted.
            if (unrestorableFormats > 0)
                return new ClipboardCaptureDecision { MayCapture = false,
                    Restore = ClipboardRestoreAction.None, Reason = "clipboard_format_not_restorable" };
            if (wasEmpty)
                return new ClipboardCaptureDecision { MayCapture = true,
                    Restore = ClipboardRestoreAction.Clear, Reason = "clipboard_was_empty" };
            if (restorableFormats <= 0)
                return new ClipboardCaptureDecision { MayCapture = false,
                    Restore = ClipboardRestoreAction.None, Reason = "clipboard_nothing_restorable" };
            return new ClipboardCaptureDecision { MayCapture = true,
                Restore = ClipboardRestoreAction.RestoreSnapshot, Reason = "clipboard_snapshot_restorable" };
        }

        /// <summary>Restore is retried a bounded number of times: the
        /// clipboard can be momentarily locked by the capturing app
        /// itself right after CopyPicture/CopyAsPicture.</summary>
        public const int MaxClipboardRestoreAttempts = 5;

        public static bool ShouldRetryClipboardRestore(int failedAttempts)
        {
            return failedAttempts >= 0 && failedAttempts < MaxClipboardRestoreAttempts;
        }

        // ---- Vision routing (which models may receive the screenshot) ----

        /// <summary>Date the known-model table below was last consolidated.
        /// Sources: the per-adapter SupportsVisionNow checks and the dated
        /// ProviderPresets notes already in this repo (e.g. glm-4.6v-flash is
        /// the vision Flash model; glm-4.7/4.5-flash are text). Providers
        /// change catalogs without notice: re-check when adding a provider,
        /// and the Settings override always wins over this table.</summary>
        public const string KnownVisionTableDate = "2026-12-19";

        public static readonly VisionModelPattern[] KnownVisionModels =
        {
            // Provider-scoped, most specific first.
            new VisionModelPattern("openrouter", "openrouter/free", true),
            new VisionModelPattern("groq", "scout", true),
            new VisionModelPattern("groq", "maverick", true),
            new VisionModelPattern("mistral", "ministral-3", true),
            new VisionModelPattern("mistral", "mistral-small-4", true),
            new VisionModelPattern("mistral", "mistral-medium-3.5", true),
            new VisionModelPattern("mistral", "mistral-large-3", true),
            new VisionModelPattern("zai", "glm-4.6v", true),
            new VisionModelPattern("zai", "glm-4.5v", true),
            // Generic vision families (any provider / custom endpoint).
            new VisionModelPattern("*", "gpt-4o", true),
            new VisionModelPattern("*", "gpt-4.1", true),
            new VisionModelPattern("*", "gpt-5", true),
            new VisionModelPattern("*", "claude", true),
            new VisionModelPattern("*", "gemini", true),
            new VisionModelPattern("*", "pixtral", true),
            new VisionModelPattern("*", "llava", true),
            new VisionModelPattern("*", "moondream", true),
            new VisionModelPattern("*", "minicpm-v", true),
            new VisionModelPattern("*", "deepseek-vl", true),
            new VisionModelPattern("*", "qwen2-vl", true),
            new VisionModelPattern("*", "qwen2.5-vl", true),
            new VisionModelPattern("*", "qwen2.5vl", true),
            new VisionModelPattern("*", "qwen3-vl", true),
            new VisionModelPattern("*", "-vl", true),
            new VisionModelPattern("*", "glm-4.6v", true),
            new VisionModelPattern("*", "glm-4.5v", true),
            new VisionModelPattern("*", "llama-4", true),
            new VisionModelPattern("*", "llama3.2-vision", true),
            new VisionModelPattern("*", "gemma3", true),
            new VisionModelPattern("*", "gemma-3", true),
            new VisionModelPattern("*", "mistral-small3.1", true),
            new VisionModelPattern("*", "vision", true),
            // Known text-only families: never send them an image.
            new VisionModelPattern("*", "gpt-oss", false),
            new VisionModelPattern("*", "glm-4.7-flash", false),
            new VisionModelPattern("*", "glm-4.5-flash", false),
            new VisionModelPattern("*", "deepseek", false),
            new VisionModelPattern("*", "llama-3.3", false),
            new VisionModelPattern("*", "llama3.3", false)
        };

        /// <summary>
        /// Decide whether the selected model may receive an image.
        /// Precedence: user override (Yes/No) &gt; live provider flag saying
        /// yes (catalog/adapter evidence) &gt; known-model table &gt; provider
        /// flag saying no &gt; unknown. Unknown means NO vision (fail safe:
        /// an image sent to a text model errors the whole request; the
        /// structural check runs instead). The gateway strip-guard remains
        /// as the last line if routing changes mid-request.
        /// </summary>
        public static VisionRouting RouteVision(
            VisionOverride userOverride, string providerId, string model,
            bool providerFlagVision, bool providerFlagNoVision)
        {
            if (userOverride == VisionOverride.No)
                return new VisionRouting { SupportsVision = false, Source = "override_no" };
            if (userOverride == VisionOverride.Yes)
                return new VisionRouting { SupportsVision = true, Source = "override_yes" };
            if (providerFlagVision)
                return new VisionRouting { SupportsVision = true, Source = "provider_flag" };
            string m = (model ?? "").Trim().ToLowerInvariant();
            string provider = (providerId ?? "").Trim().ToLowerInvariant();
            if (m.Length > 0)
            {
                foreach (var entry in KnownVisionModels)
                {
                    if (entry.Provider != "*" && entry.Provider != provider) continue;
                    if (m.Contains(entry.Pattern))
                        return new VisionRouting
                        {
                            SupportsVision = entry.Vision,
                            Source = entry.Vision ? "known_model" : "known_no_vision"
                        };
                }
            }
            if (providerFlagNoVision)
                return new VisionRouting { SupportsVision = false, Source = "provider_no_vision" };
            return new VisionRouting { SupportsVision = false, Source = "unknown_no_vision" };
        }

        /// <summary>Hard byte cap for an automatic capture. Host captures are
        /// already bounded (Excel selection cell cap, PowerPoint 1280x720,
        /// Word selection); anything larger is dropped and the structural
        /// check runs instead of flooding the provider request.</summary>
        public const int MaxCapturePngBytes = 6 * 1024 * 1024;

        public static bool IsCaptureSizeAcceptable(int pngBytes)
        {
            return pngBytes > 0 && pngBytes <= MaxCapturePngBytes;
        }

        /// <summary>Null when a model-bound capture may be attached;
        /// otherwise the failure reason. Applies to explicit capture
        /// tools exactly as to automatic visual-loop captures — the cap
        /// exists to bound the provider request, whoever asked.</summary>
        public static string OversizedCaptureMessage(int pngBytes)
        {
            if (pngBytes <= 0) return "The capture was empty.";
            if (pngBytes > MaxCapturePngBytes)
                return "The capture is too large to send to the model (" +
                    pngBytes + " bytes; limit " + MaxCapturePngBytes +
                    "). Capture a smaller view/selection instead.";
            return null;
        }

        // ---- Structural visual check (no-vision fallback) ----

        /// <summary>One column: width in characters (0 = unknown/not read),
        /// longest visible content in characters.</summary>
        public sealed class LayoutColumn
        {
            public double WidthChars;
            public int LongestContentChars;
            public bool WrapText;
        }

        public sealed class LayoutShape
        {
            public double Left, Top, Width, Height;
            public int TextChars;
            /// <summary>Rendered text height / shape height (PowerPoint
            /// TextRange.BoundHeight). 0 = unknown, &gt;1 = text overflows.</summary>
            public double TextOverflowRatio;
            /// <summary>Smallest run font size in pt. 0 = unknown.</summary>
            public double MinFontSizePt;
        }

        /// <summary>Layout facts re-read from the document (only what the
        /// existing adapters expose; unknown fields stay 0/empty and their
        /// checks are skipped, never guessed).</summary>
        public sealed class StructuralLayout
        {
            public List<LayoutColumn> Columns = new List<LayoutColumn>();
            public List<double> RowHeightsPt = new List<double>();
            public int LongestLineChars;
            public int TitleChars;
            public double TitleMergedWidthChars; // 0 = unknown
            public bool HasChart;
            public int ChartSeriesCount;          // -1 = unknown
            public double SlideWidthPt, SlideHeightPt; // 0 = unknown
            public List<LayoutShape> Shapes = new List<LayoutShape>();
            public List<LayoutColumn> TableColumns = new List<LayoutColumn>();
            // Excel print setup (0 = unknown / no print area set).
            public int PrintAreaColumnCount;
            public int ContentColumnCount;
            public int HiddenColumnCount;
            public int HiddenRowCount;
            // Word paragraph/table metrics (0 = unknown).
            public int ParagraphCount;
            public int LongestParagraphChars;
            public int TableCount;
            /// <summary>Long tables (&gt;10 rows) whose header row does not
            /// repeat on every page.</summary>
            public int TablesMissingHeaderRepeat;
            public double TableWidthPt;       // widest table, 0 = unknown
            public double PageContentWidthPt; // page width minus margins
            public StructuralLayout() { ChartSeriesCount = -1; }
        }

        public sealed class StructuralReport
        {
            public int Score; // 100 = no structural issue found
            public List<string> Issues = new List<string>();

            public string Summary(bool persian)
            {
                string head = persian
                    ? "بررسی ظاهری ساختاری بود (مدل تصویر نمی‌بیند)."
                    : "Visual check was structural (model has no vision).";
                if (Issues.Count == 0)
                    return head + (persian
                        ? " مشکل چیدمانی در دادهٔ خوانده‌شده دیده نشد."
                        : " No layout issue found in the re-read data.");
                return head + " " + string.Join(" ", Issues.ToArray());
            }
        }

        /// <summary>
        /// Score re-read layout facts. Pure and synthetic-data tested; issue
        /// texts are short fa/en and name only positions/counts, never cell
        /// values. A narrow column is only flagged when its width is known
        /// and content clearly exceeds it without wrap.
        /// </summary>
        public static StructuralReport StructuralCheck(StructuralLayout layout, bool persian)
        {
            var report = new StructuralReport { Score = 100 };
            if (layout == null) return report;
            // Adapters may leave lists null for "unknown"; never throw.
            if (layout.RowHeightsPt == null) layout.RowHeightsPt = new List<double>();
            if (layout.Shapes == null) layout.Shapes = new List<LayoutShape>();
            CheckColumns(layout.Columns, persian, false, report);
            CheckColumns(layout.TableColumns, persian, true, report);

            if (layout.TitleChars > 0 && layout.TitleMergedWidthChars > 0 &&
                layout.TitleChars > layout.TitleMergedWidthChars * 1.1)
            {
                report.Score -= 15;
                report.Issues.Add(persian
                    ? "عنوان از پهنای ادغام‌شده بلندتر است و ممکن است بریده شود."
                    : "Title is longer than its merged width and may be cut off.");
            }
            foreach (double height in layout.RowHeightsPt)
            {
                if (height > 0 && height < 12)
                {
                    report.Score -= 10;
                    report.Issues.Add(persian
                        ? "ارتفاع یک ردیف خیلی کم است؛ متن ممکن است پنهان شود."
                        : "A row height is very small; text may be hidden.");
                    break;
                }
            }
            if (layout.HasChart && layout.ChartSeriesCount == 0)
            {
                report.Score -= 20;
                report.Issues.Add(persian
                    ? "نمودار هیچ سری داده‌ای ندارد."
                    : "Chart has no data series.");
            }
            else if (layout.HasChart && layout.ChartSeriesCount > 8)
            {
                report.Score -= 10;
                report.Issues.Add(persian
                    ? "نمودار سری‌های زیادی دارد و شلوغ دیده می‌شود."
                    : "Chart has many series and will look crowded.");
            }
            if (layout.SlideWidthPt > 0 && layout.SlideHeightPt > 0)
            {
                int outside = 0;
                foreach (var shape in layout.Shapes)
                {
                    if (shape.Left < -1 || shape.Top < -1 ||
                        shape.Left + shape.Width > layout.SlideWidthPt + 1 ||
                        shape.Top + shape.Height > layout.SlideHeightPt + 1)
                        outside++;
                }
                if (outside > 0)
                {
                    report.Score -= Math.Min(30, outside * 15);
                    report.Issues.Add(persian
                        ? outside + " شکل بیرون از محدودهٔ اسلاید است."
                        : outside + " shape(s) extend beyond the slide bounds.");
                }
            }
            if (layout.PrintAreaColumnCount > 0 && layout.ContentColumnCount > 0 &&
                layout.PrintAreaColumnCount < layout.ContentColumnCount)
            {
                report.Score -= 15;
                report.Issues.Add(persian
                    ? "محدودهٔ چاپ همهٔ ستون‌های محتوا را شامل نمی‌شود؛ بخشی چاپ نخواهد شد."
                    : "The print area does not cover all content columns; part will not print.");
            }
            if (layout.HiddenColumnCount > 0 || layout.HiddenRowCount > 0)
            {
                report.Score -= 5;
                report.Issues.Add(persian
                    ? "ستون یا ردیف پنهان در محدوده هست؛ ممکن است داده دیده نشود."
                    : "Hidden column(s) or row(s) in the range may hide data.");
            }
            if (layout.LongestParagraphChars > 1200)
            {
                report.Score -= 10;
                report.Issues.Add(persian
                    ? "یک پاراگراف بسیار بلند است؛ شکستن آن خوانایی را بهتر می‌کند."
                    : "A paragraph is very long; splitting it would read better.");
            }
            if (layout.TablesMissingHeaderRepeat > 0)
            {
                report.Score -= 10;
                report.Issues.Add(persian
                    ? "سربرگ جدول بلند در هر صفحه تکرار نمی‌شود."
                    : "A long table's header row does not repeat on every page.");
            }
            if (layout.TableWidthPt > 0 && layout.PageContentWidthPt > 0 &&
                layout.TableWidthPt > layout.PageContentWidthPt * 1.02)
            {
                report.Score -= 15;
                report.Issues.Add(persian
                    ? "جدول از پهنای صفحه عریض‌تر است و بریده چاپ می‌شود."
                    : "A table is wider than the page content width and will print cut off.");
            }
            int overflowing = 0, tinyFont = 0;
            foreach (var shape in layout.Shapes)
            {
                if (shape.TextChars > 0 && shape.TextOverflowRatio > 1.05) overflowing++;
                if (shape.TextChars > 0 && shape.MinFontSizePt > 0 && shape.MinFontSizePt < 12) tinyFont++;
            }
            if (overflowing > 0)
            {
                report.Score -= Math.Min(30, overflowing * 15);
                report.Issues.Add(persian
                    ? overflowing + " شکل متنی سرریز دارد؛ متن از قاب بیرون می‌زند."
                    : overflowing + " text shape(s) overflow their frame.");
            }
            if (tinyFont > 0)
            {
                report.Score -= Math.Min(10, tinyFont * 5);
                report.Issues.Add(persian
                    ? tinyFont + " شکل متن بسیار ریز دارد."
                    : tinyFont + " shape(s) use very small text.");
            }
            // Heavy overlap between text shapes hides text.
            for (int i = 0; i < layout.Shapes.Count; i++)
            {
                bool flagged = false;
                for (int j = i + 1; j < layout.Shapes.Count && !flagged; j++)
                {
                    var a = layout.Shapes[i]; var b = layout.Shapes[j];
                    if (a.TextChars == 0 || b.TextChars == 0) continue;
                    double ox = Math.Max(0, Math.Min(a.Left + a.Width, b.Left + b.Width) - Math.Max(a.Left, b.Left));
                    double oy = Math.Max(0, Math.Min(a.Top + a.Height, b.Top + b.Height) - Math.Max(a.Top, b.Top));
                    double smaller = Math.Min(a.Width * a.Height, b.Width * b.Height);
                    if (smaller > 0 && ox * oy > smaller * 0.3)
                    {
                        report.Score -= 15;
                        report.Issues.Add(persian
                            ? "دو شکل متنی روی هم افتاده‌اند."
                            : "Two text shapes overlap heavily.");
                        flagged = true;
                    }
                }
                if (flagged) break;
            }
            if (report.Score < 0) report.Score = 0;
            return report;
        }

        private static void CheckColumns(List<LayoutColumn> columns, bool persian,
            bool table, StructuralReport report)
        {
            if (columns == null) return;
            int narrow = 0, wasteful = 0, veryLong = 0;
            foreach (var col in columns)
            {
                if (col == null) continue;
                if (col.WidthChars <= 0)
                {
                    // Width not exposed by the adapter: only flag content so
                    // long it almost certainly needs wrap or a wider column.
                    if (!col.WrapText && col.LongestContentChars > 80) veryLong++;
                    continue;
                }
                if (!col.WrapText && col.LongestContentChars > col.WidthChars * 1.15 + 1)
                    narrow++;
                else if (col.WidthChars > Math.Max(18, col.LongestContentChars * 2.5 + 8))
                    wasteful++;
            }
            if (narrow > 0)
            {
                report.Score -= Math.Min(40, narrow * 10);
                report.Issues.Add(persian
                    ? narrow + (table ? " ستون جدول" : " ستون") + " برای محتوایش باریک است."
                    : narrow + (table ? " table column(s)" : " column(s)") + " too narrow for their content.");
            }
            if (veryLong > 0)
            {
                report.Score -= Math.Min(15, veryLong * 5);
                report.Issues.Add(persian
                    ? veryLong + " ستون متن خیلی بلند دارد؛ wrap یا پهنا را بررسی کنید."
                    : veryLong + " column(s) contain very long text; check wrap/width.");
            }
            if (wasteful > 0)
            {
                report.Score -= Math.Min(10, wasteful * 5);
                report.Issues.Add(persian
                    ? wasteful + " ستون بیش از حد پهن است."
                    : wasteful + " column(s) far wider than their content.");
            }
        }

        /// <summary>
        /// Merge two layout reads (e.g. real adapter metrics + exact
        /// create_data_table header/row lengths from the call). Known
        /// widths/heights win over unknown; content lengths take the max;
        /// counts take the max; shapes/table columns concatenate bounded.
        /// Neither input is mutated.
        /// </summary>
        public static StructuralLayout MergeStructural(StructuralLayout a, StructuralLayout b)
        {
            if (a == null) return b ?? new StructuralLayout();
            if (b == null) return a;
            var merged = new StructuralLayout
            {
                LongestLineChars = Math.Max(a.LongestLineChars, b.LongestLineChars),
                TitleChars = Math.Max(a.TitleChars, b.TitleChars),
                TitleMergedWidthChars = Math.Max(a.TitleMergedWidthChars, b.TitleMergedWidthChars),
                HasChart = a.HasChart || b.HasChart,
                ChartSeriesCount = Math.Max(a.ChartSeriesCount, b.ChartSeriesCount),
                SlideWidthPt = Math.Max(a.SlideWidthPt, b.SlideWidthPt),
                SlideHeightPt = Math.Max(a.SlideHeightPt, b.SlideHeightPt),
                PrintAreaColumnCount = Math.Max(a.PrintAreaColumnCount, b.PrintAreaColumnCount),
                ContentColumnCount = Math.Max(a.ContentColumnCount, b.ContentColumnCount),
                HiddenColumnCount = Math.Max(a.HiddenColumnCount, b.HiddenColumnCount),
                HiddenRowCount = Math.Max(a.HiddenRowCount, b.HiddenRowCount),
                ParagraphCount = Math.Max(a.ParagraphCount, b.ParagraphCount),
                LongestParagraphChars = Math.Max(a.LongestParagraphChars, b.LongestParagraphChars),
                TableCount = Math.Max(a.TableCount, b.TableCount),
                TablesMissingHeaderRepeat = Math.Max(a.TablesMissingHeaderRepeat, b.TablesMissingHeaderRepeat),
                TableWidthPt = Math.Max(a.TableWidthPt, b.TableWidthPt),
                PageContentWidthPt = Math.Max(a.PageContentWidthPt, b.PageContentWidthPt)
            };
            var aColumns = a.Columns ?? new List<LayoutColumn>();
            var bColumns = b.Columns ?? new List<LayoutColumn>();
            int cols = Math.Min(256, Math.Max(aColumns.Count, bColumns.Count));
            for (int i = 0; i < cols; i++)
            {
                var x = i < aColumns.Count ? aColumns[i] : null;
                var y = i < bColumns.Count ? bColumns[i] : null;
                merged.Columns.Add(new LayoutColumn
                {
                    WidthChars = Math.Max(x != null ? x.WidthChars : 0, y != null ? y.WidthChars : 0),
                    LongestContentChars = Math.Max(x != null ? x.LongestContentChars : 0,
                                                   y != null ? y.LongestContentChars : 0),
                    WrapText = (x != null && x.WrapText) || (y != null && y.WrapText)
                });
            }
            // Bounded as documented: StructuralCheck's overlap scan is
            // quadratic in shapes, so an unbounded adapter list could hang
            // the Office UI thread. Null lists mean "unknown".
            AddBounded(merged.RowHeightsPt, a.RowHeightsPt, 512);
            if (merged.RowHeightsPt.Count == 0)
                AddBounded(merged.RowHeightsPt, b.RowHeightsPt, 512);
            AddBounded(merged.Shapes, a.Shapes, 200);
            AddBounded(merged.Shapes, b.Shapes, 200);
            AddBounded(merged.TableColumns, a.TableColumns, 256);
            if (merged.TableColumns.Count == 0)
                AddBounded(merged.TableColumns, b.TableColumns, 256);
            return merged;
        }

        private static void AddBounded<T>(List<T> target, List<T> source, int max)
        {
            if (source == null) return;
            for (int i = 0; i < source.Count && target.Count < max; i++)
                if (source[i] != null) target.Add(source[i]);
        }

        /// <summary>Column span of an Excel print area such as
        /// "$A$1:$F$20" (sheet-qualified and multi-area forms tolerated;
        /// widest area wins). 0 when unset/unparseable — unknown, never
        /// guessed.</summary>
        public static int PrintAreaColumnCount(string printArea)
        {
            if (string.IsNullOrWhiteSpace(printArea)) return 0;
            int best = 0;
            foreach (string area in printArea.Split(','))
            {
                string[] ends = area.Split(':');
                if (ends.Length != 2) continue;
                int first = ColumnIndexOf(ends[0]);
                int last = ColumnIndexOf(ends[1]);
                if (first > 0 && last >= first)
                    best = Math.Max(best, last - first + 1);
            }
            return best;
        }

        private static int ColumnIndexOf(string cellRef)
        {
            if (string.IsNullOrEmpty(cellRef)) return 0;
            int i = cellRef.LastIndexOf('!');
            string cell = (i >= 0 ? cellRef.Substring(i + 1) : cellRef)
                .Trim().Trim('\'').Replace("$", "");
            int value = 0; bool any = false;
            foreach (char ch in cell)
            {
                if (ch >= 'A' && ch <= 'Z') { value = value * 26 + (ch - 'A' + 1); any = true; }
                else if (ch >= 'a' && ch <= 'z') { value = value * 26 + (ch - 'a' + 1); any = true; }
                else break;
                // Excel's last column is XFD (16384); beyond that the ref
                // is unparseable and must not overflow into a bogus span.
                if (value > 16384) return 0;
            }
            return any ? value : 0;
        }

        /// <summary>Short instruction appended with a structural report:
        /// fix only safe layout, within the same repair budget, never data.</summary>
        public static string StructuralPrompt(bool persian, int repairsRemaining)
        {
            string remaining = Math.Max(0, repairsRemaining).ToString(
                System.Globalization.CultureInfo.InvariantCulture);
            if (persian)
                return " اگر مشکل چیدمان گزارش شد، حداکثر " + remaining +
                    " اصلاح امن انجام بده (فقط format_range با autofit/wrap/ترازبندی) و بعد گزارش بده؛ داده یا فرمول را تغییر نده. در گزارش نهایی بگو بررسی ظاهری ساختاری بود.";
            return " If a layout issue was reported, apply at most " + remaining +
                " safe fix(es) (format_range autofit/wrap/alignment only), then report; never change data or formulas. In your final report, state the visual check was structural.";
        }

        private static string Sanitize(string value, int maxChars)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            var sb = new System.Text.StringBuilder();
            foreach (char ch in value.Trim())
            {
                if (sb.Length >= maxChars) break;
                if (char.IsControl(ch)) continue;
                sb.Append(ch);
            }
            return sb.ToString().Trim();
        }
    }
    /// <summary>
    /// Live follow-along throttle (Ali 2026-12-29: the user watches
    /// the build ON Excel itself — sheet activated, range selected
    /// and scrolled into view, ribbon tab switched — while chat
    /// shows only elapsed seconds). Reveal is presentation COM on
    /// the UI thread, so it is gated: a sheet change always shows,
    /// the exact same sheet+range inside the duplicate window is
    /// skipped (apply/verify/repair of one stage used to reveal
    /// three times), and same-sheet moves are capped at one reveal
    /// per MinIntervalMs so Instant-speed builds are not materially
    /// slowed by activation churn. Pure decision logic; the host
    /// adapter owns the COM.
    /// </summary>
    public sealed class FollowAlongGate
    {
        public const long MinIntervalMs = 120;
        public const long DuplicateWindowMs = 1500;

        private string _sheet;
        private string _address;
        private long _lastMs = -1;

        /// <summary>True when this target should be shown now.
        /// Records the target only when it returns true, so a
        /// throttled move does not suppress the next real one.</summary>
        public bool ShouldReveal(string sheet, string address,
            long nowMs)
        {
            sheet = sheet ?? "";
            address = address ?? "";
            bool sheetChanged = !string.Equals(sheet, _sheet,
                StringComparison.OrdinalIgnoreCase);
            bool sameTarget = !sheetChanged && string.Equals(
                address, _address, StringComparison.OrdinalIgnoreCase);
            if (_lastMs >= 0 && !sheetChanged)
            {
                long elapsed = nowMs - _lastMs;
                if (sameTarget && elapsed < DuplicateWindowMs)
                    return false;
                // No min-interval for a DIFFERENT target: throttling
                // dropped the exact sheet/cell being worked on, so
                // follow-along lagged behind the real action (Ali:
                // not accurate). Duplicate suppression only.
            }
            _sheet = sheet;
            _address = address;
            _lastMs = nowMs;
            return true;
        }

        public void Reset()
        {
            _sheet = null;
            _address = null;
            _lastMs = -1;
        }

        /// <summary>The gate records a target when it allows
        /// the reveal, before the host COM runs. When that
        /// reveal then fails or is skipped (sheet not created
        /// yet, range invalid), the recorded target suppressed
        /// the retry of the exact cell being worked on for the
        /// whole duplicate window — follow-along stayed on the
        /// wrong sheet while the journal said throttled.
        /// Forget that one target so the next attempt shows;
        /// a different recorded target is untouched.</summary>
        public void Forget(string sheet, string address)
        {
            if (string.Equals(sheet ?? "", _sheet ?? "",
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(address ?? "", _address ?? "",
                    StringComparison.OrdinalIgnoreCase))
                Reset();
        }
    }

    /// <summary>
    /// Live follow-along display + journal text (Ali 2026-12-31:
    /// while OMNIX works, Excel itself shows the real sheet/cell
    /// being touched, the tool doing it and the ribbon tab it
    /// belongs to — and the monitor log records exactly that, so
    /// a bug file proves where OMNIX actually was). The status-bar
    /// line is for the user's eyes on their own document (real
    /// sheet name); the journal detail carries only a sheet hash
    /// + cell address, never document content.
    /// </summary>
    public static class LiveFollow
    {
        /// <summary>Excel status-bar line, e.g.
        /// "OMNIX ▸ insert_formula · فروش!D2 · Formulas".
        /// Empty when there is nothing real to show.</summary>
        public static string StatusText(string tool, string sheet,
            string address, string ribbonTab)
        {
            tool = Clean(tool, 48);
            sheet = Clean(sheet, 64);
            address = Clean(address, 24);
            ribbonTab = Clean(ribbonTab, 32);
            if (tool.Length == 0 && sheet.Length == 0) return "";
            var sb = new System.Text.StringBuilder("OMNIX ▸ ");
            sb.Append(tool.Length > 0 ? tool : "working");
            if (sheet.Length > 0)
            {
                sb.Append(" · ").Append(sheet);
                if (address.Length > 0)
                    sb.Append('!').Append(address);
            }
            if (ribbonTab.Length > 0)
                sb.Append(" · ").Append(RibbonLabel(ribbonTab));
            return sb.ToString();
        }

        /// <summary>Journal detail for one reveal decision:
        /// shown/throttled/skipped plus the exact tool, ribbon
        /// tab, sheet hash and cell. Sheet names stay out of the
        /// log (hash only, same rule as office_reveal).</summary>
        public static string JournalDetail(string outcome,
            string ribbonTab, string sheetHash, string address)
        {
            return "outcome=" + Clean(outcome, 24) +
                ";ribbon=" + Clean(ribbonTab, 32) +
                ";sheetHash=" + Clean(sheetHash, 24) +
                ";cell=" + Clean(address, 24);
        }

        /// <summary>"TabFormulas" → "Formulas" for display; plain
        /// labels pass through.</summary>
        public static string RibbonLabel(string tabIdMso)
        {
            string tab = Clean(tabIdMso, 32);
            if (tab.StartsWith("Tab", StringComparison.Ordinal) &&
                tab.Length > 3)
                return tab.Substring(3);
            return tab;
        }

        /// <summary>Pure A1 address for a row/column extent,
        /// byte-identical to Range.Address[false,false]
        /// ("B2", "B2:I11"): the follow-along gate can decide
        /// duplicate/throttle from arguments alone, before any
        /// worksheet enumeration or Range COM call is spent on a
        /// reveal that will be throttled away. Out-of-grid
        /// inputs clamp to the sheet bounds.</summary>
        public static string AddressFor(int row, int column,
            int rows, int columns)
        {
            row = Math.Max(1, Math.Min(1048576, row));
            column = Math.Max(1, Math.Min(16384, column));
            int lastRow = Math.Max(row,
                Math.Min(1048576, row + Math.Max(1, rows) - 1));
            int lastColumn = Math.Max(column,
                Math.Min(16384, column + Math.Max(1, columns) - 1));
            string first = ColumnLetters(column) + row;
            if (lastRow == row && lastColumn == column)
                return first;
            return first + ":" + ColumnLetters(lastColumn) +
                lastRow;
        }

        private static string ColumnLetters(int column)
        {
            var sb = new System.Text.StringBuilder();
            while (column > 0)
            {
                column--;
                sb.Insert(0, (char)('A' + column % 26));
                column /= 26;
            }
            return sb.ToString();
        }

        private static string Clean(string value, int maxChars)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            var sb = new System.Text.StringBuilder();
            foreach (char ch in value.Trim())
            {
                if (sb.Length >= maxChars) break;
                if (char.IsControl(ch) || ch == ';') continue;
                sb.Append(ch);
            }
            return sb.ToString().Trim();
        }
    }

    /// <summary>Per-request artificial-pacing budget (see
    /// VisualLoop.MaxTotalPaceMsPerRequest). Grant() returns how
    /// much of a requested per-stage pace may actually be waited:
    /// the full preset while budget remains, a partial final
    /// grant, then 0 — the caller must still yield (UiPump,
    /// Background priority) on a 0 grant so clicks and painting
    /// run between stages. Teaching mode grants in full and
    /// spends nothing: it is the explicit slow-watch opt-in.
    /// Thread-safe (CAS): pacing normally runs on the Office
    /// dispatcher, but a cancelled request unwinding on another
    /// thread while the next request resets/grants must never
    /// overspend the budget or tear the counter. Reset at
    /// request start; if a caller forgets, the failure
    /// direction is less pacing, never more. A single grant is
    /// clamped to the EffectivePaceMs ceiling (2000) so a
    /// corrupt setting can never become an unbounded
    /// Task.Delay even in teaching mode.</summary>
    public sealed class PaceBudget
    {
        public const int MaxGrantMs = 2000;

        private int _spentMs;

        public int SpentMs
        { get { return Volatile.Read(ref _spentMs); } }

        public void Reset()
        { Interlocked.Exchange(ref _spentMs, 0); }

        public int Grant(int requestedMs, bool teachingMode)
        {
            if (requestedMs <= 0) return 0;
            int requested = Math.Min(requestedMs, MaxGrantMs);
            if (teachingMode) return requested;
            while (true)
            {
                int spent = Volatile.Read(ref _spentMs);
                int remaining =
                    VisualLoop.MaxTotalPaceMsPerRequest - spent;
                if (remaining <= 0) return 0;
                int granted = Math.Min(requested, remaining);
                if (Interlocked.CompareExchange(
                        ref _spentMs, spent + granted, spent) ==
                    spent)
                    return granted;
            }
        }
    }
}
