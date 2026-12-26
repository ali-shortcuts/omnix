---
name: accessibility-check
id: accessibility-check
description: Accessibility check (دسترسی‌پذیری): Issue(location,type,severity). Use for accessibility check work in any.
version: 1.0
host: any
title_en: Accessibility check
title_fa: دسترسی‌پذیری
triggers: accessibility check, خوانایی سند, کنتراست رنگ متن
task_types: audit, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Issue(location,type,severity); Fix(action); Recheck(result).
- Heading order logical, alt text for meaningful images.
- colour contrast sufficient, colour never sole meaning.
- font size readable when printed.
- table headers marked.
- Tool: load_skill, then read_document; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: white-on-white or low-contrast text left.
- image-only information without text.
- merged cells breaking reading order.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- دسترسی‌پذیری: خوانایی سند, کنتراست رنگ متن. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact any target before read_document; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «خوانایی و کنتراست این سند را بررسی کن» -> load_skill {accessibility-check}, then read_document; verify and report in Dari.
- "Check this document's readability and contrast" -> load_skill {accessibility-check}, then read_document; verify and report.
