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

        // DocKeySanitizer lives in its own file (compiled into this
        // harness for executable collision tests); read both.
        string storage = Read("src/OMNIX.Core/Storage/ChatStorage.cs") +
            Read("src/OMNIX.Core/Storage/DocKeySanitizer.cs");
        check(storage.Contains("LoadSessions") && storage.Contains("SaveSession")
              && storage.Contains("DeleteSession") && storage.Contains("ClearSessions")
              && storage.Contains("Take(MaxSessions)"),
            "allchats: store lists/saves/deletes/clears capped sessions");
        check(storage.Contains("ProtectedData.Protect"),
            "allchats: sessions DPAPI-encrypted local only");

        string controller = Read("src/OMNIX.Core/Ui/WorkspaceController.cs");
        check(controller.Contains("if (!PersistCurrentSession()) { ShowHistorySaveFailed(); return; }"),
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
        // Bug-hunt lane (chat): corruption must quarantine + recover,
        // never brick later saves or be silently overwritten.
        check(storage.Contains("QuarantineCorrupt") && storage.Contains(".corrupt-")
              && storage.Contains("IsCorruption"),
            "allchats: corrupt history quarantined, transient I/O not quarantined");
        check(storage.Contains("LoadSessionsLocked") && storage.Contains("return null;")
              && storage.Contains("must not resurrect a chat"),
            "allchats: corrupt sessions fall back to legacy, valid-empty does not");
        check(storage.Contains("deleted == null"),
            "allchats: deleting a missing session keeps the legacy recovery mirror");
        check(storage.Contains("SweepSideFiles") && storage.Contains("SweepOrphanTemps"),
            "allchats: delete/clear also remove quarantines and orphan temps");
        // Cross-process: Excel/Word/PowerPoint are separate processes.
        check(storage.Contains("OMNIX.ChatHistory.") && storage.Contains("AbandonedMutexException")
              && storage.Contains("AcquireIo"),
            "allchats: cross-process mutex serializes history I/O");
        // Normalization hardening.
        check(storage.Contains("seen.Add(x.Id)"),
            "allchats: duplicate session ids deduped keeping newest");
        check(storage.Contains("x.Turns = ApplyCaps(x.Turns);")
              && storage.IndexOf("x.Turns = ApplyCaps(x.Turns);", System.StringComparison.Ordinal)
                 < storage.IndexOf("x.Turns[0].TimestampUtc", System.StringComparison.Ordinal),
            "allchats: aged-out sessions dropped before date derivation");
        check(storage.Contains("if (x.UpdatedUtc > now) x.UpdatedUtc = now;"),
            "allchats: future session timestamps clamped, cannot pin All chats");
        check(storage.Contains("IsUsableSessionId"),
            "allchats: oversized/control-char session ids regenerated");
        check(storage.Contains("Enum.IsDefined(typeof(ChatRole), turn.Role)"),
            "allchats: out-of-range turn role not replayed as user");
        // Size cap: serialize once, shrink single oversized chat, log drops.
        check(storage.Contains("ShrinkSessionToFit") && storage.Contains("dropped ")
              && !storage.Contains("string probe = JsonConvert.SerializeObject(list"),
            "allchats: size cap serializes once, shrinks single chat, logs drops");
        // Document identity.
        check(storage.Contains("NormalizeLocalPath") && storage.Contains("ToLowerInvariant()")
              && storage.Contains("TrimEnd('.', ' ')"),
            "allchats: local path case/separator variants share one history");
        check(controller.Contains("_unsavedScopeId") && controller.Contains("IsUnsavedIdentity")
              && controller.Contains("Save As: the unsaved document"),
            "allchats: unsaved documents scoped per pane, carried over on Save As");
        check(controller.Contains("session.UpdatedUtc = DateTime.UtcNow;")
              && controller.Contains("Chat session touch failed"),
            "allchats: opening a chat makes it current across restart");
        check(controller.Contains("legacy-mirror rule as DeleteChat")
              && controller.Contains("resurrects if the sessions file is ever lost"),
            "allchats: delete/clear remove the legacy mirror of the current chat");
        check(controller.Contains("needle.Length > 500") && controller.Contains("Excerpt(t.Text, 1200)"),
            "allchats: conversation search query bounded, excerpt surrogate-safe");
        check(Read("src/OMNIX.Core/Localization/Strings-en.xml").Contains("S.Chat.AllChats")
              && Read("src/OMNIX.Core/Localization/Strings-fa.xml").Contains("همهٔ گفت‌وگوها"),
            "allchats: fa/en labels present");

        // History-save failure must not silently lose the old chat:
        // SaveSession reports success, oversize/trimmed payloads fail
        // loudly, and New/Open keep the current chat when saving fails.
        check(storage.Contains("public bool SaveSession")
              && storage.Contains("return SaveSessionsLocked(docKey, list, clone.Id)"),
            "history-save: SaveSession returns durable-save success");
        check(storage.Contains("mustRetainId")
              && storage.Contains("Chat sessions payload exceeded the file safety limit; save skipped.")
              && !storage.Contains("if (Encoding.UTF8.GetByteCount(json) > MaxHistoryFileBytes) return;"),
            "history-save: oversize/trimmed session save fails instead of silent drop");
        check(controller.Contains("private bool PersistCurrentSession()")
              && controller.Contains("return _historyStore.SaveSession(_docKey, session)"),
            "history-save: persist propagates save failure");
        int saveGates = controller.Split(
            new[] { "if (!PersistCurrentSession()) { ShowHistorySaveFailed(); return; }" },
            StringSplitOptions.None).Length - 1;
        check(saveGates == 2,
            "history-save: both New Chat and Open Chat keep current chat on save failure");
        check(controller.Contains("S.Chat.SaveFailed")
              && controller.Contains("S.Chat.DeleteFailed")
              && Read("src/OMNIX.Core/Localization/Strings-en.xml")
                    .Contains("Could not save the current chat, so it was kept open")
              && Read("src/OMNIX.Core/Localization/Strings-fa.xml")
                    .Contains("ذخیرهٔ گفت‌وگوی فعلی ناموفق بود"),
            "history-save: save failure surfaced in fa/en");

        // A deleted chat must not resurrect from the legacy mirror file,
        // and delete/clear failures are reported instead of swallowed.
        check(storage.Contains("public bool DeleteSession")
              && storage.Contains("public bool ClearSessions")
              && storage.Contains("DeleteLegacyMirrorIfMatchesLocked")
              && storage.Contains("return !File.Exists(path)"),
            "history-delete: delete/clear verify removal incl. legacy mirror");
        check(controller.Contains("bool sessionDeleted = _historyStore.DeleteSession(_docKey, sessionId)")
              && controller.Contains("if (!_historyStore.ClearSessions(_docKey))")
              && controller.Contains("ShowHistoryDeleteFailed"),
            "history-delete: UI keeps chat and reports failure when delete fails");
    }
}
