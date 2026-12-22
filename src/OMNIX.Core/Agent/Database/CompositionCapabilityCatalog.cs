using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Logging;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Measurable compositional operations: every entity primitive x every
    /// workflow template. Each operation compiles, through the same
    /// deterministic DatabaseSpecParser + DatabaseCompiler used by
    /// build_database, to a real staged plan (preview/confirm/live build/
    /// verify). This is counted separately from the 323 native Office
    /// capabilities; no descriptor exists without a compilable plan.
    ///
    /// Triple wave (v0.2): 30 -> 105 distinct workflows (75 domain
    /// workflows added: school/clinic/pharmacy, wholesale/retail/
    /// warehouse, lending/banking/budget, citizen/licensing/court,
    /// farm/transport, hotel/restaurant/property, recruitment/project
    /// and more), so 133 entity primitives x 105 workflows = 13,965
    /// operations, 3.5x the previous 3,990. Every workflow has a unique
    /// companion set, a purpose and a workflow postcondition.
    ///
    /// Canonical dedupe: the parser auto-adds core companions
    /// (customer/supplier/product/payment) on top of the composed
    /// digits, so two operation ids can build the same entity set
    /// (e.g. customer.register_with_payment and payment.register).
    /// EffectiveCompose is the entity set the parser will actually
    /// build, CanonicalKey is that set sorted, and exactly one
    /// operation per CanonicalKey is the canonical representative;
    /// the rest name it in CanonicalOperationId. The canonical count
    /// is reported beside the operation count everywhere, never
    /// hidden. Operations whose effective set cannot fit the parser's
    /// 8-entity cap (payment companion included) are excluded from
    /// All() and counted in InfeasibleCount instead of being counted
    /// as capabilities that cannot build.
    /// </summary>
    public static class CompositionCapabilityCatalog
    {
        public sealed class WorkflowDefinition
        {
            public string Id;
            public string Purpose;
            public string Postcondition;
            public string[] Companions;
        }

        public sealed class Operation
        {
            public string Id;
            public string PrimitiveId;
            public string Workflow;
            public string[] Compose;
            /// <summary>Compose plus parser auto-companions: the exact
            /// entity set Compile() will build.</summary>
            public string[] EffectiveCompose;
            /// <summary>EffectiveCompose sorted, "+"-joined: the
            /// canonical identity of the built workbook.</summary>
            public string CanonicalKey;
            /// <summary>First operation id (deterministic order) with
            /// this CanonicalKey; equals Id for the representative.</summary>
            public string CanonicalOperationId;
            public bool IsCanonicalRepresentative;
            public string Purpose;
            /// <summary>Verifiable postconditions: main entity first,
            /// one entity:&lt;id&gt; per effective entity, the workflow
            /// postcondition, and a non-empty staged plan. Compile()
            /// checks the entity postconditions against the parsed
            /// spec before returning a plan.</summary>
            public string[] Postconditions;
        }

        private static WorkflowDefinition W(string id, string purpose,
            string postcondition, params string[] companions)
        {
            return new WorkflowDefinition
            {
                Id = id, Purpose = purpose, Postcondition = postcondition,
                Companions = companions ?? new string[0]
            };
        }

        // Workflow -> companion digits added beside the main primitive.
        // Companion sets are unique across all 105 workflows (tested).
        public static readonly WorkflowDefinition[] WorkflowDefinitions =
        {
            W("register", "Single-register database for the main entity", "main register stands alone with its own totals"),
            W("register_with_payment", "Main register with money in and out tracking", "amounts reconcile in the payment register", "payment"),
            W("register_with_customer", "Main register linked to a customer register", "rows can name a known customer", "customer"),
            W("register_with_supplier", "Main register linked to a supplier register", "rows can name a known supplier", "supplier"),
            W("register_with_employee", "Main register linked to an employee register", "rows can name a responsible employee", "employee"),
            W("register_with_expense", "Main register with cost tracking", "related costs are recorded as expenses", "expense"),
            W("register_with_document", "Main register with supporting documents", "supporting documents are registered beside the main rows", "document"),
            W("register_with_approval", "Main register with sign-off tracking", "approvals are recorded before rows are treated as final", "approval"),
            W("register_with_appointment", "Main register with scheduled appointments", "appointments are scheduled beside the main rows", "appointment"),
            W("register_with_order", "Main register with customer orders", "orders are tracked beside the main rows", "order"),
            W("register_with_delivery", "Main register with deliveries", "deliveries are tracked beside the main rows", "delivery"),
            W("register_with_inventory", "Main register with stock levels", "stock levels are tracked beside the main rows", "inventory"),
            W("register_with_product", "Main register with a product catalogue", "rows can name a catalogued product", "product"),
            W("register_with_vehicle", "Main register with a vehicle register", "rows can name a known vehicle", "vehicle"),
            W("register_with_course", "Main register with training courses", "courses are registered beside the main rows", "course"),
            W("register_with_attendance", "Main register with daily attendance", "attendance is recorded beside the main rows", "attendance"),
            W("sales_workflow", "Sell to customers and track what is still owed", "sale totals reconcile against payments", "customer", "sale", "payment"),
            W("purchase_workflow", "Buy from suppliers and track what is still owed", "purchase totals reconcile against payments", "supplier", "purchase", "payment"),
            W("service_workflow", "Service jobs for customers with payment tracking", "service charges reconcile against payments", "customer", "service_job", "payment"),
            W("rental_workflow", "Rentals to customers with payment tracking", "rent due reconciles against payments", "customer", "rental", "payment"),
            W("booking_workflow", "Appointments booked for customers with payment tracking", "booked appointments reconcile against payments", "customer", "appointment", "payment"),
            W("stock_workflow", "Products, stock, purchases and sales in one stock book", "stock derives from purchases minus sales", "product", "inventory", "purchase", "sale"),
            W("staff_workflow", "Employees, attendance and staff expenses", "staff costs are separated from other expenses", "employee", "attendance", "expense"),
            W("gov_workflow", "Government staff, correspondence and archive files", "correspondence is archived with its file reference", "gov_employee", "correspondence", "archive_file"),
            W("money_workflow", "Customers, payments, expenses and the cash book", "cash book reconciles payments minus expenses", "customer", "payment", "expense", "cash_book"),
            W("asset_workflow", "Asset register with documents and approvals", "assets carry document and approval references", "asset_register", "document", "approval"),
            W("project_workflow", "Project team, approvals, expenses and payments", "project spend reconciles expenses against payments", "employee", "approval", "expense", "payment"),
            W("full_business", "Whole small business in one workbook", "sales, purchases, payments and expenses reconcile together", "customer", "supplier", "product", "sale", "purchase", "payment", "expense"),
            W("full_office", "Office staff, attendance, documents and payments", "office payments reconcile beside attendance and documents", "employee", "attendance", "document", "payment"),
            W("full_register", "Customer register with documents, approvals and payments", "customer rows carry document, approval and payment history", "customer", "document", "approval", "payment"),
            W("school_workflow", "School register: students, teachers, classes and attendance", "attendance is recorded per student and class", "student", "teacher", "class_group", "attendance"),
            W("exam_workflow", "Exams, grades and certificates for students", "grades lead to a certificate record", "student", "exam", "grade", "certificate"),
            W("library_workflow", "Library books on loan to customers", "loans and any fees reconcile against payments", "library_book", "book_loan", "customer", "payment"),
            W("course_center_workflow", "Course centre: courses, teachers and course fees", "course fees reconcile against payments", "course", "teacher", "customer", "payment"),
            W("clinic_workflow", "Clinic: patient records, doctors and visit fees", "visit fees reconcile against payments", "patient_record", "doctor", "customer", "payment"),
            W("pharmacy_workflow", "Pharmacy: medicines bought from suppliers", "medicine purchases reconcile against payments", "medicine", "supplier", "purchase", "payment"),
            W("lab_workflow", "Laboratory: patient tests ordered by doctors", "test fees reconcile against payments", "patient_record", "lab_test", "doctor", "payment"),
            W("vaccination_workflow", "Vaccination rounds with nurses and patient records", "vaccinations are recorded per patient", "patient_record", "vaccination", "nurse", "payment"),
            W("hospital_ward_workflow", "Hospital ward: beds, nurses, doctors and patients", "bed occupancy is tracked per patient", "ward_bed", "nurse", "doctor", "patient_record"),
            W("homework_workflow", "Homework set by teachers and graded per student", "homework grades are recorded per student", "student", "teacher", "homework", "grade"),
            W("wholesale_workflow", "Wholesale: buy from suppliers and sell on", "wholesale margin is visible from purchases versus sales", "supplier", "purchase", "sale", "payment"),
            W("retail_workflow", "Retail shop: products, stock, sales and payments", "retail stock falls as sales are recorded", "product", "inventory", "sale", "payment"),
            W("warehouse_workflow", "Warehouse stock movements by product", "every stock movement names its product", "warehouse", "stock_movement", "product", "inventory"),
            W("returns_workflow", "Customer returns against products and refunds", "refunds reconcile against payments", "return_item", "product", "customer", "payment"),
            W("warranty_workflow", "Product warranties for customers", "warranty claims name the product and customer", "warranty", "product", "customer", "payment"),
            W("shipment_workflow", "Shipments delivered to customers", "delivered shipments reconcile against payments", "shipment", "delivery", "customer", "payment"),
            W("price_control_workflow", "Price lists checked against market prices", "listed prices can be compared with market prices", "price_list", "product", "market_price", "supplier"),
            W("invoice_workflow", "Invoices issued to customers for sales", "invoice totals reconcile against payments", "invoice", "customer", "sale", "payment"),
            W("receipt_workflow", "Receipts issued for customer payments", "every receipt matches a payment and the cash book", "receipt", "customer", "payment", "cash_book"),
            W("supplier_credit_workflow", "Supplier credit: purchases, payments and related expenses", "supplier balances reconcile purchases against payments", "supplier", "purchase", "payment", "expense"),
            W("customer_credit_workflow", "Customer credit sales repaid as loans", "credit sales reconcile against loan repayments", "customer", "loan", "sale", "payment"),
            W("stock_audit_workflow", "Stock audit: inventory, movements and warehouse issues", "audited stock reconciles movements against issues", "inventory", "product", "stock_movement", "warehouse_issue"),
            W("lending_workflow", "Loans repaid in installments by customers", "installments reconcile against the loan balance", "loan", "installment", "customer", "payment"),
            W("banking_workflow", "Bank accounts, transfers, cheques and the cash book", "bank movements reconcile against the cash book", "bank_account", "cash_transfer", "cheque", "cash_book"),
            W("budget_workflow", "Budget lines against allotments, expenses and approvals", "spending stays visible against its allotment", "budget_line", "budget_allotment", "expense", "approval"),
            W("tax_workflow", "Tax records with documents and payments", "tax due reconciles against payments", "tax_record", "document", "customer", "payment"),
            W("payroll_workflow", "Payroll: employees, attendance, salary payments and expenses", "salary payments are separated from other staff expenses", "employee", "salary_payment", "attendance", "expense"),
            W("gov_payroll_workflow", "Government payroll with leave and attendance", "payroll rows name a government employee", "gov_employee", "gov_payroll", "leave", "attendance"),
            W("donation_workflow", "Donations and grants spent through expenses", "donated funds reconcile against expenses and cash", "donation", "grant", "expense", "cash_book"),
            W("installment_sales_workflow", "Installment sales to customers", "installments reconcile against the sale balance", "installment", "sale", "customer", "payment"),
            W("cash_control_workflow", "Cash control: cash book, payments, expenses and approvals", "cash movements carry an approval reference", "cash_book", "payment", "expense", "approval"),
            W("cheque_workflow", "Cheques drawn on bank accounts for customers", "cheques reconcile against payments", "cheque", "bank_account", "customer", "payment"),
            W("citizen_services_workflow", "Citizen services: identity cards, petitions and approvals", "petitions carry an approval decision", "citizen", "identity_card", "petition", "approval"),
            W("licensing_workflow", "Licences and permits issued to citizens", "issued licences carry an approval decision", "license", "permit", "citizen", "approval"),
            W("complaint_workflow", "Citizen complaints handled by departments", "complaints carry a department and approval outcome", "complaint", "citizen", "department", "approval"),
            W("court_workflow", "Court cases for citizens with archive files", "cases are archived with their file reference", "court_case", "citizen", "archive_file"),
            W("land_workflow", "Land records for citizens with approvals", "land transfers carry an approval decision", "land_record", "citizen", "approval"),
            W("vehicle_registry_workflow", "Vehicle registration with owner and licence", "registered vehicles name owner and licence", "vehicle_registration", "vehicle", "citizen", "license"),
            W("passport_workflow", "Passport records for citizens with approvals", "passport issues carry an approval decision", "passport_record", "citizen", "approval"),
            W("public_project_workflow", "Public projects: allotments, procurement and approvals", "project procurement stays within its allotment", "public_project", "budget_allotment", "procurement", "approval"),
            W("procurement_workflow", "Procurement bought from suppliers", "procurement purchases reconcile against payments", "procurement", "supplier", "purchase", "payment"),
            W("archive_workflow", "Archive files, correspondence and approvals", "correspondence is archived with an approval reference", "archive_file", "correspondence", "approval"),
            W("farm_workflow", "Farm crops with staff and running expenses", "farm costs are recorded per crop", "farm", "crop", "expense", "employee"),
            W("livestock_workflow", "Livestock health with suppliers and expenses", "animal health costs are recorded per herd", "livestock", "animal_health", "expense", "supplier"),
            W("harvest_workflow", "Harvest sold from the farm", "harvest sales reconcile against payments", "harvest", "crop", "sale"),
            W("irrigation_workflow", "Irrigation of farm crops and its costs", "irrigation costs are recorded per crop", "irrigation", "farm", "crop", "expense"),
            W("cooperative_workflow", "Cooperative purchases from suppliers", "cooperative purchases reconcile against payments", "cooperative", "supplier", "purchase", "payment"),
            W("transport_workflow", "Transport: drivers, vehicles, trips and fuel", "fuel use is recorded per trip and vehicle", "driver", "vehicle", "trip", "fuel_log"),
            W("cargo_workflow", "Cargo delivered by drivers to customers", "delivered cargo reconciles against payments", "cargo", "driver", "delivery", "customer"),
            W("ticket_workflow", "Tickets sold to passengers by route", "ticket sales reconcile against payments", "ticket", "passenger", "route", "payment"),
            W("garage_workflow", "Garage jobs with spare parts for customers", "job charges reconcile against payments", "garage_job", "spare_part", "customer", "payment"),
            W("maintenance_workflow", "Vehicle maintenance with spare parts and costs", "maintenance costs are recorded per vehicle", "maintenance", "vehicle", "spare_part", "expense"),
            W("hotel_workflow", "Hotel rooms booked by guests", "room bookings reconcile against payments", "hotel_room", "hotel_booking", "customer", "payment"),
            W("restaurant_workflow", "Restaurant tables, menu items and customer bills", "bills reconcile against payments", "restaurant_table", "menu_item", "customer", "payment"),
            W("salon_workflow", "Salon bookings with staff and payments", "booking charges reconcile against payments", "salon_booking", "customer", "employee", "payment"),
            W("tailor_workflow", "Tailor orders for customers", "order charges reconcile against payments and expenses", "tailor_order", "customer", "payment", "expense"),
            W("printing_workflow", "Printing jobs for customers", "job charges reconcile against payments and expenses", "printing_job", "customer", "payment", "expense"),
            W("wedding_workflow", "Wedding hall bookings for customers", "booking charges reconcile against payments and expenses", "wedding_booking", "customer", "payment", "expense"),
            W("rental_property_workflow", "Property rooms rented to customers", "rent due reconciles against payments", "property_room", "rental", "customer", "payment"),
            W("tenant_workflow", "Tenant contracts for apartments", "rent due reconciles against payments", "tenant_contract", "apartment", "customer", "payment"),
            W("utility_workflow", "Utility bills for buildings", "utility bills reconcile against payments", "utility_bill", "building", "expense", "payment"),
            W("property_sales_workflow", "Property sales to customers", "sale price reconciles against payments", "property_sale", "building", "customer", "payment"),
            W("mortgage_workflow", "Mortgages against property sales", "mortgage balance reconciles against payments", "mortgage", "property_sale", "customer", "payment"),
            W("cleaning_workflow", "Cleaning jobs in buildings by staff", "cleaning costs are recorded per building", "cleaning_job", "building", "employee", "expense"),
            W("recruitment_workflow", "Recruitment into department positions", "hires land in a named position and department", "recruitment", "job_position", "department", "employee"),
            W("training_workflow", "Staff training with attendance and certificates", "training completion leads to a certificate record", "training", "employee", "attendance", "certificate"),
            W("performance_workflow", "Performance reviews by department with approvals", "reviews carry a department and approval outcome", "performance_review", "employee", "department", "approval"),
            W("meeting_workflow", "Department meetings with staff and follow-up tasks", "meetings produce tracked follow-up tasks", "meeting", "employee", "department", "task_item"),
            W("task_workflow", "Project tasks owned by employees with approvals", "tasks carry an owner and approval outcome", "task_item", "employee", "project", "approval"),
            W("project_delivery_workflow", "Project delivery: milestones, team and expenses", "milestone progress is visible against project expenses", "project", "project_milestone", "employee", "expense"),
            W("visitor_workflow", "Visitors received by departments under security shifts", "visits name the receiving department", "visitor", "department", "employee", "security_shift"),
            W("office_supply_workflow", "Office supplies bought for departments", "supply purchases reconcile against payments", "office_supply", "department", "purchase", "supplier"),
            W("asset_audit_workflow", "Asset audit by department with approvals", "audited assets carry an approval outcome", "asset_register", "approval", "department"),
            W("travel_workflow", "Staff travel expenses with approvals", "travel claims carry an approval decision", "travel_expense", "employee", "approval", "expense"),
            W("leave_workflow", "Employee leave with attendance and approvals", "leave days reconcile against attendance", "leave", "employee", "attendance", "approval"),
        };

        private static void Record(string severity, string category, string operation,
            string status, string host, string office, string detail)
        {
            BugMonitor.RecordStructured(severity, category, operation, status,
                category + "/" + operation + " " + status, detail, 0, null,
                host, office, null, true);
        }

        public static int WorkflowCount
        { get { return WorkflowDefinitions.Length; } }

        private static readonly List<Operation> CachedOperations = BuildAll();
        private static readonly Dictionary<string, Operation> OperationsById =
            CachedOperations.ToDictionary(o => o.Id,
                StringComparer.OrdinalIgnoreCase);

        /// <summary>Operations excluded because their effective entity
        /// set cannot fit the parser cap. Zero for the shipped
        /// catalogue; reported so a future workflow edit that breaks
        /// feasibility shrinks the count visibly instead of silently
        /// counting an operation that cannot build.</summary>
        public static int InfeasibleCount { get; private set; }

        private static List<Operation> BuildAll()
        {
            var ops = new List<Operation>();
            var canonicalFirst = new Dictionary<string, string>(
                StringComparer.Ordinal);
            int infeasible = 0;
            foreach (var primitive in CompositionPrimitives.All.Where(p => p.IsEntity))
                foreach (var workflow in WorkflowDefinitions)
                {
                    var compose = new List<string> { primitive.Id };
                    foreach (string companion in workflow.Companions)
                        if (!compose.Contains(companion)) compose.Add(companion);
                    // Mirror DatabaseSpecParser completion exactly:
                    // core companions are added while there is room
                    // under MaxEntities; a payment companion that
                    // cannot fit is a spec error there, so the
                    // operation is infeasible here.
                    var effective = new List<string>(compose);
                    bool feasible = effective.Count <= DatabaseSpecParser.MaxEntities;
                    foreach (string companion in
                        CompositionPrimitives.CompanionIds(compose, full: false))
                    {
                        if (effective.Contains(companion)) continue;
                        if (effective.Count < DatabaseSpecParser.MaxEntities)
                            effective.Add(companion);
                        else if (companion == "payment") feasible = false;
                    }
                    if (!feasible) { infeasible++; continue; }
                    string canonicalKey = string.Join("+",
                        effective.OrderBy(x => x, StringComparer.Ordinal).ToArray());
                    string id = primitive.Id + "." + workflow.Id;
                    string canonicalId;
                    bool representative =
                        !canonicalFirst.TryGetValue(canonicalKey, out canonicalId);
                    if (representative)
                    {
                        canonicalId = id;
                        canonicalFirst[canonicalKey] = id;
                    }
                    var postconditions = new List<string>
                    {
                        "main:" + primitive.Id + " is the first entity",
                        "workflow: " + workflow.Postcondition,
                        "plan: staged plan is non-empty"
                    };
                    foreach (string entity in effective)
                        postconditions.Add("entity:" + entity + " sheet is built");
                    ops.Add(new Operation
                    {
                        Id = id,
                        PrimitiveId = primitive.Id,
                        Workflow = workflow.Id,
                        Compose = compose.ToArray(),
                        EffectiveCompose = effective.ToArray(),
                        CanonicalKey = canonicalKey,
                        CanonicalOperationId = canonicalId,
                        IsCanonicalRepresentative = representative,
                        Purpose = workflow.Purpose,
                        Postconditions = postconditions.ToArray()
                    });
                }
            InfeasibleCount = infeasible;
            return ops;
        }

        public static List<Operation> All()
        {
            return new List<Operation>(CachedOperations);
        }

        public static int Count { get { return CachedOperations.Count; } }

        /// <summary>Distinct canonical workbooks (effective entity
        /// sets) behind the operation ids.</summary>
        public static int CanonicalCount
        {
            get
            {
                return CachedOperations.Count(
                    o => o.IsCanonicalRepresentative);
            }
        }

        public static int DuplicateCount
        { get { return Count - CanonicalCount; } }

        public static Operation Find(string id)
        {
            Operation op;
            return OperationsById.TryGetValue((id ?? "").Trim(), out op)
                ? op : null;
        }

        public static string Search(string query, int offset)
        {
            query = (query ?? "").Trim();
            var all = CachedOperations;
            var matches = all.Where(o => query.Length == 0 ||
                o.Id.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            offset = Math.Max(0, offset);
            var page = matches.Skip(offset).Take(50).ToList();
            Record("info", "capability", "composition_catalog_search",
                "shown", "Excel", "16.0",
                "queryLength=" + query.Length + ";matches=" + matches.Count +
                ";total=" + all.Count + ";canonical=" + CanonicalCount +
                ";workflows=" + WorkflowCount + ";offset=" + offset);
            return "compositionalOperations=" + all.Count +
                   "; canonicalOperations=" + CanonicalCount +
                   "; workflows=" + WorkflowCount +
                   "; matches=" + matches.Count +
                   "; offset=" + offset + "\n" +
                   string.Join("\n", page.Select(o => o.Id +
                       " | compose=" + string.Join(",", o.Compose) +
                       " | effective=" + string.Join(",", o.EffectiveCompose) +
                       " | canonical=" + o.CanonicalKey +
                       (o.IsCanonicalRepresentative
                           ? "" : " | duplicateOf=" + o.CanonicalOperationId) +
                       " | purpose=" + o.Purpose)) +
                   "\nnextOffset=" + (offset + page.Count < matches.Count
                       ? (offset + page.Count).ToString() : "none");
        }

        /// <summary>Compile one operation to its deterministic staged plan.
        /// Throws with the exact spec errors when it cannot build, and
        /// verifies the operation postconditions (main entity first,
        /// exact effective entity set) against the parsed spec.</summary>
        public static CompiledDatabasePlan Compile(string operationId, bool persian = true)
        {
            var op = Find(operationId);
            if (op == null)
            {
                Record("warning", "capability", "composition_compile",
                    "unknown_operation", "Excel", "16.0", "operation=" + (operationId ?? ""));
                throw new ArgumentException("Unknown compositional operation: " + operationId);
            }
            var started = DateTime.UtcNow;
            var specJson = CompositionPrimitives.ComposeSpecJson(
                (persian ? "دیتابیس " : "Database ") + op.PrimitiveId,
                persian ? "fa" : "en", op.Compose);
            List<string> errors;
            var spec = DatabaseSpecParser.Parse(specJson.ToString(), out errors);
            if (spec == null)
            {
                Record("error", "capability", "composition_compile",
                    "spec_error", "Excel", "16.0",
                    "operation=" + op.Id + ";errors=" + string.Join(";", errors ?? new List<string>()));
                MonitorIntelligence.RecordDiagnosis("capability","composition_compile","spec_error",string.Join(";", errors ?? new List<string>()),"Excel","16.0");
                throw new InvalidOperationException(
                    "Compositional operation " + op.Id + " spec errors: " +
                    string.Join("; ", errors ?? new List<string>()));
            }
            // Postcondition check: parsed entities must be exactly the
            // effective set, main primitive first. A parser completion
            // change that reshapes the workbook fails here loudly
            // instead of silently breaking the canonical metadata.
            var built = spec.Entities.Select(e => e.Primitive).ToList();
            bool postconditionsHold = built.Count == op.EffectiveCompose.Length &&
                built.Count > 0 && built[0] == op.PrimitiveId &&
                new HashSet<string>(built).SetEquals(op.EffectiveCompose);
            if (!postconditionsHold)
            {
                Record("error", "capability", "composition_compile",
                    "postcondition_failed", "Excel", "16.0",
                    "operation=" + op.Id + ";effective=" +
                    string.Join(",", op.EffectiveCompose) + ";built=" +
                    string.Join(",", built));
                throw new InvalidOperationException(
                    "Compositional operation " + op.Id +
                    " postcondition failed: effective=" +
                    string.Join(",", op.EffectiveCompose) + " built=" +
                    string.Join(",", built));
            }
            var plan = DatabaseCompiler.Compile(spec);
            if (plan.Stages.Count == 0)
                throw new InvalidOperationException(
                    "Compositional operation " + op.Id +
                    " postcondition failed: empty staged plan");
            long ms = (long)(DateTime.UtcNow - started).TotalMilliseconds;
            Record("info", "capability", "composition_compile",
                "success", "Excel", "16.0",
                "operation=" + op.Id + ";canonical=" + op.CanonicalKey +
                ";entities=" + spec.Entities.Count +
                ";stages=" + plan.Stages.Count + ";durationMs=" + ms);
            return plan;
        }
    }
}
