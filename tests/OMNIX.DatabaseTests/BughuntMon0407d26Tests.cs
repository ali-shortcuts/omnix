using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 04:07: backlog YAML
// block-scalar + chunked-base64 secret forms, fresh
// probe of label/evidence variants.
internal static class BughuntMon0407d26Tests
{
    private static bool Gone(string text, string needle)
    {
        return !LogRedactor.Redact(text).Contains(needle);
    }

    public static void Run(Action<bool, string> check)
    {
        LogRedactor.ClearKnownSecretsForTests();

        // Backlog 1: YAML block scalars. The value sits
        // on following indented lines; the label line
        // carries only | / > (+ chomping/indent/comment).
        check(Gone("password: |\n  hunter2xyz\nnext: ok",
                   "hunter2xyz"),
            "mon0407d26: YAML literal block redacted");
        check(Gone("api_key: >-\n  hunter2xyz\nnext: ok",
                   "hunter2xyz"),
            "mon0407d26: YAML folded block redacted");
        check(Gone("secret: |2\n   hunter2xyz\nnext: ok",
                   "hunter2xyz"),
            "mon0407d26: YAML indent-indicator block");
        check(Gone("password: | # the key\n  hunter2xyz",
                   "hunter2xyz"),
            "mon0407d26: YAML block with comment");
        check(Gone("password: |\n  line1secret\n" +
                   "  line2secret\nnext: visible",
                   "line2secret") &&
              LogRedactor.Redact(
                  "password: |\n  line1secret\n" +
                  "  line2secret\nnext: visible")
                  .Contains("next: visible"),
            "mon0407d26: YAML block all lines, dedent kept");
        check(Gone("  password: >+\r\n    hunter2xyz\r\n" +
                   "  next: ok", "hunter2xyz"),
            "mon0407d26: YAML nested CRLF block");
        check(LogRedactor.Redact(
                  "description: |\n  hello world\nnext: ok")
                  .Contains("hello world"),
            "mon0407d26 guard: plain YAML block intact");

        // Backlog 2: chunked base64 of a registered
        // secret. (a) MIME/PEM wrap of a long secret:
        // its base64 form exceeds the 128-char split
        // cap, so wrapped lines leaked. (b) per-chunk
        // padded base64 (8-byte chunks) joined.
        const string secret = "Zq9X" + "w8Er7Ty6Ui5Op";
        LogRedactor.RegisterKnownSecret(secret);
        check(Gone("x WnE5WHc4 RXI3VHk2V\nWk1T3A= y",
                   "WnE5WHc4"),
            "mon0407d26 guard: short chunked b64 redacted");
        check(Gone("x WnE5WHc4RXI= N1R5NlVpNU8= cA== y",
                   "WnE5WHc4RXI"),
            "mon0407d26: per-chunk padded b64 redacted");
        LogRedactor.ClearKnownSecretsForTests();
        string longSecret = "";
        for (int i = 0; i < 8; i++) longSecret += secret;
        LogRedactor.RegisterKnownSecret(longSecret);
        string wrapped =
            "WnE5WHc4RXI3VHk2VWk1T3BacTlYdzhFcjdUeTZVaTVPcFpxOVh3OEVyN1R5NlVp\n" +
            "NU9wWnE5WHc4RXI3VHk2VWk1T3BacTlYdzhFcjdUeTZVaTVPcFpxOVh3OEVyN1R5\n" +
            "NlVpNU9wWnE5WHc4RXI3VHk2VWk1T3BacTlYdzhFcjdUeTZVaTVPcA==";
        check(Gone("paste\n" + wrapped + "\nend",
                   "WnE5WHc4RXI3") &&
              LogRedactor.ContainsKnownSecret(wrapped),
            "mon0407d26: wrapped long b64 redacted");
        LogRedactor.ClearKnownSecretsForTests();

        // Fresh labels.
        check(Gone("if password == \"hunter2xyz\" deny",
                   "hunter2xyz"),
            "mon0407d26: password == label redacted");
        check(Gone("token === hunter2xyz", "hunter2xyz") &&
              Gone("token !== hunter2xyz", "hunter2xyz"),
            "mon0407d26: token ===/!== label redacted");
        check(Gone("password is hunter2xyz today",
                   "hunter2xyz"),
            "mon0407d26: password is label redacted");
        check(Gone("<password><![CDATA[hunter2xyz]]>" +
                   "</password>", "hunter2xyz"),
            "mon0407d26: XML CDATA secret redacted");
        check(Gone("{\"pass\\u0077ord\":\"hunter2xyz\"}",
                   "hunter2xyz"),
            "mon0407d26: escaped JSON key redacted");
        check(Gone("ｐａｓｓｗｏｒｄ：hunter2xyz",
                   "hunter2xyz"),
            "mon0407d26: fullwidth label redacted");
        check(Gone("pass\u200bword: hunter2xyz",
                   "hunter2xyz"),
            "mon0407d26: zero-width label redacted");
        check(LogRedactor.Redact("count == 42 and name is bob")
                  .Contains("count == 42"),
            "mon0407d26 guard: plain ==/is intact");

        // Fresh evidence identity spellings.
        check(BugMonitor.AuditFindingIdentity(
                  new JObject { ["v"] = null }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["v"] = "null" }) &&
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["v"] = null }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["v"] = "~" }),
            "mon0407d26: evidence null spellings identity");
        check(BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = true }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = "y" }) &&
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = false }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = "n" }) &&
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = true }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = "t" }) &&
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = false }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = "f" }),
            "mon0407d26: evidence y/n t/f identity");
        check(BugMonitor.AuditFindingIdentity(
                  new JObject { ["n"] = 1000 }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["n"] = "1_000" }) &&
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["n"] = 16 }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["n"] = "0x10" }),
            "mon0407d26: evidence grouped/hex number");
        check(BugMonitor.AuditFindingIdentity(
                  new JObject { ["name"] = "nulla" }) !=
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["name"] = "null" }) &&
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["n"] = 1000 }) !=
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["n"] = "1_001" }),
            "mon0407d26 guard: distinct evidence distinct");
    }
}
