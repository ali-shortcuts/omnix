using System;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-25 18:07. Fresh adjacent edges:
// Unicode-lookalike secret labels (fullwidth / math /
// homoglyph / combining / variation-selector / tag chars)
// and registered-secret encodings not yet registered
// (base32, UTF-16 base64 as in PowerShell -EncodedCommand).
internal static class BughuntMon1807d25Tests
{
    private static bool Gone(string text, string secret)
    {
        return !LogRedactor.Redact(text).Contains(secret) &&
               !LogRedactor.RedactForExport(text).Contains(secret);
    }

    private static string Base32(byte[] bytes)
    {
        const string alphabet =
            "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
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

    public static void Run(Action<bool, string> check)
    {
        const string v = "plainvalue123";

        // 1. Fullwidth label letters (only fullwidth :=\"'
        // were folded): the keyword never matched.
        check(Gone("ａｐｉ＿ｋｅｙ＝" + v, v),
            "mon1807d: fullwidth api_key label redacted");
        check(Gone("ｐａｓｓｗｏｒｄ: " + v, v),
            "mon1807d: fullwidth password label redacted");

        // 2. Mathematical alphanumeric label (𝐩𝐚𝐬𝐬𝐰𝐨𝐫𝐝).
        check(Gone("\U0001D429\U0001D41A\U0001D42C\U0001D42C" +
                   "\U0001D430\U0001D428\U0001D42B\U0001D41D=" + v, v),
            "mon1807d: math-bold password label redacted");

        // 3. Homoglyph labels: Cyrillic а (U+0430) in
        // password, Greek ο (U+03BF) in token, Cyrillic
        // е/о in secret.
        check(Gone("p\u0430ssword=" + v, v) &&
              Gone("t\u03BFken=" + v, v) &&
              Gone("s\u0435cr\u0435t=" + v, v),
            "mon1807d: homoglyph secret labels redacted");

        // 4. Combining mark / variation selector / tag
        // character inside the label word.
        check(Gone("pass\u0301word=" + v, v) &&
              Gone("pass\uFE0Fword=" + v, v) &&
              Gone("pass\U000E0077ord=" + v, v),
            "mon1807d: combining/VS/tag-split label redacted");

        // 5. Registered secret in base32 (upper, lower,
        // unpadded) and UTF-16LE/BE base64 (PowerShell
        // -EncodedCommand shape) leaked verbatim.
        LogRedactor.ClearKnownSecretsForTests();
        const string secret = "Plai" + "nSecretValue-12345";
        LogRedactor.RegisterKnownSecret(secret);
        string b32 = Base32(Encoding.UTF8.GetBytes(secret));
        check(Gone("paste " + b32 + " end", b32) &&
              Gone("paste " + b32.ToLowerInvariant() + " end",
                   b32.ToLowerInvariant()) &&
              Gone("paste " + b32.TrimEnd('=') + " end",
                   b32.TrimEnd('=')),
            "mon1807d: base32 registered secret redacted");
        // Short secret: its UTF-16 base64 is 32 chars, under
        // the 40-char opaque floor that incidentally caught
        // the long secret's form.
        const string shortSecret = "ShortKey-123";
        LogRedactor.RegisterKnownSecret(shortSecret);
        string u16le = Convert.ToBase64String(
            Encoding.Unicode.GetBytes(shortSecret));
        string u16be = Convert.ToBase64String(
            Encoding.BigEndianUnicode.GetBytes(shortSecret));
        check(Gone("powershell -enc " + u16le, u16le) &&
              Gone("paste " + u16be + " end", u16be),
            "mon1807d: UTF-16 base64 registered secret redacted");

        // 6. Registered secret pasted in fullwidth letters:
        // folding must not reassemble it in clear.
        var fw = new StringBuilder();
        foreach (char c in secret)
            fw.Append(c >= '!' && c <= '~'
                ? (char)(c + 0xFEE0) : c);
        check(!LogRedactor.Redact("paste " + fw + " end")
                  .Contains(secret),
            "mon1807d: fullwidth registered secret not reassembled");

        // 7. JSON secret-name context with a fullwidth key:
        // value-by-value redaction never saw the label.
        check(!LogRedactor.RedactJsonText(
                  "{\"ｐａｓｓｗｏｒｄ\":\"" + v + "\"}", false)
                  .Contains(v),
            "mon1807d: fullwidth JSON password key redacted");

        // 8. Backlog mon0507 flake class: a transient
        // mutex/read failure during PersistAuditSnapshot
        // dropped the dual-monitor snapshot permanently
        // (event batches queue+retry, the snapshot did
        // not), so the next session compared against a
        // stale/absent previous run. It must queue and
        // land on FlushPending; a newer snapshot that
        // lands first must not be overwritten by the
        // queued older one.
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1807d-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        BugMonitor.OverrideLogsDir = dir;
        var snapA = new JObject
        {
            ["host"] = "Excel", ["runId"] = "run-a",
            ["skippedAreas"] = new JArray(),
            ["findingCount"] = 0, ["truncated"] = false,
            ["findings"] = new JArray(),
            ["aggregates"] = new JObject()
        };
        BugMonitor.SimulateMutexFailureForTests = true;
        bool storedA = BugMonitor.PersistAuditSnapshot(snapA);
        BugMonitor.SimulateMutexFailureForTests = false;
        BugMonitor.FlushPending();
        JObject loaded = BugMonitor.LoadLastAuditSnapshot(
            "Excel");
        check(!storedA && loaded != null &&
              BugMonitor.SafeString(loaded["runId"]) == "run-a",
            "mon1807d: snapshot queues on transient failure, flush lands it");
        var snapB = (JObject)snapA.DeepClone();
        snapB["runId"] = "run-b";
        var snapC = (JObject)snapA.DeepClone();
        snapC["runId"] = "run-c";
        BugMonitor.SimulateMutexFailureForTests = true;
        BugMonitor.PersistAuditSnapshot(snapB);
        BugMonitor.SimulateMutexFailureForTests = false;
        BugMonitor.PersistAuditSnapshot(snapC);
        BugMonitor.FlushPending();
        loaded = BugMonitor.LoadLastAuditSnapshot("Excel");
        check(loaded != null &&
              BugMonitor.SafeString(loaded["runId"]) == "run-c",
            "mon1807d: newer snapshot supersedes queued older");

        // Guards: ordinary prose, Persian ZWNJ text and a
        // count assignment survive.
        check(LogRedactor.Redact("password policy is strong")
                  .Contains("strong") &&
              LogRedactor.Redact("می‌خواهم گزارش را ببینم")
                  .Contains("می‌خواهم") &&
              LogRedactor.Redact("total_tokens=3000")
                  .Contains("3000"),
            "mon1807d guard: prose/Persian/count preserved");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
