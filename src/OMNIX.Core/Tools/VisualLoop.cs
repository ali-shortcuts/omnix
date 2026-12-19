using System;
using System.Collections.Generic;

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
        // (chart/table/textbox/shape/picture): worth one final look.
        private static readonly string[] LayoutCapabilityIds =
        {
            "chart.create", "table.create", "table.insert", "textbox.add",
            "shape.add", "picture.insert", "image.insert", "slide.add"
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
                return success
                    ? Yes(VisualCaptureTrigger.LayoutWriteComplete)
                    : Yes(VisualCaptureTrigger.Failure);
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
        /// Effective artificial pacing delay. Speed presets: Slow 1500,
        /// Normal 800, Fast 300, Instant 1 (ChatView SpeedBox tags).
        /// Instant and Fast must be genuinely fast: Instant = 0 (yield for
        /// paint/cancellation only, no timer wait — Task.Delay(1) still costs
        /// ~15 ms of Windows timer granularity per stage). Fast = 40 ms, enough
        /// for the selection reveal to be perceptible, ~7x faster than before.
        /// Custom slider values (100–2000) are honoured as chosen, except the
        /// Fast preset value 300 which maps to the fast band. Teaching mode
        /// always slows down for readability.
        /// </summary>
        public static int EffectivePaceMs(int settingMs, bool teachingMode)
        {
            if (teachingMode) return Math.Max(800, Math.Min(2000, settingMs));
            if (settingMs <= 1) return 0;
            if (settingMs == 300) return 40;
            return Math.Max(1, Math.Min(2000, settingMs));
        }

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
}
