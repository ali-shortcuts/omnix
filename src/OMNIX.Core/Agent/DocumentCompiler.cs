using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Tools;

namespace OMNIX.Core.Agent
{
    /// <summary>
    /// Deterministic Word-document / PowerPoint-deck compiler: the
    /// model supplies content (title + sections, paragraphs, or
    /// slides), code compiles the exact execution-plan steps with
    /// native postconditions — the same division of labour as
    /// DatabaseCompiler for Excel. Before this, Word/PPT had only
    /// three canned templates each and the model had to hand-author
    /// every plan step and check (the weakest link for small models:
    /// wrong shape indices, missing exact-text checks, alignment
    /// steps that fought insert_slide's own script-aware design).
    /// Pure logic: no COM, unit-tested off-Windows. The compiled
    /// steps still cross preview/confirmation per write and the
    /// plan's native read-back checks; nothing here writes directly.
    ///
    /// Deck checks name the title/body PLACEHOLDER, not a shape index:
    /// insert_slide resolves placeholders by type (master fidelity —
    /// a title-only layout has no shape 2, a body-only layout's body
    /// may be shape 1, and a custom master may order placeholders
    /// differently), so index-based checks failed honest inserts or
    /// verified the accent bar. The native check resolves the same
    /// placeholder insert_slide wrote.
    /// </summary>
    public static class DocumentCompiler
    {
        // WdBuiltinStyle ids, mirrored so this file stays COM-free.
        // WordParagraphWriter.StyleId must agree (checked in tests by
        // the paragraph_style postcondition values used below).
        public static int StyleId(string role)
        {
            if (role == "title") return -63;    // wdStyleTitle
            if (role == "heading") return -2;   // wdStyleHeading1
            if (role == "body") return -67;     // wdStyleBodyText
            throw new ArgumentException("role must be title, heading or body.");
        }

        /// <summary>Word: title paragraph + heading/body section pairs,
        /// appended to a blank document (paragraph 1 requires blank).</summary>
        public static JArray CompileWordSections(string title, JArray sections, bool rtl)
        {
            ValidateParagraphText(title, "title");
            if (sections == null || sections.Count < 1)
                throw new ArgumentException("sections requires at least one {heading, body} object.");
            // Budget before building: compiling 100k sections only to
            // reject them at the end wastes the pane's time/memory.
            if (1 + sections.Count * 2 > PlanLimits.MaxModelPlanSteps)
                throw new ArgumentException(
                    "Compiled Word document needs " + (1 + sections.Count * 2) +
                    " steps; one plan holds at most " +
                    PlanLimits.MaxModelPlanSteps + ". Split the content into two requests.");
            var steps = new JArray();
            AddParagraph(steps, 1, title, "title", rtl, true);
            int paragraph = 2;
            for (int i = 0; i < sections.Count; i++)
            {
                var section = sections[i] as JObject;
                if (section == null)
                    throw new ArgumentException("sections[" + i + "] must be an object {heading, body}.");
                string heading = Text(section, "heading", "sections[" + i + "].heading");
                string body = Text(section, "body", "sections[" + i + "].body");
                ValidateParagraphText(heading, "sections[" + i + "].heading");
                ValidateParagraphText(body, "sections[" + i + "].body");
                AddParagraph(steps, paragraph++, heading, "heading", rtl, false);
                AddParagraph(steps, paragraph++, body, "body", rtl, false);
            }
            RequireStepBudget(steps, "Word document");
            return steps;
        }

        /// <summary>Word: explicit paragraph list [{text, role}] for a
        /// blank document. First paragraph carries the blank guard.</summary>
        public static JArray CompileWordParagraphs(JArray paragraphs, bool rtl)
        {
            if (paragraphs == null || paragraphs.Count < 1)
                throw new ArgumentException("paragraphs requires at least one {text, role} object.");
            if (paragraphs.Count > PlanLimits.MaxModelPlanSteps)
                throw new ArgumentException(
                    "Compiled Word document needs " + paragraphs.Count +
                    " steps; one plan holds at most " +
                    PlanLimits.MaxModelPlanSteps + ". Split the content into two requests.");
            var steps = new JArray();
            for (int i = 0; i < paragraphs.Count; i++)
            {
                var item = paragraphs[i] as JObject;
                if (item == null)
                    throw new ArgumentException("paragraphs[" + i + "] must be an object {text, role}.");
                string text = Text(item, "text", "paragraphs[" + i + "].text");
                string role = Text(item, "role", "paragraphs[" + i + "].role");
                ValidateParagraphText(text, "paragraphs[" + i + "].text");
                StyleId(role); // validates role
                AddParagraph(steps, i + 1, text, role, rtl, i == 0);
            }
            RequireStepBudget(steps, "Word document");
            return steps;
        }

        /// <summary>PowerPoint: one insert_slide step per slide (plus a
        /// notes step only when notes are supplied), starting at the
        /// inspected startIndex. Alignment is insert_slide's own
        /// script-aware design, not extra plan steps.</summary>
        public static JArray CompileDeck(JArray slides, int startIndex)
        {
            if (slides == null || slides.Count < 1)
                throw new ArgumentException("slides requires at least one {title, body} object.");
            // Minimum steps = one per slide (notes add more, judged
            // by RequireStepBudget after compiling).
            if (slides.Count > PlanLimits.MaxModelPlanSteps)
                throw new ArgumentException(
                    "Compiled deck needs at least " + slides.Count +
                    " steps; one plan holds at most " +
                    PlanLimits.MaxModelPlanSteps + ". Split the content into two requests.");
            if (startIndex < 1 || startIndex > 9997)
                throw new ArgumentException("startIndex must be between 1 and 9997 (inspect the presentation first).");
            var steps = new JArray();
            for (int i = 0; i < slides.Count; i++)
            {
                var slide = slides[i] as JObject;
                if (slide == null)
                    throw new ArgumentException("slides[" + i + "] must be an object {title, body, notes?}.");
                string title = OptionalText(slide, "title", "slides[" + i + "].title", 500);
                // Body cap mirrors the native text-check bound (10000):
                // a longer body compiled steps whose exact-text check
                // plan validation then rejected, so the deck could
                // never be submitted at all.
                string body = OptionalText(slide, "body", "slides[" + i + "].body", 10000);
                string notes = OptionalText(slide, "notes", "slides[" + i + "].notes", 20000);
                // Whitespace-only fields are empty: keeping them made
                // insert_slide write spaces and the exact-text check
                // fail plan validation (nonempty text required).
                if (string.IsNullOrWhiteSpace(title)) title = null;
                if (string.IsNullOrWhiteSpace(body)) body = null;
                if (string.IsNullOrWhiteSpace(notes)) notes = null;
                if (title == null && body == null)
                    throw new ArgumentException("slides[" + i + "] needs a title or a body; empty slides are not compiled.");
                int index = startIndex + i;
                var checks = new JArray();
                if (title != null)
                {
                    checks.Add(new JObject { ["kind"] = "text", ["slide"] = index,
                        ["placeholder"] = "title", ["text"] = title, ["exact"] = true });
                    checks.Add(new JObject { ["kind"] = "shape_bounds",
                        ["slide"] = index, ["placeholder"] = "title" });
                }
                if (body != null)
                {
                    checks.Add(new JObject { ["kind"] = "text", ["slide"] = index,
                        ["placeholder"] = "body", ["text"] = body, ["exact"] = true });
                    checks.Add(new JObject { ["kind"] = "shape_bounds",
                        ["slide"] = index, ["placeholder"] = "body" });
                }
                steps.Add(new JObject
                {
                    ["id"] = "slide-" + index,
                    ["tool"] = "insert_slide",
                    ["args"] = new JObject
                    {
                        ["index"] = index.ToString(
                            System.Globalization.CultureInfo.InvariantCulture),
                        ["title"] = title ?? "",
                        ["body"] = body ?? ""
                    },
                    ["checks"] = checks
                });
                if (!string.IsNullOrEmpty(notes))
                {
                    // No native notes postcondition kind exists; the
                    // step re-checks the slide's exact title/body so a
                    // notes write onto a missing slide cannot pass.
                    var notesChecks = new JArray();
                    if (title != null)
                        notesChecks.Add(new JObject { ["kind"] = "text",
                            ["slide"] = index, ["placeholder"] = "title",
                            ["text"] = title, ["exact"] = true });
                    else
                        notesChecks.Add(new JObject { ["kind"] = "shape_bounds",
                            ["slide"] = index, ["placeholder"] = "body" });
                    steps.Add(new JObject
                    {
                        ["id"] = "notes-" + index,
                        ["tool"] = "add_speaker_notes",
                        ["args"] = new JObject
                        {
                            ["slide"] = index.ToString(
                                System.Globalization.CultureInfo.InvariantCulture),
                            ["notes"] = notes
                        },
                        ["checks"] = notesChecks
                    });
                }
            }
            RequireStepBudget(steps, "deck");
            return steps;
        }

        private static void RequireStepBudget(JArray steps, string what)
        {
            if (steps.Count > PlanLimits.MaxModelPlanSteps)
                throw new ArgumentException(
                    "Compiled " + what + " needs " + steps.Count + " steps; one plan holds at most " +
                    PlanLimits.MaxModelPlanSteps + ". Split the content into two requests " +
                    "(finish and verify the first part, then continue).");
        }

        private static void AddParagraph(JArray steps, int index, string text,
            string role, bool rtl, bool requireBlank)
        {
            var args = new JObject
            {
                ["paragraph"] = index, ["text"] = text, ["expectedBefore"] = "",
                ["role"] = role, ["rtl"] = rtl,
                ["requireBlankDocument"] = requireBlank
            };
            steps.Add(new JObject
            {
                ["id"] = "paragraph-" + index,
                ["tool"] = "execute_office_capability",
                ["args"] = new JObject
                {
                    ["capability"] = "paragraph.write", ["args"] = args
                },
                ["checks"] = new JArray(
                    new JObject { ["kind"] = "text", ["paragraph"] = index,
                        ["text"] = text, ["exact"] = true },
                    new JObject { ["kind"] = "paragraph_style",
                        ["paragraph"] = index, ["styleId"] = StyleId(role) },
                    new JObject { ["kind"] = "paragraph_format",
                        ["paragraph"] = index,
                        ["fontSize"] = Database.DesignSystem.Word.PlanFor(role, rtl).FontSize,
                        ["bold"] = role != "body", ["rtl"] = rtl,
                        ["alignment"] = role == "title" ? "center" : rtl ? "right" : "left" })
            });
        }

        // U+202A-202E / U+2066-2069 are format chars, not controls, so
        // IsControl misses them; they spoof displayed direction
        // (e.g. "Report \u202Efdp.exe") and WordLane.CleanField already
        // refuses them on the template path.
        private static bool IsBidiOverride(char ch)
        {
            // ALM (U+061C) and BOM/ZWNBSP (U+FEFF) spoof direction the
            // same way; WordLane.CleanField and
            // PowerPointFidelity.ValidatePlainText already refuse them.
            return (ch >= '\u202A' && ch <= '\u202E') ||
                   (ch >= '\u2066' && ch <= '\u2069') ||
                   ch == '\u061C' || ch == '\uFEFF';
        }

        private static bool HasUnpairedSurrogate(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) &&
                    (i + 1 >= text.Length ||
                     !char.IsLowSurrogate(text[i + 1]))) return true;
                if (char.IsLowSurrogate(text[i]) &&
                    (i == 0 || !char.IsHighSurrogate(text[i - 1])))
                    return true;
            }
            return false;
        }

        private static string Text(JObject obj, string key, string field)
        {
            var token = obj[key];
            if (token == null || token.Type != JTokenType.String)
                throw new ArgumentException(field + " must be text.");
            return (string)token;
        }

        private static string OptionalText(JObject obj, string key, string field, int maxChars)
        {
            var token = obj[key];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type != JTokenType.String)
                throw new ArgumentException(field + " must be text.");
            string value = (string)token;
            if (value.Length > maxChars)
                throw new ArgumentException(field + " exceeds " + maxChars + " characters.");
            if (HasUnpairedSurrogate(value) ||
                value.Any(ch => (char.IsControl(ch) && ch != '\n' && ch != '\r' && ch != '\t') ||
                    IsBidiOverride(ch)))
                throw new ArgumentException(field + " contains control or bidi-override characters.");
            return value;
        }

        // Mirrors WordParagraphWriter.Validate's text rule so compiled
        // steps cannot fail its guard at apply time.
        private static void ValidateParagraphText(string text, string field)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 4000 ||
                HasUnpairedSurrogate(text) ||
                text.Any(ch => char.IsControl(ch) || IsBidiOverride(ch)))
                throw new ArgumentException(field +
                    " must be one nonempty paragraph of at most 4000 characters without control characters (split long text into more sections/paragraphs).");
        }
    }
}
