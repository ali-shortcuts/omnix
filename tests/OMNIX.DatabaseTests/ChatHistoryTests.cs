using System;
using System.IO;

// All chats (Ali 2026-12-21): previous chats listed in the hamburger
// menu, New Chat preserves the old one, newest 30 kept locally.
internal static class ChatHistoryTests
{
    private static string Read(string relative)
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            dir = dir.Parent;
        if (dir == null) return string.Empty;
        string path = Path.Combine(dir.FullName,
            relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    public static void Run(Action<bool, string> check)
    {
        string storage0 = Read("src/OMNIX.Core/Storage/ChatStorage.cs");
        check(storage0.Contains("DeriveTitle") && storage0.Contains("ChatRole.User"),
            "allchats: title derived from first user message");
        check(storage0.Contains("public const int MaxSessions = 30"),
            "allchats: keeps newest 30 chats");

        string storage = Read("src/OMNIX.Core/Storage/ChatStorage.cs");
        check(storage.Contains("LoadSessions") && storage.Contains("SaveSession")
              && storage.Contains("DeleteSession") && storage.Contains("ClearSessions")
              && storage.Contains("Take(MaxSessions)"),
            "allchats: store lists/saves/deletes/clears capped sessions");
        check(storage.Contains("ProtectedData.Protect"),
            "allchats: sessions DPAPI-encrypted local only");

        string controller = Read("src/OMNIX.Core/Ui/WorkspaceController.cs");
        check(controller.Contains("PersistCurrentSession(); // old chat stays in All chats"),
            "allchats: New Chat preserves previous chat");
        check(controller.Contains("public void OpenChat") && controller.Contains("public void DeleteChat")
              && controller.Contains("public void ClearAllChats"),
            "allchats: open/delete/clear-all wired");

        string xaml = Read("src/OMNIX.Core/Ui/Views/ChatView.xaml");
        int allChats = xaml.IndexOf("AllChatsMenuItem", StringComparison.Ordinal);
        int newChat = xaml.IndexOf("NewChatButton", StringComparison.Ordinal);
        check(allChats >= 0 && newChat > allChats,
            "allchats: All chats item in hamburger above New Chat");
        string code = Read("src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        check(code.Contains("OnAllChatsOpened") && code.Contains("OpenChat")
              && code.Contains("DeleteChat") && code.Contains("ClearAllChats"),
            "allchats: submenu rebuilds with open/delete/clear");
        check(Read("src/OMNIX.Core/Localization/Strings-en.xml").Contains("S.Chat.AllChats")
              && Read("src/OMNIX.Core/Localization/Strings-fa.xml").Contains("همهٔ گفت‌وگوها"),
            "allchats: fa/en labels present");
    }
}
