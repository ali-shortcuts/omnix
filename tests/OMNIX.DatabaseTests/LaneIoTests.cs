using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Security;
using OMNIX.Core.Tools;
using OMNIX.Core.Util;

// IO lane: file import/export parsing particles — editor encodings
// (UTF-8/16/32 BOM, ANSI windows-1256 Persian), BOM-tolerant JSON
// import, Persian/Arabic-digit numbers in tool arguments, reserved
// device path spellings. Pure logic only.
internal static class LaneIoTests
{
    private static Action<bool, string> _check;
    private static void Check(bool condition, string name) { _check(condition, name); }

    private static byte[] Concat(params byte[][] parts)
    {
        var all = new List<byte>();
        foreach (var p in parts) all.AddRange(p);
        return all.ToArray();
    }

    public static void Run(Action<bool, string> check)
    {
        _check = check;
        string fa = "سلام"; // U+0633 U+0644 U+0627 U+0645
        byte[] faAnsi = { 0xD3, 0xE1, 0xC7, 0xE3 }; // same word, windows-1256

        // --- decoder: every editor shape ---
        Check(TextFileDecoder.Decode(Encoding.UTF8.GetBytes(fa)) == fa,
            "io: plain UTF-8 decodes");
        Check(TextFileDecoder.Decode(Concat(
                new byte[] { 0xEF, 0xBB, 0xBF }, Encoding.UTF8.GetBytes(fa))) == fa,
            "io: UTF-8 BOM stripped, not kept as U+FEFF");
        Check(TextFileDecoder.Decode(Concat(
                Encoding.Unicode.GetPreamble(), Encoding.Unicode.GetBytes(fa))) == fa,
            "io: UTF-16LE BOM (Notepad Unicode) decodes");
        Check(TextFileDecoder.Decode(Concat(
                Encoding.BigEndianUnicode.GetPreamble(),
                Encoding.BigEndianUnicode.GetBytes(fa))) == fa,
            "io: UTF-16BE BOM decodes");
        Check(TextFileDecoder.Decode(Concat(
                Encoding.UTF32.GetPreamble(), Encoding.UTF32.GetBytes(fa))) == fa,
            "io: UTF-32LE BOM decodes (not misread as UTF-16)");
        Check(TextFileDecoder.Decode(Encoding.Unicode.GetBytes("hello " + fa)) ==
                "hello " + fa,
            "io: UTF-16LE without BOM detected by NUL parity");
        Check(TextFileDecoder.Decode(faAnsi) == fa,
            "io: ANSI windows-1256 Persian decodes, no U+FFFD mojibake");
        Check(TextFileDecoder.Decode(new byte[0]) == "",
            "io: empty file decodes empty");
        Check(TextFileDecoder.Decode(null) == null,
            "io: null bytes rejected");
        Check(TextFileDecoder.Decode(new byte[] { 0x50, 0x4B, 0x03, 0x04, 0, 0, 8, 0 }) == null,
            "io: binary (zip header) rejected, not imported as text");
        Check(TextFileDecoder.Decode(Concat(
                new byte[] { 0xFF, 0xFE }, new byte[] { 0x61 })) == null,
            "io: truncated UTF-16 rejected");
        Check(TextFileDecoder.StripBom("\uFEFF\uFEFF{}") == "{}",
            "io: double BOM stripped");

        // --- BOM JSON import paths ---
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-io-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var svc = new LearningService(
                Path.Combine(dir, "pack.json"), Path.Combine(dir, "recipes.json"));
            string export = "{\"schema\":\"omnix-recipes/1\",\"recipes\":[]}";
            Check(svc.ImportRecipesJson("\uFEFF" + export) == 0,
                "io: recipes import accepts UTF-8-BOM file content");
            Check(svc.ImportRecipesJson(export) == 0,
                "io: recipes import still accepts plain export");

            string packJson = KnowledgePack.BundledPack().Serialize();
            Check(KnowledgePack.Parse("\uFEFF" + packJson) != null,
                "io: knowledge pack parse accepts BOM");

            // Recipe store file re-saved by Notepad as UTF-16 / ANSI.
            string storePath = Path.Combine(dir, "store.json");
            File.WriteAllBytes(storePath, Concat(Encoding.Unicode.GetPreamble(),
                Encoding.Unicode.GetBytes(export)));
            var store = new RecipeStore(storePath);
            Check(store.Load() && store.Recipes.Count == 0,
                "io: recipe store loads UTF-16 re-save");

            // User skill pack saved ANSI: Persian title must survive.
            string skillsDir = Path.Combine(dir, "skills");
            Directory.CreateDirectory(skillsDir);
            byte[] packBytes = Concat(
                Encoding.ASCII.GetBytes(
                    "---\nid: io-test\nversion: 0.1\nhost: excel\ntitle_en: IO\ntitle_fa: "),
                faAnsi,
                Encoding.ASCII.GetBytes(
                    "\ntriggers: io\n---\n## Instructions\nDo it.\n## Checks\n- done\n"));
            File.WriteAllBytes(Path.Combine(skillsDir, "io-test.md"), packBytes);
            var texts = SkillLoader.UserTexts(skillsDir);
            Check(texts.Count == 1 && texts[0].Value.Contains(fa) &&
                  !texts[0].Value.Contains("\uFFFD"),
                "io: ANSI user skill pack keeps Persian title");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }

        // --- localized numbers in tool arguments ---
        int iv; double dv;
        Check(LocalizedNumber.TryParseInteger("۵", out iv) && iv == 5,
            "io: Persian digit integer");
        Check(LocalizedNumber.TryParseInteger("٥", out iv) && iv == 5,
            "io: Arabic-Indic digit integer");
        Check(LocalizedNumber.TryParseInteger("5.0", out iv) && iv == 5,
            "io: float-form count");
        Check(LocalizedNumber.TryParseInteger("۱٬۰۰۰", out iv) && iv == 1000,
            "io: Persian thousands separator");
        Check(!LocalizedNumber.TryParseInteger("5.5", out iv),
            "io: non-integral count refused");
        Check(!LocalizedNumber.TryParseInteger("پنج", out iv),
            "io: word number refused, not guessed");
        Check(LocalizedNumber.TryParseDouble("۵٫۵", out dv) && dv == 5.5,
            "io: Arabic decimal separator");
        Check(LocalizedNumber.TryParseDouble("1,000.5", out dv) && dv == 1000.5,
            "io: comma grouping");
        Check(LocalizedNumber.TryParseDouble("5,5", out dv) && dv == 5.5,
            "io: decimal comma");
        Check(!LocalizedNumber.TryParseDouble("NaN", out dv) &&
              !LocalizedNumber.TryParseDouble("1e999", out dv),
            "io: NaN/overflow refused");

        var args = JObject.Parse("{\"row\":\"۵\",\"ratio\":\"۲٫۵\"}");
        Check(ExcelCapabilityPlan.I(args, "row", 1, 1, 100) == 5,
            "io: capability int arg accepts Persian digits");
        Check(ExcelCapabilityPlan.D(args, "ratio", 0, 0, 10) == 2.5,
            "io: capability double arg accepts Arabic decimal");
        Check(ExcelCapabilityPlan.ParseAddress("B۲:D۹", "address").Text == "B2:D9",
            "io: A1 address accepts Persian row digits");
        Check(ToolArguments.Parse("{\"row\":\"۷\"}").Integer("row", 1, 1, 100) == 7,
            "io: tool integer arg accepts Persian digits");

        // --- reserved device spellings + within-directory aliases ---
        Check(PathPolicy.ValidateModelLocalPath(@"C:\pics\COM0.png") != null,
            "io: COM0 reserved refused");
        Check(PathPolicy.ValidateModelLocalPath(@"C:\pics\LPT0.png") != null,
            "io: LPT0 reserved refused");
        Check(PathPolicy.ValidateModelLocalPath(@"C:\pics\CONIN$.png") != null,
            "io: CONIN$ reserved refused");
        Check(PathPolicy.ValidateModelLocalPath("C:\\pics\\COM\u00B9.png") != null,
            "io: superscript COM1 reserved refused");
        Check(PathPolicy.IsWithinDirectory(@"C:\OMNIX\temp", @"C:\OMNIX\temp.\a.png"),
            "io: trailing-dot alias is the same directory");
        Check(!PathPolicy.IsWithinDirectory(@"C:\OMNIX\temp", @"C:\OMNIX\temp\..\secret.png"),
            "io: parent segment still escapes");
        Check(!PathPolicy.IsWithinDirectory(@"C:\OMNIX\temp", @"C:\OMNIX\temp\a.png:evil"),
            "io: ADS spelling is not a plain child file");
    }
}
