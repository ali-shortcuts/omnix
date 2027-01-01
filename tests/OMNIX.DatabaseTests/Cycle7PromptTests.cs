using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Cycle7 PROMPT lane: one canonical tool-call envelope across
// system prompt, playbooks, repairs, fallbacks and the probe;
// playbook slim/dedup pins so the diet cannot silently regrow.
internal static class Cycle7PromptTests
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
        check(root != null, "cycle7 repo root found");
        if (root == null) return;

        // Canonical text envelope: one byte-identical notice.
        string notice = ProviderProtocol.TextTransportNotice;
        check(notice.Contains("no native functions are offered") &&
              notice.Contains("```omnix_tool") &&
              notice.Contains("\"tool\":\"<tool name>\"") &&
              notice.Contains("never send it bare") &&
              notice.Contains("dotted"),
            "cycle7 text transport notice is canonical envelope");
        var parsed = ToolCallParser.Parse(
            "```omnix_tool\n{\"tool\":\"write_to_cell\",\"args\":" +
            "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":5}}\n```");
        check(parsed != null && parsed.Name == "write_to_cell",
            "cycle7 canonical fenced envelope parses");

        string gateway = Read(root,
            "src/OMNIX.Core/AiGateway/AiGateway.cs");
        check(gateway.Contains("TOOL CALL FORMAT") &&
              gateway.Contains("its parameters ARE the args object") &&
              gateway.Contains("never wrap them in {tool,args}") &&
              gateway.Contains("never send bare") &&
              gateway.Contains("is NOT a tool: call " +
                  "execute_office_capability"),
            "cycle7 system prompt maps shorthand to both transports");
        check(!gateway.Contains("Only when no native tools are " +
                  "offered, return ONLY one fenced"),
            "cycle7 conditional-only envelope wording gone");
        check(gateway.Contains("req.SystemPrompt = " +
                  "(req.SystemPrompt ?? \"\") +") &&
              gateway.Contains("TextTransportNotice"),
            "cycle7 text-protocol turn appends tail notice");
        check(gateway.Contains("Native functions are NOT offered " +
                  "next turn") &&
              !gateway.Contains("(native tool function, or " +
                  "```omnix_tool"),
            "cycle7 raw-XML repair does not offer native again");
        check(gateway.Contains("ONE smaller tool call now and " +
                  "nothing else, using text transport"),
            "cycle7 truncated repair names text transport");

        foreach (string fallback in new[]
        {
            "src/OMNIX.Core/AiGateway/Http/" +
                "OpenAiCompatibleClient.cs",
            "src/OMNIX.Core/AiGateway/Adapters/GeminiAdapter.cs",
            "src/OMNIX.Core/AiGateway/Adapters/OllamaAdapter.cs"
        })
            check(Read(root, fallback).Contains(
                      "ProviderProtocol.TextTransportNotice"),
                "cycle7 native-rejection fallback notice: " +
                Path.GetFileName(fallback));

        string diagnostics = Read(root,
            "src/OMNIX.Core/AiGateway/ProviderDiagnostics.cs");
        check(diagnostics.Contains("```omnix_tool\\n" +
                  "{\\\"tool\\\":\\\"read_office_access\\\"") &&
              !diagnostics.Contains("<tool_call>omnix_tool"),
            "cycle7 probe teaches canonical fence only");

        // Pending-step NextAction: the step object is not the
        // envelope; id/checks must never ride as args.
        var plan = new ExecutionPlan();
        plan.Begin("Write one into A1", true);
        plan.SubmitCompiled(new JArray
        {
            new JObject
            {
                ["id"] = "s1", ["tool"] = "write_to_cell",
                ["args"] = new JObject
                    { ["sheet"] = "S", ["address"] = "A1",
                      ["value"] = 1 },
                ["checks"] = new JArray
                    { new JObject
                        { ["kind"] = "cell_value",
                          ["sheet"] = "S", ["address"] = "A1",
                          ["value"] = 1 } },
                ["cosmetic"] = false
            }
        }, HostType.Excel, null);
        check(plan.NextAction().Contains(
                  "execute exactly this next accepted step") &&
              plan.NextAction().Contains(
                  "never send id/checks as args"),
            "cycle7 pending step extracts tool+args only");

        // Playbook slim + dedup (chars; load = contract + host
        // [+ business], so a rule kept once in contract serves
        // every host and must not repeat in host/business).
        string contract = Read(root,
            "src/OMNIX.Core/Agent/Playbooks/contract.md");
        string excel = Read(root,
            "src/OMNIX.Core/Agent/Playbooks/Excel.md");
        string word = Read(root,
            "src/OMNIX.Core/Agent/Playbooks/Word.md");
        string ppt = Read(root,
            "src/OMNIX.Core/Agent/Playbooks/PowerPoint.md");
        string business = Read(root,
            "src/OMNIX.Core/Agent/Playbooks/business.md");
        check(contract.Length < 5600 && excel.Length < 2500 &&
              word.Length < 2200 && ppt.Length < 1750 &&
              business.Length < 1650,
            "cycle7 playbooks slimmed under caps");
        check(contract.Length + excel.Length + business.Length
                  < 9500,
            "cycle7 worst playbook bundle under 9500 chars");
        check(contract.Contains("1-12 steps") &&
              !contract.Contains("3-6 steps") &&
              !contract.Contains("20+ step"),
            "cycle7 one plan-size rule, no 3-6 vs 12 conflict");
        check(contract.Contains("exact:true") &&
              contract.Contains("table_content") &&
              !word.Contains("exact:true") &&
              !ppt.Contains("exact:true") &&
              !word.Contains("Count-only") &&
              !ppt.Contains("Count-only"),
            "cycle7 exact/table checks deduped into contract");
        check(contract.Contains("never a repeated data column") &&
              !word.Contains("repeated data column") &&
              !ppt.Contains("repeated data column") &&
              !business.Contains("repeated data column"),
            "cycle7 title-above-table stated once");
        check(excel.Contains("never multiply by purity again") &&
              !business.Contains("purity") &&
              !business.Contains("karat"),
            "cycle7 gold purity rule stated once (Excel)");
        check(excel.Contains("load_skill first") &&
              excel.IndexOf("load_skill first",
                  StringComparison.Ordinal) <
              excel.IndexOf("build_database ONCE",
                  StringComparison.Ordinal),
            "cycle7 Excel database order: skill before build");
        check(word.Contains("capability:'document." +
                  "template_letter',args:{") &&
              word.Contains("استعلام") &&
              !word.Contains("execute_office_capability document."),
            "cycle7 Word template capability nested, not flat");
        // Cycle13 CI-predict: integrator playbook slim
        // dropped "dotted ids" (cap-bound); needle tracks
        // the current nested-capability wording.
        check(ppt.Contains("via " +
                  "execute_office_capability") &&
              ppt.Contains("slide.layout_by_name"),
            "cycle7 PowerPoint capability ids nested");
        check(contract.Contains("cell_value") &&
              contract.Contains("shape_bounds") &&
              contract.Contains("paragraph.write") &&
              excel.Contains("gold_shop") &&
              business.Contains("paid+balance=total"),
            "cycle7 slimming kept load-bearing rules");
    }
}
