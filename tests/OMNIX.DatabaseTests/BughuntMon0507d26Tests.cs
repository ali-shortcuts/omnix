using System;
using System.Diagnostics;
using System.Text;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 05:07. Backlog: unpadded
// per-chunk base64 known-secret forms, chunk sizes
// outside {1,2,4,5,7,8,10,14,16,20,28,32,40,56,64}
// (11/50/...), astral \u{1F600} escape forms.
// Root class: chunked-base64 must be detected by
// decoding candidate chunk sequences/segmentations
// and comparing against registered forms, not by
// enumerating chunk sizes at registration.
internal static class BughuntMon0507d26Tests
{
    private static bool Gone(string text, string needle)
    {
        return !LogRedactor.Redact(text).Contains(needle);
    }

    private static string Chunked(string secret, int chunk,
        string separator, bool padded, bool urlSafe)
    {
        byte[] raw = Encoding.UTF8.GetBytes(secret);
        var sb = new StringBuilder();
        for (int at = 0; at < raw.Length; at += chunk)
        {
            if (sb.Length > 0) sb.Append(separator);
            string part = Convert.ToBase64String(raw, at,
                Math.Min(chunk, raw.Length - at));
            if (!padded) part = part.TrimEnd('=');
            if (urlSafe)
                part = part.Replace('+', '-')
                           .Replace('/', '_');
            sb.Append(part);
        }
        return sb.ToString();
    }

    public static void Run(Action<bool, string> check)
    {
        LogRedactor.ClearKnownSecretsForTests();
        string longSecret = "";
        for (int i = 0; i < 8; i++)
            longSecret += "Zq9Xw8Er7Ty6Ui5Op";
        LogRedactor.RegisterKnownSecret(longSecret);

        // 1. Backlog: padded per-chunk sizes outside the
        // registered set leaked verbatim.
        bool sizesOk = true;
        foreach (int chunk in new[] { 11, 13, 17, 50, 100 })
        {
            string form = Chunked(longSecret, chunk, "",
                true, false);
            if (!Gone("paste " + form + " end",
                      form.Substring(0, 12)))
                sizesOk = false;
        }
        check(sizesOk,
            "mon0507d26: chunked b64 sizes 11/13/17/50/100");
        string sep11 = Chunked(longSecret, 11, "\n",
            true, false);
        check(Gone("paste\n" + sep11 + "\nend",
                   sep11.Substring(0, 8)) &&
              LogRedactor.ContainsKnownSecret(sep11),
            "mon0507d26: chunked b64 size11 separated");

        // 2. Backlog: unpadded per-chunk forms (padding
        // stripped per chunk, not only at the very end)
        // leaked at every chunk size, registered or not.
        bool unpaddedOk = true;
        foreach (int chunk in new[] { 5, 11, 50 })
        {
            string form = Chunked(longSecret, chunk, "",
                false, false);
            if (!Gone("paste " + form + " end",
                      form.Substring(0, 12)) ||
                !LogRedactor.ContainsKnownSecret(form))
                unpaddedOk = false;
        }
        check(unpaddedOk,
            "mon0507d26: unpadded chunked b64 5/11/50");
        string sepUnpadded = Chunked(longSecret, 11, " ",
            false, false);
        string jsonChunks = "[\"" + Chunked(longSecret, 11,
            "\",\"", false, false) + "\"]";
        check(Gone("paste " + sepUnpadded + " end",
                   sepUnpadded.Substring(0, 8)) &&
              Gone("paste " + jsonChunks + " end",
                   jsonChunks.Substring(2, 8)),
            "mon0507d26: unpadded chunks separated/json");
        LogRedactor.ClearKnownSecretsForTests();

        // URL-safe unpadded chunks (secret whose chunks
        // really carry + and / in standard form).
        string urlSecret = "~~??>>";
        for (int i = 0; i < 4; i++)
            urlSecret += "Ab3dEf7hJk9mNp2q";
        LogRedactor.RegisterKnownSecret(urlSecret);
        string urlForm = Chunked(urlSecret, 11, "",
            false, true);
        check((urlForm.Contains("-") ||
               urlForm.Contains("_")) &&
              Gone("paste " + urlForm + " end",
                   urlForm.Substring(0, 10)),
            "mon0507d26: urlsafe unpadded chunked b64");
        LogRedactor.ClearKnownSecretsForTests();

        // FP guards: chunked base64 of something else,
        // ordinary prose and key=value audit text intact.
        LogRedactor.RegisterKnownSecret(longSecret);
        string other = Chunked(
            "completely different public text value!!",
            11, " ", false, false);
        string prose = "the quick brown fox jumps over " +
            "the lazy dog ratio=4.52 status=ok count=17";
        check(LogRedactor.Redact("note " + other + " end")
                  .Contains(other.Substring(0, 12)) &&
              LogRedactor.Redact(prose).Contains("quick") &&
              !LogRedactor.ContainsKnownSecret(prose),
            "mon0507d26 guard: other b64/prose intact");
        LogRedactor.ClearKnownSecretsForTests();

        // 3. Backlog: astral code-point escapes. The
        // split pattern iterated UTF-16 surrogates, so
        // \u{1F600} / &#128512; / \U0001F600 / U+1F600 /
        // CSS forms of a surrogate pair leaked, and the
        // prefilter counted the pair as two missing
        // characters against one introducer.
        string astral = "Ab3d\U0001F600Ef7hJk9mNp";
        LogRedactor.RegisterKnownSecret(astral);
        string[] astralForms =
        {
            "Ab3d\\u{1F600}Ef7hJk9mNp",
            "Ab3d\\u{01f600}Ef7hJk9mNp",
            "Ab3d&#128512;Ef7hJk9mNp",
            "Ab3d&#x1F600;Ef7hJk9mNp",
            "Ab3d\\U0001F600Ef7hJk9mNp",
            "Ab3dU+1F600Ef7hJk9mNp",
            "Ab3d\\1f600 Ef7hJk9mNp",
            "Ab3d\\ud83d\\ude00Ef7hJk9mNp",
        };
        bool astralOk = true;
        foreach (string form in astralForms)
            if (!Gone("key " + form + " end", form) ||
                !LogRedactor.ContainsKnownSecret(form))
                astralOk = false;
        check(astralOk,
            "mon0507d26: astral escape forms redacted");
        var allBrace = new StringBuilder();
        foreach (int cp in new[]
                 { 65, 98, 51, 100, 0x1F600, 69, 102, 55,
                   104, 74, 107, 57, 109, 78, 112 })
            allBrace.Append("\\u{")
                .Append(cp.ToString("x")).Append('}');
        check(Gone("key " + allBrace + " end",
                   allBrace.ToString()),
            "mon0507d26: full astral brace-escape split");
        check(LogRedactor.Redact(
                  "emoji \\u{1F600} and &#128512; here")
                  .Contains("\\u{1F600}"),
            "mon0507d26 guard: lone astral escape intact");
        LogRedactor.ClearKnownSecretsForTests();

        // 4. Cap + perf: at 512 primaries the oldest
        // primary's chunked forms (never registered as
        // forms) must still be caught by decoding, and
        // ordinary audit text must stay fast.
        string first = "capfirst-key-0000-0123456789abcd";
        LogRedactor.RegisterKnownSecret(first);
        for (int i = 1; i < LogRedactor.MaxKnownSecrets; i++)
            LogRedactor.RegisterKnownSecret(
                "capwave-" + i.ToString("D4") + "-0123456789");
        string firstChunk11 = Chunked(first, 11, "",
            true, false);
        string firstUnpadded5 = Chunked(first, 5, "",
            false, false);
        string capped = LogRedactor.Redact("paste " +
            firstChunk11 + " and " + firstUnpadded5 +
            " end");
        check(!capped.Contains(firstChunk11) &&
              !capped.Contains(firstUnpadded5),
            "mon0507d26: 512 primaries chunked decode");
        var audit = new StringBuilder();
        for (int i = 0; i < 5; i++)
            audit.Append("ratio=4.52 status=ok count=")
                 .Append(i)
                 .Append(" host=excel operation=save " +
                         "duration=12ms result=success\n");
        var watch = Stopwatch.StartNew();
        string cleaned = LogRedactor.Redact(
            audit.ToString());
        watch.Stop();
        check(cleaned.Contains("status=ok") &&
              watch.ElapsedMilliseconds < 10000,
            "mon0507d26: audit redact perf " +
            watch.ElapsedMilliseconds + "ms");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
