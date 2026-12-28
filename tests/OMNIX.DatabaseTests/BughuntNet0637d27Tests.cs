using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-27 06:37): fresh hunt --
// license/activation/recovery/backup/seed/decryption secret
// names in preview + preview-string + log parity, Ask
// print/export/chart/save/hide/freeze + fa چاپ/خروجی/ذخیره/
// رسم/منتقل/پنهان, Replicate/watsonx token-count usage.
public static class BughuntNet0637d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 preview names leaked; lookalikes stay visible.
        var preview = J(
            "{\"license_key\":\"LicKey12345\"," +
            "\"activation_key\":\"ActKey12345\"," +
            "\"recovery_code\":\"RecCode12345\"," +
            "\"backup_code\":\"BakCode12345\"," +
            "\"seed_phrase\":\"SeedPhrase12345\"," +
            "\"decryption_key\":\"DecKey12345\"," +
            "\"licensee\":\"Ali\",\"backup\":\"daily\"," +
            "\"seed\":\"wheat\",\"sheet\":\"Sales\"}");
        LogRedactor.RedactPreviewSecrets(preview);
        string shown = preview.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!shown.Contains("LicKey12345") &&
              !shown.Contains("ActKey12345"),
            "net0637d27 preview: license/activation key redacted");
        check(!shown.Contains("RecCode12345") &&
              !shown.Contains("BakCode12345"),
            "net0637d27 preview: recovery/backup code redacted");
        check(!shown.Contains("SeedPhrase12345") &&
              !shown.Contains("DecKey12345"),
            "net0637d27 preview: seed phrase/decryption key redacted");
        check(shown.Contains("Ali") && shown.Contains("daily") &&
              shown.Contains("wheat") && shown.Contains("Sales"),
            "net0637d27 preview guard: licensee/backup/seed stay");

        // G2 preview plain-string + log parity for same names
        // (no other marker in the string to trigger Redact).
        var note = J(
            "{\"note\":\"license_key=NoteLic123 " +
            "recovery_code=NoteRec123 seed_phrase=NoteSeed123 " +
            "decryption_key=NoteDec123 " +
            "activation_key=NoteAct123 backup_code=NoteBak123\"," +
            "\"plain\":\"meeting at noon\"}");
        LogRedactor.RedactPreviewSecrets(note);
        string noteShown = note.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!noteShown.Contains("NoteLic123") &&
              !noteShown.Contains("NoteRec123") &&
              !noteShown.Contains("NoteSeed123"),
            "net0637d27 preview string: license/recovery/seed redacted");
        check(!noteShown.Contains("NoteDec123") &&
              !noteShown.Contains("NoteAct123") &&
              !noteShown.Contains("NoteBak123"),
            "net0637d27 preview string: decryption/activation/backup redacted");
        check(noteShown.Contains("meeting at noon"),
            "net0637d27 preview string guard: plain note stays");
        string log = LogRedactor.Redact(
            "license_key=LogLic123 recovery_code=LogRec123 " +
            "seed_phrase=LogSeed123 decryption_key=LogDec123 " +
            "activation_key=LogAct123 backup_code=LogBak123 " +
            "licensee=Ali backup=daily seed=wheat");
        check(!log.Contains("LogLic123") &&
              !log.Contains("LogRec123") &&
              !log.Contains("LogSeed123"),
            "net0637d27 log: license/recovery/seed redacted");
        check(!log.Contains("LogDec123") &&
              !log.Contains("LogAct123") &&
              !log.Contains("LogBak123"),
            "net0637d27 log: decryption/activation/backup redacted");
        check(log.Contains("licensee=Ali") &&
              log.Contains("backup=daily") &&
              log.Contains("seed=wheat"),
            "net0637d27 log guard: lookalike prose stays");

        // G3 Ask scope: print/export/chart/save/hide/freeze
        // imperatives + fa equivalents bypassed redirect.
        check(AgentModePolicy.AskBuildRedirect(
                  "Print this sheet") != null,
            "net0637d27 ask: print this sheet redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Export the table to PDF") != null,
            "net0637d27 ask: export the table redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Make a chart from this data") != null,
            "net0637d27 ask: make a chart redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Save this workbook as sales.xlsx") != null,
            "net0637d27 ask: save this workbook redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Hide rows 5 to 9") != null,
            "net0637d27 ask: hide rows redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Freeze panes at B2") != null,
            "net0637d27 ask: freeze panes redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این شیت را چاپ کن") != null,
            "net0637d27 ask: fa چاپ کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "از جدول خروجی بگیر") != null,
            "net0637d27 ask: fa خروجی بگیر redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این فایل را ذخیره کن") != null,
            "net0637d27 ask: fa ذخیره کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "نمودار فروش را رسم کن") != null,
            "net0637d27 ask: fa رسم کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این شیت را منتقل کن") != null,
            "net0637d27 ask: fa منتقل کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این ردیف‌ها را پنهان کن") != null,
            "net0637d27 ask: fa پنهان کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "How do I print a sheet?") == null,
            "net0637d27 ask guard: how to print stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "Explain how exporting works") == null,
            "net0637d27 ask guard: explain exporting stays Q&A");

        // G4 usage dialects: Replicate metrics
        // input_token_count/output_token_count and watsonx
        // input_token_count/generated_token_count are the
        // same spend; reading only OpenAI names reported 0.
        int? p, c;
        ProviderProtocol.ExtractUsage(J(
            "{\"metrics\":{\"input_token_count\":140," +
            "\"output_token_count\":60}}"), out p, out c);
        check(p == 140 && c == 60,
            "net0637d27 usage: replicate metrics token counts read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"input_token_count\":90," +
            "\"generated_token_count\":30}}"), out p, out c);
        check(p == 90 && c == 30,
            "net0637d27 usage: watsonx generated token count read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":10," +
            "\"completion_tokens\":5}}"), out p, out c);
        check(p == 10 && c == 5,
            "net0637d27 usage guard: openai prompt/completion read");
    }
}
