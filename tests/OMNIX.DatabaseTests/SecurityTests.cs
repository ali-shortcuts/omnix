using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Logging;
using OMNIX.Core.Security;

// Area-F security hardening tests: endpoint SSRF policy, path traversal,
// legacy plaintext-key migration, log redaction, knowledge-pack integrity.
// Pure logic only; DPAPI itself is Windows-only and covered by source review
// (SettingsManager: ProtectedData + DataProtectionScope.CurrentUser).
internal static class SecurityTests
{
    private static Action<bool, string, string> _check;

    private static void Check(bool condition, string name, string detail = null)
    {
        _check(condition, name, detail);
    }

    private static bool EndpointOk(string url, EndpointClass expected)
    {
        Uri uri; EndpointClass cls; EndpointError error;
        return EndpointPolicy.TryValidateCustomEndpoint(url, out uri, out cls, out error)
               && cls == expected;
    }

    private static bool EndpointBlocked(string url, EndpointError expected)
    {
        Uri uri; EndpointClass cls; EndpointError error;
        return !EndpointPolicy.TryValidateCustomEndpoint(url, out uri, out cls, out error)
               && error == expected;
    }

    public static void Run(Action<bool, string, string> check,
                           Action<object, object, string> eq)
    {
        _check = check;

        // --- Endpoint policy: local/LAN keep working (explicit user intent) ---
        Check(EndpointOk("http://localhost:11434/v1", EndpointClass.Loopback), "sec: ollama localhost http allowed");
        Check(EndpointOk("http://127.0.0.1:1234/v1", EndpointClass.Loopback), "sec: lm studio 127.0.0.1 http allowed");
        Check(EndpointOk("http://[::1]:8080/v1", EndpointClass.Loopback), "sec: ipv6 loopback http allowed");
        Check(EndpointOk("http://192.168.1.50:11434/v1", EndpointClass.PrivateLan), "sec: LAN 192.168 http allowed");
        Check(EndpointOk("http://10.0.0.5:8080/v1", EndpointClass.PrivateLan), "sec: LAN 10.x http allowed");
        Check(EndpointOk("http://172.16.0.9:8080/v1", EndpointClass.PrivateLan), "sec: LAN 172.16 http allowed");
        Check(EndpointOk("http://100.101.102.103:11434/v1", EndpointClass.PrivateLan), "sec: tailscale CGNAT http allowed");
        Check(EndpointOk("http://my-pc.local:1234/v1", EndpointClass.PrivateLan), "sec: mDNS .local http allowed");
        Check(EndpointOk("http://office-pc:8080/v1", EndpointClass.PrivateLan), "sec: intranet name http allowed");
        Check(EndpointOk("https://api.example.com/v1", EndpointClass.Public), "sec: public https allowed");
        Check(EndpointOk("https://172.32.0.9/v1", EndpointClass.Public), "sec: 172.32 is public, https ok");

        // --- Endpoint policy: metadata / link-local always blocked ---
        foreach (string url in new[]
        {
            "http://169.254.169.254/latest/meta-data/",
            "https://169.254.169.254/v1",
            "http://169.254.170.2/v1",
            "http://metadata.google.internal/computeMetadata/v1/",
            "https://metadata.goog/v1",
            "http://metadata/v1",
            "http://2852039166/v1",              // 169.254.169.254 as integer
            "http://0xa9fea9fe/v1",              // hex
            "http://0251.0376.0251.0376/v1",     // octal dotted
            "http://[::ffff:169.254.169.254]/v1",
            "http://[fd00:ec2::254]/v1",
            "http://[fe80::1]/v1",
            "http://100.100.100.200/v1",
            "http://0.0.0.0:8080/v1",
            "http://sub.metadata.google.internal/v1"
        })
            Check(EndpointBlocked(url, EndpointError.MetadataBlocked),
                "sec: metadata blocked " + url);

        // --- Endpoint policy: scheme / secret embedding / public http ---
        Check(EndpointBlocked("http://api.example.com/v1", EndpointError.HttpsRequired),
            "sec: public http refused");
        Check(EndpointBlocked("ftp://localhost/v1", EndpointError.InvalidUrl), "sec: ftp scheme refused");
        Check(EndpointBlocked("file:///etc/passwd", EndpointError.InvalidUrl), "sec: file scheme refused");
        Check(EndpointBlocked("javascript:alert(1)", EndpointError.InvalidUrl), "sec: javascript scheme refused");
        Check(EndpointBlocked("localhost:11434/v1", EndpointError.InvalidUrl), "sec: schemeless refused");
        Check(EndpointBlocked("", EndpointError.Empty), "sec: empty endpoint refused");
        Check(EndpointBlocked("https://user:" + "pass@api.example.com/v1", EndpointError.EmbeddedSecret),
            "sec: userinfo refused");
        Check(EndpointBlocked("https://api.example.com/v1?key=abc", EndpointError.EmbeddedSecret),
            "sec: query refused");
        Check(EndpointBlocked("https://api.example.com/v1#frag", EndpointError.EmbeddedSecret),
            "sec: fragment refused");
        Check(EndpointBlocked("https://api.example.com/" + new string('a', 2100), EndpointError.InvalidUrl),
            "sec: overlong URL refused");

        // --- Path policy: model-supplied picture paths ---
        Check(PathPolicy.ValidateModelLocalPath(@"C:\Pictures\chart.png") == null, "sec: picture local path ok");
        Check(PathPolicy.ValidateModelLocalPath(@"D:/pics/a b.jpg") == null, "sec: picture forward slashes ok");
        foreach (string bad in new[]
        {
            @"\\server\share\pic.png", @"\\?\C:\pic.png", @"\\.\C:\pic.png",
            @"C:\pics\..\secret.png", @"C:\pics\.\pic.png", @"C:pic.png",
            @"pics\pic.png", @"C:\pics\pic.png:hidden", @"C:\pics\NUL.png",
            @"C:\pics\con.jpg", @"C:\pics \pic.png", @"C:\pics.\pic.png",
            "https://example.com/pic.png", @"C:\pics\*.png", "%USERPROFILE%\\pic.png"
        })
            Check(PathPolicy.ValidateModelLocalPath(bad) != null, "sec: picture path refused " + bad);

        // --- Path policy: user-picked export paths (UNC ok, device/ADS not) ---
        Check(PathPolicy.ValidateUserPickedExportPath(@"C:\Users\a\report.json", ".json") == null,
            "sec: export local ok");
        Check(PathPolicy.ValidateUserPickedExportPath(@"\\nas\share\report.json", ".json") == null,
            "sec: export UNC user-picked ok");
        foreach (string bad in new[]
        {
            @"\\.\C:\report.json", @"\\?\C:\report.json", @"C:\a\report.json:ads",
            @"C:\a\..\report.json", @"C:\a\NUL.json", @"C:\a\report.txt",
            @"relative\report.json", @"\\nas\share", ""
        })
            Check(PathPolicy.ValidateUserPickedExportPath(bad, ".json") != null,
                "sec: export path refused " + bad);
        Check(PathPolicy.IsWithinDirectory(@"C:\OMNIX\temp", @"C:\OMNIX\temp\a.png"),
            "sec: within-directory true");
        Check(!PathPolicy.IsWithinDirectory(@"C:\OMNIX\temp", @"C:\OMNIX\temp\..\secret.png"),
            "sec: within-directory traversal refused");
        Check(!PathPolicy.IsWithinDirectory(@"C:\OMNIX\temp", @"C:\OMNIX\temp2\a.png"),
            "sec: within-directory prefix-sibling refused");

        // --- Legacy plaintext key migration (pure JSON side) ---
        bool found;
        var legacy = LegacyKeyMigration.ExtractPlaintextKeys(JObject.Parse(
            "{\"settings\":{\"CustomProvider\":{\"BaseUrl\":\"https://x.example/v1\",\"apiKey\":\"sk-legacy-custom\"}}," +
            "\"apiKeys\":{\"groq\":\"gsk" + "_legacy\",\"empty\":\"\"}}"), out found);
        Check(found && legacy.Count == 2 && legacy["custom"] == "sk-legacy-custom" &&
              legacy["groq"] == "gsk" + "_legacy", "sec: legacy plaintext keys extracted for DPAPI migration");
        var none = LegacyKeyMigration.ExtractPlaintextKeys(JObject.Parse(
            "{\"settings\":{},\"protectedKeys\":{\"groq\":\"base64blob\"}}"), out found);
        Check(!found && none.Count == 0, "sec: protected-only settings need no migration");
        LegacyKeyMigration.ExtractPlaintextKeys(JObject.Parse("{\"apiKeys\":{}}"), out found);
        Check(found, "sec: empty legacy field still flagged for purge re-save");

        // --- Log redaction: keys never persist ---
        foreach (string dirty in new[]
        {
            "Authorization: ApiKey abcdefgh12345678",
            "Authorization: Basic dXNlcjpwYXNz",
            "GET https://user:" + "secretpass@api.example.com/v1",
            "\"key\": \"abcdefgh12345678\"",
            "x-api-key: abcdefgh12345678",
            "apiKey=abcdefgh12345678"
        })
        {
            string clean = LogRedactor.Redact(dirty);
            Check(!clean.Contains("abcdefgh12345678") && !clean.Contains("secretpass") &&
                  !clean.Contains("dXNlcjpwYXNz"), "sec: redacted: " + dirty.Split(' ')[0], clean);
        }

        // --- Knowledge pack integrity caps + fuzz ---
        var bundled = KnowledgePack.BundledPack();
        string good = bundled.Serialize();
        Check(KnowledgePack.Parse(good) != null, "sec: bundled pack still parses under caps");
        Check(KnowledgePack.Parse(good + new string(' ', KnowledgePack.MaxPackChars)) == null,
            "sec: oversized pack rejected");
        Check(KnowledgePack.Parse("{\"version\":\"1.0.0\",\"recipes\":[],\"checksum\":\"zz\"}") == null,
            "sec: non-hex checksum rejected");
        Check(KnowledgePack.Parse("{\"version\":\"99999.0.0\",\"recipes\":[]}") == null,
            "sec: absurd version component rejected");

        var manyRecipes = new StringBuilder("{\"version\":\"2.0.0\",\"recipes\":[");
        for (int i = 0; i <= KnowledgePack.MaxRecipes; i++)
        {
            if (i > 0) manyRecipes.Append(',');
            manyRecipes.Append("{\"hash\":\"h").Append(i).Append("\"}");
        }
        manyRecipes.Append("]}");
        Check(KnowledgePack.Parse(manyRecipes.ToString()) == null,
            "sec: recipe-count cap enforced");

        var manyDefaults = new StringBuilder("{\"version\":\"2.0.0\",\"recipes\":[],\"templateDefaults\":{");
        for (int i = 0; i <= KnowledgePack.MaxTemplateDefaults; i++)
        {
            if (i > 0) manyDefaults.Append(',');
            manyDefaults.Append("\"k").Append(i).Append("\":\"v\"");
        }
        manyDefaults.Append("}}");
        Check(KnowledgePack.Parse(manyDefaults.ToString()) == null,
            "sec: template-defaults cap enforced");
        Check(KnowledgePack.Parse(
            "{\"version\":\"2.0.0\",\"recipes\":[],\"templateDefaults\":{\"k\":\"" +
            new string('v', KnowledgePack.MaxDefaultValueChars + 1) + "\"}}") == null,
            "sec: default value length cap enforced");
        Check(KnowledgePack.Parse(
            "{\"version\":\"2.0.0\",\"recipes\":[{\"hash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}," +
            "{\"hash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}]}") == null,
            "sec: duplicate recipe hashes rejected");

        // Malformed-pack fuzz: none of these may throw; all must reject or
        // parse to a checksum-invalid pack that TryUpdate refuses.
        string[] fuzz =
        {
            "", " ", "null", "[]", "{}", "{\"version\":1,\"recipes\":[]}",
            "{\"version\":\"1.0.0\",\"recipes\":[null]}",
            "{\"version\":\"1.0.0\",\"recipes\":[{\"successCount\":99999999999999999999}]}",
            "{\"version\":\"1.0.0\",\"recipes\":[{\"successCount\":-5,\"entities\":\"x\"}]}",
            "{\"version\":\"1.0.0\",\"recipes\":[],\"templateDefaults\":{\"k\":123}}",
            "{\"version\":\"1.0.0\",\"recipes\":[],\"templateDefaults\":[]}",
            "{\"version\":\"1..0\",\"recipes\":[]}",
            "{\"version\":\"1.0.0\",\"recipes\":[" + new string('[', 200) + new string(']', 200) + "]}",
            good.Substring(0, good.Length / 2),
            // Tampered version: checksum must fail whatever the
            // bundled pack version is (1.2.0 -> 1.3.0 bump made
            // the old literal replace a no-op good pack).
            good.Replace("\"" + bundled.Version + "\"",
                "\"" + bundled.Version + "9\"")
        };
        foreach (string input in fuzz)
        {
            bool threw = false;
            KnowledgePack pack = null;
            try { pack = KnowledgePack.Parse(input); }
            catch { threw = true; }
            Check(!threw && (pack == null || !pack.VerifyChecksum()),
                "sec: fuzz pack safely rejected/unverified: " +
                (input.Length <= 40 ? input : input.Substring(0, 40) + "..."));
        }

        // Huge counts clamp instead of throwing/overflowing merges.
        var huge = KnowledgePack.Parse(
            "{\"version\":\"2.0.0\",\"generatedUtc\":\"2026-12-21T00:00:00Z\",\"recipes\":[{\"hash\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"successCount\":9999999999,\"entities\":[{\"key\":\"items\",\"fields\":[{\"key\":\"id\",\"type\":\"id\"}]}]}]}");
        Check(huge != null && huge.Recipes[0].SuccessCount == 1000000,
            "sec: huge recipe count clamped");

        // TryUpdate refuses metadata / credentialed pack URLs before fetching.
        KnowledgePack merged; string error;
        bool fetched = false;
        Check(!KnowledgePack.TryUpdate("https://169.254.169.254/pack.json", bundled,
                url => { fetched = true; return good; }, out merged, out error) && !fetched,
            "sec: pack fetch to metadata address refused pre-fetch");
        Check(!KnowledgePack.TryUpdate("https://user:" + "pass@example.com/pack.json", bundled,
                url => { fetched = true; return good; }, out merged, out error) && !fetched,
            "sec: pack fetch with embedded credentials refused pre-fetch");
    }
}
