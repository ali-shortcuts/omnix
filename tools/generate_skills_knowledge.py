#!/usr/bin/env python3
"""Generate OMNIX bundled skill packs (165) and the base training/knowledge
corpus (1852 records) from curated, distinct domain specs plus the program's
own catalogs (capability registry, composition primitives, Dari lexicon,
knowledge-pack templates). Collector records (rows carrying a "cycle" field,
ingested by tools/ingest_collector_corpus.py) and template-structure
catalogue records (knowledge/template-catalogue.jsonl) are preserved
verbatim after the base rows, never regenerated or dropped. Deterministic; rerun after
editing specs. NOTE (2026-12-31): a rerun currently stops at the
template-entity assert (knowledge-pack.json now carries 346 entities
vs the 65 template-entity corpus rows) -- that drift predates the
page.setup corpus record and must be reconciled before rerunning;
the assert fails before anything is written, so the corpus is safe:

    python3 tools/generate_skills_knowledge.py

Outputs: skills/<id>/SKILL.md for every spec below (the 5 core packs are
hand-authored and untouched), knowledge/excel-training-corpus.jsonl.
No record is padding: every skill carries its own entities/rules/checks and
every corpus record names its source, expected skill and expected tool.
"""
import json, os, re, sys
from collections import Counter

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

# (id, host, title_en, title_fa, triggers, tool, entities, rules, checks,
#  example_fa, example_en)
# entities/rules/checks are ';'-separated distinct domain content.
SKILLS = [
# ---- existing 50 packs, enriched with real domain content ----
("school-management","excel","School management","مدیریت مکتب","school management, شاگردان مکتب, فیس مکتب, حاضری شاگرد","build_database",
 "Student(name,ولد,class,guardian,phone); Fee(student,month,amount,paid,balance=amount-paid); Attendance(student,date,present/absent/رخصتی); ExamResult(student,subject,marks,total,percent=marks/total)",
 "Balance is a formula, never typed; absent is not رخصتی (approved leave); fee month is Jalali (حمل..حوت); percent stores a fraction, displays %",
 "FORBIDDEN: inventing marks or guardian phones; fee totals reconcile paid+balance=amount; class list has no duplicate student+ولد",
 "برای مکتبم سیستم فیس و حاضری بساز","Build a fee and attendance system for my school"),
("clinic-management","excel","Clinic management","مدیریت کلینیک","clinic patients, مریضان کلینیک, نوبت مریض, نسخه داکتر","build_database",
 "Patient(name,ولد,age,phone,تذکره); Visit(patient,date,doctor,complaint,diagnosis,fee,paid,balance); Appointment(patient,date,time,status); Prescription(visit,medicine,dose,days)",
 "Visit fee balance is derived; cancelled appointment frees the slot but stays as history; never record a diagnosis the doctor did not give; patient identity needs ولد when names repeat",
 "FORBIDDEN: medical advice or invented diagnosis; today's appointments sorted by time; unpaid balances list matches visit rows",
 "مریضان و نوبت‌های کلینیک را ثبت کن","Register clinic patients and appointments"),
("pharmacy","excel","Pharmacy","دواخانه","pharmacy stock, موجودی دوا, تاریخ انقضای دوا, دواخانه سیستم","build_database",
 "Medicine(name,strength,form,expiry,buy price,sell price,stock); Purchase(supplier,medicine,qty,unit cost,date); Sale(customer,medicine,qty,rate snapshot,total); ExpiryAlert(medicine,expiry,days left)",
 "Stock = opening + purchases - sales, cancelled rows excluded; sell rate is a per-sale snapshot; expired medicine is flagged, never sold; batch/expiry tracked per purchase",
 "FORBIDDEN: selling expired stock silently; stock never negative without explanation; near-expiry list (<=90 days) reviewed",
 "موجودی و تاریخ انقضای دواها را نشان بده","Show medicine stock and expiry dates"),
("library","excel","Library","کتابخانه","library books, امانت کتاب, کتابخانه ثبت, برگشت کتاب","build_database",
 "Book(title,author,subject,copies,shelf); Member(name,phone,membership date); Loan(book,member,loan date,due date,return date,status); Fine(member,days late,amount)",
 "Available copies = copies - active loans; overdue = due date passed and not returned; a returned loan is closed, never deleted; fine rule must come from the user, not invented",
 "FORBIDDEN: lending more copies than owned; overdue list exact by due date; member phone kept as text",
 "کتاب‌های امانت داده شده و دیرشده را پیدا کن","Find loaned and overdue books"),
("hotel","excel","Hotel","هوتل","hotel rooms, اتاق‌های هوتل, رزرو اتاق, مهمان هوتل","build_database",
 "Room(number,type,beds,rate per night,status); Guest(name,تذکره/پاسپورت,phone); Booking(guest,room,check-in,check-out,nights,total=nights*rate,paid,balance); Service(booking,item,amount)",
 "Nights = check-out - check-in, minimum 1; same room cannot have overlapping active bookings; rate snapshot per booking; cancelled booking keeps history and frees dates",
 "FORBIDDEN: double-booking a room; balance = total+services-paid; today's arrivals/departures listed",
 "اتاق‌های خالی امشب و رزروها را بساز","Build tonight's free rooms and bookings"),
("restaurant","excel","Restaurant","رستورانت","restaurant orders, سفارش رستورانت, میز رستورانت, منیوی غذا","build_database",
 "MenuItem(name,category,price,available); Table(number,seats,status); Order(table,date,items,qty,rate snapshot,total,status); Payment(order,amount,method)",
 "Order total = sum(qty*rate snapshot); cancelled order never counts in daily sales; table status frees only after payment/close; AFN and USD totals separate",
 "FORBIDDEN: changing menu price rewriting old orders; daily sales reconcile with payments; open orders per table unique",
 "سفارش‌های امروز رستورانت و فروش را حساب کن","Calculate today's restaurant orders and sales"),
("tailor","excel","Tailor","خیاطی","tailor orders, خیاطی سفارش, اندازه لباس, دوخت","build_database",
 "Customer(name,phone); Measurement(customer,قد,شانه,آستین,کمر,پاچه,date); Order(customer,garment,cloth,qty,price,advance,balance,due date,status); Delivery(order,date,received by)",
 "Latest measurement wins but old ones stay dated; balance = price-advance; due-date list sorted, overdue flagged; cloth provided by customer vs shop recorded separately",
 "FORBIDDEN: overwriting old measurements; advance never exceeds price without note; ready-but-not-delivered list exact",
 "سفارش‌های خیاطی و اندازه مشتری‌ها را ثبت کن","Register tailor orders and customer measurements"),
("printing","excel","Printing shop","چاپخانه","printing jobs, چاپ سفارش, چاپخانه, بنر و کارت","build_database",
 "Job(customer,product,size,qty,unit price,total,advance,balance,due,status); Material(paper/ink,stock,unit); Machine(name,status,last service); Delivery(job,date,receiver)",
 "Total = qty*unit price with size recorded (A4/A3/banner متر); rush jobs flagged with due time; material stock decreases by job usage; reprint due to shop error is not charged twice",
 "FORBIDDEN: charging reprint of shop's own mistake; balance reconciles; jobs due today listed first",
 "سفارش‌های چاپ و باقی‌مانده مشتری‌ها را بساز","Build print jobs and customer balances"),
("wedding-hall","excel","Wedding hall","تالار عروسی","wedding hall booking, تالار عروسی رزرو, محفل عروسی","build_database",
 "Hall(name,capacity,rate); Booking(customer,date,shift day/night,guests,total,advance,balance,status); Service(booking,food/music/decoration,amount); Payment(booking,date,amount)",
 "One hall+date+shift can have only one active booking; advance and balance derived from payments; guest count checked against capacity; cancellation terms recorded, not invented",
 "FORBIDDEN: double-booking same shift; calendar of booked dates exact; balance = total+services-paid",
 "رزروهای تالار عروسی این ماه را نشان بده","Show this month's wedding hall bookings"),
("real-estate","excel","Real estate","معاملات ملکی","real estate, خرید و فروش خانه, کرایه خانه, زمین فروشی","build_database",
 "Property(type,province,district,area جریب/متر,rooms,price,status); Owner(name,phone); Deal(property,buyer,seller,price,advance,commission,date,status); Rent(property,tenant,monthly rent,start,end,paid months,balance)",
 "Area unit always stated (جریب vs متر مربع never mixed); commission rule from user, snapshot per deal; sold property cannot be sold again; rent balance by month, partial payment kept",
 "FORBIDDEN: inventing ownership/documents; price per جریب computed only when area>0; available properties exclude sold/rented",
 "خانه‌های کرایی و فروشی را با قیمت ثبت کن","Register houses for rent and sale with prices"),
("car-rental","excel","Car rental","کرایه موتر","car rental, کرایه موتر ثبت, موتر کرایی","build_database",
 "Vehicle(plate,model,year,daily rate,status); Customer(name,تذکره,phone,licence); Rental(vehicle,customer,start,end,days,total=days*rate,deposit,paid,balance); Damage(rental,description,cost)",
 "Days = end-start minimum 1; overlapping rentals of same vehicle forbidden; deposit returned minus agreed damage only; fuel/odometer in-out recorded",
 "FORBIDDEN: renting a vehicle already out; balance includes damage only when agreed; overdue returns flagged",
 "موترهای کرایی و برگشت‌های دیرشده را بساز","Build rental cars and overdue returns"),
("repair-workshop","excel","Repair workshop","ورکشاپ ترمیم","repair workshop, ترمیم موتر, ورکشاپ سفارش, پرزه و اجرت","build_database",
 "Job(customer,vehicle/device,fault,received date,due,status); Part(job,part name,qty,unit price,total); Labour(job,description,amount); Payment(job,advance,paid,balance)",
 "Job total = parts + labour, each line priced; old part returned to customer recorded; estimate vs final cost both kept; warranty days stated per job",
 "FORBIDDEN: hiding part prices inside labour; balance reconciles; jobs waiting for parts listed separately",
 "کارهای ورکشاپ و قیمت پرزه‌ها را ثبت کن","Register workshop jobs and part prices"),
("farm","excel","Farm","زراعت","farm crops, زراعت ثبت, کشت و حاصل, زمین زراعتی","build_database",
 "Field(name,area جریب,crop,season); Input(field,seed/fertilizer/water,qty,cost,date); Harvest(field,crop,qty سیر/کیلو,date); Sale(crop,buyer,qty,rate,total,paid,balance)",
 "Area in جریب with سیر qualified (کابل/مزار) when used; cost per جریب and yield per جریب derived; input costs accumulate per field+season; unsold harvest stock = harvested - sold",
 "FORBIDDEN: mixing سیر standards silently; profit = sales - inputs per season; stock never negative",
 "کشت، مصارف و حاصل زمین را حساب کن","Calculate crops, costs and harvest"),
("livestock","excel","Livestock","مالداری","livestock, مالداری ثبت, گاو و گوسفند, شیر و تخم","build_database",
 "Animal(type,tag,age,sex,status); Feed(animal/group,feed type,qty,cost,date); Production(milk لیتر/eggs,date,qty); Sale(animal/product,buyer,price,paid,balance); Health(animal,vaccine/treatment,date,next due)",
 "Head count = births+purchases-deaths-sales, each event dated; milk per animal per day derived, not typed totals; vaccination due list by next date; dead animal marked, never deleted",
 "FORBIDDEN: deleting dead/sold animals from history; feed cost per لیتر milk computed; overdue vaccines flagged",
 "تعداد مال، شیر روزانه و واکسین‌ها را بساز","Build animal counts, daily milk and vaccines"),
("fuel-station-ops","excel","Fuel station operations","تانگ تیل","petrol diesel station, فروش پطرول دیزل, لیتر تیل, تانگ تیل حساب","build_database",
 "Tank(fuel type,capacity,opening لیتر); Purchase(supplier,fuel,لیتر,cost per لیتر,total); Sale(date,fuel,لیتر,rate snapshot,total,paid/قرض); DipReading(tank,date,measured لیتر,expected,variance)",
 "Stock لیتر = opening+purchases-sales per fuel, never mixed پطرول/دیزل/گاز; rate snapshot per sale; dip variance reported, not hidden by editing sales; قرض customers listed with balance",
 "FORBIDDEN: adjusting sales to match dip; negative tank stock flagged same day; daily لیتر and AFN totals reconcile",
 "فروش روزانه پطرول و دیزل و موجودی تانگ را حساب کن","Calculate daily petrol/diesel sales and tank stock"),
("gold-shop-ops","excel","Gold shop operations","طلا فروشی","gold shop operations, عیار طلا, اجرت ساخت, وزن طلا گرام","build_database",
 "Item(name,عیار 18/21/24,weight گرام,اجرت ساخت,price); Rate(date,عیار,price per گرام); Sale(customer,item,weight,rate snapshot,اجرت,total,paid,balance); BuyBack(customer,weight,عیار,rate,total)",
 "Price = weight*rate(عیار) + اجرت ساخت, rate snapshot per sale; old-gold exchange valued separately, not netted silently; weight in گرام with مثقال only if user states conversion; stock weight by عیار",
 "FORBIDDEN: mixing عیار rates; changing today's rate rewriting past sales; balance per customer exact",
 "قیمت طلا با عیار و اجرت ساخت را حساب کن","Calculate gold price with karat and making charge"),
("grocery-ops","excel","Grocery operations","خوراکه فروشی","grocery operations, خوراکه فروشی موجودی, قرض مشتری خوراکه","build_database",
 "Product(name,unit کیلو/دانه/کارتن,buy price,sell price,stock,expiry); Purchase(supplier,product,qty,unit cost); Sale(customer,product,qty,rate snapshot,total,paid,قرض); CustomerBalance(customer,total قرض,paid,balance)",
 "Stock derived from purchases-sales, returns restore stock; unit stated per product (سیر/چارک/پاو conversions explicit); قرض balance per customer from sale rows; expired goods flagged",
 "FORBIDDEN: typing stock directly; summing کیلو with دانه; customer قرض list reconciles with sales",
 "موجودی خوراکه و قرض مشتری‌ها را نشان بده","Show grocery stock and customer credit"),
("mobile-shop","excel","Mobile shop","موبایل فروشی","mobile shop, موبایل فروشی ثبت, IMEI موبایل, ضمانت موبایل","build_database",
 "Phone(brand,model,IMEI,buy price,sell price,status); Sale(customer,phone,price,paid,balance,warranty months); Repair(customer,phone,fault,cost,status); Accessory(name,qty,price,stock)",
 "IMEI unique, one sale per IMEI; warranty end = sale date + months; repair phone is customer's property, never shop stock; balance per customer derived",
 "FORBIDDEN: duplicate IMEI sale; deleting repair history; phones in stock exclude sold/repair units",
 "موبایل‌های موجود و فروخته‌شده با IMEI را بساز","Build available and sold phones by IMEI"),
("payroll-advanced","excel","Payroll advanced","معاشات پیشرفته","payroll calculation, معاش کارمند حساب, کسرات معاش, امتیازات","build_database",
 "Employee(name,ولد,بست,قدم,base معاش); Payroll(employee,month,اصل معاش,امتیازات,اضافه‌کاری,کسرات,مالیات,تقاعد,قابل تادیه); Advance(employee,date,amount,deducted month)",
 "قابل تادیه = اصل+امتیازات+اضافه‌کاری-کسرات-مالیات-تقاعد-پیش‌پرداخت, all formula; tax/pension rates only from user/official table given, never invented; month Jalali; paid status per employee+month unique",
 "FORBIDDEN: inventing tax rates; duplicate payroll row same month; totals row sums قابل تادیه only from data rows",
 "معاش این ماه کارمندان با کسرات را حساب کن","Calculate this month's payroll with deductions"),
("attendance-advanced","excel","Attendance advanced","حاضری پیشرفته","attendance register, حاضری کارمندان, غیرحاضری و رخصتی","build_database",
 "Employee(name,بست,department); Attendance(employee,date,حاضر/غیرحاضر/رخصتی/ماموریت); Leave(employee,type,start,end,days,balance); Summary(employee,month,present,absent,leave)",
 "One status per employee per day; رخصتی balance = entitlement - used, entitlement from user; ماموریت is not غیرحاضری; monthly summary counts by formula COUNTIFS",
 "FORBIDDEN: counting رخصتی as absence; duplicate day rows; summary matches daily rows",
 "حاضری ماهانه و مانده رخصتی را بساز","Build monthly attendance and leave balance"),
("government-registry","excel","Government registry","ثبت دولتی","government registry, وارده صادره, دوسیه و آرشیف, ثبت مکتوب","build_database",
 "Incoming(نمبر وارده,date,from,subject,branch,attachments,status); Outgoing(نمبر صادره,date,to,subject,reference); ArchiveFile(دوسیه نمبر,title,year,location,pages); Approval(request,requester,date,decision)",
 "وارده and صادره numbers sequential and unique per year; every مکتوب has subject+branch; archive location recorded before file is marked archived; اجراات status tracked, not free text only",
 "FORBIDDEN: reusing a وارده/صادره number; deleting a registered letter; pending اجراات list exact",
 "وارده و صادره مکتوب‌ها و دوسیه‌ها را ثبت کن","Register incoming/outgoing letters and files"),
("correspondence-advanced","excel","Correspondence advanced","مکاتبات پیشرفته","correspondence register, مکاتبات اداری, مرسل‌الیه و موضوع","build_database",
 "Letter(direction,number,date,party,subject,branch,attachments,status); FollowUp(letter,due date,action,owner,done); Archive(letter,file no,location)",
 "Direction وارده/صادره explicit; follow-up overdue flagged by due date; attachments count recorded; reply letter links to original number",
 "FORBIDDEN: letter without subject; closing follow-up without action note; unanswered وارده list exact",
 "مکتوب‌های بی‌جواب و پیگیری‌ها را پیدا کن","Find unanswered letters and follow-ups"),
("procurement-advanced","excel","Procurement advanced","تدارکات پیشرفته","procurement, تدارکات خرید, نرخ‌گیری, قرارداد خرید","build_database",
 "Request(item,qty,department,needed date,status); Quotation(request,supplier,unit price,delivery days); PurchaseOrder(supplier,item,qty,rate,total,status); Delivery(order,date,qty received,accepted/rejected)",
 "Chosen quotation reason recorded (price/delivery); received qty cannot exceed ordered without note; rejected goods not added to stock; total = qty*rate snapshot",
 "FORBIDDEN: purchase without request/quotation trail when rules require; partial delivery balance exact; supplier totals reconcile",
 "خریدهای تدارکات و تحویلی‌ها را ثبت کن","Register procurement purchases and deliveries"),
("warehouse-advanced","excel","Warehouse advanced","گدام پیشرفته","warehouse stock, تحویلخانه موجودی, ورود و خروج جنس","build_database",
 "Item(name,unit,opening stock); Movement(item,date,ورود/خروج,qty,reference,receiver); Stock(item,derived balance); Count(item,date,counted qty,variance)",
 "Balance = opening + ورود - خروج by formula; every خروج names receiver+reference; count variance reported, movement history never edited to hide it; unit per item fixed",
 "FORBIDDEN: negative balance without flag; خروج without تحویل گیرنده; variance list exact",
 "موجودی تحویلخانه و ورود و خروج جنس را حساب کن","Calculate warehouse stock and movements"),
("budget-advanced","excel","Budget advanced","بودجه پیشرفته","budget tracking, تخصیص بودجه, مصرف بودجه, مانده بودجه","build_database",
 "BudgetLine(code,title,تخصیص,period); Expense(line,date,description,amount,document no); Commitment(line,amount,status); Summary(line,allocated,spent,committed,remaining)",
 "Remaining = تخصیص - spent - committed, formula only; expense needs document/reference; overspend flagged before saving, not after; AFN/USD budget lines separate",
 "FORBIDDEN: spending beyond تخصیص silently; remaining typed by hand; line totals reconcile with expenses",
 "بودجه، مصرف و مانده هر ردیف را نشان بده","Show budget, spending and remaining per line"),
("invoice-design","excel","Invoice design","طرح بل","invoice design, بل فروش طرح, فاکتور چاپی","create_data_table",
 "Header(shop name,phone,address,بل نمبر,date,customer); Line(item,qty,unit,rate,amount=qty*rate); Footer(subtotal,discount,total,paid,balance,signature)",
 "بل نمبر unique sequential; amount and total are formulas; discount shown as its own line, never hidden in rate; print area fits one page with shop header repeated",
 "FORBIDDEN: typed line amounts; balance = total-paid; Dari headings canonical (بل، مجموع، باقی‌مانده)",
 "یک بل فروش چاپی با مجموع و باقی بساز","Build a printable sales invoice with total and balance"),
("receipt-design","excel","Receipt design","طرح رسید","receipt design, رسید پول, رسید پرداخت","create_data_table",
 "Receipt(رسید نمبر,date,received from,amount AFN/USD,for what,received by,signature); Counterfoil(same number,amount,date)",
 "Amount in figures and words both shown and equal; currency explicit, AFN/USD never ambiguous; receipt numbers sequential, cancelled receipt kept marked لغو",
 "FORBIDDEN: reusing receipt number; words/figures mismatch; payer and purpose always named",
 "رسید پول با مبلغ به حروف و عدد بساز","Build a money receipt with amount in words and figures"),
("report-design","excel","Report design","طرح گزارش","report design excel, گزارش ماهانه جدول, خلاصه گزارش","create_data_table",
 "Title(report name,period,prepared by,date); Table(group,measure,current,previous,change,change %); Notes(source,assumptions,exceptions)",
 "Change % = (current-previous)/previous with zero handled explicitly; totals above detail only when labelled; source sheet/range cited under table; print titles repeat",
 "FORBIDDEN: hard-typed totals copied from detail; percent stored as fraction; period and currency in title",
 "گزارش ماهانه با مقایسه ماه قبل بساز","Build a monthly report compared with last month"),
("dashboard-design","excel","Dashboard design","داشبورد","dashboard excel, داشبورد فروش, شاخص‌های کلیدی","execute_office_capability",
 "KPI(name,value,unit,period,target,variance); Chart(source range,type,title); Filter(period,branch,category)",
 "Every KPI is a formula linked to data, never typed; target variance = value-target with direction (good/bad) stated; charts read the same filtered range as KPIs; one screen, print fit",
 "FORBIDDEN: KPI typed from memory; chart without title/unit; stale period label",
 "داشبورد فروش با شاخص و نمودار بساز","Build a sales dashboard with KPIs and charts"),
("data-cleaning","excel","Data cleaning","پاک‌سازی داده","data cleaning, پاک کردن داده تکراری, اصلاح متن و عدد","execute_office_capability",
 "Issue(type,count,example cells); Fix(action,range,before,after); Log(date,action,rows affected)",
 "Work on a copy or preview first; text-numbers converted only where column is numeric; duplicates judged on key columns named by user; every bulk change logged with count",
 "FORBIDDEN: deleting rows without preview/count; trimming names that differ by ولد; formulas untouched by text fixes",
 "داده‌های تکراری و عددهای متنی را پاک کن","Clean duplicate data and text-numbers"),
("data-validation","excel","Data validation","اعتبارسنجی داده","data validation, لیست انتخابی, محدود کردن ورودی","execute_office_capability",
 "Rule(range,type list/number/date,choices or min-max,error message); Lists(sheet,choice values)",
 "Choices come from a Lists range, not typed inside rule when long; status choices canonical Dari; invalid existing values reported, not silently cleared; phone/date stay text where leading zero matters",
 "FORBIDDEN: validation that rejects existing valid history; blank allowed only when stated; error message in user's language",
 "برای حالت فروش لیست انتخابی بساز","Build a dropdown list for sale status"),
("pivot-analysis","excel","Pivot analysis","تحلیل پیوت","pivot table, جدول پیوت, خلاصه پیوت","execute_office_capability",
 "Source(range,headers); Pivot(rows,columns,values,sum/count/average); Filter(field,value)",
 "Source has one header row, no blank rows; value field aggregation named (sum of amount, not count); refresh after source change; grand total checked against source SUM",
 "FORBIDDEN: pivot on merged-header data; count presented as money total; stale pivot after edits",
 "از فروش‌ها جدول پیوت ماهانه بساز","Build a monthly pivot table from sales"),
("chart-storytelling","excel","Chart storytelling","نمودار و داستان داده","chart storytelling, نمودار فروش ماهانه, چارت مقایسه","execute_office_capability",
 "Message(one sentence takeaway); Data(categories,series,unit); Chart(type,title,axis labels,data labels)",
 "Chart type matches message (trend=line, compare=column, share=bar not pie when many slices); axis starts at zero for columns; title states finding+unit+period; source range cited",
 "FORBIDDEN: 3D/distorted charts; dual axis hiding scale; series without names",
 "نمودار فروش ماهانه با عنوان روشن بساز","Build a monthly sales chart with a clear title"),
("print-setup","excel","Print setup","تنظیم چاپ","print setup excel, تنظیم صفحه چاپ, سرصفحه چاپ","execute_office_capability",
 "Page(size A4,orientation,margins,fit); PrintArea(range,titles rows); HeaderFooter(title,date,page number)",
 "Print area excludes scratch columns; header row repeats on each page; fit-to-width checked in preview, font stays readable; RTL sheet prints right-to-left order",
 "FORBIDDEN: shrinking below readable size to force one page; totals row split from table; missing page numbers on multi-page register",
 "این جدول را برای چاپ A4 تنظیم کن","Set this table up for A4 printing"),
("formula-audit","excel","Formula audit","بررسی فرمول","formula audit, بررسی خطای فرمول, ردیابی فرمول","search_document",
 "Finding(cell,formula,issue,severity); Precedents(cell,ranges); Fix(old formula,new formula,verified value)",
 "Trace precedents before changing; hardcoded number inside formula flagged; inconsistent formula in a column compared with neighbours; fix verified by recalculated value",
 "FORBIDDEN: wrapping everything in IFERROR to hide errors; changing formula without naming affected cells; circular reference left unexplained",
 "فرمول‌های اشتباه و عددهای ثابت داخل فرمول را پیدا کن","Find wrong formulas and hard-coded numbers"),
("conditional-formatting","excel","Conditional formatting","قالب‌بندی شرطی","conditional formatting, رنگ شرطی باقی‌مانده, برجسته کردن سررسید","execute_office_capability",
 "Rule(range,condition,fill/font); Legend(meaning of each colour)",
 "Rule uses relative row reference so it follows each record; overdue/balance colours have a legend; rules do not paint the header/totals; duplicate rules removed",
 "FORBIDDEN: colour as the only record of status; white text on light fill; rule range covering whole column beyond data",
 "باقی‌مانده‌های سررسید گذشته را سرخ کن","Highlight overdue balances in red"),
("mail-merge","word","Mail merge","ادغام نامه","mail merge, نامه برای همه مشتری‌ها, چاپ لیبل گروهی","execute_office_capability",
 "MainDoc(text,merge fields); Source(names,addresses,amounts); Output(letters/envelopes/labels,count)",
 "Merge field names match source headers exactly; preview first+last record before printing all; missing address/amount listed, never blank-printed silently; Dari names RTL in field result",
 "FORBIDDEN: printing full batch without preview; inventing missing addresses; source totals changed by merge",
 "برای همه مشتری‌ها نامه با نام و باقی‌مانده بساز","Build letters for all customers with name and balance"),
("official-letter-advanced","word","Official letter advanced","مکتوب رسمی پیشرفته","official letter advanced, مکتوب رسمی ریاست, نامه اداری","execute_office_capability",
 "Letterhead(organization,branch); Meta(نمبر,date Jalali,مرسل‌الیه,موضوع); Body(intro,request,closing); Sign(name,title,امضا,مهر,attachments)",
 "موضوع one clear line; نمبر/date placeholders listed when missing, never invented; attachments count matches list; respectful Dari official tone, canonical terms (ریاست، شعبه، اجراات)",
 "FORBIDDEN: invented letter number/signature; Iranian substitutes for Afghan terms; body without clear request",
 "مکتوب رسمی به ریاست معارف بنویس","Write an official letter to the education directorate"),
("meeting-minutes-advanced","word","Meeting minutes advanced","صورت‌جلسه پیشرفته","meeting minutes advanced, صورت‌جلسه فیصله, جلسه و مسئول","execute_office_capability",
 "Header(title,date,time,place,chair,recorder); Attendees(name,role,present/absent); Agenda(item); Decision(فیصله,owner,due date); FollowUp(previous decisions,status)",
 "Every فیصله has owner+due date or is marked undecided; absent members listed, not silently dropped; previous decisions reviewed first; signatures chair+recorder",
 "FORBIDDEN: inventing decisions/attendees; decision without owner; minutes dated differently from meeting",
 "صورت‌جلسه امروز با فیصله‌ها و مسئول‌ها بساز","Build today's minutes with decisions and owners"),
("contract-drafting","word","Contract drafting","قرارداد نویسی","contract drafting, قرارداد کرایه, قرارداد کار, توافق‌نامه","execute_office_capability",
 "Parties(name,ولد,تذکره,address); Subject(property/service,description); Terms(amount,currency,payment dates,duration); Clauses(obligations,termination,dispute); Signatures(parties,witnesses,date)",
 "Amounts in figures+words, currency explicit; start/end dates Jalali and Gregorian only if user gives both; blank fields listed as placeholders; advise legal review for binding contracts, do not present as legal advice",
 "FORBIDDEN: inventing party identity or clauses user did not agree; hidden penalty terms; unsigned draft presented as final",
 "قرارداد کرایه خانه با شرایط پرداخت بنویس","Write a house rent contract with payment terms"),
("proposal-writing","word","Proposal writing","پیشنهاد نویسی","proposal writing, پروپوزل پروژه, پیشنهاد کاری","execute_office_capability",
 "Summary(problem,proposed solution); Plan(activities,timeline,responsible); Budget(item,qty,unit cost,total); Results(outputs,indicators)",
 "Budget total = sum of lines, formula-checked when table; timeline dates consistent with activities; indicators measurable (number+unit); assumptions and risks stated",
 "FORBIDDEN: budget lines that do not sum to total; promised results without activities; copied donor text presented as own",
 "پروپوزل پروژه با بودجه و زمان‌بندی بنویس","Write a project proposal with budget and timeline"),
("presentation-story","powerpoint","Presentation story","داستان ارائه","presentation story, ساختار ارائه, پیام اصلی اسلاید","insert_slide",
 "Opening(problem,audience); Middle(evidence,options,recommendation); Close(decision asked,next steps,owner,date)",
 "One message per slide, title states the point; evidence numbers cite source/period; closing asks a specific decision; speaker notes carry detail, slide stays short",
 "FORBIDDEN: wall-of-text slides; numbers without unit/period; ending without next step",
 "ارائه را مثل داستان با پیام روشن تنظیم کن","Structure the presentation as a clear story"),
("presentation-design","powerpoint","Presentation design","طرح ارائه","presentation design, طرح اسلاید زیبا, رنگ و فونت اسلاید","insert_slide",
 "Theme(colours,fonts,background); Layout(title,body,image,chart); Footer(slide number,date,organization)",
 "Contrast checked (no white-on-white, dark text on light); Dari slides RTL with right alignment; consistent title size/position; images credited/owned only",
 "FORBIDDEN: stretched images; more than two font families; text overflowing slide edge",
 "اسلایدها را با طرح یکدست و خوانا بساز","Build slides with a consistent readable design"),
("training-deck","powerpoint","Training deck","ارائه آموزشی","training deck, اسلاید درسی, هدف درس و تمرین","insert_slide",
 "Lesson(هدف درس,prerequisites); Content(concept,example,practice); Check(questions,answers in notes); Summary(key points,homework)",
 "هدف درس stated on first content slide; each concept has a local example; practice before summary; answers in speaker notes, not on question slide",
 "FORBIDDEN: teaching without practice/check; example numbers that do not compute; lesson longer than stated time without breaks",
 "اسلاید آموزشی حسابداری برای صنف بساز","Build accounting training slides for a class"),
("sales-deck","powerpoint","Sales deck","ارائه فروش","sales deck, اسلاید فروش محصول, قیمت و مزیت","insert_slide",
 "Product(name,problem it solves); Offer(price,currency,terms,warranty); Proof(customers,results,period); CallToAction(contact,next step)",
 "Price+currency+terms on offer slide, no hidden costs; proof numbers real and dated, never invented testimonials; comparison fair and sourced; contact details exact as given",
 "FORBIDDEN: invented customers/results; price without currency; pressure claims user did not approve",
 "اسلاید فروش محصول با قیمت و ضمانت بساز","Build a product sales deck with price and warranty"),
("accessibility-check","any","Accessibility check","دسترسی‌پذیری","accessibility check, خوانایی سند, کنتراست رنگ متن","read_document",
 "Issue(location,type,severity); Fix(action); Recheck(result)",
 "Heading order logical, alt text for meaningful images; colour contrast sufficient, colour never sole meaning; font size readable when printed; table headers marked",
 "FORBIDDEN: white-on-white or low-contrast text left; image-only information without text; merged cells breaking reading order",
 "خوانایی و کنتراست این سند را بررسی کن","Check this document's readability and contrast"),
("rtl-document","any","RTL document","سند راست‌به‌چپ","rtl document, راست به چپ دری, جهت متن فارسی","execute_office_capability",
 "Paragraph(direction,alignment,font complex-script); Numbers(phone,date,amount direction); Mixed(en terms inside Dari)",
 "Dari paragraphs RTL+right aligned, English LTR; phone/تذکره numbers keep order as typed; punctuation at correct visual end; headings centred only when design says",
 "FORBIDDEN: reversed phone/date digits; garbled mixed script; left-aligned Dari body text",
 "جهت متن دری و شماره‌ها را درست کن","Fix Dari text direction and numbers"),
("jalali-dates","any","Jalali dates","تاریخ شمسی","jalali dates, تاریخ شمسی تبدیل, ماه حمل حوت","insert_formula",
 "Date(Jalali text yyyy/mm/dd,month name حمل..حوت); Conversion(Gregorian only when user asks); Sorting(sortable key)",
 "Jalali months 31/31/31/31/31/31/30/30/30/30/30/29-30 days; text dates sort correctly only zero-padded yyyy/mm/dd; leap year اسفند 30 in leap years; never silently convert user's Jalali date to Gregorian",
 "FORBIDDEN: invalid day like 1403/07/31; mixing date systems in one column; invented conversion",
 "تاریخ‌های شمسی را مرتب و بررسی کن","Sort and validate Jalali dates"),
("afghan-addresses","any","Afghan addresses","آدرس افغانستان","afghan addresses, ولایت و ولسوالی, آدرس مشتری افغانستان","read_document",
 "Address(province ولایت,district ولسوالی,area ناحیه,street,house); Province(34 provinces list)",
 "Province from the 34-province list, district belongs to that province; Kabul ناحیه stated when known; address kept as user wrote it plus structured fields; phone 07xx as text",
 "FORBIDDEN: inventing district/province pairing; dropping ناحیه; reformatting phone losing leading zero",
 "آدرس‌ها را بر اساس ولایت و ولسوالی مرتب کن","Organize addresses by province and district"),
("backup-recovery","any","Backup and recovery","پشتیبان و بازیابی","backup recovery, نسخه پشتیبان فایل, بازیابی سند خراب","read_document",
 "Backup(file,date,location,version); Restore(source,checked date); Log(action,result)",
 "Backup before bulk edits, named with date; restore tested by opening copy, never overwrite only original; version kept until user confirms; no upload/sharing without explicit user action",
 "FORBIDDEN: overwriting the only copy; claiming backup exists unverified; sending file anywhere unasked",
 "قبل از تغییر بزرگ نسخه پشتیبان بگیر","Back up before a big change"),
]
SKILLS += [
# ---- new: Afghan/general domain systems (excel) ----
("bakery-ops","excel","Bakery operations","نانوایی","bakery operations, نانوایی فروش نان, آرد و خمیر","build_database",
 "Product(نان نوع,weight,price); Production(date,flour used کیلو,loaves made); Sale(customer/product,qty,rate,total,paid,قرض); FlourStock(opening,purchases,used,remaining)",
 "Loaves per کیلو flour tracked to spot waste; day-old bread discounted/marked, not sold as fresh; قرض customers (hotels/shops) balanced per customer; flour remaining derived",
 "FORBIDDEN: mixing flour کیلو with loaves count; negative flour stock; daily cash reconciles with sales",
 "فروش نان و مصرف آرد نانوایی را حساب کن","Calculate bakery bread sales and flour use"),
("butcher-shop","excel","Butcher shop","قصابی","butcher shop, قصابی گوشت, وزن گوشت کیلو","build_database",
 "Purchase(animal/meat,weight کیلو,cost per کیلو,total,date); Sale(customer,cut,weight,rate snapshot,total,paid,قرض); Stock(meat type,kg in,kg sold,kg left,waste kg)",
 "Sold+waste+left reconciles with purchased kg; rate per کیلو snapshot per sale; same-day meat freshness date shown; قرض per customer derived",
 "FORBIDDEN: hiding waste inside sales weight; rate change rewriting old sales; kg totals reconcile",
 "خرید و فروش گوشت قصابی را با کیلو ثبت کن","Register butcher meat purchases and sales by kilo"),
("clothing-shop","excel","Clothing shop","لباس فروشی","clothing shop, لباس فروشی موجودی, سایز و رنگ لباس","build_database",
 "Item(name,size,colour,buy price,sell price,stock); Sale(customer,item,qty,rate,total,paid,balance); Return(sale,date,reason,refund/exchange)",
 "Stock per size+colour, not just item name; exchange keeps both rows linked; discount line separate from rate; seasonal stock flagged",
 "FORBIDDEN: selling size with zero stock silently; deleting returned sale; balance per customer exact",
 "موجودی لباس بر اساس سایز و رنگ را بساز","Build clothing stock by size and colour"),
("shoe-shop","excel","Shoe shop","بوت فروشی","shoe shop, بوت فروشی سایز, کفش موجودی","build_database",
 "Item(model,size,colour,buy,sell,stock pairs); Sale(customer,item,pairs,rate,total,paid,balance); Repair(customer,shoe,fault,cost,status)",
 "Stock counted in pairs per size; one pair left flagged for reorder; repair shoes are customer property, not stock; warranty/exchange days stated",
 "FORBIDDEN: counting single shoe as pair; repair item in stock; size stock never negative unexplained",
 "موجودی بوت بر اساس سایز را نشان بده","Show shoe stock by size"),
("cosmetics-shop","excel","Cosmetics shop","لوازم آرایشی","cosmetics shop, لوازم آرایشی موجودی, تاریخ انقضای کریم","build_database",
 "Product(name,brand,expiry,buy,sell,stock); Sale(customer,product,qty,rate,total,paid,balance); Tester(product,opened date)",
 "Expiry tracked, expired removed from sale stock; tester units excluded from sellable stock; brand+shade distinguishes variants; قرض balance derived",
 "FORBIDDEN: selling expired cosmetics; tester counted as stock; near-expiry list reviewed",
 "موجودی و انقضای لوازم آرایشی را بساز","Build cosmetics stock and expiry"),
("electronics-shop","excel","Electronics shop","وسایل برقی","electronics shop, وسایل برقی فروشی, ضمانت وسیله برقی","build_database",
 "Item(name,brand,model,serial,buy,sell,stock,warranty months); Sale(customer,item,serial,price,paid,balance,warranty end); Service(item,fault,cost,status)",
 "Serial unique for big items; warranty end derived from sale date; service item ownership clear; instalment balance per customer",
 "FORBIDDEN: duplicate serial sale; warranty promised beyond supplier terms given; stock excludes service units",
 "وسایل برقی موجود و ضمانت‌ها را ثبت کن","Register electronics stock and warranties"),
("computer-shop","excel","Computer shop","کمپیوتر فروشی","computer shop, کمپیوتر و لپتاپ فروشی, ترمیم کمپیوتر","build_database",
 "Device(type,brand,model,serial,specs,buy,sell,status); Sale(customer,device,price,paid,balance,warranty); Repair(customer,device,fault,parts,labour,total,status)",
 "Specs recorded (RAM/storage) so price is explainable; repair total = parts+labour lines; data on customer device never copied/deleted without consent; serial unique",
 "FORBIDDEN: wiping customer data unasked; duplicate serial; repair balance reconciles",
 "لپتاپ‌های موجود و ترمیم‌ها را بساز","Build available laptops and repairs"),
("furniture-shop","excel","Furniture shop","فرنیچر فروشی","furniture shop, فرنیچر و مبل, سفارش فرنیچر","build_database",
 "Item(name,material,dimensions,buy/make cost,sell price,stock); Order(customer,item,qty,advance,balance,due,delivery); Delivery(order,date,address,receiver)",
 "Dimensions in متر/سانتی stated; made-to-order advance and due date tracked; delivery cost separate line; stock excludes customer orders",
 "FORBIDDEN: promising delivery date not agreed; balance = price+delivery-advance; overdue orders flagged",
 "سفارش‌های فرنیچر و تحویلی‌ها را ثبت کن","Register furniture orders and deliveries"),
("carpet-shop","excel","Carpet shop","قالین فروشی","carpet shop, قالین فروشی متر, قالین دستباف","build_database",
 "Carpet(type,origin,size متر مربع,material,buy,sell,status); Sale(customer,carpet,price,paid,balance); Repair/Wash(customer,carpet,service,cost,status)",
 "Price explainable by size متر مربع + type; each carpet unique item, sold once; wash/repair carpets are customer property; instalment balance derived",
 "FORBIDDEN: selling same carpet twice; size without unit; customer carpet in sale stock",
 "قالین‌های موجود با اندازه و قیمت را بساز","Build available carpets with size and price"),
("watch-repair","excel","Watch repair","ساعت سازی","watch repair, ترمیم ساعت, ساعت سازی سفارش","build_database",
 "Job(customer,watch brand,fault,received,due,estimate,status); Part(job,part,price); Payment(job,advance,total,balance); Sale(watch/strap/battery,price)",
 "Estimate vs final cost both kept, difference explained; customer watch tagged with job number; battery/strap sales separate from repair labour; uncollected jobs listed by age",
 "FORBIDDEN: final cost above estimate without customer approval note; losing job tag identity; balance reconciles",
 "سفارش‌های ترمیم ساعت و آماده‌ها را نشان بده","Show watch repair jobs and ready ones"),
("barber-salon","excel","Barber salon","سلمانی","barber salon, سلمانی نوبت, آرایشگاه مردانه","build_database",
 "Service(name,price,duration); Appointment(customer,barber,date,time,service,status); Sale(date,service,barber,amount,paid); BarberShare(barber,period,sales,share %)",
 "No overlapping appointments per barber; walk-in sales still recorded with barber; share % from agreement, snapshot per period; daily cash by barber reconciles",
 "FORBIDDEN: double-booked barber chair; share calculated on cancelled sales; price list current",
 "نوبت‌ها و فروش روزانه سلمانی را بساز","Build barber appointments and daily sales"),
("beauty-salon","excel","Beauty salon","سالون زیبایی","beauty salon, سالون زیبایی نوبت, آرایش عروس","build_database",
 "Service(name,price,duration); Booking(customer,service,date,time,advance,balance,status); Package(name,services,price); ProductStock(item,qty,expiry)",
 "Bridal/package booking blocks enough time; advance non-refundable only if stated to customer; product expiry tracked; privacy: customer list never shared",
 "FORBIDDEN: overlapping long services; inventing package contents; balance per booking exact",
 "رزروهای سالون زیبایی و پکیج عروس را ثبت کن","Register beauty salon bookings and bridal packages"),
("laundry-service","excel","Laundry service","لباسشویی","laundry service, خشکشویی لباس, شستن قالین و لباس","build_database",
 "Order(customer,items count,type,weight کیلو,rate,total,advance,balance,received,due,status); DamageNote(order,item,condition before)",
 "Count/weight recorded at intake with condition note; ready orders listed, uncollected aged; total = qty/weight*rate; lost-item claim recorded, not hidden",
 "FORBIDDEN: returning fewer items than intake without note; balance reconciles; overdue orders flagged",
 "سفارش‌های لباسشویی آماده و دیرشده را بساز","Build laundry orders ready and overdue"),
("photocopy-shop","excel","Photocopy shop","فوتوکاپی","photocopy shop, فوتوکاپی و پرنت, تایپ و اسکن","build_database",
 "Service(copy/print/scan/type,rate per page); Job(customer,service,pages,rate,total,paid); PaperStock(packs,used,remaining); MachineCounter(date,reading)",
 "Total = pages*rate, colour vs black rate separate; counter reading reconciles with billed pages; paper remaining derived; student discount rule explicit",
 "FORBIDDEN: billing pages not copied; counter variance hidden; daily cash reconciles",
 "فروش فوتوکاپی و پرنت روزانه را حساب کن","Calculate daily photocopy and print sales"),
("internet-cafe","excel","Internet cafe","انترنت کلب","internet cafe, انترنت کلب ساعت, گیم نت","build_database",
 "Station(number,type PC/console,status); Session(station,customer,start,end,minutes,rate,total,paid); Membership(customer,balance minutes/amount)",
 "Minutes derived from start/end, minimum charge rule stated; station cannot have two open sessions; membership balance decreases by use; daily total by station",
 "FORBIDDEN: overlapping sessions one station; negative membership balance; open sessions listed",
 "نشست‌های انترنت کلب و حساب هر کمپیوتر را بساز","Build internet cafe sessions per computer"),
("language-course","excel","Language course","کورس زبان","language course, کورس انگلیسی شاگرد, فیس کورس","build_database",
 "Course(language,level,teacher,start,end,fee); Student(name,phone,course,fee,paid,balance); Attendance(student,date,status); Test(student,date,score,total)",
 "Balance per student+course; level placement test recorded before enrolment claim; attendance % derived; certificate only when course completed+passed",
 "FORBIDDEN: certificate without completion; duplicate enrolment same course; fee totals reconcile",
 "شاگردان کورس زبان و فیس باقی را بساز","Build language course students and fee balances"),
("computer-course","excel","Computer course","کورس کمپیوتر","computer course, کورس کمپیوتر شاگرد, آموزش آفیس","build_database",
 "Course(topic,level,teacher,schedule,fee); Student(name,phone,course,paid,balance); LabSeat(student,session,computer); Project(student,title,status,marks)",
 "Lab seat capacity checked per session; project marks separate from attendance; fee balance derived; completion requires project+attendance rule stated",
 "FORBIDDEN: more students than computers silently; certificate without completion rule; balances exact",
 "کورس کمپیوتر و شاگردان و فیس را ثبت کن","Register computer course students and fees"),
("driving-school","excel","Driving school","آموزش رانندگی","driving school, آموزش رانندگی شاگرد, جواز رانندگی","build_database",
 "Student(name,تذکره,phone,fee,paid,balance); Lesson(student,instructor,vehicle,date,hours); Test(student,date,result); Vehicle(plate,status,service due)",
 "Hours accumulate per student toward required total from user; instructor+vehicle not double-booked; test result recorded as given, never promised pass; vehicle service due flagged",
 "FORBIDDEN: guaranteeing licence/pass; overlapping lessons same vehicle; balance reconciles",
 "درس‌های رانندگی و ساعات هر شاگرد را بساز","Build driving lessons and hours per student"),
("kindergarten","excel","Kindergarten","کودکستان","kindergarten, کودکستان اطفال, فیس کودکستان","build_database",
 "Child(name,age,guardian,phone,emergency contact); Fee(child,month,amount,paid,balance); Attendance(child,date,present/absent,picked up by); Health(child,allergy,vaccine note)",
 "Pickup person recorded, child released only to listed guardian; allergy note visible to staff list; fee balance per month; age from birth date given, not guessed",
 "FORBIDDEN: releasing child to unlisted person in records; inventing health info; balances exact",
 "اطفال کودکستان و فیس و حاضری را بساز","Build kindergarten children, fees and attendance"),
("university-admin","excel","University admin","اداره پوهنتون","university admin, پوهنتون محصل, سمستر و نمره","build_database",
 "Student(name,ولد,faculty,department,semester,id); Course(code,title,credits,teacher,semester); Grade(student,course,marks,total,grade); Fee(student,semester,amount,paid,balance)",
 "Credit-weighted average = sum(marks%*credits)/sum(credits); grade scale from institution, not invented; student id unique; fee balance per semester",
 "FORBIDDEN: inventing grade scale; duplicate student id; GPA formula verified on sample",
 "محصلان، نمره‌ها و فیس سمستر را بساز","Build students, grades and semester fees"),
("dental-clinic","excel","Dental clinic","کلینیک دندان","dental clinic, دندان داکتر مریض, تداوی دندان","build_database",
 "Patient(name,ولد,age,phone); Treatment(patient,tooth,procedure,sessions,total fee,paid,balance); Appointment(patient,date,time,doctor,status); Material(item,stock,expiry)",
 "Tooth number/position recorded per procedure; multi-session treatment balance tracks completed sessions; cancelled appointment frees slot; material expiry flagged",
 "FORBIDDEN: diagnosis/treatment invented by model; balance = fee-paid; today's appointments sorted",
 "مریضان دندان و جلسات تداوی را ثبت کن","Register dental patients and treatment sessions"),
("eye-clinic","excel","Eye clinic","کلینیک چشم","eye clinic, چشم داکتر, نمره عینک, معاینه چشم","build_database",
 "Patient(name,age,phone); Exam(patient,date,right eye,left eye,diagnosis by doctor); Glasses(patient,lens power,frame,price,advance,balance,ready date)",
 "Right/left eye values never swapped; lens power copied exactly as prescribed; glasses ready list by date; balance derived",
 "FORBIDDEN: changing prescription values; swapping eyes; ready glasses list exact",
 "معاینه چشم و سفارش عینک را بساز","Build eye exams and glasses orders"),
("veterinary-clinic","excel","Veterinary clinic","وترنری","veterinary clinic, تداوی حیوان, وترنر مال","build_database",
 "Owner(name,phone,village); Animal(owner,type,age,tag); Visit(animal,date,complaint,treatment by vet,fee,paid,balance); Vaccine(animal,type,date,next due)",
 "Animal linked to owner, tag when present; vaccine due list; medicine dose only as vet recorded; balance per owner",
 "FORBIDDEN: prescribing dose by model; deleting visit history; overdue vaccines flagged",
 "حیوانات مریض و واکسین بعدی را ثبت کن","Register sick animals and next vaccines"),
("blood-bank","excel","Blood bank","بانک خون","blood bank, بانک خون گروپ, اهدای خون","build_database",
 "Donor(name,phone,blood group,last donation date,eligible date); Unit(group,donation date,expiry,status); Issue(unit,hospital,patient ref,date)",
 "Group exact (A+/O- etc), issue only matching/compatible per hospital rule given; expired unit never issued; donor eligibility interval from medical rule given, not invented; stock by group derived",
 "FORBIDDEN: issuing expired/mismatched unit; inventing eligibility rules; stock by group reconciles",
 "موجودی خون بر اساس گروپ و انقضا را نشان بده","Show blood stock by group and expiry"),
("ambulance-service","excel","Ambulance service","امبولانس","ambulance service, سفر امبولانس, انتقال مریض","build_database",
 "Vehicle(plate,status,driver); Trip(patient,from,to,date,time,km,fee,paid,balance); Fuel(vehicle,date,لیتر,cost); Maintenance(vehicle,date,work,cost,next due)",
 "Vehicle cannot be on two trips at once; fee rule (per km/fixed) stated; emergency trip never delayed by paperwork fields; maintenance due flagged",
 "FORBIDDEN: double-assigning vehicle; inventing medical condition; trip balance exact",
 "سفرهای امبولانس و مصارف موتر را بساز","Build ambulance trips and vehicle costs"),
("construction-company","excel","Construction company","شرکت ساختمانی","construction company, پروژه ساختمانی, مصارف ساختمان","build_database",
 "Project(name,client,contract amount,start,due,status); Cost(project,material/labour/machine,amount,date,document); Payment(client,project,date,amount); Progress(project,stage,percent,date)",
 "Spent vs contract amount variance shown; progress % from engineer/user, not guessed; payment cumulative vs contract; material stock per site",
 "FORBIDDEN: progress invented; cost without document reference; remaining contract = amount-paid",
 "پروژه ساختمانی، مصارف و پیشرفت را حساب کن","Calculate construction project costs and progress"),
("building-materials","excel","Building materials","مواد ساختمانی","building materials, سمنت و خشت, مواد ساختمانی موجودی","build_database",
 "Material(name,unit بوجی/دانه/متر,buy,sell,stock); Purchase(supplier,material,qty,cost); Sale(customer,material,qty,rate,total,paid,قرض,delivery); Delivery(sale,vehicle,address,date)",
 "Unit per material fixed (سمنت بوجی, خشت دانه, سیخ کیلو/تن); stock derived; delivery charge separate; قرض per contractor/customer",
 "FORBIDDEN: mixing تن with کیلو silently; negative stock; balances reconcile",
 "موجودی سمنت، خشت و سیخ و قرض مشتری را بساز","Build cement, brick and steel stock and credit"),
("hardware-store","excel","Hardware store","ابزار فروشی","hardware store, ابزار فروشی موجودی, پیچ و میخ","build_database",
 "Item(name,size,unit دانه/بسته/کیلو,buy,sell,stock); Sale(customer,item,qty,rate,total,paid,balance); Purchase(supplier,item,qty,cost)",
 "Size distinguishes items (پیچ سایز); pack vs piece price explicit; stock derived; slow items flagged by last sale date",
 "FORBIDDEN: selling pack at piece price; stock typed by hand; balance exact",
 "موجودی ابزار بر اساس سایز را نشان بده","Show hardware stock by size"),
("paint-shop","excel","Paint shop","رنگ فروشی","paint shop, رنگ فروشی گیلن, رنگ ساختمان","build_database",
 "Paint(brand,colour code,type,unit گیلن/لیتر,buy,sell,stock); Sale(customer,paint,qty,rate,total,paid,balance); MixOrder(customer,colour code,qty,date)",
 "Colour code recorded so reorder matches; unit گیلن vs لیتر never mixed; mixed paint cannot return to stock; stock derived",
 "FORBIDDEN: returning mixed paint to stock; colour without code for mix; balances exact",
 "موجودی رنگ با کود رنگ را بساز","Build paint stock with colour codes"),
("plumbing-service","excel","Plumbing service","نلدوانی","plumbing service, نلدوان کار, ترمیم نل و پایپ","build_database",
 "Job(customer,address,problem,date,status); Material(job,item,qty,price); Labour(job,amount); Payment(job,advance,total,balance,warranty days)",
 "Total = materials+labour lines; address+phone exact for visit; warranty on workmanship stated; emergency jobs flagged",
 "FORBIDDEN: hiding material cost in labour; job without address; balance reconciles",
 "کارهای نلدوانی و مصارف مواد را ثبت کن","Register plumbing jobs and material costs"),
("electrician-service","excel","Electrician service","برق‌کاری","electrician service, برق‌کار کار, سیم‌کشی ساختمان","build_database",
 "Job(customer,address,work,date,status); Material(job,wire/switch/breaker,qty,price); Labour(job,amount); SafetyNote(job,power off checked,tester)",
 "Safety check recorded before work; material sizes (سیم مقطع) recorded; total lines priced; warranty stated",
 "FORBIDDEN: advising unsafe live-wire work; material without size; balance exact",
 "کارهای برق‌کاری و مواد مصرفی را بساز","Build electrician jobs and materials"),
("welding-workshop","excel","Welding workshop","ولدنگ کاری","welding workshop, ولدنگ دروازه, آهن‌کاری سفارش","build_database",
 "Order(customer,item دروازه/کلکین,dimensions,material,price,advance,balance,due,status); Material(iron profile,qty,stock); Delivery(order,date,installer)",
 "Dimensions متر/سانتی exact; advance before material purchase tracked; installation cost separate; overdue orders flagged",
 "FORBIDDEN: cutting material before dimensions confirmed in record; balance = price+install-advance; stock derived",
 "سفارش دروازه و کلکین آهنی را ثبت کن","Register iron door and window orders"),
("carpentry-shop","excel","Carpentry shop","نجاری","carpentry, نجاری دروازه چوبی, الماری سفارش","build_database",
 "Order(customer,item,wood type,dimensions,price,advance,balance,due,status); WoodStock(type,متر مکعب/تخته,remaining); Delivery(order,date,address)",
 "Wood type+dimensions drive price; customer-supplied wood recorded separately; drying/seasoning note when relevant; balance derived",
 "FORBIDDEN: substituting wood type silently; overdue orders list; stock never negative",
 "سفارش‌های نجاری و چوب موجود را بساز","Build carpentry orders and wood stock"),
("auto-parts","excel","Auto parts","پرزه فروشی موتر","auto parts, پرزه موتر فروشی, پرزه کرولا","build_database",
 "Part(name,vehicle model,year,part no,buy,sell,stock); Sale(customer,part,qty,rate,total,paid,balance); Return(sale,reason,condition,refund)",
 "Fitment model+year recorded, wrong-part return reason tracked; part number distinguishes variants; stock derived; used vs new part labelled",
 "FORBIDDEN: selling used part as new; fitment guessed; balance exact",
 "پرزه‌های موتر بر اساس مودل را نشان بده","Show auto parts by vehicle model"),
("tyre-shop","excel","Tyre shop","تایر فروشی","tyre shop, تایر موتر فروشی, سایز تایر","build_database",
 "Tyre(brand,size,buy,sell,stock); Sale(customer,vehicle,tyre,qty,rate,total,paid,balance); Service(puncture/balance/alignment,price,date)",
 "Size exact (e.g. 195/65R15) copied; old tyre trade-in valued separately; service income separate from tyre sales; stock per size",
 "FORBIDDEN: size typo merging variants; trade-in hidden in discount; stock reconciles",
 "موجودی تایر بر اساس سایز و خدمات را بساز","Build tyre stock by size and services"),
("car-wash","excel","Car wash","موتر شویی","car wash, موتر شویی فروش, شستن موتر","build_database",
 "Service(name,vehicle type,price); Sale(date,plate,service,amount,paid,worker); Worker(name,period,cars washed,share); Expense(water/soap/electricity,amount)",
 "Price by vehicle type explicit; worker share from agreement; daily cars count reconciles with sales; expense per car derived",
 "FORBIDDEN: share on cancelled sale; plate recorded wrong; daily cash exact",
 "فروش روزانه موتر شویی و سهم کارگر را حساب کن","Calculate daily car wash sales and worker share"),
("transport-company","excel","Transport company","شرکت ترانسپورتی","transport company, باربری موتر بار, کرایه بار","build_database",
 "Vehicle(plate,type,capacity تن,driver); Shipment(customer,from,to,goods,weight تن,freight,advance,balance,status); Trip(vehicle,shipment,depart,arrive,fuel لیتر,expenses)",
 "Weight vs capacity checked; freight rule per تن/route stated; balance on delivery; fuel per trip tracked",
 "FORBIDDEN: overloading beyond capacity in plan; balance hidden; vehicle double-assigned",
 "بارها، کرایه و باقی‌مانده ترانسپورت را بساز","Build shipments, freight and balances"),
("taxi-fleet","excel","Taxi fleet","تکسی","taxi fleet, تکسی روزانه حساب, راننده تکسی","build_database",
 "Vehicle(plate,driver,status); DayLog(vehicle,date,km start,km end,income,fuel,expenses,net); Maintenance(vehicle,date,work,cost,next due)",
 "Net = income-fuel-expenses formula; km driven = end-start, negative flagged; driver share/rent rule explicit; maintenance due by km/date",
 "FORBIDDEN: typed net income; km rollback hidden; daily totals reconcile",
 "حساب روزانه تکسی‌ها و مصرف تیل را بساز","Build daily taxi accounts and fuel use"),
("courier-service","excel","Courier service","رساندن بسته","courier service, بسته رسانی, پست و پارسل","build_database",
 "Parcel(tracking no,sender,receiver,phone,from,to,weight,fee,paid,status); Delivery(parcel,date,received by,signature); Return(parcel,reason,date)",
 "Tracking number unique; status chain received->in transit->delivered/returned; receiver identity recorded; fee by weight/route rule stated",
 "FORBIDDEN: duplicate tracking number; delivered without receiver; undelivered list exact",
 "بسته‌های رسانده‌نشده و وضعیت هر بسته را نشان بده","Show undelivered parcels and each status"),
("travel-agency","excel","Travel agency","آژانس مسافرتی","travel agency, تکت طیاره, ویزه و سفر","build_database",
 "Client(name,پاسپورت,phone); Booking(client,route,date,airline,ticket no,price,paid,balance,status); VisaCase(client,country,documents,status,fee)",
 "Ticket number/passport copied exactly; balance before travel flagged; visa outcome recorded as decided by embassy, never promised; refund/cancel terms noted",
 "FORBIDDEN: guaranteeing visa; passport number altered; balances exact",
 "رزرو تکت و قضیه‌های ویزه را ثبت کن","Register ticket bookings and visa cases"),
("money-exchange","excel","Money exchange","صرافی","money exchange, صرافی نرخ دالر, تبدیل پول","build_database",
 "Rate(date,currency,buy rate,sell rate); Exchange(customer,from currency,amount,rate snapshot,to amount,commission); CashBox(currency,opening,in,out,closing)",
 "To amount = amount*rate snapshot, direction explicit; buy/sell rate never swapped; cash box per currency reconciles; large transaction identity recorded per rules given",
 "FORBIDDEN: mixing currencies in one total; rate changed after exchange; closing cash formula",
 "نرخ روز و تبدیل‌های صرافی را حساب کن","Calculate daily rates and exchanges"),
("microfinance","excel","Microfinance","قرضه کوچک","microfinance, قرضه کوچک قسط, وام گروهی","build_database",
 "Client(name,ولد,phone,group); Loan(client,principal,term months,instalment,start,status); Repayment(loan,date,amount,balance after); Arrears(loan,days late,amount due)",
 "Balance = principal+agreed charges-repayments, charges only as contracted; instalment schedule dates generated, arrears aged; group guarantee recorded when used",
 "FORBIDDEN: hidden charges; repayment not reducing balance; arrears list exact",
 "قرضه‌ها، قسط‌ها و دیرکردها را بساز","Build loans, instalments and arrears"),
("insurance-records","excel","Insurance records","بیمه","insurance records, بیمه موتر و صحت, حق بیمه","build_database",
 "Policy(holder,type,number,start,end,premium,paid,balance); Claim(policy,date,event,amount claimed,status,paid); Renewal(policy,due date,reminder)",
 "Expiry/renewal list by date; claim status from insurer decision, not promised; premium balance derived; policy number exact",
 "FORBIDDEN: promising claim approval; expired policy shown active; balances exact",
 "پالیسی‌های بیمه و ختم آن‌ها را نشان بده","Show insurance policies and expiries"),
("ngo-project","excel","NGO project","پروژه موسسه","ngo project, پروژه موسسه گزارش, مستفیدین پروژه","build_database",
 "Project(name,donor,area,start,end,budget); Beneficiary(name,ولد,village,household size,service received,date); Activity(project,type,date,participants,output); Expense(project,line,amount,document)",
 "Beneficiary counted once per service, duplicates checked by name+ولد+village; expense vs budget line remaining; output vs target variance; personal data minimal and never shared",
 "FORBIDDEN: double-counting beneficiaries; expense without document; sharing beneficiary list unasked",
 "مستفیدین و مصارف پروژه موسسه را بساز","Build NGO beneficiaries and project expenses"),
("charity-fund","excel","Charity fund","صندوق خیریه","charity fund, کمک خیریه ثبت, زکات و صدقه","build_database",
 "Donation(donor or anonymous,date,amount,currency,purpose); Aid(recipient,need,amount,date,approved by); FundBalance(purpose,received,given,remaining)",
 "Restricted purpose money spent only on that purpose; anonymous donor stays anonymous; remaining per purpose derived; approval recorded before aid",
 "FORBIDDEN: mixing زکات/restricted funds with general; naming anonymous donor; balance reconciles",
 "کمک‌های رسیده و داده‌شده صندوق را حساب کن","Calculate charity received and given"),
("mosque-admin","excel","Mosque administration","اداره مسجد","mosque admin, مسجد مصارف و کمک, امام و موذن","build_database",
 "Donation(date,amount,purpose,donor optional); Expense(category برق/آب/ترمیم,amount,date,document); Staff(role,name,monthly amount,paid); Asset(item,condition,location)",
 "Donation purpose respected; expenses documented; staff payment status per month; asset list checked periodically",
 "FORBIDDEN: spending restricted donation elsewhere; undocumented expense; balance per purpose exact",
 "کمک‌ها و مصارف مسجد را ثبت کن","Register mosque donations and expenses"),
("sports-club","excel","Sports club","کلب ورزشی","sports club, کلب فوتبال بازیکن, مسابقات ورزشی","build_database",
 "Player(name,age,position,phone,fee paid); Match(date,opponent,venue,score,result); Training(date,attendance); Equipment(item,qty,condition)",
 "Match result/score recorded as played; player fee balance; attendance % derived; equipment issued/returned tracked",
 "FORBIDDEN: inventing match results; duplicate player; fee balances exact",
 "بازیکنان، مسابقات و فیس کلب را بساز","Build players, matches and club fees"),
("gym-management","excel","Gym management","جیم و بدنسازی","gym management, جیم عضویت, بدنسازی فیس ماهانه","build_database",
 "Member(name,phone,plan,start,end,fee,paid,balance); Attendance(member,date); Trainer(name,members,share); Equipment(name,status,service due)",
 "Membership end derived from plan; expired members list; trainer share rule explicit; equipment out-of-service flagged",
 "FORBIDDEN: active list including expired; balance typed; share on unpaid fees unless agreed",
 "اعضای جیم و ختم عضویت‌ها را نشان بده","Show gym members and membership expiries"),
("event-planning","excel","Event planning","برنامه و محفل","event planning, محفل برنامه‌ریزی, مهمانان محفل","build_database",
 "Event(name,date,venue,expected guests,budget); Guest(name,phone,invited,confirmed,attended); Vendor(service,price,advance,balance); Task(item,owner,due,done)",
 "Confirmed vs expected guest count drives catering qty; vendor balance derived; task overdue flagged; budget spent vs planned variance",
 "FORBIDDEN: vendor paid beyond contract silently; guest count guessed for catering; balances exact",
 "مهمانان، فروشنده‌ها و بودجه محفل را بساز","Build event guests, vendors and budget"),
]
SKILLS += [
# ---- new: Excel techniques ----
("lookup-mastery","excel","Lookup mastery","جستجوی پیشرفته","lookup xlookup index match, جستجوی نام از جدول, پیدا کردن قیمت جنس","insert_formula",
 "Key(id/name exact); Table(keys,values); Result(formula,not-found handling)",
 "Exact match (0/FALSE) for IDs; XLOOKUP only on Microsoft 365, INDEX+MATCH for older Office; duplicate keys reported before lookup; not-found shows clear message, not 0 price",
 "FORBIDDEN: approximate match on IDs; hiding missing key with blank price; lookup range missing last rows",
 "قیمت جنس را از جدول نرخ پیدا کن","Look up item price from the rate table"),
("sumifs-reporting","excel","SUMIFS reporting","جمع شرطی","sumifs report, جمع فروش شرطی, مجموع بر اساس حالت","insert_formula",
 "Data(amount,status,date,branch); Criteria(status=فروخته‌شده,month,branch); Report(group,total formula)",
 "Sum and criteria ranges same size/rows; cancelled/returned excluded by status criteria; AFN/USD separate reports; report total cross-checked with source SUM",
 "FORBIDDEN: criteria label not matching sheet status text; summing قرض as cash; ranges offset by one row",
 "جمع فروش هر شعبه در این ماه را حساب کن","Sum sales per branch this month"),
("text-functions","excel","Text functions","توابع متن","text functions excel, جدا کردن نام و تخلص, ترکیب متن خانه","insert_formula",
 "Source(full name,phone,code); Result(first,last,cleaned,combined); Rule(delimiter,trim)",
 "TRIM/CLEAN before splitting; Dari names may have compound parts, split rule confirmed on samples; phone stays text; TEXTJOIN only on newer Excel, CONCAT/& fallback",
 "FORBIDDEN: splitting ولد into surname wrongly; converting phone to number; overwriting source column",
 "نام و تخلص را از یک ستون جدا کن","Split first and last name from one column"),
("date-arithmetic","excel","Date arithmetic","حساب تاریخ","date arithmetic excel, تفاوت دو تاریخ, سررسید قرض روز","insert_formula",
 "Dates(start,due,today); Result(days between,age,overdue days); Calendar(Jalali text vs Excel date)",
 "Excel dates are numbers, Jalali text needs explicit conversion/sort key; overdue = today-due only when balance>0; month length from calendar, not 30 assumed; EDATE/DATEDIF version checked",
 "FORBIDDEN: subtracting Jalali text as numbers; age from guessed birth date; due date before start unflagged",
 "روزهای دیرکرد قرض‌ها را حساب کن","Calculate overdue days for debts"),
("financial-functions","excel","Financial functions","توابع مالی","financial functions excel, قسط وام pmt, سود و اصل قرض","insert_formula",
 "Loan(principal,rate per period,periods,payment); Schedule(period,payment,interest,principal,balance)",
 "Rate period matches payment period (monthly rate with monthly قسط); sign convention stated (money out negative); schedule balance ends at 0; fees separate from interest",
 "FORBIDDEN: annual rate used as monthly; schedule not amortizing to zero; hidden fees in rate",
 "قسط ماهانه قرض را با جدول پرداخت حساب کن","Calculate monthly loan instalment with schedule"),
("statistical-analysis","excel","Statistical analysis","تحلیل آماری","statistical analysis excel, میانگین و میانه, انحراف معیار نمره","insert_formula",
 "Data(values,groups); Summary(count,average,median,min,max,stdev); Note(missing values meaning)",
 "Missing vs zero decided before AVERAGE; median reported beside average when outliers exist; sample vs population STDEV chosen deliberately; group counts shown with averages",
 "FORBIDDEN: average of averages without weights; hiding n count; percent from tiny base unlabelled",
 "میانگین، میانه و بیشترین نمره صنف را حساب کن","Calculate class average, median and max"),
("dynamic-arrays","excel","Dynamic arrays","آرایه پویا","dynamic arrays, filter unique sort excel, لیست یکتا خودکار","insert_formula",
 "Source(table); Formula(FILTER/UNIQUE/SORT/TAKE); Spill(range,blocked check)",
 "Microsoft 365 only, fail closed on older Office with pivot/helper alternative; spill range kept empty; UNIQUE on key column, not whole row by accident; result count verified",
 "FORBIDDEN: dynamic formula in old Excel file silently broken; spill blocked by typed values; unique list missing new rows",
 "لیست یکتای مشتری‌ها را خودکار بساز","Build a unique customer list automatically"),
("power-query-cleaning","excel","Power Query cleaning","پاک‌سازی با پاور کوئری","power query, وارد کردن داده و پاک‌سازی, یکجا کردن فایل‌ها","list_office_capabilities",
 "Source(files/tables); Steps(type,trim,split,merge); Output(table,refresh note)",
 "Check OMNIX capability first, never promise Query steps the tool cannot run; types set explicitly (phone text, amount number); refresh path documented; source files untouched",
 "FORBIDDEN: claiming Power Query ran when only described; type guessing losing leading zeros; overwriting source",
 "چند فایل فروش را یکجا و پاک کن","Combine and clean several sales files"),
("what-if-analysis","excel","What-if analysis","تحلیل سناریو","what if analysis, سناریوی قیمت و فروش, جدول حساسیت","insert_formula",
 "Inputs(price,qty,cost); Scenarios(base,optimistic,pessimistic); Output(profit per scenario)",
 "Only stated inputs vary, base case unchanged; data table references correct input cell; scenario labels explain assumptions; result compared with break-even",
 "FORBIDDEN: changing real data to test scenario; unlabelled assumptions; circular input reference",
 "اگر قیمت بالا برود سود چقدر می‌شود","What happens to profit if price rises"),
("goal-seek-solver","excel","Goal Seek and Solver","هدف و حل‌کننده","goal seek solver, رسیدن به سود هدف, کمترین هزینه","list_office_capabilities",
 "Target(cell,value); Changing(input cell); Constraints(min/max,integer)",
 "Check capability availability first; one changing cell for Goal Seek, constraints listed for Solver; solution verified by substituting back; unrealistic input flagged",
 "FORBIDDEN: promising Solver result without running it; solution violating stated constraints; overwriting original input without copy",
 "برای سود هدف قیمت فروش چقدر باشد","What sale price reaches the profit target"),
("named-ranges","excel","Named ranges","نام محدوده","named ranges excel, نام دادن محدوده, نرخ ثابت نام‌دار","execute_office_capability",
 "Name(scope workbook/sheet,range); Use(formulas referencing name); Audit(unused/broken names)",
 "Name describes content (نرخ_دالر), no spaces; workbook scope unless sheet-local intended; broken #REF names reported; renaming updates formulas checked",
 "FORBIDDEN: name hiding a constant that changes monthly; duplicate name different scope unlabelled; name pointing to wrong sheet",
 "برای جدول نرخ نام محدوده بساز","Create a named range for the rate table"),
("table-styles","excel","Table styles","سبک جدول","excel table style, جدول رسمی اکسل, ردیف مجموع جدول","create_data_table",
 "Table(range,headers,style,total row); Columns(formula columns,structured refs)",
 "One header row, unique headers; total row uses SUBTOTAL so filters work; structured references adapt when rows added; banded rows keep Dari text readable",
 "FORBIDDEN: merged cells inside table; total row summing filtered-out rows unlabelled; duplicate header names",
 "این داده را جدول رسمی با ردیف مجموع کن","Make this data a formal table with total row"),
("sparklines","excel","Sparklines","نمودار کوچک","sparklines excel, روند فروش در یک خانه, نمودار مینی","execute_office_capability",
 "Data(monthly series per row); Sparkline(type line/column,range,cell); Axis(min/max shared or per row)",
 "Same axis scale when comparing rows; missing month shown as gap/zero deliberately; label column names the series; check capability before promising",
 "FORBIDDEN: per-row axis making small look big unlabelled; sparkline over text values; no period labels",
 "روند فروش هر جنس را در یک خانه نشان بده","Show each item's sales trend in one cell"),
("slicers-timelines","excel","Slicers and timelines","فیلتر دکمه‌ای","slicers timelines, فیلتر شعبه و ماه, دکمه انتخاب جدول","execute_office_capability",
 "Pivot/Table(source); Slicer(field,buttons); Timeline(date field,month level)",
 "Slicer connected to intended pivot/table only; clear-filter state visible; timeline needs real Excel dates, not Jalali text; print shows selected filter",
 "FORBIDDEN: slicer filtering wrong report; hidden filter changing totals unlabelled; timeline on text dates",
 "برای شعبه و ماه فیلتر دکمه‌ای بساز","Build button filters for branch and month"),
("form-controls","excel","Form controls","کنترول فورم","form controls excel, چک‌باکس و لیست کشویی, دکمه انتخاب","execute_office_capability",
 "Control(checkbox/dropdown/option,linked cell); List(choices); Result(formula reading linked cell)",
 "Linked cell documented and labelled; dropdown index vs value distinguished; controls do not cover data; check capability, no VBA/macros promised",
 "FORBIDDEN: macro/VBA promise; unlabelled linked cell changing totals; control hiding data",
 "چک‌باکس پرداخت‌شده برای هر فروش بساز","Build a paid checkbox for each sale"),
("workbook-protection","excel","Workbook protection","حفاظت فایل","workbook protection, قفل خانه فرمول, حفاظت شیت","execute_office_capability",
 "Sheet(locked formula cells,unlocked inputs); Password(user sets it); Structure(sheets add/delete blocked)",
 "Inputs unlocked before protecting; password set by user, never invented/stored by model; protection is accident-prevention, not security claim; unprotect path explained",
 "FORBIDDEN: model choosing/storing password; locking input cells; claiming encryption security",
 "خانه‌های فرمول را قفل و ورودی‌ها را آزاد کن","Lock formula cells and leave inputs open"),
("external-links","excel","External links","پیوند خارجی","external links excel, لینک فایل دیگر, مرجع بین فایل‌ها","search_document",
 "Link(source file,sheet,range); Dependent(formula cells); Risk(moved/renamed source)",
 "List every external reference before editing; broken links reported with last known value; consolidate into workbook when user wants portability; never fetch untrusted linked file",
 "FORBIDDEN: silently breaking links by renaming; trusting external values unverified; link to unknown path",
 "پیوندهای خارجی این فایل را پیدا کن","Find this file's external links"),
("error-diagnosis","excel","Error diagnosis","تشخیص خطا","excel error diagnosis, خطای #VALUE #REF, علت خطای فرمول","search_document",
 "Error(cell,value,type); Cause(precedent,type,range); Fix(action,verified result)",
 "#DIV/0 zero denominator decision; #VALUE text in numeric range; #REF deleted range; #N/A missing lookup key; fix cause, not hide with IFERROR blanket",
 "FORBIDDEN: IFERROR hiding unexplained error; deleting error rows; fix without recalculation check",
 "علت خطاهای #VALUE و #REF را پیدا کن","Find causes of #VALUE and #REF errors"),
("circular-reference","excel","Circular reference","مرجع دایروی","circular reference, فرمول دایروی مجموع, خطای محاسبه تکراری","search_document",
 "Cycle(cells in loop); Total(range including itself); Fix(move total,exclude self)",
 "Trace loop cell by cell; total outside summed range; iterative calculation never enabled silently; after fix values recalculate and match hand check",
 "FORBIDDEN: enabling iterative calc to hide loop; deleting formula without replacement; total including itself",
 "مرجع دایروی مجموع را پیدا و درست کن","Find and fix the circular total"),
("duplicate-detection","excel","Duplicate detection","تشخیص تکراری","duplicate detection, رکورد تکراری مشتری, تکراری تذکره","execute_office_capability",
 "Key(name+ولد,تذکره,phone,IMEI); Groups(duplicate sets,count); Decision(keep,merge,mark)",
 "Duplicate judged on stated key, same name alone is not duplicate; preview groups before deleting; merged record keeps payments/history links; count before/after reported",
 "FORBIDDEN: deleting same-name different-person rows; merge losing قرض history; no preview",
 "مشتری‌های تکراری با تذکره یکسان را پیدا کن","Find duplicate customers with same tazkira"),
("reconciliation","excel","Reconciliation","تطبیق حساب","reconciliation excel, تطبیق بانک و دفتر, مغایرت حساب","insert_formula",
 "Book(date,amount,reference); Bank/Statement(date,amount,reference); Match(matched,unmatched both sides,difference)",
 "Match on reference+amount, then amount+date window; unmatched listed both sides, never forced; difference explained item by item; opening balances agree first",
 "FORBIDDEN: plugging difference to suspense silently; matching same amount wrong reference; deleting unmatched rows",
 "دفتر نقدی را با صورت بانک تطبیق بده","Reconcile cash book with bank statement"),
("aging-report","excel","Aging report","گزارش سررسید قرض","aging report receivables, قرض کهنه مشتری, سررسید گذشته","insert_formula",
 "Receivable(customer,due date,balance); Buckets(current,1-30,31-60,61-90,90+ days); Summary(bucket,total,count)",
 "Bucket by days overdue from due date, balance>0 only; bucket totals sum to total receivables; oldest customers listed; partial payments reduce balance first",
 "FORBIDDEN: aging from sale date when due date exists; paid rows in buckets; bucket sum mismatch",
 "قرض مشتری‌ها را بر اساس دیرکرد گروه‌بندی کن","Group customer debts by overdue age"),
("cash-flow-forecast","excel","Cash flow forecast","پیش‌بینی جریان نقدی","cash flow forecast, پیش‌بینی پول نقد ماه آینده, ورودی خروجی نقدی","insert_formula",
 "Inflow(expected receipts by date,confidence); Outflow(rent,payroll,purchases due); Balance(opening,weekly closing)",
 "Forecast separate from actuals, assumptions labelled; قرض receipts by due date not sale date; closing = opening+in-out each week; shortfall week flagged",
 "FORBIDDEN: presenting forecast as guaranteed; mixing actual and forecast rows; negative closing hidden",
 "جریان نقدی چهار هفته آینده را پیش‌بینی کن","Forecast cash flow for the next four weeks"),
("inventory-valuation","excel","Inventory valuation","ارزش موجودی","inventory valuation, ارزش موجودی گدام, قیمت تمام‌شده موجودی","insert_formula",
 "Item(qty on hand,unit cost,method average/FIFO); Value(qty*unit cost); Summary(total value,slow/expired value)",
 "Method stated and consistent; expired/damaged valued separately; qty from derived stock, cost from purchases; total cross-checked by category",
 "FORBIDDEN: valuing at sell price as cost; expired stock at full value; qty typed not derived",
 "ارزش موجودی گدام را با قیمت خرید حساب کن","Value warehouse stock at purchase cost"),
("break-even","excel","Break-even analysis","نقطه سر به سر","break even point, نقطه سر به سر فروش, هزینه ثابت و متغیر","insert_formula",
 "Fixed(rent,payroll,monthly); Variable(cost per unit); Price(sell per unit); BreakEven(units=fixed/(price-variable))",
 "Contribution = price-variable must be positive; units rounded up; sensitivity when price/cost changes; period stated (monthly)",
 "FORBIDDEN: break-even with negative contribution; fixed costs missing rent/payroll; units not rounded up",
 "چند دانه بفروشم تا سر به سر شوم","How many units to break even"),
# ---- new: Word ----
("cv-resume","word","CV and resume","سی‌وی","cv resume writing, سی وی کاری, خلاصه سوانح","execute_office_capability",
 "Header(name,phone,email,city); Sections(summary,experience,education,skills,languages); Entry(role,organization,dates,achievements)",
 "Dates consistent, most recent first; achievements quantified only with real numbers user gives; one-two pages, readable font; Dari/English version direction correct",
 "FORBIDDEN: inventing experience/degrees; photo/personal data user did not approve; inconsistent dates",
 "سی‌وی کاری من را مرتب و حرفه‌ای بساز","Build my professional CV"),
("cover-letter","word","Cover letter","نامه درخواست کار","cover letter, نامه همراه سی وی, درخواست وظیفه","execute_office_capability",
 "Header(applicant,contact,date); Addressee(organization,position); Body(fit,evidence,closing); Signature(name)",
 "Position and organization exact as given; evidence matches CV, no new claims; one page; respectful Dari/English tone",
 "FORBIDDEN: claims not in CV/user facts; wrong organization name; generic letter with placeholders left",
 "نامه درخواست کار برای این وظیفه بنویس","Write a cover letter for this job"),
("job-application","word","Job application petition","عریضه وظیفه","job application petition, عریضه استخدام, درخواست بست","execute_office_capability",
 "Petitioner(name,ولد,تذکره,education,phone); Request(position,organization); Attachments(CV,documents list); Signature(date,امضا)",
 "بست/position exact; attachments list matches actual documents; identity fields placeholders when missing; formal عریضه structure",
 "FORBIDDEN: inventing تذکره/education; attachment listed but not provided; missing signature line",
 "عریضه استخدام برای بست معلم بنویس","Write a job petition for a teacher post"),
("certificate-design","word","Certificate design","تصدیق‌نامه","certificate design, تصدیق‌نامه کورس, سند فراغت","execute_office_capability",
 "Certificate(recipient,course/achievement,date,organization); Signatures(teacher,director,مهر); Number(serial,verification note)",
 "Recipient name spelling exact; course+date match records; serial number unique when register exists; border/design prints cleanly A4 landscape/portrait as chosen",
 "FORBIDDEN: certificate for uncompleted course; misspelled name; invented serial/register",
 "تصدیق‌نامه فراغت کورس با نام شاگرد بساز","Build a course completion certificate"),
("invitation-letter","word","Invitation letter","دعوت‌نامه","invitation letter, دعوت‌نامه محفل, کارت دعوت","execute_office_capability",
 "Event(name,date Jalali,time,venue); Host(organization/person); Guest(name/title); RSVP(contact,deadline)",
 "Date+time+venue unambiguous; guest title respectful; map/address detail as given; RSVP contact exact",
 "FORBIDDEN: wrong date/venue; guest name misspelled; missing contact for reply",
 "دعوت‌نامه محفل افتتاحیه بنویس","Write an invitation for the opening event"),
("notice-announcement","word","Notice and announcement","اعلان","notice announcement, اعلان رسمی, اطلاعیه دفتر","execute_office_capability",
 "Notice(title,date,organization); Body(who,what,when,where,action needed); Contact(name,phone,deadline)",
 "Action+deadline in first lines; audience named; posted date and expiry of notice; large readable heading for wall print",
 "FORBIDDEN: notice without date/deadline; burying required action; wrong contact",
 "اعلان رخصتی و زمان کاری دفتر را بنویس","Write a notice about office hours and holiday"),
("policy-manual","word","Policy manual","مقرره و پالیسی","policy manual, پالیسی دفتر, مقرره داخلی","execute_office_capability",
 "Policy(purpose,scope); Rules(numbered,owner,effective date); Exceptions(approval); Review(next review date,version)",
 "Version+effective date on cover; rules numbered for reference; owner approves, model does not invent authority; review date set",
 "FORBIDDEN: presenting draft as approved policy; unnumbered contradictory rules; no version",
 "پالیسی حاضری دفتر را با نسخه و تاریخ بنویس","Write office attendance policy with version"),
("handbook","word","Handbook","راهنمای کارمند","employee handbook, راهنمای کارمند جدید, کتابچه راهنما","execute_office_capability",
 "Chapters(welcome,rules,leave,pay,safety,contacts); TOC(headings,page numbers); Appendix(forms,phone list)",
 "Headings drive TOC; contacts current as given; leave/pay rules match policy source; print booklet margins checked",
 "FORBIDDEN: rules contradicting policy manual; stale contacts; TOC page numbers wrong",
 "راهنمای کارمند جدید با فهرست مطالب بساز","Build a new employee handbook with contents"),
("newsletter","word","Newsletter","خبرنامه","newsletter design, خبرنامه ماهانه, نشریه داخلی","execute_office_capability",
 "Masthead(name,issue,date); Stories(headline,summary,photo caption); Footer(contact,next issue)",
 "Headline+summary per story, detail inside; photo captions credit source; issue number/date sequential; columns keep Dari RTL order",
 "FORBIDDEN: uncredited copied text/photos; issue date wrong; text overflow columns",
 "خبرنامه ماهانه مکتب را طراحی کن","Design the school monthly newsletter"),
("brochure","word","Brochure","بروشور","brochure design, بروشور خدمات, معرفی شرکت چاپی","execute_office_capability",
 "Panels(cover,services,prices,contact); Fold(A4 tri-fold order); Contact(phone,address,map note)",
 "Panel order correct when folded; price+currency exact; contact on back panel; print margins safe for folding",
 "FORBIDDEN: panels in wrong fold order; outdated prices; contact missing",
 "بروشور سه‌لایه خدمات دکان بساز","Build a tri-fold brochure for shop services"),
("menu-design","word","Menu design","منیو","menu design restaurant, منیوی رستورانت قیمت, لیست غذا","execute_office_capability",
 "Sections(breakfast,main,drinks); Item(name,description,price AFN); Note(tax/service,availability)",
 "Price per item with currency; unavailable items removed/marked; Dari names canonical, English optional; readable size for table print",
 "FORBIDDEN: price without currency; item listed but not served; tiny unreadable font",
 "منیوی رستورانت با قیمت‌ها طراحی کن","Design a restaurant menu with prices"),
("price-list-doc","word","Price list document","نرخ‌نامه","price list document, نرخ‌نامه اجناس, لیست قیمت چاپی","execute_office_capability",
 "Header(shop,date,valid until); Table(item,unit,price,currency); Footer(terms,contact)",
 "Valid-until date shown; unit per item; AFN/USD columns separate; table header repeats on each page",
 "FORBIDDEN: expired نرخ‌نامه presented current; unit missing; mixed currency one column",
 "نرخ‌نامه اجناس با تاریخ اعتبار بساز","Build a price list with validity date"),
("thesis-formatting","word","Thesis formatting","پایان‌نامه","thesis formatting, پایان‌نامه قالب‌بندی, مونوگراف پوهنتون","execute_office_capability",
 "Front(title,approval,abstract,TOC); Body(chapters,headings,figures,tables); Back(references,appendix); Style(font,size,spacing,margins per institution)",
 "Institution rules from user, not invented; heading styles drive TOC; figure/table captions numbered; page numbers front vs body as required",
 "FORBIDDEN: inventing university rules; manual TOC page numbers; unnumbered figures",
 "پایان‌نامه را طبق قالب پوهنتون تنظیم کن","Format the thesis to university template"),
("bibliography","word","Bibliography","منابع و مأخذ","bibliography references, منابع پایان‌نامه, رفرنس نویسی","execute_office_capability",
 "Source(author,year,title,publisher/journal,url/access date); Style(APA/MLA/institution); Citation(in-text key)",
 "Every in-text citation has bibliography entry and reverse; author/year/title copied exactly; URL access date when required; alphabetical/order per style",
 "FORBIDDEN: invented sources; citation without entry; mixing styles",
 "منابع را به سبک APA مرتب کن","Format references in APA style"),
("table-of-contents","word","Table of contents","فهرست مطالب","table of contents word, فهرست مطالب خودکار, سرفصل‌ها","execute_office_capability",
 "Headings(level1-3 styles); TOC(field,page numbers,leader dots); Update(after edits)",
 "TOC is a field from heading styles, not typed; update before print/PDF; heading levels consistent; Dari headings RTL with page number side correct",
 "FORBIDDEN: typed TOC with wrong pages; heading styled manually not style; stale TOC after edits",
 "فهرست مطالب خودکار از سرفصل‌ها بساز","Build automatic contents from headings"),
("headers-footers","word","Headers and footers","سرصفحه و پاصفحه","headers footers word, شماره صفحه سند, سرصفحه سازمان","execute_office_capability",
 "Header(organization,document title); Footer(page number,total,date); Sections(first page different,odd/even)",
 "Page number field, not typed; first-page cover without header when chosen; section breaks checked so header change does not leak; Dari footer RTL",
 "FORBIDDEN: typed page numbers; header on cover unintentionally; total pages field stale",
 "سرصفحه و شماره صفحه به سند اضافه کن","Add header and page numbers"),
("styles-formatting","word","Styles formatting","استایل سند","word styles formatting, استایل سرفصل و متن, یکدست کردن سند","execute_office_capability",
 "Styles(heading1-3,normal,quote,caption); Fonts(Dari complex-script,English); Spacing(before/after,line)",
 "Change style once, document updates; direct formatting removed where it fights style; Dari font set as complex-script font too; heading numbering consistent",
 "FORBIDDEN: manual bold/size instead of styles; Latin font only breaking Dari; inconsistent heading sizes",
 "استایل‌های سند را یکدست کن","Unify document styles"),
("track-changes-review","word","Track changes review","بازبینی سند","track changes review, تغییرات سند قبول رد, ویرایش گروهی","execute_office_capability",
 "Changes(author,date,insert/delete/format); Comments(question,reply,resolved); Final(accept/reject decision by owner)",
 "Reviewer identity clear; accept/reject only on owner instruction; comments resolved after answer; final clean copy saved separately",
 "FORBIDDEN: accepting all changes unasked; deleting comments with open questions; sending tracked copy as final",
 "تغییرات سند را بررسی و خلاصه کن","Review and summarize document changes"),
("footnotes-endnotes","word","Footnotes and endnotes","پاورقی","footnotes endnotes, پاورقی منبع, یادداشت پایان سند","execute_office_capability",
 "Note(marker,text,source); Placement(footnote page/endnote end); Numbering(continuous/per section)",
 "Marker in text matches note; source details complete; numbering restarts only when chosen; Dari note direction RTL",
 "FORBIDDEN: note without marker; source invented; numbering broken after edits",
 "برای منابع پاورقی اضافه کن","Add footnotes for sources"),
("captions-crossrefs","word","Captions and cross-references","عنوان شکل و جدول","captions cross references, عنوان جدول و شکل, ارجاع داخل متن","execute_office_capability",
 "Caption(شکل/جدول number,title); Reference(in-text field); List(list of figures/tables)",
 "Caption numbering is field-based, updates after insert/delete; cross-reference points to caption, not typed number; list generated from captions",
 "FORBIDDEN: typed figure numbers breaking after edits; reference to wrong table; caption without title",
 "عنوان جدول‌ها و ارجاع‌ها را خودکار کن","Automate table captions and references"),
("long-document","word","Long document","سند طولانی","long document word, سند بزرگ فصل‌بندی, گزارش طولانی","execute_office_capability",
 "Structure(chapters,sections,appendix); Navigation(headings,TOC,bookmarks); Fields(page,TOC,captions update)",
 "Section breaks only where layout changes; update all fields before delivery; master copy single file unless user splits; backup before restructure",
 "FORBIDDEN: restructuring without backup; field results stale; chapter numbering manual",
 "سند طولانی را فصل‌بندی و مرتب کن","Organize the long document into chapters"),
("form-design-word","word","Word form design","فورم ورد","word form design, فورم درخواست چاپی, خانه‌های خالی فورم","execute_office_capability",
 "Fields(label,input box,type,date,signature); Instructions(top,required marks); Layout(table grid,print A4)",
 "Label+input aligned in table grid; required fields marked; checkbox options complete; print test fits page, handwriting space enough",
 "FORBIDDEN: fields too small to write; unlabelled boxes; signature/date missing where needed",
 "فورم درخواست چاپی با خانه‌های مشخص بساز","Build a printable application form"),
("labels-envelopes","word","Labels and envelopes","لیبل و پاکت","labels envelopes word, چاپ پاکت نامه, لیبل آدرس","execute_office_capability",
 "Label(name,address,phone); Sheet(label size,rows,columns); Envelope(sender,receiver,size)",
 "Label size matches physical sheet; preview first sheet; Dari address RTL, phone LTR digits; duplicates/missing addresses listed",
 "FORBIDDEN: printing full pack without test sheet; address cut off; wrong label size",
 "لیبل آدرس مشتری‌ها برای چاپ بساز","Build customer address labels for printing"),
# ---- new: PowerPoint ----
("pitch-deck","powerpoint","Pitch deck","ارائه سرمایه‌گذاری","pitch deck, ارائه برای سرمایه‌گذار, معرفی استارتاپ","insert_slide",
 "Problem(customer pain,evidence); Solution(product,demo); Market(size,source); Ask(amount,use,milestones)",
 "Market size sourced/dated, not invented; ask amount+use of funds sums; traction real numbers only; closing contact exact",
 "FORBIDDEN: invented market/traction; ask without use breakdown; unreadable financial table",
 "ارائه سرمایه‌گذاری با مشکل، راه‌حل و درخواست بساز","Build an investor pitch deck"),
("project-status-deck","powerpoint","Project status deck","گزارش وضعیت پروژه","project status deck, اسلاید پیشرفت پروژه, گزارش ماهانه پروژه","insert_slide",
 "Status(done,in progress,blocked); Metrics(target,actual,variance); Risks(issue,owner,mitigation); Next(milestones,dates)",
 "RAG status justified by metrics; blocked items name owner+need; dates Jalali as project uses; variance explained",
 "FORBIDDEN: green status with missed milestones hidden; risk without owner; stale metrics",
 "اسلاید وضعیت پروژه با پیشرفت و موانع بساز","Build project status slides"),
("financial-deck","powerpoint","Financial deck","گزارش مالی ارائه","financial deck, اسلاید گزارش مالی, فروش و مصارف نمودار","insert_slide",
 "Summary(revenue,expense,profit,period,currency); Charts(trend,category); Notes(assumptions,one-offs)",
 "Numbers tie to source sheet, cited; AFN/USD separate; chart axis/unit clear; one-off items labelled",
 "FORBIDDEN: typed numbers differing from source; mixed currency chart; profit without period",
 "گزارش مالی ماهانه را اسلاید کن","Turn monthly financials into slides"),
("lesson-plan-deck","powerpoint","Lesson plan deck","اسلاید درسی","lesson plan deck, پلان درس اسلاید, هدف و فعالیت صنف","insert_slide",
 "Objective(هدف درس,success criteria); Activities(warm-up,teach,practice,check); Timing(minutes per part); Homework(task,due)",
 "Timing sums to lesson length; check for understanding before homework; materials listed; Dari examples local",
 "FORBIDDEN: activities exceeding class time; no check of learning; objective unmeasurable",
 "پلان درس با هدف و فعالیت و وقت بساز","Build a lesson plan deck with timing"),
("quiz-deck","powerpoint","Quiz deck","اسلاید امتحان","quiz deck, اسلاید سوال و جواب, امتحان صنفی","insert_slide",
 "Question(text,options,time); Answer(correct,explanation in notes); Score(points per question,total)",
 "One correct answer unless stated; answers in notes/hidden slide, not visible; points sum to total; question order difficulty planned",
 "FORBIDDEN: answer visible on question slide; ambiguous options; points mismatch",
 "اسلاید امتحان با سوال‌ها و جواب در یادداشت بساز","Build a quiz deck with answers in notes"),
("infographic-slides","powerpoint","Infographic slides","اینفوگرافیک","infographic slides, اینفوگرافیک آماری, نمایش عدد بزرگ","insert_slide",
 "Headline(finding); Numbers(value,unit,source); Icons(shapes,labels); Footer(source,date)",
 "Big number has unit+source+period; icon meaning labelled; contrast checked; no chart distortion",
 "FORBIDDEN: number without source; decorative icon implying false data; low contrast",
 "آمار مهم را اینفوگرافیک اسلاید کن","Make key statistics into infographic slides"),
("timeline-slides","powerpoint","Timeline slides","خط زمانی","timeline slides, خط زمانی پروژه, مراحل و تاریخ‌ها","insert_slide",
 "Milestone(date,title,owner,status); Scale(start,end,intervals); Today(marker)",
 "Dates in order, Jalali consistent; scale proportional or labelled not-to-scale; completed vs future visually distinct with legend",
 "FORBIDDEN: out-of-order milestones; proportional claim when not; missing owner",
 "خط زمانی پروژه با مراحل و تاریخ‌ها بساز","Build a project timeline slide"),
("comparison-slides","powerpoint","Comparison slides","اسلاید مقایسه","comparison slides, مقایسه دو گزینه, مقایسه قیمت و کیفیت","insert_slide",
 "Options(A,B); Criteria(price,quality,time,warranty); Verdict(recommendation,reason)",
 "Same criteria both options; price currency/terms equal basis; recommendation follows criteria; missing data marked نامعلوم",
 "FORBIDDEN: cherry-picked criteria; comparing different units; invented competitor data",
 "دو گزینه را در یک اسلاید مقایسه کن","Compare two options on one slide"),
("photo-story-slides","powerpoint","Photo story slides","داستان تصویری","photo story slides, اسلاید عکس پروژه, قبل و بعد","insert_slide",
 "Photo(image,caption,date,place); Sequence(before,during,after); Credit(photographer,consent)",
 "Caption date/place accurate; people consent for public use; image not stretched/cropped misleadingly; before/after same angle when claimed",
 "FORBIDDEN: using people's photos without consent note; misleading crop; wrong caption date",
 "عکس‌های پروژه را با شرح و تاریخ اسلاید کن","Build project photo story slides"),
("speaker-notes","powerpoint","Speaker notes","یادداشت گوینده","speaker notes, یادداشت ارائه‌دهنده, متن سخنرانی اسلاید","add_speaker_notes",
 "Note(slide,talking points,timing,transition); Q&A(expected questions,answers); Backup(detail slides)",
 "Notes carry detail, slide stays visual; timing per slide sums to talk length; numbers in notes match slide; print notes view checked",
 "FORBIDDEN: notes contradicting slide numbers; reading slide text as notes; no timing",
 "برای هر اسلاید یادداشت گوینده بنویس","Write speaker notes for each slide"),
# ---- new: any host ----
("translation-fa-en","any","Dari-English translation","ترجمه دری انگلیسی","translation dari english, ترجمه متن دری به انگلیسی, ترجمه نامه","read_document",
 "Source(text,language,tone); Glossary(names,terms,numbers); Target(translated,placeholders for unclear)",
 "Names/numbers/dates copied exactly; Afghan Dari terms kept or glossed, not Iranianized; unclear phrase marked, not guessed; official tone preserved",
 "FORBIDDEN: changing numbers/names in translation; inventing missing sentences; mixing scripts garbled",
 "این نامه را از دری به انگلیسی ترجمه کن","Translate this letter from Dari to English"),
("phone-directory","any","Phone directory","دفتر تلفن","phone directory, لیست شماره تماس, دفترچه تلفن مشتری","build_database",
 "Contact(name,ولد/organization,phone,alternate,address,category); Check(duplicate phone,missing name)",
 "Phone as text keeping 07xx; duplicate numbers flagged (shared family phone noted); category for filtering; privacy: never share list unasked",
 "FORBIDDEN: phone as number losing zero; sharing directory; duplicate contact merged losing alternate",
 "دفتر تلفن مشتری‌ها را مرتب کن","Organize the customer phone directory"),
("work-tracker","any","Work tracker","پیگیری کارها","work tracker, لیست کارها و مسئول, پیگیری وظایف","build_database",
 "Task(title,owner,due,priority,status); Dependency(blocked by); Review(overdue,done this week)",
 "Every task owner+due date; status choices fixed; overdue sorted by due; done tasks keep completion date",
 "FORBIDDEN: task without owner; deleting unfinished task; status free-text chaos",
 "کارها، مسئول‌ها و سررسیدها را پیگیری کن","Track tasks, owners and due dates"),
]

# ---- corpus authored data ----
# (task_en, task_fa, formula, note) — ranges are examples to adapt.
FORMULA_RECIPES = [
("Sum only paid sales","جمع فروش‌های پرداخت‌شده","=SUMIFS(G5:G204,H5:H204,\"پرداخت‌شده\")","Status text must match sheet exactly; قرض rows excluded."),
("Sum sales for one customer","جمع فروش یک مشتری","=SUMIFS(G5:G204,C5:C204,\"احمد\")","Customer name exact; use ID column when names repeat."),
("Count unpaid invoices","شمارش بل‌های پرداخت‌نشده","=COUNTIFS(H5:H204,\"قرضی\",I5:I204,\">0\")","Counts rows, not money; balance>0 guards stale status."),
("Total customer debt","مجموع قرض مشتری‌ها","=SUMIF(I5:I204,\">0\",I5:I204)","Positive balances only; overpayments shown separately."),
("Average sale value","میانگین هر فروش","=IF(COUNT(G5:G204)=0,\"\",AVERAGE(G5:G204))","Blank when no sales, never #DIV/0!."),
("Largest sale","بزرگ‌ترین فروش","=MAX(G5:G204)","Check amounts numeric, text ignored silently."),
("Smallest positive price","کمترین قیمت مثبت","=MINIFS(D5:D204,D5:D204,\">0\")","MINIFS needs Excel 2019+; older use array MIN+IF."),
("Lookup price by item name","پیدا کردن قیمت جنس","=INDEX(D5:D104,MATCH(\"برنج\",B5:B104,0))","Exact match 0; report missing item, not 0."),
("Lookup with fallback message","جستجو با پیام نبودن","=IFNA(INDEX(D5:D104,MATCH(A5,B5:B104,0)),\"یافت نشد\")","IFNA Excel 2013+; fallback text in user language."),
("Stock on hand from movements","موجودی از ورود و خروج","=C5+SUMIFS(Movements!D:D,Movements!B:B,B5,Movements!C:C,\"ورود\")-SUMIFS(Movements!D:D,Movements!B:B,B5,Movements!C:C,\"خروج\")","Opening + in - out per item; whole-column refs only on movement sheet."),
("Line total qty times rate","مجموع ردیف تعداد در نرخ","=IF(OR(D5=\"\",E5=\"\"),\"\",D5*E5)","Blank until both inputs present."),
("Balance total minus paid","باقی‌مانده مجموع منهای پرداخت","=IF(G5=\"\",\"\",G5-H5)","Negative kept: it means پیش‌پرداخت credit."),
("Discount amount percent","مبلغ تخفیف فیصدی","=ROUND(G5*H5,0)","H5 fraction 0.1=10%; ROUND to whole افغانی."),
("Net after discount","خالص بعد از تخفیف","=G5-ROUND(G5*H5,0)","Discount shown separately on بل."),
("Tax amount on net","مالیات روی مبلغ خالص","=ROUND(G5*H5,0)","Rate from user/official table only."),
("Gold price with making charge","قیمت طلا با اجرت ساخت","=ROUND(B5*C5,0)+D5","B5 گرام, C5 rate per گرام for that عیار, D5 اجرت."),
("Fuel sale litres times rate","فروش تیل لیتر در نرخ","=ROUND(D5*E5,0)","Rate snapshot per sale; لیتر unit in heading."),
("Tank variance dip vs book","تفاوت اندازه تانگ با دفتر","=F5-(C5+D5-E5)","Measured minus expected; report, never edit sales."),
("Payroll net payable","قابل تادیه معاش","=C5+D5+E5-F5-G5-H5","اصل+امتیازات+اضافه‌کاری-کسرات-مالیات-تقاعد."),
("Attendance percent","فیصدی حاضری","=IF(C5=0,\"\",D5/C5)","Present/working days; format %; رخصتی separate."),
("Leave balance","مانده رخصتی","=C5-D5","Entitlement minus used; entitlement from rules given."),
("Exam percent","فیصدی نمره امتحان","=IF(D5=0,\"\",C5/D5)","Marks/total; fraction stored, % displayed."),
("Weighted GPA","میانگین وزنی نمره","=SUMPRODUCT(C5:C14,D5:D14)/SUM(D5:D14)","Marks% weighted by credits."),
("Rent balance months","باقی کرایه ماه‌ها","=C5*D5-E5","Monthly rent*months due - paid."),
("Loan instalment PMT","قسط قرض با PMT","=-PMT(B5/12,C5,D5)","Monthly rate, periods, principal; sign flipped."),
("Loan remaining balance","مانده اصل قرض","=D5-SUM(F5:F16)","Principal minus principal repaid, not payments."),
("Break-even units","تعداد سر به سر","=CEILING(C5/(D5-E5),1)","Fixed/(price-variable), rounded up."),
("Contribution margin","حاشیه سود هر دانه","=D5-E5","Price minus variable cost per unit."),
("Gross profit margin percent","فیصدی سود ناخالص","=IF(C5=0,\"\",(C5-D5)/C5)","(Sales-COGS)/sales."),
("Markup percent on cost","فیصدی سود روی قیمت خرید","=IF(D5=0,\"\",(C5-D5)/D5)","Markup differs from margin; label which."),
("Inventory value at cost","ارزش موجودی با قیمت خرید","=SUMPRODUCT(C5:C104,D5:D104)","Qty on hand * unit cost."),
("Reorder flag low stock","هشدار کمبود موجودی","=IF(C5<=D5,\"سفارش بده\",\"\")","Stock vs reorder level per item."),
("Expiry days left","روزهای مانده تا انقضا","=C5-TODAY()","Excel date expiry; negative = expired."),
("Overdue days debt","روز دیرکرد قرض","=IF(I5<=0,0,MAX(0,TODAY()-F5))","Only when balance>0 and due passed."),
("Age from birth date","سن از تاریخ تولد","=DATEDIF(C5,TODAY(),\"Y\")","Gregorian birth date; Jalali needs conversion first."),
("Days between dates","تفاوت روز دو تاریخ","=D5-C5","Excel dates; format number not date."),
("Add months to date","افزودن ماه به تاریخ","=EDATE(C5,3)","Warranty end = sale+months."),
("End of month date","آخر ماه","=EOMONTH(C5,0)","Gregorian; Jalali month end differs."),
("Weekday name","نام روز هفته","=TEXT(C5,\"dddd\")","Locale decides language of result."),
("Count unique customers","شمارش مشتری یکتا","=COUNTA(UNIQUE(C5:C204))","Microsoft 365; older use helper/pivot."),
("List unpaid customers","لیست مشتری‌های قرض‌دار","=FILTER(C5:C204,I5:I204>0)","Microsoft 365 spill; keep spill area empty."),
("Sort sales descending","مرتب‌سازی فروش نزولی","=SORT(A5:I204,7,-1)","Microsoft 365; column index within range."),
("Top 5 products by qty","پنج جنس پرفروش","=TAKE(SORT(B5:C104,2,-1),5)","Microsoft 365 TAKE+SORT."),
("Running total sales","مجموع جاری فروش","=SUM($G$5:G5)","Anchor start, fill down."),
("Cumulative debt per customer","قرض تجمعی هر مشتری","=SUMIFS($I$5:I5,$C$5:C5,C5)","Expanding range matched on customer."),
("Rank of student marks","رتبه نمره شاگرد","=RANK.EQ(C5,$C$5:$C$44,0)","Ties share rank; note tie rule."),
("Percentile of prices","صدک قیمت‌ها","=PERCENTILE.INC(D5:D104,0.9)","90th percentile; small n caution."),
("Median salary","میانه معاش","=MEDIAN(C5:C104)","Robust beside average when outliers."),
("Standard deviation marks","انحراف معیار نمره‌ها","=STDEV.S(C5:C44)","Sample; population use STDEV.P deliberately."),
("Correlation price and qty","همبستگی قیمت و تعداد","=CORREL(D5:D104,E5:E104)","Correlation is not causation; label."),
("Round money to nearest 10","گرد کردن پول به ده","=ROUND(C5,-1)","Whole افغانی cash rounding rule from user."),
("Round up to whole unit","گرد کردن به بالا","=CEILING(C5,1)","For units that cannot split."),
("Absolute difference","تفاوت مطلق","=ABS(C5-D5)","Variance magnitude; sign kept elsewhere."),
("Sign of balance","علامت باقی‌مانده","=SIGN(I5)","1 قرض, -1 پیش‌پرداخت, 0 تسویه."),
("Modulo remainder packs","باقی‌مانده بسته‌بندی","=MOD(C5,D5)","Leftover units after full packs."),
("Integer full packs","تعداد بسته کامل","=INT(C5/D5)","Floor for positive qty."),
("Convert kg to grams","تبدیل کیلو به گرام","=C5*1000","Unit in heading changes with value."),
("Convert seer to kg stated","تبدیل سیر به کیلو با معیار","=C5*7","Only when user states سیر کابل=7kg; label standard."),
("Area jerib to square metre","تبدیل جریب به متر مربع","=C5*2000","1 جریب=2000 m2; state conversion."),
("Price per jerib","قیمت فی جریب","=IF(C5=0,\"\",D5/C5)","Total price/area جریب."),
("Exchange AFN to USD","تبدیل افغانی به دالر","=IF(D5=0,\"\",C5/D5)","Divide by AFN-per-USD rate snapshot."),
("Exchange USD to AFN","تبدیل دالر به افغانی","=C5*D5","Multiply by rate snapshot; date the rate."),
("Split first name","جدا کردن نام اول","=LEFT(TRIM(C5),FIND(\" \",TRIM(C5)&\" \")-1)","Compound Dari names need sample check."),
("Split last name","جدا کردن تخلص","=TRIM(RIGHT(SUBSTITUTE(TRIM(C5),\" \",REPT(\" \",50)),50))","Last word only; verify on samples."),
("Join name and father","ترکیب نام و ولد","=C5&\" ولد \"&D5","Canonical ولد label."),
("Clean extra spaces","پاک کردن فاصله اضافی","=TRIM(C5)","Also removes leading/trailing; source kept."),
("Uppercase code","بزرگ کردن کود","=UPPER(C5)","Codes only, not Dari text."),
("Extract phone prefix","پیش‌شماره تلفن","=LEFT(C5,3)","Phone stored as text 07x."),
("Validate phone length","بررسی طول شماره تماس","=LEN(C5)=10","Afghan mobile 10 digits as typed; flag others."),
("Count text in column","شمارش متن در ستون","=COUNTA(C5:C204)-COUNT(C5:C204)","Finds text-numbers among amounts."),
("Sum ignoring errors","جمع با نادیده گرفتن خطا","=AGGREGATE(9,6,G5:G204)","Deliberate; errors still reported elsewhere."),
("Subtotal filtered rows","مجموع ردیف‌های فیلترشده","=SUBTOTAL(109,G5:G204)","109=sum visible only; label filtered total."),
("Count visible rows","شمارش ردیف‌های دیده‌شده","=SUBTOTAL(103,C5:C204)","103=COUNTA visible."),
("If status paid then amount","اگر پرداخت‌شده مبلغ","=IF(H5=\"پرداخت‌شده\",G5,0)","Cash received column pattern."),
("Nested grade letter","درجه نمره با شرط","=IF(C5>=90,\"عالی\",IF(C5>=70,\"خوب\",IF(C5>=50,\"قبول\",\"ناکام\")))","Thresholds from institution."),
("IFS grade letter","درجه با IFS","=IFS(C5>=90,\"عالی\",C5>=70,\"خوب\",C5>=50,\"قبول\",TRUE,\"ناکام\")","IFS Excel 2019+; nested IF fallback."),
("Switch status label","برچسب حالت با SWITCH","=SWITCH(H5,\"پرداخت‌شده\",\"تسویه\",\"قرضی\",\"باقی\",H5)","SWITCH Excel 2019+."),
("Choose month name Jalali","نام ماه شمسی از نمبر","=CHOOSE(C5,\"حمل\",\"ثور\",\"جوزا\",\"سرطان\",\"اسد\",\"سنبله\",\"میزان\",\"عقرب\",\"قوس\",\"جدی\",\"دلو\",\"حوت\")","Month number 1-12 validated."),
("VLOOKUP exact price","قیمت با VLOOKUP","=VLOOKUP(A5,B5:D104,3,FALSE)","FALSE exact; INDEX/MATCH preferred."),
("Two-way lookup rate","جستجوی دوطرفه نرخ","=INDEX(C5:F14,MATCH(A5,B5:B14,0),MATCH(B2,C4:F4,0))","Row+column exact match."),
("Lookup last payment date","آخرین تاریخ پرداخت","=MAXIFS(Payments!B:B,Payments!C:C,C5)","MAXIFS Excel 2019+."),
("First sale date customer","اولین فروش مشتری","=MINIFS(Sales!B:B,Sales!C:C,C5)","MINIFS Excel 2019+."),
("Sum between two dates","جمع بین دو تاریخ","=SUMIFS(G5:G204,B5:B204,\">=\"&C2,B5:B204,\"<=\"&D2)","Excel dates; inclusive bounds stated."),
("Count this month sales","فروش این ماه شمسی متن","=COUNTIF(B5:B204,\"1403/07/*\")","Jalali text prefix; zero-padded dates required."),
("Sum this Jalali month","جمع ماه شمسی","=SUMPRODUCT((LEFT(B5:B204,7)=\"1403/07\")*G5:G204)","Text-date pattern; verify padding."),
("Year to date sum","جمع از اول سال","=SUMIFS(G5:G204,B5:B204,\">=\"&DATE(2024,1,1))","Gregorian YTD; Jalali year separate."),
("Moving average 3 months","میانگین متحرک سه ماه","=AVERAGE(C5:E5)","Fill across; label window."),
("Growth percent month","فیصدی رشد ماهانه","=IF(C5=0,\"\",(D5-C5)/C5)","Previous month denominator."),
("Share of total percent","سهم از مجموع","=IF($G$205=0,\"\",G5/$G$205)","Total cell anchored; shares sum 100%."),
("Cumulative share Pareto","سهم تجمعی پارتو","=SUM($H$5:H5)","After sorting descending by value."),
("Forecast linear trend","پیش‌بینی روند خطی","=FORECAST.LINEAR(A15,B5:B14,A5:A14)","Assumption labelled; not guarantee."),
("Slope of sales trend","شیب روند فروش","=SLOPE(B5:B14,A5:A14)","Units per period stated."),
("Intercept fixed base","عرض از مبدأ روند","=INTERCEPT(B5:B14,A5:A14)","Base level at x=0."),
("RSQ fit quality","کیفیت برازش روند","=RSQ(B5:B14,A5:A14)","Near 1 strong linear fit; still check data."),
("Random sample row index","نمونه تصادفی ردیف","=RANDBETWEEN(5,204)","Volatile; paste values to freeze sample."),
("Today stamp static warning","تاریخ امروز هشدار","=TODAY()","Changes daily; for ثبت date paste value."),
("Now timestamp","زمان فعلی","=NOW()","Volatile; not an audit timestamp."),
("Text date format","قالب تاریخ متنی","=TEXT(C5,\"yyyy/mm/dd\")","Result is text, cannot calculate."),
("Number to text amount","عدد به متن مبلغ","=TEXT(C5,\"#,##0\")&\" افغانی\"","Display only; numeric cell kept."),
("Find duplicate flag","علامت تکراری","=IF(COUNTIF($C$5:C5,C5)>1,\"تکراری\",\"\")","First occurrence unflagged."),
("Count duplicates total","مجموع تکراری‌ها","=SUMPRODUCT(1/COUNTIF(C5:C204,C5:C204))","Unique count old-Excel pattern; blanks break it."),
("Blank cells count","شمارش خانه‌های خالی","=COUNTBLANK(C5:C204)","Missing data audit."),
("Nonblank percent complete","فیصدی تکمیل داده","=COUNTA(C5:C204)/ROWS(C5:C204)","Completeness per column."),
("Check row total matches","بررسی مجموع ردیف","=IF(ROUND(SUM(C5:F5)-G5,2)=0,\"درست\",\"تفاوت\")","Tolerance for rounding."),
("Variance budget vs actual","تفاوت بودجه و مصرف","=C5-D5","Allocated minus spent; sign labelled."),
("Variance percent budget","فیصدی تفاوت بودجه","=IF(C5=0,\"\",(D5-C5)/C5)","Spent vs allocated."),
("Utilization percent budget","فیصدی مصرف بودجه","=IF(C5=0,\"\",D5/C5)","Over 100% flagged."),
("Cost per beneficiary","هزینه فی مستفید","=IF(D5=0,\"\",C5/D5)","Total cost/beneficiaries counted once."),
("Cost per student month","هزینه فی شاگرد ماه","=IF(D5=0,\"\",C5/D5)","Monthly cost/enrolled students."),
("Milk per cow per day","شیر فی گاو در روز","=IF(D5=0,\"\",C5/D5)","Litres/head; lactating count only."),
("Feed cost per litre milk","هزینه خوراک فی لیتر شیر","=IF(D5=0,\"\",C5/D5)","Feed cost/milk litres same period."),
("Yield per jerib","حاصل فی جریب","=IF(C5=0,\"\",D5/C5)","Harvest qty/area; unit stated."),
("Fuel consumption per 100km","مصرف تیل فی صد کیلومتر","=IF(D5=0,\"\",C5/D5*100)","Litres/km*100."),
("Occupancy rate hotel","فیصدی اشغال هوتل","=IF(D5=0,\"\",C5/D5)","Occupied room-nights/available."),
("Average daily rate hotel","میانگین نرخ روزانه اتاق","=IF(D5=0,\"\",C5/D5)","Room revenue/occupied nights."),
("Table turnover restaurant","گردش میز رستورانت","=IF(D5=0,\"\",C5/D5)","Orders/tables per day."),
("Conversion rate sales","نرخ تبدیل فروش","=IF(D5=0,\"\",C5/D5)","Buyers/visitors; define visitor."),
("Return rate percent","فیصدی برگشتی","=IF(D5=0,\"\",C5/D5)","Returned/sold qty same period."),
("Defect rate percent","فیصدی عیب","=IF(D5=0,\"\",C5/D5)","Defective/inspected."),
("On-time delivery percent","تحویلی به وقت فیصدی","=IF(D5=0,\"\",C5/D5)","On-time/total deliveries."),
("Collection rate debt","نرخ وصول قرض","=IF(D5=0,\"\",C5/D5)","Collected/due in period."),
("Salary share of revenue","سهم معاش از درآمد","=IF(D5=0,\"\",C5/D5)","Payroll/revenue same month."),
("Rent share of revenue","سهم کرایه از درآمد","=IF(D5=0,\"\",C5/D5)","Rent/revenue; affordability signal."),
("Net profit month","سود خالص ماه","=C5-D5-E5-F5","Revenue-COGS-expenses-other; lines named."),
("Cash closing balance","مانده نقدی ختم روز","=C5+D5-E5","Opening+receipts-payments."),
("Bank reconciliation difference","تفاوت تطبیق بانک","=C5-D5","Book minus statement; itemize difference."),
]
# (task_en, task_fa, answer, note, skill)
WORD_TECHNIQUES = [
("Bold shortcut Word","میان‌بر ضخیم در ورد","Ctrl+B","Applies to selection or next typed text.","styles-formatting"),
("Italic shortcut Word","میان‌بر کج در ورد","Ctrl+I","Dari italic often avoided; use bold for emphasis.","styles-formatting"),
("Underline shortcut Word","میان‌بر زیرخط در ورد","Ctrl+U","Links already underlined; avoid confusion.","styles-formatting"),
("Save shortcut Word","میان‌بر ذخیره ورد","Ctrl+S","Save before bulk formatting.","backup-recovery"),
("Print shortcut Word","میان‌بر چاپ ورد","Ctrl+P","Preview RTL page order first.","print-setup"),
("Find shortcut Word","میان‌بر جستجو ورد","Ctrl+F","Navigation pane shows headings too.","long-document"),
("Replace shortcut Word","میان‌بر جایگزینی ورد","Ctrl+H","Preview count before Replace All.","data-cleaning"),
("Select all Word","انتخاب همه ورد","Ctrl+A","Main body only; headers separate.","styles-formatting"),
("Undo Word","برگرداندن ورد","Ctrl+Z","Undo stack limited; backup big edits.","backup-recovery"),
("Redo Word","دوباره انجام ورد","Ctrl+Y","Redo after undo only.","backup-recovery"),
("Heading 1 shortcut","میان‌بر سرفصل یک","Alt+Ctrl+1","Applies Heading 1 style for TOC.","table-of-contents"),
("Heading 2 shortcut","میان‌بر سرفصل دو","Alt+Ctrl+2","Heading 2 under chapter.","table-of-contents"),
("Normal style shortcut","میان‌بر سبک عادی","Ctrl+Shift+N","Resets paragraph to Normal style.","styles-formatting"),
("Page break Word","شکست صفحه ورد","Ctrl+Enter","Prefer page break over empty paragraphs.","long-document"),
("Insert hyperlink Word","درج لینک ورد","Ctrl+K","Display text meaningful, not click here.","word-document"),
("Insert footnote Word","درج پاورقی ورد","Alt+Ctrl+F","Footnote at page bottom.","footnotes-endnotes"),
("Insert endnote Word","درج یادداشت پایان","Alt+Ctrl+D","Endnotes collect at document end.","footnotes-endnotes"),
("Comment shortcut Word","میان‌بر نظر ورد","Alt+Ctrl+M","Comment on selected text.","track-changes-review"),
("Track changes toggle","روشن خاموش تغییرات","Ctrl+Shift+E","Status bar shows recording state.","track-changes-review"),
("Word count dialog","شمارش کلمات سند","Ctrl+Shift+G","Counts body; textboxes optional.","word-document"),
("Spelling check Word","بررسی املا ورد","F7","Dari proofing language must be set.","rtl-document"),
("Thesaurus Word","مترادف ورد","Shift+F7","English thesaurus; Dari terms manual.","translation-fa-en"),
("Increase font size","بزرگ کردن فونت","Ctrl+Shift+>","Steps through size list.","styles-formatting"),
("Decrease font size","کوچک کردن فونت","Ctrl+Shift+<","Check readability after.","accessibility-check"),
("Center paragraph","وسط‌چین پاراگراف","Ctrl+E","Titles centred, Dari body right.","rtl-document"),
("Justify paragraph","تراز دوطرفه متن","Ctrl+J","Watch Dari word spacing gaps.","rtl-document"),
("Right align paragraph","راست‌چین پاراگراف","Ctrl+R","Dari body default.","rtl-document"),
("Left align paragraph","چپ‌چین پاراگراف","Ctrl+L","English body default.","rtl-document"),
("Line spacing single","فاصله خط یک","Ctrl+1","In Word Ctrl+1 is single spacing.","styles-formatting"),
("Line spacing double","فاصله خط دو","Ctrl+2","Thesis drafts often double.","thesis-formatting"),
("Line spacing 1.5","فاصله خط یک‌ونیم","Ctrl+5","Common report spacing.","styles-formatting"),
("Remove paragraph formatting","حذف قالب پاراگراف","Ctrl+Q","Keeps character formatting.","styles-formatting"),
("Remove character formatting","حذف قالب حروف","Ctrl+Space","Returns to paragraph style font.","styles-formatting"),
("Copy formatting painter","کپی قالب متن","Ctrl+Shift+C","Then Ctrl+Shift+V to apply.","styles-formatting"),
("Paste formatting","چسباندن قالب","Ctrl+Shift+V","After copying formatting.","styles-formatting"),
("Paste special dialog","چسباندن ویژه","Ctrl+Alt+V","Paste as text to drop foreign styles.","data-cleaning"),
("Insert table formula sum above","جمع ستون جدول ورد","=SUM(ABOVE)","Word table field; update fields after edits.","word-document"),
("Update all fields Word","به‌روزرسانی فیلدها","Ctrl+A then F9","TOC, captions, page refs refresh.","long-document"),
("Toggle field codes","نمایش کود فیلد","Alt+F9","Shows field instructions vs results.","captions-crossrefs"),
("Insert date field","درج تاریخ خودکار","Alt+Shift+D","Updates on open; fixed date type manually.","official-letter-advanced"),
("Insert time field","درج زمان خودکار","Alt+Shift+T","Field updates; minutes need fixed time.","meeting-minutes-advanced"),
("Bookmark dialog","نشانک سند","Ctrl+Shift+F5","Bookmark names no spaces.","long-document"),
("Go to page dialog","رفتن به صفحه","Ctrl+G","Go to page/section/line.","long-document"),
("Navigation pane headings","پنل سرفصل‌ها","Ctrl+F then Headings","Requires heading styles.","table-of-contents"),
("Section break next page","شکست بخش صفحه بعد","Layout > Breaks > Next Page","New section for different header/columns.","headers-footers"),
("Different first page header","سرصفحه صفحه اول متفاوت","Header > Different First Page","Cover without header/footer.","headers-footers"),
("Page number field footer","شماره صفحه در پاصفحه","Insert > Page Number","Field, never typed numbers.","headers-footers"),
("Table header row repeat","تکرار سطر سر جدول","Table Properties > Repeat header row","Long tables each page.","price-list-doc"),
("Keep heading with next","نگه داشتن سرفصل با متن","Paragraph > Keep with next","Prevents orphan heading at page end.","long-document"),
("Widow orphan control","کنترول خط تنها","Paragraph > Widow/Orphan control","Avoids single line stranded.","thesis-formatting"),
("Hyphenation setting","خط تیره شکست کلمه","Layout > Hyphenation","Mostly English justified text.","styles-formatting"),
("Columns layout newsletter","ستون‌بندی خبرنامه","Layout > Columns","Dari column order right first.","newsletter"),
("Drop cap first letter","حرف بزرگ آغاز","Insert > Drop Cap","Magazine style; check Dari letter joining.","newsletter"),
("Text box insert","درج جعبه متن","Insert > Text Box","Anchor moves with paragraph.","brochure"),
("WordArt title","عنوان هنری","Insert > WordArt","Use sparingly, readability first.","certificate-design"),
("SmartArt process","نمودار فرایند","Insert > SmartArt","Process steps labelled short.","proposal-writing"),
("Chart in Word from data","نمودار در ورد","Insert > Chart","Data sheet behind chart editable.","report-design"),
("Screenshot insert","درج تصویر صفحه","Insert > Screenshot","Crop personal data before sharing.","word-document"),
("Alt text for image","متن جایگزین عکس","Right-click picture > Alt Text","Describe meaning, not decoration.","accessibility-check"),
("Caption below figure","عنوان زیر شکل","References > Insert Caption","Field numbering updates.","captions-crossrefs"),
("Cross-reference figure","ارجاع به شکل","References > Cross-reference","Points to caption field.","captions-crossrefs"),
("Bibliography insert","درج منابع خودکار","References > Bibliography","Sources managed in Source Manager.","bibliography"),
("Citation insert","درج ارجاع داخل متن","References > Insert Citation","Style chosen first.","bibliography"),
("Mail merge wizard","جادوگر ادغام نامه","Mailings > Start Mail Merge","Preview records before finish.","mail-merge"),
("Envelope print","چاپ پاکت نامه","Mailings > Envelopes","Size matches physical envelope.","labels-envelopes"),
("Label sheet print","چاپ لیبل آدرس","Mailings > Labels","Test one sheet first.","labels-envelopes"),
("Protect document restrict editing","محدود کردن ویرایش سند","Review > Restrict Editing","Password by owner only.","workbook-protection"),
("Compare two documents","مقایسه دو سند","Review > Compare","Shows differences as revisions.","track-changes-review"),
("Combine revisions","یکجا کردن بازبینی‌ها","Review > Combine","Multiple reviewers into one.","track-changes-review"),
("Accept all changes owner decision","قبول همه تغییرات","Review > Accept All","Only on document owner instruction.","track-changes-review"),
("Reject all changes owner decision","رد همه تغییرات","Review > Reject All","Keeps original text.","track-changes-review"),
("Reading view Word","نمای خواندن سند","View > Read Mode","No editing accidents while reading.","accessibility-check"),
("Outline view chapters","نمای فصل‌بندی","View > Outline","Promote/demote headings by level.","long-document"),
("Draft view fast editing","نمای پیش‌نویس سریع","View > Draft","Headers/images hidden for speed.","long-document"),
]
PPT_TECHNIQUES = [
("New slide shortcut","میان‌بر اسلاید جدید","Ctrl+M","Uses current layout.","powerpoint-deck"),
("Duplicate slide shortcut","تکرار اسلاید","Ctrl+D on slide thumbnail","Copy then edit differences.","presentation-design"),
("Start slideshow beginning","شروع ارائه از اول","F5","From first slide.","speaker-notes"),
("Start slideshow current","شروع از اسلاید فعلی","Shift+F5","Rehearse from middle.","speaker-notes"),
("End slideshow","ختم ارائه","Esc","Returns to editing.","speaker-notes"),
("Next slide presenter","اسلاید بعدی ارائه","PageDown / Space / click","Presenter remote same keys.","speaker-notes"),
("Previous slide presenter","اسلاید قبلی ارائه","PageUp","Back one slide.","speaker-notes"),
("Black screen during talk","صفحه سیاه هنگام صحبت","B key","Press B again to resume.","speaker-notes"),
("White screen during talk","صفحه سفید هنگام صحبت","W key","Focus attention on speaker.","speaker-notes"),
("Slide number jump presenter","رفتن به اسلاید نمبر","Type number then Enter","During slideshow.","speaker-notes"),
("Presenter view notes","نمای ارائه‌دهنده و یادداشت","Alt+F5","Notes + timer on presenter screen.","speaker-notes"),
("Insert picture slide","درج عکس در اسلاید","Insert > Pictures","Alt text after insert.","photo-story-slides"),
("Insert chart slide","درج نمودار اسلاید","Insert > Chart","Edit data sheet values.","financial-deck"),
("Insert table slide","درج جدول اسلاید","Insert > Table","Keep rows readable, split if many.","comparison-slides"),
("Insert SmartArt slide","درج نمودار هوشمند","Insert > SmartArt","Short labels only.","presentation-story"),
("Insert shape slide","درج شکل اسلاید","Insert > Shapes","Align with guides.","infographic-slides"),
("Insert icon slide","درج آیکون اسلاید","Insert > Icons","Label icon meaning.","infographic-slides"),
("Insert video slide","درج ویدیو اسلاید","Insert > Video","Test playback + sound before talk.","training-deck"),
("Insert audio slide","درج صدا اسلاید","Insert > Audio","Volume and autoplay deliberate.","training-deck"),
("Slide master edit","ویرایش قالب اصلی اسلاید","View > Slide Master","Change once, all slides update.","presentation-design"),
("Slide layout change","تغییر چیدمان اسلاید","Home > Layout","Content remaps to placeholders.","presentation-design"),
("Slide size 16:9","اندازه اسلاید شانزده نه","Design > Slide Size > Widescreen","Check projector ratio.","presentation-design"),
("Theme colours change","تغییر رنگ قالب","Design > Variants > Colors","Contrast recheck after.","slide-accessibility" if False else "accessibility-check"),
("Background format slide","قالب پس‌زمینه اسلاید","Design > Format Background","Text contrast over image checked.","presentation-design"),
("Transition apply all","انتقال برای همه اسلایدها","Transitions > Apply To All","One consistent transition.","presentation-design"),
("Animation pane order","ترتیب انیمیشن‌ها","Animations > Animation Pane","Build points one by one.","training-deck"),
("Animation trigger click","انیمیشن با کلیک","Animations > Start On Click","Presenter controls reveal.","quiz-deck"),
("Morph transition use","انتقال مورف","Transitions > Morph","Same object moves between slides.","photo-story-slides"),
("Zoom summary slide","اسلاید خلاصه زوم","Insert > Zoom > Summary Zoom","Jump to sections non-linearly.","pitch-deck"),
("Section add slides","بخش‌بندی اسلایدها","Home > Section > Add Section","Organize long deck.","project-status-deck"),
("Hide slide backup","پنهان کردن اسلاید پشتیبان","Right-click slide > Hide Slide","Backup detail not shown unless needed.","speaker-notes"),
("Speaker notes pane","پنل یادداشت گوینده","View > Notes","Write talking points per slide.","speaker-notes"),
("Notes page print","چاپ یادداشت‌ها","File > Print > Notes Pages","Handout with notes.","speaker-notes"),
("Handout print 3 slides","چاپ جزوه سه اسلاید","File > Print > 3 Slides handout","Lines for audience notes.","training-deck"),
("Export slides PDF","خروجی پی‌دی‌اف اسلاید","File > Export > Create PDF","Fonts/images embedded in PDF.","presentation-design"),
("Compress pictures deck","کم کردن حجم عکس‌ها","Picture Format > Compress Pictures","Email size vs quality tradeoff.","photo-story-slides"),
("Crop picture slide","برش عکس اسلاید","Picture Format > Crop","Do not crop meaning out.","photo-story-slides"),
("Align shapes distribute","تراز و توزیع شکل‌ها","Shape Format > Align > Distribute","Even spacing infographic.","infographic-slides"),
("Group shapes slide","گروه کردن شکل‌ها","Select shapes > Ctrl+G","Move diagram as one.","infographic-slides"),
("Ungroup shapes slide","جدا کردن گروه شکل","Ctrl+Shift+G","Edit parts individually.","infographic-slides"),
("Bring shape to front","آوردن شکل به جلو","Shape Format > Bring to Front","Z-order fix.","presentation-design"),
("Send shape to back","بردن شکل به عقب","Shape Format > Send to Back","Background shape behind text.","presentation-design"),
("Eyedropper colour match","قطره‌چکان رنگ","Shape Fill > Eyedropper","Match brand colour from logo.","presentation-design"),
("Alt text slide image","متن جایگزین عکس اسلاید","Right-click > Edit Alt Text","Screen reader description.","accessibility-check"),
("Reading order check","بررسی ترتیب خواندن","Review > Check Accessibility","Fix reading order issues.","accessibility-check"),
("Rehearse timings","تمرین زمان‌بندی ارائه","Slide Show > Rehearse Timings","Per-slide seconds recorded.","speaker-notes"),
("Record slideshow narration","ضبط صدای ارائه","Slide Show > Record","Mic test first.","training-deck"),
("Compare presentations","مقایسه دو ارائه","Review > Compare","Merge reviewer changes.","track-changes-review"),
]
EXCEL_TECHNIQUES = [
("Flash Fill pattern","پر کردن خودکار الگو","Ctrl+E","Learns pattern from example; verify all rows.","data-cleaning"),
("Quick Analysis totals","تحلیل سریع مجموع","Ctrl+Q","Totals/charts preview before apply.","dashboard-design"),
("Recommended charts","نمودار پیشنهادی اکسل","Insert > Recommended Charts","Choose by message, not first suggestion.","chart-storytelling"),
("Recommended pivot tables","پیوت پیشنهادی","Insert > Recommended PivotTables","Check fields before accept.","pivot-analysis"),
("Get data from text CSV","وارد کردن فایل متنی","Data > From Text/CSV","Set phone column text type.","power-query-cleaning"),
("Remove duplicates preview","حذف تکراری با پیش‌نمایش","Data > Remove Duplicates","Choose key columns; count reported.","duplicate-detection"),
("Text to columns split","تقسیم متن به ستون","Data > Text to Columns","Delimiter + destination checked.","text-functions"),
("Consolidate ranges sum","یکجا کردن محدوده‌ها","Data > Consolidate","Labels match across sheets.","sumifs-reporting"),
("Group rows outline","گروه‌بندی سطرها","Data > Group","Collapse detail, totals visible.","report-design"),
("Subtotal command grouped","مجموع فرعی گروهی","Data > Subtotal","Sort by group first.","sumifs-reporting"),
("Data validation circle invalid","دایره داده نامعتبر","Data > Circle Invalid Data","Finds old invalid entries.","data-validation"),
("Conditional formatting manager","مدیریت قالب شرطی","Home > Conditional Formatting > Manage Rules","Remove duplicate/dead rules.","conditional-formatting"),
("Format as table shortcut","جدول رسمی میان‌بر","Ctrl+T","Header row checkbox correct.","table-styles"),
("Insert pivot chart","نمودار پیوت","PivotTable Analyze > PivotChart","Filters follow pivot.","pivot-analysis"),
("Slicer insert pivot","درج فیلتر دکمه‌ای پیوت","PivotTable Analyze > Insert Slicer","Connect to correct pivot.","slicers-timelines"),
("Timeline insert pivot","درج خط زمانی پیوت","PivotTable Analyze > Insert Timeline","Needs real dates.","slicers-timelines"),
("What-if data table","جدول داده سناریو","Data > What-If > Data Table","Input cell reference correct.","what-if-analysis"),
("Scenario manager","مدیریت سناریوها","Data > What-If > Scenario Manager","Named scenarios with inputs.","what-if-analysis"),
("Goal seek dialog","هدف‌یابی اکسل","Data > What-If > Goal Seek","Set cell, to value, by changing cell.","goal-seek-solver"),
("Solver add-in check","بررسی حل‌کننده","Data > Solver (if enabled)","Constraints listed before solve.","goal-seek-solver"),
("Trace precedents arrows","ردیابی خانه‌های وابسته","Formulas > Trace Precedents","Audit before changing formula.","formula-audit"),
("Trace dependents arrows","ردیابی وابسته‌ها","Formulas > Trace Dependents","Impact of changing a cell.","formula-audit"),
("Evaluate formula step","ارزیابی گام فرمول","Formulas > Evaluate Formula","Find which part errors.","error-diagnosis"),
("Error checking dialog","بررسی خطای فرمول","Formulas > Error Checking","Review each flagged cell.","error-diagnosis"),
("Watch window cells","پنجره نظارت خانه‌ها","Formulas > Watch Window","Monitor totals while editing elsewhere.","formula-audit"),
("Name manager audit","مدیریت نام محدوده‌ها","Formulas > Name Manager","Broken #REF names listed.","named-ranges"),
("Create names from headers","ساخت نام از سرفصل","Formulas > Create from Selection","Top row labels become names.","named-ranges"),
("Calculation options manual","محاسبه دستی فایل بزرگ","Formulas > Calculation Options","Recalculate F9 before reporting.","formula-audit"),
("Iterative calculation warning","هشدار محاسبه تکراری","File > Options > Formulas","Never enable to hide circular ref.","circular-reference"),
("Protect sheet inputs unlocked","حفاظت شیت ورودی آزاد","Review > Protect Sheet","Unlock inputs first.","workbook-protection"),
("Allow edit ranges","محدوده ویرایش مجاز","Review > Allow Edit Ranges","Password per range owner-set.","workbook-protection"),
("Track changes workbook legacy","پیگیری تغییرات فایل","Review > Track Changes (legacy)","Shared workbook limits noted.","track-changes-review"),
("Comments threaded resolve","نظر و حل آن","Review > New Comment","Resolve after answer.","track-changes-review"),
("Notes legacy cell","یادداشت خانه","Review > Notes > New Note","Explain assumption at cell.","report-design"),
("Hyperlink to sheet cell","لینک به خانه شیت","Ctrl+K > Place in This Document","Dashboard navigation.","dashboard-design"),
("Insert screenshot range","تصویر محدوده در شیت","Insert > Screenshot","Static image, label date.","dashboard-design"),
("Camera tool live picture","تصویر زنده محدوده","Camera tool (customize ribbon)","Live linked picture of range.","dashboard-design"),
("Freeze top row","ثابت کردن سطر اول","View > Freeze Panes > Freeze Top Row","Header visible scrolling.","print-setup"),
("Split window panes","تقسیم پنجره شیت","View > Split","Compare distant rows.","data-cleaning"),
("Custom views print settings","نمای سفارشی چاپ","View > Custom Views","Saved filter/print combos.","print-setup"),
("Page break preview","پیش‌نمایش شکست صفحه","View > Page Break Preview","Drag breaks deliberately.","print-setup"),
("Print titles repeat rows","تکرار سطر در چاپ","Page Layout > Print Titles","Header row each page.","print-setup"),
("Print area set clear","تعیین محدوده چاپ","Page Layout > Print Area","Exclude scratch columns.","print-setup"),
("Header footer page number","شماره صفحه چاپ اکسل","Page Layout > Header/Footer","&P page, &N total codes.","print-setup"),
("Sheet right to left toggle","راست‌به‌چپ کردن شیت","Page Layout > Sheet Right-to-Left","Dari sheets RTL.","rtl-document"),
("Sort custom list months","مرتب‌سازی ماه شمسی","Data > Sort > Custom List","حمل..حوت order list.","jalali-dates"),
("Filter by colour","فیلتر بر اساس رنگ","Data > Filter > Filter by Color","Colour meaning legend required.","conditional-formatting"),
("Advanced filter criteria","فیلتر پیشرفته شرطی","Data > Advanced","Criteria range headers match.","data-cleaning"),
("Find all formulas","پیدا کردن همه فرمول‌ها","Ctrl+G > Special > Formulas","Audit formula columns.","formula-audit"),
("Go to special blanks","رفتن به خانه‌های خالی","Ctrl+G > Special > Blanks","Fill or report missing.","data-cleaning"),
("Select visible cells only","انتخاب خانه‌های دیده‌شده","Alt+;","Copy filtered rows without hidden.","data-cleaning"),
("Fill series dates","پر کردن سلسله تاریخ","Home > Fill > Series","Step/day/month chosen.","date-arithmetic"),
("AutoFit column width","تنظیم خودکار عرض ستون","Double-click column border","Designed sheets: bounded use.","print-setup"),
("Wrap text header","پیچیدن متن سرفصل","Home > Wrap Text","Header row height adjusted.","table-styles"),
("Merge center title warning","ادغام عنوان هشدار","Home > Merge & Center","Titles only, never data headers.","table-styles"),
("Accounting number format","قالب عدد حسابداری","Ctrl+Shift+4 currency variant","Currency symbol alignment; AFN label manual.","invoice-design"),
("Percentage format shortcut","قالب فیصدی میان‌بر","Ctrl+Shift+5","Value 0.1 shows 10%.","statistical-analysis"),
("Date format shortcut","قالب تاریخ میان‌بر","Ctrl+Shift+3","Gregorian display format.","date-arithmetic"),
("Scientific format shortcut","قالب علمی میان‌بر","Ctrl+Shift+6","Large/small numbers.","statistical-analysis"),
("Borders outline shortcut","حاشیه دور جدول","Ctrl+Shift+7","Outline border selection.","table-styles"),
("Remove borders shortcut","حذف حاشیه‌ها","Ctrl+Shift+_","Clears borders selection.","table-styles"),
]
# (province_en, province_fa, capital_en, capital_fa)
PROVINCES = [
("Badakhshan","بدخشان","Fayzabad","فیض‌آباد"),("Badghis","بادغیس","Qala-e Naw","قلعه نو"),
("Baghlan","بغلان","Pul-e Khumri","پلخمری"),("Balkh","بلخ","Mazar-e Sharif","مزار شریف"),
("Bamyan","بامیان","Bamyan","بامیان"),("Daykundi","دایکندی","Nili","نیلی"),
("Farah","فراه","Farah","فراه"),("Faryab","فاریاب","Maymana","میمنه"),
("Ghazni","غزنی","Ghazni","غزنی"),("Ghor","غور","Firozkoh","فیروزکوه"),
("Helmand","هلمند","Lashkar Gah","لشکرگاه"),("Herat","هرات","Herat","هرات"),
("Jowzjan","جوزجان","Sheberghan","شبرغان"),("Kabul","کابل","Kabul","کابل"),
("Kandahar","کندهار","Kandahar","کندهار"),("Kapisa","کاپیسا","Mahmud-e Raqi","محمود راقی"),
("Khost","خوست","Khost","خوست"),("Kunar","کنر","Asadabad","اسعدآباد"),
("Kunduz","کندز","Kunduz","کندز"),("Laghman","لغمان","Mehtar Lam","مهترلام"),
("Logar","لوگر","Pul-e Alam","پل علم"),("Nangarhar","ننگرهار","Jalalabad","جلال‌آباد"),
("Nimruz","نیمروز","Zaranj","زرنج"),("Nuristan","نورستان","Parun","پارون"),
("Paktia","پکتیا","Gardez","گردیز"),("Paktika","پکتیکا","Sharana","شرنه"),
("Panjshir","پنجشیر","Bazarak","بازارک"),("Parwan","پروان","Charikar","چاریکار"),
("Samangan","سمنگان","Aybak","ایبک"),("Sar-e Pol","سرپل","Sar-e Pol","سرپل"),
("Takhar","تخار","Taloqan","تالقان"),("Uruzgan","ارزگان","Tarin Kot","ترین‌کوت"),
("Wardak","میدان وردک","Maidan Shahr","میدان‌شهر"),("Zabul","زابل","Qalat","قلات"),
]
# (month_no, name_fa, name_en, days, season_fa)
JALALI_MONTHS = [
(1,"حمل","Hamal",31,"بهار"),(2,"ثور","Sawr",31,"بهار"),(3,"جوزا","Jawza",31,"بهار"),
(4,"سرطان","Saratan",31,"تابستان"),(5,"اسد","Asad",31,"تابستان"),(6,"سنبله","Sonbola",31,"تابستان"),
(7,"میزان","Mizan",30,"خزان"),(8,"عقرب","Aqrab",30,"خزان"),(9,"قوس","Qaws",30,"خزان"),
(10,"جدی","Jadi",30,"زمستان"),(11,"دلو","Dalwa",30,"زمستان"),(12,"حوت","Hut",29,"زمستان"),
]
# (extension, host, description_en, description_fa, macro_warning)
FILE_FORMATS = [
(".xlsx","Excel","Excel workbook without macros","فایل اکسل بدون ماکرو",False),
(".xlsm","Excel","Excel workbook that may contain macros","فایل اکسل دارای ماکرو",True),
(".xls","Excel","Legacy Excel 97-2003 workbook","فایل قدیمی اکسل",True),
(".xlsb","Excel","Binary Excel workbook, faster large files","فایل باینری اکسل",True),
(".csv","Excel","Comma-separated text table","جدول متنی جداشده با کامه",False),
(".docx","Word","Word document without macros","سند ورد بدون ماکرو",False),
(".docm","Word","Word document that may contain macros","سند ورد دارای ماکرو",True),
(".doc","Word","Legacy Word 97-2003 document","سند قدیمی ورد",True),
(".dotx","Word","Word template without macros","قالب ورد بدون ماکرو",False),
(".pptx","PowerPoint","PowerPoint presentation without macros","ارائه بدون ماکرو",False),
(".pptm","PowerPoint","PowerPoint presentation that may contain macros","ارائه دارای ماکرو",True),
(".ppt","PowerPoint","Legacy PowerPoint 97-2003 presentation","ارائه قدیمی",True),
(".potx","PowerPoint","PowerPoint template","قالب ارائه",False),
(".ppsx","PowerPoint","PowerPoint show that opens in slideshow","نمایش مستقیم اسلاید",False),
(".pdf","any","Portable document for fixed-layout sharing/printing","سند ثابت برای چاپ و اشتراک",False),
(".txt","any","Plain text, no formatting","متن ساده بدون قالب",False),
(".rtf","Word","Rich text exchange format","متن قالب‌دار قابل تبادل",False),
(".odt","Word","OpenDocument text","سند متنی باز",False),
(".ods","Excel","OpenDocument spreadsheet","جدول باز",False),
(".odp","PowerPoint","OpenDocument presentation","ارائه باز",False),
(".xltx","Excel","Excel template without macros","قالب اکسل بدون ماکرو",False),
(".xlam","Excel","Excel add-in that may contain macros","افزونه اکسل دارای ماکرو",True),
]

CORE_SKILLS = [
    ("excel-database","excel","build_database","دیتابیس مکتب بساز","Build a school database"),
    ("excel-formulas","excel","insert_formula","جمع ستون فروش را حساب کن","Sum the sales column"),
    ("word-document","word","execute_office_capability","مکتوب رسمی بنویس","Write an official letter"),
    ("powerpoint-deck","powerpoint","insert_slide","ارائه آموزشی بساز","Build a training presentation"),
    ("afghan-business","any","build_database","برای دکانم سیستم قرض بساز","Build a credit system for my shop"),
]
TOOL_WHITELIST = {
 "get_office_template","load_skill","submit_execution_plan","verify_execution_plan",
 "read_office_access","search_conversation","search_office_reference","read_document_map",
 "read_document_section","read_selection","read_document","read_presentation",
 "search_document","capture_chart_as_image","capture_slide_as_image",
 "capture_current_view_as_image","list_office_capabilities","show_office_tool",
 "list_omnix_tools","read_omnix_settings","create_data_table","write_to_cell",
 "insert_formula","rewrite_selected_text","insert_slide","add_speaker_notes",
 "highlight_range","format_range","execute_office_capability","build_database",
 "update_omnix_settings"}
TOOL_DESCRIPTIONS = {
 "get_office_template":"Get a built-in Office template shape before building.",
 "load_skill":"Load the matching skill pack slice before a gated build.",
 "submit_execution_plan":"Submit a staged execution plan for confirmation.",
 "verify_execution_plan":"Verify a submitted plan against the document.",
 "read_office_access":"Measure read-only/protection access of the host document.",
 "search_conversation":"Recall earlier decisions in this conversation.",
 "search_office_reference":"Search educational Office reference and the bundled knowledge corpus.",
 "read_document_map":"List sheets/sections/slides with exact names and ranges.",
 "read_document_section":"Read exact cells/paragraphs/shapes in a bounded section.",
 "read_selection":"Read the current selection and its address.",
 "read_document":"Read a bounded whole-document extract.",
 "read_presentation":"Read slide structure, shapes and notes.",
 "search_document":"Find a person, amount, phrase or formula across the document.",
 "capture_chart_as_image":"Capture a chart image when the model supports vision.",
 "capture_slide_as_image":"Capture a slide image when the model supports vision.",
 "capture_current_view_as_image":"Capture the current Office view as image.",
 "list_office_capabilities":"List exact implemented capability ids and arguments.",
 "show_office_tool":"Activate the exact native Ribbon tab for a mapped control.",
 "list_omnix_tools":"List every OMNIX tool with read/write governance.",
 "read_omnix_settings":"Read provider/model/language/mode settings; keys never shown.",
 "create_data_table":"Create one styled data table in Excel.",
 "write_to_cell":"Write a value to an exact inspected cell.",
 "insert_formula":"Insert a formula into an exact inspected cell.",
 "rewrite_selected_text":"Rewrite the selected Word text in place.",
 "insert_slide":"Insert a slide with title/body into PowerPoint.",
 "add_speaker_notes":"Add speaker notes to a slide.",
 "highlight_range":"Highlight an exact Excel range.",
 "format_range":"Format an exact Excel range.",
 "execute_office_capability":"Execute one catalogued Office capability with documented args.",
 "build_database":"Build a multi-sheet record system from template or composed primitives.",
 "update_omnix_settings":"Change OMNIX settings only on user request, confirmed.",
}
MS = {"Excel":"https://support.microsoft.com/en-us/excel",
      "Word":"https://support.microsoft.com/en-us/word",
      "PowerPoint":"https://support.microsoft.com/en-us/powerpoint",
      "any":"https://support.microsoft.com/en-us/office"}

def render_skill(spec):
    sid,host,en,fa,triggers,tool,entities,rules,checks,ex_fa,ex_en = spec
    task = {"build_database":"build, report, audit",
            "insert_formula":"formula, report",
            "create_data_table":"table, print",
            "execute_office_capability":"edit, format, report",
            "insert_slide":"deck, edit",
            "add_speaker_notes":"edit, present",
            "read_document":"audit, report",
            "read_presentation":"audit, report",
            "search_document":"audit, fix",
            "list_office_capabilities":"audit, plan"}.get(tool,"build, report")
    desc = "%s (%s): %s. Use for %s work in %s." % (
        en, fa, entities.split(";")[0].strip(), en.lower(), host)
    lines = ["---","name: "+sid,"id: "+sid,"description: "+desc,
             "version: 1.0","host: "+host,"title_en: "+en,"title_fa: "+fa,
             "triggers: "+triggers,"task_types: "+task,"language: fa,en",
             "priority: 10","---","## Instructions",
             "- Scope/entities: "+entities.replace("; ","; ")+"."]
    for r in rules.split("; "):
        lines.append("- "+r.strip().rstrip(".")+".")
    lines.append("- Tool: load_skill, then %s; preview/confirm, read-back "
                 "verify, exact report. Simple Dari/English; never invent "
                 "names/rates/dates; AFN/USD separate." % tool)
    lines.append("## Checks")
    for c in checks.split("; "):
        lines.append("- "+c.strip().rstrip(".")+".")
    lines.append("- Read-back verified (no #VALUE!/#REF!); نمونه labelled; "
                 "monitor outcome recorded.")
    # Standard contract sections (every pack): governed access,
    # conversation rules, safe learning, Dari dictionary, click map.
    # Domain line inside Dari dictionary + click map keeps them specific.
    dari_terms = ", ".join(sorted({w for w in re.findall(
        r"[\u0600-\u06FF][\u0600-\u06FF\u200c ]{1,18}", entities+triggers)
        if len(w.strip()) > 2})[:6])
    lines.append("## Access map")
    lines.append("- list_omnix_tools, read_omnix_settings, "
                 "update_omnix_settings (user-confirmed; API keys never "
                 "shown/changed), list_office_capabilities, show_office_tool, "
                 "search_document, read_document_map/section, load_skill. "
                 "Ask read-only; Plan preview+confirm; Edit governed writes "
                 "with read-back.")
    lines.append("## Conversation rules")
    lines.append("- Answer the exact question first; never reintroduce "
                 "OMNIX mid-chat; never garbled/mixed script or third "
                 "language; simple Afghan Dari; exact location only from "
                 "live evidence.")
    lines.append("## Learn / self-improve")
    lines.append("- LEARN یادگیری only after verified success: anonymized "
                 "structure-only recipe, no names/amounts/rows. Never "
                 "silently self-modify skills/settings/permissions; "
                 "propose, user approves, eval before promotion.")
    lines.append("## Dari dictionary")
    lines.append("- %s: %s. Canonical Afghan terms only: دکان، تانگ تیل، "
                 "طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، "
                 "شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، "
                 "موجودی، افغانی/دالر separate." % (fa, dari_terms or fa))
    lines.append("## Action / click map")
    lines.append("- Reveal exact %s target before %s; verify after. NEVER "
                 "write title/header/totals/derived formula cells or "
                 "outside the inspected target." % (host, tool))
    lines.append("## Examples")
    lines.append("- «%s» -> load_skill {%s}, then %s; verify and report in Dari."
                 % (ex_fa, sid, tool))
    lines.append("- \"%s\" -> load_skill {%s}, then %s; verify and report."
                 % (ex_en, sid, tool))
    return "\n".join(lines)+"\n"

def cs_strings(text, start):
    """String literals of the C# call whose '(' is at/after start, plus end."""
    i = text.index("(", start); depth = 0; out = []; cur = None; esc = False
    while i < len(text):
        ch = text[i]
        if cur is not None:
            if esc:
                cur += {"n":"\n","t":"\t","r":"\r",'"':'"',"\\":"\\"}.get(ch, ch)
                esc = False
            elif ch == "\\": esc = True
            elif ch == '"': out.append(cur); cur = None
            else: cur += ch
        elif ch == '"': cur = ""
        elif ch == "(": depth += 1
        elif ch == ")":
            depth -= 1
            if depth == 0: return out, i
        i += 1
    return out, i

def parse_capabilities():
    caps = {}
    ctx = os.path.join(ROOT,"src/OMNIX.Core/Context")
    for fn in sorted(os.listdir(ctx)):
        if not fn.endswith(".cs"): continue
        text = open(os.path.join(ctx,fn),encoding="utf-8").read()
        for m in re.finditer(r"(?:x\.Add\(C\(|Add\(x,)\s*HostType\.(\w+)\s*,", text):
            ss,_ = cs_strings(text, m.start())
            if len(ss) >= 4:
                caps[(m.group(1),ss[0])] = (ss[1],ss[2],ss[3],
                    "src/OMNIX.Core/Context/"+fn)
        implied = {"OfficeCapabilityWordLane.cs":"Word",
                   "OfficeCapabilityPowerPoint.cs":"PowerPoint"}.get(fn)
        if implied:
            for m in re.finditer(r'Add\(x,\s*"', text):
                ss,_ = cs_strings(text, m.start())
                if len(ss) >= 4:
                    caps[(implied,ss[0])] = (ss[1],ss[2],ss[3],
                        "src/OMNIX.Core/Context/"+fn)
    text = open(os.path.join(ctx,"ExcelCapabilityPlan.cs"),encoding="utf-8").read()
    for m in re.finditer(r"\n\s*E\(\"", text):
        ss,_ = cs_strings(text, m.start())
        if len(ss) >= 5:
            caps[("Excel",ss[0])] = (ss[1],ss[2],ss[4],
                "src/OMNIX.Core/Context/ExcelCapabilityPlan.cs")
    return caps

def parse_primitives():
    prims = []
    exp = open(os.path.join(ROOT,
        "src/OMNIX.Core/Agent/Database/ExpandedPrimitives.cs"),
        encoding="utf-8").read()
    for m in re.finditer(r"\n\s*P\(\"", exp):
        ss,_ = cs_strings(exp, m.start())
        if len(ss) >= 8:
            prims.append(dict(id=ss[0],category=ss[1],fa=ss[2],en=ss[3],
                when=ss[4],keyword=ss[5],detail_fa=ss[6],detail_en=ss[7],
                fields="id, name, detail(%s), date, amount, qty, status, phone, note" % ss[7],
                forbidden="never delete rows; mark status, keep date + amount history exact",
                source="src/OMNIX.Core/Agent/Database/ExpandedPrimitives.cs"))
    core = open(os.path.join(ROOT,
        "src/OMNIX.Core/Agent/Database/CompositionPrimitives.cs"),
        encoding="utf-8").read()
    blocks = re.split(r"new SkillPrimitive\s*\{", core)[1:]
    for b in blocks:
        def g(pat):
            mm = re.search(pat, b); return mm.group(1) if mm else ""
        pid = g(r'Id = "([a-z_]+)"')
        if not pid: continue
        fields = re.findall(r'\bF\("([a-z_]+)",\s*"([^"]*)",\s*"([^"]*)"', b)
        prims.append(dict(id=pid,category=g(r'Category = "(\w+)"'),
            fa=g(r'TitleFa = "([^"]*)"'),en=g(r'TitleEn = "([^"]*)"'),
            when=g(r'When = "([^"]*)"'),keyword=g(r'Keywords = new\[\] \{ "([^"]*)"'),
            detail_fa="",detail_en="",
            fields=", ".join("%s(%s)"%(f[0],f[2]) for f in fields),
            forbidden=g(r'Forbidden = "([^"]*)"'),
            source="src/OMNIX.Core/Agent/Database/CompositionPrimitives.cs"))
    return prims

def parse_lexicon():
    text = open(os.path.join(ROOT,
        "src/OMNIX.Core/Agent/Database/DariLexicon.cs"),encoding="utf-8").read()
    out = []
    for m in re.finditer(r"\n\s*E\(\"", text):
        ss,_ = cs_strings(text, m.start())
        if len(ss) >= 3:
            out.append((ss[0],ss[1],ss[2],ss[3:]))
    return out

def rec(rid,kind,host,prompt_en,prompt_fa,answer,guidance,skill,tool,source,**kw):
    r = dict(id=rid,kind=kind,host=host,prompt_en=prompt_en,prompt_fa=prompt_fa,
             answer=answer,guidance=guidance,expected_skill=skill,
             expected_tool=tool,source=source)
    r.update(kw); return r

def build_corpus(skill_ids):
    rows = []
    collector = []
    catalogue = []
    total_in = 0
    input_ids = set()
    old_path = os.path.join(ROOT,"knowledge/excel-training-corpus.jsonl")
    for line in open(old_path,encoding="utf-8"):
        if not line.strip(): continue
        total_in += 1
        r = json.loads(line)
        input_ids.add(r["id"])
        if "cycle" in r:
            # Collector record: owned by the ingest tool, preserved
            # verbatim. Must divert before the kind check below, or
            # collector rows inflate the kept count and a naive assert
            # fix would overwrite the corpus without them.
            collector.append(r)
            continue
        if r.get("kind") == "template-structure":
            # Template catalogue rows: owned by the catalogue ingest,
            # preserved verbatim between base and collector rows.
            # Diverting here keeps a rerun from silently dropping
            # all 1,464 of them (they carry no "cycle" field).
            catalogue.append(r)
            continue
        if r.get("kind") in ("capability","primitive","lexicon","skill-routing",
                "template-entity","formula-recipe","word-technique",
                "powerpoint-technique","excel-technique","province",
                "jalali-month","file-format","omnix-tool"):
            continue  # regenerated below; keep only the original 617 kinds
        if r["kind"] == "function":
            r.update(host="Excel",answer=r.get("example") or r["guidance"],
                     expected_skill="excel-formulas",
                     expected_tool="search_office_reference")
        elif r["kind"] == "shortcut":
            r.update(host="Excel",
                     prompt_en="What is the Excel shortcut to %s?" % r["action"].lower(),
                     guidance="Keyboard shortcut; verify in installed Excel version.",
                     expected_skill="excel-database",
                     expected_tool="show_office_tool")
        elif r["kind"] == "technique":
            r.update(host="Excel",
                     prompt_en="How do I correctly do this Excel technique: %s?" % r["technique"],
                     answer=r["guidance"],source=MS["Excel"],
                     expected_skill="excel-database",
                     expected_tool="execute_office_capability")
        rows.append(r)
    assert len(rows) == 617, len(rows)

    caps = parse_capabilities()
    assert len(caps) == 324, len(caps)
    host_skill = {"Excel":"excel-database","Word":"word-document",
                  "PowerPoint":"powerpoint-deck"}
    for (host,cid),(cat,desc,args,src) in sorted(caps.items()):
        rows.append(rec("capability-%s-%s"%(host.lower(),cid.replace(".","-")),
            "capability",host,
            "In %s, how do I do this with OMNIX: %s" % (host,desc),
            "در %s این کار را با OMNIX چطور انجام دهم: %s (%s)" % (host,desc,cid),
            "execute_office_capability {capability:\"%s\", args:{%s}}" % (cid,args),
            "Category %s. Confirm exact target first (list_office_capabilities "
            "if unsure), preview/confirm per mode, read back after. "
            "Never invent a capability id." % cat,
            host_skill[host],"execute_office_capability",src+"#"+cid,
            category=cat,capability=cid,arguments=args))

    prims = parse_primitives()
    assert len(prims) == 134, len(prims)
    for p in prims:
        rows.append(rec("primitive-"+p["id"].replace("_","-"),"primitive","Excel",
            "Which composition primitive builds a %s register, and with what fields?" % p["en"],
            "برای ثبت %s کدام بخش ترکیبی و با کدام ستون‌ها ساخته شود؟" % p["fa"],
            "build_database {spec:{compose:[\"%s\"]}} fields: %s" % (p["id"],p["fields"]),
            "Category %s. When: %s. Forbidden: %s. Compose with customer/"
            "payment/status digits as the request needs; verify read-back."
            % (p["category"],p["when"],p["forbidden"]),
            "excel-database","build_database",p["source"]+"#"+p["id"],
            category=p["category"],primitive=p["id"]))

    lex = parse_lexicon()
    assert len(lex) == 139, len(lex)
    for i,(canon,eng,used,variants) in enumerate(lex,1):
        rows.append(rec("dari-lexicon-%03d"%i,"lexicon","any",
            "What is the canonical Afghan Dari heading for '%s'?" % eng,
            "عنوان درست دری برای «%s» چیست؟" % eng,
            "%s (%s), used in %s" % (canon,eng,used),
            "Variants users type: %s. Output always canonical Afghan Dari; "
            "never the Iranian substitute." % (", ".join(variants) or "none listed"),
            "afghan-business","load_skill",
            "src/OMNIX.Core/Agent/Database/DariLexicon.cs#"+canon,
            canonical=canon,english=eng))

    routing = [(s[0],s[1],s[5],s[9],s[10]) for s in SKILLS] + CORE_SKILLS
    assert len(routing) == 165, len(routing)
    for sid,host,tool,ex_fa,ex_en in routing:
        rows.append(rec("skill-routing-"+sid,"skill-routing",
            host.capitalize() if host!="any" else "any",
            ex_en,ex_fa,
            "load_skill {%s} then %s" % (sid,tool),
            "Route to the %s pack first; follow its checks, preview/confirm "
            "per mode, verify by read-back." % sid,
            sid,tool,"skills/%s/SKILL.md"%sid))

    pack = json.load(open(os.path.join(ROOT,"knowledge/knowledge-pack.json"),
                          encoding="utf-8"))
    n_ent = 0
    for recipe in pack["recipes"]:
        for ent in recipe["entities"]:
            n_ent += 1
            fields = ", ".join("%s:%s"%(f["key"],f["type"]) for f in ent["fields"])
            rows.append(rec("template-%s-%s"%(recipe["template"].replace("_","-"),
                    ent["key"].replace("_","-")),"template-entity","Excel",
                "In the %s template, what fields does the %s sheet have?"
                % (recipe["template"],ent["key"]),
                "در قالب %s، شیت %s کدام ستون‌ها را دارد؟"
                % (recipe["template"],ent["key"]),
                fields,
                "Derived/total fields are formulas written by the compiler; "
                "never type over them. Build with build_database template \"%s\"."
                % recipe["template"],
                "excel-database","build_database",
                "knowledge/knowledge-pack.json#%s.%s"%(recipe["template"],ent["key"]),
                template=recipe["template"],entity=ent["key"]))
    assert n_ent == 65, n_ent

    for i,(en,fa,formula,note) in enumerate(FORMULA_RECIPES,1):
        rows.append(rec("formula-recipe-%03d"%i,"formula-recipe","Excel",
            "Excel formula: %s" % en,"فرمول اکسل: %s" % fa,formula,
            note+" Adapt ranges to the actual sheet; verify result and "
            "error values before reporting.",
            "excel-formulas","insert_formula",MS["Excel"],example=formula))
    for kind,host,data in (("word-technique","Word",WORD_TECHNIQUES),
                           ("powerpoint-technique","PowerPoint",PPT_TECHNIQUES),
                           ("excel-technique","Excel",EXCEL_TECHNIQUES)):
        for i,(en,fa,answer,note,skill) in enumerate(data,1):
            tool = ("search_office_reference" if re.match(
                r"(Ctrl|Alt|Shift|F\d|Esc|B key|W key|Page)",answer)
                else "execute_office_capability")
            rows.append(rec("%s-%03d"%(kind,i),kind,host,
                "In %s: %s — how?" % (host,en),
                "در %s: %s چطور انجام شود؟" % (host,fa),answer,note,
                skill,tool,MS[host]))
    for en,fa,cap_en,cap_fa in PROVINCES:
        rows.append(rec("province-"+en.lower().replace(" ","-"),"province","any",
            "What is the capital of %s province, Afghanistan?" % en,
            "مرکز ولایت %s کجاست؟" % fa,
            "%s (%s)" % (cap_en,cap_fa),
            "One of Afghanistan's 34 provinces; district must belong to "
            "this province in address registers.",
            "afghan-addresses","build_database",
            "src/OMNIX.Core/Agent/Database/AfghanReference.cs#"+en,
            province=en,capital=cap_en))
    for no,fa,en,days,season in JALALI_MONTHS:
        rows.append(rec("jalali-month-%02d"%no,"jalali-month","any",
            "Jalali month %d (%s): how many days, which season?" % (no,en),
            "ماه %s چند روز است و کدام فصل؟" % fa,
            "%s (%s): %d days, %s" % (fa,en,days,season),
            "Hut has 30 days in leap years." if no==12 else
            "Jalali dates written zero-padded yyyy/mm/dd so text sorts.",
            "jalali-dates","insert_formula",
            "src/OMNIX.Core/Agent/Database/JalaliCalendar.cs#"+en,
            month=no,days=days))
    for ext,host,desc_en,desc_fa,macro in FILE_FORMATS:
        rows.append(rec("file-format-"+ext[1:],"file-format",host,
            "What is a %s file and is it safe to open?" % ext,
            "فایل %s چیست و باز کردنش امن است؟" % ext,
            "%s — %s" % (desc_en,desc_fa),
            ("May contain macros: never enable macros from untrusted "
             "senders; OMNIX does not run VBA." if macro else
             "No macros in this format; still verify sender for data files."),
            "backup-recovery","read_document",MS["any"],extension=ext))
    tools_src = open(os.path.join(ROOT,"src/OMNIX.Core/Tools/Tools.cs"),
                     encoding="utf-8").read()
    tool_names = re.findall(r'public const string \w+ = "([a-z_]+)";',tools_src)
    assert len(tool_names) == 31 and set(tool_names) == TOOL_WHITELIST, tool_names
    for name in tool_names:
        rows.append(rec("omnix-tool-"+name.replace("_","-"),"omnix-tool","any",
            "When should the OMNIX agent call %s?" % name,
            "عامل OMNIX چه وقت %s را صدا بزند؟" % name,
            TOOL_DESCRIPTIONS[name],
            "Whitelisted tool; writes stay governed by Ask/Plan/Edit mode "
            "and read-back verification.",
            "excel-database",name,
            "src/OMNIX.Core/Tools/Tools.cs#"+name))

    assert len(rows) == 1852, len(rows)
    # No silent drops: every input record id must survive the
    # rewrite (kept, regenerated, catalogue or collector). New
    # registry entries (page.setup, the 324th capability) may add
    # ids; losing one fails here instead of shrinking the corpus.
    ids = [r["id"] for r in rows + catalogue + collector]
    assert input_ids <= set(ids), sorted(input_ids - set(ids))[:5]
    assert len(set(ids)) == len(ids), "duplicate corpus ids"
    for r in rows:
        assert r.get("source") and r.get("prompt_en") and r.get("prompt_fa"), r["id"]
        assert r.get("answer"), r["id"]
        assert r["expected_skill"] in skill_ids, r["id"]
        assert r["expected_tool"] in TOOL_WHITELIST, r["id"]
    # Base rows first (1-1852), then catalogue, then collector rows,
    # order preserved.
    return rows + catalogue + collector

def main():
    assert len(SKILLS) == 160 and len({s[0] for s in SKILLS}) == 160
    skill_ids = {s[0] for s in SKILLS} | {c[0] for c in CORE_SKILLS}
    assert len(skill_ids) == 165
    # Build (and validate) the corpus before writing anything, so a
    # failed assert leaves the tree untouched instead of dirtying
    # 160 SKILL.md files and then crashing.
    rows = build_corpus(skill_ids)
    for spec in SKILLS:
        d = os.path.join(ROOT,"skills",spec[0]); os.makedirs(d,exist_ok=True)
        with open(os.path.join(d,"SKILL.md"),"w",encoding="utf-8") as f:
            f.write(render_skill(spec))
    out = os.path.join(ROOT,"knowledge/excel-training-corpus.jsonl")
    with open(out,"w",encoding="utf-8") as f:
        for r in rows:
            f.write(json.dumps(r,ensure_ascii=False,sort_keys=True)+"\n")
    print("skills",len(skill_ids),"corpus",len(rows),
          dict(Counter(r["kind"] for r in rows)))

if __name__ == "__main__":
    main()
