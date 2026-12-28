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

        // Mistyped content keys silently dropped slide title/body/
        // notes (all optional): refuse unknown keys by name.
        private static void RequireKnownKeys(JObject obj, string at,
            params string[] known)
        {
            var seen = new System.Collections.Generic
                .HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in obj.Properties())
            {
                // Case-variant duplicates (title + Title)
                // passed the known-key check and one value
                // was silently dropped by exact lookup.
                if (!seen.Add(prop.Name))
                    throw new ArgumentException(at +
                        ": duplicate key \"" + prop.Name +
                        "\" (one value would be ignored).");
                bool ok = false;
                foreach (string k in known)
                    if (string.Equals(k, prop.Name,
                            StringComparison.OrdinalIgnoreCase))
                    { ok = true; break; }
                if (!ok)
                    throw new ArgumentException(at + ": unknown key \"" +
                        prop.Name + "\" (it would be ignored). " +
                        "Fix: use one of: " + string.Join(", ", known) +
                        ".");
            }
        }

        /// <summary>Word: title paragraph + heading/body section pairs,
        /// appended to a blank document (paragraph 1 requires blank).</summary>
        public static JArray CompileWordSections(string title, JArray sections, bool rtl)
        {
            ValidateParagraphText(title, "title");
            if (sections == null || sections.Count < 1)
                throw new ArgumentException("sections requires at least one {heading, body} object.");
            RequireCountBudget(1 + 2L * sections.Count,
                "Word document");
            var steps = new JArray();
            AddParagraph(steps, 1, title, "title", rtl, true);
            int paragraph = 2;
            for (int i = 0; i < sections.Count; i++)
            {
                var section = sections[i] as JObject;
                if (section == null)
                    throw new ArgumentException("sections[" + i + "] must be an object {heading, body}.");
                RequireKnownKeys(section, "sections[" + i + "]",
                    "heading", "body");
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
            RequireCountBudget(paragraphs.Count, "Word document");
            var steps = new JArray();
            for (int i = 0; i < paragraphs.Count; i++)
            {
                var item = paragraphs[i] as JObject;
                if (item == null)
                    throw new ArgumentException("paragraphs[" + i + "] must be an object {text, role}.");
                RequireKnownKeys(item, "paragraphs[" + i + "]",
                    "text", "role");
                string text = Text(item, "text", "paragraphs[" + i + "].text");
                // Writer trims/lowercases role; mirror it so
                // " Title " compiles instead of failing StyleId.
                string role = Text(item, "role", "paragraphs[" + i + "].role")
                    .Trim().ToLowerInvariant();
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
            // Minimum steps = one per slide (notes add more).
            // The budget is the compiled bound, not the 36-step
            // model-plan wall: fresh verified segments pass 36
            // in one request, so refusing a 37-slide deck whole
            // made that route unreachable (Word already used
            // RequireCountBudget; the deck kept the old wall).
            RequireCountBudget(slides.Count, "deck");
            if (startIndex < 1 || startIndex > 9997)
                throw new ArgumentException("startIndex must be between 1 and 9997 (inspect the presentation first).");
            // The last compiled index must stay inside the
            // 10000 slide capability cap: startIndex 9997 with
            // five slides compiled slide 10001, which no
            // capability/read path accepts, so the plan could
            // never execute its final slide.
            // Notes add a step each: the floor must count
            // visible-notes slides too, or a noted deck was
            // fully built before the end-of-compile refusal
            // (and a late malformed slide errored first).
            // Whitespace-only notes add no step.
            long notesFloor = 0;
            foreach (var token in slides)
            {
                var slideObj = token as JObject;
                if (slideObj == null) continue;
                var notesToken = Lookup(slideObj, "notes");
                if (notesToken != null &&
                    notesToken.Type == JTokenType.String &&
                    WordLane.HasVisibleText((string)notesToken))
                    notesFloor++;
            }
            RequireCountBudget(slides.Count + notesFloor,
                "deck");
            if (startIndex + slides.Count - 1 > 10000)
                throw new ArgumentException("slides would end at slide " +
                    (startIndex + slides.Count - 1) +
                    ", past the 10000 slide limit. Split the deck or start earlier.");
            var steps = new JArray();
            for (int i = 0; i < slides.Count; i++)
            {
                var slide = slides[i] as JObject;
                if (slide == null)
                    throw new ArgumentException("slides[" + i + "] must be an object {title, body, notes?}.");
                RequireKnownKeys(slide, "slides[" + i + "]",
                    "title", "body", "notes");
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
                // Invisible-only (ZWNJ/ZWSP/marks) is empty too: it
                // compiled an invisible title/notes step.
                if (!WordLane.HasVisibleText(title)) title = null;
                if (!WordLane.HasVisibleText(body)) body = null;
                if (!WordLane.HasVisibleText(notes)) notes = null;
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

        // Refuse over-budget content by count BEFORE compiling:
        // building every step first duplicated huge content in
        // memory and only then hit the budget at the end (deck
        // notes only add steps, so the slide count is a floor).
        // The budget is the compiled bound, not the 36-step
        // model-plan wall: fresh verified Word/PPT segments
        // pass 36 in one request, so refusing a 40-paragraph
        // document whole made that route unreachable.
        private static void RequireCountBudget(long minSteps,
            string what)
        {
            if (minSteps > PlanLimits.MaxCompiledPlanSteps)
                throw new ArgumentException(
                    "Compiled " + what + " needs at least " +
                    minSteps + " steps; compiled content holds at most " +
                    PlanLimits.MaxCompiledPlanSteps + ". Split the content into two requests " +
                    "(finish and verify the first part, then continue).");
        }

        /// <summary>Largest uniform submit segment (1..12 steps)
        /// whose serialized plan fits the model-plan char cap.
        /// Step count alone was not the only submit bound: 12
        /// slides with 9000-char bodies compile fine (body
        /// duplicated in args + exact check, ~216k chars) but
        /// submit_execution_plan refuses any segment over
        /// MaxModelPlanChars, so the playbook validator threw
        /// the whole compiled plan away although 3-step
        /// segments fit. Every consecutive chunk of the
        /// returned size fits; a single compiled step always
        /// fits (largest: 20000-char notes, not duplicated).</summary>
        public static int SegmentSteps(JArray steps)
        {
            if (steps == null || steps.Count == 0)
                return PlanLimits.MaxInitialModelSteps;
            var sizes = new int[steps.Count];
            for (int i = 0; i < steps.Count; i++)
                sizes[i] = steps[i].ToString(
                    Newtonsoft.Json.Formatting.None).Length + 1;
            for (int segment = PlanLimits.MaxInitialModelSteps;
                 segment > 1; segment--)
            {
                bool fits = true;
                for (int at = 0; fits && at < steps.Count;
                     at += segment)
                {
                    // {"steps":[...]} wrapper plus append flag.
                    long chars = 32;
                    for (int i = at; i < Math.Min(
                             at + segment, steps.Count); i++)
                        chars += sizes[i];
                    fits = chars <= PlanLimits.MaxModelPlanChars;
                }
                if (fits) return segment;
            }
            return 1;
        }

        private static void RequireStepBudget(JArray steps, string what)
        {
            if (steps.Count > PlanLimits.MaxCompiledPlanSteps)
                throw new ArgumentException(
                    "Compiled " + what + " needs " + steps.Count + " steps; compiled content holds at most " +
                    PlanLimits.MaxCompiledPlanSteps + ". Split the content into two requests " +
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

        // Same spoof set as WordLane.IsBidiSpoof (overrides/isolates
        // plus LRM/RLM/ALM/BOM/soft-hyphen): the narrower list here
        // compiled text WordParagraphWriter then rejected mid-plan,
        // leaving a half-built document.
        private static bool IsBidiOverride(char ch)
        {
            return WordLane.IsBidiSpoof(ch);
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

        // RequireKnownKeys accepts any case, so lookup must
        // too: {"Title":..} compiled as an empty slide.
        private static JToken Lookup(JObject obj, string key)
        {
            foreach (var prop in obj.Properties())
                if (string.Equals(prop.Name, key,
                        StringComparison.OrdinalIgnoreCase))
                    return prop.Value;
            return null;
        }

        private static string Text(JObject obj, string key, string field)
        {
            var token = Lookup(obj, key);
            if (token == null || token.Type != JTokenType.String)
                throw new ArgumentException(field + " must be text.");
            return (string)token;
        }

        private static string OptionalText(JObject obj, string key, string field, int maxChars)
        {
            var token = Lookup(obj, key);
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
        // steps cannot fail its guard at apply time: visible text
        // required (ZWNJ-only is not a paragraph), tab allowed,
        // bidi-spoof marks and unpaired surrogates refused.
        private static void ValidateParagraphText(string text, string field)
        {
            if (!WordLane.HasVisibleText(text) || text.Length > 4000 ||
                HasUnpairedSurrogate(text) ||
                text.Any(ch => (char.IsControl(ch) && ch != '\t') ||
                               IsBidiOverride(ch)))
                throw new ArgumentException(field +
                    " must be one nonempty paragraph of at most 4000 characters without control characters (split long text into more sections/paragraphs).");
        }
    }
}
