---
name: error-diagnosis
id: error-diagnosis
description: Error diagnosis (تشخیص خطا): Error(cell,value,type). Use for error diagnosis work in excel.
version: 1.0
host: excel
title_en: Error diagnosis
title_fa: تشخیص خطا
triggers: excel error diagnosis, خطای #VALUE #REF, علت خطای فرمول
task_types: audit, fix
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Error(cell,value,type); Cause(precedent,type,range); Fix(action,verified result).
- #DIV/0 zero denominator decision.
- #VALUE text in numeric range.
- #REF deleted range.
- #N/A missing lookup key.
- fix cause, not hide with IFERROR blanket.
- Tool: load_skill, then search_document; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: IFERROR hiding unexplained error.
- deleting error rows.
- fix without recalculation check.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- تشخیص خطا: خطای , علت خطای فرمول. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before search_document; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «علت خطاهای #VALUE و #REF را پیدا کن» -> load_skill {error-diagnosis}, then search_document; verify and report in Dari.
- "Find causes of #VALUE and #REF errors" -> load_skill {error-diagnosis}, then search_document; verify and report.
