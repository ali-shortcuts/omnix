using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace OMNIX.Core.Agent
{
    /// <summary>
    /// Host a skill applies to. Deliberately separate from Context.HostType
    /// (like QuickActionHost) so skills stay pure logic with no Office/UI
    /// dependency; callers pass hostAdapter.Host.ToString().
    /// </summary>
    public enum SkillHost
    {
        Any,
        Excel,
        Word,
        PowerPoint
    }

    /// <summary>
    /// One OMNIX skill pack: structured know-how for one kind of Office task.
    /// Authored as skills/&lt;id&gt;/SKILL.md (frontmatter metadata, then
    /// Instructions / Checks / Examples sections), following the open Agent
    /// Skills convention with OMNIX fields added (host, triggers, task_types,
    /// title_fa, priority). Instructions are model-facing English; titles are
    /// the user-facing fa/en labels. Checks are acceptance criteria the agent
    /// verifies before reporting done.
    /// </summary>
    public sealed class SkillPack
    {
        public string Id;
        public string Version;          // major.minor (legacy major.minor.patch still parses)

        /// <summary>Two-number version for anything user/model-visible;
        /// a legacy patch part stays internal to ordering only.</summary>
        public string DisplayVersion
        {
            get
            {
                // Always exactly two numbers (Ali's version
                // rule), even for a hand-built pack: "" and
                // "1" used to display verbatim, "01.02" kept
                // its leading zeros and "1.2-beta" leaked the
                // suffix into the second number.
                var parts = (Version ?? "").Trim()
                    .Split('+')[0].Split('-')[0].Split('.');
                return DisplayPart(parts, 0) + "." +
                       DisplayPart(parts, 1);
            }
        }

        private static string DisplayPart(string[] parts, int index)
        {
            if (index >= parts.Length) return "0";
            string part = parts[index].Trim().TrimStart('0');
            if (part.Length == 0)
                return parts[index].Trim().Length == 0 ? "0" : "0";
            foreach (char c in part)
                if (c < '0' || c > '9') return "0";
            return part;
        }
        public SkillHost Host;
        public string TitleEn;
        public string TitleFa;
        public string[] Triggers;       // request keywords, fa and en
        public string[] TaskTypes;
        public int Priority;            // tie-breaker, higher wins
        public string Instructions;
        public string[] Checks;
        public string[] Examples;
        public string Source;           // "bundled" or user file path
        // references/*.md deep knowledge, text only (never executable).
        public Dictionary<string,string> References = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);

        public string Title(bool persian)
        {
            if (persian && !string.IsNullOrWhiteSpace(TitleFa)) return TitleFa;
            return string.IsNullOrWhiteSpace(TitleEn) ? Id : TitleEn;
        }

        /// <summary>Numeric version compare; unparseable parts count as 0.</summary>
        public static int CompareVersions(string a, string b)
        {
            var pa = (a ?? "").Split('.');
            var pb = (b ?? "").Split('.');
            // Every part orders, not just the first three:
            // "1.2.3.9" read equal to "1.2.3.4" and lost
            // override precedence.
            for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
            {
                int cmp = ComparePart(
                    i < pa.Length ? pa[i] : "0",
                    i < pb.Length ? pb[i] : "0");
                if (cmp != 0) return cmp;
            }
            return 0;
        }

        private static int ParseInt(string s)
        {
            int v;
            return int.TryParse((s ?? "").Trim(), out v) ? v : 0;
        }

        // Digit-string compare so a version part beyond int range
        // ("9999999999.0.0", allowed by the version pattern) still orders
        // above "1.0.0" instead of overflowing ParseInt to 0 and losing
        // override precedence in SkillLoader.Merge.
        private static int ComparePart(string a, string b)
        {
            // Localized digits map to ASCII first: char.IsDigit
            // accepts them but ordinal comparison ordered
            // the Persian two above ASCII three.
            string x = MapDigits(a).Trim().TrimStart('0');
            string y = MapDigits(b).Trim().TrimStart('0');
            bool xDigits = x.Length > 0 && x.All(char.IsDigit);
            bool yDigits = y.Length > 0 && y.All(char.IsDigit);
            if (xDigits && yDigits)
            {
                if (x.Length != y.Length) return x.Length.CompareTo(y.Length);
                return string.CompareOrdinal(x, y);
            }
            return ParseInt(x).CompareTo(ParseInt(y));
        }

        private static string MapDigits(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var chars = s.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (c >= '\uFF10' && c <= '\uFF19')
                    chars[i] = (char)('0' + (c - '\uFF10'));
                else if (c >= '\u0660' && c <= '\u0669')
                    chars[i] = (char)('0' + (c - '\u0660'));
                else if (c >= '\u06F0' && c <= '\u06F9')
                    chars[i] = (char)('0' + (c - '\u06F0'));
            }
            return new string(chars);
        }
    }

    /// <summary>
    /// Parses SKILL.md text. Tolerant by design: any malformed pack returns
    /// null with a reason instead of throwing, so one bad user file can never
    /// break the add-in. Frontmatter is a flat key: value subset (no YAML
    /// library, no nesting); unknown keys are ignored for forward compat.
    /// </summary>
    public static class SkillPackParser
    {
        public const int MaxPackChars = 65536;
        private static readonly Regex IdPattern =
            new Regex("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.Compiled);
        private static readonly Regex VersionPattern =
            new Regex("^[0-9]+\\.[0-9]+(\\.[0-9]+)?$", RegexOptions.Compiled);

        public static SkillPack Parse(string text, string source, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(text)) { error = "empty pack"; return null; }
            if (text.Length > MaxPackChars) { error = "pack exceeds " + MaxPackChars + " chars"; return null; }

            // A UTF-8 BOM (common from Windows editors) is not whitespace,
            // so "\uFEFF---" failed the frontmatter check and the whole
            // user pack was silently skipped.
            if (text[0] == '\uFEFF') text = text.Substring(1);
            var lines = text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            int i = 0;
            while (i < lines.Length && lines[i].Trim().Length == 0) i++;
            if (i >= lines.Length || lines[i].Trim() != "---")
            { error = "missing frontmatter"; return null; }
            i++;

            var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool closed = false;
            string lastKey = null;
            for (; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Trim() == "---") { closed = true; i++; break; }
                // YAML block list under triggers/task_types:
                //   triggers:
                //     - دکان
                //     - shop
                // The items used to be tolerated as junk and the pack
                // then failed with "missing triggers".
                string trimmedLine = line.Trim();
                if ((lastKey == "triggers" || lastKey == "task_types") &&
                    trimmedLine.StartsWith("- ") && trimmedLine.Length > 2)
                {
                    string item = trimmedLine.Substring(2).Trim();
                    string existing;
                    meta[lastKey] = meta.TryGetValue(lastKey, out existing) &&
                                    existing.Length > 0
                        ? existing + ", " + item : item;
                    continue;
                }
                int colon = line.IndexOf(':');
                if (colon <= 0) continue; // tolerate junk lines in frontmatter
                string key = line.Substring(0, colon).Trim();
                string value = line.Substring(colon + 1).Trim().Trim('"', '\'');
                if (key.Length > 0)
                {
                    meta[key] = value;
                    lastKey = key.ToLowerInvariant();
                }
            }
            if (!closed) { error = "unterminated frontmatter"; return null; }

            string id = Get(meta, "id") ?? Get(meta, "name");
            if (id == null || id.Length > 64 || !IdPattern.IsMatch(id))
            { error = "invalid or missing id"; return null; }

            string version = Get(meta, "version") ?? "0.0";
            if (!VersionPattern.IsMatch(version))
            { error = "invalid version '" + version + "'"; return null; }

            SkillHost host;
            if (!TryParseHost(Get(meta, "host") ?? "any", out host))
            { error = "invalid host '" + Get(meta, "host") + "'"; return null; }

            var triggers = SplitList(Get(meta, "triggers"));
            if (triggers.Length == 0) { error = "missing triggers"; return null; }

            var sections = SplitSections(lines, i);
            string instructions = GetSection(sections, "instructions");
            if (string.IsNullOrWhiteSpace(instructions))
            { error = "missing Instructions section"; return null; }
            var checks = BulletLines(GetSection(sections, "checks"));
            if (checks.Length == 0) { error = "missing Checks section"; return null; }
            // Extra sections (Design, Action / click map, ...) are part of the
            // skill: append them to Instructions so load_skill surfaces them
            // instead of silently dropping authored guidance.
            foreach (var section in sections)
            {
                string key = section.Key;
                if (key == "instructions" || key == "checks" || key == "examples") continue;
                string body = string.Join("\n", section.Value).Trim();
                if (body.Length == 0) continue;
                instructions += "\n\n## " + section.Key + "\n" + body;
            }

            int priority;
            if (!int.TryParse(Get(meta, "priority") ?? "0", out priority)) priority = 0;

            return new SkillPack
            {
                Id = id,
                Version = version,
                Host = host,
                // Titles ride in the slice header; an unbounded title
                // (frontmatter value up to the whole 64k pack) pushed the
                // header alone past the slice cap and truncated checks.
                TitleEn = Truncate(Get(meta, "title_en") ?? id, 120),
                TitleFa = Truncate(Get(meta, "title_fa") ?? "", 120),
                Triggers = triggers,
                TaskTypes = SplitList(Get(meta, "task_types")),
                Priority = priority,
                Instructions = instructions.Trim(),
                Checks = checks,
                Examples = BulletLines(GetSection(sections, "examples")),
                Source = source ?? ""
            };
        }

        public static bool TryParseHost(string value, out SkillHost host)
        {
            host = SkillHost.Any;
            switch ((value ?? "").Trim().ToLowerInvariant())
            {
                case "any": case "": host = SkillHost.Any; return true;
                case "excel": host = SkillHost.Excel; return true;
                case "word": host = SkillHost.Word; return true;
                case "powerpoint": case "power point": case "ppt":
                    host = SkillHost.PowerPoint; return true;
                default: return false;
            }
        }

        public static SkillHost ParseHost(string hostName)
        {
            SkillHost host;
            return TryParseHost(hostName, out host) && host != SkillHost.Any
                ? host : SkillHost.Excel;
        }

        private static string Truncate(string value, int maxChars)
        {
            return value == null || value.Length <= maxChars
                ? value : value.Substring(0, maxChars);
        }

        private static string Get(Dictionary<string, string> meta, string key)
        {
            string value;
            return meta.TryGetValue(key, out value) && value.Length > 0 ? value : null;
        }

        private static string[] SplitList(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return new string[0];
            // YAML flow list: triggers: [دکان, shop] — the brackets used
            // to ride into the first/last trigger, which then never
            // matched any request.
            value = value.Trim();
            if (value.StartsWith("[") && value.EndsWith("]") && value.Length >= 2)
                value = value.Substring(1, value.Length - 2);
            // Persian authors separate lists with ، (and ؛), not only ',';
            // splitting on ',' alone produced one mega-trigger that could
            // never match. Dedupe on the normalized, space-free form so
            // ي/ی or ZWNJ variants of one trigger do not double its score.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<string>();
            foreach (string item in value.Split(',', '،', '؛')
                         .Select(s => s.Trim().Trim('[', ']').Trim().Trim('"', '\''))
                         .Where(s => s.Length > 0))
            {
                string key = SkillSelector.NormalizeText(item);
                // Space-free only for non-ASCII: Persian matching ignores
                // spaces/ZWNJ, but ASCII "fuel station" != "fuelstation".
                if (key.Any(c => c >= 128)) key = key.Replace(" ", "");
                if (seen.Add(key)) result.Add(item);
            }
            return result.ToArray();
        }

        private static Dictionary<string, List<string>> SplitSections(string[] lines, int start)
        {
            var sections = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            List<string> current = null;
            for (int i = start; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                // "## Instructions", "##\tInstructions" and the common
                // authoring variant "## Instructions:" are one section;
                // "### ..." stays content of the enclosing section.
                // "##Instructions" (no space, common in LLM-authored
                // packs) and a single-# known section name count too —
                // the whole pack used to be skipped as malformed. A
                // single-# title heading stays ignored (not a known
                // section name).
                bool hashSection = trimmed.StartsWith("##") &&
                    trimmed.Length > 2 && trimmed[2] != '#';
                bool singleHashKnown = false;
                if (!hashSection && trimmed.StartsWith("# ") &&
                    trimmed.Length > 2)
                {
                    string candidate = trimmed.Substring(2).Trim()
                        .TrimEnd(':').Trim().ToLowerInvariant();
                    singleHashKnown = candidate == "instructions" ||
                        candidate == "checks" || candidate == "examples";
                }
                if (hashSection || singleHashKnown)
                {
                    string name = trimmed.Substring(hashSection ? 2 : 1).Trim()
                        .TrimEnd(':').Trim().ToLowerInvariant();
                    if (name.Length == 0)
                    {
                        if (current != null) current.Add(lines[i]);
                        continue;
                    }
                    if (!sections.TryGetValue(name, out current))
                    {
                        current = new List<string>();
                        sections[name] = current;
                    }
                    continue;
                }
                if (current != null) current.Add(lines[i]);
            }
            return sections;
        }

        private static string GetSection(Dictionary<string, List<string>> sections, string name)
        {
            List<string> lines;
            return sections.TryGetValue(name, out lines)
                ? string.Join("\n", lines.ToArray()).Trim() : null;
        }

        private static string[] BulletLines(string section)
        {
            if (string.IsNullOrWhiteSpace(section)) return new string[0];
            return section.Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.Length > 0)
                .Select(l => l.StartsWith("- ") ? l.Substring(2).Trim() : l)
                .Where(l => l.Length > 0)
                .ToArray();
        }
    }

    /// <summary>
    /// Loads skill packs from bundled embedded resources plus the
    /// user-extensible folder (%AppData%\OMNIX\skills). Precedence: a user
    /// pack replaces a bundled pack with the same id; within one source the
    /// higher version wins. Malformed packs are skipped and reported through
    /// the optional log callback; loading never throws.
    /// </summary>
    public static class SkillLoader
    {
        public const string ResourcePrefix = "OMNIX.Skills.";

        // A junction/symlink planted inside the user skills folder must not
        // pull markdown from elsewhere on disk into the prompt: user packs
        // are files the user placed in this folder, not links out of it.
        private static bool IsReparsePoint(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
            catch { return true; } // unreadable attributes: skip, never follow
        }

        public static string UserSkillsDir
        {
            get
            {
                return Path.Combine(
                    OMNIX.Core.Logging.OmnixDataPaths.RoamingOmnixDir, "skills");
            }
        }

        /// <summary>Bundled packs embedded in an assembly (OMNIX.Core in
        /// production, the test assembly in tests), same EmbeddedResource +
        /// LogicalName pattern as Agent/Playbooks.</summary>
        public static List<string> BundledTexts(Assembly assembly)
        {
            var texts = new List<string>();
            if (assembly == null) return texts;
            foreach (string name in assembly.GetManifestResourceNames()
                         .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal))
                         .OrderBy(n => n, StringComparer.Ordinal))
            {
                if (name.Contains(".references.")) continue;
                try
                {
                    using (var stream = assembly.GetManifestResourceStream(name))
                    {
                        if (stream == null) continue;
                        using (var reader = new StreamReader(stream))
                            texts.Add(reader.ReadToEnd());
                    }
                }
                catch { /* one unreadable resource must not break loading */ }
            }
            return texts;
        }

        /// <summary>Bundled references: OMNIX.Skills.&lt;id&gt;.references.&lt;name&gt;.md
        /// Text/markdown only; scripts are never embedded or loaded.</summary>
        public static Dictionary<string, Dictionary<string,string>> BundledReferences(Assembly assembly)
        {
            var map = new Dictionary<string, Dictionary<string,string>>(StringComparer.OrdinalIgnoreCase);
            if (assembly == null) return map;
            foreach (string name in assembly.GetManifestResourceNames()
                         .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal) && n.Contains(".references."))
                         .OrderBy(n => n, StringComparer.Ordinal))
            {
                string rest = name.Substring(ResourcePrefix.Length);
                int dot = rest.IndexOf(".references.", StringComparison.Ordinal);
                if (dot <= 0) continue;
                string id = rest.Substring(0, dot);
                string refName = rest.Substring(dot + 12);
                if (!refName.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) continue;
                refName = refName.Substring(0, refName.Length - 3);
                try {
                    using (var stream = assembly.GetManifestResourceStream(name))
                    using (var reader = new StreamReader(stream)) {
                        string text = reader.ReadToEnd();
                        if (text.Length > SkillPackParser.MaxPackChars) continue;
                        Dictionary<string,string> refs;
                        if (!map.TryGetValue(id, out refs)) { refs = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase); map[id]=refs; }
                        if (refs.Count < 16) refs[refName]=text;
                    }
                } catch { }
            }
            return map;
        }

        /// <summary>User references: &lt;dir&gt;/&lt;id&gt;/references/*.md only.
        /// Any other extension (scripts) is ignored by design.</summary>
        public static Dictionary<string, Dictionary<string,string>> UserReferences(string dir, Action<string> log = null)
        {
            var map = new Dictionary<string, Dictionary<string,string>>(StringComparer.OrdinalIgnoreCase);
            try {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return map;
                foreach (string sub in Directory.GetDirectories(dir)) {
                    if (IsReparsePoint(sub)) continue;
                    string refDir = Path.Combine(sub, "references");
                    if (!Directory.Exists(refDir) || IsReparsePoint(refDir)) continue;
                    string id = Path.GetFileName(sub);
                    var refs = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string file in Directory.GetFiles(refDir, "*.md").OrderBy(f=>f,StringComparer.OrdinalIgnoreCase).Take(16)) {
                        if (IsReparsePoint(file)) continue;
                        try {
                            if (new FileInfo(file).Length > SkillPackParser.MaxPackChars*3) continue;
                            string text = Util.TextFileDecoder.Decode(File.ReadAllBytes(file));
                            if (text == null) { Report(null, log, "skills: skipped undecodable reference "+file); continue; }
                            if (text.Length <= SkillPackParser.MaxPackChars)
                                refs[Path.GetFileNameWithoutExtension(file)] = text;
                        } catch (Exception ex) { Report(null, log, "skills: skipped reference "+file+": "+ex.Message); }
                    }
                    if (refs.Count>0) map[id]=refs;
                }
            } catch { }
            return map;
        }

        public static void AttachReferences(List<SkillPack> packs,
            params Dictionary<string, Dictionary<string,string>>[] maps)
        {
            if (packs==null) return;
            foreach (var pack in packs) {
                // A hand-built pack with no id (or a null entry) must not
                // throw out of loading; it simply gets no references.
                if (pack==null || string.IsNullOrEmpty(pack.Id)) continue;
                if (pack.References==null) pack.References=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                foreach (var map in maps) {
                    Dictionary<string,string> refs;
                    if (map!=null && map.TryGetValue(pack.Id, out refs))
                        foreach (var kv in refs) pack.References[kv.Key]=kv.Value;
                }
            }
        }

        /// <summary>User packs: &lt;dir&gt;/*.md and &lt;dir&gt;/&lt;id&gt;/SKILL.md.
        /// Missing folder is normal (no user skills yet).</summary>
        // A skills folder with thousands of .md files must not be read
        // wholesale into the Office process at startup.
        public const int MaxUserPacks = 64;
        public const int MaxUserPackTotalChars = 1024 * 1024;

        public static List<KeyValuePair<string, string>> UserTexts(
            string dir, Action<string> log = null)
        {
            var texts = new List<KeyValuePair<string, string>>();
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return texts;
                var files = new List<string>();
                files.AddRange(Directory.GetFiles(dir, "*.md")
                    .Where(f => !IsReparsePoint(f)));
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    if (IsReparsePoint(sub)) continue;
                    string skill = Path.Combine(sub, "SKILL.md");
                    if (File.Exists(skill) && !IsReparsePoint(skill)) files.Add(skill);
                }
                long totalChars = 0;
                foreach (string file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    if (texts.Count >= MaxUserPacks || totalChars >= MaxUserPackTotalChars)
                    {
                        // Never drop packs silently: the user dropped the
                        // file in expecting it to load (README: skipped
                        // packs are logged).
                        Report(null, log, "skills: user pack cap reached (" +
                            MaxUserPacks + " packs / " + MaxUserPackTotalChars +
                            " chars); ignoring " + file + " and any after it");
                        break;
                    }
                    try
                    {
                        var info = new FileInfo(file);
                        // Max UTF-8 bytes for MaxPackChars UTF-16 units is
                        // 3/unit; *2 rejected valid near-cap Persian packs.
                        if (info.Length > SkillPackParser.MaxPackChars * 3)
                        {
                            Report(null, log, "skills: skipped oversize user pack " +
                                file + " (" + info.Length + " bytes)");
                            continue;
                        }
                        string text = Util.TextFileDecoder.Decode(File.ReadAllBytes(file));
                        if (text == null)
                        {
                            Report(null, log, "skills: skipped undecodable user pack " + file);
                            continue;
                        }
                        totalChars += text.Length;
                        texts.Add(new KeyValuePair<string, string>(file, text));
                    }
                    catch (Exception ex)
                    {
                        Report(null, log, "skills: skipped unreadable user pack " +
                            file + ": " + ex.Message);
                    }
                }
            }
            catch { /* folder scan failure: bundled skills still work */ }
            return texts;
        }

        /// <summary>
        /// Merges bundled + user pack texts into the effective set.
        /// diagnostics (optional) collects one line per skipped/overridden
        /// pack; log (optional) receives the same lines.
        /// </summary>
        public static List<SkillPack> Merge(
            IEnumerable<string> bundledTexts,
            IEnumerable<KeyValuePair<string, string>> userTexts,
            List<string> diagnostics = null,
            Action<string> log = null)
        {
            var byId = new Dictionary<string, SkillPack>(StringComparer.OrdinalIgnoreCase);

            foreach (string text in bundledTexts ?? Enumerable.Empty<string>())
                Add(byId, text, "bundled", false, diagnostics, log);
            foreach (var pair in userTexts ?? Enumerable.Empty<KeyValuePair<string, string>>())
                Add(byId, pair.Value, pair.Key, true, diagnostics, log);

            return byId.Values
                .OrderByDescending(p => p.Priority)
                .ThenBy(p => p.Id, StringComparer.Ordinal)
                .ToList();
        }

        private static void Add(Dictionary<string, SkillPack> byId, string text,
            string source, bool isUser, List<string> diagnostics, Action<string> log)
        {
            string error;
            var pack = SkillPackParser.Parse(text, source, out error);
            if (pack == null)
            {
                Report(diagnostics, log,
                    "skills: skipped malformed pack from " + source + ": " + error);
                return;
            }
            SkillPack existing;
            if (byId.TryGetValue(pack.Id, out existing))
            {
                bool existingIsUser = existing.Source != "bundled";
                bool replace = isUser && !existingIsUser
                    || isUser == existingIsUser
                       && SkillPack.CompareVersions(pack.Version, existing.Version) > 0;
                if (!replace)
                {
                    Report(diagnostics, log,
                        "skills: kept " + existing.Id + " v" + existing.DisplayVersion +
                        " from " + existing.Source + " over v" + pack.DisplayVersion +
                        " from " + source);
                    return;
                }
                Report(diagnostics, log,
                    "skills: " + pack.Id + " v" + pack.DisplayVersion + " from " + source +
                    " overrides v" + existing.DisplayVersion + " from " + existing.Source);
            }
            byId[pack.Id] = pack;
        }

        private static void Report(List<string> diagnostics, Action<string> log, string line)
        {
            if (diagnostics != null) diagnostics.Add(line);
            if (log != null) { try { log(line); } catch { } }
        }

        /// <summary>Production load: bundled resources of the calling
        /// assembly's OMNIX.Core + user folder. Never throws.</summary>
        public static List<SkillPack> LoadDefault(Action<string> log = null)
        {
            try
            {
                var packs = Merge(
                    BundledTexts(typeof(SkillLoader).Assembly),
                    UserTexts(UserSkillsDir, log),
                    null, log);
                AttachReferences(packs,
                    BundledReferences(typeof(SkillLoader).Assembly),
                    UserReferences(UserSkillsDir, log));
                return packs;
            }
            catch (Exception ex)
            {
                if (log != null) { try { log("skills: load failed: " + ex.Message); } catch { } }
                return new List<SkillPack>();
            }
        }
    }
}
