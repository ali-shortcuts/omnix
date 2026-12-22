---
name: paint-shop
id: paint-shop
description: Paint shop (رنگ فروشی): Paint(brand,colour code,type,unit گیلن/لیتر,buy,sell,stock). Use for paint shop work in excel.
version: 1.0
host: excel
title_en: Paint shop
title_fa: رنگ فروشی
triggers: paint shop, رنگ فروشی گیلن, رنگ ساختمان
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Paint(brand,colour code,type,unit گیلن/لیتر,buy,sell,stock); Sale(customer,paint,qty,rate,total,paid,balance); MixOrder(customer,colour code,qty,date).
- Colour code recorded so reorder matches.
- unit گیلن vs لیتر never mixed.
- mixed paint cannot return to stock.
- stock derived.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: returning mixed paint to stock.
- colour without code for mix.
- balances exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- رنگ فروشی: رنگ ساختمان, رنگ فروشی گیلن, لیتر, گیلن. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «موجودی رنگ با کود رنگ را بساز» -> load_skill {paint-shop}, then build_database; verify and report in Dari.
- "Build paint stock with colour codes" -> load_skill {paint-shop}, then build_database; verify and report.
