---
name: welding-workshop
id: welding-workshop
description: Welding workshop (ولدنگ کاری): Order(customer,item دروازه/کلکین,dimensions,material,price,advance,balance,due,status). Use for welding workshop work in excel.
version: 1.0
host: excel
title_en: Welding workshop
title_fa: ولدنگ کاری
triggers: welding workshop, ولدنگ دروازه, آهن‌کاری سفارش
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Order(customer,item دروازه/کلکین,dimensions,material,price,advance,balance,due,status); Material(iron profile,qty,stock); Delivery(order,date,installer).
- Dimensions متر/سانتی exact.
- advance before material purchase tracked.
- installation cost separate.
- overdue orders flagged.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: cutting material before dimensions confirmed in record.
- balance = price+install-advance.
- stock derived.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- ولدنگ کاری: آهن‌کاری سفارش, دروازه, ولدنگ دروازه, کلکین. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «سفارش دروازه و کلکین آهنی را ثبت کن» -> load_skill {welding-workshop}, then build_database; verify and report in Dari.
- "Register iron door and window orders" -> load_skill {welding-workshop}, then build_database; verify and report.
