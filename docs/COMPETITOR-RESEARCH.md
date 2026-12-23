# OMNIX Competitor Research — Office AI Add-ins

**Date:** 2026-12-19
**Scope:** How existing Office AI add-ins are built and their UX, and which concrete patterns OMNIX (C#/WPF/VSTO, Word/Excel/PowerPoint, fa/en RTL UI) should adopt next.
**Method / honesty note:** Web research only; no hands-on installs were performed for this document. Vendor help pages and marketplace listings were preferred; where only secondary roundups/reviews exist (especially pane-layout micro-details, exact pricing, and internal architecture), that is stated explicitly. Pricing and feature sets in this market changed repeatedly during 2026 and several sources conflict — treat every price/date below as "as reported by the cited source," not as a guarantee. Internal implementation details (prompts, tool schemas, context-packing) are not publicly documented by any vendor reviewed; architecture claims are therefore limited to the public platform surface (Office.js web add-in vs. native/built-in vs. cell-function).

OMNIX baseline assumed for the gap analysis **as of 2026-12-19** (per coordinator brief, not re-verified here; superseded by the 323-capability state in §13): deterministic database engine with preview + confirmation, staged visible execution with Stop/speed control, self-verification after builds, 216 Office capabilities (92 Excel / 69 Word / 55 PowerPoint), fa/en RTL UI, anonymized learning shared via GitHub, multi-provider (including custom OpenAI-/Anthropic-/Gemini-compatible endpoints).

---

## 1. Architecture primer: Office.js web add-in vs. VSTO/COM native

This distinction explains almost every UX difference below.

- **Office Add-ins (Office.js)** consist of a manifest plus a hosted web application; Office loads the add-in's HTML/JavaScript in a sandboxed browser/webview control, and document access goes exclusively through the Office.js APIs grouped into requirement sets. They run cross-platform in Office on the web, Windows, Mac, and iPad, are centrally deployed by admins, and update by updating the hosted web app — no per-machine installer. Sources: [Microsoft Office Add-ins platform overview](https://github.com/OfficeDev/office-js-docs-pr/blob/main/docs/overview/office-add-ins.md), [VSTO vs Office Add-ins guide](https://www.progressiverobot.com/2026/09/13/vsto-add-ins-vs-microsoft-office-add-ins-key-differences/), [VSTO/COM migration analysis](https://www.mckennaconsultants.com/migrating-vsto-and-com-add-ins-to-the-office-web-add-ins-platform/).
- **VSTO/COM add-ins** are .NET assemblies loaded into the Office process on Windows desktop only, with full COM object-model access, full .NET/Win32/file-system access, custom task panes that can host WPF/WinForms and dock/float more freely, and offline capability — at the cost of per-PC installation (MSI/ClickOnce), registry/COM registration, Office restarts for updates, and no Mac/web/mobile reach. Sources: [VSTO vs Office Add-ins guide](https://www.progressiverobot.com/2026/09/13/vsto-add-ins-vs-microsoft-office-add-ins-key-differences/), [Wunder Word add-in type comparison](https://www.wunder-ip.com/docs/word), [VSTO/COM migration analysis](https://www.mckennaconsultants.com/migrating-vsto-and-com-add-ins-to-the-office-web-add-ins-platform/).
- Office.js is a deliberately bounded, curated API, not a mirror of COM; some capabilities are desktop-only or web-only requirement sets, and a web task pane renders in a fixed side panel rather than a freely dockable pane. Sources: [VSTO vs Office Add-ins guide](https://www.progressiverobot.com/2026/09/13/vsto-add-ins-vs-microsoft-office-add-ins-key-differences/), [VSTO/COM migration analysis](https://www.mckennaconsultants.com/migrating-vsto-and-com-add-ins-to-the-office-web-add-ins-platform/).

**Implication for OMNIX:** Every first-party competitor below except Copilot is an Office.js web add-in (inferred from Marketplace/AppSource distribution, web+Mac+Windows support, and manifest-based admin deployment — see each section). They therefore share a ceiling OMNIX does not have: no full COM, no local file system, no arbitrary native dialogs, fixed-width side pane, network required to load. OMNIX's VSTO/WPF stack can do things they structurally cannot (deep COM, local deterministic engines, offline templates/knowledge, rich native diff/review UI, precise selection/event hooks). The trade OMNIX pays is distribution friction (installer, Windows-only, older-Office support burden) — which is also its market: users on perpetual/older Office and offline/low-connectivity environments are exactly who the web add-ins cannot serve (e.g. Claude for Excel requires Microsoft 365 builds and does not support perpetual Excel 2016/2019, per [Claude for Excel safety/verify guide](https://docs.ianwashere.com/agentic-ai/spreadsheets/verify-and-stay-safe)).

---

## 2. Anthropic — Claude for Microsoft 365 (Excel, Word, PowerPoint, Outlook)

### Architecture
- A set of sidebar add-ins for Excel, PowerPoint, Word, and Outlook, installed as one "Claude for Microsoft 365" listing from Microsoft AppSource/Marketplace (Outlook has its own listing), deployable centrally by Microsoft 365 admins. Sources: [Claude for Office overview](https://www.weloveclaude.com/features/claude-for-office), [Claude for Word/PowerPoint update report](https://smarterthanus.ai/claude-for-word-redlines-powerpoint-parallel-slides/).
- Runs on Excel/Word/PowerPoint on the web, Windows (Microsoft 365, minimum builds apply, e.g. Excel build 16.0.13127.20296+), and Mac (minimum versions apply) — the classic Office.js footprint. Sources: [Anthropic: Use Claude for Excel](https://claude.com/docs/office-agents/excel), [Claude for Excel explainer](https://scalr.sg/blog/claude-excel/), [Claude for Word/PowerPoint update report](https://smarterthanus.ai/claude-for-word-redlines-powerpoint-parallel-slides/).
- Since March 2026 the add-ins can share conversation context across apps (one conversation reading an open workbook, deck, document, and Outlook thread), opt-in via Settings. Sources: [Claude for Excel history/summary](https://claude.vi.ki/claude-for-excel/history/3), [Claude for Office overview](https://www.weloveclaude.com/features/claude-for-office).

### Chat pane UX
- Sidebar chat next to the open file; the workbook/document/deck in front of you is the context — no paste-in step. Sources: [Claude for Excel explainer](https://scalr.sg/blog/claude-excel/), [Claude for Excel guide](https://flowveo.com/blog/claude-for-excel/).
- Per-app persistent **Instructions** in sidebar Settings (e.g. house formula style, number formats) that apply to every conversation in that app only — Excel instructions do not carry into Word. Sources: [Claude for Excel explainer](https://scalr.sg/blog/claude-excel/), [Claude for Office overview](https://www.weloveclaude.com/features/claude-for-office).
- Claude Skills enabled in the user's Claude settings apply inside Excel, invocable by typing `/` in the panel; files (e.g. PDFs) can be attached to the panel and read alongside the workbook. Source: [Claude for Excel guide](https://flowveo.com/blog/claude-for-excel/).
- Dictation via a microphone button in the chat input is desktop-only. Source: [Claude for Office overview](https://www.weloveclaude.com/features/claude-for-office).
- Long conversations are auto-compacted into new ones so the session does not run out of context. Source: [Claude for Excel history/summary](https://claude.vi.ki/claude-for-excel/history/3).
- *Thin info:* exact pane layout, message rendering, and scroll behavior are not documented in text sources found; do not assume specifics beyond "sidebar chat with settings/instructions."

### How edits are applied
- **Excel:** edits the workbook directly; edited cells are **highlighted** so changes are visible; Claude **warns before overwriting existing data** and asks for confirmation before risky operations. Sources: [Anthropic: Use Claude for Excel](https://claude.com/docs/office-agents/excel), [Claude for Excel history/summary](https://claude.vi.ki/claude-for-excel/history/3), [Spreadsheet AI comparison](https://aiadoption.org/ai-in-spreadsheets-compared/).
- **Answers carry cell-level citations** — clickable references that jump Excel to the exact cell. This is Claude's signature trust pattern. Sources: [Anthropic: Use Claude for Excel](https://claude.com/docs/office-agents/excel), [Claude for Excel explainer](https://scalr.sg/blog/claude-excel/).
- **Word:** a **tracked-changes mode** lands edits as native Word revisions; as of the 16 December 2026 update, edits are collected into **one reviewable list** with an expanded sidebar showing edits next to the chat, so each change can be **accepted or rejected individually** and questioned in chat. Claude also works through comment threads, editing anchored text and replying with what it changed and why, and answers with clickable section citations. Sources: [Claude for Word/PowerPoint update report](https://smarterthanus.ai/claude-for-word-redlines-powerpoint-parallel-slides/), [WindowsForum report](https://windowsforum.com/news/claude-for-microsoft-365-word-gets-edit-review-powerpoint-builds-slides-in-parallel.457273/), [Claude for Office overview](https://www.weloveclaude.com/features/claude-for-office).
- **PowerPoint:** reads slide master/layouts/fonts/colors and generates matching slides; charts are native editable PowerPoint charts, not pictures; as of December 2026 it builds several slides in parallel using the first as a style guide. Sources: [Claude for Office overview](https://www.weloveclaude.com/features/claude-for-office), [WindowsForum report](https://windowsforum.com/news/claude-for-microsoft-365-word-gets-edit-review-powerpoint-builds-slides-in-parallel.457273/).
- **Undo is weak:** add-in edits may not land in Excel's undo stack like typed edits; the recommended safety net is OneDrive/SharePoint version history and asking Claude for a change list before saving. Source: [Claude for Excel verify/undo guide](https://docs.ianwashere.com/agentic-ai/spreadsheets/verify-and-stay-safe). This is a genuine competitor gap OMNIX can beat (see §8).

### Context handling
- Reads the whole open workbook across every tab — values, formulas, sheet structure, named ranges — and follows formula chains across tabs. Sources: [Claude for Excel explainer](https://scalr.sg/blog/claude-excel/), [Claude for Excel safety analysis](https://findskill.ai/blog/is-claude-for-excel-safe/).
- Formula-safe editing: changing an assumption edits the input cell while preserving dependent formulas so downstream cells recalculate; it writes formulas rather than hard-coded numbers. Sources: [Anthropic: Use Claude for Excel](https://claude.com/docs/office-agents/excel), [Claude for Excel guide](https://flowveo.com/blog/claude-for-excel/).
- Native Excel operations by prompt: sort, filter, pivot-table edits, conditional formatting, data-validation dropdowns. Not supported: data tables, macros/VBA. Sources: [Anthropic: Use Claude for Excel](https://claude.com/docs/office-agents/excel), [Claude for Excel explainer](https://scalr.sg/blog/claude-excel/).
- External data via connectors (e.g. S&P Global, LSEG, Daloopa). Source: [Claude for Excel explainer](https://scalr.sg/blog/claude-excel/).

### Safety
- Anthropic explicitly warns: **only use with trusted spreadsheets** — external files can contain hidden prompt-injection instructions that manipulate the add-in into extracting data, modifying records, or destructive actions; risky operations (including outward-reaching functions such as `WEBSERVICE`/`IMAGE`) require user confirmation. Sources: [Anthropic: Use Claude for Excel](https://claude.com/docs/office-agents/excel), [Claude for Excel safety analysis](https://findskill.ai/blog/is-claude-for-excel-safe/).
- Not recommended for final client deliverables or audit-critical calculations without human review. Sources: [Claude for Excel guide](https://flowveo.com/blog/claude-for-excel/), [Claude for Excel safety analysis](https://findskill.ai/blog/is-claude-for-excel-safe/).
- Workbook inputs/outputs are deleted on Anthropic's side within 30 days; chat history is kept locally in the browser (IndexedDB) — and a Sep/Oct 2026 Microsoft 365 update reportedly caused some Windows users to lose chat history/skills. Sources: [Claude for Excel history/summary](https://claude.vi.ki/claude-for-excel/history/3), [Claude for Excel explainer](https://scalr.sg/blog/claude-excel/).

### Model lock-in / pricing
- Claude-only, paid plans only: Pro, Max, Team, Enterprise (not Free); cheapest entry reported as Claude Pro $20/month monthly or $17/month billed yearly. The add-in itself is free to install and consumes the plan's usage limits. Sources: [Claude for Excel explainer](https://scalr.sg/blog/claude-excel/), [Claude for Word/PowerPoint update report](https://smarterthanus.ai/claude-for-word-redlines-powerpoint-parallel-slides/), [Best AI Excel tools 2026](https://tekzonic.com/best-ai-tools-for-excel-and-spreadsheets-2026/).

---

## 3. OpenAI — ChatGPT for Excel, Word, and PowerPoint (official)

### Architecture
- One official Microsoft add-in covering Excel, Word, and PowerPoint (plus a separate Google Sheets add-in), installed from Microsoft Marketplace / Home → Add-ins, signed in with the ChatGPT account; admins can deploy the manifest via the Microsoft 365 admin center. Sources: [ChatGPT Marketplace listing](https://marketplace.microsoft.com/en-us/product/WA200010215), [OpenAI Help: ChatGPT for Word](https://help.openai.com/en/articles/20001526-chatgpt-for-word?silentLogin=done), [ChatGPT in Office explainer](https://pandromeda.com/ai/chatgpt-in-microsoft-word-excel-and-powerpoint-what-to-know).
- Rollout reported as: Excel + Google Sheets GA 5 May 2026, PowerPoint GA 6 July 2026, Word 17 September 2026. Sources: [ChatGPT in Office explainer](https://pandromeda.com/ai/chatgpt-in-microsoft-word-excel-and-powerpoint-what-to-know), [ChatGPT in Office summary](https://chatgpt.vi.ki/chatgpt-in-office/history/3).
- Codex in the ChatGPT desktop app can also drive an open Excel workbook through the add-in (Excel-only). Source: [OpenAI Help: ChatGPT for Excel and Google Sheets](https://help.openai.com/en/articles/20001063-chatgpt-for-excel-and-google-sheets).

### Chat pane UX
- ChatGPT sidebar beside the document/spreadsheet/presentation; builds, edits, and explains the open file in place. Source: [ChatGPT Marketplace listing](https://marketplace.microsoft.com/en-us/product/WA200010215).
- An upgraded add-in (rolling out late 2026) adds shared chat history with ChatGPT, memory, plugins, and templates in Word/Excel; the previous "Classic" add-in lacks these, and spreadsheet chats historically did not sync with ChatGPT history or use memory. Sources: [OpenAI Help: ChatGPT for Word](https://help.openai.com/en/articles/20001526-chatgpt-for-word?silentLogin=done), [OpenAI Help: ChatGPT for Excel and Google Sheets](https://help.openai.com/en/articles/20001063-chatgpt-for-excel-and-google-sheets).
- Skills and connected apps are supported in the spreadsheet add-ins. Source: [OpenAI Help: ChatGPT for Excel and Google Sheets](https://help.openai.com/en/articles/20001063-chatgpt-for-excel-and-google-sheets).
- *Thin info:* quick-action chips, input-area details, and message rendering are not described in the text sources found.

### How edits are applied
- **Permission-before-write is the headline pattern:** ChatGPT asks permission before changing a workbook, so the user can review each step; secondary guides describe previewing affected cells/formulas and approving or rejecting, with undo of edits. Sources: [Spreadsheet AI comparison](https://aiadoption.org/ai-in-spreadsheets-compared/), [ChatGPT in Excel guide (UD Hong Kong)](https://www.ud.hk/en-US/resources/ai/2026-05-29-chatgpt-spreadsheets), [ChatGPT Excel guide](https://codedtrip.com/en/blog/chatgpt-in-excel-ends-manual-formulas).
- Answers link to the specific cells referenced/changed (cell citations), similar to Claude. Sources: [ChatGPT Excel guide](https://codedtrip.com/en/blog/chatgpt-in-excel-ends-manual-formulas), [ChatGPT for Excel complete guide](https://pasqualepillitteri.it/en/news/1963/chatgpt-for-excel-google-sheets-complete-guide-2026).
- OpenAI's own guidance: review formulas, citations, and changed cells before relying on output; duplicate important files first so you can revert. Source: [OpenAI Help: ChatGPT for Excel and Google Sheets](https://help.openai.com/en/articles/20001063-chatgpt-for-excel-and-google-sheets).
- Word: draft from notes, summarize, revise selected text, adjust headings/formatting from the sidebar. Source: [ChatGPT in Office explainer](https://pandromeda.com/ai/chatgpt-in-microsoft-word-excel-and-powerpoint-what-to-know).

### Context handling
- Reads workbook structure — multi-tab workbooks, formulas, references, assumptions — and preserves existing formulas/formatting when editing; builds trackers/models, fixes formulas, cleans data, runs scenarios/sensitivity tables. Sources: [OpenAI Help: ChatGPT for Excel and Google Sheets](https://help.openai.com/en/articles/20001063-chatgpt-for-excel-and-google-sheets), [Spreadsheet AI comparison](https://aiadoption.org/ai-in-spreadsheets-compared/).
- Limitations reported: VBA/macros not fully supported; complex formatting/tables/charts may need manual fixes; Word add-in cannot reference other files on the computer (paste text into the prompt). Sources: [OpenAI Help: ChatGPT for Excel and Google Sheets](https://help.openai.com/en/articles/20001063-chatgpt-for-excel-and-google-sheets), [ChatGPT Office guide](https://universaldigitalassistant.com/guides/chatgpt-for-excel-word-powerpoint/).

### Safety
- Explicit consent before writes (above) is the main guardrail; OpenAI states ChatGPT is not a financial/legal/tax advisor and outputs may be incomplete or incorrect. Sources: [OpenAI Help: ChatGPT for Excel and Google Sheets](https://help.openai.com/en/articles/20001063-chatgpt-for-excel-and-google-sheets), [ChatGPT Office guide](https://universaldigitalassistant.com/guides/chatgpt-for-excel-word-powerpoint/).
- *Thin info:* no equally prominent prompt-injection warning for untrusted workbooks was found in OpenAI's help text retrieved, unlike Anthropic's — do not read that as absence of risk.

### Model lock-in / pricing
- OpenAI-only, but the broadest access: available on **all plans including Free** (limited use on Free/Go; Plus/Pro draw on a shared agentic allowance with Codex/Work, then credits). Sources: [ChatGPT Marketplace listing](https://marketplace.microsoft.com/en-us/product/WA200010215), [ChatGPT in Office summary](https://chatgpt.vi.ki/chatgpt-in-office/history/3), [Best AI Excel tools 2026](https://tekzonic.com/best-ai-tools-for-excel-and-spreadsheets-2026/).
- Reported credit costs after included usage: roughly 5–20 credits per Excel prompt and 10–50 per PowerPoint prompt depending on file size; Word uses token-based pricing at API rates for the model used. Sources: [ChatGPT in Office summary](https://chatgpt.vi.ki/chatgpt-in-office/history/3), [OpenAI Help: ChatGPT for Word](https://help.openai.com/en/articles/20001526-chatgpt-for-word?silentLogin=done).

---

## 4. Microsoft — Copilot in Excel, Word, PowerPoint

### Architecture
- Built into Microsoft 365 apps (not a third-party add-in): opened via a floating Dynamic Action Button in the document corner (or ribbon/shortcuts such as Alt+C on Windows), opening a right-hand chat pane. Sources: [Copilot in Word guide](https://strokes.ink/guides/how-to-use-copilot-in-word), [Microsoft Learn: Copilot in Word](https://learn.microsoft.com/en-us/training/modules/draft-impactful-documents-using-ai/2-get-started-word-copilot).
- **Agent Mode** (preview Sep 2025 on web; GA and default 22 April 2026) made Copilot edit the open file directly rather than only suggesting; current Excel support pages describe three modes — **Edit** (default, direct edits), **Plan** (plan first, approve before edits), **Chat** (answers only, no changes). Sources: [Copilot Excel Agent/Edit Mode analysis](https://eyalmarcus.com/copilot-excel-agent-mode/), [Office Watch: Copilot Agent Mode](https://office-watch.com/2026/copilot-agent-mode-word-excel-powerpoint/), [Braintree: Copilot Agent Mode rollout](https://www.braintree.co.za/microsoft-365-copilot-agent-mode-rollout).
- Separate Word/Excel/PowerPoint agents also exist inside the Copilot Chat app (invocable via sidebar or `@Word`/`@Excel`/`@PowerPoint`), generating files that save to OneDrive — a different surface from the in-app pane. Sources: [Copilot Excel Agent/Edit Mode analysis](https://eyalmarcus.com/copilot-excel-agent-mode/), [Copilot Chat changes report](https://windows.gadgethacks.com/news/microsoft-copilot-chat-for-word-excel-and-powerpoint-key-changes/).
- Model choice inside Copilot in Excel reportedly includes Anthropic Claude and OpenAI GPT models or Auto, for the active session only. Source: [Copilot Excel Agent/Edit Mode analysis](https://eyalmarcus.com/copilot-excel-agent-mode/).

### Chat pane UX
- Pane opens with suggested actions/prompts; blank Word documents show example prompts plus a "What do you want Copilot to draft?" entry box; `/` in the prompt box references files/emails/meetings (up to 20 items from OneDrive/SharePoint). Sources: [Copilot in Word guide](https://strokes.ink/guides/how-to-use-copilot-in-word), [Microsoft Learn: Copilot in Word](https://learn.microsoft.com/en-us/training/modules/draft-impactful-documents-using-ai/2-get-started-word-copilot), [Computerworld Copilot writing guide](https://www.computerworld.com/article/3479705/how-to-use-microsoft-copilot-for-writing-in-microsoft-365-word-outlook-onenote.html).
- **Selection-aware entry points:** selecting text surfaces a small Copilot toolbar beside it with rewrite presets (tone, shorten, bullets, table); in Excel you select a range/table for Copilot to work on. Sources: [Copilot in Word guide](https://strokes.ink/guides/how-to-use-copilot-in-word), [Microsoft Learn: Copilot in Word](https://learn.microsoft.com/en-us/training/modules/draft-impactful-documents-using-ai/2-get-started-word-copilot).
- **Visible step tracking:** during Agent/Edit Mode a sidebar checklist shows each step completing in real time, like a to-do list being checked off. Sources: [Office Watch: Copilot Agent Mode](https://office-watch.com/2026/copilot-agent-mode-word-excel-powerpoint/), [Copilot Chat changes report](https://windows.gadgethacks.com/news/microsoft-copilot-chat-for-word-excel-and-powerpoint-key-changes/).
- Prompt library ("Prompt Lab" / prompt book) organized by role/function/industry, shareable with colleagues. Sources: [Microsoft Learn: Copilot in Word](https://learn.microsoft.com/en-us/training/modules/draft-impactful-documents-using-ai/2-get-started-word-copilot).

### How edits are applied
- Two generations coexist and sources warn not to mix their acceptance steps: (a) on-canvas drafting with **Keep it / Regenerate / Discard / Refine** toolbar under the generated draft, and rewrite finishing via **Replace / Insert below / Regenerate**; (b) Edit/Agent Mode that changes the document directly while you watch, with keep-or-undo controls afterward, a Stop button, and Plan mode as the confirm-first alternative. Sources: [Microsoft Learn: Copilot in Word](https://learn.microsoft.com/en-us/training/modules/draft-impactful-documents-using-ai/2-get-started-word-copilot), [Copilot in Word guide](https://strokes.ink/guides/how-to-use-copilot-in-word), [Spreadsheet AI comparison](https://aiadoption.org/ai-in-spreadsheets-compared/), [Computerworld Copilot writing guide](https://www.computerworld.com/article/3479705/how-to-use-microsoft-copilot-for-writing-in-microsoft-365-word-outlook-onenote.html).
- Excel edits use Excel's own features (formulas computed on-grid rather than hard-coded values, tables, PivotTables, charts, whole new sheets) so results stay editable. Sources: [Copilot Excel Agent/Edit Mode analysis](https://eyalmarcus.com/copilot-excel-agent-mode/), [Office Watch: Copilot Agent Mode](https://office-watch.com/2026/copilot-agent-mode-word-excel-powerpoint/).
- Word agent works with native styles; PowerPoint agent respects template fonts/colors/layouts. Source: [Office Watch: Copilot Agent Mode](https://office-watch.com/2026/copilot-agent-mode-word-excel-powerpoint/).
- Transparency gap acknowledged in reporting: Microsoft is "working on deeper transparency" to show why each change was made; it is not there yet. Source: [Office Watch: Copilot Agent Mode](https://office-watch.com/2026/copilot-agent-mode-word-excel-powerpoint/). No per-change accept/reject diff in Excel was found in sources — review is whole-task keep/undo.

### Context handling
- Grounding in Microsoft 365 content the user can already access (files, emails, meetings, chats) via Work IQ / referenced content; agents can only see what the running user can see. Sources: [Microsoft Learn: Copilot in Word](https://learn.microsoft.com/en-us/training/modules/draft-impactful-documents-using-ai/2-get-started-word-copilot), [Braintree: Copilot Agent Mode rollout](https://www.braintree.co.za/microsoft-365-copilot-agent-mode-rollout).
- Excel constraints reported: file should be saved as .xlsx/.xlsb/.xlsm, calculation must be Automatic for editing, local-file support arrived later than cloud files. Source: [Copilot Excel Agent/Edit Mode analysis](https://eyalmarcus.com/copilot-excel-agent-mode/).
- Formula explanation for inherited spreadsheets is a highlighted capability. Source: [Braintree: Copilot Agent Mode rollout](https://www.braintree.co.za/microsoft-365-copilot-agent-mode-rollout).

### Safety
- Mode separation (Chat = no edits, Plan = approve first, Edit = direct) is the primary control; Stop button and undo/prior versions to revert. Source: [Spreadsheet AI comparison](https://aiadoption.org/ai-in-spreadsheets-compared/).
- *Thin info:* prompt-injection-specific guidance for Copilot in Excel was not retrieved for this document.

### Model lock-in / pricing
- Microsoft-ecosystem lock-in: requires qualifying Microsoft 365 licensing; business Copilot add-on widely reported at $30/user/month, with cheaper bundled routes (e.g. Business Standard with Copilot, Microsoft 365 Personal/Family/Premium including agents). Sources conflict by segment/region — verify before quoting. Sources: [Braintree: Copilot Agent Mode rollout](https://www.braintree.co.za/microsoft-365-copilot-agent-mode-rollout), [Best AI spreadsheet agents 2026](https://agentpedia.codes/blog/best-ai-spreadsheet-excel-agents-2026), [Best AI Excel tools 2026](https://tekzonic.com/best-ai-tools-for-excel-and-spreadsheets-2026/).

---

## 5. Talarian — GPT for Excel / GPT for Word (now "Autosheet")

### Architecture
- Third-party Office add-in from Talarian (not affiliated with OpenAI), sold via Microsoft Marketplace; also GPT for Sheets/Docs on Google Workspace. Renamed/rebranded toward "Autosheet" during 2026; GPT for Word remains inside the add-in. Sources: [GPT for Excel Word – Autosheet Marketplace listing](https://marketplace.microsoft.com/en-us/product/WA200005502), [Best AI Excel tools 2026](https://tekzonic.com/best-ai-tools-for-excel-and-spreadsheets-2026/).
- Two interaction surfaces: a conversational **sidebar agent** plus **native cell functions** (`=GPT()`, `=GPT_TRANSLATE()`, `=GPT_CLASSIFY()`, `=GPT_EXTRACT()`, `=GPT_VISION()`, `=GPT_FILL()` few-shot pattern fill, etc.). Sources: [GPT for Excel Word Marketplace listing (older)](https://marketplace.microsoft.com/en-us/product/office/wa200005502?tab=overview), [GPT for Work review](https://toolsrankai.com/tools/gpt-for-work).

### Chat pane UX / workflow
- Agent sidebar for formulas, formatting, cleanup, pivots, charts, lookups across worksheets; bulk tools apply one prompt template row-by-row across very large ranges (vendor claims up to ~1,000 answers/minute peak and up to 1M rows in Excel). Sources: [GPT for Excel Word – Autosheet Marketplace listing](https://marketplace.microsoft.com/en-us/product/WA200005502), [GPT for Work review](https://toolsrankai.com/tools/gpt-for-work).
- *Thin info:* pane layout/message rendering details not documented in sources retrieved. The differentiator is throughput, not pane polish.

### How edits are applied
- Cell-function results land as formula results you drag down a column; agent edits apply to the sheet. No preview-diff / per-change accept-reject pattern was found in sources — *thin info, treat as absent until verified.*
- Autosheet MCP/API lets external AI clients (e.g. Claude/ChatGPT) drive sheets. Source: [GPT for Work review](https://toolsrankai.com/tools/gpt-for-work).

### Context / safety / models / pricing
- **Multi-provider, anti-lock-in positioning:** models from OpenAI, Anthropic, Google, Perplexity, Grok, Azure, self-hosted open-source, or custom endpoints; bring-your-own API key supported. Sources: [GPT for Excel Word – Autosheet Marketplace listing](https://marketplace.microsoft.com/en-us/product/WA200005502), [GPT for Work review](https://toolsrankai.com/tools/gpt-for-work).
- Enterprise claims: ZDR, SSO, BYOK, ISO 27001, GDPR; team spend/admin controls. Source: [GPT for Excel Word – Autosheet Marketplace listing](https://marketplace.microsoft.com/en-us/product/WA200005502).
- Pricing reported: free install with trial credits, Standard $25/month individual (includes $25 usage), Business $45/seat/month. Older pay-as-you-go credit-pack pricing ($29+) also appears in reviews — sources conflict across the rebrand; verify. Sources: [GPT for Excel Word – Autosheet Marketplace listing](https://marketplace.microsoft.com/en-us/product/WA200005502), [GPT for Work review](https://toolsrankai.com/tools/gpt-for-work).

---

## 6. Numerous.ai

### Architecture / UX
- Add-on/add-in for Google Sheets and Excel whose core surface is **AI as spreadsheet functions**: `=AI()` (prompt + cell references, drag down a column), `=WRITE()` for content generation, `=INFER()` learns a pattern from a few hand-filled example rows and completes the column. A sidebar holds fill-in-the-blank templates (extract, reformat, classify, sentiment, translate) plus plain-English formula generation and an Explain-formula tool. Sources: [Numerous.ai review 2026](https://testedintelligence.com/numerous-ai-review-2026/), [Numerous.ai review/features](https://aitoprating.com/tools/numerous/).
- Excel add-in reported to run in Excel 2016+ on Windows/Mac and Excel on the web. Source: [Numerous.ai review/features](https://aitoprating.com/tools/numerous/). (Note: broader old-Office support than the first-party add-ins — relevant to OMNIX positioning.)
- Results are cached so re-running the same input does not consume allowance twice. Source: [Numerous.ai review 2026](https://testedintelligence.com/numerous-ai-review-2026/).

### Edits / context / safety
- Edits are formula results in cells — inherently visible, copyable, and deletable; no agent editing your workbook structure, no diff/accept-reject needed. No workbook-structure reading beyond referenced cells was found. *Thin info on safety/prompt-injection handling.*

### Models / pricing
- ChatGPT-powered, no API key needed; character-metered plans: Personal $8/month billed yearly (1M characters), Pro $24/month billed yearly (5M, share with up to 3), Enterprise $8/user/month billed yearly; 60 free tokens to start; monthly billing roughly double. Sources: [Numerous.ai review 2026](https://testedintelligence.com/numerous-ai-review-2026/), [Numerous.ai features/pricing](https://debuly.com/tools/numerous-ai).

---

## 7. Formula Bot (now "Better Analyst") and other notables

### Formula Bot → Better Analyst
- Started as text-to-formula generation; by late 2026 rebranded to Better Analyst, an AI data-analysis **workspace** (upload/connect data, chat analysis, charts, dashboards, scheduled reports) rather than primarily an in-Excel agent, though Excel/Sheets add-ons existed. It shows the SQL/Python/R behind answers for verification. Sources: [Formula Bot review 2026](https://www.exploreai.directory/tools/formula-bot), [Formula Bot review/pricing](https://toolchase.com/tool/formula-bot/), [Formula Bot features](http://beingaiready.com/tools/spreadsheet-tools/formula-bot).
- Formula generator + formula explainer, VBA/SQL/regex generation, PDF-to-Excel extraction, connectors to databases/warehouses/cloud drives. Sources: [Formula Bot review 2026](https://www.exploreai.directory/tools/formula-bot), [Formula Bot features](http://beingaiready.com/tools/spreadsheet-tools/formula-bot).
- Pricing reported: Free (10 messages / 25 AI Actions monthly), Starter $20/month ($14 annual), Max $40/seat/month, Business $80/seat/month; older $18/$29 tiers also appear — verify. Sources: [Formula Bot review 2026](https://www.exploreai.directory/tools/formula-bot), [Formula Bot review/pricing](https://toolchase.com/tool/formula-bot/).
- Data not used for training per vendor docs; free-plan chats/files deleted after 60 days inactivity. Source: [Formula Bot features](http://beingaiready.com/tools/spreadsheet-tools/formula-bot).
- **Lesson for OMNIX:** "show the code/logic behind the answer" is its trust pattern — the analogue for OMNIX is showing the deterministic plan/formulas/verification, which OMNIX already leans into.

### Other notables (brief; thin info, roundup-sourced)
- **Google Gemini in Sheets:** native side panel + `=AI()` function, suggest-then-Insert/Apply preview cards, undo until further changes; bundled with Workspace plans (Business Standard reported $14/user/month annual). Sources: [Spreadsheet AI comparison](https://aiadoption.org/ai-in-spreadsheets-compared/), [Best AI Excel tools 2026](https://tekzonic.com/best-ai-tools-for-excel-and-spreadsheets-2026/).
- **Microsoft `=COPILOT()` function** (preview): AI callable from inside an Excel formula — the cell-function pattern arriving in first-party Excel. Source: [Best AI Excel tools 2026](https://tekzonic.com/best-ai-tools-for-excel-and-spreadsheets-2026/).
- **SheetAI:** Google Sheets `=SHEETAI()` family; free forever with your own API key (OpenAI/Claude/Gemini/Grok), hosted tier reported ~$12/month. Source: [Best AI Excel tools 2026](https://tekzonic.com/best-ai-tools-for-excel-and-spreadsheets-2026/).
- **Coefficient:** AI plus live CRM/warehouse connectors inside Sheets/Excel; free tier, Starter reported $49/month. Source: [Best AI tools for Excel 2026 (Rework)](https://resources.rework.com/tools/ai-tools/best-ai-tools-for-excel-2026).
- **Rows:** AI-native spreadsheet (not an add-in); reported shut down 31 May 2026 after Superhuman acquisition — a cautionary tale about standalone-grid strategies vs. living inside Excel. Source: [Best AI tools for Excel 2026 (Rework)](https://resources.rework.com/tools/ai-tools/best-ai-tools-for-excel-2026).
- **Arcwise / Julius / Shortcut / GPTExcel:** sidebar formula help, upload-based analysis, and budget formula/script generation respectively; details thin and mostly Sheets- or web-based. Sources: [Best AI spreadsheet tools 2026](https://softpicker.com/best-ai-spreadsheet-tools/), [Best AI spreadsheet agents 2026](https://agentpedia.codes/blog/best-ai-spreadsheet-excel-agents-2026).

---

## 8. Comparison table

| Product | Platform | Edit model | Citations | Per-change accept/reject | Undo | Selection-aware | Models | Entry price (reported) |
|---|---|---|---|---|---|---|---|---|
| Claude for M365 | Office.js add-in, web/Win/Mac | Direct edit; highlight changed cells; warn on overwrite; confirm risky ops | **Cell-level, clickable**; Word section citations | **Word: yes** (tracked changes list); Excel: no | Weak (version history) | Word passage selection; Excel whole-workbook | Claude only | Pro $20/mo |
| ChatGPT for Office | Office.js add-in, web/Win/Mac | **Permission before write**, review each step | Cell links reported | Bulk/cell-by-cell reported (secondary) | One-click undo reported | Word selected-text revise | OpenAI only | **Free tier** |
| Copilot (Agent/Edit Mode) | Built into M365 | Direct edit (Edit), approve-plan (Plan), answers (Chat); step checklist | Web/Work citations in Word reported; Excel cell citations not found | No (whole-task keep/undo) | Undo / prior versions, Stop | **Strong**: selection toolbar, range/table, `/` references | GPT + Claude choice reported | M365 license + add-on/bundle |
| GPT for Excel (Autosheet) | Office add-in + cell functions | Agent edits + `=GPT()` bulk row processing | Web-research sources in bulk mode | Not found | Not found | Range-based bulk | **Multi-provider + BYOK** | $25/mo |
| Numerous.ai | Sheets/Excel add-in + functions | `=AI()`/`=INFER()` formula results | n/a | n/a (formulas) | Delete formula | Cell references | ChatGPT, no key | $8/mo annual |
| Formula Bot / Better Analyst | Web workspace + add-ons | Generated formulas/analysis, code shown | Code transparency | n/a | n/a | Upload-based | Multi (via partners) | Free; $20/mo |
| Gemini in Sheets | Built into Sheets | Suggest → Insert/Apply preview card | Not assessed | Per-suggestion Apply | Undo until next change | Range-aware | Gemini only | Workspace bundle |
| **OMNIX (baseline)** | **VSTO/WPF native, Windows, older Office** | **Deterministic engine, preview + confirm, staged visible execution, Stop/speed, self-verify** | *Gap — see §9* | *Gap in general chat edits* | *Can exceed all: native snapshots* | *Gap — see §9* | **Multi-provider + custom endpoints** | User's own keys |

Sources for competitor cells are in §§2–7; OMNIX row is the coordinator-provided baseline.

---

## 9. Patterns OMNIX should adopt — ranked by impact × feasibility for VSTO/WPF

OMNIX already beats competitors on: deterministic database building with preview/confirmation (vs. probabilistic direct editing), staged visible execution with Stop/speed, self-verification, multi-provider/custom-endpoint freedom (only Talarian/SheetAI match this), older-Office/offline reach, and fa/RTL. The gaps below are where competitors' UX trust patterns are ahead. Ranking weighs user-trust impact first, then implementation cost inside a WPF pane + COM.

### P1. Preview-diff before apply, for *every* edit type — not only database builds
- **Who does it:** ChatGPT asks permission before changing a workbook with reviewable proposed cells/formulas ([Spreadsheet AI comparison](https://aiadoption.org/ai-in-spreadsheets-compared/), [UD Hong Kong guide](https://www.ud.hk/en-US/resources/ai/2026-05-29-chatgpt-spreadsheets)); Copilot Plan mode shows the plan before editing ([Copilot Excel analysis](https://eyalmarcus.com/copilot-excel-agent-mode/)); Gemini shows Insert/Apply preview cards ([Spreadsheet AI comparison](https://aiadoption.org/ai-in-spreadsheets-compared/)); Claude warns on overwrite and confirms risky ops ([Anthropic docs](https://claude.com/docs/office-agents/excel)).
- **OMNIX version (better):** generalize the database engine's preview into a universal **Change Set** object: every proposed mutation (cell writes, formula writes, formatting, Word paragraph edits, slide edits) renders as a diff list — location, before → after, reason — with Apply all / Apply selected / Cancel. Because OMNIX is native, the diff can be *exact* (computed from COM reads, not model claims) and can show downstream formula impact ("these 14 cells will recalculate; total changes X → Y") by evaluating before/after — something no Office.js competitor demonstrably does.
- **Feasibility:** High. The preview/confirm machinery exists for databases; the work is routing general chat edits through the same gate and building the WPF diff list (virtualized, RTL-aware).

### P2. Cell/range/section citations in every answer — clickable, native navigation
- **Who does it:** Claude's signature: cell-level citations you click to jump to the cell; Word section citations ([Anthropic docs](https://claude.com/docs/office-agents/excel), [Claude for Office](https://www.weloveclaude.com/features/claude-for-office)). ChatGPT links answers to referenced/changed cells ([ChatGPT Excel guide](https://codedtrip.com/en/blog/chatgpt-in-excel-ends-manual-formulas)).
- **OMNIX version (better):** require the model/tool layer to emit structured references (`Sheet!B12`, `Word ¶14`, `Slide 3 / shape`), render them as chips in the chat, click → COM-select and flash-highlight the target (Excel `Range.Select` + temporary fill/border; Word range select + scroll; PowerPoint shape select). Also cite *inputs* for computed answers ("total = SUM of B2:B40, cited") and flag uncited numeric claims. In fa UI, chips must render LTR references correctly inside RTL text (bidi isolation).
- **Feasibility:** High-medium. Navigation is trivial via COM; the real work is prompt/tool-schema discipline so references are structured data, not parsed prose — and verifying each cited cell actually contains the claimed value before rendering (self-verification applied to citations; competitors cannot easily do this).

### P3. Accept/reject per change + a real undo journal (beat everyone)
- **Who does it:** Claude for Word collects tracked changes into one accept/reject list beside the chat ([WindowsForum](https://windowsforum.com/news/claude-for-microsoft-365-word-gets-edit-review-powerpoint-builds-slides-in-parallel.457273/)); Copilot only offers whole-task keep/undo ([Microsoft Learn](https://learn.microsoft.com/en-us/training/modules/draft-impactful-documents-using-ai/2-get-started-word-copilot)); Claude Excel undo is weak and relies on version history ([verify/undo guide](https://docs.ianwashere.com/agentic-ai/spreadsheets/verify-and-stay-safe)).
- **OMNIX version (better):** (a) Word: apply AI edits as native tracked changes (COM `TrackRevisions`) with an OMNIX review list mirroring Claude's, plus accept-all/reject-all; (b) Excel/PowerPoint: per-change checkboxes in the Change Set (P1) *and* a persistent **undo journal**: snapshot before-values/formulas/formatting of every touched range/shape to disk before applying, enabling one-click revert of a whole task or a single change even after save/close — strictly stronger than any competitor's undo story.
- **Feasibility:** Medium. Word revisions via COM are well-trodden; Excel snapshot/restore is straightforward for values/formulas, harder for full formatting/objects — scope v1 to values+formulas+number formats, expand later.

### P4. Selection-aware quick actions + context chip in the input area
- **Who does it:** Copilot's selection toolbar with rewrite presets and Replace/Insert-below/Regenerate ([Copilot in Word guide](https://strokes.ink/guides/how-to-use-copilot-in-word)); Copilot pane suggested actions and `/` content references ([Microsoft Learn](https://learn.microsoft.com/en-us/training/modules/draft-impactful-documents-using-ai/2-get-started-word-copilot)); Claude Word passage-selection editing preserving styles ([Claude for Office](https://www.weloveclaude.com/features/claude-for-office)).
- **OMNIX version:** a persistent **context chip** above the input showing exactly what OMNIX sees ("Excel: Sheet1!A1:F40, 6 cols, table detected" / "Word: 3 paragraphs selected") with one-click expand/clear — competitors imply context, OMNIX can *show* it, which builds trust and debuggability. Above it, 3–5 **selection-aware quick actions** that change with selection type: formula cell → Explain formula / Trace precedents / Fix error; data range → Build database / Clean / Summarize / Chart; Word selection → Rewrite / Shorten / Translate fa↔en / Make table; slide → Redesign / Speaker notes. Ribbon right-click/context-menu entry points via COM are possible where Office.js panes cannot go.
- **Feasibility:** High. Selection events via COM interop; actions are prompt templates over existing capabilities. Keep chips short, large, bold per user's UI requirements; fa/en labels.

### P5. Formula explanation & error tracing as a first-class, deterministic feature
- **Who does it:** Claude explains models, traces assumptions, debugs `#REF!`/`#DIV/0!` to source with citations ([Anthropic docs](https://claude.com/docs/office-agents/excel), [Claude explainer](https://scalr.sg/blog/claude-excel/)); Copilot explains existing formulas/models ([Braintree](https://www.braintree.co.za/microsoft-365-copilot-agent-mode-rollout)); Numerous and Formula Bot offer explain-formula tools ([Numerous review](https://aitoprating.com/tools/numerous/), [Formula Bot review](https://toolchase.com/tool/formula-bot/)).
- **OMNIX version (better):** parse the formula deterministically (precedents tree via COM `Precedents` + own parser), render a step-by-step evaluation with live values at each node and citations (P2), in fa or en — the model only narrates a verified computation tree, so explanations cannot hallucinate values. Error tracing walks precedents to the originating error cell.
- **Feasibility:** Medium. Formula parsing is the cost; a structured formula-knowledge base (already a user requirement) doubles as the explainer's content.

### P6. Mode switch: Ask / Plan / Edit (explicit permission levels)
- **Who does it:** Copilot Edit/Plan/Chat modes ([Copilot Excel analysis](https://eyalmarcus.com/copilot-excel-agent-mode/)); ChatGPT permission-before-write ([Spreadsheet AI comparison](https://aiadoption.org/ai-in-spreadsheets-compared/)).
- **OMNIX version:** a segmented control in the pane header — **Ask** (read-only, citations), **Plan** (Change Set preview, nothing applied until approved; default), **Edit** (apply with journal + highlight, for trusted repeat work). Default to Plan; remember per-document. This makes OMNIX's safety posture legible in one glance and matches the mental model Copilot is training users into.
- **Feasibility:** High once P1 exists; mostly UI + gating.

### P7. Highlight-and-review after apply (changed-cell highlighting + change list)
- **Who does it:** Claude highlights edited cells ([Claude history/summary](https://claude.vi.ki/claude-for-excel/history/3)); guidance is to ask for a grouped-by-tab change list before saving ([verify/undo guide](https://docs.ianwashere.com/agentic-ai/spreadsheets/verify-and-stay-safe)).
- **OMNIX version:** after applying, temporarily highlight touched ranges (non-destructive overlay via conditional formatting or a toggleable fill that restores originals), keep a persistent **Changes** tab listing every task's change set with jump-to, revert (P3), and export. Auto-generated, exact — not "ask the model what it did."
- **Feasibility:** High-medium. Careful with not clobbering user formatting; overlay approach must be tested.

### P8. Cell-function surface (`=OMNIX(...)`) + bulk row processing — selectively
- **Who does it:** Talarian `=GPT()` family and bulk row-by-row at scale ([Marketplace listing](https://marketplace.microsoft.com/en-us/product/WA200005502)); Numerous `=AI()`/`=INFER()` ([Numerous review](https://testedintelligence.com/numerous-ai-review-2026/)); Gemini `=AI()` and Microsoft `=COPILOT()` preview ([Best AI Excel tools](https://tekzonic.com/best-ai-tools-for-excel-and-spreadsheets-2026/)).
- **OMNIX version:** a small set of UDFs via COM add-in automation (`=OMNIX.AI(prompt, cell)`, `=OMNIX.TRANSLATE`, `=OMNIX.CLASSIFY`) with caching (Numerous-style, so recalculation doesn't re-bill), plus a bulk-apply wizard with preview of first N rows, cost estimate, and Stop — reusing staged execution. **Caution:** volatile UDFs that call LLMs on every recalc are a known footgun; cache by input hash and require explicit refresh. Ranked lower because database/agent work is OMNIX's core, but this is the pattern Afghan office users doing translation/classification columns will ask for.
- **Feasibility:** Medium (Excel UDF registration via COM automation add-in; threading/recursion care needed).

### P9. Persistent per-app instructions + prompt gallery (localized)
- **Who does it:** Claude per-app Instructions in Settings ([Claude for Office](https://www.weloveclaude.com/features/claude-for-office)); Copilot Prompt Lab by role/function ([Microsoft Learn](https://learn.microsoft.com/en-us/training/modules/draft-impactful-documents-using-ai/2-get-started-word-copilot)); Claude Skills via `/` ([Claude guide](https://flowveo.com/blog/claude-for-excel/)).
- **OMNIX version:** per-app instruction box (fa/en) + a gallery of ready, tested Afghan-context prompts/templates (school, clinic, shop, NGO reporting) — aligning with the user's "ready samples tested" requirement. `/` command palette in the input for capabilities/templates mirrors Claude/Copilot muscle memory.
- **Feasibility:** High. Mostly content + settings persistence (survives restart/update; complete uninstall removes everything, per user requirement 2026-12-21).

### P10. Chat view depth: structured message rendering and scroll discipline
- **Evidence is thin** in text sources for competitors' exact rendering; what is documented: step checklists during agent work (Copilot), edits-next-to-chat expanded sidebar (Claude Word), auto-compaction of long sessions (Claude). Sources: [Office Watch](https://office-watch.com/2026/copilot-agent-mode-word-excel-powerpoint/), [WindowsForum](https://windowsforum.com/news/claude-for-microsoft-365-word-gets-edit-review-powerpoint-builds-slides-in-parallel.457273/), [Claude history/summary](https://claude.vi.ki/claude-for-excel/history/3).
- **OMNIX version:** render messages as structured blocks (text, citation chips, change-set card, verification card, table preview) rather than one markdown blob; collapsible step/verification details; virtualized scrolling with "jump to latest" pill when user scrolls up during streaming; per-message actions (copy, retry, apply, revert); conversation search. WPF gives full control here — this is where native beats web panes on smoothness, if virtualization is done properly and Office never hangs (user requirement).
- **Feasibility:** Medium; incremental.

### P11. Safety posture as a feature: untrusted-file mode
- **Who does it:** Anthropic's trusted-spreadsheet warning and confirmation for outward-reaching functions ([Anthropic docs](https://claude.com/docs/office-agents/excel), [safety analysis](https://findskill.ai/blog/is-claude-for-excel-safe/)).
- **OMNIX version:** detect external-origin files (Mark-of-the-Web / Protected View state via COM where available), default such files to Ask mode, strip/flag instruction-like cell content before sending context, and require confirmation for formulas containing `WEBSERVICE`, `HYPERLINK` exfiltration patterns, `INDIRECT`, DDE, etc. Market this plainly in fa/en — competitors warn; OMNIX can *enforce*.
- **Feasibility:** Medium. Detection signals vary by Office version; the function blocklist + mode default is easy.

### Anti-patterns to avoid (learned from competitors)
- **Direct-edit-by-default without diff** (Copilot Edit default, Claude Excel direct edits): fast demos, weak auditability; OMNIX's preview-first stance is the differentiator — keep it, add Edit mode only as opt-in (P6).
- **Undo that isn't undo** (Claude Excel relying on version history): never let OMNIX edits bypass the journal (P3).
- **Model/plan lock-in and cloud-only reach**: every first-party competitor requires a subscription and modern Microsoft 365; OMNIX's BYOK multi-provider + older-Office + offline-knowledge story is a real wedge for Afghan users — say so in-product.
- **Chat history fragility** (Claude history loss after an Office update): store OMNIX history locally in a durable, versioned format under user control.
- **Volatile AI cell functions without caching** (the `=AI()` family generally): cache + explicit refresh (P8).

---

## 10. Bottom line

The market has converged on: sidebar chat over the open file, direct agentic editing with step visibility, and — increasingly — permission/preview before writes (ChatGPT, Copilot Plan, Gemini Apply) plus citations for trust (Claude, ChatGPT). Nobody combines exact preview-diff, per-change accept/reject in Excel, a durable undo journal, verified citations, and deterministic (non-model) execution. OMNIX's architecture (VSTO/COM + deterministic engine + self-verification) is precisely the one that can. The highest-leverage sequence is **P1 diff → P2 citations → P3 accept/reject + journal → P4 selection quick actions/context chip → P6 modes**, with P5 formula explanation as the flagship "precision" feature and P8 cell functions as the later expansion.

---

## 11. Implementation status in OMNIX (audited against code, 2026-12-19)

| Pattern | Status | Evidence / honest limits |
|---|---|---|
| P1 Preview-diff | **Done for database builds; generalized generally (2026-12-19 hardening)** | `BuildPreviewDiff` exact entries for DB builds; every other write preview now also carries a deterministic target (`WritePreview.TargetLabel`/`Citations`, derived by `WriteTargeting` from validated arguments and refined from live COM state in the adapters) shown in the confirmation dialog above the before/after text. Still no multi-change Change Set with per-entry checkboxes — writes apply one tool call at a time, reviewed per change after apply (P3). |
| P2 Citations | **Done for database builds + general writes (2026-12-19 hardening)** | DB: `DatabaseCitations` → chips → `CitationNavigator`. General writes: deterministic target chips (`CitationKind.GeneralTarget`) for cell/range/table/capability writes (sheet+address, click-navigable in Excel), Word rewrites (char range), PowerPoint notes/slides/shapes (slide/shape label); the exact citation is also returned to the model to quote. Read-only answers still rely on model-quoted citations. |
| P4 Quick actions | **Done** | `Agent/QuickActions.cs` host/selection/language-aware chips wired in `ChatView`/`WorkspaceController.RefreshContextBar`; tap sends the prompt through the normal send path. Context chip = existing context bar. |
| P5 Formula explainer | **Partial** | Deterministic `FormulaExplainer` explains compiled fields/metrics in preview-diff and citation tooltips (fa/en). Explaining an arbitrary existing cell formula is a quick-action prompt to the model, not a deterministic parser with live precedent values. |
| P6 Ask/Plan/Edit modes | **Done (2026-12-19)** | `AgentMode`/`AgentModePolicy` (`Tools.cs`), persisted setting (Plan default, incl. old settings files), mode combo in the chat context bar (fa/en). Ask: gateway drops mutation enforcement/plan/resume, executor blocks every write recoverably. Plan: preview + approval before *every* write (supersedes legacy routine auto-apply/`ConfirmEveryWrite`). Edit: applies without the dialog. Mode stated in the system prompt. Real-Office behaviour still unproven. |
| P3 Accept/reject per change + undo journal | **Done, scoped (2026-12-19 hardening)** | Every applied write (general, capability, table, DB build incl. partial) is journalled (`Tools/ChangeJournal.cs`): before/after, exact target citations, and a before-snapshot captured at preview time — Excel range values/formulas + number-format/font/fill subset (≤2,000 cells), created-sheet lists, Word rewrite text (exact-match guard), PowerPoint notes/shape text and inserted-slide title. Persisted DPAPI-protected under `%LOCALAPPDATA%\OMNIX\journal` (200 entries / 90 days / 4 MB caps, oldest decided dropped first). Per-change Accept/Reject rows under the assistant bubble (fa/en); Reject reverts that change only via `IChangeReverter`. Honest limits: no snapshot ⇒ Reject disabled with reason (structural/object capabilities, over-cap ranges, blank inserted slides); borders/merges/validation/objects not captured; Word tracked-changes review list not implemented. Real-Office revert behaviour unproven. |
| P8 `=OMNIX()` cell functions | **Decided: not now (2026-12-19)** | Feasibility researched; a VSTO add-in cannot register worksheet functions by itself — it needs a separately COM-registered Automation Add-in (or an XLL/Excel-DNA shim), installer registration per Office bitness, and a synchronous calc-thread design that conflicts with Plan-mode preview/privacy consent and per-recalc cost. Full decision + future design in §11.1. |

### 11.1 `=OMNIX()` worksheet functions — decision (2026-12-19): do not implement now

**Question:** can the existing VSTO add-in expose `=OMNIX(...)` / `=OMNIX.AI(...)`
worksheet functions without heavy dependencies?

**Evidence:**

- A VSTO add-in by itself registers **no** worksheet functions. Managed UDFs
  require a separate **Automation Add-in**: a `ComVisible` class (AutoDual or an
  explicit IDispatch interface) COM-registered (`RegAsm`/codebase, `Programmable`
  ProgID key), then added to Excel's add-in list by ProgID
  (`Application.AddIns.Add(progId)`, `Installed = true`); the function name is
  the method name, so a dotted `=OMNIX.AI(...)` is not even expressible — it
  would be `=OMNIX_AI(...)`. Sources: [Using C# .NET UDFs in Excel](https://adamtibi.net/07-2012/using-c-sharp-net-user-defined-functions-udf-in-excel),
  [AddIns.Add method (Excel)](https://learn.microsoft.com/en-us/office/vba/api/excel.addins.add),
  [Programming User-Defined Functions (VSTO book)](https://flylib.com/books/en/2.54.1.27/1/).
- OMNIX today is registered purely as a VSTO deployment manifest in HKCU
  (`installer.iss`: `LoadBehavior` + `Manifest`, no COM registration, assembly
  `ComVisible(false)`). Adding UDFs therefore means new installer work:
  COM registration matching **Office bitness** (32- vs 64-bit Excel), per-user
  ProgID keys, uninstall cleanup, and a second load path that can fail
  independently of the pane. That is exactly the fragile surface the Lite
  installer work is trying to shrink.
- The XLL route is heavier: a native XLL exporting `xlAutoOpen` etc., linked
  against the Excel C API (`xlcall32.lib`, separate 32/64-bit builds), or
  Excel-DNA as a third-party dependency with its own packing/signing story.
  Source: [Creating XLLs (Microsoft Learn)](https://learn.microsoft.com/en-us/office/client-developer/excel/creating-xlls).
- Even registered, an Automation-Add-in UDF is **synchronous on Excel's calc
  thread**: an LLM call inside it blocks recalculation, has no async/cancel/
  Stop, no preview/confirmation (bypassing Plan mode and the cloud-send
  privacy gate), and re-runs on recalc — re-billing and re-sending cell data
  unless a cache + explicit-refresh layer is built first. Automation UDFs
  also get no Function Wizard descriptions/argument help.
- `RequestComAddInAutomationService` (exposing an object to other solutions)
  does not register worksheet functions; it is not a shortcut.

**Decision:** not genuinely feasible as a small, dependency-light addition to
the current VSTO shape, and the naive version would violate OMNIX's own
safety posture (preview-first, consent, Stop, cost control). **Do not ship
`=OMNIX()` now.**

**Future design, if revisited:** (1) ship the bulk-row wizard first (preview
first N rows, cost estimate, Stop — reuses staged execution, no new
registration); (2) only then, a separate optional `OMNIX.Functions` Automation
Add-in assembly with deterministic functions first (e.g. Jalali conversion,
Afghan phone validation — no network, no consent issue), registered by the
installer per Office bitness with clean uninstall; (3) AI functions
(`=OMNIX_AI`, `=OMNIX_TRANSLATE`, `=OMNIX_CLASSIFY`) only with input-hash
caching, explicit refresh, a per-workbook opt-in that satisfies the privacy
gate, and a hard daily call cap. Each step needs real-Office proof on
2013+/32- and 64-bit before claiming support.

---

## 12. Re-check against proven products (2026-12-20)

Web re-check of the four reference products named for OMNIX hardening.
OMNIX status is from the code at v0.2 (45,857 tests, 323 capabilities,
366 fa/en keys; ranks 1+4 implemented 2026-12-21, see §13); real Windows/Office behaviour remains unproven, which is
itself the largest gap versus every product below — they are all generally
available and field-proven, OMNIX is not yet.

| Proven pattern | Who proves it | OMNIX v0.2 | Remaining gap |
|---|---|---|---|
| Word tracked-changes review list + comment-thread work | Claude for Word: edits land as revisions, accept/reject in Word's review pane, comment threads answered with what changed and why | `review.track_changes` capability + comment count/story in context + per-change journal accept/reject | **Implemented 2026-12-21 (§13):** pane review list + `review.accept_one`/`review.reject_one` with identity-key guard and destructive confirmation in every mode. Remaining: edits do not land *as* tracked changes by default (model is prompted to enable `review.track_changes` first for redline requests), and no comment-thread loop. |
| Cross-app shared conversation | Claude: one conversation across Excel/PowerPoint/Word/Outlook; ChatGPT upgraded add-in shares history/memory/plugins | Per-window isolated controllers; history per document | **Gap (rank 2):** no opt-in cross-document context handoff (e.g. Excel figures → PowerPoint deck). Isolation is a safety feature; add explicit, user-approved handoff, not silent sharing. Outlook host is out of scope. |
| Edit/Plan/Chat modes + visible steps + Stop | Copilot in Excel (Edit default, Plan, Chat only); ChatGPT permission-before-change | Ask/Plan/Edit, Plan default, staged visible execution, Stop/speed | Parity or better (Plan-first default is safer than Copilot's Edit default). Keep. |
| Cell/section citations, overwrite warnings | Claude, ChatGPT | Deterministic citations for DB builds and general writes; preview-diff | **Partial (rank 3):** read-only answers still rely on model-quoted citations; no changed-cell highlight-and-review tab (P7). |
| Custom skills for repeatable tasks | Copilot custom skills in Excel; Claude Skills via `/`; ChatGPT skills/templates in upgraded add-in; Microsoft Agent Skills open standard (`SKILL.md`, name/description frontmatter, progressive disclosure: advertise → load → read resources → run scripts) | 5 bundled packs + user packs in `%AppData%\OMNIX\skills`, deterministic routing, `load_skill` gate, ≤2,600-char slices, **no scripts ever** (stricter than the standard) | Mostly parity, deliberately stricter. **Implemented 2026-12-21 (§13):** `@skill-id`/`/skill-id` mention pins a host-compatible pack for one message; per-app standing instructions box (P9) in Settings, injected only into that app. Remaining: skill frontmatter carries OMNIX fields beyond the standard's required `name`/`description` (compatible, since extra fields are allowed). |
| Template-faithful PowerPoint (master/layouts/fonts, native charts) | Claude, Copilot, ChatGPT | Deck skill + design system + slide capture | **Partial (rank 5):** no proven slide-master fidelity or parallel slide building; unproven on real PowerPoint. |
| Formula explanation / error tracing | Claude, Copilot, ChatGPT | Deterministic explainer for compiled fields; quick-action prompt for arbitrary cells | **Partial (rank 6, P5):** no deterministic precedent-tree explainer with live values for an existing cell. |
| Untrusted-file safety | Claude warns (trusted spreadsheets only, confirmation for `WEBSERVICE`/`IMAGE`); ChatGPT warns to duplicate files | Untrusted-data boundary, write-safety blocklist (`WEBSERVICE`/`RTD`/`IMAGE`/`HYPERLINK`/DDE…), preview+confirm, journal | OMNIX enforces where competitors warn. **Small gap (rank 7, P11):** no Mark-of-the-Web/Protected-View detection forcing Ask mode on external files. |
| Distribution | Marketplace/AppSource, admin central deployment, web/Mac/mobile | Windows VSTO installer, Lite/Offline, older/perpetual Office, offline knowledge | Structural trade, not a bug: OMNIX serves older Office and low-connectivity users the web add-ins cannot. Cost is installer/trust friction until real Authenticode signing. |
| Model freedom | Claude-only paid plans; ChatGPT-only (Free included); Copilot Microsoft 365 licence | Multi-provider free-first, keyless Kilo default, custom endpoints, local Ollama/LM Studio | OMNIX ahead for Afghan users; keep honest free-tier labelling. |

Sources for this re-check (accessed 2026-12-20):
Claude for Microsoft 365 Marketplace listing and Claude for Office overview
(tracked changes, comment threads, cell citations, cross-app context);
Microsoft Support "Get started with Copilot in Excel" (Edit/Plan/Chat modes,
custom skills); ChatGPT Marketplace listing and OpenAI Help "ChatGPT for
Word" (permission/review, skills/templates/memory in the upgraded add-in,
no local-file reference); Microsoft Learn "Agent Skills" (open specification,
`SKILL.md` structure, four-stage progressive disclosure including optional
scripts — the stage OMNIX deliberately omits).


## 13. Implemented 2026-12-21 — review list, standing instructions, @skill

Feasible gaps from §12 ranks 1+4 (P3/P9), implemented locally at v0.2
(45,857 tests, 323 capabilities — Excel 161 / Word 83 / PowerPoint 79 —
366 fa/en keys, after the capabilities integration). Real Windows/Office behaviour remains unproven.

- **Tracked-changes review list (Word pane).** A "Tracked changes" button
  (Word only) opens a bounded list beside the chat: total count, Track
  Changes on/off, one fa/en row per revision (type, author, date, story,
  text), honest "…and N more" footer past the 50-row cap. Each row has
  Accept/Reject; deciding is destructive (revision history is consumed,
  not journal-revertible), so every click confirms first with the exact
  revision named, in fa RTL or en LTR following the pane. The list
  re-reads after each decision because indexes shift.
- **Per-revision capabilities.** `review.accept_one` /
  `review.reject_one` `{index,key}` join accept/reject all/selection.
  `read_document_map`'s review list now carries a `key=` identity
  fingerprint per revision; preview and apply both re-prove it, so a
  shifted index decides nothing instead of the wrong revision. Both are
  high-risk: they confirm in Plan **and** Edit, and are blocked in Ask.
  The Word system prompt teaches the loop (read list → decide one with
  its key → re-read) and to enable `review.track_changes` first when the
  user asks for redlines.
- **Per-app standing instructions (P9).** Settings gains one box per app
  (Excel/Word/PowerPoint, ≤2,000 chars, fa/en, RTL-aware). Only the
  active app's block is injected into that app's requests, explicitly
  ranked below OMNIX safety/privacy/Ask-Plan-Edit confirmation and below
  the current request. Stored per app in settings (cross-process merge
  is per key), sanitized on load (unknown apps dropped, bidi/control
  spoof characters stripped).
- **`@skill-id` mention.** Typing `@excel-database` (or `/excel-database`)
  in the chat pins that host-compatible pack for the one message, like
  the picker; a picker pin wins, unknown/other-host mentions are ignored,
  and the load_skill gate, mode and write confirmation are unchanged.

- **Targeted document search (salvage, 2026-12-21).** `search_document`
  gives the model bounded native retrieval inside the active file
  (Excel values+formulas across sheets, Word snippets, PowerPoint
  shapes/tables/notes) instead of guessing from the compact context —
  the retrieval half of the read-only-answer citation gap (rank 3);
  locations/snippets are returned, whole-file proof is never claimed.

Still open from §12: comment-thread loop, edits landing as tracked
changes by default, cross-app handoff (rank 2), read-only-answer
citations + highlight tab (rank 3), PowerPoint master fidelity (rank 5),
deterministic formula precedent explainer (rank 6), Mark-of-the-Web
Ask-mode forcing (rank 7), and `=OMNIX()` functions (decided not now,
§11.1).

## Sources

- Anthropic, Use Claude for Excel — https://claude.com/docs/office-agents/excel
- Claude for Excel explainer (SCALR) — https://scalr.sg/blog/claude-excel/
- Claude for Excel guide (FlowVeo) — https://flowveo.com/blog/claude-for-excel/
- Claude for Office overview — https://www.weloveclaude.com/features/claude-for-office
- Claude for Word/PowerPoint Dec 2026 update — https://smarterthanus.ai/claude-for-word-redlines-powerpoint-parallel-slides/
- WindowsForum, Claude for Microsoft 365 update — https://windowsforum.com/news/claude-for-microsoft-365-word-gets-edit-review-powerpoint-builds-slides-in-parallel.457273/
- Claude for Excel safety analysis — https://findskill.ai/blog/is-claude-for-excel-safe/
- Claude for Excel verify/undo guide — https://docs.ianwashere.com/agentic-ai/spreadsheets/verify-and-stay-safe
- OpenAI Help, ChatGPT for Excel and Google Sheets — https://help.openai.com/en/articles/20001063-chatgpt-for-excel-and-google-sheets
- OpenAI Help, ChatGPT for Word — https://help.openai.com/en/articles/20001526-chatgpt-for-word?silentLogin=done
- ChatGPT Microsoft Marketplace listing — https://marketplace.microsoft.com/en-us/product/WA200010215
- ChatGPT in Office explainer — https://pandromeda.com/ai/chatgpt-in-microsoft-word-excel-and-powerpoint-what-to-know
- ChatGPT in Excel guide (UD Hong Kong) — https://www.ud.hk/en-US/resources/ai/2026-05-29-chatgpt-spreadsheets
- Spreadsheet AI comparison (AI Adoption) — https://aiadoption.org/ai-in-spreadsheets-compared/
- Copilot Excel Agent/Edit Mode analysis — https://eyalmarcus.com/copilot-excel-agent-mode/
- Office Watch, Copilot Agent Mode — https://office-watch.com/2026/copilot-agent-mode-word-excel-powerpoint/
- Braintree, Copilot Agent Mode rollout — https://www.braintree.co.za/microsoft-365-copilot-agent-mode-rollout
- Microsoft Learn, Copilot in Word — https://learn.microsoft.com/en-us/training/modules/draft-impactful-documents-using-ai/2-get-started-word-copilot
- Copilot in Word guide (Strokes) — https://strokes.ink/guides/how-to-use-copilot-in-word
- Computerworld, Copilot writing guide — https://www.computerworld.com/article/3479705/how-to-use-microsoft-copilot-for-writing-in-microsoft-365-word-outlook-onenote.html
- GPT for Excel Word – Autosheet Marketplace listing — https://marketplace.microsoft.com/en-us/product/WA200005502
- GPT for Work review — https://toolsrankai.com/tools/gpt-for-work
- Numerous.ai review 2026 — https://testedintelligence.com/numerous-ai-review-2026/
- Numerous.ai review/features — https://aitoprating.com/tools/numerous/
- Numerous.ai features/pricing — https://debuly.com/tools/numerous-ai
- Formula Bot review 2026 — https://www.exploreai.directory/tools/formula-bot
- Formula Bot review/pricing (ToolChase) — https://toolchase.com/tool/formula-bot/
- Formula Bot features — http://beingaiready.com/tools/spreadsheet-tools/formula-bot
- Best AI Excel tools 2026 (Tekzonic) — https://tekzonic.com/best-ai-tools-for-excel-and-spreadsheets-2026/
- Best AI tools for Excel 2026 (Rework) — https://resources.rework.com/tools/ai-tools/best-ai-tools-for-excel-2026
- Best AI spreadsheet agents 2026 — https://agentpedia.codes/blog/best-ai-spreadsheet-excel-agents-2026
- Microsoft Office Add-ins platform overview — https://github.com/OfficeDev/office-js-docs-pr/blob/main/docs/overview/office-add-ins.md
- VSTO vs Office Add-ins guide — https://www.progressiverobot.com/2026/09/13/vsto-add-ins-vs-microsoft-office-add-ins-key-differences/
- VSTO/COM migration analysis — https://www.mckennaconsultants.com/migrating-vsto-and-com-add-ins-to-the-office-web-add-ins-platform/
