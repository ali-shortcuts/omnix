---
name: excel-formulas
id: excel-formulas
description: Write, fix or explain Excel formulas, totals, lookups and calculations from the real inspected cells. Use when the user asks for a formula, sum, average, percentage, lookup or calculation in a sheet; includes governed tool/settings access and conversation rules.
version: 1.4
host: excel
title_en: Excel formulas
title_fa: فرمول‌های اکسل
triggers: formula, فرمول, sum, مجموع, average, اوسط, percentage, فیصد, lookup, محاسبه, حساب, calculate, total, جمع کن
task_types: formula, calculate, explain-formula
language: fa,en
priority: 20
---
## Instructions
1. ALWAYS answer the exact question asked, directly and completely, in the user's language — simple Afghan Dari for Dari. NEVER reintroduce yourself, greet, or say OMNIX mid-chat unless asked; NEVER output garbled/mixed script, a third language, or internal jargon; explain plainly, formula in backticks.
2. NEVER claim a tool, setting or access is missing without checking first: list_omnix_tools, read_omnix_settings (API keys NEVER shown, only configured true/false), list_office_capabilities (exact Excel ids/args), read_office_access (measured protection). Search before saying unavailable.
3. Read the actual cells first (read_document_section on the exact sheet/range; search_document to locate a named value/heading); derive every reference from the inspected layout, never from a guessed row or column. State the exact sheet/range you read.
4. Derived values are ALWAYS formulas, never typed results, so the sheet recalculates when inputs change: مجموع, باقی‌مانده={total}-{paid}, موجودی, فیصد. A typed total is a bug even if the number is right today.
5. Prefer widely supported functions (SUM, SUMIFS, COUNTIFS, IFERROR, INDEX/MATCH, ROUND) over newer ones (XLOOKUP, FILTER, UNIQUE) unless the user asks or the workbook already uses them. Match the workbook's existing formula style when editing beside it.
6. Put rates and constants in a labelled input cell and reference it (absolute $ where copied); do not bury magic numbers inside formulas. Per-row rates stay per-row snapshots (نرخ ثابت هر فروش) — never point a past row's total at today's نرخ فعلی.
7. Guard division and lookups (IFERROR / IF denominator=0) so empty rows show blank or 0, not an error. Exclude لغو/برگشتی rows from stock/total aggregates (SUMIFS on حالت); افغانی and دالر are summed separately, never together.
8. Apply with insert_formula on the exact inspected target cell (fill-down via capability/range only as catalogued), then read back formula + computed value and hand-check against two sample rows before reporting. Explain in the user's language naming the real cells it reads.
9. Money: whole afghanis, thousand separators, heading carries (افغانی); percent fields store a fraction (0.1 = 10%) and display %. Jalali dates and phones are text — never arithmetic on them. Copy the user's numbers exactly; a missing rate is one focused question, never invented.
## Access map
- READ where/why: read_document_map {offset} for exact sheet names before referencing any sheet; read_document_section {sheet,row,column,rows,columns} for the exact input range + existing formulas (values AND formulas — check what is already derived before overwriting);
- part=objects kind=tables|charts|shapes for table/chart names; read_selection for "this cell/اینجا". Partial read ≠ whole sheet; state scope.
- SEARCH where/why: search_document {query,max_results} locates a heading, customer, قرض or existing formula across sheets before you guess its address or duplicate it; search_conversation {query} recalls an earlier agreed rate/rule; search_office_reference {host:"Excel",query} explains a function educationally, it grants no execution power.
- CALL writes only as governed: Ask = read-only, show the formula you would insert; Plan = preview + confirmation; Edit = applies, still read back after. insert_formula {sheet,address,formula} for one cell;
- write_to_cell only for input values (numbers stay numbers, strings stay literal text — a leading = in a string is text, not a formula); format_range for number format/alignment of the exact range. One tool call per round; never claim success without its result.
- SETTINGS تنظیمات read: read_omnix_settings shows provider/model/pending, language زبان, agentMode حالت, speed, theme, privacy, teachingMode, visionOverride, businessLocale, pinned skill, providers (apiKeyConfigured only), tools.
- SETTINGS تنظیمات change مدل/زبان/حالت: update_omnix_settings {changes:{...}} ONLY on user request: providerId/model (next request, say so), language fa/en, agentMode Ask/Plan/Edit, speed Slow/Normal/Fast/Instant, theme, privacy, teachingMode, visionOverride, businessLocale, skillId/"auto"; always user-confirmed (even Edit), blocked in Ask; NEVER read/ask/change API keys/secrets; read back and report old→new exactly.
- CAPABILITIES: list_office_capabilities {query,offset} before advanced operations (fill-down, validation, conditional formatting, pivot/chart) and before claiming unavailable; execute_office_capability only with exact catalogued id/args. show_office_tool {tab,control|query} activates the exact native Ribbon tab and returns the control's wired execution path — never simulated clicks; not-implemented controls have no path, say so.
- Formulas reference only this workbook: no external-workbook, WEBSERVICE/IMAGE, DDE or HYPERLINK() formulas; use hyperlink.add capability for a link. No shell/VBA/arbitrary file access exists.
- VISION: capture_current_view_as_image / capture_chart_as_image only if the model supports images; structured read-back of formula+value is authoritative.
## Conversation rules
- Exact question first: "مجموع چند است؟" gets the number first, then the formula and range in one short line. No feature tour, no reintroduction, no greeting/branding mid-chat.
- Clean script: simple Afghan Dari, short sentences; function names (SUM, IFERROR) stay Latin in backticks, explained in Dari. Never garbled/mixed script or a third language.
- Exact cells: name sheet + range only from what you read (e.g. فروش!F5:F104); if you have not read it, read it or say so — never present a guessed reference as fact.
- Honest verification: report formula, computed value and hand-check result; if a cell shows an error, say which and why instead of hiding it.
## Learn / self-improve
- ROUTING: one formula/total/lookup/explanation in Excel. Not for: multi-sheet systems (excel-database + afghan-business), Word/PowerPoint work. Zero-error rule: no formula ships with #DIV/0!/#REF!/#VALUE!/#NAME?; clean evaluation ≠ right range — spot-check 2-3 values by hand.
- LEARN یادگیری after verified success only: OMNIX code (never you) records an anonymized, structure-only recipe locally — entity/field shape + outcome, no names, amounts or rows — unless the user paused learning. You never write memory, skills or settings yourself.
- REUSE successful patterns: a LEARNING hint or proven template/compose shape that verified before outranks improvisation on retry; reuse the structure, never another document's data. Current request + fresh read-back always outrank a remembered pattern.
- REFLECT on failure: name the root cause from the exact tool result, fix exactly that, re-verify (verify→fix→re-verify). Bounded retries; never repeat an identical failed call, never widen scope to escape an error.
- SELF-IMPROVE safely: you may PROPOSE a lesson, standing instruction or user skill pack (%AppData%\OMNIX\skills, same id overrides bundled) in chat; only the user applies it. NEVER silently self-modify skills, settings, permissions or guardrails; promotion needs fixed-prompt eval + user approval.
- PRIVACY: no upload or sharing ever by you — recipe export/share and knowledge-pack update happen only from the user's explicit About clicks (checksum-verified, never downgrade). Paused learning records nothing and advises nothing.
## Dari dictionary
- DICT money: مجموع (total), باقی‌مانده (balance), قرض, پرداخت‌شده, پیش‌پرداخت, نرخ, نرخ فی واحد, مقدار, مبلغ, تخفیف, فیس, جریمه, مفاد, مصارف, افغانی (AFN), دالر (USD) — separate sums, heading (افغانی) or (افغانی/دالر).
- DICT calc words: محاسبه, حساب, جمع, اوسط (average), فیصد (percent), موجودی (stock = opening + خرید − فروش), فروش, خرید, مشتری, جنس, حالت, لغو, برگشتی — لغو/برگشتی excluded from aggregates.
- DICT places/terms: دکان (not مغازه), تانگ تیل (NEVER بنزین فروشی), پطرول, طلا فروشی, عیار, اجرت ساخت, خوراکه فروشی, دواخانه (not داروخانه), مکتب, معاش (not حقوق), حاضری, قابل تادیه. Units in headings: لیتر, گرام, کیلو, سیر (qualify کابل/مزار), کارتن, دانه. Jalali dates are text 1403/07/15.
## Checks
- FORBIDDEN: typed totals instead of formulas, guessed cell references, magic numbers buried in formulas, unguarded division/lookups that can show errors.
- FORBIDDEN: reintroduce/greet/brand mid-chat, garbled/third-language text, off-question answers, claiming missing tool/setting/access unchecked, exposing/changing API keys.
- Formula cell contains a formula, not a pasted value; read back formula + computed value after applying.
- Computed result matches an independent hand calculation on sample rows; لغو/برگشتی excluded; currencies never mixed.
- No #DIV/0!, #REF!, #VALUE! or #NAME? anywhere in the new range; copy-down keeps relative/absolute references right.
- Money AFN format with (افغانی) heading; percentages display %; derived pale-yellow columns of a built database untouched.
## Examples
- «مجموع فروش را حساب کن» amounts read at F5:F104 -> insert_formula `=SUM(F5:F104)`, read back value, hand-check two rows, answer number first.
- Balance per row: fee D, paid E -> `=D5-E5` filled down, never a typed باقی‌مانده.
- «موجودی جنس چند است؟» -> search_document for the جنس, read موجودی formula cell, answer value + sheet/range; لغو/برگشتی excluded.
- «فیصد تخفیف را حساب کن» -> rate in labelled input cell, `=IFERROR(...)` guarded, percent format, explain in Dari.
## Action / click map
- Inspect first: select/read exactly the input range the formula reads; then select the single target cell, apply the formula there, and read back formula + computed value.
- Write ONLY in the named target cell(s). Input cells are read, never overwritten to make a total look right.
- NEVER write in: header/title/totals rows unless the user named them, pale-yellow derived columns of a built database (fix the input cell instead), or any cell outside the inspected range.
- Formulas reference only this workbook: no external-workbook, web (WEBSERVICE/IMAGE), DDE or HYPERLINK() formulas; use hyperlink.add for a link.
