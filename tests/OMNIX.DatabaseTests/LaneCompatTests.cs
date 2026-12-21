using System;
using System.IO;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Security;

// Lane 8: Office version/bitness compatibility matrix. Pure logic only:
// release classification (2013/2016/2019/2021/2024/365 all share majors
// 15/16), formula function gating per release with fallbacks, runtime
// fail-closed gate, Windows 10/11 boundaries, 32/64-bit support, and
// file contracts for the PIA embedding / detector registry views /
// installer honesty fixes. Real Office behaviour stays unproven here.
internal static class LaneCompatTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool ok, string name, string detail = null)
    {
        _check(ok, name, detail);
    }

    private static void Eq(object expected, object actual, string name)
    {
        _eq(expected, actual, name);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "installer", "installer.iss")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;

        ClassifyTests();
        FunctionMatrixTests();
        FormulaGateTests();
        RuntimeGateTests();
        EnvironmentNamingTests();
        FileContractTests();
    }

    private static void ClassifyTests()
    {
        // Majors below/without the 16 family.
        Eq(OfficeRelease.Unknown, OfficeCompatibility.Classify(0, 0, null),
            "compat classify: unknown major");
        Eq(OfficeRelease.Unknown, OfficeCompatibility.Classify(-1, 0, "O365ProPlusRetail"),
            "compat classify: negative major stays unknown");
        Eq(OfficeRelease.Office2007, OfficeCompatibility.Classify(12, 0, null),
            "compat classify: 12 = 2007");
        Eq(OfficeRelease.Office2010, OfficeCompatibility.Classify(14, 0, null),
            "compat classify: 14 = 2010");
        Eq(OfficeRelease.Office2013, OfficeCompatibility.Classify(15, 4569, null),
            "compat classify: 15 = 2013");
        Eq(OfficeRelease.FutureOffice, OfficeCompatibility.Classify(17, 0, null),
            "compat classify: future major");

        // The 16.0 family is decided by ProductReleaseIds, never build.
        Eq(OfficeRelease.Microsoft365,
            OfficeCompatibility.Classify(16, 17928, "O365ProPlusRetail"),
            "compat classify: O365 ids = 365");
        Eq(OfficeRelease.Microsoft365,
            OfficeCompatibility.Classify(16, 4266, "O365BusinessRetail,VisioProRetail"),
            "compat classify: O365 wins over old build");
        Eq(OfficeRelease.Office2024,
            OfficeCompatibility.Classify(16, 17932, "ProPlus2024Retail"),
            "compat classify: 2024 ids");
        Eq(OfficeRelease.Office2021,
            OfficeCompatibility.Classify(16, 14326, "ProPlus2021Retail"),
            "compat classify: 2021 ids");
        Eq(OfficeRelease.Office2021,
            OfficeCompatibility.Classify(16, 20527, "HomeStudent2021Retail"),
            "compat classify: serviced 2021 retail build stays 2021");
        Eq(OfficeRelease.Office2019,
            OfficeCompatibility.Classify(16, 10325, "ProPlus2019Volume"),
            "compat classify: 2019 ids");
        Eq(OfficeRelease.Office2019,
            OfficeCompatibility.Classify(16, 19127, "Professional2019Retail"),
            "compat classify: serviced 2019 build past 2021 RTM stays 2019");
        Eq(OfficeRelease.Office2016,
            OfficeCompatibility.Classify(16, 4266, "ProPlusRetail"),
            "compat classify: year-less C2R ids = 2016");
        Eq(OfficeRelease.Office2016,
            OfficeCompatibility.Classify(16, 0, null),
            "compat classify: 16.0 without ids = 2016 floor");
        Eq(OfficeRelease.Office2016,
            OfficeCompatibility.Classify(16, 19029, ""),
            "compat classify: high build alone never proves 365/2021");
        Eq(OfficeRelease.Office2021,
            OfficeCompatibility.Classify(16, 14326, "proplus2021retail"),
            "compat classify: ids case-insensitive year");
    }

    private static void FunctionMatrixTests()
    {
        // 2013 floor: catalog functions yes, everything newer no.
        Check(OfficeCompatibility.FunctionAvailableInRelease("IFNA", OfficeRelease.Office2013),
            "compat fn: IFNA in 2013");
        Check(!OfficeCompatibility.FunctionAvailableInRelease("TEXTJOIN", OfficeRelease.Office2013),
            "compat fn: TEXTJOIN not in 2013");
        Check(!OfficeCompatibility.FunctionAvailableInRelease("TEXTJOIN", OfficeRelease.Office2016),
            "compat fn: TEXTJOIN not in perpetual 2016");
        Check(OfficeCompatibility.FunctionAvailableInRelease("TEXTJOIN", OfficeRelease.Office2019),
            "compat fn: TEXTJOIN in 2019");
        Check(OfficeCompatibility.FunctionAvailableInRelease("MAXIFS", OfficeRelease.Office2021),
            "compat fn: MAXIFS in 2021");
        Check(!OfficeCompatibility.FunctionAvailableInRelease("XLOOKUP", OfficeRelease.Office2019),
            "compat fn: XLOOKUP not in 2019");
        Check(OfficeCompatibility.FunctionAvailableInRelease("XLOOKUP", OfficeRelease.Office2021),
            "compat fn: XLOOKUP in 2021");
        Check(OfficeCompatibility.FunctionAvailableInRelease("LET", OfficeRelease.Office2021),
            "compat fn: LET in 2021");
        Check(!OfficeCompatibility.FunctionAvailableInRelease("LAMBDA", OfficeRelease.Office2021),
            "compat fn: LAMBDA not in 2021");
        Check(OfficeCompatibility.FunctionAvailableInRelease("LAMBDA", OfficeRelease.Office2024),
            "compat fn: LAMBDA in 2024");
        Check(!OfficeCompatibility.FunctionAvailableInRelease("TEXTSPLIT", OfficeRelease.Office2021),
            "compat fn: TEXTSPLIT not in 2021");
        Check(OfficeCompatibility.FunctionAvailableInRelease("TEXTSPLIT", OfficeRelease.Office2024),
            "compat fn: TEXTSPLIT in 2024");
        Check(!OfficeCompatibility.FunctionAvailableInRelease("GROUPBY", OfficeRelease.Office2024),
            "compat fn: GROUPBY not in 2024");
        Check(OfficeCompatibility.FunctionAvailableInRelease("GROUPBY", OfficeRelease.Microsoft365),
            "compat fn: GROUPBY in 365");
        Check(OfficeCompatibility.FunctionAvailableInRelease("XLOOKUP", OfficeRelease.Microsoft365),
            "compat fn: XLOOKUP in 365");
        // Classic / unknown functions are never blocked by the release gate.
        Check(OfficeCompatibility.FunctionAvailableInRelease("SUMIFS", OfficeRelease.Office2013),
            "compat fn: classic SUMIFS allowed");
        Check(OfficeCompatibility.FunctionAvailableInRelease("LEFT", OfficeRelease.Unknown),
            "compat fn: classic LEFT allowed even when release unknown");
        Check(!OfficeCompatibility.FunctionAvailableInRelease("XLOOKUP", OfficeRelease.Unknown),
            "compat fn: gated fn fails closed when release unknown");
        // Major-only catalog check stays fail-closed for the 16 family.
        Check(!OfficeCompatibility.FunctionAvailable("TEXTJOIN", 16),
            "compat fn: major-only TEXTJOIN refused at 16");
        Check(!OfficeCompatibility.FunctionAvailable("CONCAT", 15),
            "compat fn: CONCAT refused at 15");
        Check(OfficeCompatibility.FunctionAvailable("IFNA", 15),
            "compat fn: IFNA allowed at 15");

        // Fallbacks exist for the functions models reach for most.
        Eq("INDEX+MATCH", OfficeCompatibility.FallbackFor("XLOOKUP"),
            "compat fallback: XLOOKUP");
        Eq("MATCH", OfficeCompatibility.FallbackFor("xmatch"),
            "compat fallback: XMATCH case-insensitive");
        Check(OfficeCompatibility.FallbackFor("TEXTJOIN") != null &&
              OfficeCompatibility.FallbackFor("TEXTJOIN").Contains("CONCATENATE"),
            "compat fallback: TEXTJOIN");
        Check(OfficeCompatibility.FallbackFor("IFS") != null,
            "compat fallback: IFS");
        Eq(null, OfficeCompatibility.FallbackFor("SUM"),
            "compat fallback: classic has none");

        // Features by release vs by major.
        Check(!OfficeCompatibility.FeatureAvailable("dynamic-arrays", 16),
            "compat feature: dynamic arrays unprovable from major");
        Check(!OfficeCompatibility.FeatureAvailableInRelease("dynamic-arrays", OfficeRelease.Office2019),
            "compat feature: no dynamic arrays in 2019");
        Check(OfficeCompatibility.FeatureAvailableInRelease("dynamic-arrays", OfficeRelease.Office2021),
            "compat feature: dynamic arrays in 2021");
        Check(OfficeCompatibility.FeatureAvailableInRelease("power-query", OfficeRelease.Office2016),
            "compat feature: power query built into 2016");
        Check(!OfficeCompatibility.FeatureAvailableInRelease("power-query", OfficeRelease.Office2013),
            "compat feature: power query not assumed in 2013");
    }

    private static void FormulaGateTests()
    {
        Eq("XLOOKUP", OfficeCompatibility.TooNewFunction(
                "=XLOOKUP(A1,B:B,C:C)", OfficeRelease.Office2019),
            "compat formula: XLOOKUP too new for 2019");
        Eq(null, OfficeCompatibility.TooNewFunction(
                "=XLOOKUP(A1,B:B,C:C)", OfficeRelease.Office2021),
            "compat formula: XLOOKUP fine in 2021");
        Eq("TEXTJOIN", OfficeCompatibility.TooNewFunction(
                "=TEXTJOIN(\",\",TRUE,A1:A9)", OfficeRelease.Office2016),
            "compat formula: TEXTJOIN too new for 2016");
        Eq(null, OfficeCompatibility.TooNewFunction(
                "=SUMIFS(C:C,A:A,\"XLOOKUP\")", OfficeRelease.Office2013),
            "compat formula: function name inside literal ignored");
        Eq("XLOOKUP", OfficeCompatibility.TooNewFunction(
                "=_xlfn.XLOOKUP(A1,B:B,C:C)", OfficeRelease.Office2013),
            "compat formula: _xlfn spelling recognised");
        Eq(null, OfficeCompatibility.TooNewFunction(
                "=IFERROR(INDEX(A:A,MATCH(B1,C:C,0)),\"\")", OfficeRelease.Office2013),
            "compat formula: 2013 lookup shape safe");
        Eq(null, OfficeCompatibility.TooNewFunction("", OfficeRelease.Office2013),
            "compat formula: empty safe");
        Eq(null, OfficeCompatibility.TooNewFunction(null, OfficeRelease.Office2013),
            "compat formula: null safe");

        string en = OfficeCompatibility.FormulaTooNewMessage(
            false, "XLOOKUP", OfficeRelease.Office2019);
        Check(en.Contains("XLOOKUP") && en.Contains("Office 2019") &&
              en.Contains("INDEX+MATCH"),
            "compat formula: en refusal names fallback", en);
        string fa = OfficeCompatibility.FormulaTooNewMessage(
            true, "XLOOKUP", OfficeRelease.Office2019);
        Check(fa.Contains("XLOOKUP") && fa.Contains("INDEX+MATCH") &&
              fa.Contains("وجود ندارد"),
            "compat formula: fa refusal names fallback", fa);

        // The write-safety gate enforces the host release end to end.
        OfficeRelease saved = OfficeWriteSafety.HostRelease;
        try
        {
            OfficeWriteSafety.HostRelease = OfficeRelease.Office2013;
            Check(Throws(() => OfficeWriteSafety.ValidateExcelFormula("=XLOOKUP(A1,B:B,C:C)")),
                "compat gate: XLOOKUP refused on 2013 host");
            Check(!Throws(() => OfficeWriteSafety.ValidateExcelFormula("=SUM(A1:A9)")),
                "compat gate: SUM allowed on 2013 host");
            OfficeWriteSafety.HostRelease = OfficeRelease.Office2019;
            Check(Throws(() => OfficeWriteSafety.ValidateExcelFormula("=FILTER(A1:A9,B1:B9>0)")),
                "compat gate: FILTER refused on 2019 host");
            Check(!Throws(() => OfficeWriteSafety.ValidateExcelFormula("=TEXTJOIN(\",\",TRUE,A1:A9)")),
                "compat gate: TEXTJOIN allowed on 2019 host");
            OfficeWriteSafety.HostRelease = OfficeRelease.Microsoft365;
            Check(!Throws(() => OfficeWriteSafety.ValidateExcelFormula("=XLOOKUP(A1,B:B,C:C)")),
                "compat gate: XLOOKUP allowed on 365 host");
            string message = null;
            OfficeWriteSafety.HostRelease = OfficeRelease.Office2016;
            try { OfficeWriteSafety.ValidateExcelFormula("=TEXTJOIN(\",\",TRUE,A1:A9)"); }
            catch (ArgumentException ex) { message = ex.Message; }
            Check(message != null && message.Contains("TEXTJOIN") &&
                  message.Contains("Office 2016") && message.Contains("#NAME?"),
                "compat gate: refusal is model-repairable", message);
        }
        finally
        {
            OfficeWriteSafety.HostRelease = saved;
        }
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    private static void RuntimeGateTests()
    {
        Check(CompatibilityGate.RuntimeOfficeSupported("15.0"),
            "compat runtime: 2013 supported");
        Check(CompatibilityGate.RuntimeOfficeSupported("16.0"),
            "compat runtime: 16.0 supported");
        Check(!CompatibilityGate.RuntimeOfficeSupported("14.0"),
            "compat runtime: 2010 fails closed");
        Check(!CompatibilityGate.RuntimeOfficeSupported("12.0"),
            "compat runtime: 2007 fails closed");
        Check(!CompatibilityGate.RuntimeOfficeSupported("?"),
            "compat runtime: unparsable version fails closed");
        Check(!CompatibilityGate.RuntimeOfficeSupported(null),
            "compat runtime: null version fails closed");
        Check(!CompatibilityGate.RuntimeOfficeSupported(""),
            "compat runtime: empty version fails closed");

        string en = CompatibilityGate.UnsupportedOfficeMessage(false, "Excel", "14.0");
        Check(en.Contains("Excel") && en.Contains("14.0") &&
              en.Contains("Office 2013") && en.Contains("Windows 10"),
            "compat runtime: en unsupported message", en);
        string fa = CompatibilityGate.UnsupportedOfficeMessage(true, "Word", "14.0");
        Check(fa.Contains("Word") && fa.Contains("Office 2013") &&
              fa.Contains("کار نمی‌کند"),
            "compat runtime: fa unsupported message", fa);

        // Windows 10/11 boundaries.
        Check(!CompatibilityGate.IsWindowsSupported(9600),
            "compat windows: 8.1 build refused");
        Check(!CompatibilityGate.IsWindowsSupported(10239),
            "compat windows: just below Win10 RTM refused");
        Check(CompatibilityGate.IsWindowsSupported(10240),
            "compat windows: Win10 RTM allowed");
        Check(CompatibilityGate.IsWindowsSupported(19045),
            "compat windows: Win10 22H2 allowed");
        Check(CompatibilityGate.IsWindowsSupported(22000),
            "compat windows: Win11 first build allowed");
        Check(CompatibilityGate.IsWindowsSupported(26100),
            "compat windows: Win11 24H2 allowed");
        Check(!CompatibilityGate.IsWindowsSupported(0),
            "compat windows: unknown build fails closed");

        // Bitness: both supported, anything else is not.
        Check(CompatibilityGate.IsBitnessSupported("x64"),
            "compat bitness: x64 supported");
        Check(CompatibilityGate.IsBitnessSupported("x86"),
            "compat bitness: x86 supported");
        Check(CompatibilityGate.IsBitnessSupported("X64"),
            "compat bitness: case-insensitive");
        Check(!CompatibilityGate.IsBitnessSupported("arm64"),
            "compat bitness: arm64 not claimed");
        Check(!CompatibilityGate.IsBitnessSupported(""),
            "compat bitness: unknown not claimed");
        Check(!CompatibilityGate.IsBitnessSupported(null),
            "compat bitness: null not claimed");
    }

    private static void EnvironmentNamingTests()
    {
        var env2021 = new EnvironmentInfo
        {
            OfficeVersionRaw = "16.0.14326.20238", OfficePlatform = "x86",
            OfficeProduct = "ProPlus2021Retail", WindowsBuild = 19045
        };
        Eq(14326, env2021.OfficeBuild, "compat env: build parsed");
        Eq(OfficeRelease.Office2021, env2021.Release, "compat env: 2021 release");
        Eq("Office 2021", env2021.OfficeName, "compat env: 2021 name");
        Eq("32-bit", env2021.Bitness, "compat env: 32-bit name");
        Eq("Windows 10", env2021.WindowsName, "compat env: win10 name");

        var env365 = new EnvironmentInfo
        {
            OfficeVersionRaw = "16.0.17928.20114", OfficePlatform = "x64",
            OfficeProduct = "O365ProPlusRetail", WindowsBuild = 22631
        };
        Eq("Microsoft 365", env365.OfficeName, "compat env: 365 name");
        Eq("64-bit", env365.Bitness, "compat env: 64-bit name");
        Eq("Windows 11", env365.WindowsName, "compat env: win11 name");

        var envUnknown16 = new EnvironmentInfo
        {
            OfficeVersionRaw = "16.0", OfficePlatform = "x64", WindowsBuild = 22631
        };
        Eq(0, envUnknown16.OfficeBuild, "compat env: no build in short version");
        Eq(OfficeRelease.Office2016, envUnknown16.Release,
            "compat env: unknown 16.0 floors at 2016");
        Eq("Microsoft 365 / Office 2016+", envUnknown16.OfficeName,
            "compat env: unknown 16.0 name stays honest");

        var env2016 = new EnvironmentInfo
        {
            OfficeVersionRaw = "16.0.4266.1001", OfficeProduct = "ProPlusRetail"
        };
        Eq("Office 2016", env2016.OfficeName, "compat env: proven 2016 name");
    }

    private static void FileContractTests()
    {
        string root = RepoRoot();

        // PIA interop types embedded in every project: no GAC dependency.
        foreach (string project in new[]
                 { "OMNIX.Core", "OMNIX.Excel", "OMNIX.Word", "OMNIX.PowerPoint" })
        {
            string csproj = Read(root, "src/" + project + "/" + project + ".csproj");
            Check(csproj.Contains("<EmbedInteropTypes>True</EmbedInteropTypes>") &&
                  !csproj.Contains("<EmbedInteropTypes>False</EmbedInteropTypes>"),
                "compat contract: interop embedded in " + project);
            Check(csproj.Contains("<Platform Condition=") &&
                  csproj.Contains("AnyCPU"),
                "compat contract: AnyCPU in " + project);
        }

        // Runtime gate wired in all three hosts + ribbon explanation.
        foreach (string host in new[] { "Excel", "Word", "PowerPoint" })
        {
            string addin = Read(root, "src/OMNIX." + host + "/ThisAddIn.cs");
            Check(addin.Contains("RuntimeOfficeSupported") &&
                  addin.Contains("UnsupportedOffice = true"),
                "compat contract: runtime gate in " + host + " host");
            string ribbon = Read(root, "src/OMNIX." + host + "/OmnixRibbon.cs");
            Check(ribbon.Contains("ShowUnsupportedOfficeIfNeeded") &&
                  ribbon.Contains("UnsupportedOfficeMessage"),
                "compat contract: ribbon fa/en message in " + host);
        }
        string excelAddin = Read(root, "src/OMNIX.Excel/ThisAddIn.cs");
        Check(excelAddin.Contains("OfficeWriteSafety.HostRelease"),
            "compat contract: Excel host sets formula release");

        // Detector probes both registry views.
        string detector = Read(root, "src/OMNIX.Core/Diagnostics/EnvironmentDetector.cs");
        Check(detector.Contains("RegistryView.Registry64") &&
              detector.Contains("RegistryView.Registry32") &&
              detector.Contains("ProductReleaseIds"),
            "compat contract: detector reads both registry views");

        // Installer warning no longer claims version-scoped registration.
        string installer = Read(root, "installer/installer.iss");
        Check(installer.Contains("stays inactive in the older Office") &&
              !installer.Contains("registered only for Office 2013"),
            "compat contract: installer warning is honest");
        Check(installer.Contains("LoadBehavior', 3"),
            "compat contract: LoadBehavior 3 registration kept");
    }
}
