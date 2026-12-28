using System;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-25 19:07. Fresh adjacent edges:
// invisible separators inside secret labels, enclosed /
// script / small-cap label letters, registered-secret
// encodings not yet registered (base32hex, UTF-32 base64,
// UTF-16 base64url + hex), count-placeholder collision,
// cross-host snapshot queue clobber, process-name hosts.
internal static class BughuntMon1907d25Tests
{
    private static bool Gone(string text, string secret)
    {
        return !LogRedactor.Redact(text).Contains(secret) &&
               !LogRedactor.RedactForExport(text).Contains(secret);
    }

    private static string Base32Hex(byte[] bytes)
    {
        const string alphabet =
            "0123456789ABCDEFGHIJKLMNOPQRSTUV";
        var sb = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (byte b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0)
            sb.Append(alphabet[(buffer << (5 - bits)) & 31]);
        while (sb.Length % 8 != 0) sb.Append('=');
        return sb.ToString();
    }

    private static string Hex(byte[] bytes)
    {
        var sb = new StringBuilder();
        foreach (byte b in bytes) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }

    private static JObject Snap(string host, string run)
    {
        return new JObject
        {
            ["host"] = host, ["runId"] = run,
            ["skippedAreas"] = new JArray(),
            ["findingCount"] = 0, ["truncated"] = false,
            ["findings"] = new JArray(),
            ["aggregates"] = new JObject()
        };
    }

    public static void Run(Action<bool, string> check)
    {
        const string v = "plainvalue123";

        // 1. Invisible separators inside the label word:
        // ZWNJ/ZWJ (kept for Persian), bidi override /
        // isolate, Arabic letter mark. None were stripped
        // or folded, so the keyword never matched.
        check(Gone("pass\u200Cword=" + v, v) &&
              Gone("pass\u200Dword=" + v, v),
            "mon1907d: ZWNJ/ZWJ-split password label redacted");
        check(Gone("pass\u202Eword=" + v, v) &&
              Gone("pass\u2066word=" + v, v) &&
              Gone("pass\u061Cword=" + v, v),
            "mon1907d: bidi/ALM-split password label redacted");
        check(Gone("api\u200Ckey=" + v, v) &&
              !LogRedactor.RedactJsonText(
                  "{\"pass\u200Cword\":\"" + v + "\"}", false)
                  .Contains(v),
            "mon1907d: ZWNJ api-key + JSON key redacted");

        // 2. Enclosed / script / small-cap label letters
        // (circled and math-bold were folded last cycle;
        // these blocks were not).
        // Squared capitals P A S S W O R D.
        check(Gone("\U0001F13F\U0001F130\U0001F142\U0001F142" +
                   "\U0001F146\U0001F13E\U0001F141\U0001F133=" + v, v),
            "mon1907d: squared password label redacted");
        // Negative circled capitals.
        check(Gone("\U0001F15F\U0001F150\U0001F162\U0001F162" +
                   "\U0001F166\U0001F15E\U0001F161\U0001F153=" + v, v),
            "mon1907d: negative-circled password label redacted");
        // Regional indicators.
        check(Gone("\U0001F1F5\U0001F1E6\U0001F1F8\U0001F1F8" +
                   "\U0001F1FC\U0001F1F4\U0001F1F7\U0001F1E9=" + v, v),
            "mon1907d: regional-indicator password label redacted");
        // Bold script / fraktur / double-struck lowercase.
        check(Gone("\U0001D4F9\U0001D4EA\U0001D4FC\U0001D4FC" +
                   "\U0001D500\U0001D4F8\U0001D4FB\U0001D4ED=" + v, v) &&
              Gone("\U0001D52D\U0001D51E\U0001D530\U0001D530" +
                   "\U0001D534\U0001D52C\U0001D52F\U0001D521=" + v, v) &&
              Gone("\U0001D561\U0001D552\U0001D564\U0001D564" +
                   "\U0001D568\U0001D560\U0001D563\U0001D555=" + v, v),
            "mon1907d: script/fraktur/double-struck label redacted");
        // Small caps + modifier-letter label.
        check(Gone("\u1D18\u1D00\uA731\uA731\u1D21\u1D0F" +
                   "\u0280\u1D05=" + v, v) &&
              Gone("\u1D56\u1D43\u02E2\u02E2\u02B7\u1D52" +
                   "\u02B3\u1D48=" + v, v),
            "mon1907d: small-cap/modifier password label redacted");

        // 3. Registered-secret encodings not yet registered:
        // base32hex (upper/lower/unpadded), UTF-32LE/BE
        // base64 (digit-less secret: under the opaque
        // floor's digit gate), UTF-16 base64url, UTF-16 hex.
        LogRedactor.ClearKnownSecretsForTests();
        const string secret = "ShortKey-123";
        LogRedactor.RegisterKnownSecret(secret);
        string b32h = Base32Hex(Encoding.UTF8.GetBytes(secret));
        check(Gone("paste " + b32h + " end", b32h) &&
              Gone("paste " + b32h.ToLowerInvariant() + " end",
                   b32h.ToLowerInvariant()) &&
              Gone("paste " + b32h.TrimEnd('=') + " end",
                   b32h.TrimEnd('=')),
            "mon1907d: base32hex registered secret redacted");
        const string alphaSecret = "abcdefgh";
        LogRedactor.RegisterKnownSecret(alphaSecret);
        string u32le = Convert.ToBase64String(
            Encoding.UTF32.GetBytes(alphaSecret));
        string u32be = Convert.ToBase64String(
            new UTF32Encoding(true, false)
                .GetBytes(alphaSecret));
        check(Gone("paste " + u32le + " end", u32le) &&
              Gone("paste " + u32be + " end", u32be),
            "mon1907d: UTF-32 base64 registered secret redacted");
        const string slashSecret = "Key~?12345";
        LogRedactor.RegisterKnownSecret(slashSecret);
        string u16url = Convert.ToBase64String(
                Encoding.Unicode.GetBytes(slashSecret))
            .Replace('+', '-').Replace('/', '_');
        check(Gone("paste " + u16url + " end", u16url),
            "mon1907d: UTF-16 base64url registered secret redacted");
        const string tinySecret = "Key-1234";
        LogRedactor.RegisterKnownSecret(tinySecret);
        string u16hex = Hex(
            Encoding.Unicode.GetBytes(tinySecret));
        check(Gone("paste " + u16hex + " end", u16hex) &&
              Gone("paste " + u16hex.ToUpperInvariant() + " end",
                   u16hex.ToUpperInvariant()),
            "mon1907d: UTF-16 hex registered secret redacted");

        // 4. Count-protection placeholder collision: literal
        // private-use placeholder text in the recorded line
        // was rewritten into a second copy of the count
        // assignment (record no longer matches reality).
        string collision = LogRedactor.Redact(
            "note \uE0000\uE001 total_tokens=3000 end");
        check(collision.Contains("\uE0000\uE001") &&
              collision.Contains("total_tokens=3000"),
            "mon1907d: placeholder literal survives count protection");

        // 5. Cross-host snapshot queue: an Excel snapshot
        // queued on a transient failure was dropped forever
        // when a Word snapshot landed meanwhile (supersede
        // assumed same host). It must survive and land on
        // flush; the Word slot must stay Word's.
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1907d-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        BugMonitor.OverrideLogsDir = dir;
        BugMonitor.SimulateMutexFailureForTests = true;
        BugMonitor.PersistAuditSnapshot(Snap("Excel", "xl-1"));
        BugMonitor.SimulateMutexFailureForTests = false;
        BugMonitor.PersistAuditSnapshot(Snap("Word", "wd-1"));
        BugMonitor.FlushPending();
        JObject xl = BugMonitor.LoadLastAuditSnapshot("Excel");
        JObject wd = BugMonitor.LoadLastAuditSnapshot("Word");
        check(xl != null &&
              BugMonitor.SafeString(xl["runId"]) == "xl-1" &&
              wd != null &&
              BugMonitor.SafeString(wd["runId"]) == "wd-1",
            "mon1907d: queued Excel snapshot survives Word persist");

        // 6. Process-name hosts split the per-host slot:
        // EXCEL.EXE / WINWORD.EXE / POWERPNT.EXE snapshots
        // were invisible to LoadLastAuditSnapshot("Excel")
        // once another host overwrote the legacy slot.
        string dir2 = Path.Combine(Path.GetTempPath(),
            "omnix-mon1907d-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir2);
        BugMonitor.OverrideLogsDir = dir2;
        BugMonitor.PersistAuditSnapshot(Snap("EXCEL.EXE", "xl-2"));
        BugMonitor.PersistAuditSnapshot(
            Snap("POWERPNT.EXE", "pp-2"));
        BugMonitor.PersistAuditSnapshot(Snap("WINWORD.EXE", "wd-2"));
        JObject xl2 = BugMonitor.LoadLastAuditSnapshot("Excel");
        JObject pp2 =
            BugMonitor.LoadLastAuditSnapshot("PowerPoint");
        JObject wd2 = BugMonitor.LoadLastAuditSnapshot("Word");
        check(xl2 != null &&
              BugMonitor.SafeString(xl2["runId"]) == "xl-2" &&
              pp2 != null &&
              BugMonitor.SafeString(pp2["runId"]) == "pp-2" &&
              wd2 != null &&
              BugMonitor.SafeString(wd2["runId"]) == "wd-2",
            "mon1907d: process-name hosts canonicalize per-host");

        // 7. Out-of-order persist: an older-started snapshot
        // landing after a newer one (queued retry, second
        // process) regressed both slots, so the next dual
        // compare ran against a stale previous run.
        string dir3 = Path.Combine(Path.GetTempPath(),
            "omnix-mon1907d-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir3);
        BugMonitor.OverrideLogsDir = dir3;
        JObject newer = Snap("Excel", "xl-new");
        newer["startedUtc"] = "2026-12-25T10:00:00.000Z";
        JObject older = Snap("Excel", "xl-old");
        older["startedUtc"] = "2026-12-25T09:00:00.000Z";
        BugMonitor.PersistAuditSnapshot(newer);
        BugMonitor.PersistAuditSnapshot(older);
        JObject xl3 = BugMonitor.LoadLastAuditSnapshot("Excel");
        check(xl3 != null &&
              BugMonitor.SafeString(xl3["runId"]) == "xl-new",
            "mon1907d: older snapshot does not regress newer");

        // Guards: Persian ZWNJ prose and ordinary text
        // survive; a count assignment still survives.
        check(LogRedactor.Redact("می‌خواهم گزارش را ببینم")
                  .Contains("می‌خواهم") &&
              LogRedactor.Redact("password policy is strong")
                  .Contains("strong") &&
              LogRedactor.Redact("total_tokens=3000")
                  .Contains("3000"),
            "mon1907d guard: Persian/prose/count preserved");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
