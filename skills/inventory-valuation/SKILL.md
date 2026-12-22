---
name: inventory-valuation
id: inventory-valuation
description: Inventory valuation (ارزش موجودی): Item(qty on hand,unit cost,method average/FIFO). Use for inventory valuation work in excel.
version: 1.0
host: excel
title_en: Inventory valuation
title_fa: ارزش موجودی
triggers: inventory valuation, ارزش موجودی گدام, قیمت تمام‌شده موجودی
task_types: formula, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Item(qty on hand,unit cost,method average/FIFO); Value(qty*unit cost); Summary(total value,slow/expired value).
- Method stated and consistent.
- expired/damaged valued separately.
- qty from derived stock, cost from purchases.
- total cross-checked by category.
- Tool: load_skill, then insert_formula; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: valuing at sell price as cost.
- expired stock at full value.
- qty typed not derived.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- ارزش موجودی: ارزش موجودی گدام, قیمت تمام‌شده موجود. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before insert_formula; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «ارزش موجودی گدام را با قیمت خرید حساب کن» -> load_skill {inventory-valuation}, then insert_formula; verify and report in Dari.
- "Value warehouse stock at purchase cost" -> load_skill {inventory-valuation}, then insert_formula; verify and report.
