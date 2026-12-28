using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;

// Provider/mode/settings bug-hunt lane (2026-12-25 06:37): 06:07
// backlog (strong signature window exhaustible by 28+ strong-looking
// mentions; models past the 500 chat-menu cap) + fresh particles
// (JSON-escaped retry keys, weak-tier cross-stem exhaustion).
public static class BughuntNet0637Tests
{
    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            dir = dir.Parent;
        string path = dir != null ? dir.FullName : Directory.GetCurrentDirectory();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private static string ReadError(string body)
    {
        using (var response = new HttpResponseMessage(
                   System.Net.HttpStatusCode.BadRequest))
        {
            response.Content = new StringContent(body, Encoding.UTF8);
            return SseLineReader.ReadErrorBodyAsync(
                response, CancellationToken.None)
                .GetAwaiter().GetResult();
        }
    }

    // Mentions spaced past one window diameter so each earns its own
    // full window (no coveredTo dedupe rescue).
    private static string Mentions(string mention, int count)
    {
        var sb = new StringBuilder();
        sb.Append(new string('x', 100 * 1024));
        for (int i = 0; i < count; i++)
        {
            sb.Append(mention).Append(i).Append("; ");
            sb.Append(new string('x', 3000));
        }
        return sb.ToString();
    }

    public static void Run(Action<bool, string> check)
    {
        string tail = new string('y', 100 * 1024);

        // Strong-looking tool mentions (stem + rejection phrase in
        // an echoed catalog) filled the whole 36K strong tier, so a
        // later max_tokens signature of a DIFFERENT stem was lost:
        // the cap-name resend never fired.
        string capBody = ReadError(
            Mentions("tool entry is not supported in catalog ", 60) +
            " 'max_tokens' is not supported, use " +
            "'max_completion_tokens' " + tail);
        check(ProviderProtocol.LooksLikeMaxTokensRejection(400, capBody),
            "net0637 max_tokens signature after strong tool mentions retained");

        string toolBody = ReadError(
            Mentions("'max_tokens' is not supported for entry ", 60) +
            " tools are not supported by this model " + tail);
        check(ProviderProtocol.LooksLikeNativeToolRejection(400, toolBody),
            "net0637 tool signature after strong max_tokens mentions retained");

        string guardBody = ReadError(
            Mentions("\"retry_after_seconds\": 7, invalid entry ", 60) +
            " No endpoints available matching your guardrail " +
            "restrictions and data policy " + tail);
        check(guardBody.IndexOf(
                  "No endpoints available matching your guardrail",
                  StringComparison.OrdinalIgnoreCase) >= 0,
            "net0637 guardrail signature after strong retry mentions retained");

        string retryBody = ReadError(
            Mentions("guardrail restrictions entry invalid ", 60) +
            " {\"retry_after_seconds\": 42} " + tail);
        check(ProviderProtocol.BodyRetryAfterSeconds(retryBody) == 42,
            "net0637 retry-after after strong guardrail mentions retained");

        // Weak tier, same cross-stem exhaustion: harmless tool
        // mentions filled 12K, a later weak guardrail mention lost.
        string weakBody = ReadError(
            Mentions("the tool catalog entry is fine ", 60) +
            " guardrail profile marker-zz " + tail);
        check(weakBody.IndexOf("marker-zz",
                  StringComparison.Ordinal) >= 0,
            "net0637 weak guardrail mention after weak tool mentions retained");

        check(capBody.Length < 200 * 1024 && retryBody.Length < 200 * 1024,
            "net0637 retained error body stays bounded");

        // Fresh: JSON string escapes in retry keys are the same key
        // on the wire ("retry\u005fafter_seconds"); DetectionText
        // already decodes them for rejection signatures, but the
        // retry scan matched only the literal spelling and resent
        // against the provider's explicit wait.
        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"retry\\u005fafter_seconds\": 42}") == 42,
            "net0637 escaped retry_after_seconds key read");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"retry\\u0044elay\": \"30s\"}") == 30,
            "net0637 escaped retryDelay key read");

        // Healthy (disprove): escaped max_tokens already detected.
        check(ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "'max\\u005ftokens' is not supported, use " +
                  "'max_completion_tokens'"),
            "net0637 escaped max_tokens signature detected (healthy)");

        // Backlog: models past the 500 chat-menu cap. The selected
        // model itself could fall past the cap (late provider /
        // long kept list), leaving no checked row and no way to
        // re-pick it from chat. Selected row must come first.
        string chat = Source("src", "OMNIX.Core", "Ui", "Views",
            "ChatView.xaml.cs");
        int menuAt = chat.IndexOf("private void OnModelMenu",
            StringComparison.Ordinal);
        string menu = menuAt >= 0
            ? chat.Substring(menuAt,
                Math.Min(6000, chat.Length - menuAt)) : "";
        check(menu.Contains("selectedModelFirst") &&
              menu.Contains("MaxModelMenuItems"),
            "net0637 chat model menu puts selected model before cap");

        // Healthy (disprove): Ctrl+C range selection cannot go
        // stale across a chat reload and copy the wrong bubbles
        // instead of stopping.
        int reloadAt = chat.IndexOf("public void ReloadMessages",
            StringComparison.Ordinal);
        string reload = reloadAt >= 0
            ? chat.Substring(reloadAt,
                Math.Min(1200, chat.Length - reloadAt)) : "";
        int clearAt = reload.IndexOf("ClearRangeSelection()",
            StringComparison.Ordinal);
        int bubblesAt = reload.IndexOf("_bubbles.Clear()",
            StringComparison.Ordinal);
        check(clearAt >= 0 && bubblesAt > clearAt,
            "net0637 reload clears range selection first (healthy)");

        // Healthy (disprove): normalization trims a pending model
        // but never moves the selected provider/model by itself
        // (selected-model-stays; no silent switch).
        var settings = new OmnixSettings
        {
            SelectedProviderId = "gemini",
            PendingProviderId = " openrouter ",
            PendingModel = " some-model "
        };
        settings.ClampLimits();
        check(settings.SelectedProviderId == "gemini" &&
              settings.PendingProviderId == "openrouter" &&
              settings.PendingModel == "some-model",
            "net0637 normalization keeps selected provider (healthy)");
    }
}
