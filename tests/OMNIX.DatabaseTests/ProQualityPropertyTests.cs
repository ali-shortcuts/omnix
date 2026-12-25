using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;

// Professional-quality lane: seeded property-based / fuzz invariants.
// Example-based tests prove the cases we thought of; these prove laws that
// must hold for *every* input in a class (round-trips, idempotence,
// chunking-invariance, never-throw parsers, secret never survives).
// Deterministic seeds: a failure reproduces exactly, and the failing input
// is printed in the check detail so it can become a regression example.
internal static class ProQualityPropertyTests
{
    private static Action<bool, string, string> _check;

    private static void Check(bool condition, string name, string detail = null)
    {
        _check(condition, name, detail);
    }

    public static void Run(Action<bool, string, string> check)
    {
        _check = check;
        JalaliRoundTripProperty();
        JalaliGarbageNeverThrowsProperty();
        NormalizeDigitsProperty();
        ProviderJsonMutationProperty();
        SseChunkingInvarianceProperty();
        SseGarbageBoundedProperty();
        SpecMutationNeverThrowsProperty();
        RedactorSecretNeverSurvivesProperty();
    }

    private static string PersianDigits(string ascii)
    {
        var sb = new StringBuilder(ascii.Length);
        foreach (char c in ascii)
            sb.Append(c >= '0' && c <= '9' ? (char)('۰' + (c - '0')) : c);
        return sb.ToString();
    }

    private static void JalaliRoundTripProperty()
    {
        var rng = new Random(20261224);
        string bad = null;
        for (int i = 0; i < 2000 && bad == null; i++)
        {
            int y = 1200 + rng.Next(401);
            int m = 1 + rng.Next(12);
            int d = 1 + rng.Next(JalaliCalendar.DaysInMonth(y, m));
            DateTime g = JalaliCalendar.ToGregorian(y, m, d);
            int y2, m2, d2;
            JalaliCalendar.FromGregorian(g, out y2, out m2, out d2);
            if (y2 != y || m2 != m || d2 != d)
                bad = "gregorian roundtrip " + y + "/" + m + "/" + d +
                      " -> " + y2 + "/" + m2 + "/" + d2;
            string formatted = JalaliCalendar.Format(y, m, d);
            int y3, m3, d3;
            if (!JalaliCalendar.TryParse(formatted, out y3, out m3, out d3) ||
                y3 != y || m3 != m || d3 != d)
                bad = "format/parse roundtrip " + formatted;
            int y4, m4, d4;
            if (!JalaliCalendar.TryParse(PersianDigits(formatted), out y4, out m4, out d4) ||
                y4 != y || m4 != m || d4 != d)
                bad = "persian-digit parse " + PersianDigits(formatted);
            // AddDays / DaysBetween are inverse laws.
            int offset = rng.Next(-300, 301);
            int ay, am, ad;
            try
            {
                JalaliCalendar.AddDays(y, m, d, offset, out ay, out am, out ad);
                if (JalaliCalendar.IsValid(ay, am, ad) &&
                    JalaliCalendar.DaysBetween(y, m, d, ay, am, ad) != offset)
                    bad = "add/daysbetween inverse " + y + "/" + m + "/" + d +
                          " offset " + offset;
            }
            catch (ArgumentOutOfRangeException)
            {
                // Only acceptable at the supported-range edge (1200..1600).
                if (y > 1201 && y < 1599)
                    bad = "AddDays threw away from range edge " + y + "/" + m + "/" + d;
            }
        }
        Check(bad == null, "property: jalali round-trips (2000 seeded)", bad);
    }

    private static void JalaliGarbageNeverThrowsProperty()
    {
        var rng = new Random(1403);
        const string alphabet = "0123456789/-. abcXYZ۰۱۲۳۴۵۶۷۸۹\t";
        string bad = null;
        for (int i = 0; i < 5000 && bad == null; i++)
        {
            int len = rng.Next(0, 20);
            var sb = new StringBuilder(len);
            for (int j = 0; j < len; j++) sb.Append(alphabet[rng.Next(alphabet.Length)]);
            string s = sb.ToString();
            try
            {
                int y, m, d;
                if (JalaliCalendar.TryParse(s, out y, out m, out d) &&
                    !JalaliCalendar.IsValid(y, m, d))
                    bad = "accepted invalid date from: " + s;
            }
            catch (Exception ex)
            {
                bad = "threw " + ex.GetType().Name + " on: " + s;
            }
        }
        Check(bad == null, "property: jalali TryParse never throws, never accepts invalid", bad);
    }

    private static void NormalizeDigitsProperty()
    {
        var rng = new Random(99);
        string bad = null;
        for (int i = 0; i < 2000 && bad == null; i++)
        {
            int len = rng.Next(0, 40);
            var sb = new StringBuilder(len);
            for (int j = 0; j < len; j++) sb.Append((char)rng.Next(0x20, 0x2FFF));
            string s = sb.ToString();
            string once = JalaliCalendar.NormalizeDigits(s);
            string twice = JalaliCalendar.NormalizeDigits(once);
            if (once.Length != s.Length) bad = "length changed";
            else if (once != twice) bad = "not idempotent";
            else if (once.Any(c => (c >= '۰' && c <= '۹') ||
                                    (c >= '٠' && c <= '٩') ||
                                    (c >= '０' && c <= '９')))
                bad = "non-ascii digit survived";
        }
        Check(bad == null, "property: NormalizeDigits idempotent, length-preserving", bad);
    }

    private static string Mutate(Random rng, string s)
    {
        var chars = s.ToCharArray();
        int edits = 1 + rng.Next(4);
        const string pool = "{}[]\",:0123456789truefalsn\\/ \n\t";
        for (int e = 0; e < edits && chars.Length > 0; e++)
        {
            int at = rng.Next(chars.Length);
            switch (rng.Next(3))
            {
                case 0: chars[at] = pool[rng.Next(pool.Length)]; break;
                case 1: chars[at] = ' '; break;
                default:
                    var list = new List<char>(chars);
                    list.Insert(at, pool[rng.Next(pool.Length)]);
                    chars = list.ToArray();
                    break;
            }
        }
        return new string(chars);
    }

    private static void ProviderJsonMutationProperty()
    {
        const string valid =
            "{\"id\":\"x\",\"choices\":[{\"message\":{\"content\":\"سلام\"}}]," +
            "\"usage\":{\"total_tokens\":42},\"ok\":true,\"items\":[1,2.5,null]}";
        var rng = new Random(4242);
        string bad = null;
        for (int i = 0; i < 3000 && bad == null; i++)
        {
            string mutated = Mutate(rng, valid);
            try
            {
                var obj = ProviderProtocol.ParseObjectBounded(mutated);
                if (obj == null) bad = "returned null for: " + mutated;
            }
            catch (JsonException) { /* the one allowed failure mode */ }
            catch (Exception ex)
            {
                bad = "threw " + ex.GetType().Name + " for: " + mutated;
            }
        }
        Check(bad == null,
            "property: provider JSON parser only ever throws JsonException (3000 mutations)",
            bad);

        // Depth bomb must be a catchable rejection, never a stack overflow.
        string bomb = new string('[', 5000) + new string(']', 5000);
        bool rejected = false;
        try { ProviderProtocol.ParseTokenBounded(bomb); }
        catch (JsonException) { rejected = true; }
        Check(rejected, "property: JSON depth bomb rejected catchably");
    }

    // A stream that returns at most N bytes per Read: network chunking must
    // never change what the SSE parser sees (classic streaming bug class).
    private sealed class TrickleStream : Stream
    {
        private readonly MemoryStream _inner;
        private readonly int _max;
        public TrickleStream(byte[] bytes, int max)
        {
            _inner = new MemoryStream(bytes);
            _max = max;
        }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            return _inner.Read(buffer, offset, Math.Min(count, _max));
        }
        public override long Seek(long o, SeekOrigin l) { throw new NotSupportedException(); }
        public override void SetLength(long v) { throw new NotSupportedException(); }
        public override void Write(byte[] b, int o, int c) { throw new NotSupportedException(); }
    }

    private static void SseChunkingInvarianceProperty()
    {
        string payload =
            ": keepalive\r\n" +
            "event: message\r\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"سلام \"}}]}\r\n\r\n" +
            "data: {\"choices\":\n" +
            "data: [{\"delta\":{\"content\":\"دنیا\"}}]}\n\n" +
            "id: 7\nretry: 100\n" +
            "data: [DONE]\n\n";
        byte[] bytes = Encoding.UTF8.GetBytes(payload);
        List<string> whole = SseLineReader
            .ReadDataLines(new MemoryStream(bytes), CancellationToken.None).ToList();
        string bad = null;
        foreach (int chunk in new[] { 1, 2, 3, 5, 7, 64 })
        {
            List<string> trickled = SseLineReader
                .ReadDataLines(new TrickleStream(bytes, chunk), CancellationToken.None)
                .ToList();
            if (!whole.SequenceEqual(trickled))
                bad = "chunk size " + chunk + " changed events: [" +
                      string.Join(" | ", trickled) + "]";
        }
        Check(whole.Count == 3, "property: sse fixture yields 3 events",
            "got " + whole.Count);
        Check(bad == null, "property: sse parsing is chunking-invariant", bad);
    }

    private static void SseGarbageBoundedProperty()
    {
        var rng = new Random(777);
        string bad = null;
        for (int i = 0; i < 500 && bad == null; i++)
        {
            int lines = rng.Next(0, 60);
            var sb = new StringBuilder();
            for (int j = 0; j < lines; j++)
            {
                switch (rng.Next(5))
                {
                    case 0: sb.Append("data: {\"x\":").Append(rng.Next(100)).Append("}\n"); break;
                    case 1: sb.Append("data: partial{\n"); break;
                    case 2: sb.Append(": comment\n"); break;
                    case 3: sb.Append("\n"); break;
                    default: sb.Append("garbage line ").Append(rng.Next(1000)).Append("\n"); break;
                }
            }
            byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
            try
            {
                var events = SseLineReader
                    .ReadDataLines(new MemoryStream(bytes), CancellationToken.None)
                    .ToList();
                if (events.Count > lines) bad = "more events than lines";
                else if (events.Any(e => e.Length == 0 || e != e.Trim()))
                    bad = "empty/untrimmed event emitted";
            }
            catch (Exception ex)
            {
                bad = "threw " + ex.GetType().Name;
            }
        }
        Check(bad == null, "property: sse garbage bounded, never throws (500 streams)", bad);
    }

    private static void SpecMutationNeverThrowsProperty()
    {
        const string valid =
            "{\"title\":\"Shop\",\"language\":\"en\",\"capacity\":200,\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"fee\",\"label\":\"Fee\",\"type\":\"money\",\"total\":true}]," +
            "\"rows\":[{\"name\":\"Sample\",\"fee\":1000}]}]}";
        var rng = new Random(31337);
        string bad = null;
        for (int i = 0; i < 2000 && bad == null; i++)
        {
            string mutated = Mutate(rng, valid);
            try
            {
                List<string> errors;
                var spec = DatabaseSpecParser.Parse(mutated, out errors);
                if (spec == null && (errors == null || errors.Count == 0))
                    bad = "rejected without explanation: " + mutated;
            }
            catch (Exception ex)
            {
                bad = "threw " + ex.GetType().Name + " for: " + mutated;
            }
        }
        Check(bad == null,
            "property: spec parser never throws; rejection always explained (2000 mutations)",
            bad);
    }

    private static void RedactorSecretNeverSurvivesProperty()
    {
        var rng = new Random(2026);
        string bad = null;
        for (int i = 0; i < 200 && bad == null; i++)
        {
            string secret = "sk-proq-" + rng.Next(100000000, 999999999) + "-" +
                            rng.Next(100000, 999999);
            LogRedactor.RegisterKnownSecret(secret);
            string[] templates =
            {
                "key=" + secret,
                "Authorization: Bearer " + secret,
                "{\"api_key\":\"" + secret + "\"}",
                "failed with " + secret + " at provider",
                secret
            };
            foreach (string text in templates)
            {
                string redacted = LogRedactor.Redact(text);
                if (redacted.Contains(secret))
                    bad = "secret survived in: " + text;
                string exported = LogRedactor.RedactForExport(text);
                if (exported.Contains(secret))
                    bad = "secret survived export in: " + text;
            }
        }
        Check(bad == null,
            "property: registered secret never survives redaction (200 secrets x 5 shapes)",
            bad);
    }
}
