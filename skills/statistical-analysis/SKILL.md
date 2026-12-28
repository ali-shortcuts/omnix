---
name: statistical-analysis
id: statistical-analysis
description: Statistical analysis (تحلیل آماری): Data(values,groups). Use for statistical analysis work in excel.
version: 1.0
host: excel
title_en: Statistical analysis
title_fa: تحلیل آماری
triggers: statistical analysis excel, میانگین و میانه, انحراف معیار نمره
task_types: formula, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Data(values,groups); Summary(count,average,median,min,max,stdev); Note(missing values meaning).
- Missing vs zero decided before AVERAGE.
- median reported beside average when outliers exist.
- sample vs population STDEV chosen deliberately.
- group counts shown with averages.
- Tool: load_skill, then insert_formula; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: average of averages without weights.
- hiding n count.
- percent from tiny base unlabelled.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- تحلیل آماری: انحراف معیار نمره, میانگین و میانه. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before insert_formula; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «میانگین، میانه و بیشترین نمره صنف را حساب کن» -> load_skill {statistical-analysis}, then insert_formula; verify and report in Dari.
- "Calculate class average, median and max" -> load_skill {statistical-analysis}, then insert_formula; verify and report.
