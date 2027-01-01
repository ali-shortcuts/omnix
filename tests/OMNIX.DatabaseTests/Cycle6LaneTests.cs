using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Cycle6: shard rebalance pins, prompt duplication guard,
// Word Afghan-document routing surface.
internal static class Cycle6LaneTests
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
        string root = RepoRoot();
        check(root != null, "cycle6 repo root found");
        if (root == null) return;
        string program = Read(root,
            "tests/OMNIX.DatabaseTests/Program.cs");
        check(program.Contains("{ 10, 14, 6, 7, 0, 1, 8, 9 }"),
            "cycle6 cap head slice on lightest shard 10");
        check(program.Contains(
            "if (InShard(373)) { ToolCallFuzzTests"),
            "cycle6 tool fuzz off TrainingModes shard 12");
        string gateway = Read(root,
            "src/OMNIX.Core/AiGateway/AiGateway.cs");
        check(gateway.Contains("databaseBuild\n                        ? learning.PromptHint()"),
            "cycle6 proven hint only on database rounds");
        check(gateway.Contains("استعلام، پیشنهاد، درخواستی، تقدیرنامه"),
            "cycle6 Word Afghan docs route to template_letter");
        string playbook = Read(root,
            "src/OMNIX.Core/Agent/Playbooks/Word.md");
        check(playbook.Contains("استعلام") &&
              playbook.Contains("document.template_letter"),
            "cycle6 Word playbook استعلام routing");
        string workflow = Read(root,
            ".github/workflows/database-tests.yml");
        check(workflow.Contains("cap10x on 0/1/6/7/8/9/10/14"),
            "cycle6 workflow shard comment matches code");
        check(ToolCallParser.Parse(
            "<tool_response>{\"name\":\"write_to_cell\"," +
            "\"args\":{\"sheet\":\"S\",\"address\":\"A1\"," +
            "\"value\":5}}</tool_response>") == null,
            "cycle6 echoed tool_response never re-executes");
        check(ToolCallParser.Parse(
            "Observation: {\"tool\":\"write_to_cell\"," +
            "\"args\":{\"sheet\":\"S\",\"address\":\"A1\"," +
            "\"value\":5}}") == null,
            "cycle6 echoed Observation never re-executes");
        var env = ToolCallParser.Parse(
            "{\"functionName\":\"write_to_cell\"," +
            "\"functionArgs\":{\"sheet\":\"S\"," +
            "\"address\":\"A1\",\"value\":5}}");
        check(env != null && env.Name == "write_to_cell",
            "cycle6 functionName/functionArgs envelope");
        var rpc = ToolCallParser.Parse(
            "{\"method\":\"write_to_cell\",\"params\":" +
            "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}}");
        check(rpc != null && rpc.Name == "write_to_cell",
            "cycle6 JSON-RPC method/params envelope");
        check(ToolCallParser.Parse(
            "{\"command\":\"rm\",\"params\":{}}") == null,
            "cycle6 non-whitelisted command stays null");
        var reveal = JObject.Parse(
            "{\"tool_input\":{\"sheetName\":\"اجناس\"," +
            "\"cellAddress\":\"اجناس!A4:اجناس!I4\"}}");
        check(RuntimeDiagnosticJournal
                .RevealTargetDetailFromArgs(reveal) ==
            ";sheet=اجناس;address=A4:I4",
            "cycle6 reveal tool_input aliases qualified range");
        string skill = Read(root, "skills/word-document/SKILL.md");
        check(skill.Contains("document.template_letter") &&
              skill.Contains("استعلام"),
            "cycle6 word skill names typed templates");
    }
}
