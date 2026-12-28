---
name: real-estate
id: real-estate
description: Real estate (معاملات ملکی): Property(type,province,district,area جریب/متر,rooms,price,status). Use for real estate work in excel.
version: 1.0
host: excel
title_en: Real estate
title_fa: معاملات ملکی
triggers: real estate, خرید و فروش خانه, کرایه خانه, زمین فروشی
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Property(type,province,district,area جریب/متر,rooms,price,status); Owner(name,phone); Deal(property,buyer,seller,price,advance,commission,date,status); Rent(property,tenant,monthly rent,start,end,paid months,balance).
- Area unit always stated (جریب vs متر مربع never mixed).
- commission rule from user, snapshot per deal.
- sold property cannot be sold again.
- rent balance by month, partial payment kept.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: inventing ownership/documents.
- price per جریب computed only when area>0.
- available properties exclude sold/rented.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- معاملات ملکی: جریب, خرید و فروش خانه, زمین فروشی, متر, کرایه خانه. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «خانه‌های کرایی و فروشی را با قیمت ثبت کن» -> load_skill {real-estate}, then build_database; verify and report in Dari.
- "Register houses for rent and sale with prices" -> load_skill {real-estate}, then build_database; verify and report.
