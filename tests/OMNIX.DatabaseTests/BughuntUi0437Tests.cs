using System;
using System.IO;
using OMNIX.Core.Localization;

// Lane UI/installer/localization bug hunt 2026-12-24 04:37 Kabul
// (base b8c5bad): pure-logic checks plus source-contract checks for
// the WPF/installer surfaces the Linux harness cannot compile or run.
internal static class BughuntUi0437Tests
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

    private static bool Has(string text, string needle)
    {
        return text.IndexOf(needle, StringComparison.Ordinal) >= 0;
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui0437: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string about = Read(root,
            "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        string aboutXaml = Read(root,
            "src/OMNIX.Core/Ui/Views/AboutView.xaml");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string controller = Read(root,
            "src/OMNIX.Core/Ui/WorkspaceController.cs");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");

        // --- Installer honesty/redaction ---
        check(Has(iss, "WARNING: stale classify-dev-cert.ps1 could not be removed") &&
              Has(iss, "WARNING: orphan dev-cert marker could not be removed"),
            "ui0437: stale payload removal verified before logging Removed");
        check(Has(iss, "if not RenameFile(EventsFile, EventsFile + '.1') then"),
            "ui0437: events rotation failure stays bounded");
        check(Has(iss, "function ReplaceCI") &&
              Has(iss, "S := ReplaceCI(S, Path, Placeholder)") &&
              Has(iss, "SafeLine := RedactProfilePaths(Line)") &&
              Has(iss, "Username as the final path component"),
            "ui0437: event redaction case-insensitive + trailing username");

        // --- All-chats menu bounds/decision surface ---
        check(Has(chat, "MaxChatMenuItems = 200") &&
              Has(chat, "AddChatMenuChunk") &&
              Has(chat, "S.Chat.ChatsMoreMenu"),
            "ui0437: all-chats menus chunked, overflow reachable (ui1037)");
        check(Has(chat, "MenuChatTitle(session.Title") &&
              Has(chat, "StripSpoofingControls(\n                string.IsNullOrWhiteSpace(title)"),
            "ui0437: chat menu/delete-confirm titles stripped + capped");
        check(Has(en, "S.Chat.ChatsMoreMenu") &&
              Has(fa, "S.Chat.ChatsMoreMenu"),
            "ui0437: chats-more submenu localized fa+en (ui1037)");
        string spoofed = "Chat\u202Eevil";
        check(BidiText.StripSpoofingControls(spoofed).IndexOf('\u202E') < 0,
            "ui0437: strip removes U+202E from chat title");

        // --- History image failure visible ---
        check(Has(chat, "History image decode failed") &&
              Has(chat, "history_image_outcome") &&
              Has(chat, "S.Chat.ImageUnavailable"),
            "ui0437: corrupt history image stated + particle");
        check(Has(en, "S.Chat.ImageUnavailable") &&
              Has(fa, "S.Chat.ImageUnavailable"),
            "ui0437: image-unavailable note localized fa+en");

        // --- Activity box integrity ---
        check(Has(chat, "StripSpoofingControls(\n                (content ?? \"\").Replace") &&
              Has(chat, "forged extra chronological lines"),
            "ui0437: activity line flattened + spoof-stripped");
        check(Has(chat, "_activityTrimmedTotal++") &&
              Has(chat, "\";trimmed=\" + _activityTrimmedTotal"),
            "ui0437: activity trim past 400 counted in shown particle");
        check(Has(chat, "char.IsHighSurrogate(m[47])") &&
              Has(chat, "char.IsHighSurrogate(label[31])"),
            "ui0437: provider/model truncation surrogate-safe");

        // --- Selection performance ---
        check(Has(chat, "if (top.Y > inPanel.Y) break;") &&
              Has(chat, "_paintedRangeFrom"),
            "ui0437: drag-selection scan breaks, repaint changed only");

        // --- About link/version honesty ---
        check(Has(about, "LinkStatus.Text = Util.ProcessLauncher.TryOpen(url)") &&
              Has(about, "S.About.LinkFailed") &&
              Has(aboutXaml, "x:Name=\"LinkStatus\""),
            "ui0437: about link failure visible to user");
        check(Has(en, "S.About.LinkFailed") && Has(fa, "S.About.LinkFailed"),
            "ui0437: link-failed note localized fa+en");
        check(Has(about, "About version read failed") &&
              Has(about, "about_version_outcome"),
            "ui0437: about version fallback emits particle");

        // --- Surrogate-safe truncations ---
        check(Has(bubble, "char.IsHighSurrogate(text[399])"),
            "ui0437: journal tooltip truncation surrogate-safe");
        check(Has(controller, "char.IsHighSurrogate(needle[499])"),
            "ui0437: conversation search needle cap surrogate-safe");
    }
}
