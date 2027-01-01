using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.Tools;

// Lane TOOL (Ali v0.3 log root cause): bare JSON / bare address
// tool text executes once, schema-validated, structured result
// envelope, max 2 repair rounds fail-fast, slim prompt,
// databaseBuild flag on follow-up mutations.
public static class ToolLaneTests
{
    private static JObject Args(ToolCall call)
    {
        return call == null ? null
            : JObject.Parse(call.ArgumentsJson ?? "{}");
    }

    public static void Run(Action<bool, string> check)
    {
        // --- bare JSON read_range (exact v0.3 log shape) ---
        var call = ToolCallParser.Parse(
            "\n{\"tool\":\"read_range\",\"args\":{\"sheet\":\"گزارش\",\"address\":\"B1:B16\"}}");
        var args = Args(call);
        check(call != null &&
              call.Name == ToolNames.ReadDocumentSection &&
              (string)args["sheet"] == "گزارش" &&
              (int)args["row"] == 1 && (int)args["column"] == 2 &&
              (int)args["rows"] == 16 && (int)args["columns"] == 1 &&
              args["address"] == null,
            "toollane: bare read_range JSON -> read_document_section B1:B16");

        // --- bare address only, no tool name ---
        call = ToolCallParser.Parse("{\"address\":\"B1:B16\"}");
        args = Args(call);
        check(call != null &&
              call.Name == ToolNames.ReadDocumentSection &&
              (int)args["row"] == 1 && (int)args["rows"] == 16,
            "toollane: bare {address} infers read");
        call = ToolCallParser.Parse(
            "{\"sheet\":\"اجناس\",\"address\":\"$C$5\"}");
        args = Args(call);
        check(call != null && (string)args["sheet"] == "اجناس" &&
              (int)args["row"] == 5 && (int)args["column"] == 3 &&
              (int)args["rows"] == 1 && (int)args["columns"] == 1,
            "toollane: bare sheet+address single cell");
        call = ToolCallParser.Parse(
            "می‌خوانم: {\"address\":\"'گزارش'!A17:B17\"}");
        args = Args(call);
        check(call != null && (string)args["sheet"] == "گزارش" &&
              (int)args["columns"] == 2,
            "toollane: embedded bare address with sheet prefix");
        // Bare object with a value is never guessed into a write.
        check(ToolCallParser.Parse(
                "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}") == null,
            "toollane: bare value object not inferred as write");
        check(ToolCallParser.Parse("{\"address\":\"not-a-cell\"}") == null,
            "toollane: invalid bare address not inferred");
        // Native-shaped read_range canonicalizes the same way.
        call = ToolCallParser.NormalizeCall(new ToolCall
        {
            Name = "read_range",
            ArgumentsJson = "{\"sheet\":\"S\",\"address\":\"D2:F4\"}"
        });
        args = Args(call);
        check(call.Name == ToolNames.ReadDocumentSection &&
              (int)args["row"] == 2 && (int)args["column"] == 4 &&
              (int)args["rows"] == 3 && (int)args["columns"] == 3,
            "toollane: native read_range normalized once");
        // Idempotent: second normalize changes nothing.
        string once = call.ArgumentsJson;
        ToolCallParser.NormalizeCall(call);
        check(call.ArgumentsJson == once,
            "toollane: normalize idempotent (execute once shape)");

        // --- schema validation before execution ---
        string error;
        check(ToolSchemas.ValidateArguments(ToolNames.WriteToCell,
                "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}",
                out error),
            "toollane: schema accepts valid write_to_cell");
        check(!ToolSchemas.ValidateArguments(ToolNames.WriteToCell,
                "{\"sheet\":\"S\",\"address\":\"A1\"}", out error) &&
              error == "schema:missing_required:value",
            "toollane: schema rejects missing required");
        check(!ToolSchemas.ValidateArguments(ToolNames.WriteToCell,
                "{\"sheet\":5,\"address\":\"A1\",\"value\":5}",
                out error) &&
              error.StartsWith("schema:wrong_type:sheet"),
            "toollane: schema rejects wrong type");
        check(ToolSchemas.ValidateArguments(ToolNames.WriteToCell,
                "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":null}",
                out error),
            "toollane: schema allows value:null (clear cell)");
        check(ToolSchemas.ValidateArguments(ToolNames.LoadSkill,
                "{\"skill\":\"excel-database\"}", out error),
            "toollane: schema accepts executor alias skill");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"sheet\":\"S\",\"part\":\"bogus\"}", out error) &&
              error == "schema:bad_enum:part" &&
              ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"sheet\":\"S\",\"part\":\"Cells\"}", out error),
            "toollane: schema rejects bad enum, case-insensitive ok");
        check(ToolSchemas.RepairHint(ToolNames.WriteToCell)
                .Contains("\"sheet\":<string>"),
            "toollane: repair hint carries exact shape");
        // The converted read_range call passes its schema.
        call = ToolCallParser.Parse(
            "{\"tool\":\"read_range\",\"args\":{\"sheet\":\"گزارش\",\"address\":\"B1:B16\"}}");
        check(ToolSchemas.ValidateArguments(call.Name,
                call.ArgumentsJson, out error),
            "toollane: converted read_range schema-valid");

        // --- max 2 repair rounds, fail fast ---
        check(RepairTurnBudget.MaxTotalRepairTurns == 2,
            "toollane: shared repair cap is 2");
        int kind = 0, total = 0;
        check(RepairTurnBudget.TrySpend(ref kind, 2, ref total) &&
              RepairTurnBudget.TrySpend(ref kind, 2, ref total) &&
              !RepairTurnBudget.TrySpend(ref kind, 2, ref total),
            "toollane: third repair round refused");

        // Structured envelope is gateway-internal (AiGateway is
        // not in the pure test slice); asserted as source
        // contract below.

        // --- bare tool JSON never reaches chat as answer ---
        check(ToolCallParser.StripProtocolMarkup(
                "{\"tool\":\"read_range\",\"args\":{\"address\":\"B1\"}}") == "" &&
              ToolCallParser.StripProtocolMarkup(
                "{\"address\":\"B1:B16\"}") == "" &&
              ToolCallParser.StripProtocolMarkup(
                "{\"name\":\"احمد\"}") == "{\"name\":\"احمد\"}",
            "toollane: bare tool JSON stripped, plain JSON kept");

        // --- databaseBuild flag on follow-up mutations ---
        var history = new[] { "دیتابیس دوکان بساز" };
        check(DeterministicFallback.IsDatabaseContextRequest(
                "صفرهای داشبورد گزارش را اصلاح کن", history),
            "toollane: dashboard fix after build is database context");
        check(DeterministicFallback.IsDatabaseContextRequest(
                "یک ستون جدید به جدول اجناس اضافه کن", history),
            "toollane: add column after build is database context");
        check(!DeterministicFallback.IsDatabaseContextRequest(
                "داشبورد چیست؟", history) &&
              !DeterministicFallback.IsDatabaseContextRequest(
                "این سلول را فرمت کن", history) &&
              !DeterministicFallback.IsDatabaseContextRequest(
                "صفرهای داشبورد را اصلاح کن", null),
            "toollane: question/generic/no-history not database context");
        // Strict build intent unchanged: a fix is not a rebuild.
        check(!DeterministicFallback.IsDatabaseBuildRequest(
                "صفرهای داشبورد گزارش را اصلاح کن", history),
            "toollane: follow-up fix never hijacked into rebuild");

        // --- Lane C hardening: case/localized/whole-range reads ---
        call = ToolCallParser.NormalizeCall(new ToolCall
        {
            Name = "read_range",
            ArgumentsJson =
                "{\"Sheet\":\"گزارش\",\"Address\":\"B1:B16\"}"
        });
        args = Args(call);
        check(call.Name == ToolNames.ReadDocumentSection &&
              (string)args["sheet"] == "گزارش" &&
              (int)args["rows"] == 16 && args["Address"] == null,
            "toollane C: capitalized Sheet/Address canonicalize");
        call = ToolCallParser.Parse(
            "{\"sheet\":null,\"address\":\"'فروش'!B۲:B۱۶\"}");
        args = Args(call);
        check(call != null && (string)args["sheet"] == "فروش" &&
              (int)args["row"] == 2 && (int)args["rows"] == 15,
            "toollane C: null sheet + Persian-digit address");
        call = ToolCallParser.Parse("{\"address\":\"B:B\"}");
        args = Args(call);
        check(call != null && (int)args["column"] == 2 &&
              (int)args["rows"] == 100,
            "toollane C: whole-column read bounded");
        call = ToolCallParser.Parse("{\"address\":\"2:5\"}");
        args = Args(call);
        check(call != null && (int)args["row"] == 2 &&
              (int)args["rows"] == 4 &&
              (int)args["columns"] == 32,
            "toollane C: whole-row read bounded");
        check(ToolCallParser.Parse("{\"address\":\"B1$\"}") == null &&
              ToolCallParser.Parse(
                  "{\"address\":\"A1\",\"bold\":true}") == null,
            "toollane C: bad $ / format intent never guessed read");
        check(ToolCallParser.StripProtocolMarkup(
                "{\"address\":\"A1\",\"value\":5}") ==
              "{\"address\":\"A1\",\"value\":5}" &&
              ToolCallParser.StripProtocolMarkup(
                  "if (a<b && c>d) return;") ==
              "if (a<b && c>d) return;",
            "toollane C: answer JSON/code not stripped as protocol");
        check(ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"sheet\":\"S\",\"row\":\"۱۶\",\"rows\":\"1,000\"}",
                out error) &&
              ToolSchemas.ValidateArguments(ToolNames.FormatRange,
                "{\"sheet\":\"S\",\"address\":\"A1\",\"bold\":\"true\",\"fontSize\":\"۱۲\"}",
                out error),
            "toollane C: schema accepts executor-coerced scalars");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"sheet\":\"S\",\"row\":1e20}", out error) &&
              !ToolSchemas.ValidateArguments(
                ToolNames.CreateDataTable,
                "{\"sheet\":\"S\",\"headers\":[2024]}", out error) &&
              error.StartsWith("schema:wrong_item_type:headers") &&
              !ToolSchemas.ValidateArguments(
                ToolNames.SubmitExecutionPlan,
                "{\"steps\":[\"x\"]}", out error),
            "toollane C: schema rejects overflow/bad array items");
        check(DuplicateCallBreaker.Fingerprint("write_to_cell",
                "{\"Sheet\":\"S\",\"address\":\"A1\",\"value\":5}") ==
              DuplicateCallBreaker.Fingerprint("write_to_cell",
                "{\"sheet\":\"S\",\"Address\":\"A1\",\"value\":5}") &&
              DuplicateCallBreaker.Fingerprint("build_database",
                "{\"spec\":{\"Items\":1}}") !=
              DuplicateCallBreaker.Fingerprint("build_database",
                "{\"spec\":{\"items\":1}}"),
            "toollane C: duplicate fingerprint key-case rules");
        var braceWatch = System.Diagnostics.Stopwatch.StartNew();
        var braceCall = ToolCallParser.Parse(
            "prose " + new string('{', 50000));
        braceWatch.Stop();
        check(braceCall == null &&
              braceWatch.ElapsedMilliseconds < 5000,
            "toollane C: brace-heavy reply bounded, no O(n^2) hang");
        call = ToolCallParser.Parse(
            "note {\"x\":1} then {\"tool\":\"read_selection\",\"args\":{}}");
        check(call != null &&
              call.Name == ToolNames.ReadSelection,
            "toollane C: embedded call after prose object found");

        // --- gateway/prompt wiring (source contract) ---
        string root = FindRoot();
        string gateway = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/AiGateway/AiGateway.cs"));
        check(gateway.Contains("MaxProtocolRepairTurns = 2") &&
              gateway.Contains("ToolSchemas.ValidateArguments") &&
              gateway.Contains("ToolResultEnvelope(call, result)") &&
              gateway.Contains("[\"appliedWrites\"]") &&
              gateway.Contains("[\"verifiedWrites\"]") &&
              gateway.Contains("IsDatabaseContextRequest") &&
              gateway.Contains("totalRepairTurns = 0"),
            "toollane: gateway max2/schema/envelope/flag wiring");
        check(gateway.Contains(
                "if (databaseBuild) sb.AppendLine(Agent.Database.DatabaseTemplates.PromptSection())"),
            "toollane: database grammar gated on database context");
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null &&
               !File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            dir = dir.Parent;
        if (dir == null)
            throw new InvalidOperationException("repo root not found");
        return dir.FullName;
    }
}
