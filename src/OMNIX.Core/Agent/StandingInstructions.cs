using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OMNIX.Core.Agent
{
    /// <summary>
    /// Per-app standing instructions (competitor pattern P9: Claude's
    /// per-app Instructions box). The user writes one short instruction
    /// block per Office app in Settings ("always use AFN and Jalali dates
    /// in Excel", "formal Dari letters in Word"); OMNIX injects ONLY the
    /// active app's block into every request in that app. Excel text never
    /// leaks into Word/PowerPoint. Pure logic: persistence is a plain
    /// dictionary on OmnixSettings, rendering is a bounded prompt block
    /// that explicitly ranks below OMNIX safety/confirmation rules, so a
    /// standing instruction can never widen what the agent may do.
    /// </summary>
    public static class StandingInstructions
    {
        public const int MaxChars = 2000;
        public static readonly string[] HostKeys = { "excel", "word", "powerpoint" };

        /// <summary>Host display/enum name to its settings key, or null
        /// for anything that is not one of the three Office apps.</summary>
        public static string HostKey(string hostName)
        {
            switch ((hostName ?? "").Trim().ToLowerInvariant())
            {
                case "excel": return "excel";
                case "word": return "word";
                case "powerpoint":
                case "ppt": return "powerpoint";
                default: return null;
            }
        }

        /// <summary>Bounded, control/bidi-spoof-free instruction text.
        /// Newlines survive (multi-line instructions); other control
        /// characters and bidi override/isolate marks are dropped so the
        /// text cannot visually spoof the prompt or the Settings box.
        /// Returns "" for empty/whitespace input (meaning: none set).</summary>
        public static string Normalize(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var sb = new StringBuilder(Math.Min(text.Length, MaxChars));
            foreach (char c in text.Replace("\r\n", "\n").Replace('\r', '\n'))
            {
                if (c == '\n' || c == '\t') sb.Append(c);
                else if (c >= '\u202A' && c <= '\u202E') { /* bidi override */ }
                else if (c >= '\u2066' && c <= '\u2069') { /* bidi isolate */ }
                else if (!char.IsControl(c)) sb.Append(c);
                if (sb.Length >= MaxChars) break;
            }
            string value = sb.ToString().Trim();
            if (value.Length > MaxChars)
                value = value.Substring(0, MaxChars).Trim();
            // The cap can land between a surrogate pair (emoji at
            // char 2000): never store a lone high surrogate.
            if (value.Length > 0 &&
                char.IsHighSurrogate(value[value.Length - 1]))
                value = value.Substring(0, value.Length - 1).TrimEnd();
            return value;
        }

        /// <summary>The normalized instruction for one app, or "".</summary>
        public static string For(IDictionary<string, string> map, string hostName)
        {
            string key = HostKey(hostName);
            if (key == null || map == null) return "";
            string value;
            if (!map.TryGetValue(key, out value))
            {
                // Tolerate a hand-edited settings file's casing.
                foreach (var kv in map)
                    if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                    { value = kv.Value; break; }
            }
            return Normalize(value);
        }

        /// <summary>Store (or clear, when empty) one app's instruction.
        /// Returns the normalized text actually stored.</summary>
        public static string Set(IDictionary<string, string> map,
            string hostName, string text)
        {
            string key = HostKey(hostName);
            string value = Normalize(text);
            if (key == null || map == null) return value;
            // Remove every casing variant first: a hand-edited
            // settings file may hold "EXCEL", and removing only the
            // canonical key let a cleared instruction resurrect via
            // For's case-insensitive fallback.
            foreach (string existing in map.Keys.ToList())
                if (string.Equals(existing, key,
                        StringComparison.OrdinalIgnoreCase))
                    map.Remove(existing);
            if (value.Length > 0) map[key] = value;
            return value;
        }

        /// <summary>Drop unknown keys and cap every value, in place.
        /// Returns true when anything changed (settings clamp hook).</summary>
        public static bool Sanitize(IDictionary<string, string> map)
        {
            if (map == null) return false;
            bool changed = false;
            foreach (string key in map.Keys.ToList())
            {
                string canonical = HostKey(key);
                string value = Normalize(map[key]);
                if (canonical == null || value.Length == 0)
                {
                    map.Remove(key);
                    changed = true;
                }
                else if (canonical != key)
                {
                    map.Remove(key);
                    if (!map.ContainsKey(canonical)) map[canonical] = value;
                    changed = true;
                }
                else if (value != map[key])
                {
                    map[key] = value;
                    changed = true;
                }
            }
            return changed;
        }

        /// <summary>System-prompt block for the active app, or "" when the
        /// user set nothing for it. The precedence line is part of the
        /// contract: standing instructions shape style/defaults, they
        /// never override safety, privacy, Ask/Plan/Edit confirmation or
        /// tool rules, and the current request wins on conflict.</summary>
        public static string Render(IDictionary<string, string> map, string hostName)
        {
            string key = HostKey(hostName);
            string text = For(map, hostName);
            if (key == null || text.Length == 0) return "";
            string app = key == "excel" ? "Excel"
                : key == "word" ? "Word" : "PowerPoint";
            return "USER STANDING INSTRUCTIONS FOR " + app.ToUpperInvariant() +
                " (written by the user in OMNIX Settings; apply to every " +
                app + " request, this app only; the current request wins " +
                "on conflict; these never override OMNIX safety, privacy, " +
                "Ask/Plan/Edit confirmation or tool rules):\n" + text;
        }
    }

    /// <summary>
    /// "@skill-id" mention in the chat input (competitor pattern: Claude
    /// Skills via "/" and Copilot "@" references; OMNIX also accepts the
    /// "/" form). A mention pins exactly that host-compatible pack for
    /// this one request, like the skill picker but typed inline. It can
    /// never widen the surface: unknown, malformed or other-host ids are
    /// ignored (the request proceeds with picker/auto routing), and the
    /// load_skill gate, Ask/Plan/Edit mode and write confirmation are
    /// unchanged. Pure logic.
    /// </summary>
    public static class SkillMention
    {
        // Start-of-text or whitespace before the sigil, so an email
        // address (ali@example) or a path never counts as a mention.
        private static readonly Regex MentionPattern = new Regex(
            @"(?:^|\s)[@/]([a-z0-9]+(?:-[a-z0-9]+)*)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>Every mention token in order (lowercase ids).</summary>
        public static List<string> Tokens(string text)
        {
            var tokens = new List<string>();
            if (string.IsNullOrEmpty(text)) return tokens;
            foreach (Match match in MentionPattern.Matches(text))
                tokens.Add(match.Groups[1].Value.ToLowerInvariant());
            return tokens;
        }

        /// <summary>First mention that resolves to a host-compatible
        /// pack, as its canonical pack id; null when none resolves.
        /// "auto" is not a mention target (it means: no pin).</summary>
        public static string ResolveId(
            string text, IEnumerable<SkillPack> packs, SkillHost host)
        {
            foreach (string token in Tokens(text))
            {
                if (token == "auto") continue;
                var pack = SkillPicker.Resolve(packs, host, token);
                if (pack != null) return pack.Id;
            }
            return null;
        }
    }
}
