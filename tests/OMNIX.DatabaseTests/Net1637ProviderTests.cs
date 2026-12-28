using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Storage;

// Providers/update/settings bug-hunt lane 16:37 (2026-12-23), fresh hunt
// on top of 85b789c. Regression tests for: legacy function_call
// object-form argument duplication, Anthropic content_block_start
// initial text/thinking loss, and cross-process SavedModels array
// merge dropping the other host's additions. Mock provider only; no
// live provider, no real key.
public static class Net1637ProviderTests
{
    private sealed class MockProvider : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public const string BaseUrl = "https://mock.invalid/v1";

        public MockProvider(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(_respond(request));
        }
    }

    private static HttpResponseMessage Sse(params string[] dataLines)
    {
        var sb = new StringBuilder();
        foreach (string line in dataLines)
            sb.Append("data: ").Append(line).Append("\n\n");
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(sb.ToString(), Encoding.UTF8,
                "text/event-stream")
        };
    }

    private static ChatResponse Send(MockProvider mock,
        CustomApiMode mode = CustomApiMode.OpenAi)
    {
        var client = new OpenAiCompatibleClient(MockProvider.BaseUrl, "Mock",
            null, false, null, false, mode, mock);
        var request = new ChatRequest
        {
            SystemPrompt = "sys",
            History = new List<ChatTurn>(),
            UserTurn = new ChatTurn { Role = ChatRole.User, Text = "hello" },
            UseNativeTools = true
        };
        return client.SendAsync(request, "sk-testmarker-not-real",
            "mock-model", d => { }, CancellationToken.None)
            .GetAwaiter().GetResult();
    }

    public static void Run(Action<bool, string> check)
    {
        // Legacy function_call with cumulative object-form arguments:
        // each delta carries the whole object; appending duplicated it.
        {
            var mock = new MockProvider(req => Sse(
                "{\"choices\":[{\"delta\":{\"function_call\":{\"name\":\"read_document_map\",\"arguments\":{\"offset\":3}}}}]}",
                "{\"choices\":[{\"delta\":{\"function_call\":{\"arguments\":{\"offset\":3,\"limit\":9}}}}]}",
                "{\"choices\":[{\"delta\":{},\"finish_reason\":\"function_call\"}]}",
                "[DONE]"));
            var resp = Send(mock);
            check(resp.ToolCalls != null && resp.ToolCalls.Count == 1 &&
                  resp.ToolCalls[0].Name == "read_document_map" &&
                  resp.ToolCalls[0].ArgumentsJson == "{\"offset\":3,\"limit\":9}",
                "net1637: legacy function_call object arguments replace, not duplicate");
        }

        // Legacy function_call string fragments still append.
        {
            var mock = new MockProvider(req => Sse(
                @"{""choices"":[{""delta"":{""function_call"":{""name"":""read_document_map"",""arguments"":""{\""off""}}}]}",
                @"{""choices"":[{""delta"":{""function_call"":{""arguments"":""set\"":3}""}}}]}",
                "{\"choices\":[{\"delta\":{},\"finish_reason\":\"function_call\"}]}",
                "[DONE]"));
            var resp = Send(mock);
            check(resp.ToolCalls != null && resp.ToolCalls.Count == 1 &&
                  resp.ToolCalls[0].ArgumentsJson == "{\"offset\":3}",
                "net1637: legacy function_call string fragments still assemble");
        }

        // Anthropic-compatible gateway puts first text in block start.
        {
            var mock = new MockProvider(req => Sse(
                "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"thinking\",\"thinking\":\"plan\"}}",
                "{\"type\":\"content_block_start\",\"index\":1,\"content_block\":{\"type\":\"text\",\"text\":\"Hello \"}}",
                "{\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"text_delta\",\"text\":\"world\"}}",
                "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"}}",
                "{\"type\":\"message_stop\"}"));
            var resp = Send(mock, CustomApiMode.Anthropic);
            check(resp.Text == "Hello world" && resp.ReasoningChars >= 4,
                "net1637: anthropic content_block_start text/thinking kept");
        }

        // Cross-process SavedModels: both hosts add a model; both survive.
        {
            var baseState = JObject.Parse(
                "{\"SavedModels\":{\"groq\":[\"model-a\"]}}");
            var current = JObject.Parse(
                "{\"SavedModels\":{\"groq\":[\"model-a\",\"model-local\"]}}");
            var remote = JObject.Parse(
                "{\"SavedModels\":{\"groq\":[\"model-a\",\"model-remote\"]}}");
            var merged = SettingsMerge.MergeSettings(baseState, current, remote);
            var list = (JArray)merged["SavedModels"]["groq"];
            check(list.Count == 3 &&
                  list.ToString().IndexOf("model-local", StringComparison.Ordinal) >= 0 &&
                  list.ToString().IndexOf("model-remote", StringComparison.Ordinal) >= 0,
                "net1637: saved-models merge keeps both hosts' additions");
        }

        // Deletion on one side honoured while the other side adds.
        {
            var baseState = JObject.Parse(
                "{\"SavedModels\":{\"groq\":[\"model-a\",\"model-b\"]}}");
            var current = JObject.Parse(
                "{\"SavedModels\":{\"groq\":[\"model-a\"]}}");
            var remote = JObject.Parse(
                "{\"SavedModels\":{\"groq\":[\"model-a\",\"model-b\",\"model-c\"]}}");
            var merged = SettingsMerge.MergeSettings(baseState, current, remote);
            var list = (JArray)merged["SavedModels"]["groq"];
            check(list.Count == 2 &&
                  list.ToString().IndexOf("model-b", StringComparison.Ordinal) < 0 &&
                  list.ToString().IndexOf("model-c", StringComparison.Ordinal) >= 0,
                "net1637: saved-models merge honours deletion plus remote addition");
        }

        // Key-shaped values pasted into the model box never reach the
        // monitor, even with separators; real model ids still pass.
        check(OMNIX.Core.Ui.SettingsInput.SafeMonitorToken(
                  "sk-" + "proj-AbCd1234EfGh5678IjKl9012") == "<invalid>" &&
              OMNIX.Core.Ui.SettingsInput.SafeMonitorToken(
                  "gsk" + "_AbCd1234EfGh5678IjKl9012MnOp") == "<invalid>" &&
              OMNIX.Core.Ui.SettingsInput.SafeMonitorToken(
                  "AI" + "zaAbCd1234EfGh5678IjKl9012") == "<invalid>" &&
              OMNIX.Core.Ui.SettingsInput.SafeMonitorToken(
                  "AbCd1234-EfGh5678_IjKl9012-MnOp3456") == "<invalid>",
            "net1637: separator key shapes blocked from monitor token");
        check(OMNIX.Core.Ui.SettingsInput.SafeMonitorToken(
                  "meta-llama/llama-3.3-70b-instruct:free") ==
                  "meta-llama/llama-3.3-70b-instruct:free" &&
              OMNIX.Core.Ui.SettingsInput.SafeMonitorToken(
                  "Qwen/Qwen3-32B") == "Qwen/Qwen3-32B",
            "net1637: real long model ids still pass monitor token");

        // Empty tool_calls:[] beside legacy function_call (streaming):
        // the call must not be swallowed.
        {
            var mock = new MockProvider(req => Sse(
                "{\"choices\":[{\"delta\":{\"tool_calls\":[],\"function_call\":{\"name\":\"read_document_map\",\"arguments\":\"{\\\"offset\\\":3}\"}}}]}",
                "{\"choices\":[{\"delta\":{},\"finish_reason\":\"function_call\"}]}",
                "[DONE]"));
            var resp = Send(mock);
            check(resp.ToolCalls != null && resp.ToolCalls.Count == 1 &&
                  resp.ToolCalls[0].ArgumentsJson == "{\"offset\":3}",
                "net1637: empty tool_calls does not swallow legacy call (stream)");
        }

        // Same, non-streaming JSON body.
        {
            var mock = new MockProvider(req => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"choices\":[{\"message\":{\"content\":\"\",\"tool_calls\":[],\"function_call\":{\"name\":\"read_document_map\",\"arguments\":\"{\\\"offset\\\":5}\"}},\"finish_reason\":\"function_call\"}]}",
                    Encoding.UTF8, "application/json")
            });
            var resp = Send(mock);
            check(resp.ToolCalls != null && resp.ToolCalls.Count == 1 &&
                  resp.ToolCalls[0].ArgumentsJson == "{\"offset\":5}",
                "net1637: empty tool_calls does not swallow legacy call (json)");
        }

        // Usage-only trailer chunk (empty choices) after finish_reason
        // is metadata, not malformed/post-terminal payload.
        {
            var mock = new MockProvider(req => Sse(
                "{\"choices\":[{\"delta\":{\"content\":\"hi\"},\"finish_reason\":\"stop\"}]}",
                "{\"choices\":[],\"usage\":{\"prompt_tokens\":3,\"completion_tokens\":1}}",
                "[DONE]"));
            var resp = Send(mock);
            check(resp.Text == "hi" && resp.PromptTokens == 3,
                "net1637: empty-choices usage trailer accepted");
        }

        // Real long model ids are not key shapes; UUIDs and lowercase
        // random-chunk keys are.
        check(OMNIX.Core.Ui.SettingsInput.SafeMonitorToken(
                  "DeepSeek-R1-Distill-Qwen-32B-Instruct") ==
                  "DeepSeek-R1-Distill-Qwen-32B-Instruct" &&
              OMNIX.Core.Ui.SettingsInput.SafeMonitorToken(
                  "llama-3-1-405b-instruct-turbo-fp8-quantized") ==
                  "llama-3-1-405b-instruct-turbo-fp8-quantized" &&
              OMNIX.Core.Ui.SettingsInput.SafeMonitorToken(
                  "550e8400-e29b-41d4-a716-446655440000") == "<invalid>" &&
              OMNIX.Core.Ui.SettingsInput.SafeMonitorToken(
                  "abcd1234-efgh5678-ijkl9012-mnop3456") == "<invalid>",
            "net1637: long model ids pass, uuid/chunk keys blocked");

        // Source contracts for wiring not compiled here (WPF view,
        // catalog HTTP): key persist compares against the loaded
        // value, catalog dedupe keeps duplicate-entry evidence.
        {
            string view = Source("src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
            string hf = Source("src/OMNIX.Core/AiGateway/Adapters/HuggingFaceAdapter.cs");
            string orr = Source("src/OMNIX.Core/AiGateway/Adapters/OpenRouterAdapter.cs");
            check(view.IndexOf("(_loadedApiKey ?? \"\").Trim()",
                      StringComparison.Ordinal) >= 0 &&
                  hf.IndexOf("if (seenBase.Add(id)) baseModels.Add(id);",
                      StringComparison.Ordinal) >= 0 &&
                  orr.IndexOf("if (seenIds.Add(id)) all.Add(id);",
                      StringComparison.Ordinal) >= 0,
                "net1637: loaded-key persist + catalog dedupe-merge contracts");
        }

        // Non-string arrays keep the old local-wins scalar rule.
        {
            var baseState = JObject.Parse("{\"X\":[1]}");
            var current = JObject.Parse("{\"X\":[1,2]}");
            var remote = JObject.Parse("{\"X\":[1,3]}");
            var merged = SettingsMerge.MergeSettings(baseState, current, remote);
            check(merged["X"].ToString().IndexOf("2", StringComparison.Ordinal) >= 0 &&
                  merged["X"].ToString().IndexOf("3", StringComparison.Ordinal) < 0,
                "net1637: non-string arrays keep local-wins merge");
        }
    }

    private static string Source(string relative)
    {
        string dir = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = Path.Combine(dir, relative);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            dir = Path.GetDirectoryName(dir);
        }
        return "";
    }
}
