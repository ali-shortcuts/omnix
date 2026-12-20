---
name: word-document
id: word-document
description: Write or restructure a Word document such as a letter, report, contract or meeting notes. Use for document drafting and formatting in Word.
version: 1.3.0
host: word
title_en: Word documents
title_fa: اسناد ورد
triggers: مکتوب, عریضه, درخواست رسمی, صورت‌جلسه, letter, نامه, report, گزارش, contract, قرارداد, document, سند, اسناد, paragraph, پاراگراف, متن, text, word, ورد, essay, مقاله, heading, عنوان, table, جدول, chart, نمودار, list, لیست, meeting notes, صورت جلسه, write, بنویس
task_types: write-document, format-document
language: fa,en
priority: 20
---
## Instructions
1. Inspect the document structure first; edit in place and preserve existing styles unless asked to rebuild.
2. Use real styles (Title, Heading 1/2, Normal), never fake headings with bold enlarged body text.
3. Persian text is right-to-left with right alignment; keep embedded numbers, dates and Latin names in logical order.
4. One idea per paragraph; headings short; lists only where items are truly parallel.
5. Never invent names, dates, amounts or facts the user did not give; leave a clear placeholder and say so.
6. Dates for Afghan official documents: Jalali (e.g. 1403/07/15) unless the user asks Gregorian.
7. OFFICIAL LETTER (مکتوب رسمی/عریضه): سربرگ, نمبر مکتوب placeholder, تاریخ جلالی, مرسل‌الیه, موضوع bold one line, 2-3 short paragraphs, clear request last, با احترام, نام/وظیفه, امضا و مهر placeholder, ضمایم listed. NEVER invent نمبر مکتوب/حکم/names.
8. MINUTES (صورت‌جلسه): تاریخ+ساعت+مکان, حاضرین با وظیفه, اجندا, فیصله‌ها numbered each مسئول+مهلت, ملاحظات, امضای رئیس و ثبت‌کننده.
## Checks
- Title and headings use heading styles and appear in the navigation outline.
- No placeholder text remains unreported; every bracketed gap is listed in the reply.
- RTL paragraphs align right and punctuation sits at the correct end.
- Names, amounts and dates match the user's input exactly.
- Document reads in order top to bottom with no duplicated or missing section.
- FORBIDDEN: fake headings (bold enlarged body text), invented names/dates/amounts, left-aligned Persian paragraphs, silently dropping existing content.
## Examples
- «یک نامه رسمی برای مکتب بنویس» -> title, date (Jalali), greeting, 2-3 short paragraphs, closing, signature placeholder.
- Meeting notes -> heading with date, attendees, decisions list, action items with owners.
- «مکتوب رسمی به ریاست معارف بنویس» -> سربرگ, [نمبر مکتوب], تاریخ جلالی, به: ریاست معارف, موضوع bold, متن, با احترام, [امضا و مهر]; report placeholders.
- «صورت‌جلسه امروز را بساز» -> حاضرین, اجندا, فیصله ۱: ... مسئول: ... مهلت: ...; never invent فیصله.
## Action / click map
- Inspect first: read the document map/selection and select exactly the paragraph/range being changed; reveal it before applying, then read it back after.
- Write ONLY in the selected/named range, headings and body paragraphs the user asked for; apply real styles (Title/Heading/Normal), not fake formatting.
- NEVER write in: headers/footers, footnotes/endnotes, comments, or tracked-change revisions unless the user named them; never accept/reject all revisions or replace text document-wide without naming that scope in the preview.
- Fields are document-local only (PAGE, DATE, SEQ, REF); never INCLUDETEXT/LINK/DDE/macro fields or mail-merge data sources.
