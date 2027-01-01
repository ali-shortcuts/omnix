using System.Collections.Generic;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Seed recipes generated from knowledge/template-catalogue.jsonl
    /// (1,459 catalogued Excel database types) by
    /// build/generate-catalogue-recipes.py: one recipe per category,
    /// most common sheet/column structure, structure only (sanitized
    /// ASCII keys + inferred types; no labels or values). Regenerate,
    /// do not hand-edit.
    /// </summary>
    internal static class CatalogueRecipes
    {
        public static readonly string[] Kinds =
        {
            "accounting", "afghanistan_occupations", "assets_procurement", "attendance_payroll",
            "auto_parts", "bakery", "bank_reconciliation", "beekeeping",
            "budget", "cashbook", "clinic", "clothing",
            "construction_costing", "correspondence", "crm_sales", "debt",
            "ecommerce", "electronics", "event_wedding", "farming",
            "fuel_station", "gold_shop", "government_registers", "grocery",
            "gym", "hospital", "hotel", "household_habit_fitness_travel",
            "hr_recruitment", "insurance", "inventory", "investment",
            "invoicing", "it_assets_helpdesk", "lab", "laundry",
            "library", "livestock", "loans", "maintenance",
            "manufacturing_quality", "mobile_shop", "persian_afghan", "personal_finance",
            "pharmacy", "pos", "poultry", "printing",
            "project_budget", "project_management", "rent_real_estate", "restaurant",
            "salon", "savings", "shop", "tailoring",
            "tax", "transport", "university_exams", "veterinary",
            "warehouse", "wholesale", "workshop", "zakat",
        };

        public static List<BuildRecipe> Seeds()
        {
            var seeds = new List<BuildRecipe>();
            seeds.Add(Recipe("accounting", "en",
                E("chart_of_accounts", F("account_code", "number"), F("account_name", "number"), F("type", "choice"), F("normal_balance", "money"), F("category", "choice")),
                E("journal", F("date", "date"), F("entry_no", "id"), F("account_code", "number"), F("debit", "money"), F("credit", "money"), F("memo", "text")),
                E("trial_balance", F("account_code", "number"), F("total_debits", "money"), F("total_credits", "money"), F("balance", "money"))));
            seeds.Add(Recipe("afghanistan_occupations", "en",
                E("occupations", F("code", "id"), F("title_en", "text"), F("title_fa", "text"), F("level", "choice"), F("parent_code", "money"), F("skill_level", "choice"), F("major_group", "text")),
                E("employment_counts", F("code", "id"), F("year", "number"), F("sex", "text"), F("employment_count", "number"), F("source", "text")),
                E("skills", F("code", "id"), F("skill_level", "choice"), F("skill_label", "text"))));
            seeds.Add(Recipe("assets_procurement", "en",
                E("register", F("ref_no", "id"), F("date", "date"), F("department", "text"), F("suppliervendor", "text"), F("description", "text"), F("qty", "number"), F("unit_price", "money"), F("amount", "money"), F("budget_code", "money"), F("approver", "text"), F("status", "choice"), F("delivery_date", "date")),
                E("summary", F("statusdepartment", "choice"), F("count", "number"), F("total_amount", "money"))));
            seeds.Add(Recipe("attendance_payroll", "en",
                E("attendance", F("id", "id"), F("name", "text"), F("departmentclass", "text"), F("day_131_palh_codes", "number"), F("present", "text"), F("absent", "text"), F("leave", "text"), F("late", "text"), F("attendance", "text")),
                E("summary", F("month", "number"), F("working_days", "number"), F("total_present", "money"), F("average_attendance", "number"))));
            seeds.Add(Recipe("auto_parts", "en",
                E("parts", F("part_no", "id"), F("description", "text"), F("brand", "text"), F("part_type", "choice"), F("category", "choice"), F("bin_location", "text"), F("cost", "money"), F("retail_price", "money"), F("trade_price", "money"), F("wholesale_price", "money"), F("core_charge", "text"), F("min_stock", "number")),
                E("fitment", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("sales", F("date", "date"), F("ref_no", "id"), F("customer", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_price", "money"), F("discount", "money"), F("total", "money"), F("payment_method", "money"), F("status", "choice")),
                E("purchases", F("date", "date"), F("ref_no", "id"), F("supplier", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_cost", "money"), F("total", "money"), F("due_date", "date"), F("status", "choice")),
                E("core_returns", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("dashboard", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("oem_cross_reference_list", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("bakery", "en",
                E("ingredients", F("item", "text"), F("category", "choice"), F("unit", "choice"), F("unit_cost", "money"), F("par_level", "choice"), F("opening_stock", "number"), F("supplier", "text"), F("expiry_date", "date")),
                E("production", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("sales", F("date", "date"), F("ref_no", "id"), F("customer", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_price", "money"), F("discount", "money"), F("total", "money"), F("payment_method", "money"), F("status", "choice")),
                E("waste", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("orders", F("date", "date"), F("ref_no", "id"), F("customer", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_price", "money"), F("discount", "money"), F("total", "money"), F("payment_method", "money"), F("status", "choice")),
                E("dashboard", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("counter_sales_closing", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("bank_reconciliation", "en",
                E("bank_statement", F("date", "date"), F("reference", "text"), F("description", "text"), F("amount", "money"), F("in_cash_book", "text")),
                E("cash_book", F("date", "date"), F("reference", "text"), F("amount", "money"), F("cleared", "text"), F("item_status", "choice")),
                E("reconciliation", F("bank_balance", "money"), F("deposits_in_transit", "money"), F("outstanding_checks", "text"), F("adjusted_bank", "text"), F("adjusted_book", "text"), F("difference", "text"))));
            seeds.Add(Recipe("beekeeping", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("hives", F("hive_id", "id"), F("apiary", "text"), F("hive_type", "choice"), F("queen_year", "number"), F("setup_date", "date"), F("status", "choice")),
                E("inspections", F("date", "date"), F("hive_id", "id"), F("queen_seen", "text"), F("eggs_seen", "text"), F("brood_frames", "text"), F("stores_frames", "text"), F("temper", "text"), F("mites_counted", "number"), F("bees_sampled", "text"), F("treatment_feed", "money"), F("notes", "text")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("budget", "en",
                E("budget", F("category", "choice"), F("month", "number"), F("budget", "money"), F("actual", "text"), F("variance", "text"), F("variance_pct", "text")),
                E("dashboard", F("metric", "text"), F("budget", "money"), F("actual", "text"), F("remaining", "formula"))));
            seeds.Add(Recipe("cashbook", "en",
                E("cash_book", F("date", "date"), F("reference", "text"), F("description", "text"), F("category", "choice"), F("cash_in", "text"), F("cash_out", "text"), F("balance", "money")),
                E("monthly_summary", F("month", "number"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"))));
            seeds.Add(Recipe("clinic", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("patients", F("patient_id", "id"), F("name", "text"), F("phone", "phone"), F("age", "number"), F("sex", "text"), F("blood_group", "text"), F("address", "text"), F("registered_date", "date")),
                E("visits", F("visit_id", "id"), F("date", "date"), F("patient_id", "id"), F("doctor", "text"), F("complaint", "text"), F("diagnosis", "text"), F("fee", "money"), F("paid", "text"), F("balance", "money")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("clothing", "en",
                E("styles", F("style_code", "id"), F("style_name", "text"), F("category", "choice"), F("season", "text"), F("vendor", "text"), F("sku", "text"), F("colour", "text"), F("size", "number"), F("cost", "money"), F("price", "money"), F("opening_stock", "number"), F("reorder_point", "text")),
                E("skus_variants", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("movements", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("sell_through", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("low_stock", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("dashboard", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("broken_size_report", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("construction_costing", "en",
                E("boq", F("item_no", "id"), F("description", "text"), F("unit", "choice"), F("quantity", "number"), F("rate", "money"), F("amount", "money")),
                E("cost_summary", F("section", "text"), F("budget", "money"), F("committed", "text"), F("actual", "text"), F("cost_to_complete", "money"), F("projected_final", "text"), F("variance", "text"))));
            seeds.Add(Recipe("correspondence", "en",
                E("incoming", F("reg_no", "id"), F("date_received", "date"), F("sender", "text"), F("sender_ref_no", "id"), F("subject", "text"), F("type", "choice"), F("assignee", "text"), F("deadline", "date"), F("status", "choice"), F("file_index", "text")),
                E("outgoing", F("reg_no", "id"), F("date_sent", "date"), F("addressee", "text"), F("subject", "text"), F("signatory", "text"), F("in_reply_to_incoming_no", "id"), F("delivery_method", "choice"), F("status", "choice"))));
            seeds.Add(Recipe("crm_sales", "en",
                E("deals", F("deal_id", "id"), F("company", "text"), F("contact", "text"), F("owner", "text"), F("lead_source", "text"), F("stage", "number"), F("value", "money"), F("probability", "text"), F("weighted_value", "money"), F("expected_close", "text"), F("next_step", "text"), F("next_step_date", "date")),
                E("contacts", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("activities", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("follow_ups", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("lists_stages", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("dashboard", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("activity_and_call_log", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("debt", "en",
                E("debts", F("debt", "text"), F("balance", "money"), F("apr", "text"), F("minimum_payment", "money"), F("snowball_rank", "text"), F("avalanche_rank", "text")),
                E("payoff_schedule", F("month", "number"), F("debt", "text"), F("payment", "money"), F("interest", "money"), F("principal", "text"), F("ending_balance", "money"))));
            seeds.Add(Recipe("ecommerce", "en",
                E("products", F("sku", "text"), F("product", "text"), F("variant", "text"), F("channel_sku", "text"), F("cost", "money"), F("price", "money"), F("opening_stock", "number"), F("reserved", "text"), F("reorder_point", "text"), F("status", "choice")),
                E("orders", F("date", "date"), F("ref_no", "id"), F("customer", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_price", "money"), F("discount", "money"), F("total", "money"), F("payment_method", "money"), F("status", "choice")),
                E("order_items", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("movements", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("returns", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("channels", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("dashboard", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("sku_reorder_planner", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("electronics", "en",
                E("products", F("sku", "text"), F("name", "text"), F("category", "choice"), F("brand", "text"), F("serial_tracked", "id"), F("cost", "money"), F("price", "money"), F("warranty_months", "number"), F("opening_stock", "number"), F("reorder_level", "choice")),
                E("sales_serials", F("date", "date"), F("ref_no", "id"), F("customer", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_price", "money"), F("discount", "money"), F("total", "money"), F("payment_method", "money"), F("status", "choice")),
                E("repairs_warranty", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("purchases", F("date", "date"), F("ref_no", "id"), F("supplier", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_cost", "money"), F("total", "money"), F("due_date", "date"), F("status", "choice")),
                E("dashboard", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("accessory_bundle_pricing", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("event_wedding", "en",
                E("gueststasks", F("nametask", "text"), F("category", "choice"), F("ownervendor", "text"), F("due", "date"), F("status", "choice"), F("rsvp", "text"), F("guests", "text"), F("notes", "text")),
                E("budget", F("item", "text"), F("category", "choice"), F("budget", "money"), F("estimate", "text"), F("paid", "text"), F("balance_due", "date")),
                E("timeline", F("time", "text"), F("activity", "text"), F("responsible", "text"), F("location", "text"))));
            seeds.Add(Recipe("farming", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("fields", F("field_id", "id"), F("field_name", "text"), F("area_acre", "text"), F("soil_type", "choice"), F("irrigation", "text"), F("owner", "text")),
                E("crop_activities", F("date", "date"), F("field_id", "id"), F("crop", "text"), F("season", "text"), F("activity", "text"), F("input_item", "text"), F("qty", "number"), F("cost", "money"), F("labour", "text"), F("yield_kg", "text")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("fuel_station", "en",
                E("setup", F("date", "date"), F("shift", "text"), F("nozzle", "text"), F("fuel_type", "choice"), F("opening_reading", "text"), F("closing_reading", "text"), F("testing_litres", "text"), F("net_litres", "formula"), F("price_per_litre", "money"), F("revenue", "money")),
                E("daily_readings", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("tank_dips", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("daily_cash", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("credit_ledger", F("customer", "text"), F("phone", "phone"), F("opening_balance", "money"), F("credit_sales", "money"), F("payments", "money"), F("balance", "money"), F("credit_limit", "money"), F("status", "choice")),
                E("monthly_summary", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("customer_credit_ledger", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("gold_shop", "en",
                E("inventory", F("sku", "text"), F("piece_type", "choice"), F("metal", "text"), F("karat", "text"), F("gross_weight_g", "number"), F("stone_weight", "number"), F("net_weight_g", "number"), F("making_charge", "text"), F("cost", "money"), F("tag_price", "money"), F("location", "text"), F("status", "choice")),
                E("sales", F("date", "date"), F("ref_no", "id"), F("customer", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_price", "money"), F("discount", "money"), F("total", "money"), F("payment_method", "money"), F("status", "choice")),
                E("scrap_buys", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("layaways", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("metal_prices", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("dashboard", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("buy_back_scrap_calculator", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("government_registers", "en",
                E("register", F("ref_no", "id"), F("date", "date"), F("applicantsubject", "text"), F("category", "choice"), F("department", "text"), F("details", "text"), F("amountfee", "money"), F("status", "choice"), F("due_date", "date"), F("officer", "text"), F("remarks", "number")),
                E("summary", F("categorystatus", "choice"), F("count", "number"), F("total", "money"))));
            seeds.Add(Recipe("grocery", "en",
                E("products", F("sku", "text"), F("barcode", "text"), F("name", "text"), F("category", "choice"), F("supplier", "text"), F("unit", "choice"), F("cost", "money"), F("price", "money"), F("opening_stock", "number"), F("reorder_level", "choice"), F("expiry_date", "date")),
                E("sales", F("date", "date"), F("ref_no", "id"), F("customer", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_price", "money"), F("discount", "money"), F("total", "money"), F("payment_method", "money"), F("status", "choice")),
                E("purchases", F("date", "date"), F("ref_no", "id"), F("supplier", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_cost", "money"), F("total", "money"), F("due_date", "date"), F("status", "choice")),
                E("customers", F("customer", "text"), F("phone", "phone"), F("opening_balance", "money"), F("credit_sales", "money"), F("payments", "money"), F("balance", "money"), F("credit_limit", "money"), F("status", "choice")),
                E("payments", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("dashboard", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("cash_card_credit_closing", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("gym", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("members", F("member_id", "id"), F("name", "text"), F("phone", "phone"), F("email", "text"), F("join_date", "date"), F("plan", "text"), F("status", "choice")),
                E("memberships_payments", F("date", "date"), F("member_id", "id"), F("plan", "text"), F("months", "number"), F("start_date", "date"), F("end_date", "date"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("check_ins", "text")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("hospital", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("wards_beds", F("ward", "text"), F("bed_no", "id"), F("department", "text"), F("status", "choice"), F("oxygen", "text"), F("nurse_in_charge", "text")),
                E("admissions", F("admission_id", "id"), F("patient_id", "id"), F("admit_date", "date"), F("discharge_date", "date"), F("diagnosis", "text"), F("doctor", "text"), F("bed_no", "id"), F("charges", "text"), F("paid", "text"), F("balance", "money")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("hotel", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("rooms", F("room_no", "id"), F("floor", "text"), F("room_type", "choice"), F("bed_type", "choice"), F("max_occupancy", "text"), F("rate_per_night", "money"), F("status", "choice")),
                E("reservations", F("reservation_id", "id"), F("guest_name", "text"), F("phone", "phone"), F("room_no", "id"), F("check_in", "text"), F("check_out", "text"), F("nights", "text"), F("rate", "money"), F("total", "money"), F("advance", "text"), F("balance", "money"), F("status", "choice")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("household_habit_fitness_travel", "en",
                E("tracker", F("date", "date"), F("itemhabit", "text"), F("category", "choice"), F("planned", "text"), F("actual", "text"), F("amountvalue", "money"), F("done", "text"), F("notes", "text")),
                E("summary", F("metric", "text"), F("value", "money"))));
            seeds.Add(Recipe("hr_recruitment", "en",
                E("employees", F("employee_id", "id"), F("name", "text"), F("department", "text"), F("job_title", "text"), F("grade", "choice"), F("manager", "number"), F("hire_date", "date"), F("status", "choice"), F("phone", "phone"), F("email", "text")),
                E("events", F("date", "date"), F("employee_id", "id"), F("event_type", "choice"), F("details", "text"), F("due_date", "date"), F("status", "choice"))));
            seeds.Add(Recipe("insurance", "en",
                E("policies", F("policy_no", "id"), F("type", "choice"), F("provider", "text"), F("cover", "text"), F("premium", "money"), F("frequency", "text"), F("annual_premium", "money"), F("renewal_date", "date"), F("days_to_renewal", "number"), F("deductible", "text")),
                E("claims", F("date", "date"), F("policy_no", "id"), F("claimed", "text"), F("paid_by_insurer", "text"), F("shortfall", "text"), F("status", "choice"))));
            seeds.Add(Recipe("inventory", "en",
                E("items", F("sku", "text"), F("name", "text"), F("category", "choice"), F("location", "text"), F("supplier", "text"), F("unit_cost", "money"), F("price", "money"), F("opening_stock", "number"), F("reorder_level", "choice"), F("reorder_qty", "number")),
                E("movements", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("stock_count", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("reorder", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("suppliers", F("date", "date"), F("ref_no", "id"), F("supplier", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_cost", "money"), F("total", "money"), F("due_date", "date"), F("status", "choice")),
                E("dashboard", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("abc_classification", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("investment", "en",
                E("holdings", F("ticker", "text"), F("account", "number"), F("asset_class", "money"), F("shares", "text"), F("avg_cost", "money"), F("price", "money"), F("cost_basis", "money"), F("market_value", "money"), F("gain_loss", "text"), F("target_weight", "number"), F("current_weight", "money")),
                E("trades", F("date", "date"), F("ticker", "text"), F("buy_sell", "text"), F("shares", "text"), F("price", "money"), F("fees", "money"), F("realized_pl", "text")),
                E("dividends", F("pay_date", "date"), F("ticker", "text"), F("gross", "formula"), F("tax_withheld", "money"), F("net", "text"))));
            seeds.Add(Recipe("invoicing", "en",
                E("invoices", F("invoice_no", "id"), F("date", "date"), F("due_date", "date"), F("customer", "text"), F("sku", "text"), F("description", "text"), F("qty", "number"), F("unit_price", "money"), F("discount", "money"), F("tax_rate", "money"), F("line_total", "money"), F("status", "choice")),
                E("invoice_lines", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("payments", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("customers", F("customer", "text"), F("phone", "phone"), F("opening_balance", "money"), F("credit_sales", "money"), F("payments", "money"), F("balance", "money"), F("credit_limit", "money"), F("status", "choice")),
                E("receivables_aging", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("dashboard", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("credit_note_register", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("it_assets_helpdesk", "en",
                E("ticketsassets", F("id", "id"), F("requesteruser", "text"), F("category", "choice"), F("priority", "choice"), F("status", "choice"), F("assigned", "text"), F("asset_id", "money"), F("submitted", "text"), F("resolved", "text"), F("hours", "number")),
                E("summary", F("metric", "text"), F("value", "money")),
                E("inventory", F("asset_id", "money"), F("type", "choice"), F("serial", "id"), F("user", "text"), F("location", "text"), F("licence_expiry", "date"), F("replacement_due", "date"))));
            seeds.Add(Recipe("lab", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("tests", F("test_code", "id"), F("test_name", "text"), F("department", "text"), F("sample_type", "choice"), F("price", "money"), F("tat_hours", "number"), F("ref_low", "text"), F("ref_high", "text"), F("unit", "choice")),
                E("samples", F("sample_id", "id"), F("received_at", "text"), F("patient_id", "id"), F("test_code", "id"), F("priority", "choice"), F("result", "choice"), F("released_at", "text"), F("fee", "money"), F("paid", "text"), F("balance", "money"), F("flag", "text")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("laundry", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("customers", F("customer_id", "id"), F("name", "text"), F("phone", "phone"), F("address", "text"), F("credit_limit", "money"), F("balance", "money")),
                E("orders", F("order_id", "id"), F("date", "date"), F("customer_id", "id"), F("garments", "text"), F("service_wash_iron_dryclean", "text"), F("weight_kg", "number"), F("rate", "money"), F("total", "money"), F("advance", "text"), F("balance", "money"), F("delivery_date", "date"), F("status", "choice")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("library", "en",
                E("books", F("accession_no", "id"), F("title", "text"), F("author", "text"), F("isbn", "text"), F("category", "choice"), F("copies", "text"), F("available", "text")),
                E("members", F("member_id", "id"), F("name", "text"), F("classdepartment", "text"), F("phone", "phone"), F("status", "choice")),
                E("issues", F("issue_id", "id"), F("accession_no", "id"), F("member_id", "id"), F("issue_date", "date"), F("due_date", "date"), F("return_date", "date"), F("days_late", "number"), F("fine", "text"), F("status", "choice"))));
            seeds.Add(Recipe("livestock", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("animals", F("animal_id", "id"), F("tag_no", "id"), F("species", "text"), F("breed", "text"), F("sex", "text"), F("birth_date", "date"), F("dam_id", "id"), F("sire_id", "id"), F("status", "choice"), F("pasture", "text")),
                E("health_weights", F("date", "date"), F("animal_id", "id"), F("event_type", "choice"), F("product", "text"), F("dose", "text"), F("withdrawal_days", "money"), F("weight_kg", "number"), F("cost", "money"), F("next_due", "date")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("loans", "en",
                E("inputs", F("loan_amount", "money"), F("apr", "text"), F("term_years", "number"), F("start_date", "date"), F("extra_payment", "money")),
                E("schedule", F("payment_no", "money"), F("date", "date"), F("beginning_balance", "money"), F("interest", "money"), F("principal", "text"), F("extra", "text"), F("ending_balance", "money"))));
            seeds.Add(Recipe("maintenance", "en",
                E("records", F("work_order", "text"), F("asset", "money"), F("asset_id", "money"), F("type", "choice"), F("planned_date", "date"), F("completed_date", "date"), F("next_due", "date"), F("downtime_hours", "number"), F("labour_hours", "number"), F("parts_cost", "money"), F("status", "choice")),
                E("dashboard", F("kpi", "text"), F("value", "money")),
                E("assets", F("asset_id", "money"), F("asset", "money"), F("location", "text"), F("criticality", "text"), F("manufacturer", "text"), F("model", "choice"), F("serial", "id"))));
            seeds.Add(Recipe("manufacturing_quality", "en",
                E("records", F("id", "id"), F("date", "date"), F("productlot", "text"), F("process", "text"), F("defectissue", "text"), F("severity", "text"), F("qty_checked", "number"), F("qty_defective", "number"), F("disposition", "text"), F("owner", "text"), F("due", "date"), F("status", "choice")),
                E("dashboard", F("kpi", "text"), F("value", "money")),
                E("lists", F("category", "choice"), F("severity", "text"), F("disposition", "text"), F("owner", "text"))));
            seeds.Add(Recipe("mobile_shop", "en",
                E("products", F("sku", "text"), F("brand", "text"), F("model", "choice"), F("storage", "number"), F("colour", "text"), F("imei1", "text"), F("imei2", "text"), F("condition", "choice"), F("cost", "money"), F("price", "money"), F("warranty_months", "number"), F("status", "choice")),
                E("devices_imei", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("sales", F("date", "date"), F("ref_no", "id"), F("customer", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_price", "money"), F("discount", "money"), F("total", "money"), F("payment_method", "money"), F("status", "choice")),
                E("repairs", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("installments", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("dashboard", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("emi_installment_book", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("attendance_payroll", "en",
                E("employees", F("employee_id", "id"), F("name", "text"), F("department", "text"), F("grade", "choice"), F("basic_salary", "money"), F("allowances", "text")),
                E("payroll", F("period", "text"), F("employee_id", "id"), F("basic", "text"), F("allowances", "text"), F("overtime_pay", "text"), F("bonus", "text"), F("gross_pay", "formula"), F("tax", "money"), F("pension", "text"), F("other_deductions", "text"), F("net_pay", "formula")),
                E("payslip", F("employee_id", "id"), F("period", "text"), F("earnings", "text"), F("deductions", "text"), F("net_pay", "formula"))));
            seeds.Add(Recipe("persian_afghan", "fa",
                E("main_register", F("id", "id"), F("name", "text"), F("solar_hijri_date", "date"), F("classdept", "text"), F("amount_afn", "money"), F("status", "choice"), F("notes", "text")),
                E("summary", F("metric", "text"), F("value", "money")),
                E("lists", F("field", "text"), F("field_2", "text"), F("field_3", "text"))));
            seeds.Add(Recipe("personal_finance", "en",
                E("transactions", F("date", "date"), F("account", "number"), F("category", "choice"), F("description", "text"), F("income", "money"), F("expense", "money"), F("balance", "money")),
                E("budget", F("category", "choice"), F("planned", "text"), F("actual", "text"), F("remaining", "formula")),
                E("net_worth", F("asset", "money"), F("liability", "money"), F("net_worth", "formula"))));
            seeds.Add(Recipe("pharmacy", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("medicines", F("medicine_id", "id"), F("name", "text"), F("strength", "text"), F("form", "text"), F("manufacturer", "text"), F("reorder_level", "choice"), F("unit_cost", "money"), F("selling_price", "money")),
                E("stock_movements", F("date", "date"), F("medicine_id", "id"), F("batch_no", "id"), F("expiry_date", "date"), F("supplier", "text"), F("qty_in", "number"), F("qty_out", "number"), F("balance", "money")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("pos", "en",
                E("daily_close", F("date", "date"), F("register", "text"), F("cashier", "text"), F("shift", "text"), F("opening_float", "text"), F("cash_sales", "text"), F("card_sales", "text"), F("refunds", "text"), F("paid_outs", "text"), F("counted_cash", "number"), F("expected_cash", "text"), F("over_short", "text")),
                E("cash_count", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("paid_outs", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("tenders", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("dashboard", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("z_report_reconciliation", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("poultry", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("flocks", F("flock_id", "id"), F("type_layers_broilers", "choice"), F("breed", "text"), F("house", "text"), F("hatch_date", "date"), F("arrival_date", "date"), F("starting_birds", "text"), F("closed_date", "date")),
                E("daily_log", F("date", "date"), F("flock_id", "id"), F("eggs_collected", "text"), F("feed_kg", "money"), F("deaths", "text"), F("water_check", "text"), F("notes", "text")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("printing", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("customers", F("customer_id", "id"), F("name", "text"), F("phone", "phone"), F("credit_limit", "money"), F("balance", "money")),
                E("print_jobs", F("job_id", "id"), F("date", "date"), F("customer_id", "id"), F("job_type", "choice"), F("size", "number"), F("qty", "number"), F("paper_type", "choice"), F("rate", "money"), F("total", "money"), F("advance", "text"), F("balance", "money"), F("delivery_date", "date"), F("status", "choice")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("project_budget", "en",
                E("budget_lines", F("wbs", "text"), F("item", "text"), F("category", "choice"), F("quantity", "number"), F("rate", "money"), F("budget", "money"), F("committed", "text"), F("actual", "text"), F("etc", "text"), F("forecast", "text"), F("variance", "text")),
                E("evm", F("bac", "text"), F("pv", "text"), F("ev", "text"), F("ac", "text"), F("cpi", "text"), F("spi", "text"), F("eac", "text"), F("vac", "text"))));
            seeds.Add(Recipe("project_management", "en",
                E("tasks", F("id", "id"), F("task", "text"), F("phase", "text"), F("owner", "text"), F("start", "text"), F("due", "date"), F("status", "choice"), F("complete", "text"), F("est_hours", "number"), F("actual_hours", "number"), F("priority", "choice")),
                E("dashboard", F("metric", "text"), F("value", "money")),
                E("risks", F("risk_id", "id"), F("risk", "text"), F("probability", "text"), F("impact", "text"), F("score", "number"), F("owner", "text"), F("mitigation", "text"), F("status", "choice"))));
            seeds.Add(Recipe("rent_real_estate", "en",
                E("properties", F("property_id", "id"), F("unit", "choice"), F("tenant", "text"), F("monthly_rent", "money"), F("lease_start", "text"), F("lease_end", "text"), F("deposit", "money"), F("status", "choice")),
                E("rent_roll", F("month", "number"), F("property_id", "id"), F("unit", "choice"), F("rent_due", "date"), F("rent_collected", "money"), F("balance", "money"), F("status", "choice")),
                E("expenses", F("date", "date"), F("property_id", "id"), F("category", "choice"), F("vendor", "text"), F("amount", "money")),
                E("pl", F("month", "number"), F("property_id", "id"), F("rent_collected", "money"), F("expenses", "money"), F("noi", "text"), F("cash_flow", "text"))));
            seeds.Add(Recipe("restaurant", "en",
                E("items", F("item", "text"), F("category", "choice"), F("purchase_unit", "choice"), F("count_unit", "number"), F("recipe_unit", "choice"), F("unit_cost", "money"), F("par_level", "choice"), F("supplier", "text"), F("opening_stock", "number")),
                E("purchases", F("date", "date"), F("ref_no", "id"), F("supplier", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_cost", "money"), F("total", "money"), F("due_date", "date"), F("status", "choice")),
                E("stock_count", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("menu", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("recipes", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("waste", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("summary", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("bar_beverage_stock", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("salon", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("clients", F("client_id", "id"), F("name", "text"), F("phone", "phone"), F("preferred_stylist", "text"), F("allergies", "text"), F("last_visit", "text")),
                E("appointments", F("appointment_id", "id"), F("date", "date"), F("time", "text"), F("client_id", "id"), F("service", "text"), F("stylist", "text"), F("price", "money"), F("deposit", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("savings", "en",
                E("goals", F("goal", "text"), F("target", "text"), F("saved", "text"), F("monthly", "number"), F("target_date", "date"), F("remaining", "formula"), F("progress_pct", "text"), F("months_left", "number")),
                E("deposits", F("date", "date"), F("goal", "text"), F("amount", "money"), F("running_total", "money"))));
            seeds.Add(Recipe("shop", "en",
                E("products", F("sku", "text"), F("name", "text"), F("category", "choice"), F("unit", "choice"), F("cost", "money"), F("price", "money"), F("opening_stock", "number"), F("reorder_level", "choice")),
                E("sales", F("date", "date"), F("ref_no", "id"), F("customer", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_price", "money"), F("discount", "money"), F("total", "money"), F("payment_method", "money"), F("status", "choice")),
                E("purchases", F("date", "date"), F("ref_no", "id"), F("supplier", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_cost", "money"), F("total", "money"), F("due_date", "date"), F("status", "choice")),
                E("customers", F("customer", "text"), F("phone", "phone"), F("opening_balance", "money"), F("credit_sales", "money"), F("payments", "money"), F("balance", "money"), F("credit_limit", "money"), F("status", "choice")),
                E("dashboard", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("barcode_product_catalogue", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("tailoring", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("customers_measurements", F("customer_id", "id"), F("name", "text"), F("phone", "phone"), F("chest", "text"), F("waist", "text"), F("shoulder", "text"), F("sleeve", "text"), F("length", "text"), F("notes", "text")),
                E("orders", F("order_id", "id"), F("order_date", "date"), F("customer_id", "id"), F("garment_type", "choice"), F("fabric", "text"), F("qty", "number"), F("rate", "money"), F("total", "money"), F("advance", "text"), F("balance", "money"), F("trial_date", "date"), F("delivery_date", "date"), F("tailor", "text"), F("status", "choice")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("tax", "en",
                E("sales_log", F("date", "date"), F("client", "text"), F("net", "text"), F("tax_class", "money"), F("tax_rate", "money"), F("tax", "money"), F("gross", "formula")),
                E("purchase_log", F("date", "date"), F("supplier", "text"), F("net", "text"), F("input_tax", "money"), F("deductible", "text")),
                E("tax_summary", F("period", "text"), F("output_tax", "money"), F("input_tax", "money"), F("net_payable", "formula"))));
            seeds.Add(Recipe("transport", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("vehicles", F("vehicle_id", "id"), F("plate_no", "id"), F("type", "choice"), F("make_model", "choice"), F("driver", "text"), F("start_odometer", "text"), F("registration_expiry", "date"), F("insurance_expiry", "date"), F("service_interval_km", "text")),
                E("trips_fuel", F("date", "date"), F("vehicle_id", "id"), F("driver", "text"), F("from_place", "text"), F("to_place", "text"), F("start_odometer", "text"), F("end_odometer", "text"), F("distance_km", "text"), F("fuel_litres", "text"), F("fuel_cost", "money"), F("fare_freight", "text"), F("notes", "text")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("university_exams", "en",
                E("marks", F("rollstudent_id", "id"), F("name", "text"), F("subject_marks_per_subject", "number"), F("total", "money"), F("maximum", "text"), F("percentage", "number"), F("grade", "choice"), F("result", "choice"), F("rank", "text")),
                E("grade_scale", F("min", "text"), F("grade", "choice"), F("grade_points", "choice")),
                E("summary", F("subject", "text"), F("average", "number"), F("highest", "text"), F("pass", "text"))));
            seeds.Add(Recipe("veterinary", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("animals", F("animal_id", "id"), F("owner", "text"), F("species", "text"), F("breed", "text"), F("age", "number"), F("sex", "text"), F("weight_kg", "number"), F("microchip", "text")),
                E("treatments", F("date", "date"), F("animal_id", "id"), F("diagnosis", "text"), F("medicine", "text"), F("dose", "text"), F("route", "text"), F("vet", "text"), F("fee", "money"), F("paid", "text"), F("next_due", "date")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("warehouse", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("items", F("item_code", "id"), F("item_name", "text"), F("sku", "text"), F("category", "choice"), F("unit", "choice"), F("reorder_point", "text"), F("unit_cost", "money"), F("bin_location", "text")),
                E("movements", F("date", "date"), F("item_code", "id"), F("movement_type", "choice"), F("qty_in", "number"), F("qty_out", "number"), F("warehouse", "text"), F("supplier_customer", "text"), F("balance", "money")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("wholesale", "en",
                E("catalog", F("sku", "text"), F("description", "text"), F("category", "choice"), F("uom", "text"), F("pack_qty", "number"), F("landed_cost", "money"), F("list_price", "money"), F("tier_a_price", "money"), F("tier_b_price", "money"), F("tier_c_price", "money"), F("moq", "text")),
                E("price_list", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("customers_tiers", F("customer", "text"), F("phone", "phone"), F("opening_balance", "money"), F("credit_sales", "money"), F("payments", "money"), F("balance", "money"), F("credit_limit", "money"), F("status", "choice")),
                E("quotes", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("notes", "text")),
                E("orders", F("date", "date"), F("ref_no", "id"), F("customer", "text"), F("sku_or_item", "text"), F("qty", "number"), F("unit_price", "money"), F("discount", "money"), F("total", "money"), F("payment_method", "money"), F("status", "choice")),
                E("dashboard", F("metric", "text"), F("period", "text"), F("value", "money"), F("target", "text"), F("variance", "text")),
                E("case_pack_order_form", F("date", "date"), F("ref_no", "id"), F("item_or_sku", "text"), F("qty", "number"), F("amount", "money"), F("status", "choice"), F("check_flag", "text"))));
            seeds.Add(Recipe("workshop", "en",
                E("dashboard", F("metric", "text"), F("value", "money"), F("period", "text")),
                E("job_cards", F("job_id", "id"), F("date", "date"), F("customer", "text"), F("phone", "phone"), F("vehicle_equipment", "text"), F("complaint", "text"), F("estimate", "text"), F("status", "choice")),
                E("parts_labour", F("job_id", "id"), F("item_service", "text"), F("qty_hours", "number"), F("rate", "money"), F("amount", "money"), F("mechanic", "text"), F("warranty_until", "text")),
                E("transactions", F("date", "date"), F("ref_id", "id"), F("party", "text"), F("type", "choice"), F("amount", "money"), F("paid", "text"), F("balance", "money"), F("status", "choice")),
                E("reports", F("period", "text"), F("category", "choice"), F("total_in", "money"), F("total_out", "money"), F("net", "text"), F("balance_due", "date"))));
            seeds.Add(Recipe("zakat", "en",
                E("assets", F("asset", "money"), F("category", "choice"), F("value", "money"), F("include", "text"), F("zakatable_value", "money")),
                E("nisab", F("gold_price_per_gram", "money"), F("silver_price_per_gram", "money"), F("gold_nisab", "text"), F("silver_nisab", "text"), F("chosen_nisab", "text")),
                E("calculation", F("zakatable_assets", "money"), F("debts", "text"), F("net_wealth", "formula"), F("nisab", "text"), F("zakat_due", "date"), F("paid", "text"), F("remaining", "formula"))));
            return seeds;
        }

        private static BuildRecipe Recipe(string kind, string language,
            params RecipeEntityShape[] entities)
        {
            var recipe = new BuildRecipe
            {
                Kind = kind, Template = "", Language = language,
                Entities = new List<RecipeEntityShape>(entities),
                Verified = false, AppVersion = "0.4",
                FirstSeenUtc = "2026-12-31T00:00:00Z", LastSeenUtc = "2026-12-31T00:00:00Z"
            };
            recipe.Hash = RecipeMemory.StructuralHash(
                recipe.Entities, recipe.Language);
            return recipe;
        }

        private static RecipeEntityShape E(string key,
            params RecipeFieldShape[] fields)
        {
            return new RecipeEntityShape
            {
                Key = key,
                Fields = new List<RecipeFieldShape>(fields)
            };
        }

        private static RecipeFieldShape F(string key, string type)
        {
            return new RecipeFieldShape { Key = key, Type = type };
        }
    }
}
