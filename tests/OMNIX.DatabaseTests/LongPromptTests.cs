using System;
using System.IO;
using System.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.Storage;

// Long-prompt-as-text-file (Ali, next version) + one-line PowerShell
// install surface. Pure logic + repo-file guards; real Windows /
// real Excel behaviour remains to be proven on Ali's machine.
internal static class LongPromptTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "OMNIX.sln")) ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    public static void Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-longprompt-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Threshold: short stays inline, long becomes a file.
            check(!LongPromptAttachment.IsLong(new string('a',
                    LongPromptAttachment.InlineThresholdChars)),
                "longprompt: at-threshold prompt stays inline");
            check(LongPromptAttachment.IsLong(new string('a',
                    LongPromptAttachment.InlineThresholdChars + 1)),
                "longprompt: over-threshold prompt attaches");
            check(!LongPromptAttachment.IsLong(null) &&
                  !LongPromptAttachment.IsLong(""),
                "longprompt: empty is not long");

            // Create writes the exact text (Persian + emoji surrogate
            // pairs) and reports count/hash/parts honestly.
            string text = string.Concat(Enumerable.Repeat(
                "ساخت دیتابیس فروشگاه \U0001F4CA با فرمول مجموع\n", 900));
            var att = LongPromptAttachment.Create(text, dir);
            check(att.CharCount == text.Length && att.PartCount > 1,
                "longprompt: create reports chars and parts");
            check(LongPromptAttachment.IsSafeFileName(att.FileName) &&
                  File.Exists(Path.Combine(dir, att.FileName)),
                "longprompt: file written with safe name");
            check(File.ReadAllText(Path.Combine(dir, att.FileName)) == text,
                "longprompt: file content is exact, nothing truncated");
            check(att.Sha256 == LongPromptAttachment.Sha256Hex(text) &&
                  att.Sha256.Length == 64,
                "longprompt: sha256 matches content");

            // Parts join back exactly and never split a surrogate pair.
            var parts = LongPromptAttachment.SplitParts(text);
            check(string.Concat(parts) == text,
                "longprompt: parts join back exactly");
            check(parts.All(p => p.Length <= LongPromptAttachment.ChunkChars &&
                    (p.Length == 0 || !char.IsHighSurrogate(p[p.Length - 1]))),
                "longprompt: parts bounded and surrogate-safe");

            // Model rendering: instruction first, every part present.
            string rendered = att.RenderForModel("Build this database:");
            check(rendered.StartsWith("Build this database:",
                    StringComparison.Ordinal) &&
                  rendered.Contains("part 1/" + att.PartCount) &&
                  rendered.Contains("part " + att.PartCount + "/" + att.PartCount) &&
                  rendered.Contains(att.Sha256),
                "longprompt: render has instruction, all parts, hash");
            check(parts.All(p => rendered.Contains(p.TrimEnd('\n'))),
                "longprompt: render contains every part verbatim");

            // Reload (retry after restart) verifies the hash.
            var loaded = LongPromptAttachment.TryLoad(
                att.FileName, att.Sha256, dir);
            check(loaded != null && loaded.Text == text,
                "longprompt: reload returns exact text");
            check(LongPromptAttachment.TryLoad(att.FileName,
                    new string('0', 64), dir) == null,
                "longprompt: reload rejects hash mismatch");
            check(LongPromptAttachment.TryLoad("../prompt-x.txt", null, dir) == null &&
                  LongPromptAttachment.TryLoad("evil.txt", null, dir) == null &&
                  LongPromptAttachment.TryLoad("prompt-missing.txt", null, dir) == null,
                "longprompt: reload rejects traversal/foreign/missing names");

            // Hard cap and empty input fail loudly, never truncate.
            bool capThrew = false;
            try
            {
                LongPromptAttachment.Create(
                    new string('b', LongPromptAttachment.MaxAttachmentChars + 1), dir);
            }
            catch (ArgumentException) { capThrew = true; }
            check(capThrew, "longprompt: over-cap prompt rejected, not truncated");
            bool emptyThrew = false;
            try { LongPromptAttachment.Create("   ", dir); }
            catch (ArgumentException) { emptyThrew = true; }
            check(emptyThrew, "longprompt: blank prompt rejected");

            // Budgeter: an attachment turn keeps its full text even
            // past the old 64 KB cap and on the compact profile,
            // while a plain over-cap turn is still rejected.
            string bigText = new string('c', 200 * 1024);
            var bigAtt = LongPromptAttachment.Create(bigText, dir);
            var request = new ChatRequest
            {
                SystemPrompt = "sys",
                History = new System.Collections.Generic.List<ChatTurn>(),
                UserTurn = new ChatTurn
                {
                    Role = ChatRole.User,
                    Text = bigAtt.RenderForModel(""),
                    TextAttachmentFileName = bigAtt.FileName,
                    TextAttachmentChars = bigAtt.CharCount,
                    TextAttachmentSha256 = bigAtt.Sha256,
                    TimestampUtc = DateTime.UtcNow
                }
            };
            var budgeted = ChatRequestBudgeter.Apply(request);
            check(budgeted.UserTurn.Text.Length >= bigText.Length &&
                  budgeted.UserTurn.HasTextAttachment,
                "longprompt: budgeter keeps full attachment text");
            var compact = ChatRequestBudgeter.Apply(request, true);
            check(compact.UserTurn.Text.Length >= bigText.Length,
                "longprompt: compact profile does not truncate attachment");
            bool plainThrew = false;
            try
            {
                ChatRequestBudgeter.Apply(new ChatRequest
                {
                    SystemPrompt = "sys",
                    History = new System.Collections.Generic.List<ChatTurn>(),
                    UserTurn = new ChatTurn
                    {
                        Role = ChatRole.User,
                        Text = new string('d', 200 * 1024),
                        TimestampUtc = DateTime.UtcNow
                    }
                });
            }
            catch (Exception) { plainThrew = true; }
            check(plainThrew,
                "longprompt: plain over-cap turn still rejected");
            var replay = ChatRequestBudgeter.Apply(new ChatRequest
            {
                SystemPrompt = "sys",
                History = new System.Collections.Generic.List<ChatTurn>
                    { request.UserTurn },
                UserTurn = new ChatTurn
                {
                    Role = ChatRole.User, Text = "continue",
                    TimestampUtc = DateTime.UtcNow
                }
            });
            check(replay.History.Count == 1 &&
                  replay.History[0].HasTextAttachment &&
                  replay.History[0].Text.Contains("full text"),
                "longprompt: history replay keeps metadata + honest marker");

            // Lane C: PartCount boundary walk == SplitParts,
            // including a surrogate pair astride a chunk edge.
            string edge = new string('a',
                    LongPromptAttachment.ChunkChars - 1) +
                "\U0001F4CA" + new string('b',
                    LongPromptAttachment.ChunkChars);
            var edgeAtt = LongPromptAttachment.Create(edge, dir);
            check(edgeAtt.PartCount ==
                  LongPromptAttachment.SplitParts(edge).Count &&
                  edgeAtt.PartCount == 3,
                "longprompt C: PartCount exact at surrogate edge");
            // Same content again: same file, no duplicate write.
            var againAtt = LongPromptAttachment.Create(edge, dir);
            check(againAtt.FileName == edgeAtt.FileName,
                "longprompt C: identical prompt reuses its file");
            // Invalid UTF-8 on disk reloads as null, not mojibake.
            string badName = "prompt-20261231000000-deadbeef.txt";
            File.WriteAllBytes(Path.Combine(dir, badName),
                new byte[] { 0xD9, 0x28, 0x8C, 0x28 });
            check(LongPromptAttachment.TryLoad(badName, null,
                    dir) == null,
                "longprompt C: invalid UTF-8 reload rejected");
            // Async create/load (hash+write off the UI thread).
            var asyncAtt = LongPromptAttachment
                .CreateAsync(text, dir).GetAwaiter().GetResult();
            check(asyncAtt.Sha256 == att.Sha256 &&
                  asyncAtt.Text == text &&
                  File.Exists(Path.Combine(dir, asyncAtt.FileName)),
                "longprompt: CreateAsync same hash/text as Create");
            var asyncLoaded = LongPromptAttachment
                .TryLoadAsync(att.FileName, att.Sha256, dir)
                .GetAwaiter().GetResult();
            check(asyncLoaded != null && asyncLoaded.Text == text,
                "longprompt: TryLoadAsync returns exact text");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        // Wiring guards: paste/import/send convert instead of the old
        // truncate/reject behaviour, and the strip exists.
        string root = RepoRoot();
        check(root != null, "longprompt: repo root located");
        if (root == null) return;
        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string xaml = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string controller = Read(root, "src/OMNIX.Core/Ui/WorkspaceController.cs");
        check(chat.Contains("AttachPastedAsync(pasted, false, pasted.Length)") &&
              chat.Contains("e.CancelCommand()"),
            "longprompt: long paste attaches instead of truncating");
        check(chat.Contains("AttachLongTextAsync(content, \"import\")"),
            "longprompt: long import attaches instead of rejecting");
        check(chat.Contains("AttachLongTextAsync(text, \"send\")") &&
              chat.Contains("SendMessage(text, image, attachment)"),
            "longprompt: long draft converts on send");
        check(xaml.Contains("PendingTextBorder") &&
              xaml.Contains("OMNIX.RemovePendingTextButton"),
            "longprompt: pending text-file strip with remove button");
        check(controller.Contains("attachment.RenderForModel(text)") &&
              controller.Contains("LongPromptAttachment.TryLoadAsync"),
            "longprompt: controller renders full text, retry reloads file");
        check(chat.Contains("LongPromptAttachment") &&
              chat.Contains(".CreateAsync(combined)") &&
              !chat.Contains("LongPromptAttachment.Create(combined)"),
            "longprompt: attach hash/write off UI thread");

        // One-line PowerShell install: script + README agree, SHA-256
        // verified before anything runs, in-app update afterwards.
        string ps1 = Read(root, "install.ps1");
        string readme = Read(root, "README.md");
        check(ps1.Contains("releases/latest") &&
              ps1.Contains("SHA256SUMS.txt") &&
              ps1.Contains("Get-FileHash") &&
              ps1.Contains("SHA256 mismatch. Installer was not run."),
            "install-ps1: latest release, hash verified before run");
        check(ps1.IndexOf("Get-FileHash", StringComparison.Ordinal) >= 0 &&
              ps1.IndexOf("Get-FileHash", StringComparison.Ordinal) <
              ps1.IndexOf("Start-Process", StringComparison.Ordinal),
            "install-ps1: verification precedes installer start");
        check(ps1.Contains("OMNIX-Setup-[0-9]+\\.[0-9]+-Lite"),
            "install-ps1: two-number Lite asset name pinned");
        check(readme.Contains(
                "irm https://raw.githubusercontent.com/ali-shortcuts/omnix/main/install.ps1 | iex") &&
              readme.Contains("Update") && readme.Contains("badge"),
            "install-ps1: README one-line command + in-app update note");
        // Lane C wiring: import cap aligned, paste order kept.
        check(chat.Contains(
                  "MaxAttachmentChars * 4L") &&
              !chat.Contains("Length > 262144"),
            "longprompt C: import cap aligned with attachment cap");
        check(chat.Contains("AttachPastedAsync(combined, true,"),
            "longprompt C: paste into long draft keeps order");
        // Lane C install safety.
        check(ps1.Contains("-UseBasicParsing") &&
              ps1.Contains(
                  "https://github.com/$repo/releases/download/") &&
              ps1.Contains("$liteAssets.Count -ne 1"),
            "install-ps1 C: basic parsing, pinned URL, unique asset");
        check(ps1.Contains("512MB") &&
              ps1.Contains("Select-Object -Unique") &&
              ps1.Contains("$omnixOldErrorAction") &&
              // Lane office: child scope (no caller-variable
              // overwrite on irm|iex), Windows-only guard,
              // exact <tag>/<file> URL shape, checksums fetched
              // and validated before the executable download.
              ps1.Contains("& {") &&
              ps1.Contains("$env:OS -ne 'Windows_NT'") &&
              ps1.Contains("-MaximumRedirection 5") &&
              ps1.IndexOf("$sums.browser_download_url",
                  StringComparison.Ordinal) >= 0 &&
              ps1.IndexOf("$sums.browser_download_url",
                  StringComparison.Ordinal) <
              ps1.IndexOf("$lite.browser_download_url",
                  StringComparison.Ordinal),
            "install-ps1 C: size bounds, unique hash, session restored + lane-office scope/order pins");
    }
}
