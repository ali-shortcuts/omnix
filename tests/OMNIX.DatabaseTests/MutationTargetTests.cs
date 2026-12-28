using System;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Mutation-testing targets (lane B): exact, law-level checks on the three
// highest-risk pure-logic areas -- database totals formulas, the Ask/Plan/
// Full mode gate, and secret redaction. These exist so build/mutation-test.py
// mutants (SUM->AVERAGE, Ask->Plan, redaction bypass, off-by-one ranges...)
// are killed by a fast targeted filter instead of only by the full suite.
internal static class MutationTargetTests
{
    public static void Run(Action<bool, string, string> check)
    {
        // --- Database totals: exact formula text, exact range bounds ---
        string sum = FormulaCatalog.Sum("Sales", "D", 2, 101);
        check(sum == "=SUM('Sales'!$D$2:$D$101)",
            "mutation: Sum formula exact", sum);
        string avg = FormulaCatalog.Average("Sales", "D", 2, 101);
        check(avg.Contains("AVERAGE(") && avg.Contains("COUNT(") && avg.Contains("=0"),
            "mutation: Average is guarded against empty range", avg);
        string count = FormulaCatalog.Count("Sales", "D", 2, 101);
        check(count.Contains("COUNTA(") && !count.Contains("COUNTIF"),
            "mutation: Count uses COUNTA not COUNTIF", count);
        string countIf = FormulaCatalog.CountIf("حاضری", "C", 2, 50, "حاضر");
        check(countIf.Contains("COUNTIF(") && countIf.Contains("حاضر"),
            "mutation: CountIf keeps criteria", countIf);
        // Off-by-one in range bounds must be visible.
        string sumShifted = FormulaCatalog.Sum("Sales", "D", 3, 101);
        check(sumShifted != sum && sumShifted.Contains("$D$3"),
            "mutation: Sum range start is exact", sumShifted);
        string sumEnd = FormulaCatalog.Sum("Sales", "D", 2, 100);
        check(sumEnd != sum && sumEnd.Contains("$D$100"),
            "mutation: Sum range end is exact", sumEnd);

        // --- Mode gate: Ask blocks every whitelisted tool, Plan/Full do not ---
        check(AgentModePolicy.IsToolBlocked(AgentMode.Ask, "build_database"),
            "mutation: Ask blocks build_database", "");
        check(AgentModePolicy.IsToolBlocked(AgentMode.Ask, "read_selection"),
            "mutation: Ask blocks reads too", "");
        check(!AgentModePolicy.IsToolBlocked(AgentMode.Plan, "build_database"),
            "mutation: Plan does not block build_database", "");
        check(!AgentModePolicy.IsToolBlocked(AgentMode.Edit, "build_database"),
            "mutation: Full access does not block build_database", "");
        check(AgentModePolicy.IsWriteBlocked(AgentMode.Ask, "build_database"),
            "mutation: Ask write-block subset holds", "");
        check(!AgentModePolicy.IsWriteBlocked(AgentMode.Plan, "build_database"),
            "mutation: Plan write-block subset is off", "");
        // Corrupt numeric mode tag must never become Full access.
        check(AgentModePolicy.Parse("2") == AgentMode.Plan,
            "mutation: numeric mode tag parses to Plan, never Edit", "");
        check(AgentModePolicy.Parse("Ask") == AgentMode.Ask,
            "mutation: Ask parses to Ask", "");
        check(AgentModePolicy.Parse("Full access") == AgentMode.Edit,
            "mutation: Full access parses to Edit", "");
        check(AgentModePolicy.Parse("garbage") == AgentMode.Plan,
            "mutation: garbage mode parses to safe Plan", "");

        // --- Redaction: secrets never survive, in any shape ---
        string secret = "sk-l" + "ive-1234567890abcdefXYZ";
        LogRedactor.RegisterKnownSecret(secret);
        string r1 = LogRedactor.Redact("key is " + secret + " ok");
        check(!r1.Contains(secret) && !r1.Contains("1234567890abcdef"),
            "mutation: known secret redacted", r1);
        // A registered secret with no recognizable shape: only the
        // known-secret pass can catch it (patterns cannot).
        string plain = "zebra lantern passphrase value 99";
        LogRedactor.RegisterKnownSecret(plain);
        string r1b = LogRedactor.Redact("note: " + plain + " end");
        check(!r1b.Contains(plain) && !r1b.Contains("zebra lantern"),
            "mutation: plain registered secret redacted", r1b);
        string r2 = LogRedactor.Redact("Authorization: Bearer abcdef1234567890XYZ");
        check(!r2.Contains("abcdef1234567890"),
            "mutation: bearer token redacted", r2);
        string r3 = LogRedactor.Redact("api_key=supersecretvalue123");
        check(!r3.Contains("supersecretvalue123"),
            "mutation: api_key assignment redacted", r3);
        string r4 = LogRedactor.RedactForExport(
            "POST https://api.example.com/v1/chat?key=abc123 failed");
        check(!r4.Contains("api.example.com") && !r4.Contains("abc123"),
            "mutation: export redaction strips URL host+query", r4);
        string r4b = LogRedactor.RedactForExport(
            "GET https://internal.example.com/dashboard done");
        check(!r4b.Contains("internal.example.com") &&
              !r4b.Contains("dashboard"),
            "mutation: export strips plain URL host+path", r4b);
        string r4c = LogRedactor.RedactForExport(
            "config api_key=exportsecretvalue456 loaded");
        check(!r4c.Contains("exportsecretvalue456"),
            "mutation: export final pass redacts assignments", r4c);
        string r5 = LogRedactor.Redact("password=hunter2hunter2");
        check(!r5.Contains("hunter2hunter2"),
            "mutation: password assignment redacted", r5);
        // Innocent text survives (over-redaction is also a bug).
        string r6 = LogRedactor.Redact("database build finished in 3 stages");
        check(r6.Contains("database build finished"),
            "mutation: innocent text not mangled", r6);
    }
}
