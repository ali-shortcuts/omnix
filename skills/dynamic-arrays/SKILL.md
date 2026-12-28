---
name: dynamic-arrays
id: dynamic-arrays
description: Dynamic arrays (آرایه پویا): Source(table). Use for dynamic arrays work in excel.
version: 1.0
host: excel
title_en: Dynamic arrays
title_fa: آرایه پویا
triggers: dynamic arrays, filter unique sort excel, لیست یکتا خودکار
task_types: formula, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Source(table); Formula(FILTER/UNIQUE/SORT/TAKE); Spill(range,blocked check).
- Microsoft 365 only, fail closed on older Office with pivot/helper alternative.
- spill range kept empty.
- UNIQUE on key column, not whole row by accident.
- result count verified.
- Tool: load_skill, then insert_formula; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: dynamic formula in old Excel file silently broken.
- spill blocked by typed values.
- unique list missing new rows.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- آرایه پویا: لیست یکتا خودکار. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before insert_formula; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «لیست یکتای مشتری‌ها را خودکار بساز» -> load_skill {dynamic-arrays}, then insert_formula; verify and report in Dari.
- "Build a unique customer list automatically" -> load_skill {dynamic-arrays}, then insert_formula; verify and report.
