---
name: named-ranges
id: named-ranges
description: Named ranges (نام محدوده): Name(scope workbook/sheet,range). Use for named ranges work in excel.
version: 1.0
host: excel
title_en: Named ranges
title_fa: نام محدوده
triggers: named ranges excel, نام دادن محدوده, نرخ ثابت نام‌دار
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Name(scope workbook/sheet,range); Use(formulas referencing name); Audit(unused/broken names).
- Name describes content (نرخ_دالر), no spaces.
- workbook scope unless sheet-local intended.
- broken #REF names reported.
- renaming updates formulas checked.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: name hiding a constant that changes monthly.
- duplicate name different scope unlabelled.
- name pointing to wrong sheet.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- نام محدوده: نام دادن محدوده, نرخ ثابت نام‌دار. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «برای جدول نرخ نام محدوده بساز» -> load_skill {named-ranges}, then execute_office_capability; verify and report in Dari.
- "Create a named range for the rate table" -> load_skill {named-ranges}, then execute_office_capability; verify and report.
