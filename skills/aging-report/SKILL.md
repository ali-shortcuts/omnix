---
name: aging-report
id: aging-report
description: Aging report (گزارش سررسید قرض): Receivable(customer,due date,balance). Use for aging report work in excel.
version: 1.0
host: excel
title_en: Aging report
title_fa: گزارش سررسید قرض
triggers: aging report receivables, قرض کهنه مشتری, سررسید گذشته
task_types: formula, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Receivable(customer,due date,balance); Buckets(current,1-30,31-60,61-90,90+ days); Summary(bucket,total,count).
- Bucket by days overdue from due date, balance>0 only.
- bucket totals sum to total receivables.
- oldest customers listed.
- partial payments reduce balance first.
- Tool: load_skill, then insert_formula; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: aging from sale date when due date exists.
- paid rows in buckets.
- bucket sum mismatch.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- گزارش سررسید قرض: سررسید گذشته, قرض کهنه مشتری. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before insert_formula; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «قرض مشتری‌ها را بر اساس دیرکرد گروه‌بندی کن» -> load_skill {aging-report}, then insert_formula; verify and report in Dari.
- "Group customer debts by overdue age" -> load_skill {aging-report}, then insert_formula; verify and report.
