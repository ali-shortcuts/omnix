using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Logging;
using OMNIX.Core.Localization;
using OMNIX.Core.Tools;
using OMNIX.Core.Settings;
using OMNIX.Core.Ui;

// Golden/contract tests for the deterministic database engine.
// Pure logic only (spec validation, compiler plan, Jalali, templates):
// runs on Linux/macOS/Windows with `dotnet run`, no Office required.
// Exit code 0 = all passed.
internal static class Program
{
    private static int _passed, _failed;

    private static void Check(bool condition, string name, string detail = null)
    {
        if (condition) { _passed++; Console.WriteLine("PASS " + name); }
        else { _failed++; Console.WriteLine("FAIL " + name + (detail == null ? "" : " :: " + detail)); }
    }

    private static void Eq(object expected, object actual, string name)
    {
        Check(object.Equals(expected, actual), name,
            "expected <" + expected + "> got <" + actual + ">");
    }

    private static string TemplateReader(string fileName)
    {
        // Embedded in the test assembly with the same logical names as OMNIX.Core.
        using (var stream = typeof(Program).Assembly.GetManifestResourceStream("OMNIX.Agent." + fileName))
        {
            if (stream == null) throw new InvalidOperationException("missing " + fileName);
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
        }
    }

    private static DatabaseSpec LoadTemplate(string name, JObject parameters = null)
    {
        List<string> errors;
        var spec = DatabaseTemplates.Load(name, parameters ?? new JObject(), out errors, TemplateReader);
        Check(spec != null, "template loads: " + name, string.Join("; ", errors));
        return spec;
    }

    private static CompiledStage Stage(CompiledDatabasePlan plan, string id)
    {
        return plan.Stages.FirstOrDefault(s => s.Id == id);
    }

    private static string FormulaAt(CompiledStage createStage, int row, int col)
    {
        var cell = ((JArray)createStage.Args["rows"])[row][col] as JObject;
        return cell == null ? null : (string)cell["formula"];
    }


    private static int _shardIndex = -1, _shardCount = 1;
    private static void EnsureShard()
    {
        if (_shardIndex < 0)
        {
            _shardIndex = 0;
            string spec = Environment.GetEnvironmentVariable("OMNIX_SHARD");
            if (!string.IsNullOrEmpty(spec))
            {
                string[] parts = spec.Split('/');
                int i, n;
                if (parts.Length == 2 && int.TryParse(parts[0], out i)
                    && int.TryParse(parts[1], out n) && n > 0 && i >= 0 && i < n)
                {
                    _shardIndex = i;
                    _shardCount = n;
                }
            }
        }
    }

    private static bool InShard(int groupIndex)
    {
        EnsureShard();
        return groupIndex % _shardCount == _shardIndex;
    }

    // One oversized group split into `parts` slices assigned to
    // explicit shard slots, without renumbering any other
    // group. Full suite (shardCount 1) runs every part; each
    // part runs exactly once for any shard count. Slots avoid
    // the training-heavy groups (Trainer/TrainingModes/Max are
    // groups 139/140/141: shards 3/4/5 of 8, 11/12/13 of 16 --
    // shard 4 measured ~23 min on 1.5 shared CPUs vs 1.5-4 min
    // for the others). At 16 shards (CI) every slice gets its
    // own shard. Head slice (part 0, parses the full corpus)
    // sits on lightest shard 10, part 1 on light shard 14;
    // heavy shards 2/3 and training 11/12/13 carry no cap
    // slice. ToolCallLane/Fuzz group 373 -> shard 5, off the
    // TrainingModes shard 12.
    private static readonly int[] CapPartShard =
        { 10, 14, 6, 7, 0, 1, 8, 9 };

    private static bool InShardPart(int part)
    {
        EnsureShard();
        return CapPartShard[part] % _shardCount == _shardIndex;
    }

    private static int Main(string[] args)
    {
        // Unbuffered stdout: PASS/FAIL lines used to sit in the
        // pipe buffer for minutes, so a timed-out shard's log
        // ended thousands of checks before the test that
        // actually stalled (shard 4/16 appeared stuck in
        // SkillEval while it was in BughuntNet2207Tests).
        Console.SetOut(new StreamWriter(
            Console.OpenStandardOutput(), new UTF8Encoding(false))
            { AutoFlush = true });
        // Isolate the monitor/log root per test process. Tests
        // that do not set OverrideLogsDir (and every test after
        // one resets it to null) otherwise record into the real
        // shared user logs dir: locally a 20 MB omnix-bugs.json
        // contended by every parallel lane under the monitor's
        // cross-process mutex, each synchronous error persist
        // re-summarizing/re-sealing/rewriting the whole document
        // (shard 4/16 timeout). OMNIX_TEST_LOGS_DIR pins the
        // folder when a run's bug file must be inspected.
        string harnessLogs =
            Environment.GetEnvironmentVariable("OMNIX_TEST_LOGS_DIR");
        if (string.IsNullOrEmpty(harnessLogs))
            harnessLogs = Path.Combine(Path.GetTempPath(),
                "omnix-tests-" + Guid.NewGuid().ToString("N"),
                "logs");
        Directory.CreateDirectory(harnessLogs);
        BugMonitor.DefaultLogsDirForTests = harnessLogs;
        // Subset filters: `modes` = corpus/training, `monitor` =
        // monitor tests. No args = full suite (CI).
        // Targeted runs: OMNIX_TEST_FILTER=db0007 runs only that lane's
        // regressions (full suite is long; bug-hunt cycles run targeted).
        string filter = Environment.GetEnvironmentVariable("OMNIX_TEST_FILTER");
        if (filter == "cycle13")
        {
            Cycle13ToolTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "cycle13word")
        {
            Cycle13WordPptTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "cycle12" || filter == "cycle12word")
        {
            if (filter == "cycle12") Cycle12ToolTests.Run((ok, name) => Check(ok, name));
            else Cycle12WordPptTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "cycle11")
        {
            Cycle11ToolTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "cycle10")
        {
            Cycle10ToolTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "cycle9")
        {
            Cycle9ToolTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "cycle8")
        {
            Cycle8ToolTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "cycle7")
        {
            Cycle7ToolTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "toolcall")
        {
            ToolCallLaneTests.Run((ok, name) => Check(ok, name));
            ToolCallFuzzTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "toollane")
        {
            ToolLaneTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "batchlane")
        {
            BatchLaneTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "stagelane")
        {
            StageLaneTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "uxlane")
        {
            UxLaneTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "speedlane")
        {
            SpeedLaneTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "misc")
        {
            LongPromptTests.Run((ok, name) => Check(ok, name));
            DocsVersionTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "v03lanec")
        {
            V03LaneCTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "dump-pack")
        {
            // Maintenance: regenerate knowledge/knowledge-pack.json from
            // the bundled pack (templates changed => seed recipes drift).
            string path = Environment.GetEnvironmentVariable("OMNIX_PACK_PATH");
            File.WriteAllText(path, KnowledgePack.BundledPack().Serialize() + "\n");
            Console.WriteLine("pack written: " + path);
            return 0;
        }
        if (filter == "v03lanea")
        {
            VerifyRootCauseTests.Run(Check, Eq);
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "monitor-laned")
        {
            MonitorCompletenessTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "retrieval")
        {
            RetrievalQualityLaneTests.Run((ok, name, detail) => Check(ok, name, detail));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "monitor-retrieval")
        {
            MonitorRetrievalLaneTests.Run((ok, name, detail) => Check(ok, name, detail));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1307" || filter == "db1307-related")
        {
            BughuntDb1307Tests.Run(Check, Eq);
            if (filter == "db1307-related")
            {
                BughuntDb1237Tests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1107bTests.Run(Check, Eq);
                BughuntDb1107Tests.Run((ok, name) => Check(ok, name));
                BughuntDb1037Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneDbSkillTests.Run(Check, Eq);
                CompositionTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1237" || filter == "db1237-related")
        {
            BughuntDb1237Tests.Run(Check, Eq);
            if (filter == "db1237-related")
            {
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1107Tests.Run((ok, name) => Check(ok, name));
                BughuntDb1037Tests.Run(Check, Eq);
                BughuntDb0937Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneDbSkillTests.Run(Check, Eq);
                CompositionTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1037d27" || filter == "db1037d27-related")
        {
            BughuntDb1037d27Tests.Run(Check, Eq);
            if (filter == "db1037d27-related")
            {
                BughuntDb1007d27Tests.Run(Check, Eq);
                BughuntDb0937d27Tests.Run(Check, Eq);
                BughuntDb0907d27Tests.Run(Check, Eq);
                BughuntDb0837d27Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1007d27" || filter == "db1007d27-related")
        {
            BughuntDb1007d27Tests.Run(Check, Eq);
            if (filter == "db1007d27-related")
            {
                BughuntDb0937d27Tests.Run(Check, Eq);
                BughuntDb0907d27Tests.Run(Check, Eq);
                BughuntDb0837d27Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0937d27" || filter == "db0937d27-related")
        {
            BughuntDb0937d27Tests.Run(Check, Eq);
            if (filter == "db0937d27-related")
            {
                BughuntDb0907d27Tests.Run(Check, Eq);
                BughuntDb0837d27Tests.Run(Check, Eq);
                BughuntDb0807d27Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0907d27" || filter == "db0907d27-related")
        {
            BughuntDb0907d27Tests.Run(Check, Eq);
            if (filter == "db0907d27-related")
            {
                BughuntDb0837d27Tests.Run(Check, Eq);
                BughuntDb0807d27Tests.Run(Check, Eq);
                BughuntDb0737d27Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0837d27" || filter == "db0837d27-related")
        {
            BughuntDb0837d27Tests.Run(Check, Eq);
            if (filter == "db0837d27-related")
            {
                BughuntDb0807d27Tests.Run(Check, Eq);
                BughuntDb0737d27Tests.Run(Check, Eq);
                BughuntDb0707d27Tests.Run(Check, Eq);
                BughuntDb0637d27Tests.Run(Check, Eq);
                BughuntDb0607d27Tests.Run(Check, Eq);
                BughuntDb0537d27Tests.Run(Check, Eq);
                BughuntDb0507d27Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0807d27" || filter == "db0807d27-related")
        {
            BughuntDb0807d27Tests.Run(Check, Eq);
            if (filter == "db0807d27-related")
            {
                BughuntDb0737d27Tests.Run(Check, Eq);
                BughuntDb0707d27Tests.Run(Check, Eq);
                BughuntDb0637d27Tests.Run(Check, Eq);
                BughuntDb0607d27Tests.Run(Check, Eq);
                BughuntDb0537d27Tests.Run(Check, Eq);
                BughuntDb0507d27Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0737d27" || filter == "db0737d27-related")
        {
            BughuntDb0737d27Tests.Run(Check, Eq);
            if (filter == "db0737d27-related")
            {
                BughuntDb0707d27Tests.Run(Check, Eq);
                BughuntDb0637d27Tests.Run(Check, Eq);
                BughuntDb0607d27Tests.Run(Check, Eq);
                BughuntDb0537d27Tests.Run(Check, Eq);
                BughuntDb0507d27Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0707d27" || filter == "db0707d27-related")
        {
            BughuntDb0707d27Tests.Run(Check, Eq);
            if (filter == "db0707d27-related")
            {
                BughuntDb0637d27Tests.Run(Check, Eq);
                BughuntDb0607d27Tests.Run(Check, Eq);
                BughuntDb0537d27Tests.Run(Check, Eq);
                BughuntDb0507d27Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0637d27" || filter == "db0637d27-related")
        {
            BughuntDb0637d27Tests.Run(Check, Eq);
            if (filter == "db0637d27-related")
            {
                BughuntDb0607d27Tests.Run(Check, Eq);
                BughuntDb0537d27Tests.Run(Check, Eq);
                BughuntDb0507d27Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0607d27" || filter == "db0607d27-related")
        {
            BughuntDb0607d27Tests.Run(Check, Eq);
            if (filter == "db0607d27-related")
            {
                BughuntDb0537d27Tests.Run(Check, Eq);
                BughuntDb0507d27Tests.Run(Check, Eq);
                BughuntDb0437d27Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0537d27" || filter == "db0537d27-related")
        {
            BughuntDb0537d27Tests.Run(Check, Eq);
            if (filter == "db0537d27-related")
            {
                BughuntDb0507d27Tests.Run(Check, Eq);
                BughuntDb0437d27Tests.Run(Check, Eq);
                BughuntDb0407d27Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0507d27" || filter == "db0507d27-related")
        {
            BughuntDb0507d27Tests.Run(Check, Eq);
            if (filter == "db0507d27-related")
            {
                BughuntDb0437d27Tests.Run(Check, Eq);
                BughuntDb0407d27Tests.Run(Check, Eq);
                BughuntDb0337d27Tests.Run(Check, Eq);
                BughuntDb0307d27Tests.Run(Check, Eq);
                BughuntDb0237d27Tests.Run(Check, Eq);
                BughuntDb0207d27Tests.Run(Check, Eq);
                BughuntDb0137d27Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0437d27" || filter == "db0437d27-related")
        {
            BughuntDb0437d27Tests.Run(Check, Eq);
            if (filter == "db0437d27-related")
            {
                BughuntDb0407d27Tests.Run(Check, Eq);
                BughuntDb0337d27Tests.Run(Check, Eq);
                BughuntDb0307d27Tests.Run(Check, Eq);
                BughuntDb0237d27Tests.Run(Check, Eq);
                BughuntDb0207d27Tests.Run(Check, Eq);
                BughuntDb0137d27Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0407d27" || filter == "db0407d27-related")
        {
            BughuntDb0407d27Tests.Run(Check, Eq);
            if (filter == "db0407d27-related")
            {
                BughuntDb0337d27Tests.Run(Check, Eq);
                BughuntDb0307d27Tests.Run(Check, Eq);
                BughuntDb0237d27Tests.Run(Check, Eq);
                BughuntDb0207d27Tests.Run(Check, Eq);
                BughuntDb0137d27Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0337d27" || filter == "db0337d27-related")
        {
            BughuntDb0337d27Tests.Run(Check, Eq);
            if (filter == "db0337d27-related")
            {
                BughuntDb0307d27Tests.Run(Check, Eq);
                BughuntDb0237d27Tests.Run(Check, Eq);
                BughuntDb0207d27Tests.Run(Check, Eq);
                BughuntDb0137d27Tests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                MonitorLaneTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0307d27" || filter == "db0307d27-related")
        {
            BughuntDb0307d27Tests.Run(Check, Eq);
            if (filter == "db0307d27-related")
            {
                BughuntDb0237d27Tests.Run(Check, Eq);
                BughuntDb0207d27Tests.Run(Check, Eq);
                BughuntDb0137d27Tests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                MonitorLaneTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0237d27" || filter == "db0237d27-related")
        {
            BughuntDb0237d27Tests.Run(Check, Eq);
            if (filter == "db0237d27-related")
            {
                BughuntDb0207d27Tests.Run(Check, Eq);
                BughuntDb0137d27Tests.Run(Check, Eq);
                BughuntDb0107d27Tests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                MonitorLaneTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0207d27" || filter == "db0207d27-related")
        {
            BughuntDb0207d27Tests.Run(Check, Eq);
            if (filter == "db0207d27-related")
            {
                BughuntDb0137d27Tests.Run(Check, Eq);
                BughuntDb0107d27Tests.Run(Check, Eq);
                BughuntDb0007d27Tests.Run(Check, Eq);
                BughuntDb2337d26Tests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                MonitorLaneTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0137d27" || filter == "db0137d27-related")
        {
            BughuntDb0137d27Tests.Run(Check, Eq);
            if (filter == "db0137d27-related")
            {
                BughuntDb0107d27Tests.Run(Check, Eq);
                BughuntDb0007d27Tests.Run(Check, Eq);
                BughuntDb2337d26Tests.Run(Check, Eq);
                BughuntDb2237d26Tests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                MonitorLaneTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0107d27" || filter == "db0107d27-related")
        {
            BughuntDb0107d27Tests.Run(Check, Eq);
            if (filter == "db0107d27-related")
            {
                BughuntDb0007d27Tests.Run(Check, Eq);
                BughuntDb2337d26Tests.Run(Check, Eq);
                BughuntDb2237d26Tests.Run(Check, Eq);
                BughuntDb2207d26Tests.Run(Check, Eq);
                BughuntDb2137d26Tests.Run(Check, Eq);
                BughuntDb2107d26Tests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                MonitorLaneTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0007d27" || filter == "db0007d27-related")
        {
            BughuntDb0007d27Tests.Run(Check, Eq);
            if (filter == "db0007d27-related")
            {
                BughuntDb2337d26Tests.Run(Check, Eq);
                BughuntDb2237d26Tests.Run(Check, Eq);
                BughuntDb2207d26Tests.Run(Check, Eq);
                BughuntDb2137d26Tests.Run(Check, Eq);
                BughuntDb2107d26Tests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                MonitorLaneTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db2337d26" || filter == "db2337d26-related")
        {
            BughuntDb2337d26Tests.Run(Check, Eq);
            if (filter == "db2337d26-related")
            {
                BughuntDb2237d26Tests.Run(Check, Eq);
                BughuntDb2207d26Tests.Run(Check, Eq);
                BughuntDb2137d26Tests.Run(Check, Eq);
                BughuntDb2107d26Tests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                MonitorLaneTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db2237d26" || filter == "db2237d26-related")
        {
            BughuntDb2237d26Tests.Run(Check, Eq);
            if (filter == "db2237d26-related")
            {
                BughuntDb2207d26Tests.Run(Check, Eq);
                BughuntDb2137d26Tests.Run(Check, Eq);
                BughuntDb2107d26Tests.Run(Check, Eq);
                BughuntDb2037d26Tests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                MonitorLaneTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db2207d26" || filter == "db2207d26-related")
        {
            BughuntDb2207d26Tests.Run(Check, Eq);
            if (filter == "db2207d26-related")
            {
                BughuntDb2137d26Tests.Run(Check, Eq);
                BughuntDb2107d26Tests.Run(Check, Eq);
                BughuntDb2037d26Tests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                MonitorLaneTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db2137d26" || filter == "db2137d26-related")
        {
            BughuntDb2137d26Tests.Run(Check, Eq);
            if (filter == "db2137d26-related")
            {
                BughuntDb2107d26Tests.Run(Check, Eq);
                BughuntDb2037d26Tests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                MonitorLaneTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db2107d26" || filter == "db2107d26-related")
        {
            BughuntDb2107d26Tests.Run(Check, Eq);
            if (filter == "db2107d26-related")
            {
                BughuntDb2037d26Tests.Run(Check, Eq);
                BughuntDb1937d26Tests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                MonitorLaneTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db2037d26" || filter == "db2037d26-related")
        {
            BughuntDb2037d26Tests.Run(Check, Eq);
            if (filter == "db2037d26-related")
            {
                BughuntDb1937d26Tests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                MonitorLaneTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1937d26" || filter == "db1937d26-related")
        {
            BughuntDb1937d26Tests.Run(Check, Eq);
            if (filter == "db1937d26-related")
            {
                DesignTests.Run(Check, Eq);
                BughuntDb1837d26Tests.Run(Check, Eq);
                BughuntDb1807d26Tests.Run(Check, Eq);
                BughuntDb1737d26Tests.Run(Check, Eq);
                MonitorLaneTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1837d26" || filter == "db1837d26-related")
        {
            BughuntDb1837d26Tests.Run(Check, Eq);
            if (filter == "db1837d26-related")
            {
                DesignTests.Run(Check, Eq);
                BughuntDb1807d26Tests.Run(Check, Eq);
                BughuntDb1737d26Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1807d26" || filter == "db1807d26-related")
        {
            BughuntDb1807d26Tests.Run(Check, Eq);
            if (filter == "db1807d26-related")
            {
                DesignTests.Run(Check, Eq);
                BughuntDb1737d26Tests.Run(Check, Eq);
                BughuntDb1707d26Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb1337d25Tests.Run(Check, Eq);
                BughuntDb1407d25Tests.Run(Check, Eq);
                BughuntDb1437d25Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1737d26" || filter == "db1737d26-related")
        {
            BughuntDb1737d26Tests.Run(Check, Eq);
            if (filter == "db1737d26-related")
            {
                BughuntDb1707d26Tests.Run(Check, Eq);
                LaneExcelMathTests.Run(Check, Eq);
                JalaliBughunt2107Tests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1707d26" || filter == "db1707d26-related")
        {
            BughuntDb1707d26Tests.Run(Check, Eq);
            if (filter == "db1707d26-related")
            {
                BughuntDb1637d26Tests.Run(Check, Eq);
                BughuntDb1537d26Tests.Run(Check, Eq);
                BughuntDb1507d26Tests.Run(Check, Eq);
                BughuntDb1437d26Tests.Run(Check, Eq);
                BughuntDb1407d26Tests.Run(Check, Eq);
                BughuntDb0737d26Tests.Run(Check, Eq);
                BughuntDb0707d26Tests.Run(Check, Eq);
                BughuntDb0637d26Tests.Run(Check, Eq);
                BughuntDb0607d26Tests.Run(Check, Eq);
                BughuntDb0537d26Tests.Run(Check, Eq);
                BughuntDb0507d26Tests.Run(Check, Eq);
                BughuntDb0437d26Tests.Run(Check, Eq);
                BughuntDb0407d26Tests.Run(Check, Eq);
                BughuntDb0307d26Tests.Run(Check, Eq);
                BughuntDb0137d26Tests.Run(Check, Eq);
                BughuntDb0107d26Tests.Run(Check, Eq);
                BughuntDb0007d26Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntDb0337Tests.Run(Check, Eq);
                BugHuntExcel2037Tests.Run((ok, name) => Check(ok, name));
                LaneExcelMathTests.Run(Check, Eq);
                MonitorCoverageTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1637d26" || filter == "db1637d26-related")
        {
            BughuntDb1637d26Tests.Run(Check, Eq);
            if (filter == "db1637d26-related")
            {
                BughuntDb1537d26Tests.Run(Check, Eq);
                BughuntDb1507d26Tests.Run(Check, Eq);
                BughuntDb1437d26Tests.Run(Check, Eq);
                BughuntDb1407d26Tests.Run(Check, Eq);
                BughuntDb0737d26Tests.Run(Check, Eq);
                BughuntDb0707d26Tests.Run(Check, Eq);
                BughuntDb0637d26Tests.Run(Check, Eq);
                BughuntDb0607d26Tests.Run(Check, Eq);
                BughuntDb0537d26Tests.Run(Check, Eq);
                BughuntDb0507d26Tests.Run(Check, Eq);
                BughuntDb0437d26Tests.Run(Check, Eq);
                BughuntDb0407d26Tests.Run(Check, Eq);
                BughuntDb0307d26Tests.Run(Check, Eq);
                BughuntDb0137d26Tests.Run(Check, Eq);
                BughuntDb0107d26Tests.Run(Check, Eq);
                BughuntDb0007d26Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntDb0337Tests.Run(Check, Eq);
                BugHuntExcel2037Tests.Run((ok, name) => Check(ok, name));
                LaneExcelMathTests.Run(Check, Eq);
                MonitorCoverageTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1437d26" || filter == "db1437d26-related")
        {
            BughuntDb1437d26Tests.Run(Check, Eq);
            if (filter == "db1437d26-related")
            {
                BughuntDb1407d26Tests.Run(Check, Eq);
                BughuntDb0737d26Tests.Run(Check, Eq);
                BughuntDb0707d26Tests.Run(Check, Eq);
                BughuntDb0637d26Tests.Run(Check, Eq);
                BughuntDb0607d26Tests.Run(Check, Eq);
                BughuntDb0537d26Tests.Run(Check, Eq);
                BughuntDb0507d26Tests.Run(Check, Eq);
                BughuntDb0437d26Tests.Run(Check, Eq);
                BughuntDb0407d26Tests.Run(Check, Eq);
                BughuntDb0307d26Tests.Run(Check, Eq);
                BughuntDb0137d26Tests.Run(Check, Eq);
                BughuntDb0107d26Tests.Run(Check, Eq);
                BughuntDb0007d26Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntDb0337Tests.Run(Check, Eq);
                BugHuntExcel2037Tests.Run((ok, name) => Check(ok, name));
                LaneExcelMathTests.Run(Check, Eq);
                MonitorCoverageTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1407d26" || filter == "db1407d26-related")
        {
            BughuntDb1407d26Tests.Run(Check, Eq);
            if (filter == "db1407d26-related")
            {
                BughuntDb0737d26Tests.Run(Check, Eq);
                BughuntDb0707d26Tests.Run(Check, Eq);
                BughuntDb0637d26Tests.Run(Check, Eq);
                BughuntDb0607d26Tests.Run(Check, Eq);
                BughuntDb0537d26Tests.Run(Check, Eq);
                BughuntDb0507d26Tests.Run(Check, Eq);
                BughuntDb0437d26Tests.Run(Check, Eq);
                BughuntDb0407d26Tests.Run(Check, Eq);
                BughuntDb0307d26Tests.Run(Check, Eq);
                BughuntDb0137d26Tests.Run(Check, Eq);
                BughuntDb0107d26Tests.Run(Check, Eq);
                BughuntDb0007d26Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntDb0337Tests.Run(Check, Eq);
                BugHuntExcel2037Tests.Run((ok, name) => Check(ok, name));
                LaneExcelMathTests.Run(Check, Eq);
                MonitorCoverageTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0737d26" || filter == "db0737d26-related")
        {
            BughuntDb0737d26Tests.Run(Check, Eq);
            if (filter == "db0737d26-related")
            {
                BughuntDb0707d26Tests.Run(Check, Eq);
                BughuntDb0637d26Tests.Run(Check, Eq);
                BughuntDb0607d26Tests.Run(Check, Eq);
                BughuntDb0537d26Tests.Run(Check, Eq);
                BughuntDb0507d26Tests.Run(Check, Eq);
                BughuntDb0437d26Tests.Run(Check, Eq);
                BughuntDb0407d26Tests.Run(Check, Eq);
                BughuntDb0307d26Tests.Run(Check, Eq);
                BughuntDb0137d26Tests.Run(Check, Eq);
                BughuntDb0107d26Tests.Run(Check, Eq);
                BughuntDb0007d26Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntDb0337Tests.Run(Check, Eq);
                BugHuntExcel2037Tests.Run((ok, name) => Check(ok, name));
                LaneExcelMathTests.Run(Check, Eq);
                MonitorCoverageTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0707d26" || filter == "db0707d26-related")
        {
            BughuntDb0707d26Tests.Run(Check, Eq);
            if (filter == "db0707d26-related")
            {
                BughuntDb0637d26Tests.Run(Check, Eq);
                BughuntDb0607d26Tests.Run(Check, Eq);
                BughuntDb0537d26Tests.Run(Check, Eq);
                BughuntDb0507d26Tests.Run(Check, Eq);
                BughuntDb0437d26Tests.Run(Check, Eq);
                BughuntDb0407d26Tests.Run(Check, Eq);
                BughuntDb0307d26Tests.Run(Check, Eq);
                BughuntDb0137d26Tests.Run(Check, Eq);
                BughuntDb0107d26Tests.Run(Check, Eq);
                BughuntDb0007d26Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntDb0337Tests.Run(Check, Eq);
                BugHuntExcel2037Tests.Run((ok, name) => Check(ok, name));
                LaneExcelMathTests.Run(Check, Eq);
                MonitorCoverageTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0637d26" || filter == "db0637d26-related")
        {
            BughuntDb0637d26Tests.Run(Check, Eq);
            if (filter == "db0637d26-related")
            {
                BughuntDb0607d26Tests.Run(Check, Eq);
                BughuntDb0537d26Tests.Run(Check, Eq);
                BughuntDb0507d26Tests.Run(Check, Eq);
                BughuntDb0437d26Tests.Run(Check, Eq);
                BughuntDb0407d26Tests.Run(Check, Eq);
                BughuntDb0307d26Tests.Run(Check, Eq);
                BughuntDb0137d26Tests.Run(Check, Eq);
                BughuntDb0107d26Tests.Run(Check, Eq);
                BughuntDb0007d26Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntDb0337Tests.Run(Check, Eq);
                BugHuntExcel2037Tests.Run((ok, name) => Check(ok, name));
                LaneExcelMathTests.Run(Check, Eq);
                MonitorCoverageTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0607d26" || filter == "db0607d26-related")
        {
            BughuntDb0607d26Tests.Run(Check, Eq);
            if (filter == "db0607d26-related")
            {
                BughuntDb0537d26Tests.Run(Check, Eq);
                BughuntDb0507d26Tests.Run(Check, Eq);
                BughuntDb0437d26Tests.Run(Check, Eq);
                BughuntDb0407d26Tests.Run(Check, Eq);
                BughuntDb0307d26Tests.Run(Check, Eq);
                BughuntDb0137d26Tests.Run(Check, Eq);
                BughuntDb0107d26Tests.Run(Check, Eq);
                BughuntDb0007d26Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntDb0337Tests.Run(Check, Eq);
                BugHuntExcel2037Tests.Run((ok, name) => Check(ok, name));
                LaneExcelMathTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0537d26" || filter == "db0537d26-related")
        {
            BughuntDb0537d26Tests.Run(Check, Eq);
            if (filter == "db0537d26-related")
            {
                BughuntDb0507d26Tests.Run(Check, Eq);
                BughuntDb0437d26Tests.Run(Check, Eq);
                BughuntDb0407d26Tests.Run(Check, Eq);
                BughuntDb0307d26Tests.Run(Check, Eq);
                BughuntDb0137d26Tests.Run(Check, Eq);
                BughuntDb0107d26Tests.Run(Check, Eq);
                BughuntDb0007d26Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntDb0337Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0507d26" || filter == "db0507d26-related")
        {
            BughuntDb0507d26Tests.Run(Check, Eq);
            if (filter == "db0507d26-related")
            {
                BughuntDb0437d26Tests.Run(Check, Eq);
                BughuntDb0407d26Tests.Run(Check, Eq);
                BughuntDb0307d26Tests.Run(Check, Eq);
                BughuntDb0137d26Tests.Run(Check, Eq);
                BughuntDb0107d26Tests.Run(Check, Eq);
                BughuntDb0007d26Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntAgent0037Tests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0437d26" || filter == "db0437d26-related")
        {
            BughuntDb0437d26Tests.Run(Check, Eq);
            if (filter == "db0437d26-related")
            {
                BughuntDb0407d26Tests.Run(Check, Eq);
                BughuntDb0307d26Tests.Run(Check, Eq);
                BughuntDb0137d26Tests.Run(Check, Eq);
                BughuntDb0107d26Tests.Run(Check, Eq);
                BughuntDb0007d26Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0407d26" || filter == "db0407d26-related")
        {
            BughuntDb0407d26Tests.Run(Check, Eq);
            if (filter == "db0407d26-related")
            {
                BughuntDb0307d26Tests.Run(Check, Eq);
                BughuntDb0137d26Tests.Run(Check, Eq);
                BughuntDb0107d26Tests.Run(Check, Eq);
                BughuntDb0007d26Tests.Run(Check, Eq);
                BughuntDb2037d25Tests.Run(Check, Eq);
                BughuntDb2007d25Tests.Run(Check, Eq);
                BughuntDb1937d25Tests.Run(Check, Eq);
                BughuntDb1907d25Tests.Run(Check, Eq);
                BughuntDb1807d25Tests.Run(Check, Eq);
                BughuntDb1737d25Tests.Run(Check, Eq);
                BughuntDb1707d25Tests.Run(Check, Eq);
                BughuntDb1637d25Tests.Run(Check, Eq);
                BughuntDb1607d25Tests.Run(Check, Eq);
                BughuntDb1507d25Tests.Run(Check, Eq);
                BughuntDb1437d25Tests.Run(Check, Eq);
                BughuntDb1407d25Tests.Run(Check, Eq);
                BughuntDb1337d25Tests.Run(Check, Eq);
                BughuntDb1237bTests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1137Tests.Run(Check, Eq);
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0007Tests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                AfghanTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0307d26" || filter == "db0307d26-related")
        {
            BughuntDb0307d26Tests.Run(Check, Eq);
            if (filter == "db0307d26-related")
            {
                BughuntDb0137d26Tests.Run(Check, Eq);
                BughuntDb0107d26Tests.Run(Check, Eq);
                BughuntDb0007d26Tests.Run(Check, Eq);
                BughuntDb2037d25Tests.Run(Check, Eq);
                BughuntDb2007d25Tests.Run(Check, Eq);
                BughuntDb1937d25Tests.Run(Check, Eq);
                BughuntDb1907d25Tests.Run(Check, Eq);
                BughuntDb1807d25Tests.Run(Check, Eq);
                BughuntDb1737d25Tests.Run(Check, Eq);
                BughuntDb1707d25Tests.Run(Check, Eq);
                BughuntDb1637d25Tests.Run(Check, Eq);
                BughuntDb1607d25Tests.Run(Check, Eq);
                BughuntDb1507d25Tests.Run(Check, Eq);
                BughuntDb1437d25Tests.Run(Check, Eq);
                BughuntDb1407d25Tests.Run(Check, Eq);
                BughuntDb1337d25Tests.Run(Check, Eq);
                BughuntDb1237bTests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1137Tests.Run(Check, Eq);
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0007Tests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                AfghanTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0137d26" || filter == "db0137d26-related")
        {
            BughuntDb0137d26Tests.Run(Check, Eq);
            if (filter == "db0137d26-related")
            {
                BughuntDb0107d26Tests.Run(Check, Eq);
                BughuntDb0007d26Tests.Run(Check, Eq);
                BughuntDb2037d25Tests.Run(Check, Eq);
                BughuntDb2007d25Tests.Run(Check, Eq);
                BughuntDb1937d25Tests.Run(Check, Eq);
                BughuntDb1907d25Tests.Run(Check, Eq);
                BughuntDb1807d25Tests.Run(Check, Eq);
                BughuntDb1737d25Tests.Run(Check, Eq);
                BughuntDb1707d25Tests.Run(Check, Eq);
                BughuntDb1637d25Tests.Run(Check, Eq);
                BughuntDb1607d25Tests.Run(Check, Eq);
                BughuntDb1507d25Tests.Run(Check, Eq);
                BughuntDb1437d25Tests.Run(Check, Eq);
                BughuntDb1407d25Tests.Run(Check, Eq);
                BughuntDb1337d25Tests.Run(Check, Eq);
                BughuntDb1237bTests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1137Tests.Run(Check, Eq);
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0007Tests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                AfghanTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0107d26" || filter == "db0107d26-related")
        {
            BughuntDb0107d26Tests.Run(Check, Eq);
            if (filter == "db0107d26-related")
            {
                BughuntDb0007d26Tests.Run(Check, Eq);
                BughuntDb2037d25Tests.Run(Check, Eq);
                BughuntDb2007d25Tests.Run(Check, Eq);
                BughuntDb1937d25Tests.Run(Check, Eq);
                BughuntDb1907d25Tests.Run(Check, Eq);
                BughuntDb1807d25Tests.Run(Check, Eq);
                BughuntDb1737d25Tests.Run(Check, Eq);
                BughuntDb1707d25Tests.Run(Check, Eq);
                BughuntDb1637d25Tests.Run(Check, Eq);
                BughuntDb1607d25Tests.Run(Check, Eq);
                BughuntDb1507d25Tests.Run(Check, Eq);
                BughuntDb1437d25Tests.Run(Check, Eq);
                BughuntDb1407d25Tests.Run(Check, Eq);
                BughuntDb1337d25Tests.Run(Check, Eq);
                BughuntDb1237bTests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1137Tests.Run(Check, Eq);
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0007Tests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                AfghanTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0007d26" || filter == "db0007d26-related")
        {
            BughuntDb0007d26Tests.Run(Check, Eq);
            if (filter == "db0007d26-related")
            {
                BughuntDb2037d25Tests.Run(Check, Eq);
                BughuntDb2007d25Tests.Run(Check, Eq);
                BughuntDb1937d25Tests.Run(Check, Eq);
                BughuntDb1907d25Tests.Run(Check, Eq);
                BughuntDb1807d25Tests.Run(Check, Eq);
                BughuntDb1737d25Tests.Run(Check, Eq);
                BughuntDb1707d25Tests.Run(Check, Eq);
                BughuntDb1637d25Tests.Run(Check, Eq);
                BughuntDb1607d25Tests.Run(Check, Eq);
                BughuntDb1507d25Tests.Run(Check, Eq);
                BughuntDb1437d25Tests.Run(Check, Eq);
                BughuntDb1407d25Tests.Run(Check, Eq);
                BughuntDb1337d25Tests.Run(Check, Eq);
                BughuntDb1237bTests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1137Tests.Run(Check, Eq);
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0007Tests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                AfghanTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db2037d25" || filter == "db2037d25-related")
        {
            BughuntDb2037d25Tests.Run(Check, Eq);
            if (filter == "db2037d25-related")
            {
                BughuntDb2007d25Tests.Run(Check, Eq);
                BughuntDb1937d25Tests.Run(Check, Eq);
                BughuntDb1907d25Tests.Run(Check, Eq);
                BughuntDb1807d25Tests.Run(Check, Eq);
                BughuntDb1737d25Tests.Run(Check, Eq);
                BughuntDb1707d25Tests.Run(Check, Eq);
                BughuntDb1637d25Tests.Run(Check, Eq);
                BughuntDb1607d25Tests.Run(Check, Eq);
                BughuntDb1507d25Tests.Run(Check, Eq);
                BughuntDb1437d25Tests.Run(Check, Eq);
                BughuntDb1407d25Tests.Run(Check, Eq);
                BughuntDb1337d25Tests.Run(Check, Eq);
                BughuntDb1237bTests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1137Tests.Run(Check, Eq);
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0007Tests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                AfghanTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db2007d25" || filter == "db2007d25-related")
        {
            BughuntDb2007d25Tests.Run(Check, Eq);
            if (filter == "db2007d25-related")
            {
                BughuntDb1937d25Tests.Run(Check, Eq);
                BughuntDb1907d25Tests.Run(Check, Eq);
                BughuntDb1807d25Tests.Run(Check, Eq);
                BughuntDb1737d25Tests.Run(Check, Eq);
                BughuntDb1707d25Tests.Run(Check, Eq);
                BughuntDb1637d25Tests.Run(Check, Eq);
                BughuntDb1607d25Tests.Run(Check, Eq);
                BughuntDb1507d25Tests.Run(Check, Eq);
                BughuntDb1437d25Tests.Run(Check, Eq);
                BughuntDb1407d25Tests.Run(Check, Eq);
                BughuntDb1337d25Tests.Run(Check, Eq);
                BughuntDb1237bTests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1137Tests.Run(Check, Eq);
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0007Tests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                AfghanTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1937d25" || filter == "db1937d25-related")
        {
            BughuntDb1937d25Tests.Run(Check, Eq);
            if (filter == "db1937d25-related")
            {
                BughuntDb1907d25Tests.Run(Check, Eq);
                BughuntDb1807d25Tests.Run(Check, Eq);
                BughuntDb1737d25Tests.Run(Check, Eq);
                BughuntDb1707d25Tests.Run(Check, Eq);
                BughuntDb1637d25Tests.Run(Check, Eq);
                BughuntDb1607d25Tests.Run(Check, Eq);
                BughuntDb1507d25Tests.Run(Check, Eq);
                BughuntDb1437d25Tests.Run(Check, Eq);
                BughuntDb1407d25Tests.Run(Check, Eq);
                BughuntDb1337d25Tests.Run(Check, Eq);
                BughuntDb1237bTests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1137Tests.Run(Check, Eq);
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0007Tests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                AfghanTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1907d25" || filter == "db1907d25-related")
        {
            BughuntDb1907d25Tests.Run(Check, Eq);
            if (filter == "db1907d25-related")
            {
                BughuntDb1807d25Tests.Run(Check, Eq);
                BughuntDb1737d25Tests.Run(Check, Eq);
                BughuntDb1707d25Tests.Run(Check, Eq);
                BughuntDb1637d25Tests.Run(Check, Eq);
                BughuntDb1607d25Tests.Run(Check, Eq);
                BughuntDb1507d25Tests.Run(Check, Eq);
                BughuntDb1437d25Tests.Run(Check, Eq);
                BughuntDb1407d25Tests.Run(Check, Eq);
                BughuntDb1337d25Tests.Run(Check, Eq);
                BughuntDb1237bTests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1137Tests.Run(Check, Eq);
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0007Tests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                AfghanTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1807d25" || filter == "db1807d25-related")
        {
            BughuntDb1807d25Tests.Run(Check, Eq);
            if (filter == "db1807d25-related")
            {
                BughuntDb1737d25Tests.Run(Check, Eq);
                BughuntDb1707d25Tests.Run(Check, Eq);
                BughuntDb1637d25Tests.Run(Check, Eq);
                BughuntDb1607d25Tests.Run(Check, Eq);
                BughuntDb1507d25Tests.Run(Check, Eq);
                BughuntDb1437d25Tests.Run(Check, Eq);
                BughuntDb1407d25Tests.Run(Check, Eq);
                BughuntDb1337d25Tests.Run(Check, Eq);
                BughuntDb1237bTests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1137Tests.Run(Check, Eq);
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0007Tests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                AfghanTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1737d25" || filter == "db1737d25-related")
        {
            BughuntDb1737d25Tests.Run(Check, Eq);
            if (filter == "db1737d25-related")
            {
                BughuntDb1707d25Tests.Run(Check, Eq);
                BughuntDb1637d25Tests.Run(Check, Eq);
                BughuntDb1607d25Tests.Run(Check, Eq);
                BughuntDb1507d25Tests.Run(Check, Eq);
                BughuntDb1437d25Tests.Run(Check, Eq);
                BughuntDb1407d25Tests.Run(Check, Eq);
                BughuntDb1337d25Tests.Run(Check, Eq);
                BughuntDb1237bTests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1137Tests.Run(Check, Eq);
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0007Tests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                AfghanTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1437d25" || filter == "db1437d25-related")
        {
            BughuntDb1437d25Tests.Run(Check, Eq);
            if (filter == "db1437d25-related")
            {
                BughuntDb1407d25Tests.Run(Check, Eq);
                BughuntDb1337d25Tests.Run(Check, Eq);
                BughuntDb1237bTests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1137Tests.Run(Check, Eq);
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0007Tests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                AfghanTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1407d25" || filter == "db1407d25-related")
        {
            BughuntDb1407d25Tests.Run(Check, Eq);
            if (filter == "db1407d25-related")
            {
                BughuntDb1337d25Tests.Run(Check, Eq);
                BughuntDb1237bTests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1137Tests.Run(Check, Eq);
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0007Tests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                AfghanTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1337d25" || filter == "db1337d25-related")
        {
            BughuntDb1337d25Tests.Run(Check, Eq);
            if (filter == "db1337d25-related")
            {
                BughuntDb1237bTests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1137Tests.Run(Check, Eq);
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0007Tests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                AfghanTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1237b" || filter == "db1237b-related")
        {
            BughuntDb1237bTests.Run(Check, Eq);
            if (filter == "db1237b-related")
            {
                BughuntDb1137Tests.Run(Check, Eq);
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                AfghanTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1137" || filter == "db1137-related")
        {
            BughuntDb1137Tests.Run(Check, Eq);
            if (filter == "db1137-related")
            {
                BughuntDb1007Tests.Run(Check, Eq);
                BughuntDb0937bTests.Run(Check, Eq);
                BughuntDb0837bTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1007" || filter == "db1007-related")
        {
            BughuntDb1007Tests.Run(Check, Eq);
            if (filter == "db1007-related")
            {
                BughuntDb0937bTests.Run(Check, Eq);
                BughuntDb0837bTests.Run(Check, Eq);
                BughuntDb0537bTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0937b" || filter == "db0937b-related")
        {
            BughuntDb0937bTests.Run(Check, Eq);
            if (filter == "db0937b-related")
            {
                BughuntDb1107bTests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137Tests.Run(Check, Eq);
                BughuntDb0837bTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0837b" || filter == "db0837b-related")
        {
            BughuntDb0837bTests.Run(Check, Eq);
            if (filter == "db0837b-related")
            {
                BughuntDb0837Tests.Run(Check, Eq);
                BughuntDb0807bTests.Run(Check, Eq);
                BughuntDb0807Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0837" || filter == "db0837-related")
        {
            BughuntDb0837Tests.Run(Check, Eq);
            if (filter == "db0837-related")
            {
                BughuntDb0807bTests.Run(Check, Eq);
                BughuntDb0807Tests.Run(Check, Eq);
                BughuntDb0737cTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                BughuntDb0737Tests.Run(Check, Eq);
                BughuntDb0707Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0537Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337Tests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137Tests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                BughuntWordPpt0037Tests.Run((ok, name) => Check(ok, name));
                CompositionTests.Run(Check, Eq);
                SafetyTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                LaneExcelMathTests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                BughuntAgent0037Tests.Run((ok, name) => Check(ok, name));
                TemplatesComposerTests.Run((ok, name) => Check(ok, name));
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
                JalaliBughunt2107Tests.Run((ok, name) => Check(ok, name));
                WordReviewTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0807b" || filter == "db0807b-related")
        {
            BughuntDb0807bTests.Run(Check, Eq);
            if (filter == "db0807b-related")
            {
                BughuntDb0807Tests.Run(Check, Eq);
                BughuntDb0737cTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0807" || filter == "db0807-related")
        {
            BughuntDb0807Tests.Run(Check, Eq);
            if (filter == "db0807-related")
            {
                BughuntDb0737cTests.Run(Check, Eq);
                BughuntDb0709Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0737c" || filter == "db0737c-related")
        {
            BughuntDb0737cTests.Run(Check, Eq);
            if (filter == "db0737c-related")
            {
                BughuntDb0709Tests.Run(Check, Eq);
                BughuntDb0707Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0709" || filter == "db0709-related")
        {
            BughuntDb0709Tests.Run(Check, Eq);
            if (filter == "db0709-related")
            {
                BughuntDb0637Tests.Run(Check, Eq);
                BughuntDb0607cTests.Run(Check, Eq);
                BughuntDb0537bTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0637" || filter == "db0637-related")
        {
            BughuntDb0637Tests.Run(Check, Eq);
            if (filter == "db0637-related")
            {
                BughuntDb0607cTests.Run(Check, Eq);
                BughuntDb0537bTests.Run(Check, Eq);
                BughuntDb0507Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0607c" || filter == "db0607c-related")
        {
            BughuntDb0607cTests.Run(Check, Eq);
            if (filter == "db0607c-related")
            {
                BughuntDb0537bTests.Run(Check, Eq);
                BughuntDb0507Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0537b" || filter == "db0537b-related")
        {
            BughuntDb0537bTests.Run(Check, Eq);
            if (filter == "db0537b-related")
            {
                BughuntDb0507Tests.Run(Check, Eq);
                BughuntDb0407Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0507" || filter == "db0507-related")
        {
            BughuntDb0507Tests.Run(Check, Eq);
            if (filter == "db0507-related")
            {
                BughuntDb0407Tests.Run(Check, Eq);
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0307Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                ComposerStatusTests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0407" || filter == "db0407-related")
        {
            BughuntDb0407Tests.Run(Check, Eq);
            if (filter == "db0407-related")
            {
                BughuntDb0337bTests.Run(Check, Eq);
                BughuntDb0307Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                ComposerStatusTests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0337b" || filter == "db0337b-related")
        {
            BughuntDb0337bTests.Run(Check, Eq);
            if (filter == "db0337b-related")
            {
                BughuntDb0307Tests.Run(Check, Eq);
                BughuntDb0237cTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0307" || filter == "db0307-related")
        {
            BughuntDb0307Tests.Run(Check, Eq);
            if (filter == "db0307-related")
            {
                BughuntDb0237cTests.Run(Check, Eq);
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0007bTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0237c" || filter == "db0237c-related")
        {
            BughuntDb0237cTests.Run(Check, Eq);
            if (filter == "db0237c-related")
            {
                BughuntDb0137bTests.Run(Check, Eq);
                BughuntDb0007bTests.Run(Check, Eq);
                BughuntDb2307Tests.Run(Check, Eq);
                BughuntDb2237Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0137b" || filter == "db0137b-related")
        {
            BughuntDb0137bTests.Run(Check, Eq);
            if (filter == "db0137b-related")
            {
                BughuntDb0007bTests.Run(Check, Eq);
                BughuntDb2307Tests.Run(Check, Eq);
                BughuntDb2237Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0007b" || filter == "db0007b-related")
        {
            BughuntDb0007bTests.Run(Check, Eq);
            if (filter == "db0007b-related")
            {
                BughuntDb2307Tests.Run(Check, Eq);
                BughuntDb2237Tests.Run(Check, Eq);
                LaneSecurityTests.Run((ok, name) => Check(ok, name));
                LaneCompatTests.Run(Check, Eq);
                BughuntOffice1637Tests.Run((ok, name) => Check(ok, name));
                BughuntDb1937Tests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db2307" || filter == "db2307-related")
        {
            BughuntDb2307Tests.Run(Check, Eq);
            if (filter == "db2307-related")
            {
                BughuntDb2237Tests.Run(Check, Eq);
                BughuntDb2207Tests.Run(Check, Eq);
                BughuntDb2137Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                LaneExcelMathTests.Run(Check, Eq);
                Focus2DatabaseTests.Run(Check, Eq);
                BughuntOffice1637Tests.Run((ok, name) => Check(ok, name));
                BughuntUi0037Tests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db2237" || filter == "db2237-related")
        {
            BughuntDb2237Tests.Run(Check, Eq);
            if (filter == "db2237-related")
            {
                BughuntDb2207Tests.Run(Check, Eq);
                BughuntDb2137Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db2207" || filter == "db2207-related")
        {
            BughuntDb2207Tests.Run(Check, Eq);
            if (filter == "db2207-related")
            {
                BughuntDb2137Tests.Run(Check, Eq);
                BughuntDb2037Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneSecurityTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                LaneMathTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                CompositionTests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db2137" || filter == "db2137-related")
        {
            BughuntDb2137Tests.Run(Check, Eq);
            if (filter == "db2137-related")
            {
                BughuntDb2037Tests.Run(Check, Eq);
                BughuntDb1937Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneSecurityTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                LaneMathTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                CompositionTests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db2037" || filter == "db2037-related")
        {
            BughuntDb2037Tests.Run(Check, Eq);
            if (filter == "db2037-related")
            {
                BughuntDb1937Tests.Run(Check, Eq);
                BughuntDb1807Tests.Run(Check, Eq);
                BughuntDb1707Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneSecurityTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                LaneMathTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                CompositionTests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1937" || filter == "db1937-related")
        {
            BughuntDb1937Tests.Run(Check, Eq);
            if (filter == "db1937-related")
            {
                BughuntDb1807Tests.Run(Check, Eq);
                BughuntDb1707Tests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                LaneSecurityTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                LaneMathTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                CompositionTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1807" || filter == "db1807-related")
        {
            BughuntDb1807Tests.Run(Check, Eq);
            if (filter == "db1807-related")
            {
                BughuntDb1707Tests.Run(Check, Eq);
                BughuntDb1607Tests.Run(Check, Eq);
                BughuntDb1437Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                CompositionTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1707" || filter == "db1707-related")
        {
            BughuntDb1707Tests.Run(Check, Eq);
            if (filter == "db1707-related")
            {
                BughuntDb1607Tests.Run(Check, Eq);
                BughuntDb1437Tests.Run(Check, Eq);
                BughuntDb1407Tests.Run(Check, Eq);
                BughuntDb1337Tests.Run(Check, Eq);
                BughuntDb1307Tests.Run(Check, Eq);
                BughuntDb1237Tests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                CompositionTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1607" || filter == "db1607-related")
        {
            BughuntDb1607Tests.Run(Check, Eq);
            if (filter == "db1607-related")
            {
                BughuntDb1437Tests.Run(Check, Eq);
                BughuntDb1407Tests.Run(Check, Eq);
                BughuntDb1337Tests.Run(Check, Eq);
                BughuntDb1307Tests.Run(Check, Eq);
                BughuntDb1237Tests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                CompositionTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1437" || filter == "db1437-related")
        {
            BughuntDb1437Tests.Run(Check, Eq);
            if (filter == "db1437-related")
            {
                BughuntDb1407Tests.Run(Check, Eq);
                BughuntDb1337Tests.Run(Check, Eq);
                BughuntDb1307Tests.Run(Check, Eq);
                BughuntDb1237Tests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                CompositionTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1407" || filter == "db1407-related")
        {
            BughuntDb1407Tests.Run(Check, Eq);
            if (filter == "db1407-related")
            {
                BughuntDb1337Tests.Run(Check, Eq);
                BughuntDb1307Tests.Run(Check, Eq);
                BughuntDb1237Tests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                CompositionTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1337" || filter == "db1337-related")
        {
            BughuntDb1337Tests.Run(Check, Eq);
            if (filter == "db1337-related")
            {
                BughuntDb1307Tests.Run(Check, Eq);
                BughuntDb1237Tests.Run(Check, Eq);
                BughuntDb1207Tests.Run(Check, Eq);
                BughuntDb1107bTests.Run(Check, Eq);
                BughuntDb1037Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneDbSkillTests.Run(Check, Eq);
                CompositionTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1207" || filter == "db1207-related")
        {
            BughuntDb1207Tests.Run(Check, Eq);
            if (filter == "db1207-related")
            {
                BughuntDb1107bTests.Run(Check, Eq);
                BughuntDb1037Tests.Run(Check, Eq);
                BughuntDb0937Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneDbSkillTests.Run(Check, Eq);
                CompositionTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1107b" || filter == "db1107b-related")
        {
            BughuntDb1107bTests.Run(Check, Eq);
            if (filter == "db1107b-related")
            {
                BughuntDb1037Tests.Run(Check, Eq);
                BughuntDb0937Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneDbSkillTests.Run(Check, Eq);
                CompositionTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db1037" || filter == "db1037-related")
        {
            BughuntDb1037Tests.Run(Check, Eq);
            if (filter == "db1037-related")
            {
                BughuntDb0937Tests.Run(Check, Eq);
                BughuntDb0737Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneDbSkillTests.Run(Check, Eq);
                CompositionTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0937" || filter == "db0937-related")
        {
            BughuntDb0937Tests.Run(Check, Eq);
            if (filter == "db0937-related")
            {
                BughuntDb0737Tests.Run(Check, Eq);
                BughuntDb0707Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0537Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337Tests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137Tests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntWordPpt0037Tests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                CompositionTests.Run(Check, Eq);
                SafetyTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                LaneExcelMathTests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                BughuntAgent0037Tests.Run((ok, name) => Check(ok, name));
                TemplatesComposerTests.Run((ok, name) => Check(ok, name));
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
                LaneDatabaseTests.Run(Check, Eq);
                JalaliBughunt2107Tests.Run((ok, name) => Check(ok, name));
                WordReviewTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "flags")
        {
            FeatureFlagTests.Run(Check);
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0737" || filter == "db0737-related")
        {
            BughuntDb0737Tests.Run(Check, Eq);
            if (filter == "db0737-related")
            {
                BughuntDb0707Tests.Run(Check, Eq);
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0537Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137Tests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntWordPpt0037Tests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                CompositionTests.Run(Check, Eq);
                SafetyTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                LaneExcelMathTests.Run(Check, Eq);
                DesignTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                BughuntAgent0037Tests.Run((ok, name) => Check(ok, name));
                TemplatesComposerTests.Run((ok, name) => Check(ok, name));
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
                LaneDatabaseTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0707" || filter == "db0707-related")
        {
            BughuntDb0707Tests.Run(Check, Eq);
            if (filter == "db0707-related")
            {
                BughuntDb0607Tests.Run(Check, Eq);
                BughuntDb0537Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337Tests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137Tests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntWordPpt0037Tests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                CompositionTests.Run(Check, Eq);
                SafetyTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                DesignTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                BughuntAgent0037Tests.Run((ok, name) => Check(ok, name));
                TemplatesComposerTests.Run((ok, name) => Check(ok, name));
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
                LaneDatabaseTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0607" || filter == "db0607-related")
        {
            BughuntDb0607Tests.Run(Check, Eq);
            if (filter == "db0607-related")
            {
                BughuntDb0537Tests.Run(Check, Eq);
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337Tests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137Tests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0407Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntWordPpt0037Tests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                CompositionTests.Run(Check, Eq);
                SafetyTests.Run(Check, Eq);
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                DesignTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                BughuntAgent0037Tests.Run((ok, name) => Check(ok, name));
                TemplatesComposerTests.Run((ok, name) => Check(ok, name));
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
                LaneDatabaseTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0537" || filter == "db0537-related")
        {
            BughuntDb0537Tests.Run(Check, Eq);
            if (filter == "db0537-related")
            {
                BughuntDb0437Tests.Run(Check, Eq);
                BughuntDb0337Tests.Run(Check, Eq);
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137Tests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0407Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntWordPpt0037Tests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                CompositionTests.Run(Check, Eq);
                SafetyTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "coveragea")
        {
            AdapterContractTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "mutation")
        {
            MutationTargetTests.Run(Check);
            SafetyTests.Run(Check, Eq);
            LaneSecurityTests.Run((ok, name) => Check(ok, name));
            ModeSelectorTests.Run((ok, name) => Check(ok, name), Eq);
            LaneMathTests.Run(Check, Eq);
            ProQualityPropertyTests.Run(Check);
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "proquality")
        {
            ProQualityPropertyTests.Run(Check);
            FuzzTests.Run(Check, Eq);
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0437")
        {
            BughuntDb0437Tests.Run(Check, Eq);
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0337" || filter == "db0337-related")
        {
            BughuntDb0337Tests.Run(Check, Eq);
            if (filter == "db0337-related")
            {
                BughuntDb0237Tests.Run(Check, Eq);
                BughuntDb0137Tests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                BughuntDb0407Tests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                BughuntWordPpt0037Tests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                CompositionTests.Run(Check, Eq);
                Focus2DatabaseTests.Run(Check, Eq);
                Capability10xTests.Run((ok, name) => Check(ok, name), Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0237" || filter == "db0237-related")
        {
            BughuntDb0237Tests.Run(Check, Eq);
            if (filter == "db0237-related")
            {
                BughuntDb0137Tests.Run(Check, Eq);
                BughuntDb0107Tests.Run(Check, Eq);
                LaneMathTests.Run(Check, Eq);
                NightDatabaseTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                BughuntWordPpt0037Tests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
                BughuntAgent0037Tests.Run((ok, name) => Check(ok, name));
                CompositionTests.Run(Check, Eq);
                Focus2DatabaseTests.Run(Check, Eq);
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0137" || filter == "db0137-related")
        {
            BughuntDb0137Tests.Run(Check, Eq);
            if (filter == "db0137-related")
            {
                BughuntDb0107Tests.Run(Check, Eq);
                LaneMathTests.Run(Check, Eq);
                NightDatabaseTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                BughuntWordPpt0037Tests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0107" || filter == "db0107-related")
        {
            BughuntDb0107Tests.Run(Check, Eq);
            if (filter == "db0107-related")
            {
                LaneMathTests.Run(Check, Eq);
                NightDatabaseTests.Run(Check, Eq);
                JournalTests.Run(Check, Eq);
                AfghanTests.Run(Check, Eq);
                WordReviewTests.Run(Check, Eq);
                LaneDatabaseTests.Run(Check, Eq);
                BughuntDbComfixTests.Run(Check, Eq);
                PowerPointFidelityTests.Run(Check, Eq);
                BughuntWordPpt0037Tests.Run((ok, name) => Check(ok, name));
                LaneWordTests.Run(Check, Eq);
                LanePptTests.Run((ok, name) => Check(ok, name));
                LaneExcelCapsTests.Run((ok, name) => Check(ok, name));
                DeterministicBuildTests.Run((ok, name) => Check(ok, name));
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (filter == "db0007" || filter == "db0007-related")
        {
            // Stage timings (trainer speed): profile the slowest
            // stage every cycle instead of guessing.
            var stage = System.Diagnostics.Stopwatch.StartNew();
            Capability10xTests.Run((ok, name) => Check(ok, name), Eq);
            Console.WriteLine("stage-time cap10x=" + stage.Elapsed.TotalSeconds.ToString("0.0") + "s");
            stage.Restart();
            TrainingModesTests.Run((ok, name) => Check(ok, name), Eq);
            Console.WriteLine("stage-time training-modes=" + stage.Elapsed.TotalSeconds.ToString("0.0") + "s");
            stage.Restart();
            TrainerTests.Run((ok, name) => Check(ok, name), Eq);
            Console.WriteLine("stage-time trainer=" + stage.Elapsed.TotalSeconds.ToString("0.0") + "s");
            stage.Restart();
            TrainingModesMaxTests.Run((ok, name) => Check(ok, name), Eq);
            Console.WriteLine("stage-time training-max=" + stage.Elapsed.TotalSeconds.ToString("0.0") + "s");
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "train")
        {
            // Trainer-loop subset: the three training stages without
            // cap10x's 43k per-record corpus checks, which under lane
            // contention alone took 605.9s (2026-12-25) and starved
            // the modes run before accuracy was measured. `modes`
            // remains the full harness.
            var stage = System.Diagnostics.Stopwatch.StartNew();
            TrainingModesTests.Run((ok, name) => Check(ok, name), Eq);
            Console.WriteLine("stage-time training-modes=" + stage.Elapsed.TotalSeconds.ToString("0.0") + "s");
            stage.Restart();
            TrainerTests.Run((ok, name) => Check(ok, name), Eq);
            Console.WriteLine("stage-time trainer=" + stage.Elapsed.TotalSeconds.ToString("0.0") + "s");
            stage.Restart();
            TrainingModesMaxTests.Run((ok, name) => Check(ok, name), Eq);
            Console.WriteLine("stage-time training-max=" + stage.Elapsed.TotalSeconds.ToString("0.0") + "s");
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "trainfast")
        {
            // Trainer 2026-12-27: modes+trainer only. TrainingModesMax
            // OOM-killed (exit 137) at 18203 and again at 19057 after
            // the measured stages, and under lane contention it can
            // starve the run before accuracy prints. Max stays
            // available alone via `max` for a quiet machine; the
            // 30-minute loop measures modes+trainer every cycle.
            var stage = System.Diagnostics.Stopwatch.StartNew();
            TrainingModesTests.Run((ok, name) => Check(ok, name), Eq);
            Console.WriteLine("stage-time training-modes=" + stage.Elapsed.TotalSeconds.ToString("0.0") + "s");
            stage.Restart();
            TrainerTests.Run((ok, name) => Check(ok, name), Eq);
            Console.WriteLine("stage-time trainer=" + stage.Elapsed.TotalSeconds.ToString("0.0") + "s");
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "max")
        {
            // TrainingModesMax only: fast feedback for the expanded
            // modes without rerunning the full modes harness.
            TrainingModesMaxTests.Run((ok, name) => Check(ok, name), Eq);
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "probe")
        {
            // Routing probe only (trainer 2026-12-27): production
            // model + 37 paraphrase probes + OOD negatives, with
            // top-3 margins on misses. Fast feedback for routing
            // experiments; full accuracy still via `trainfast`.
            var stage = System.Diagnostics.Stopwatch.StartNew();
            TrainingModesTests.RunProbe((ok, name) => Check(ok, name));
            Console.WriteLine("stage-time probe=" + stage.Elapsed.TotalSeconds.ToString("0.0") + "s");
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "trainer")
        {
            // TrainerExercises only (trainer speed, 2026-12-26): pin /
            // corpus-count fixes verify in ~1min instead of rerunning
            // the 657s training-modes stage inside `train`.
            var stage = System.Diagnostics.Stopwatch.StartNew();
            TrainerTests.Run((ok, name) => Check(ok, name), Eq);
            Console.WriteLine("stage-time trainer=" + stage.Elapsed.TotalSeconds.ToString("0.0") + "s");
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "corpusgolden")
        {
            // Corpus-count/golden pins only (held-out split +
            // perceptron/Naive Bayes goldens): re-baselining after
            // a corpus record lands must not need the full suite.
            BughuntUi0007d27Tests.Run((ok, name) => Check(ok, name));
            BughuntUi1137Dec25Tests.Run((ok, name) => Check(ok, name));
            BughuntUi1237Dec25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "cap10x")
        {
            var stage = System.Diagnostics.Stopwatch.StartNew();
            Capability10xTests.Run((ok, name) => Check(ok, name), Eq);
            Console.WriteLine("stage-time cap10x=" +
                stage.Elapsed.TotalSeconds.ToString("0.0") + "s");
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1107")
        {
            BughuntNet1107Tests.Run((ok, name) => Check(ok, name));
            Net1107ProviderTests.Run((ok, name) => Check(ok, name));
            NetBughuntTests.Run((ok, name) => Check(ok, name));
            Net2037ProviderTests.Run((ok, name) => Check(ok, name));
            Net2137ProviderTests.Run((ok, name) => Check(ok, name));
            Net1637ProviderTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "trainonly")
        {
            TrainingModesTests.Run((ok, name) => Check(ok, name), Eq);
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "maxonly")
        {
            TrainingModesMaxTests.Run((ok, name) => Check(ok, name), Eq);
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "excelfix2")
        {
            BughuntExcelFix2Tests.Run((ok, name) => Check(ok, name));
            BughuntExcel0037Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "db0407")
        {
            BughuntDb0407Tests.Run(Check, Eq);
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1107")
        {
            BughuntMon1107Tests.Run((ok, name) => Check(ok, name));
            ActivityMonitorGuardTests.Run((ok, name) => Check(ok, name));
            MonitorParticleTests.Run((ok, name) => Check(ok, name));
            RequestPhaseTests.Run((ok, name) => Check(ok, name));
            NightSettingsTests.Run((ok, name) => Check(ok, name), Eq);
            SettingsPersistenceBughuntTests.Run((ok, name) => Check(ok, name));
            LocalizationUiTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "db1107")
        {
            BughuntDb1107Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "db1937")
        {
            BughuntDb1937aTests.Run(Check, Eq);
            BughuntDb1937bTests.Run((ok, name) => Check(ok, name));
            BughuntDb1937cTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "db2207")
        {
            BughuntDb2207Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "db2107")
        {
            BughuntDb2107Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "db2037")
        {
            BughuntDb2037Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "db2007")
        {
            BughuntDb2007Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "wp1107")
        if (args.Length > 0 && args[0] == "mon1437")
        {
            BughuntMon1437Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1507")
        {
            BughuntMon1507Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1607")
        {
            BughuntMon1607Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1637")
        {
            BughuntMon1637Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1707")
        {
            BughuntMon1707d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1737d")
        {
            BughuntMon1737d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1937d")
        {
            BughuntMon1937d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2007d")
        {
            BughuntMon2007d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2037d")
        {
            BughuntMon2037d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2137d")
        {
            BughuntMon2137d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0007d")
        {
            BughuntMon2107d25Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2137d25Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2307d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2107d")
        {
            BughuntMon2107d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2307d")
        {
            BughuntMon2307d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0107d26")
        {
            BughuntMon0107d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0137d26")
        {
            BughuntMon0137d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0307d26")
        {
            BughuntMon0307d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0407d26")
        {
            BughuntMon0407d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0437d26")
        {
            BughuntMon0437d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0507d26")
        {
            BughuntMon0507d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0607d26")
        {
            BughuntMon0607d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0637d26")
        {
            BughuntMon0637d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0707d26")
        {
            BughuntMon0707d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0737d26")
        {
            BughuntMon0737d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1507d26")
        {
            BughuntMon1507d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0007d27")
        {
            BughuntMon0007d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0107d27")
        {
            BughuntMon0107d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0137d27")
        {
            BughuntMon0137d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0207d27")
        {
            BughuntMon0207d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0507d27")
        {
            BughuntMon0507d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0637d27")
        {
            BughuntMon0637d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0707d27")
        {
            BughuntMon0707d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0737d27")
        {
            BughuntMon0737d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0807d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1037d27")
        {
            BughuntMon1037d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1007d27")
        {
            BughuntMon1007d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0937d27")
        {
            BughuntMon0937d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0907d27")
        {
            BughuntMon0907d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0837d27")
        {
            BughuntMon0837d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0807d27")
        {
            BughuntMon0807d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0607d27")
        {
            BughuntMon0607d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0537d27")
        {
            BughuntMon0537d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0437d27")
        {
            BughuntMon0437d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0407d27")
        {
            BughuntMon0407d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0337d27")
        {
            BughuntMon0337d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0307d27")
        {
            BughuntMon0307d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0237d27")
        {
            BughuntMon0237d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2337d26")
        {
            BughuntMon2337d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2237d26")
        {
            BughuntMon2237d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2207d26")
        {
            BughuntMon2207d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2137d26")
        {
            BughuntMon2137d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2107d26")
        {
            BughuntMon2107d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2037d26")
        {
            BughuntMon2037d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2007d26")
        {
            BughuntMon2007d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1937d26")
        {
            BughuntMon1937d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1837d26")
        {
            BughuntMon1837d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1807d26")
        {
            BughuntMon1807d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1737d26")
        {
            BughuntMon1737d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1707d26")
        {
            BughuntMon1707d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1637d26")
        {
            BughuntMon1637d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1537d26")
        {
            BughuntMon1537d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1437d26")
        {
            BughuntMon1437d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1407d26")
        {
            BughuntMon1407d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon0537d26")
        {
            BughuntMon0537d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1907d")
        {
            BughuntMon1907d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1807d")
        {
            BughuntMon1807d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2037a")
        {
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2037b")
        {
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2037c")
        {
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2137")
        {
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1407")
        {
            BughuntMon1407Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1337")
        {
            BughuntMon1337Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2237")
        {
            BughuntWordPpt1107Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "upd1737")
        {
            BughuntUpd1737Tests.Run((ok, name) => Check(ok, name));
            UpdateServiceTests.Run((ok, name) => Check(ok, name));
            ToolCatalogTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "ui1937")
        {
            BughuntUi1937IntTests.Run((ok, name) => Check(ok, name));
            BughuntUpd1737Tests.Run((ok, name) => Check(ok, name));
            BughuntUi1937IntTests.Run((ok, name) => Check(ok, name));
            UpdateServiceTests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "ui2007")
        {
            BughuntUi2007Tests.Run((ok, name) => Check(ok, name));
            BughuntUi1937IntTests.Run((ok, name) => Check(ok, name));
            ToolCatalogTests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "ui2037")
        {
            BughuntUi2037IntTests.Run((ok, name) => Check(ok, name));
            BughuntUi2007Tests.Run((ok, name) => Check(ok, name));
            BughuntUi1937IntTests.Run((ok, name) => Check(ok, name));
            UpdateServiceTests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "ui2107")
        {
            BughuntUi2107Tests.Run((ok, name) => Check(ok, name));
            BughuntUi2037IntTests.Run((ok, name) => Check(ok, name));
            BughuntUi2007Tests.Run((ok, name) => Check(ok, name));
            BughuntUi1937IntTests.Run((ok, name) => Check(ok, name));
            UpdateServiceTests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            LocalizationUiTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "ui2207")
        {
            BughuntUi2207IntTests.Run((ok, name) => Check(ok, name));
            BughuntUi2107Tests.Run((ok, name) => Check(ok, name));
            BughuntUi2037IntTests.Run((ok, name) => Check(ok, name));
            BughuntUi2007Tests.Run((ok, name) => Check(ok, name));
            BughuntUi1937IntTests.Run((ok, name) => Check(ok, name));
            UpdateServiceTests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            LocalizationUiTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "ui0507")
        {
            BughuntUi0507Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0437Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0337Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0237Tests.Run((ok, name) => Check(ok, name));
            BughuntUiIntegrate03370437Tests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            LocalizationUiTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "ui0607")
        {
            BughuntUi0607Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0507Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0437Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0337Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0237Tests.Run((ok, name) => Check(ok, name));
            BughuntUiIntegrate03370437Tests.Run((ok, name) => Check(ok, name));
            ComposerStatusTests.Run((ok, name) => Check(ok, name));
            ModeSelectorTests.Run((ok, name) => Check(ok, name), Eq);
            ResidualFixTests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            LocalizationUiTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "ui1307")
        {
            BughuntUi1307Tests.Run((ok, name) => Check(ok, name));
            BughuntUi1237Tests.Run((ok, name) => Check(ok, name));
            BughuntUi1207Tests.Run((ok, name) => Check(ok, name));
            BughuntUi1107Tests.Run((ok, name) => Check(ok, name));
            BughuntUi1037Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0937Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0837Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0737Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0707Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0607Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0507Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0437Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0337Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0237Tests.Run((ok, name) => Check(ok, name));
            BughuntUiIntegrate03370437Tests.Run((ok, name) => Check(ok, name));
            ComposerStatusTests.Run((ok, name) => Check(ok, name));
            ModeSelectorTests.Run((ok, name) => Check(ok, name), Eq);
            ResidualFixTests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            RequestPhaseTests.Run((ok, name) => Check(ok, name));
            LaneInstallerTests.Run((ok, name) => Check(ok, name));
            LocalizationUiTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "ui1207")
        {
            BughuntUi1207Tests.Run((ok, name) => Check(ok, name));
            BughuntUi1107Tests.Run((ok, name) => Check(ok, name));
            BughuntUi1037Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0937Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0837Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0737Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0707Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0607Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0507Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0437Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0337Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0237Tests.Run((ok, name) => Check(ok, name));
            BughuntUiIntegrate03370437Tests.Run((ok, name) => Check(ok, name));
            ComposerStatusTests.Run((ok, name) => Check(ok, name));
            ModeSelectorTests.Run((ok, name) => Check(ok, name), Eq);
            ResidualFixTests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            RequestPhaseTests.Run((ok, name) => Check(ok, name));
            LaneInstallerTests.Run((ok, name) => Check(ok, name));
            LocalizationUiTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "ui1107")
        {
            BughuntUi1107Tests.Run((ok, name) => Check(ok, name));
            BughuntUi1037Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0937Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0837Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0737Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0707Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0607Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0507Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0437Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0337Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0237Tests.Run((ok, name) => Check(ok, name));
            BughuntUiIntegrate03370437Tests.Run((ok, name) => Check(ok, name));
            ComposerStatusTests.Run((ok, name) => Check(ok, name));
            ModeSelectorTests.Run((ok, name) => Check(ok, name), Eq);
            ResidualFixTests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            RequestPhaseTests.Run((ok, name) => Check(ok, name));
            LaneInstallerTests.Run((ok, name) => Check(ok, name));
            LocalizationUiTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "ui1037")
        {
            BughuntUi1037Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0937Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0837Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0737Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0707Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0607Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0507Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0437Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0337Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0237Tests.Run((ok, name) => Check(ok, name));
            BughuntUiIntegrate03370437Tests.Run((ok, name) => Check(ok, name));
            ComposerStatusTests.Run((ok, name) => Check(ok, name));
            ModeSelectorTests.Run((ok, name) => Check(ok, name), Eq);
            ResidualFixTests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            LocalizationUiTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "ui0937")
        {
            BughuntUi0937Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0837Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0737Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0707Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0607Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0507Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0437Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0337Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0237Tests.Run((ok, name) => Check(ok, name));
            BughuntUiIntegrate03370437Tests.Run((ok, name) => Check(ok, name));
            ComposerStatusTests.Run((ok, name) => Check(ok, name));
            ModeSelectorTests.Run((ok, name) => Check(ok, name), Eq);
            ResidualFixTests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            LocalizationUiTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "ui0837")
        {
            BughuntUi0837Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0737Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0707Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0607Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0507Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0437Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0337Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0237Tests.Run((ok, name) => Check(ok, name));
            BughuntUiIntegrate03370437Tests.Run((ok, name) => Check(ok, name));
            ComposerStatusTests.Run((ok, name) => Check(ok, name));
            ModeSelectorTests.Run((ok, name) => Check(ok, name), Eq);
            ResidualFixTests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            LocalizationUiTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "ui0737")
        {
            BughuntUi0737Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0707Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0607Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0507Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0437Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0337Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0237Tests.Run((ok, name) => Check(ok, name));
            BughuntUiIntegrate03370437Tests.Run((ok, name) => Check(ok, name));
            ComposerStatusTests.Run((ok, name) => Check(ok, name));
            ModeSelectorTests.Run((ok, name) => Check(ok, name), Eq);
            ResidualFixTests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            LocalizationUiTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "ui0707")
        {
            BughuntUi0707Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0607Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0507Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0437Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0337Tests.Run((ok, name) => Check(ok, name));
            BughuntUi0237Tests.Run((ok, name) => Check(ok, name));
            BughuntUiIntegrate03370437Tests.Run((ok, name) => Check(ok, name));
            ComposerStatusTests.Run((ok, name) => Check(ok, name));
            ModeSelectorTests.Run((ok, name) => Check(ok, name), Eq);
            ResidualFixTests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            LocalizationUiTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1737")
        {
            BughuntNet1737Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "fix6")
        {
            BughuntFix6UiTests.Run((ok, name) => Check(ok, name));
            BughuntUpd1737Tests.Run((ok, name) => Check(ok, name));
            UpdateServiceTests.Run((ok, name) => Check(ok, name));
            ToolCatalogTests.Run((ok, name) => Check(ok, name));
            LocalizationUiTests.Run((ok, name) => Check(ok, name));
            InstallerContractTests.Run((ok, name) => Check(ok, name));
            LaneInstallerTests.Run((ok, name) => Check(ok, name));
            Bughunt1837Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "db1937")
        {
            BughuntDb1937aTests.Run(Check, Eq);
            BughuntDb1937bTests.Run((ok, name) => Check(ok, name));
            BughuntDb1937cTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1937")
        {
            BughuntNet1937Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2007")
        {
            BughuntNet2007Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "fix6db")
        {
            Bughunt1907DbTests.Run((ok, name) => Check(ok, name));
            BughuntDb1937aTests.Run(Check, Eq);
            BughuntDb1937bTests.Run((ok, name) => Check(ok, name));
            BughuntDb1937cTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2037")
        {
            BughuntNet2037Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2107")
        {
            BughuntNet2107Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2207")
        {
            BughuntNet2207Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "bughunt1837")
        {
            Bughunt1837Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon1937")
        {
            BughuntMon1937Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2007")
        {
            BughuntMon2007Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "fix6net")
        {
            Bughunt1907NetTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2037")
        {
            BughuntMon2037Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2107")
        {
            BughuntMon2107Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "mon2207")
        {
            BughuntMon2207Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && (args[0] == "mon0337" || args[0] == "mon0437" || args[0] == "mon0507" || args[0] == "mon0607" || args[0] == "mon0707" || args[0] == "mon0737" || args[0] == "mon0837" || args[0] == "mon0937" || args[0] == "mon1037" || args[0] == "mon1107b" || args[0] == "mon1207" || args[0] == "mon1237" || args[0] == "mon1307"))
        {
            BughuntMon0337Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0437Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0507Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0607Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0707Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0737Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0837Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0937Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1037Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1107bTests.Run((ok, name) => Check(ok, name));
            BughuntMon1207Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1237Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1307Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "monitor")
        {
            BugMonitorTests.Run((ok, name) => Check(ok, name), Eq);
            MonitorCompletenessTests.Run((ok, name) => Check(ok, name));
            BugMonitorAuditTests.Run((ok, name) => Check(ok, name));
            MonitorCoverageTests.Run((ok, name) => Check(ok, name));
            MonitorGapsTests.Run((ok, name) => Check(ok, name));
            MonitorLaneTests.Run((ok, name) => Check(ok, name));
            // mon2137d26: guard tests reclassified into
            // the monitor shard (were full-suite only).
            ActivityMonitorGuardTests.Run((ok, name) => Check(ok, name));
            BughuntMon1737Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1937Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2007Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1907Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2037Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2107Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2207Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            BughuntMon0107Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            BughuntMon1337Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1407Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1437Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1507Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1607Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1637Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1707d25Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1737d25Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1807d25Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1907d25Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1937d25Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2007d25Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2037d25Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2137d25Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2107d25Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2307d25Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0107d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0137d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0307d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0407d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0437d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0507d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0537d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0707d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0607d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0637d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0737d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1407d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1437d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1507d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1537d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1637d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1707d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1737d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1807d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1837d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1937d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2007d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2037d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2107d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2137d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2207d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2237d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon2337d26Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0007d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0107d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0137d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0207d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0237d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0307d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0337d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0407d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0437d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0507d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0537d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0607d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0637d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0707d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0737d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0807d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0837d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1037d27Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0137Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0237Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0337Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0437Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0507Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0607Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0707Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0737Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0837Tests.Run((ok, name) => Check(ok, name));
            BughuntMon0937Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1037Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1107bTests.Run((ok, name) => Check(ok, name));
            BughuntMon1207Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1237Tests.Run((ok, name) => Check(ok, name));
            BughuntMon1307Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "modes")
        {
            Capability10xTests.Run((ok, name) => Check(ok, name), Eq);
            TrainingModesTests.Run((ok, name) => Check(ok, name), Eq);
            TrainerTests.Run((ok, name) => Check(ok, name), Eq);
            TrainingModesMaxTests.Run((ok, name) => Check(ok, name), Eq);
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1807")
        {
            BughuntNet1807Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2137x")
        {
            BughuntNet2037Tests.Run((ok, name) => Check(ok, name));
            BughuntNet2137xTests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2237")
        {
            BughuntNet2237Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2307")
        {
            BughuntNet2307Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0007")
        {
            BughuntNet0007Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0137")
        {
            BughuntNet0137Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0237")
        {
            BughuntNet0237Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0307")
        {
            BughuntNet0307Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0337")
        {
            BughuntNet0337Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0407")
        {
            BughuntNet0407Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0507")
        {
            BughuntNet0507Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0537")
        {
            BughuntNet0537Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0607")
        {
            BughuntNet0607Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0637")
        {
            BughuntNet0637Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0707")
        {
            BughuntNet0707Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0737")
        {
            BughuntNet0737Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0807")
        {
            BughuntNet0807Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0837")
        {
            BughuntNet0837Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0907")
        {
            BughuntNet0907Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0937")
        {
            BughuntNet0937Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1007")
        {
            BughuntNet1007Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1237")
        {
            BughuntNet1237Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1337")
        {
            BughuntNet1337Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1407")
        {
            BughuntNet1407Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1437")
        {
            BughuntNet1437Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1607")
        {
            BughuntNet1607Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1637")
        {
            BughuntNet1637Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1707d25")
        {
            BughuntNet1707d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1737d25")
        {
            BughuntNet1737d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1807d25")
        {
            BughuntNet1807d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1907d25")
        {
            BughuntNet1907d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1937d25")
        {
            BughuntNet1937d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2007d25")
        {
            BughuntNet2007d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2037d25")
        {
            BughuntNet2037d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2137d25")
        {
            BughuntNet2137d25Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0007d26")
        {
            BughuntNet0007d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0107d26")
        {
            Net2037ProviderTests.Run((ok, name) => Check(ok, name));
            Net2137ProviderTests.Run((ok, name) => Check(ok, name));
            BughuntNet0107d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0137d26")
        {
            BughuntNet0137d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0307d26")
        {
            BughuntNet0307d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0407d26")
        {
            BughuntNet0407d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0437d26")
        {
            BughuntNet0437d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0507d26")
        {
            BughuntNet0507d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0537d26")
        {
            BughuntNet0537d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0607d26")
        {
            BughuntNet0607d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0637d26")
        {
            BughuntNet0637d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0707d26")
        {
            BughuntNet0707d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0737d26")
        {
            BughuntNet0737d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1407d26")
        {
            BughuntNet1407d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1437d26")
        {
            BughuntNet1437d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1537d26")
        {
            BughuntNet1537d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1637d26")
        {
            BughuntNet1637d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1707d26")
        {
            BughuntNet1707d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1737d26")
        {
            BughuntNet1737d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1807d26")
        {
            BughuntNet1807d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1837d26")
        {
            BughuntNet1837d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1907d26")
        {
            BughuntNet1907d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1937d26")
        {
            BughuntNet1937d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2137d26")
        {
            BughuntNet2137d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0337d27")
        {
            BughuntNet0337d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0407d27")
        {
            BughuntNet0407d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0437d27")
        {
            BughuntNet0437d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0737d27")
        {
            BughuntNet0737d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0807d27")
        {
            BughuntNet0807d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0937d27")
        {
            BughuntNet0937d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1007d27")
        {
            BughuntNet1007d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1037d27")
        {
            BughuntNet1037d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0907d27")
        {
            BughuntNet0907d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0837d27")
        {
            BughuntNet0837d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0707d27")
        {
            BughuntNet0707d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0637d27")
        {
            BughuntNet0637d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0607d27")
        {
            BughuntNet0607d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0537d27")
        {
            BughuntNet0537d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0507d27")
        {
            BughuntNet0507d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0307d27")
        {
            BughuntNet0307d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0207d27")
        {
            BughuntNet0207d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0137d27")
        {
            BughuntNet0137d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0107d27")
        {
            BughuntNet0107d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net0007d27")
        {
            BughuntNet0007d27Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2337d26")
        {
            BughuntNet2337d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2237d26")
        {
            BughuntNet2237d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2207d26")
        {
            BughuntNet2207d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2107d26")
        {
            BughuntNet2107d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net2037d26")
        {
            BughuntNet2037d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1507d26")
        {
            BughuntNet1507d26Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0 && args[0] == "net1137")
        {
            BughuntNet1137Tests.Run((ok, name) => Check(ok, name));
            Console.WriteLine("== " + _passed + " passed, " +
                _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (args.Length > 0)
        {
            switch (args[0])
            {
                case "net0007":
                    BughuntNet0007Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "net0107":
                    BughuntNet0107Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "net0137":
                    BughuntNet0137Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "net0237":
                    BughuntNet0237Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "net0337":
                    BughuntNet0337Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "net0437":
                    BughuntNet0437Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet0507Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "net0507":
                    BughuntNet0507Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "netintegrate":
                    BughuntNetIntegrateTests.Run((ok, name) => Check(ok, name));
                    break;
                case "net0607":
                    BughuntNet0607Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "net0707":
                    BughuntNet0707Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "net0737":
                    BughuntNet0737Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "net0837":
                    BughuntNet0837Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "net0937":
                    BughuntNet0937Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "net1037":
                    BughuntNet1037Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "net1107":
                    BughuntNet1107Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "net1207":
                    BughuntNet1207Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet1237Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "net1237":
                    BughuntNet1237Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "net1307":
                    BughuntNet1307Tests.Run((ok, name) => Check(ok, name));
                    break;
                case "provider":
                    Net2037ProviderTests.Run((ok, name) => Check(ok, name));
                    Net2137ProviderTests.Run((ok, name) => Check(ok, name));
                    ProviderBughunt1737Tests.Run((ok, name) => Check(ok, name));
                    NetBughuntTests.Run((ok, name) => Check(ok, name));
                    ProviderSecurityLaneTests.Run((ok, name) => Check(ok, name));
                    SettingsPersistenceBughuntTests.Run((ok, name) => Check(ok, name));
                    SecurityBughuntTests.Run((ok, name) => Check(ok, name));
                    ModeSelectorTests.Run((ok, name) => Check(ok, name), Eq);
                    BughuntAgent0037Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet0107Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet0137Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet0237Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet0337Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet0437Tests.Run((ok, name) => Check(ok, name));
                    BughuntNetIntegrateTests.Run((ok, name) => Check(ok, name));
                    BughuntNet0507Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet0607Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet0707Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet0737Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet0837Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet0937Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet1037Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet1107Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet1207Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet1237Tests.Run((ok, name) => Check(ok, name));
                    BughuntNet1307Tests.Run((ok, name) => Check(ok, name));
                    break;
                default:
                    Console.WriteLine("unknown filter: " + args[0]);
                    return 2;
            }
            Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
            return _failed == 0 ? 0 : 1;
        }
        if (InShard(0)) { PlanOrchestrationTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(1)) { BughuntAgent0037Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(2)) { JalaliTests(); }
        if (InShard(3)) { ReferenceTests(); }
        if (InShard(4)) { TemplateTests(); }
        if (InShard(5)) { CustomSpecTests(); }
        if (InShard(6)) { ValidationErrorTests(); }
        if (InShard(7)) { FormulaCatalogTests(); }
        if (InShard(8)) { LargeSampleTests(); }
        if (InShard(9)) { ProviderProtocolTests(); }
        if (InShard(10)) { ProviderPresetTests(); }
        if (InShard(11)) { LearningTests(); }
        if (InShard(12)) { DiagnosticsTests(); }
        if (InShard(13)) { BidiTests(); }
        if (InShard(14)) { PatternsTests(); }
        if (InShard(15)) { SkillsTests(); }
        if (InShard(16)) { VisualTests(); }
        if (InShard(17)) { DesignTests.Run(Check, Eq); }
        if (InShard(18)) { AfghanTests.Run(Check, Eq); }
        if (InShard(19)) { SkillGateTests.Run(Check, Eq); }
        if (InShard(20)) { SkillEvalTests.Run(Check, Eq); }
        if (InShard(21)) { SafetyTests.Run(Check, Eq); }
        if (InShard(22)) { HardeningTests.Run(Check, Eq); }
        if (InShard(23)) { UpdateServiceTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(24)) { ToolCatalogTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(25)) { JournalTests.Run(Check, Eq); }
        if (InShard(26)) { WordReviewTests.Run(Check, Eq); }
        if (InShard(27)) { LaneWordTests.Run(Check, Eq); }
        if (InShard(28)) { CompetitorLaneTests.Run(Check, Eq); }
        if (InShard(29)) { PowerPointFidelityTests.Run(Check, Eq); }
        if (InShard(30)) { SecurityTests.Run(Check, Eq); }
        if (InShard(31)) { WiringTests.Run(Check, Eq); }
        if (InShard(32)) { CompositionTests.Run(Check, Eq); }
        if (InShard(33)) { GovLexiconTests.Run(Check, Eq); }
        if (InShard(34)) { FuzzTests.Run(Check, Eq); }
        if (InShard(35)) { FeatureFlagTests.Run(Check); }
        if (InShard(36)) { ProQualityPropertyTests.Run(Check); }
        if (InShard(37)) { PerformanceTests.Run(Check, Eq); }
        if (InShard(38)) { PerfLaneTests.Run(Check, Eq); }
        if (InShard(39)) { SpeedLaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(40)) { CorpusTests.Run(Check, Eq); }
        if (InShard(41)) { Round3DatabaseTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(42)) { Round3ProviderTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(43)) { NightProviderTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(44)) { Focus2ProviderTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(45)) { LaneProviderTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(46)) { ProviderBughunt1737Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(47)) { BughuntNet1737Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(48)) { BughuntNet1937Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(49)) { BughuntNet2007Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(50)) { BughuntNet2037Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(51)) { BughuntNet2107Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(52)) { BughuntNet2207Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(53)) { Net2037ProviderTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(54)) { Net2137ProviderTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(55)) { ProviderSecurityLaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(56)) { Net1637ProviderTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(57)) { AdapterContractTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(58)) { Round3AgentTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(59)) { TextProtocolMonitorTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(60)) { ModelAlignmentTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(61)) { DeterministicBuildTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(62)) { Round3SkillTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(63)) { Round3UiTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(64)) { LocalizationUiTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(65)) { Round3CoreTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(66)) { Round3HostTests.Run(Check, Eq); }
        if (InShard(67)) { BugMonitorTests.Run((ok, name) => Check(ok, name), Eq); }
        if (InShard(67)) { MonitorCompletenessTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(67)) { MonitorRetrievalLaneTests.Run((ok, name, detail) => Check(ok, name, detail)); }
        if (InShard(67)) { RetrievalQualityLaneTests.Run((ok, name, detail) => Check(ok, name, detail)); }
        if (InShard(68)) { BugMonitorAuditTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(69)) { MonitorCoverageTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(70)) { MonitorGapsTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(71)) { MonitorLaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(72)) { BughuntMon1737Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(73)) { BughuntMon1937Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(74)) { BughuntMon2007Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(75)) { BughuntMon1907Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(76)) { BughuntMon2037Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(77)) { BughuntMon2207Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(78)) { ActivityMonitorGuardTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(79)) { MonitorParticleTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(80)) { BughuntMon1107Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(81)) { ResidualFixTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(82)) { NightDatabaseTests.Run(Check, Eq); }
        if (InShard(83)) { InstallerContractTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(84)) { SecurityBughuntTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(85)) { LaneInstallerTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(86)) { OldBuildAuditTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(87)) { NightSettingsTests.Run((ok, name) => Check(ok, name), Eq); }
        if (InShard(88)) { SettingsPersistenceBughuntTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(89)) { CrossAppTests.Run((ok, name) => Check(ok, name), Eq); }
        if (InShard(90)) { LearningDeepTests.Run(Check, Eq); }
        if (InShard(91)) { Focus2DatabaseTests.Run(Check, Eq); }
        if (InShard(92)) { LaneDatabaseTests.Run(Check, Eq); }
        if (InShard(93)) { AboutSocialsTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(94)) { JalaliBughunt2107Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(95)) { LaneMathTests.Run(Check, Eq); }
        if (InShard(96)) { LaneExcelMathTests.Run(Check, Eq); }
        if (InShard(97)) { LanePriceTests.Run(Check, Eq); }
        if (InShard(98)) { LaneSecurityTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(99)) { LaneIoTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(100)) { LaneStartupTests.Run((ok, name) => Check(ok, name), Eq); }
        if (InShard(101)) { OldHostsAuditTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(102)) { OldUiTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(103)) { LaneParticleBugHuntTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(104)) { OldCoreAuditTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(105)) { LaneExcelCapsTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(106)) { BugHuntExcel2037Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(107)) { BughuntExcel0037Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(108)) { BughuntExcelFix2Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(109)) { Particle2313Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(110)) { LanePptTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(111)) { DocsVersionTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(112)) { LaneCoverageTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(113)) { OfficeMapTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(114)) { LaneCompatTests.Run(Check, Eq); }
        if (InShard(115)) { LaneDbSkillTests.Run(Check, Eq); }
        if (InShard(116)) { SalvageTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(117)) { TemplatesComposerTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(118)) { PaneWidthTests.Run((ok, name) => Check(ok, name), Eq); }
        if (InShard(119)) { PaneChromeTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(120)) { PaneOpenTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(121)) { SettingsModelTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(122)) { ModeSelectorTests.Run((ok, name) => Check(ok, name), Eq); }
        if (InShard(123)) { ComposerStatusTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(124)) { UiExactnessLaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(125)) { BughuntUi0037Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(126)) { BughuntUi0107Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(127)) { BughuntUi0137Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(128)) { BughuntUi0237Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(129)) { BughuntUi0337Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(130)) { BughuntUi0437Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(131)) { BughuntUiIntegrate03370437Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(132)) { BughuntUi0507Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(133)) { BughuntUi0607Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(134)) { ChatHistoryTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(135)) { DatabaseRescueTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(136)) { ModelSelfAccessTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(137)) { RequestPhaseTests.Run((ok, name) => Check(ok, name)); }
        // cap10x is 63,363 checks in one group; split into 8
        // slices (see Capability10xTests.RunPart and
        // CapPartShard) so no shard carries ~73% of the suite.
        for (int capPart = 0; capPart < 8; capPart++)
            if (InShardPart(capPart)) { Capability10xTests.RunPart((ok, name) => Check(ok, name), Eq, capPart, 8); }
        if (InShard(139)) { TrainerTests.Run((ok, name) => Check(ok, name), Eq); }
        if (InShard(140)) { TrainingModesTests.Run((ok, name) => Check(ok, name), Eq); }
        if (InShard(141)) { TrainingModesMaxTests.Run((ok, name) => Check(ok, name), Eq); }
        if (InShard(142)) { BughuntOffice1637Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(143)) { BughuntWordPpt0037Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(144)) { BughuntWordPpt0407Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(145)) { BughuntWordPpt1107Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(146)) { BughuntDbComfixTests.Run(Check, Eq); }
        if (InShard(147)) { BughuntDb0107Tests.Run(Check, Eq); }
        if (InShard(148)) { BughuntDb0137Tests.Run(Check, Eq); }
        if (InShard(149)) { BughuntDb0237Tests.Run(Check, Eq); }
        if (InShard(150)) { BughuntDb0337Tests.Run(Check, Eq); }
        if (InShard(151)) { BughuntDb0437Tests.Run(Check, Eq); }
        if (InShard(152)) { BughuntDb0537Tests.Run(Check, Eq); }
        if (InShard(153)) { BughuntDb0607Tests.Run(Check, Eq); }
        if (InShard(154)) { BughuntTrain1807Tests.Run((ok, name) => Check(ok, name), Eq); }
        if (InShard(155)) { NetBughuntTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(156)) { BughuntDb0407Tests.Run(Check, Eq); }
        if (InShard(157)) { BughuntDb1107Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(158)) { BughuntUpd1737Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(159)) { Bughunt1837Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(160)) { BughuntUi2007Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(161)) { Bughunt1907NetTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(162)) { BughuntDb1937aTests.Run(Check, Eq); }
        if (InShard(163)) { BughuntDb1937bTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(164)) { BughuntDb1937cTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(165)) { BughuntDb2007Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(166)) { Bughunt1907DbTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(167)) { BughuntDb2037Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(168)) { BughuntUi2037IntTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(169)) { BughuntDb2107Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(170)) { BughuntUi2107Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(171)) { BughuntDb2207Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(172)) { BughuntUi2207IntTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(173)) { BughuntMon0337Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(174)) { BughuntMon0437Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(175)) { BughuntMon0507Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(176)) { BughuntMon0607Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(177)) { BughuntMon0707Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(178)) { BughuntUi0707Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(179)) { BughuntNet0707Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(180)) { BughuntDb0707Tests.Run(Check, Eq); }
        if (InShard(181)) { MutationTargetTests.Run(Check); }
        if (InShard(182)) { BughuntMon0737Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(183)) { BughuntMon0837Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(184)) { BughuntMon0937Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(185)) { BughuntMon1037Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(186)) { BughuntMon1107bTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(187)) { BughuntMon1207Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(188)) { BughuntMon1237Tests.Run((ok, name) => Check(ok, name)); BughuntMon1307Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(189)) { BughuntNet0737Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(190)) { BughuntNet0837Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(191)) { BughuntNet0937Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(192)) { BughuntNet1037Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(193)) { BughuntNet1107Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(194)) { BughuntNet1207Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(195)) { BughuntNet1237Tests.Run((ok, name) => Check(ok, name)); BughuntNet1307Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(196)) { BughuntDb0737Tests.Run(Check, Eq); }
        if (InShard(197)) { BughuntDb0837Tests.Run(Check, Eq); }
        if (InShard(198)) { BughuntDb0937Tests.Run(Check, Eq); }
        if (InShard(199)) { BughuntDb1037Tests.Run(Check, Eq); }
        if (InShard(200)) { BughuntDb1107bTests.Run(Check, Eq); }
        if (InShard(201)) { BughuntDb1207Tests.Run(Check, Eq); }
        if (InShard(202)) { BughuntDb1237Tests.Run(Check, Eq); BughuntDb1307Tests.Run(Check, Eq); }
        if (InShard(203)) { BughuntUi0737Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(204)) { BughuntUi0837Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(205)) { BughuntUi0937Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(206)) { BughuntUi1037Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(207)) { BughuntUi1107Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(208)) { BughuntUi1207Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(209)) { BughuntUi1237Tests.Run((ok, name) => Check(ok, name)); BughuntUi1307Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(210)) { BughuntMon2107Tests.Run((ok, name) => Check(ok, name)); }
        // UI lane suites integrated from refs/lanes/ui (v0.2).
        if (InShard(211)) { BughuntUi0007Tests.Run((ok, name) => Check(ok, name)); BughuntUi1407Tests.Run((ok, name) => Check(ok, name)); BughuntUi1437Tests.Run((ok, name) => Check(ok, name)); BughuntUi1607Tests.Run((ok, name) => Check(ok, name)); BughuntUi1707Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(212)) { BughuntUi2137Tests.Run((ok, name) => Check(ok, name)); BughuntUi2237Tests.Run((ok, name) => Check(ok, name)); BughuntUi2307Tests.Run((ok, name) => Check(ok, name)); BughuntUi0007Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi0137Dec25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(213)) { BughuntUi0237Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi0307Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi0337Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi0407Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi0507Dec25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(214)) { BughuntUi0537Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi0607Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi0637Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi0707Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi0737Dec25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(215)) { BughuntUi0807Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi0837Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi0907Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi0937Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi1007Dec25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(216)) { BughuntUi1137Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi1237Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi1337Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi1407Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi1437Dec25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(217)) { BughuntUi1507Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi1607Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi1637Dec25Tests.Run((ok, name) => Check(ok, name)); BughuntUi1707d25Tests.Run((ok, name) => Check(ok, name)); BughuntUi1737d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(218)) { BughuntUi1807d25Tests.Run((ok, name) => Check(ok, name)); BughuntUi1907d25Tests.Run((ok, name) => Check(ok, name)); BughuntUi1937d25Tests.Run((ok, name) => Check(ok, name)); BughuntUi2007d25Tests.Run((ok, name) => Check(ok, name)); BughuntUi2037d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(219)) { BughuntUi2137d25Tests.Run((ok, name) => Check(ok, name)); BughuntUi0107d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi0137d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi0307d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi0407d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(220)) { BughuntUi0437d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi0507d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi0537d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi0607d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi0637d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(221)) { BughuntUi0707d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi0737d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi1407d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi1437d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi1507d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(222)) { BughuntUi1537d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi1637d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi1707d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi1737d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi1807d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(223)) { BughuntUi1837d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi1907d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi1937d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi2007d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi2037d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(224)) { BughuntUi2107d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi2137d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi2207d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi2237d26Tests.Run((ok, name) => Check(ok, name)); BughuntUi2337d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(225)) { BughuntUi0007d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi0107d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi0137d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi0207d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi0237d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(226)) { BughuntUi0307d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi0337d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi0407d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi0437d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi0507d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(227)) { BughuntUi0537d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi0607d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi0637d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi0707d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi0737d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(228)) { BughuntUi0807d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi0837d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi0907d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi0937d27Tests.Run((ok, name) => Check(ok, name)); BughuntUi1007d27Tests.Run((ok, name) => Check(ok, name)); }
        // DB lane suites integrated (v0.2).
        if (InShard(229)) { BughuntDb2137Tests.Run(Check, Eq); }
        if (InShard(230)) { BughuntDb2237Tests.Run(Check, Eq); }
        if (InShard(231)) { BughuntDb2307Tests.Run(Check, Eq); }
        if (InShard(232)) { BughuntDb1137Tests.Run(Check, Eq); }
        if (InShard(233)) { BughuntDb0007Tests.Run(Check, Eq); }
        if (InShard(234)) { BughuntDb0507Tests.Run(Check, Eq); }
        if (InShard(235)) { BughuntDb0537bTests.Run(Check, Eq); }
        if (InShard(236)) { BughuntDb0607cTests.Run(Check, Eq); }
        if (InShard(237)) { BughuntDb0007d26Tests.Run(Check, Eq); }
        if (InShard(238)) { BughuntDb0107d26Tests.Run(Check, Eq); }
        if (InShard(239)) { BughuntDb0137d26Tests.Run(Check, Eq); }
        if (InShard(240)) { BughuntDb0307d26Tests.Run(Check, Eq); }
        if (InShard(241)) { BughuntDb0407d26Tests.Run(Check, Eq); }
        if (InShard(242)) { BughuntDb0437d26Tests.Run(Check, Eq); }
        // NET lane suites integrated, renumbered after UI 211-228 + DB 229-242 (v0.2).
        if (InShard(243)) { BughuntNet1807Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(244)) { BughuntNet2137xTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(245)) { BughuntNet2237Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(246)) { BughuntNet2307Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(247)) { BughuntNet0007Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(248)) { BughuntNet0307Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(249)) { BughuntNet0407Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(250)) { BughuntNet0537Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(251)) { BughuntNet0637Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(252)) { BughuntNet0807Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(253)) { BughuntNet0907Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(254)) { BughuntNet1007Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(255)) { BughuntNet1337Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(256)) { BughuntNet1407Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(257)) { BughuntNet1437Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(258)) { BughuntNet1607Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(259)) { BughuntNet1637Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(260)) { BughuntNet1707d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(261)) { BughuntNet1737d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(262)) { BughuntNet1807d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(263)) { BughuntNet1907d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(264)) { BughuntNet1937d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(265)) { BughuntNet2007d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(266)) { BughuntNet2037d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(267)) { BughuntNet2137d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(268)) { BughuntNet0007d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(269)) { BughuntNet0107d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(270)) { BughuntNet0137d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(271)) { BughuntNet0307d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(272)) { BughuntNet0407d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(273)) { BughuntNet0437d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(274)) { BughuntNet0507d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(275)) { BughuntNet0537d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(276)) { BughuntNet0607d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(277)) { BughuntNet0637d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(278)) { BughuntNet0707d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(279)) { BughuntNet0737d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(280)) { BughuntNet1407d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(281)) { BughuntNet1437d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(282)) { BughuntNet1537d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(283)) { BughuntNet1637d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(284)) { BughuntNet1707d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(285)) { BughuntNet1737d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(286)) { BughuntNet1807d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(287)) { BughuntNet1837d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(288)) { BughuntNet1907d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(289)) { BughuntNet1937d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(290)) { BughuntNet2137d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(291)) { BughuntNet0337d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(292)) { BughuntNet0407d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(293)) { BughuntNet0437d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(294)) { BughuntNet0737d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(295)) { BughuntNet0807d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(296)) { BughuntNet0937d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(297)) { BughuntNet1007d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(298)) { BughuntNet1037d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(299)) { BughuntNet0907d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(300)) { BughuntNet0837d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(301)) { BughuntNet0707d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(302)) { BughuntNet0637d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(303)) { BughuntNet0607d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(304)) { BughuntNet0537d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(305)) { BughuntNet0507d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(306)) { BughuntNet0307d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(307)) { BughuntNet0207d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(308)) { BughuntNet0137d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(309)) { BughuntNet0107d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(310)) { BughuntNet0007d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(311)) { BughuntNet2337d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(312)) { BughuntNet2237d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(313)) { BughuntNet2207d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(314)) { BughuntNet2107d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(315)) { BughuntNet2037d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(316)) { BughuntNet1507d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(317)) { BughuntNet1137Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(318)) { BughuntNet0137Tests.Run((ok, name) => Check(ok, name)); BughuntNet0137LaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(319)) { BughuntNet0237Tests.Run((ok, name) => Check(ok, name)); BughuntNet0237LaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(320)) { BughuntNet0337Tests.Run((ok, name) => Check(ok, name)); BughuntNet0337LaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(321)) { BughuntNet0507Tests.Run((ok, name) => Check(ok, name)); BughuntNet0507LaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(322)) { BughuntNet0607Tests.Run((ok, name) => Check(ok, name)); BughuntNet0607LaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(323)) { BughuntNet0707LaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(324)) { BughuntNet0737LaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(325)) { BughuntNet0837LaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(326)) { BughuntNet0937LaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(327)) { BughuntNet1237LaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(328)) { BughuntNet1937LaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(329)) { BughuntNet2037LaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(330)) { BughuntNet2207LaneTests.Run((ok, name) => Check(ok, name)); }
        // MONITOR lane suites integrated from refs/int/mon
        // (v0.2): renumbered after existing max shard 330.
        if (InShard(331)) { BughuntMon1337Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(332)) { BughuntMon1407Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(333)) { BughuntMon1437Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(334)) { BughuntMon1507Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(335)) { BughuntMon1607Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(336)) { BughuntMon1637Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(337)) { BughuntMon1707d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(338)) { BughuntMon1737d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(339)) { BughuntMon1807d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(340)) { BughuntMon1907d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(341)) { BughuntMon1937d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(342)) { BughuntMon2007d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(343)) { BughuntMon2037d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(344)) { BughuntMon2137d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(345)) { BughuntMon2107d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(346)) { BughuntMon2307d25Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(347)) { BughuntMon0107d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(348)) { BughuntMon0137d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(349)) { BughuntMon0307d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(350)) { BughuntMon0407d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(351)) { BughuntMon0437d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(352)) { BughuntMon0507d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(353)) { BughuntMon0537d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(354)) { BughuntMon0707d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(355)) { BughuntMon0607d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(356)) { BughuntMon0637d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(357)) { BughuntMon0737d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(358)) { BughuntMon1407d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(359)) { BughuntMon1437d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(360)) { BughuntMon1507d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(361)) { BughuntMon1537d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(362)) { BughuntMon1637d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(363)) { BughuntMon2337d26Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(364)) { BughuntMon0007d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(365)) { BughuntMon0107d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(366)) { BughuntMon0137d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(367)) { BughuntMon0207d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(368)) { BughuntMon0237d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(369)) { BughuntMon0307d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(370)) { BughuntMon0337d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(371)) { BughuntMon0407d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(372)) { BughuntMon0437d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(396)) { BughuntMon0507d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(374)) { BughuntMon0537d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(375)) { BughuntMon0607d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(376)) { BughuntMon0637d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(377)) { BughuntMon0707d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(378)) { BughuntMon0737d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(379)) { BughuntMon0807d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(380)) { BughuntMon0837d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(381)) { BughuntMon0907d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(382)) { BughuntMon0937d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(383)) { BughuntMon1007d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(384)) { BughuntMon1037d27Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(385)) { BughuntMon0137Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(386)) { BughuntMon0237Tests.Run((ok, name) => Check(ok, name)); }
        if (InShard(387)) { VerifyRootCauseTests.Run(Check, Eq); }
        if (InShard(387)) { V03LaneCTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(392)) { ToolLaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(393)) { BatchLaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(394)) { UxLaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(395)) { LongPromptTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(373)) { ToolCallLaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(373)) { ToolCallFuzzTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(397)) { Cycle6LaneTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(398)) { Cycle7PromptTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(399)) { Cycle7WordTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(400)) { Cycle7ToolTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(401)) { Cycle8ToolTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(402)) { Cycle8WordPptTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(403)) { Cycle9ToolTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(404)) { Cycle9WordPptTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(405)) { Cycle10ToolTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(406)) { Cycle10WordPptTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(407)) { Cycle11ToolTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(408)) { Cycle11WordPptTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(409)) { Cycle12ToolTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(410)) { Cycle12WordPptTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(411)) { Cycle13ToolTests.Run((ok, name) => Check(ok, name)); }
        if (InShard(412)) { Cycle13WordPptTests.Run((ok, name) => Check(ok, name)); }
        Console.WriteLine("== " + _passed + " passed, " + _failed + " failed ==");
        return _failed == 0 ? 0 : 1;
    }

    private static void JalaliTests()
    {
        Eq("2024-03-20", JalaliCalendar.ToGregorian(1403, 1, 1).ToString("yyyy-MM-dd"), "jalali 1403/01/01");
        Eq("2025-03-21", JalaliCalendar.ToGregorian(1404, 1, 1).ToString("yyyy-MM-dd"), "jalali 1404/01/01");
        Eq("2024-09-22", JalaliCalendar.ToGregorian(1403, 7, 1).ToString("yyyy-MM-dd"), "jalali 1403/07/01");
        Eq("1403/07/15", JalaliCalendar.Format(new DateTime(2024, 10, 6)), "gregorian->jalali");
        int y, m, d;
        Check(JalaliCalendar.TryParse("۱۴۰۳/۰۷/۱۵", out y, out m, out d) && y == 1403 && m == 7 && d == 15,
            "jalali parse Persian digits");
        Check(!JalaliCalendar.TryParse("1403/13/01", out y, out m, out d), "jalali rejects month 13");
        Check(!JalaliCalendar.IsValid(1402, 12, 30), "jalali 1402 not leap: Esfand 30 invalid");
        Check(JalaliCalendar.IsValid(1403, 12, 30), "jalali 1403 leap: Esfand 30 valid");
        Eq(12, JalaliCalendar.MonthNamesFa.Length, "jalali month names");
        Eq("حمل", JalaliCalendar.MonthNamesFa[0], "jalali first month Hamal");
    }

    private static void ReferenceTests()
    {
        Eq(34, AfghanReference.ProvinceNamesFa.Count, "34 provinces fa");
        Eq(34, AfghanReference.ProvinceNamesEn.Count, "34 provinces en");
        Check(AfghanReference.IsProvince("کابل") && AfghanReference.IsProvince("Herat"), "province lookup");
        Check(!AfghanReference.IsProvince("تهران"), "non-Afghan province rejected");
        Check(AfghanReference.IsPhone("0700 123 456"), "phone 07xx");
        Check(AfghanReference.IsPhone("+93 799 123 456"), "phone +93");
        Check(!AfghanReference.IsPhone("12345"), "phone rejects short");
    }

    private static void TemplateTests()
    {
        foreach (string name in DatabaseTemplates.Names)
        {
            var spec = LoadTemplate(name, new JObject { ["organization"] = "نمونه" });
            if (spec == null) continue;
            var plan = DatabaseCompiler.Compile(spec);
            Check(plan.Stages.Count >= 10, name + ": staged plan", plan.Stages.Count + " stages");
            Check(plan.Sheets.Contains(spec.Summary.Sheet), name + ": summary sheet planned");
            Check(plan.Stages.All(s => s.Checks.Count >= 1 && s.Checks.Count <= 12),
                name + ": every stage has 1-12 postconditions");
            Check(plan.Stages.Select(s => s.Id).Distinct().Count() == plan.Stages.Count,
                name + ": stage ids unique");
            // Dependency order: every lookup target sheet is created before its dependent.
            var createOrder = plan.Stages.Where(s => s.Id.StartsWith("db-create-"))
                .Select(s => s.Id.Substring("db-create-".Length)).ToList();
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields.Where(f => f.Type == "lookup"))
                    Check(createOrder.IndexOf(field.LookupEntity) < createOrder.IndexOf(entity.Key),
                        name + ": " + field.LookupEntity + " before " + entity.Key);
            // No stage may exceed create_data_table limits.
            foreach (var stage in plan.Stages.Where(s => s.Tool == "create_data_table"))
            {
                int headers = ((JArray)stage.Args["headers"]).Count;
                int rows = ((JArray)stage.Args["rows"]).Count;
                Check(headers <= 24 && rows <= 50 && (rows + 1) * headers <= 512,
                    name + ": " + stage.Id + " within table limits");
            }
        }

        // School golden assertions.
        var school = LoadTemplate("school", new JObject { ["organization"] = "مکتب نور" });
        var schoolPlan = DatabaseCompiler.Compile(school);
        var students = Stage(schoolPlan, "db-create-students");
        Check(students != null, "school: students stage exists");
        var studentEntity = school.Entity("students");
        int balanceCol = studentEntity.FieldIndex("balance");
        int feeCol = studentEntity.FieldIndex("fee");
        int paidCol = studentEntity.FieldIndex("paid");
        // Blank paid = 0: only the fee gates the balance guard.
        string expectedBalance = "=IF(COUNT($" + DatabaseCompiler.ColumnLetter(feeCol + 1) +
            "5)<1,\"\",IFERROR(ROUND($" +
            DatabaseCompiler.ColumnLetter(feeCol + 1) + "5-IF(COUNT($" +
            DatabaseCompiler.ColumnLetter(paidCol + 1) + "5)=0,0,$" +
            DatabaseCompiler.ColumnLetter(paidCol + 1) + "5),0),\"\"))";
        Eq(expectedBalance, FormulaAt(students, 0, balanceCol), "school: balance formula computed by code");
        Eq("=ROW()-4", FormulaAt(students, 0, 0), "school: id formula");
        var formulaCheck = students.Checks.OfType<JObject>()
            .FirstOrDefault(c => (string)c["kind"] == "formula");
        Check(formulaCheck != null, "school: exact formula postcondition present");
        if (formulaCheck != null)
        {
            double fee = Convert.ToDouble(studentEntity.Rows[0]["fee"]);
            double paid = Convert.ToDouble(studentEntity.Rows[0]["paid"]);
            Eq(fee - paid, Convert.ToDouble(formulaCheck["value"]), "school: expected balance value");
        }
        // Province drop-down must reference the lists sheet, not an over-long inline list.
        var provinceValidation = schoolPlan.Stages.FirstOrDefault(s =>
            s.Tool == "execute_office_capability" &&
            ((string)s.Args["capability"] == "validation.list" &&
             ((string)s.Args["args"]["source"] ?? "").Contains("فهرست‌ها") ||
             (string)s.Args["capability"] == "validation.batch" &&
             s.Args["args"]["items"] is JArray items &&
             items.OfType<JObject>().Any(it =>
                 ((string)it["source"] ?? "").Contains("فهرست‌ها"))));
        Check(provinceValidation != null, "school: provinces validation via reference sheet");
        Check(schoolPlan.Sheets[0] == "فهرست‌ها", "school: lists sheet first");
        // Summary totals are code-computed SUM over capacity range.
        var summary = Stage(schoolPlan, "db-summary");
        string summaryJson = summary.Args.ToString();
        Check(summaryJson.Contains("=SUM(") && summaryJson.Contains("$5:$") &&
              summaryJson.Contains((5 + school.Capacity - 1).ToString()),
            "school: summary SUM over capacity range", summaryJson.Substring(0, Math.Min(200, summaryJson.Length)));

        // Shop snapshot golden: نرخ ثابت هر فروش is a stored literal;
        // only the نرخ فعلی helper pulls live by INDEX/MATCH.
        var shop = LoadTemplate("shop");
        var shopPlan = DatabaseCompiler.Compile(shop);
        var sales = Stage(shopPlan, "db-create-sales");
        var salesEntity = shop.Entity("sales");
        int unitPriceCol = salesEntity.FieldIndex("unit_price");
        int currentCol = salesEntity.FieldIndex("unit_price_current");
        Check(currentCol >= 0 && currentCol < unitPriceCol,
            "shop: نرخ فعلی helper before snapshot");
        string autoFormula = FormulaAt(sales, 0, currentCol);
        Check(autoFormula != null && autoFormula.Contains("INDEX(") && autoFormula.Contains("MATCH(") &&
              autoFormula.Contains("اجناس"), "shop: current-price INDEX/MATCH formula", autoFormula);
        Check(FormulaAt(sales, 0, unitPriceCol) == null,
            "shop: snapshot unit_price is stored, not a formula");

        // sampleData=false strips rows but keeps structure/formulas stages.
        var bare = LoadTemplate("clinic", new JObject { ["sampleData"] = false });
        Check(bare.Entities.All(e => e.Rows.Count == 0), "clinic: sampleData=false clears rows");
        var barePlan = DatabaseCompiler.Compile(bare);
        Check(barePlan.Stages.Any(s => s.Id.StartsWith("db-fill-")), "clinic: fill-down stages without samples");
    }

    private static void CustomSpecTests()
    {
        // 1) Persian school database as a model would emit it (compact spec).
        string json = @"{""title"":""دیتابیس مکتب نور"",""language"":""fa"",""entities"":[
          {""key"":""classes"",""sheet"":""صنف‌ها"",""title"":""فهرست صنف‌ها"",""fields"":[
            {""key"":""name"",""label"":""نام صنف"",""type"":""text"",""required"":true},
            {""key"":""fee"",""label"":""فیس (افغانی)"",""type"":""money""}],
           ""rows"":[{""name"":""صنف اول"",""fee"":12000},{""name"":""صنف دوم"",""fee"":14000}]},
          {""key"":""students"",""sheet"":""شاگردان"",""title"":""فهرست شاگردان"",""fields"":[
            {""key"":""name"",""label"":""نام"",""type"":""text"",""required"":true},
            {""key"":""class"",""label"":""صنف"",""type"":""lookup"",""lookup"":{""entity"":""classes"",""field"":""name""}},
            {""key"":""fee"",""label"":""فیس ثابت (افغانی)"",""type"":""money"",""snapshotFrom"":{""entity"":""classes"",""matchField"":""name"",""valueField"":""fee"",""currentLabel"":""فیس فعلی صنف (افغانی)""},""total"":true},
            {""key"":""paid"",""label"":""پرداخت‌شده (افغانی)"",""type"":""money"",""total"":true},
            {""key"":""balance"",""label"":""باقی‌مانده (افغانی)"",""type"":""formula"",""formula"":""{fee}-{paid}"",""total"":true},
            {""key"":""enrolled"",""label"":""تاریخ شمولیت"",""type"":""jalali-date""}],
           ""rows"":[{""name"":""احمد (نمونه)"",""class"":""صنف اول"",""paid"":8000,""enrolled"":""1403/07/15""}]}]}";
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, "custom fa school spec parses", string.Join("; ", errors));
        if (spec != null)
        {
            Eq("id", spec.Entity("students").Fields[0].Key, "custom: id auto-added");
            var plan = DatabaseCompiler.Compile(spec);
            Eq("صنف‌ها", plan.Sheets[0], "custom: dependency sheet first");
            Check(plan.Sheets.Contains("گزارش"), "custom: auto summary sheet");
            var create = Stage(plan, "db-create-students");
            // columns: id A, name B, class C, fee_current D(live), fee E(snapshot), paid F, balance G, enrolled H
            Eq("=IF(COUNT($E5)<1,\"\",IFERROR(ROUND($E5-IF(COUNT($F5)=0,0,$F5),0),\"\"))", FormulaAt(create, 0, 6), "custom: balance formula exact (blank paid = 0)");
            string feeFormula = FormulaAt(create, 0, 3);
            Check(feeFormula != null && feeFormula.Contains("INDEX('صنف‌ها'!$C$5:$C$204") &&
                  feeFormula.Contains("MATCH(IF(ISTEXT($C5),SUBSTITUTE(SUBSTITUTE(SUBSTITUTE($C5,") &&
                  feeFormula.Contains("'صنف‌ها'!$B$5:$B$204,0)"),
                "custom: current-fee helper exact", feeFormula);
            Check(FormulaAt(create, 0, 4) == null,
                "custom: snapshot fee stored, not a formula");
            var lookupValidation = StageLookup.ValidationItem(plan, spec, "students", "class");
            Eq("='صنف‌ها'!$B$5:$B$204", (string)lookupValidation["source"],
                "custom: lookup validation source exact");
            var summary = Stage(plan, "db-summary");
            Check(summary.Args.ToString().Contains("=SUM('شاگردان'!$G$5:$G$204)"),
                "custom: summary balance total exact");
        }

        // 2) English custom spec.
        string en = @"{""title"":""Library"",""language"":""en"",""capacity"":100,""entities"":[
          {""key"":""books"",""sheet"":""Books"",""title"":""Books"",""fields"":[
            {""key"":""title"",""label"":""Title"",""type"":""text""},
            {""key"":""price"",""label"":""Price (AFN)"",""type"":""money"",""total"":true},
            {""key"":""qty"",""label"":""Qty"",""type"":""number""},
            {""key"":""value"",""label"":""Value (AFN)"",""type"":""formula"",""formula"":""{price}*{qty}"",""total"":true}],
           ""rows"":[{""title"":""Sample book"",""price"":500,""qty"":3}]}]}";
        var enSpec = DatabaseSpecParser.Parse(en, out errors);
        Check(enSpec != null, "custom en spec parses", string.Join("; ", errors));
        if (enSpec != null)
        {
            var plan = DatabaseCompiler.Compile(enSpec);
            Check(plan.Sheets.Contains("Summary"), "custom en: Summary sheet");
            var create = Stage(plan, "db-create-books");
            Eq("=IF(COUNT($C5,$D5)<2,\"\",IFERROR(ROUND($C5*$D5,0),\"\"))", FormulaAt(create, 0, 4), "custom en: value formula exact");
            var check = create.Checks.OfType<JObject>().FirstOrDefault(c => (string)c["kind"] == "formula");
            Check(check != null && Convert.ToDouble(check["value"]) == 1500, "custom en: expected value 1500");
        }

        // 3) Minimal spec: one entity, no rows, no summary -> defaults fill in.
        string minimal = @"{""title"":""دیتابیس ساده"",""entities"":[
          {""key"":""items"",""sheet"":""اقلام"",""title"":""اقلام"",""fields"":[
            {""key"":""name"",""label"":""نام"",""type"":""text""}]}]}";
        var minSpec = DatabaseSpecParser.Parse(minimal, out errors);
        Check(minSpec != null, "minimal spec parses", string.Join("; ", errors));
        if (minSpec != null)
        {
            var plan = DatabaseCompiler.Compile(minSpec);
            Check(plan.Stages.Any(s => s.Id == "db-create-items"), "minimal: create stage");
            Check(plan.Stages.Any(s =>
                    s.Id.StartsWith("db-freeze-") &&
                    ((JArray)s.Args["args"]["items"])
                        .OfType<JObject>().Any(item =>
                            (string)item["sheet"] == "اقلام")),
                "minimal: freeze batch item");
        }
    }

    private static void FormulaCatalogTests()
    {
        Eq("=ROW()-4", FormulaCatalog.SequenceId(4), "catalog: sequence id");
        Eq("=IF(COUNT($D5,$E5)<2,\"\",IFERROR($D5-$E5,\"\"))",
            FormulaCatalog.GuardedArithmetic("$D5-$E5", new List<string> { "$D5", "$E5" }),
            "catalog: guarded balance");
        Eq("=SUM('شاگردان'!$F$5:$F$204)", FormulaCatalog.Sum("شاگردان", "F", 5, 204), "catalog: sum");
        Eq("=COUNTIF('حاضری'!$D$5:$D$204,\"حاضر\")",
            FormulaCatalog.CountIf("حاضری", "D", 5, 204, "حاضر"), "catalog: countif");
        Eq("=SUMIF('فروش'!$G$5:$G$204,\"پرداخت‌شده\",'فروش'!$F$5:$F$204)",
            FormulaCatalog.SumIf("فروش", "G", "F", 5, 204, "پرداخت‌شده"), "catalog: sumif");
        string lookup = FormulaCatalog.LookupValue("$C5", "اجناس", "B", "E", 5, 204);
        Check(lookup.Contains("INDEX('اجناس'!$E$5:$E$204") && lookup.Contains("MATCH(IF(ISTEXT($C5),SUBSTITUTE(SUBSTITUTE(SUBSTITUTE($C5,") && lookup.Contains("'اجناس'!$B$5:$B$204,0)"),
            "catalog: lookup INDEX/MATCH", lookup);
    }

    private static void LargeSampleTests()
    {
        // Ready-made large sample: 6 entities, capacity 500, conditional metrics.
        var entities = new JArray();
        string[] kinds = { "a", "b", "c", "d", "e", "f" };
        foreach (string kind in kinds)
        {
            var fields = new JArray(
                new JObject { ["key"] = "name", ["label"] = "نام " + kind, ["type"] = "text" },
                new JObject { ["key"] = "status", ["label"] = "حالت", ["type"] = "choice",
                    ["choices"] = new JArray("حاضر", "غایب") },
                new JObject { ["key"] = "amount", ["label"] = "مبلغ (افغانی)", ["type"] = "money", ["total"] = true },
                new JObject { ["key"] = "paid", ["label"] = "پرداخت (افغانی)", ["type"] = "money", ["total"] = true },
                new JObject { ["key"] = "balance", ["label"] = "باقی (افغانی)", ["type"] = "formula",
                    ["formula"] = "{amount}-{paid}", ["total"] = true });
            var rows = new JArray();
            for (int i = 0; i < 10; i++)
                rows.Add(new JObject { ["name"] = "نمونه " + i, ["status"] = i % 2 == 0 ? "حاضر" : "غایب",
                    ["amount"] = 1000 + i * 100, ["paid"] = 500 + i * 50 });
            entities.Add(new JObject { ["key"] = "e" + kind, ["sheet"] = "شیت " + kind,
                ["title"] = "جدول " + kind, ["fields"] = fields, ["rows"] = rows });
        }
        var root = new JObject
        {
            ["title"] = "دیتابیس بزرگ نمونه", ["language"] = "fa", ["capacity"] = 500,
            ["entities"] = entities,
            ["summary"] = new JObject { ["metrics"] = new JArray(
                new JObject { ["label"] = "حاضرها", ["entity"] = "ea", ["field"] = "status",
                    ["criteria"] = "حاضر", ["aggregate"] = "countif" },
                new JObject { ["label"] = "مبلغ حاضرها", ["entity"] = "ea", ["field"] = "status",
                    ["criteria"] = "حاضر", ["sumField"] = "amount", ["aggregate"] = "sumif" }) }
        };
        var errors = new List<string>();
        var spec = DatabaseSpecParser.Parse(root, errors);
        Check(spec != null, "large sample parses", string.Join("; ", errors));
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        Check(plan.Stages.Count <= DatabaseCompiler.MaxCompiledStages, "large sample within compiled stage bound", plan.Stages.Count + " stages");
        Check(plan.Stages.All(s => s.Checks.Count >= 1), "large sample: all stages verified");
        var summary = Stage(plan, "db-summary");
        string summaryJson = summary.Args.ToString();
        // حاضر count carries the <>غایب exclusion (absent rows leave
        // totals), so it compiles to COUNTIFS, not bare COUNTIF.
        Check((summaryJson.Contains("COUNTIF(") ||
               summaryJson.Contains("COUNTIFS(")) &&
              summaryJson.Contains("SUMIFS("),
            "large sample: conditional metrics compiled",
            summaryJson.Substring(0, Math.Min(300, summaryJson.Length)));
        // Totals reconcile on sample data: sum(balance) == sum(amount)-sum(paid).
        var entity = spec.Entity("ea");
        double amount = entity.Rows.Sum(r => Convert.ToDouble(r["amount"]));
        double paid = entity.Rows.Sum(r => Convert.ToDouble(r["paid"]));
        double balance = 0;
        foreach (var row in entity.Rows)
        {
            double value;
            Check(DatabaseCompiler.TryEvaluateFormula(spec, entity, entity.Field("balance"), row, out value),
                "large sample: balance evaluates");
            balance += value;
        }
        Eq(amount - paid, balance, "large sample: totals reconcile");
    }

    private static void ProviderProtocolTests()
    {
        // Mode parsing + endpoints (request shape per compatibility mode).
        Eq(CustomApiMode.OpenAi, ProviderProtocol.ParseMode("OpenAI"), "provider: mode openai");
        Eq(CustomApiMode.Anthropic, ProviderProtocol.ParseMode("anthropic"), "provider: mode anthropic");
        Eq(CustomApiMode.Gemini, ProviderProtocol.ParseMode("Gemini"), "provider: mode gemini");
        Eq("https://api.example.com/v1/chat/completions",
            ProviderProtocol.ChatEndpoint(CustomApiMode.OpenAi, "https://api.example.com/v1", "m", true),
            "provider: openai endpoint");
        Eq("https://api.example.com/v1/messages",
            ProviderProtocol.ChatEndpoint(CustomApiMode.Anthropic, "https://api.example.com/v1", "m", true),
            "provider: anthropic endpoint");
        Eq("https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:streamGenerateContent?alt=sse",
            ProviderProtocol.ChatEndpoint(CustomApiMode.Gemini,
                "https://generativelanguage.googleapis.com/v1beta", "models/gemini-2.5-flash", true),
            "provider: gemini stream endpoint");
        Eq("https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent",
            ProviderProtocol.ChatEndpoint(CustomApiMode.Gemini,
                "https://generativelanguage.googleapis.com/v1beta", "gemini-2.5-flash", false),
            "provider: gemini endpoint");

        // Mocked Gemini response: text + function call (build_database spec).
        var gemini = JObject.Parse(@"{""candidates"":[{""content"":{""role"":""model"",""parts"":[
            {""text"":""ساختن دیتابیس""},
            {""functionCall"":{""name"":""omnix_tool"",""args"":{""tool"":""build_database"",""args"":{""template"":""school""}}}}]}}]}");
        Eq("ساختن دیتابیس", ProviderProtocol.ParseGeminiText(gemini), "provider: gemini text parse");
        var calls = ProviderProtocol.ParseGeminiFunctionCalls(gemini);
        Check(calls.Count == 1 && calls[0].Key == "omnix_tool" && calls[0].Value.Contains("build_database"),
            "provider: gemini function call parse");
        // Mocked Gemini streaming chunk.
        var chunk = JObject.Parse(@"{""candidates"":[{""content"":{""parts"":[{""text"":""سلام ""}]}}]}");
        Eq("سلام ", ProviderProtocol.ParseGeminiText(chunk), "provider: gemini stream chunk parse");
        // Gemini tool declaration: whitelist enum, no additionalProperties.
        var declaration = ProviderProtocol.BuildGeminiToolDeclaration(new[] { "build_database", "create_data_table" });
        string declarationJson = declaration.ToString();
        Check(declarationJson.Contains("build_database") && !declarationJson.Contains("additionalProperties"),
            "provider: gemini tool declaration shape");
        // Mocked catalogs.
        var geminiModels = JObject.Parse(@"{""models"":[
            {""name"":""models/gemini-2.5-flash"",""supportedGenerationMethods"":[""generateContent""]},
            {""name"":""models/text-embedding-004"",""supportedGenerationMethods"":[""embedContent""]}]}");
        var parsed = ProviderProtocol.ParseGeminiModels(geminiModels);
        Check(parsed.Count == 1 && parsed[0] == "gemini-2.5-flash", "provider: gemini models filtered");
        var dataModels = JObject.Parse(@"{""data"":[{""id"":""meta/llama-3.3-70b-instruct""},{""id"":""@cf/meta/llama-3.1-8b""}]}");
        Eq(2, ProviderProtocol.ParseDataModels(dataModels).Count, "provider: openai/anthropic models parse");
        // Short errors, no provider body.
        Check(ProviderProtocol.ShortError(401, true).Contains("کلید"), "provider: short fa auth error");
        Check(ProviderProtocol.ShortError(429, false).Contains("Rate limit"), "provider: short en rate error");
    }

    private static void ProviderPresetTests()
    {
        // Catalog integrity: every compatible preset is a dated, HTTPS, free-first claim.
        var presets = ProviderPresets.Compatible;
        Check(presets.Length == 7, "preset: 7 compatible presets");
        Check(presets.Select(p => p.Id).Distinct().Count() == presets.Length, "preset: ids unique");
        foreach (var preset in presets)
        {
            Check(preset.BaseUrl.StartsWith("https://") && !preset.BaseUrl.EndsWith("/"),
                "preset: https base url " + preset.Id, preset.BaseUrl);
            Check(string.IsNullOrEmpty(preset.DefaultModel), "preset: no preselected model " + preset.Id);
            Check(preset.ApiKeyUrl != null && preset.ApiKeyUrl.StartsWith("https://"),
                "preset: https key url " + preset.Id);
            Check(preset.AccessVerifiedUtc == ProviderPresets.VerifiedDate,
                "preset: dated access claim " + preset.Id);
            Check(preset.AccessProfile == ProviderAccessProfile.FreeTierAvailable ||
                  preset.AccessProfile == ProviderAccessProfile.FreeModelsAvailable ||
                  preset.AccessProfile == ProviderAccessProfile.FreeCreditsAvailable,
                "preset: free access profile " + preset.Id);
            // Request shape: OpenAI-compatible chat + models endpoints derive from the base URL.
            Eq(preset.BaseUrl + "/chat/completions",
                ProviderProtocol.ChatEndpoint(CustomApiMode.OpenAi, preset.BaseUrl, preset.DefaultModel, true),
                "preset: chat endpoint " + preset.Id);
            Eq(preset.BaseUrl + "/models",
                ProviderProtocol.ModelsEndpoint(CustomApiMode.OpenAi, preset.BaseUrl),
                "preset: models endpoint " + preset.Id);
            // FreeModels only order the detected catalog; none is
            // ever preselected as the runtime model.
        }

        // New free presets: exact endpoints/defaults verified 2026-12-19.
        var kilo = ProviderPresets.Get("kilo");
        Check(kilo != null && !kilo.RequiresApiKey &&
              string.IsNullOrEmpty(kilo.DefaultModel),
            "preset: kilo is keyless, no preselected model");
        Eq("https://ai-gateway.kilo.ai/api/v1", kilo.BaseUrl, "preset: kilo base url");
        var zai = ProviderPresets.Get("zai");
        Check(string.IsNullOrEmpty(zai.DefaultModel), "preset: zai no preselected model");
        Eq("https://api.z.ai/api/paas/v4", zai.BaseUrl, "preset: zai base url");
        var cohere = ProviderPresets.Get("cohere");
        Eq("https://api.cohere.ai/compatibility/v1", cohere.BaseUrl, "preset: cohere compatibility url");
        Check(string.IsNullOrEmpty(cohere.DefaultModel), "preset: cohere no preselected model");
        var qwen = ProviderPresets.Get("qwen");
        Eq("https://dashscope-intl.aliyuncs.com/compatible-mode/v1", qwen.BaseUrl,
            "preset: qwen singapore compatible url");
        Check(qwen.AccessNotes.Contains("Free Quota Only"), "preset: qwen warns about auto-billing");
        Check(kilo.AccessNotes.Contains("confidential"), "preset: kilo warns about prompt logging");
        Check(ProviderPresets.Get("nvidia").AccessNotes.Contains("Afghanistan"),
            "preset: nvidia notes afghanistan verification exclusion");
        Check(ProviderPresets.Get("does-not-exist") == null, "preset: unknown id is null");

        // Mocked live catalogs: free models surface first, stale free ids are not invented.
        var kiloCatalog = JObject.Parse(@"{""data"":[{""id"":""anthropic/claude-sonnet""},
            {""id"":""kilo-auto/free""},{""id"":""openai/gpt-5""}]}");
        var ordered = ProviderPresets.OrderModels(kilo, ProviderProtocol.ParseDataModels(kiloCatalog));
        Check(ordered.Count == 3 && ordered[0] == "kilo-auto/free",
            "preset: kilo free router ordered first", string.Join(",", ordered));
        var zaiCatalog = new List<string> { "glm-5.3", "glm-4.5-flash", "glm-4.7-flash" };
        var zaiOrdered = ProviderPresets.OrderModels(zai, zaiCatalog);
        Check(zaiOrdered[0] == "glm-4.7-flash" && zaiOrdered[1] == "glm-4.5-flash" &&
              zaiOrdered[2] == "glm-5.3" && zaiOrdered.Count == 3,
            "preset: zai free flash ordered before paid", string.Join(",", zaiOrdered));
        var stale = ProviderPresets.OrderModels(zai, new List<string> { "glm-5.3" });
        Check(stale.Count == 1 && stale[0] == "glm-5.3",
            "preset: missing free ids are not invented");
        Check(ProviderPresets.OrderModels(null, zaiCatalog).Count == 3,
            "preset: null preset keeps catalog order");

        // 429 behavior: retry only a short provider Retry-After, never a daily quota.
        Eq(5000, ProviderProtocol.RateLimitRetryDelayMs(
            "Provider=Groq; HTTP=429; category=rate_limit_or_quota; retry_after_seconds=5; provider_response_body=REDACTED"),
            "preset: 429 short retry-after honored");
        Eq(0, ProviderProtocol.RateLimitRetryDelayMs(
            "Provider=OpenRouter; HTTP=429; category=rate_limit_or_quota; provider_response_body=REDACTED"),
            "preset: 429 without retry-after fails fast");
        Eq(0, ProviderProtocol.RateLimitRetryDelayMs(
            "Provider=Groq; HTTP=429; category=rate_limit_or_quota; retry_after_seconds=3600"),
            "preset: 429 daily quota not retried");
        Eq(0, ProviderProtocol.RateLimitRetryDelayMs(
            "Provider=Mistral; HTTP=402; category=payment_required; retry_after_seconds=5"),
            "preset: 402 never retried as rate limit");
        Check(ProviderProtocol.ShortError(402, false).Contains("credit"),
            "preset: short en payment error");
        Check(ProviderProtocol.ShortError(402, true).Contains("اعتبار"),
            "preset: short fa payment error");
    }

    private static void ExpectError(string json, string fragment, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec == null && errors.Any(e => e.Contains(fragment)), name,
            string.Join("; ", errors));
    }

    private static void ValidationErrorTests()
    {
        ExpectError(@"{""title"":""x"",""entities"":[{""key"":""a"",""sheet"":""الف"",""title"":""الف"",""fields"":[{""key"":""n"",""label"":""نام"",""type"":""blob""}]}]}",
            "unknown type", "error: unknown type with repair list");
        ExpectError(@"{""title"":""x"",""entities"":[{""key"":""a"",""sheet"":""الف"",""title"":""الف"",""fields"":[{""key"":""n"",""label"":""نام"",""type"":""text""},{""key"":""n"",""label"":""نام۲"",""type"":""text""}]}]}",
            "duplicate field key", "error: duplicate field");
        ExpectError(@"{""title"":""x"",""entities"":[{""key"":""a"",""sheet"":""الف"",""title"":""الف"",""fields"":[{""key"":""c"",""label"":""صنف"",""type"":""lookup"",""lookup"":{""entity"":""nope"",""field"":""name""}}]}]}",
            "does not exist", "error: bad lookup target");
        ExpectError(@"{""title"":""x"",""entities"":[{""key"":""a"",""sheet"":""الف"",""title"":""الف"",""fields"":[{""key"":""fee"",""label"":""فیس"",""type"":""money""},{""key"":""b"",""label"":""باقی"",""type"":""formula"",""formula"":""=SUM(D5:D9)""}]}]}",
            "only use {field} placeholders", "error: raw Excel formula rejected");
        ExpectError(@"{""title"":""x"",""entities"":[{""key"":""a"",""sheet"":""الف"",""title"":""الف"",""fields"":[{""key"":""b"",""label"":""باقی"",""type"":""formula"",""formula"":""{fee}-{paid}""}]}]}",
            "unknown field {fee}", "error: formula unknown placeholder");
        ExpectError(@"{""title"":""x"",""language"":""ps"",""entities"":[{""key"":""a"",""sheet"":""الف"",""title"":""الف"",""fields"":[{""key"":""n"",""label"":""نام"",""type"":""text""}]}]}",
            "language must be", "error: only fa/en languages");
        ExpectError("not json", "not valid JSON", "error: malformed JSON");
        List<string> errors;
        var bad = DatabaseTemplates.Load("hospital", new JObject(), out errors, TemplateReader);
        Check(bad == null && errors.Any(e => e.Contains("Available templates")),
            "error: unknown template lists options");
    }
    // --- Learning/memory: recipe store, anonymization, knowledge pack ---

    private static DatabaseSpec MakeSpec(string entityKey)
    {
        var spec = new DatabaseSpec { Kind = "custom", Title = "t", Language = "fa" };
        var entity = new DbEntity { Key = entityKey, Sheet = "s", Title = "s" };
        entity.Fields.Add(new DbField { Key = "id", Label = "id", Type = "id" });
        entity.Fields.Add(new DbField { Key = "name", Label = "name", Type = "text" });
        spec.Entities.Add(entity);
        return spec;
    }

    private static void LearningTests()
    {
        string dir = Path.Combine(Path.GetTempPath(), "omnix-learning-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // Structural hash: stable, shape-only, matches the Python canonical form.
            Eq("f8469bd9311043708c0b57139733e865877ca6e71ffd01b347057f666c97e210",
                RecipeMemory.StructuralHash(MakeSpec("items")), "learning: structural hash vector");
            Eq(RecipeMemory.StructuralHash(MakeSpec("items")),
                RecipeMemory.StructuralHash(MakeSpec("items")), "learning: structural hash stable");
            Check(RecipeMemory.StructuralHash(MakeSpec("items")) !=
                  RecipeMemory.StructuralHash(MakeSpec("things")), "learning: hash differs by shape");

            // Default path lives under the user profile, outside program files.
            Check(RecipeStore.DefaultPath.EndsWith("recipes.json") &&
                  RecipeStore.DefaultPath.Contains("OMNIX"), "learning: default path in AppData",
                RecipeStore.DefaultPath);

            // Record + dedupe + counts + persistence round-trip.
            string path = Path.Combine(dir, "recipes.json");
            var store = new RecipeStore(path);
            Check(store.Load() && store.Recipes.Count == 0, "learning: missing file loads empty");
            var first = store.Record(MakeSpec("items"), null, verified: false, corrections: 2,
                stageCount: 7, appVersion: "1.0.0", utcStamp: "2026-12-19T00:00:00Z");
            var again = store.Record(MakeSpec("items"), null, verified: true, corrections: 0,
                stageCount: 7, appVersion: "1.0.0", utcStamp: "2026-12-19T01:00:00Z");
            Eq(1, store.Recipes.Count, "learning: dedupe by structural hash");
            Check(again != null && ReferenceEquals(first, again) && again.SuccessCount == 1 && again.FailureCount == 1 &&
                  again.Verified && again.StageCount == 7, "learning: counts accumulate on dedupe");
            var reopened = new RecipeStore(path);
            Check(reopened.Load() && reopened.Recipes.Count == 1 &&
                  again != null && reopened.Recipes[0].Hash == again.Hash && reopened.Recipes[0].SuccessCount == 1,
                "learning: recipes persist to disk and reload");

            // Corrupt file must not crash the host app.
            File.WriteAllText(path, "{not json");
            var corrupt = new RecipeStore(path);
            Check(!corrupt.Load() && corrupt.Recipes.Count == 0 && corrupt.LastError != null,
                "learning: corrupt memory loads empty with error note");

            // Bound: 505 distinct shapes keep at most 500, newest survive.
            var bounded = new RecipeStore(Path.Combine(dir, "bounded.json"));
            var baseTime = new DateTime(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < 505; i++)
                bounded.Record(MakeSpec("e" + i), null, verified: true, corrections: 0,
                    utcStamp: baseTime.AddMinutes(i).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"));
            Eq(RecipeStore.MaxRecipes, bounded.Recipes.Count, "learning: store bounded at 500");
            Check(bounded.FindByHash(RecipeMemory.StructuralHash(MakeSpec("e504"))) != null,
                "learning: newest recipe kept when trimming");
            Check(bounded.FindByHash(RecipeMemory.StructuralHash(MakeSpec("e0"))) == null,
                "learning: oldest least-proven recipe evicted");

            // Anonymization: distinctive Persian names/values must never appear
            // in the export or the prefilled issue URL; keys/types must.
            string secretJson = @"{""title"":""دیتابیس محرمانه زرغونه"",""language"":""fa"",""entities"":[
              {""key"":""students"",""sheet"":""فهرست محرمانه"",""title"":""عنوان محرمانه زرغونه"",""fields"":[
                {""key"":""name"",""label"":""تخلص محرمانه"",""type"":""text"",""required"":true},
                {""key"":""status"",""label"":""وضعیت محرمانه"",""type"":""choice"",""choices"":[""گزینه محرمانه الف"",""گزینه محرمانه ب""]},
                {""key"":""fee"",""label"":""فیس محرمانه"",""type"":""money""}],
               ""rows"":[{""name"":""زرغونه احمدی"",""status"":""گزینه محرمانه الف"",""fee"":987654}]}]}";
            List<string> errors;
            var secretSpec = DatabaseSpecParser.Parse(secretJson, out errors);
            Check(secretSpec != null, "learning: secret spec parses", string.Join("; ", errors));
            if (secretSpec != null)
            {
                var recipe = RecipeMemory.FromSpec(secretSpec, null, true, 1, 9, "1.0.0",
                    "2026-12-19T00:00:00Z");
                string export = RecipeMemory.ExportAnonymized(recipe);
                string issueUrl = RecipeMemory.GitHubIssueUrl("ali-shortcuts/omnix", recipe);
                string decoded = Uri.UnescapeDataString(issueUrl);
                foreach (string secret in new[] { "محرمانه", "زرغونه", "احمدی", "987654", "فهرست", "گزینه" })
                    Check(!export.Contains(secret) && !decoded.Contains(secret),
                        "learning: export/issue contain no '" + secret + "'");
                Check(export.Contains("\"students\"") && export.Contains("\"fee\"") &&
                      export.Contains("\"money\""), "learning: export keeps keys and types");
                Check(issueUrl.StartsWith("https://github.com/ali-shortcuts/omnix/issues/new?template=recipe.yml&title=") &&
                      issueUrl.Contains("&recipe=") &&
                      issueUrl.Length <= 7000 && decoded.Contains(recipe.Hash),
                    "learning: prefilled issue URL shape", issueUrl.Substring(0, 80));
                bool threw = false;
                try { RecipeMemory.GitHubIssueUrl("not a repo", recipe); }
                catch (ArgumentException) { threw = true; }
                Check(threw, "learning: issue URL rejects malformed repo");
            }

            // Knowledge pack: checksum vector (Python-computed) + bundled pack.
            var vector = new KnowledgePack { Version = "1.0.0", GeneratedUtc = "2026-12-19T00:00:00Z" };
            vector.TemplateDefaults["default.language"] = "fa";
            Eq("ec8003967e90fe1b2e6e49304e4c5630561372b1b5bc871115550d6b6d570c28",
                vector.ComputeChecksum(), "learning: pack checksum vector matches Python");

            var bundled = KnowledgePack.BundledPack();
            Eq("1.3.0", bundled.Version, "learning: bundled pack version");
            Eq(78, bundled.Recipes.Count, "learning: bundled pack has 13 template + 65 catalogue seed recipes");
            Check(DatabaseTemplates.Names.All(n => bundled.Recipes.Any(r => r.Template == n)),
                "learning: bundled seeds cover all templates");
            Check(bundled.VerifyChecksum(), "learning: bundled pack checksum verifies");
            // Same content as knowledge/knowledge-pack.json generated by Python.
            Eq("c5978a5167aa9c9802909bae4353ccecf38f62c912886a47e545fb7021380e72",
                bundled.Checksum, "learning: bundled pack matches repo knowledge-pack.json");
            Eq("300", bundled.TemplateDefaults["attendance_payroll.capacity"],
                "learning: bundled template defaults");

            // Tamper detection.
            string tampered = bundled.Serialize().Replace(
                "\"version\": \"1.3.0\"", "\"version\": \"9.9.9\"");
            var tamperedPack = KnowledgePack.Parse(tampered);
            Check(tamperedPack != null && !tamperedPack.VerifyChecksum(),
                "learning: tampered pack fails checksum");
            Check(KnowledgePack.Parse("not json") == null, "learning: malformed pack rejected");

            // Version comparison.
            Check(new KnowledgePack { Version = "1.10.0" }.IsNewerThan("1.9.9"),
                "learning: 1.10.0 newer than 1.9.9");
            Check(!new KnowledgePack { Version = "1.0.0" }.IsNewerThan("1.0.0"),
                "learning: equal version is not newer");
            Check(new KnowledgePack { Version = "2.0" }.IsNewerThan("1.9.9"),
                "learning: 2.0 newer than 1.9.9");

            // Merge: union by hash, counts max (idempotent), newer remote defaults win,
            // inputs unmutated, checksum re-stamped.
            var remote = bundled.Clone();
            remote.Version = "1.4.0";
            remote.GeneratedUtc = "2026-12-20T00:00:00Z";
            remote.TemplateDefaults["default.capacity"] = "250";
            remote.Recipes.First(r => r.Template == "school").SuccessCount = 3;
            remote.Recipes.Add(RecipeMemory.FromSpec(MakeSpec("items"), null, true, 0, 5,
                "1.3.0", "2026-12-20T00:00:00Z"));
            remote.StampChecksum();
            var merged = KnowledgePack.Merge(bundled, remote);
            Eq("1.4.0", merged.Version, "learning: merge takes newer version");
            Eq(79, merged.Recipes.Count, "learning: merge unions recipes by hash");
            Eq(3, merged.Recipes.First(r => r.Template == "school").SuccessCount,
                "learning: merge takes max counts (cumulative snapshot, no double-count)");
            Eq("250", merged.TemplateDefaults["default.capacity"],
                "learning: newer remote default wins");
            Check(merged.VerifyChecksum(), "learning: merged pack checksum verifies");
            Eq("1.3.0", bundled.Version, "learning: merge does not mutate local input");
            Eq(1, bundled.Recipes.First(r => r.Template == "school").SuccessCount,
                "learning: merge does not mutate local recipes");

            // Older remote: never downgrade, its defaults do not win.
            var older = bundled.Clone();
            older.Version = "0.9.0";
            older.TemplateDefaults["default.capacity"] = "999";
            older.StampChecksum();
            var notDowngraded = KnowledgePack.Merge(bundled, older);
            Eq("1.3.0", notDowngraded.Version, "learning: merge never downgrades version");
            Eq("200", notDowngraded.TemplateDefaults["default.capacity"],
                "learning: older remote default does not win");

            // TryUpdate with mocked fetcher: success / offline / checksum / up-to-date.
            KnowledgePack updated;
            string error;
            Check(KnowledgePack.TryUpdate("https://example.invalid/pack.json", bundled,
                    url => remote.Serialize(), out updated, out error) &&
                  updated.Version == "1.4.0" && error == null,
                "learning: mocked fetch updates pack", error);
            Check(!KnowledgePack.TryUpdate("https://example.invalid/pack.json", bundled,
                    url => { throw new InvalidOperationException("no network"); },
                    out updated, out error) &&
                  ReferenceEquals(updated, bundled) && error != null && error.Contains("offline"),
                "learning: offline fetch keeps current pack", error);
            Check(!KnowledgePack.TryUpdate("https://example.invalid/pack.json", bundled,
                    url => tampered, out updated, out error) &&
                  ReferenceEquals(updated, bundled) && error != null && error.Contains("checksum"),
                "learning: checksum mismatch keeps current pack", error);
            Check(!KnowledgePack.TryUpdate("https://example.invalid/pack.json", bundled,
                    url => bundled.Serialize(), out updated, out error) && error == null,
                "learning: same version is up-to-date, not an error", error);
            Check(!KnowledgePack.TryUpdate("http://example.invalid/pack.json", bundled,
                    url => remote.Serialize(), out updated, out error) && error != null,
                "learning: non-https pack URL rejected", error);

            // LearningService (About-page wiring): fetch persists, never
            // downgrades, share/export are opt-in artifacts, no silent upload.
            string packPath = Path.Combine(dir, "knowledge-pack.json");
            string recipesPath = Path.Combine(dir, "svc-recipes.json");
            var svcStore = new RecipeStore(recipesPath);
            svcStore.Load();
            svcStore.Record(MakeSpec("items"), null, true, 0, 5, "1.0.0");
            var service = new LearningService(packPath, recipesPath);
            Eq("1.3.0", service.LoadCurrentPack().Version,
                "learning: service falls back to bundled pack");
            Eq(1, service.RecipeCount, "learning: service counts local recipes");
            string svcVersion;
            Eq(KnowledgeUpdateStatus.Updated,
                service.UpdatePack(url => remote.Serialize(), out svcVersion),
                "learning: service update applies newer pack");
            Eq("1.4", svcVersion, "learning: service reports two-number display version");
            Eq("1.4.0", new LearningService(packPath, recipesPath).LoadCurrentPack().Version,
                "learning: fetched pack persists across restarts");
            Eq(KnowledgeUpdateStatus.UpToDate,
                service.UpdatePack(url => bundled.Serialize(), out svcVersion),
                "learning: service never downgrades to older pack");
            Eq("1.4.0", service.LoadCurrentPack().Version,
                "learning: persisted pack unchanged after older fetch");
            Eq(KnowledgeUpdateStatus.Offline,
                service.UpdatePack(url => { throw new InvalidOperationException("no network"); },
                    out svcVersion),
                "learning: service offline keeps current pack");
            Eq(KnowledgeUpdateStatus.Rejected,
                service.UpdatePack(url => tampered, out svcVersion),
                "learning: service rejects tampered pack");
            File.WriteAllText(packPath, tampered);
            Eq("1.3.0", service.LoadCurrentPack().Version,
                "learning: tampered saved pack falls back to bundled");
            string shareUrl = service.ShareLatestRecipeUrl();
            Check(shareUrl != null && shareUrl.StartsWith(
                    "https://github.com/ali-shortcuts/omnix/issues/new?"),
                "learning: share builds prefilled issue URL only");
            Check(service.ExportRecipesJson().Contains("\"omnix-recipes/1\""),
                "learning: export is anonymized recipes JSON");
            var emptyService = new LearningService(packPath, Path.Combine(dir, "none.json"));
            Check(emptyService.ShareLatestRecipeUrl() == null && emptyService.RecipeCount == 0,
                "learning: empty memory shares nothing");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static void DiagnosticsTests()
    {
        // Redaction: keys, bearer, assignments, user paths, URL queries, long tokens.
        string dirty = "Authorization: Bear" + "er abcdef1234567890 " +
            "api" + "_key=sk" + "-proj-1234567890abcdef " +
            "\"api" + "_key\": \"secretvalue123\" " +
            "pass" + "word=hunter2 " +
            "C:" + "\\Users\\ali\\Documents\\file.xlsx " +
            "https://api.example.com/v1?api" + "_key=zzz123456789 " +
            "tok" + "en " + new string('A', 48);
        string clean = LogRedactor.Redact(dirty);
        Check(!clean.Contains("abcdef1234567890"), "redact: bearer removed");
        Check(!clean.Contains("sk-proj"), "redact: sk key removed");
        Check(!clean.Contains("secretvalue123"), "redact: api_key removed");
        Check(!clean.Contains("hunter2"), "redact: password removed");
        Check(!clean.Contains("\\ali\\"), "redact: user name removed");
        Check(!clean.Contains("zzz123456789"), "redact: url query removed");
        Check(!clean.Contains(new string('A', 48)), "redact: long token removed");
        Check(LogRedactor.Redact("normal log line 123") == "normal log line 123", "redact: plain text untouched");
        Check(LogRedactor.Redact(null) == "", "redact: null safe");

        // Structured error: fields present, secrets gone, caps applied.
        string line = LogRedactor.StructuredError("Excel", "16.0", "build_database",
            "System.Exception", -2146827284, "failed with sk-" + "1234567890abcdef", new string('x', 5000));
        var obj = JObject.Parse(line);
        Check((string)obj["host"] == "Excel" && (string)obj["operation"] == "build_database", "structured error fields");
        Check(!line.Contains("sk-1234"), "structured error redacted");
        Check(((string)obj["stack"]).Length <= 3001, "structured error stack capped");

        // Rotation policy.
        Check(!LogRedactor.ShouldRotate(LogRedactor.MaxLogBytes), "rotation: at cap keeps");
        Check(LogRedactor.ShouldRotate(LogRedactor.MaxLogBytes + 1), "rotation: over cap rotates");
        Check(LogRedactor.BackupName("a.log", 3) == "a.log.3", "rotation: backup name");

        // Environment naming + system card + self-check hints.
        var env = new EnvironmentInfo
        {
            CurrentHost = "Excel", OfficeVersionRaw = "16.0.17928.20114", OfficePlatform = "x64",
            WindowsBuild = 22631, DotNet48OrLater = true, VstoRuntimePresent = true
        };
        Check(env.OfficeMajor == 16 && env.Bitness == "64-bit" && env.WindowsName == "Windows 11", "env: naming");
        Check(env.IsReady && env.SystemCard(false).Contains("Ready"), "env: ready card en");
        Check(env.SystemCard(true).Contains("آماده"), "env: ready card fa");
        env.AddinLoadBehavior["Excel"] = 2;
        Check(!env.IsReady && env.SelfCheckHints(false).Count == 1, "env: disabled add-in hint");
        Check(env.SelfCheckHints(true)[0].Contains("غیرفعال"), "env: hint fa");
        var old = new EnvironmentInfo { OfficeVersionRaw = "15.0", WindowsBuild = 19045 };
        Check(old.OfficeName == "Office 2013" && old.WindowsName == "Windows 10", "env: 2013/win10");
        Check(old.SelfCheckHints(false).Count == 2, "env: missing runtime hints");

        // Compatibility matrix + formula version safety incl. edge cases.
        Check(OfficeCompatibility.FunctionAvailable("SUMIFS", 15), "compat: SUMIFS in 2013");
        Check(!OfficeCompatibility.FunctionAvailable("XLOOKUP", 15), "compat: XLOOKUP not in 2013");
        Check(OfficeCompatibility.FallbackFor("XLOOKUP") == "INDEX+MATCH", "compat: xlookup fallback");
        Check(!OfficeCompatibility.FunctionAvailable("NOPE", 16), "compat: unknown fails closed");
        Check(FormulaCatalog.IsCompatibleWith("=IFERROR(INDEX(A:A,MATCH(B1,C:C,0)),\"\")", 15), "formula compat: lookup ok 2013");
        Check(!FormulaCatalog.IsCompatibleWith("=XLOOKUP(A1,B:B,C:C)", 15), "formula compat: xlookup rejected 2013");
        Check(FormulaCatalog.FunctionsUsed("=SUM(A1:A5)+AVERAGE(B1:B5)").Count == 2, "formula functions extracted");
        Check(FormulaCatalog.FunctionsUsed("").Count == 0, "formula functions empty");
        // Every template formula must be 2013-compatible (locale-safe canonical form).
        foreach (string name in DatabaseTemplates.Names)
        {
            var errors = new List<string>();
            var spec = DatabaseTemplates.Load(name, new JObject(), out errors);
            var plan = DatabaseCompiler.Compile(spec);
            bool allOk = true;
            foreach (var stage in plan.Stages)
            {
                string args = stage.Args.ToString(Newtonsoft.Json.Formatting.None);
                foreach (System.Text.RegularExpressions.Match m in
                    System.Text.RegularExpressions.Regex.Matches(args, "=([A-Z][A-Z0-9]*(\\([^=]*?\\))?)"))
                    if (!FormulaCatalog.IsCompatibleWith(m.Value, FormulaCatalog.MinOfficeMajor)) allOk = false;
                if (args.Contains("XLOOKUP") || args.Contains("TEXTJOIN")) allOk = false;
            }
            Check(allOk, "template formulas 2013-safe: " + name);
        }
    }

    private static void BidiTests()
    {
        string fa = "مدل GPT-4o در Excel نسخه 16.0 آماده است";
        string isolated = BidiText.IsolateLtr(fa);
        Check(isolated.Contains("\u2066GPT-4o\u2069"), "bidi: model name isolated in fa");
        Check(isolated.Contains("\u2066Excel\u2069"), "bidi: host name isolated in fa");
        Check(isolated.Contains("\u206616.0\u2069"), "bidi: version number isolated in fa");
        Check(BidiText.IsolateLtr(isolated) == isolated, "bidi: idempotent");
        Check(BidiText.IsolateLtr("") == "" && BidiText.IsolateLtr(null) == "", "bidi: empty safe");
        string en = "Sheet شاگردان is ready";
        Check(BidiText.IsolateRtl(en).Contains("\u2067شاگردان\u2069"), "bidi: persian isolated in en");
        Check(BidiText.ForUi(fa, true) == isolated, "bidi: ForUi fa");
        Check(BidiText.ForUi(en, false).Contains("\u2067"), "bidi: ForUi en");
    }

    // Round 2 competitor patterns: citations, formula explanations,
    // preview-diff, quick-action chips. All pure logic, fa + en.
    private static void PatternsTests()
    {
        // --- citation formatting ---
        Eq("«شاگردان» A4:H20", CellCitation.FormatSheetRange("شاگردان", "A4:H20", true),
            "citation: fa format exact");
        Eq("\"Students\" A4:H20", CellCitation.FormatSheetRange("Students", "A4:H20", false),
            "citation: en format exact");
        Eq("«گزارش»", CellCitation.FormatSheetRange("گزارش", null, true),
            "citation: sheet-only format");

        // --- citations + explanations + diff from a compiled fa plan ---
        string json = @"{""title"":""دیتابیس مکتب نور"",""language"":""fa"",""entities"":[
          {""key"":""classes"",""sheet"":""صنف‌ها"",""title"":""فهرست صنف‌ها"",""fields"":[
            {""key"":""name"",""label"":""نام صنف"",""type"":""text"",""required"":true},
            {""key"":""fee"",""label"":""فیس (افغانی)"",""type"":""money""}],
           ""rows"":[{""name"":""صنف اول"",""fee"":12000},{""name"":""صنف دوم"",""fee"":14000}]},
          {""key"":""students"",""sheet"":""شاگردان"",""title"":""فهرست شاگردان"",""fields"":[
            {""key"":""name"",""label"":""نام"",""type"":""text"",""required"":true},
            {""key"":""class"",""label"":""صنف"",""type"":""lookup"",""lookup"":{""entity"":""classes"",""field"":""name""}},
            {""key"":""fee"",""label"":""فیس ثابت (افغانی)"",""type"":""money"",""snapshotFrom"":{""entity"":""classes"",""matchField"":""name"",""valueField"":""fee"",""currentLabel"":""فیس فعلی صنف (افغانی)""},""total"":true},
            {""key"":""paid"",""label"":""پرداخت‌شده (افغانی)"",""type"":""money"",""total"":true},
            {""key"":""balance"",""label"":""باقی‌مانده (افغانی)"",""type"":""formula"",""formula"":""{fee}-{paid}"",""total"":true},
            {""key"":""enrolled"",""label"":""تاریخ شمولیت"",""type"":""jalali-date""}],
           ""rows"":[{""name"":""احمد (نمونه)"",""class"":""صنف اول"",""paid"":8000,""enrolled"":""1403/07/15""}]}]}";
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, "patterns: fa spec parses", string.Join("; ", errors));
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        var citations = DatabaseCitations.Build(spec, plan);

        var studentsTable = citations.FirstOrDefault(c =>
            c.Kind == CitationKind.Table && c.Sheet == "شاگردان");
        Eq("A4:H5", studentsTable != null ? studentsTable.Address : null,
            "citation: students table range exact");
        Eq("«شاگردان» A4:H5", studentsTable != null ? studentsTable.Format(true) : null,
            "citation: students table fa text");
        var ready = citations.FirstOrDefault(c =>
            c.Kind == CitationKind.ReadyRange && c.Sheet == "شاگردان");
        Eq("A5:H204", ready != null ? ready.Address : null, "citation: ready range to capacity");
        var balanceCol = citations.FirstOrDefault(c =>
            c.Kind == CitationKind.FormulaColumn && c.Sheet == "شاگردان" && c.Address == "G5:G204");
        Check(balanceCol != null, "citation: balance formula column G5:G204");
        Check(balanceCol != null && balanceCol.Explanation != null &&
              balanceCol.Explanation.Contains("منهای") && balanceCol.Explanation.Contains("پرداخت‌شده"),
            "explain: balance fa", balanceCol != null ? balanceCol.Explanation : null);
        var feeCol = citations.FirstOrDefault(c =>
            c.Kind == CitationKind.FormulaColumn && c.Sheet == "شاگردان" && c.Address == "D5:D204");
        Check(feeCol != null && feeCol.Explanation != null &&
              feeCol.Explanation.Contains("«صنف‌ها» C5:C204"),
            "explain: lookup cites source range", feeCol != null ? feeCol.Explanation : null);
        var summary = citations.FirstOrDefault(c => c.Kind == CitationKind.Summary);
        Eq("A4:B10", summary != null ? summary.Address : null, "citation: summary range exact");
        var metricCells = citations.Where(c => c.Kind == CitationKind.MetricValue).ToList();
        Eq(5, metricCells.Count, "citation: five metric cells");
        Eq("B9", metricCells.Count > 0 ? metricCells[metricCells.Count - 1].Address : null,
            "citation: last metric cell B9");
        Check(metricCells.Any(c => c.Explanation != null &&
              c.Explanation.Contains("مجموع «باقی‌مانده (افغانی)» در «شاگردان» G5:G204")),
            "explain: sum metric cites source range");
        Check(metricCells.Any(c => c.Explanation != null && c.Explanation.Contains("می‌شمارد")),
            "explain: count metric fa");

        string report = DatabaseCitations.ReportText(citations, true);
        Check(report.StartsWith("نشانی‌های دقیق:") && report.Contains("«شاگردان» A4:H5") &&
              report.Contains("«گزارش» B9"), "citation: fa report block");
        Eq("", DatabaseCitations.ReportText(new List<CellCitation>(), true),
            "citation: empty report is empty");

        // Partial build: only sheets already created are cited.
        int studentsCreate = plan.Stages.FindIndex(st => st.Id == "db-create-students");
        var partial = DatabaseCitations.Build(spec, plan, studentsCreate);
        Check(partial.All(c => c.Sheet == "صنف‌ها") && partial.Count > 0,
            "citation: partial build cites only created sheets");
        Eq(0, DatabaseCitations.Build(spec, plan, 0).Count,
            "citation: nothing completed, nothing cited");

        // --- preview-diff ---
        var diff = BuildPreviewDiff.Build(spec, plan);
        Eq(plan.Sheets.Count, diff.CountOf(PreviewDiffKind.NewSheet), "diff: new sheets");
        Eq(2, diff.CountOf(PreviewDiffKind.TableWritten), "diff: tables written");
        Eq(4, diff.CountOf(PreviewDiffKind.FormulaColumn), "diff: formula columns");
        Eq(1, diff.CountOf(PreviewDiffKind.DropDown), "diff: drop-downs");
        Eq(5, diff.CountOf(PreviewDiffKind.SummaryMetric), "diff: summary metrics");
        Eq(3, diff.CountOf(PreviewDiffKind.FreezePanes), "diff: freeze panes");
        Eq(1, diff.CountOf(PreviewDiffKind.Untouched), "diff: untouched guarantee");
        string diffFa = diff.ToText(true);
        Check(diffFa.StartsWith("تغییرات دقیق:") && diffFa.Contains("A4:H5") &&
              diffFa.Contains("هیچ شیت یا داده موجودی"), "diff: fa text exact ranges");
        string diffEn = diff.ToText(false);
        Check(diffEn.StartsWith("Exact changes:") && diffEn.Contains("A4:H5") &&
              diffEn.Contains("No existing sheet"), "diff: en text exact ranges");
        Check(diff.Entries.All(e => !string.IsNullOrEmpty(e.TextFa) &&
              !string.IsNullOrEmpty(e.TextEn)), "diff: every entry bilingual");
        var metricEntry = diff.Entries.FirstOrDefault(e => e.Kind == PreviewDiffKind.SummaryMetric);
        var metricCitation = metricEntry != null ? metricEntry.ToCitation(true) : null;
        Check(metricCitation != null && metricCitation.Sheet == "گزارش" &&
              metricCitation.Address == "B5", "diff: entry converts to citation");
        string preview = DatabaseCompiler.PreviewText(spec, plan);
        Check(preview.Contains("تغییرات دقیق:") && preview.Contains("A4:H5"),
            "diff: confirmation preview includes exact changes");

        // --- formula explainer: every kind, fa + en ---
        Check(FormulaExplainer.Explain(FormulaKind.Sum, false, "Fee", "\"Students\" D5:D204")
              .Contains("Adds up \"Fee\""), "explain: sum en");
        Check(FormulaExplainer.Explain(FormulaKind.Average, true, "نمره", "«شاگردان» E5:E204")
              .Contains("میانگین «نمره»"), "explain: average fa");
        Check(FormulaExplainer.Explain(FormulaKind.Count, false, null, "\"Students\" B5:B204")
              .Contains("Counts the rows"), "explain: count en");
        Check(FormulaExplainer.Explain(FormulaKind.CountIf, true, "حاضری", "«حاضری» D5:D204", "حاضر")
              .Contains("«حاضر»"), "explain: countif fa criteria");
        Check(FormulaExplainer.Explain(FormulaKind.SumIf, false, "Status", "\"Sales\" C5:C204",
              "پرداخت‌شده", "Amount").Contains("only for rows where \"Status\""),
            "explain: sumif en");
        Check(FormulaExplainer.Explain(FormulaKind.Lookup, false, "Fee", "\"Classes\" C5:C204")
              .Contains("Looks up \"Fee\""), "explain: lookup en");
        Check(FormulaExplainer.Explain(FormulaKind.Product, true, "تعداد", null, null, "قیمت")
              .Contains("«تعداد» ضربدر «قیمت»"), "explain: product fa");
        Check(FormulaExplainer.Explain(FormulaKind.SequenceId, false, "ID", null)
              .Contains("Automatic row number"), "explain: sequence id en");
        Eq(null, FormulaExplainer.ForField(spec, spec.Entity("students"),
              spec.Entity("students").Field("name")), "explain: plain field has none");

        // --- en spec: product formula + countif/sumif/average metrics ---
        string en = @"{""title"":""Shop"",""language"":""en"",""capacity"":100,""entities"":[
          {""key"":""sales"",""sheet"":""Sales"",""title"":""Sales"",""fields"":[
            {""key"":""item"",""label"":""Item"",""type"":""text""},
            {""key"":""status"",""label"":""Status"",""type"":""choice"",""choices"":[""Paid"",""Unpaid""]},
            {""key"":""qty"",""label"":""Qty"",""type"":""number""},
            {""key"":""price"",""label"":""Price (AFN)"",""type"":""money""},
            {""key"":""total"",""label"":""Total (AFN)"",""type"":""formula"",""formula"":""{qty}*{price}""}],
           ""rows"":[{""item"":""Sample"",""status"":""Paid"",""qty"":2,""price"":500}]}],
          ""summary"":{""sheet"":""Summary"",""title"":""Summary"",""metrics"":[
            {""label"":""Paid sales"",""entity"":""sales"",""field"":""status"",""aggregate"":""countif"",""criteria"":""Paid""},
            {""label"":""Paid amount"",""entity"":""sales"",""field"":""status"",""sumField"":""total"",""aggregate"":""sumif"",""criteria"":""Paid""},
            {""label"":""Average price"",""entity"":""sales"",""field"":""price"",""aggregate"":""average""}]}}";
        var enSpec = DatabaseSpecParser.Parse(en, out errors);
        Check(enSpec != null, "patterns: en spec parses", string.Join("; ", errors));
        if (enSpec != null)
        {
            var enPlan = DatabaseCompiler.Compile(enSpec);
            var enCitations = DatabaseCitations.Build(enSpec, enPlan);
            var totalCol = enCitations.FirstOrDefault(c => c.Kind == CitationKind.FormulaColumn &&
                c.Address == "F5:F104");
            Check(totalCol != null && totalCol.Explanation != null &&
                  totalCol.Explanation.Contains("\"Qty\" times \"Price (AFN)\""),
                "explain: product en from spec", totalCol != null ? totalCol.Explanation : null);
            var enMetrics = enCitations.Where(c => c.Kind == CitationKind.MetricValue).ToList();
            Eq(3, enMetrics.Count, "citation: en metric cells");
            Check(enMetrics.Any(c => c.Explanation != null &&
                  c.Explanation.Contains("Counts rows where \"Status\" is \"Paid\" (\"Sales\" C5:C104)")),
                "explain: countif en from spec");
            Check(enMetrics.Any(c => c.Explanation != null &&
                  c.Explanation.Contains("Adds up \"Total (AFN)\" only for rows")),
                "explain: sumif en from spec");
            Check(enMetrics.Any(c => c.Explanation != null &&
                  c.Explanation.Contains("Averages \"Price (AFN)\" in \"Sales\" E5:E104")),
                "explain: average en from spec");
            string enReport = DatabaseCitations.ReportText(enCitations, false);
            Check(enReport.StartsWith("Exact locations:") && enReport.Contains("\"Sales\" A4:F5"),
                "citation: en report block");
            var enDiff = BuildPreviewDiff.Build(enSpec, enPlan);
            Check(enDiff.ToText(false).Contains("Drop-down \"Status\"") &&
                  enDiff.ToText(true).Contains("فهرست انتخابی"),
                "diff: en spec bilingual drop-down entry");
        }

        // --- quick-action chips ---
        Eq(QuickActionHost.Word, QuickActions.ParseHost("Word"), "chips: parse Word");
        Eq(QuickActionHost.PowerPoint, QuickActions.ParseHost("PowerPoint"), "chips: parse PowerPoint");
        Eq(QuickActionHost.Excel, QuickActions.ParseHost("Excel"), "chips: parse Excel");
        Eq(QuickActionHost.Excel, QuickActions.ParseHost(null), "chips: parse fallback Excel");

        foreach (QuickActionHost host in Enum.GetValues(typeof(QuickActionHost)))
            foreach (bool fa in new[] { true, false })
                foreach (bool sel in new[] { true, false })
                {
                    var chips = QuickActions.For(host, sel, fa);
                    string at = "chips: " + host + (fa ? " fa" : " en") + (sel ? " sel" : " nosel");
                    Check(chips.Count > 0 && chips.Count <= QuickActions.MaxChips, at + " capped");
                    Check(chips.Select(c => c.Id).Distinct().Count() == chips.Count, at + " ids unique");
                    Check(chips.All(c => !string.IsNullOrEmpty(c.Label) && c.Label.Length <= 28 &&
                          !string.IsNullOrEmpty(c.Prompt)), at + " short labels, prompts set");
                    Check(sel ? chips[0].NeedsSelection : chips.All(c => !c.NeedsSelection),
                        at + " selection ordering");
                }

        var excelFa = QuickActions.For(QuickActionHost.Excel, false, true);
        Eq("build-school-db", excelFa[0].Id, "chips: excel fa first id");
        Eq("دیتابیس مکتب بساز", excelFa[0].Label, "chips: excel fa first label");
        var excelSel = QuickActions.For(QuickActionHost.Excel, true, true);
        Eq("check-table", excelSel[0].Id, "chips: excel selection first");
        Check(excelSel.Any(c => c.Id == "explain-formula" && c.Label == "فرمول را توضیح بده"),
            "chips: explain formula fa");
        Check(excelSel.Any(c => c.Id == "build-school-db"),
            "chips: starters still offered with selection");
        Eq("rewrite-selection", QuickActions.For(QuickActionHost.Word, true, true)[0].Id,
            "chips: word selection first");
        Eq("improve-slide", QuickActions.For(QuickActionHost.PowerPoint, true, false)[0].Id,
            "chips: powerpoint selection first");
        Check(QuickActions.For(QuickActionHost.Excel, true, false)
              .Any(c => c.Label == "Explain formula"), "chips: explain formula en");
        Check(QuickActions.For(QuickActionHost.Word, false, false)
              .All(c => c.Prompt.All(ch => ch < 0x600 || ch > 0x6FF)),
            "chips: en prompts have no Persian");
    }

    private static string SkillText(string id, string version, string host,
        string triggers, string instructions)
    {
        return "---\nname: " + id + "\nid: " + id + "\ndescription: test skill\n" +
               "version: " + version + "\nhost: " + host + "\n" +
               "title_en: " + id + " en\ntitle_fa: عنوان\n" +
               "triggers: " + triggers + "\ntask_types: build-database\n" +
               "language: fa,en\npriority: 5\n---\n" +
               "## Instructions\n" + instructions + "\n" +
               "## Checks\n- first check\n- second check\n" +
               "## Examples\n- one example\n";
    }

    private static void SkillsTests()
    {
        // --- bundled packs load from embedded resources ---
        var diagnostics = new List<string>();
        var packs = SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(Program).Assembly),
            new List<KeyValuePair<string, string>>(), diagnostics);
        Eq(165, packs.Count, "skills: 165 bundled packs");
        Eq(0, diagnostics.Count, "skills: bundled packs all valid");
        foreach (string id in new[] { "excel-database", "excel-formulas",
                     "word-document", "powerpoint-deck", "afghan-business" })
        {
            var pack = packs.FirstOrDefault(p => p.Id == id);
            Check(pack != null, "skills: bundled " + id);
            if (pack == null) continue;
            Check(pack.Checks.Length >= 4, "skills: " + id + " has checks");
            Check(pack.Examples.Length >= 1, "skills: " + id + " has examples");
            Check(pack.Triggers.Any(t => t.Any(c => c >= 0x600 && c <= 0x6FF)),
                "skills: " + id + " has Persian triggers");
            Check(!string.IsNullOrWhiteSpace(pack.TitleFa),
                "skills: " + id + " has fa title");
        }
        Eq(SkillHost.Excel, packs.First(p => p.Id == "excel-database").Host,
            "skills: excel-database host");
        Eq(SkillHost.Any, packs.First(p => p.Id == "afghan-business").Host,
            "skills: afghan-business any host");

        // --- selection: host + keywords, fa and en ---
        var faDb = SkillSelector.Select(packs, SkillHost.Excel, "دیتابیس مکتب بساز");
        Check(faDb.Count >= 1 && faDb[0].Id == "excel-database",
            "skills: fa database request selects excel-database first");
        var enFormula = SkillSelector.Select(packs, SkillHost.Excel,
            "add a formula to sum the sales column");
        Check(enFormula.Any(p => p.Id == "excel-formulas"),
            "skills: en formula request selects excel-formulas");
        Check(enFormula.Count <= 2, "skills: selection capped at 2");
        var faGold = SkillSelector.Select(packs, SkillHost.Excel, "بل فروش دکان طلا");
        Check(faGold.Any(p => p.Id == "afghan-business"),
            "skills: fa gold shop selects afghan-business");
        var wordLetter = SkillSelector.Select(packs, SkillHost.Word, "یک نامه رسمی بنویس");
        Check(wordLetter.Count >= 1 && wordLetter[0].Id == "word-document",
            "skills: fa letter selects word-document");
        Check(SkillSelector.Select(packs, SkillHost.Word, "دیتابیس مکتب بساز")
              .All(p => p.Id != "excel-database"),
            "skills: excel skill never selected in Word");
        var deck = SkillSelector.Select(packs, SkillHost.PowerPoint, "make a presentation");
        Check(deck.Count >= 1 && deck[0].Id == "powerpoint-deck",
            "skills: en presentation selects powerpoint-deck");
        Eq(0, SkillSelector.Select(packs, SkillHost.Excel, "hello there").Count,
            "skills: unrelated request selects nothing");
        Check(!SkillSelector.Select(packs, SkillHost.Excel, "summarize this")
              .Any(p => p.Id == "excel-formulas"),
            "skills: ascii trigger needs word boundary (sum != summarize)");
        var byTask = SkillSelector.Select(packs, SkillHost.Excel, "do it", "build-database");
        Check(byTask.Any(p => p.Id == "excel-database"),
            "skills: task type selects without keywords");

        // --- rendering: single slice renderer (SkillGate.RenderSlice) ---
        string section = SkillGate.RenderSlice(faDb[0], "دیتابیس مکتب", true);
        Check(section.Contains("excel-database") && section.Contains("Verify"),
            "skills: slice has id and checks");
        Check(section.Contains("ساخت دیتابیس"), "skills: slice fa title when persian");
        Check(section.Length <= SkillSelector.DefaultMaxChars,
            "skills: slice within default cap", section.Length.ToString());
        string tiny = SkillGate.RenderSlice(faDb[0], "database", false, 400);
        Check(tiny.Length <= 400 && tiny.Length > 0,
            "skills: slice hard-capped at 400", tiny.Length.ToString());
        Eq("", SkillGate.RenderSlice(null, "x", true),
            "skills: null pack renders empty");

        // --- parser validation / malformed tolerance ---
        string error;
        Check(SkillPackParser.Parse("no frontmatter", "t", out error) == null
              && error != null, "skills: malformed no-frontmatter skipped");
        Check(SkillPackParser.Parse(SkillText("Bad Id!", "1.0.0", "excel", "x", "do"),
              "t", out error) == null, "skills: malformed id skipped");
        Check(SkillPackParser.Parse(SkillText("ok-id", "v1", "excel", "x", "do"),
              "t", out error) == null, "skills: malformed version skipped");
        Check(SkillPackParser.Parse(SkillText("ok-id", "1.0.0", "outlook", "x", "do"),
              "t", out error) == null, "skills: malformed host skipped");
        Check(SkillPackParser.Parse("---\nid: ok-id\nversion: 1.0.0\nhost: excel\n" +
              "triggers: x\n---\n## Instructions\ndo it\n", "t", out error) == null,
            "skills: missing Checks skipped");
        var parsed = SkillPackParser.Parse(
            SkillText("ok-id", "1.2.3", "word", "alpha, بتا", "do it"), "t", out error);
        Check(parsed != null && parsed.Version == "1.2.3"
              && parsed.Host == SkillHost.Word && parsed.Triggers.Length == 2
              && parsed.Checks.Length == 2, "skills: valid pack parses fully");
        Check(SkillPack.CompareVersions("1.10.0", "1.9.9") > 0
              && SkillPack.CompareVersions("2.0.0", "2.0.0") == 0,
            "skills: version compare numeric");

        // --- override precedence: user > bundled, higher version in-source ---
        var userOverride = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("user/excel-database.md",
                SkillText("excel-database", "0.1.0", "excel", "database",
                    "USER OVERRIDE instructions")),
            new KeyValuePair<string, string>("user/broken.md", "garbage"),
            new KeyValuePair<string, string>("user/new.md",
                SkillText("my-skill", "1.0.0", "any", "zebra", "zebra things"))
        };
        diagnostics = new List<string>();
        var merged = SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(Program).Assembly), userOverride, diagnostics);
        Eq(166, merged.Count, "skills: user pack extends set");
        Check(merged.First(p => p.Id == "excel-database")
              .Instructions.Contains("USER OVERRIDE"),
            "skills: user pack overrides bundled even at lower version");
        Check(diagnostics.Any(d => d.Contains("malformed")),
            "skills: malformed user pack logged, not fatal");
        var dupes = SkillLoader.Merge(new[]
        {
            SkillText("dup", "1.0.0", "excel", "x", "old"),
            SkillText("dup", "1.1.0", "excel", "x", "new"),
            SkillText("dup", "1.0.5", "excel", "x", "older")
        }, null);
        Check(dupes.Count == 1 && dupes[0].Instructions == "new",
            "skills: higher version wins within a source");

        // --- user folder loading from disk ---
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-skills-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "folder-skill"));
            File.WriteAllText(Path.Combine(dir, "folder-skill", "SKILL.md"),
                SkillText("folder-skill", "1.0.0", "excel", "folder", "from folder"));
            File.WriteAllText(Path.Combine(dir, "loose.md"),
                SkillText("loose-skill", "1.0.0", "word", "loose", "from file"));
            File.WriteAllText(Path.Combine(dir, "ignore.txt"), "not a skill");
            var fromDisk = SkillLoader.Merge(null, SkillLoader.UserTexts(dir));
            Eq(2, fromDisk.Count, "skills: user folder SKILL.md + loose .md load");
            Eq(0, SkillLoader.UserTexts(Path.Combine(dir, "missing")).Count,
                "skills: missing user folder is fine");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        // --- facade used by the gateway/executor ---
        Skills.UsePacksForTesting(packs);
        Check(Skills.Packs.Count == packs.Count,
            "skills: facade returns cached packs");
        Skills.UsePacksForTesting(null);
    }

    private static void VisualTests()
    {
        // --- H2 capture triggers / bounds ---
        Check(VisualLoop.Decide("build_database", true, false, 0, false, true, true).Capture,
            "visual: database complete captures");
        Eq(VisualCaptureTrigger.DatabaseComplete,
            VisualLoop.Decide("build_database", true, false, 0, false, true, true).Trigger,
            "visual: database trigger");
        Eq(VisualCaptureTrigger.Failure,
            VisualLoop.Decide("build_database", false, false, 0, false, true, true).Trigger,
            "visual: database failure captures partial state");
        Check(!VisualLoop.Decide("build_database", false, true, 0, false, true, true).Capture,
            "visual: write-not-started never captures");
        Check(!VisualLoop.Decide("create_data_table", true, false, 0, true, true, true).Capture,
            "visual: stopped never captures");
        Check(!VisualLoop.Decide("create_data_table", true, false, 0, false, false, true).Capture,
            "visual: unknown vision never captures");
        Check(!VisualLoop.Decide("create_data_table", true, false, 0, false, true, false).Capture,
            "visual: privacy gate blocks capture");
        Check(!VisualLoop.Decide("create_data_table", true, false,
                VisualLoop.MaxCapturesPerRequest, false, true, true).Capture,
            "visual: capture budget exhausted");
        Check(!VisualLoop.Decide("write_to_cell", true, false, 0, false, true, true).Capture,
            "visual: plain cell write does not capture");
        Check(VisualLoop.Decide("insert_slide", true, false, 0, false, true, true).Capture,
            "visual: insert_slide captures");
        Check(VisualLoop.Decide("rewrite_selected_text", true, false, 0, false, true, true).Capture,
            "visual: word rewrite captures page view");

        // --- final-result capture at completion (I2) ---
        Eq(VisualCaptureTrigger.FinalResult,
            VisualLoop.Decide("verify_execution_plan", true, false, 0, false, true, true).Trigger,
            "visual: passed verify captures finished result");
        Eq(VisualCaptureTrigger.Failure,
            VisualLoop.Decide("verify_execution_plan", false, false, 0, false, true, true).Trigger,
            "visual: failed verify captures state to repair");
        Check(VisualLoop.Decide("execute_office_capability", "chart.create",
                true, false, 0, false, true, true).Capture,
            "visual: chart.create captures");
        Check(VisualLoop.Decide("execute_office_capability", "table.create",
                true, false, 0, false, true, true).Capture,
            "visual: table.create captures");
        Check(!VisualLoop.Decide("execute_office_capability", "range.clear_contents",
                true, false, 0, false, true, true).Capture,
            "visual: non-layout capability does not capture");
        Check(VisualLoop.IsCaptureSizeAcceptable(1024), "visual: small png accepted");
        Check(!VisualLoop.IsCaptureSizeAcceptable(0), "visual: empty png rejected");
        Check(!VisualLoop.IsCaptureSizeAcceptable(VisualLoop.MaxCapturePngBytes + 1),
            "visual: oversized png dropped to structural");

        // --- safe repair bounds (H2) ---
        Check(VisualLoop.IsSafeVisualRepair("format_range",
                new[] { "sheet", "address", "autofitColumns" }),
            "visual: autofit repair is safe");
        Check(VisualLoop.IsSafeVisualRepair("format_range",
                new[] { "address", "wrapText", "horizontalAlignment" }),
            "visual: wrap+align repair is safe");
        Check(!VisualLoop.IsSafeVisualRepair("format_range",
                new[] { "address", "autofitColumns", "fillColor" }),
            "visual: fill makes repair unsafe");
        Check(!VisualLoop.IsSafeVisualRepair("write_to_cell", new[] { "autofitColumns" }),
            "visual: only format_range repairs");
        Check(!VisualLoop.IsSafeVisualRepair("format_range", new[] { "address" }),
            "visual: repair needs a fix key");
        Check(VisualLoop.MayRepair(0, false, false), "visual: first repair allowed");
        Check(!VisualLoop.MayRepair(VisualLoop.MaxVisualRepairsPerRequest, false, false),
            "visual: repair budget exhausted");
        Check(!VisualLoop.MayRepair(0, true, false), "visual: same fix never replayed");
        Check(!VisualLoop.MayRepair(0, false, true), "visual: stopped repair blocked");
        Eq(VisualFixKind.AutofitRows,
            VisualLoop.FixKindOf(new[] { "address", "autofitRows" }), "visual: fix kind rows");

        // --- pacing + target label (H2) ---
        Eq(0, VisualLoop.EffectivePaceMs(0, false), "visual: instant pace is instant (speed lane)");
        Eq(100, VisualLoop.EffectivePaceMs(100, false), "visual: fast pace 100ms");
        Eq(250, VisualLoop.EffectivePaceMs(250, false), "visual: normal pace kept");
        Eq(700, VisualLoop.EffectivePaceMs(0, true), "visual: teaching pace floor");

        // --- About system-card cache (Area D): no rebuild/flicker loop ---
        {
            var cache = new SystemCardCache();
            string enKey = SystemCardCache.KeyFor("en", "Excel");
            string faKey = SystemCardCache.KeyFor("fa", "Excel");
            Check(enKey != faKey, "about-cache: language is part of the key");
            Eq(enKey, SystemCardCache.KeyFor("EN", " excel "), "about-cache: key normalized");
            string[] hit;
            Check(!cache.TryGet(enKey, out hit), "about-cache: cold miss");
            int loads = 0;
            Func<System.Threading.Tasks.Task<string[]>> loader = () =>
            {
                loads++;
                return System.Threading.Tasks.Task.FromResult(new[] { "card", "hints" });
            };
            var first = cache.GetOrLoadAsync(enKey, loader).GetAwaiter().GetResult();
            var second = cache.GetOrLoadAsync(enKey, loader).GetAwaiter().GetResult();
            Eq(1, loads, "about-cache: second load served from cache");
            Check(object.ReferenceEquals(first, second), "about-cache: same cached value");
            Check(cache.TryGet(enKey, out hit) && hit[0] == "card",
                "about-cache: synchronous paint hit (no placeholder flicker)");
            Check(!cache.TryGet(faKey, out hit),
                "about-cache: language change misses (invalidates)");
            cache.GetOrLoadAsync(faKey, loader).GetAwaiter().GetResult();
            Eq(2, loads, "about-cache: new language re-detects once");
            Check(!cache.TryGet(enKey, out hit),
                "about-cache: stale language entry replaced");
            cache.Invalidate();
            Check(!cache.TryGet(faKey, out hit), "about-cache: explicit invalidate clears");
            // Failures are not cached: the next load retries.
            int attempts = 0;
            Func<System.Threading.Tasks.Task<string[]>> flaky = () =>
            {
                attempts++;
                if (attempts == 1)
                    throw new InvalidOperationException("detect failed");
                return System.Threading.Tasks.Task.FromResult(new[] { "ok", "" });
            };
            bool threw = false;
            try { cache.GetOrLoadAsync(enKey, flaky).GetAwaiter().GetResult(); }
            catch (InvalidOperationException) { threw = true; }
            Check(threw, "about-cache: load failure surfaces");
            Eq("ok", cache.GetOrLoadAsync(enKey, flaky).GetAwaiter().GetResult()[0],
                "about-cache: failure not cached, retry succeeds");
            // Concurrent same-key loads share one detection.
            var shared = new SystemCardCache();
            var gate = new System.Threading.Tasks.TaskCompletionSource<string[]>();
            int sharedLoads = 0;
            Func<System.Threading.Tasks.Task<string[]>> slow = () => { sharedLoads++; return gate.Task; };
            var pendingA = shared.GetOrLoadAsync(enKey, slow);
            var pendingB = shared.GetOrLoadAsync(enKey, slow);
            gate.SetResult(new[] { "shared", "" });
            Eq("shared", pendingA.GetAwaiter().GetResult()[0], "about-cache: shared load A");
            Eq("shared", pendingB.GetAwaiter().GetResult()[0], "about-cache: shared load B");
            Eq(1, sharedLoads, "about-cache: concurrent loads deduped");
        }

        // --- Legacy ConfirmEveryWrite migration (Area D) ---
        {
            // Old file, flag on, no mode field: Plan (confirm) kept, flag consumed.
            var legacy = new OmnixSettings { ConfirmEveryWrite = true };
            Check(OmnixSettings.ConsumeLegacyConfirmEveryWrite(legacy),
                "settings: legacy confirm flag consumed once");
            Check(!legacy.ConfirmEveryWrite && legacy.AgentMode == AgentMode.Plan,
                "settings: legacy true maps to Plan, flag cleared");
            Check(!OmnixSettings.ConsumeLegacyConfirmEveryWrite(legacy),
                "settings: migration does not re-fire");
            // Explicit Edit choice + stale flag: Edit preserved.
            var edit = new OmnixSettings { ConfirmEveryWrite = true, AgentMode = AgentMode.Edit };
            OmnixSettings.ConsumeLegacyConfirmEveryWrite(edit);
            Check(edit.AgentMode == AgentMode.Edit && !edit.ConfirmEveryWrite,
                "settings: explicit Edit preserved over stale legacy flag");
            // Legacy false was the old default: never read as Edit consent.
            var plain = new OmnixSettings { ConfirmEveryWrite = false };
            Check(!OmnixSettings.ConsumeLegacyConfirmEveryWrite(plain) &&
                  plain.AgentMode == AgentMode.Plan,
                "settings: legacy false stays Plan (no silent auto-apply)");
            Check(!OmnixSettings.ConsumeLegacyConfirmEveryWrite(null),
                "settings: null migration is a no-op");
            // Old JSON with the removed field still deserializes.
            var parsed = Newtonsoft.Json.JsonConvert.DeserializeObject<OmnixSettings>(
                "{\"ConfirmEveryWrite\":true,\"AgentMode\":2}");
            Check(parsed != null && parsed.ConfirmEveryWrite &&
                  parsed.AgentMode == AgentMode.Edit,
                "settings: old saved ConfirmEveryWrite value still loads");
        }
        Eq("Sheet1!A1:F20", VisualLoop.TargetLabel("Sheet1", "A1:F20", null),
            "visual: target label sheet range");
        Eq("Slide 3", VisualLoop.TargetLabel(null, null, "3"), "visual: target label slide");
        Eq("", VisualLoop.TargetLabel(null, null, "x"), "visual: target label empty");

        // --- verdict prompt (H2 + checklist) ---
        string enPrompt = VisualLoop.VerdictPrompt(false, VisualCaptureTrigger.FinalResult, 2);
        Check(enPrompt.Contains("chart/table") && enPrompt.Contains("at most 2") &&
              enPrompt.Contains("Never change data"), "visual: en verdict checklist bounded");
        string faPrompt = VisualLoop.VerdictPrompt(true, VisualCaptureTrigger.FinalResult, 1);
        Check(faPrompt.Contains("بررسی چشمی") && faPrompt.Contains("داده یا فرمول"),
            "visual: fa verdict prompt");

        // --- vision routing (I2) ---
        Check(VisualLoop.RouteVision(VisionOverride.Auto, "zai", "glm-4.6v-flash", false, false).SupportsVision,
            "vision: known zai vision model");
        Eq("known_model", VisualLoop.RouteVision(VisionOverride.Auto, "zai", "glm-4.6v-flash", false, false).Source,
            "vision: known model source");
        Check(!VisualLoop.RouteVision(VisionOverride.Auto, "zai", "glm-4.7-flash", false, false).SupportsVision,
            "vision: known text flash model gets no image");
        Check(VisualLoop.RouteVision(VisionOverride.Auto, "qwen", "qwen2.5-vl-72b", false, false).SupportsVision,
            "vision: qwen vl known");
        Check(VisualLoop.RouteVision(VisionOverride.Auto, "custom", "gpt-4o-mini", false, false).SupportsVision,
            "vision: custom gpt-4o known");
        Check(!VisualLoop.RouteVision(VisionOverride.Auto, "groq", "openai/gpt-oss-120b", false, false).SupportsVision,
            "vision: gpt-oss text only");
        Check(!VisualLoop.RouteVision(VisionOverride.Auto, "kilo", "some-unknown-model", false, false).SupportsVision,
            "vision: unknown model fail-safe no vision");
        Eq("unknown_no_vision",
            VisualLoop.RouteVision(VisionOverride.Auto, "kilo", "some-unknown-model", false, false).Source,
            "vision: unknown source");
        Check(VisualLoop.RouteVision(VisionOverride.Yes, "kilo", "some-unknown-model", false, false).SupportsVision,
            "vision: override yes wins over unknown");
        Check(!VisualLoop.RouteVision(VisionOverride.No, "gemini", "gemini-3.8-flash", true, false).SupportsVision,
            "vision: override no wins over provider flag");
        Check(VisualLoop.RouteVision(VisionOverride.Auto, "openrouter", "vendor/model-x", true, false).SupportsVision,
            "vision: live catalog flag wins");
        Check(!VisualLoop.RouteVision(VisionOverride.Auto, "cerebras", "gpt-oss-120b", false, true).SupportsVision,
            "vision: provider no-vision respected");
        Check(VisualLoop.RouteVision(VisionOverride.Auto, "groq", "meta-llama/llama-4-scout-17b", false, false).SupportsVision,
            "vision: groq scout known");
        Check(!VisualLoop.RouteVision(VisionOverride.Auto, "mistral", "scout", false, false).SupportsVision,
            "vision: provider-scoped pattern does not leak");
        Check(VisualLoop.KnownVisionTableDate.Length == 10, "vision: table is dated");

        // --- structural fallback scoring (I2) ---
        var clean = new VisualLoop.StructuralLayout();
        clean.Columns.Add(new VisualLoop.LayoutColumn { WidthChars = 20, LongestContentChars = 12 });
        clean.Columns.Add(new VisualLoop.LayoutColumn { WidthChars = 14, LongestContentChars = 10 });
        var cleanReport = VisualLoop.StructuralCheck(clean, false);
        Eq(100, cleanReport.Score, "structural: clean layout scores 100");
        Check(cleanReport.Summary(false).Contains(
                "Visual check was structural (model has no vision)"),
            "structural: en summary states structural");
        Check(cleanReport.Summary(true).Contains("بررسی ظاهری ساختاری بود (مدل تصویر نمی‌بیند)"),
            "structural: fa summary states structural");

        var bad = new VisualLoop.StructuralLayout();
        bad.Columns.Add(new VisualLoop.LayoutColumn { WidthChars = 8, LongestContentChars = 30 });
        bad.Columns.Add(new VisualLoop.LayoutColumn { WidthChars = 60, LongestContentChars = 5 });
        bad.Columns.Add(new VisualLoop.LayoutColumn { WidthChars = 0, LongestContentChars = 120 });
        bad.TitleChars = 60; bad.TitleMergedWidthChars = 30;
        bad.RowHeightsPt.Add(8);
        bad.HasChart = true; bad.ChartSeriesCount = 0;
        bad.SlideWidthPt = 720; bad.SlideHeightPt = 405;
        bad.Shapes.Add(new VisualLoop.LayoutShape { Left = 700, Top = 0, Width = 100, Height = 50, TextChars = 10 });
        bad.Shapes.Add(new VisualLoop.LayoutShape { Left = 0, Top = 0, Width = 200, Height = 100, TextChars = 20 });
        bad.Shapes.Add(new VisualLoop.LayoutShape { Left = 10, Top = 10, Width = 200, Height = 100, TextChars = 20 });
        bad.TableColumns.Add(new VisualLoop.LayoutColumn { WidthChars = 6, LongestContentChars = 25 });
        var badReport = VisualLoop.StructuralCheck(bad, false);
        Check(badReport.Score < 60, "structural: bad layout scores low", badReport.Score.ToString());
        Check(badReport.Issues.Any(i => i.Contains("too narrow")), "structural: narrow column flagged");
        Check(badReport.Issues.Any(i => i.Contains("table column")), "structural: narrow table column flagged");
        Check(badReport.Issues.Any(i => i.Contains("very long text")), "structural: very long text flagged");
        Check(badReport.Issues.Any(i => i.Contains("Title")), "structural: title overflow flagged");
        Check(badReport.Issues.Any(i => i.Contains("row height")), "structural: tiny row flagged");
        Check(badReport.Issues.Any(i => i.Contains("no data series")), "structural: empty chart flagged");
        Check(badReport.Issues.Any(i => i.Contains("beyond the slide")), "structural: shape out of bounds flagged");
        Check(badReport.Issues.Any(i => i.Contains("overlap")), "structural: overlapping text shapes flagged");
        var crowded = new VisualLoop.StructuralLayout { HasChart = true, ChartSeriesCount = 12 };
        Check(VisualLoop.StructuralCheck(crowded, true).Issues.Any(i => i.Contains("نمودار")),
            "structural: crowded chart flagged fa");
        var wrapped = new VisualLoop.StructuralLayout();
        wrapped.Columns.Add(new VisualLoop.LayoutColumn
            { WidthChars = 10, LongestContentChars = 40, WrapText = true });
        Eq(100, VisualLoop.StructuralCheck(wrapped, false).Score,
            "structural: wrapped narrow column is fine");
        Eq(100, VisualLoop.StructuralCheck(null, false).Score, "structural: null layout safe");
        Check(VisualLoop.StructuralPrompt(false, 2).Contains("at most 2") &&
              VisualLoop.StructuralPrompt(true, 2).Contains("ساختاری"),
            "structural: prompt bounded fa/en");
        // --- clipboard preservation decision (Area B) ---
        var emptyClip = VisualLoop.DecideClipboardCapture(true, true, 0, 0, false);
        Check(emptyClip.MayCapture &&
              emptyClip.Restore == ClipboardRestoreAction.Clear,
            "clipboard: empty clipboard captures then clears");
        var textClip = VisualLoop.DecideClipboardCapture(true, false, 3, 0, false);
        Check(textClip.MayCapture &&
              textClip.Restore == ClipboardRestoreAction.RestoreSnapshot,
            "clipboard: restorable text snapshot captures and restores");
        var imageClip = VisualLoop.DecideClipboardCapture(true, false, 1, 0, false);
        Check(imageClip.MayCapture, "clipboard: non-text restorable format captures");
        Check(!VisualLoop.DecideClipboardCapture(false, false, 0, 0, false).MayCapture,
            "clipboard: locked/unreadable clipboard skips capture");
        Eq("clipboard_locked_or_unreadable",
            VisualLoop.DecideClipboardCapture(false, true, 0, 0, false).Reason,
            "clipboard: locked reason even if reported empty");
        Check(!VisualLoop.DecideClipboardCapture(true, false, 2, 1, false).MayCapture,
            "clipboard: one unrestorable format skips capture");
        Check(!VisualLoop.DecideClipboardCapture(true, false, 0, 0, false).MayCapture,
            "clipboard: non-empty with nothing restorable skips capture");
        Check(!VisualLoop.DecideClipboardCapture(true, false, 1, 0, true).MayCapture,
            "clipboard: oversized snapshot skips capture");
        Check(VisualLoop.IsTransientClipboardFormat("Ole Private Data") &&
              !VisualLoop.IsTransientClipboardFormat("UnicodeText") &&
              !VisualLoop.IsTransientClipboardFormat("FileDrop"),
            "clipboard: transient formats classified");
        Check(VisualLoop.ShouldRetryClipboardRestore(0) &&
              VisualLoop.ShouldRetryClipboardRestore(VisualLoop.MaxClipboardRestoreAttempts - 1) &&
              !VisualLoop.ShouldRetryClipboardRestore(VisualLoop.MaxClipboardRestoreAttempts),
            "clipboard: restore retry bounded");

        // --- structural metrics deepened (Area B) ---
        Eq(6, VisualLoop.PrintAreaColumnCount("$A$1:$F$20"), "structural: print area columns");
        Eq(4, VisualLoop.PrintAreaColumnCount("'My Sheet'!$B$1:$E$9"), "structural: print area sheet-qualified");
        Eq(0, VisualLoop.PrintAreaColumnCount(""), "structural: no print area unknown");
        Eq(0, VisualLoop.PrintAreaColumnCount("garbage"), "structural: bad print area unknown");
        var printBad = new VisualLoop.StructuralLayout
            { PrintAreaColumnCount = 3, ContentColumnCount = 7 };
        Check(VisualLoop.StructuralCheck(printBad, false).Issues
                .Any(i => i.Contains("print area")),
            "structural: print area excludes columns flagged");
        Check(VisualLoop.StructuralCheck(printBad, true).Issues
                .Any(i => i.Contains("چاپ")),
            "structural: print area flagged fa");
        var wordBad = new VisualLoop.StructuralLayout
        {
            LongestParagraphChars = 2000, TablesMissingHeaderRepeat = 1,
            TableWidthPt = 700, PageContentWidthPt = 450
        };
        var wordReport = VisualLoop.StructuralCheck(wordBad, false);
        Check(wordReport.Issues.Any(i => i.Contains("paragraph is very long")),
            "structural: long Word paragraph flagged");
        Check(wordReport.Issues.Any(i => i.Contains("does not repeat")),
            "structural: Word header repeat flagged");
        Check(wordReport.Issues.Any(i => i.Contains("wider than the page")),
            "structural: Word table wider than page flagged");
        var pptBad = new VisualLoop.StructuralLayout
            { SlideWidthPt = 960, SlideHeightPt = 540 };
        pptBad.Shapes.Add(new VisualLoop.LayoutShape
            { Left = 10, Top = 10, Width = 300, Height = 80, TextChars = 200,
              TextOverflowRatio = 1.6, MinFontSizePt = 9 });
        var pptReport = VisualLoop.StructuralCheck(pptBad, false);
        Check(pptReport.Issues.Any(i => i.Contains("overflow their frame")),
            "structural: PPT text overflow flagged");
        Check(pptReport.Issues.Any(i => i.Contains("very small text")),
            "structural: PPT tiny font flagged");
        Check(VisualLoop.StructuralCheck(pptBad, true).Issues
                .Any(i => i.Contains("سرریز")),
            "structural: PPT overflow flagged fa");
        var hidden = new VisualLoop.StructuralLayout { HiddenColumnCount = 1 };
        Check(VisualLoop.StructuralCheck(hidden, false).Issues
                .Any(i => i.Contains("Hidden")),
            "structural: hidden column flagged");
        // Merge: adapter widths + call content lengths combine.
        var adapterSide = new VisualLoop.StructuralLayout
            { PrintAreaColumnCount = 6, ContentColumnCount = 6 };
        adapterSide.Columns.Add(new VisualLoop.LayoutColumn { WidthChars = 10 });
        adapterSide.RowHeightsPt.Add(18);
        var callSide = new VisualLoop.StructuralLayout { TitleChars = 12 };
        callSide.Columns.Add(new VisualLoop.LayoutColumn { LongestContentChars = 30 });
        callSide.Columns.Add(new VisualLoop.LayoutColumn { LongestContentChars = 5 });
        var mergedLayout = VisualLoop.MergeStructural(adapterSide, callSide);
        Eq(10.0, mergedLayout.Columns[0].WidthChars, "structural merge: width kept");
        Eq(30, mergedLayout.Columns[0].LongestContentChars, "structural merge: content max");
        Eq(2, mergedLayout.Columns.Count, "structural merge: columns union");
        Eq(12, mergedLayout.TitleChars, "structural merge: title kept");
        Check(VisualLoop.StructuralCheck(mergedLayout, false).Issues
                .Any(i => i.Contains("too narrow")),
            "structural merge: merged narrow column scored");

    }
}
