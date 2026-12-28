using System;
using System.IO;
using OMNIX.Core.Security;

// Provider/mode/settings bug-hunt lane (2026-12-24 21:37): completion
// review of the cancelled 20:37 lane plus fresh finds in the same
// surfaces. The 20:37 checks live in BughuntNet2037Tests.
public static class BughuntNet2137xTests
{
    private static bool EndpointOk(string url)
    {
        Uri uri; EndpointClass cls; EndpointError err;
        return EndpointPolicy.TryValidateCustomEndpoint(
            url, out uri, out cls, out err);
    }

    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            dir = dir.Parent;
        string path = dir != null ? dir.FullName : Directory.GetCurrentDirectory();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    public static void Run(Action<bool, string> check)
    {
        // A dotted metadata quad ENDING the hostname (prefix label, no
        // suffix) was the one position the embedded-quad scan skipped.
        check(!EndpointOk("https://app.169.254.169.254/v1") &&
              !EndpointOk("https://x.y.169.254.169.254/v1") &&
              EndpointPolicy.IsMetadataHost("app.169.254.169.254") &&
              EndpointOk("https://app.203.0.113.7/v1") &&
              !EndpointOk("http://app.203.0.113.7/v1") &&
              EndpointOk("https://203.0.113.7/v1"),
            "net2137x: trailing embedded metadata quad is blocked, public stays HTTPS-only");

        // Ollama's loopback guard also rejects non-HTTP schemes and
        // userinfo/query/fragment smuggled into the local base URL.
        // (Adapters are not compiled into this test project, so this
        // is a source check like the 20:37 lane's Ollama check.)
        string ollama = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "OllamaAdapter.cs");
        check(ollama.Contains("Uri.UriSchemeHttp") &&
              ollama.Contains("uri.UserInfo") &&
              ollama.Contains("uri.Query") &&
              ollama.Contains("uri.Fragment") &&
              ollama.Contains("EndpointClass.Loopback"),
            "net2137x: Ollama refuses non-loopback, non-HTTP and credential-carrying base URLs");
    }
}
