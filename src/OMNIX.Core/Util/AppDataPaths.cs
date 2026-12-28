using System;
using System.Collections.Generic;
using System.IO;

namespace OMNIX.Core.Util
{
    /// <summary>
    /// Rooted OMNIX data folders. Environment.GetFolderPath
    /// returns "" when the known folder does not physically
    /// exist (deleted/offline-redirected Roaming profile), and
    /// Path.Combine("", "OMNIX", ...) is RELATIVE: settings
    /// (DPAPI keys), history, logs and memory were then created
    /// under the Office process working directory — often beside
    /// the user's documents — where uninstall never sweeps.
    /// Resolution order: rooted known folder, else rooted
    /// USERPROFILE\AppData\Local|Roaming, else the temp OMNIX
    /// tree the uninstaller already sweeps. Never relative.
    /// </summary>
    public static class AppDataPaths
    {
        public static string Local(params string[] parts)
        {
            return Combine(
                ResolveBase(
                    Environment.GetFolderPath(
                        Environment.SpecialFolder.LocalApplicationData),
                    Environment.GetEnvironmentVariable("USERPROFILE"),
                    false,
                    Path.GetTempPath()),
                parts);
        }

        public static string Roaming(params string[] parts)
        {
            return Combine(
                ResolveBase(
                    Environment.GetFolderPath(
                        Environment.SpecialFolder.ApplicationData),
                    Environment.GetEnvironmentVariable("USERPROFILE"),
                    true,
                    Path.GetTempPath()),
                parts);
        }

        // Pure core, unit-tested: every input is a candidate
        // base; the result is always rooted when any candidate
        // is. Returns "" only when nothing is rooted (callers
        // then fail on CreateDirectory instead of silently
        // writing relative to the working directory).
        // The returned base is canonical (one form per folder):
        // a quoted, extended-length, device, forward-slash or
        // dot-segment base returned verbatim built the OMNIX
        // tree under a string the uninstall sweep's canonical
        // path never matches, so settings with DPAPI keys,
        // history and logs survived uninstall.
        public static string ResolveBase(string knownFolder,
            string userProfile, bool roaming, string tempPath)
        {
            string known = Canonical(
                ExpandEnvironmentVariables(knownFolder, userProfile));
            if (known != null) return known;
            string profile = Canonical(
                ExpandEnvironmentVariables(userProfile, null));
            if (profile != null)
                return Path.Combine(profile, "AppData",
                    roaming ? "Roaming" : "Local");
            string temp = Canonical(
                ExpandEnvironmentVariables(tempPath, userProfile));
            if (temp != null) return temp;
            // Non-Windows hosts (the pure-logic test runner):
            // Canonical speaks Windows drive/UNC only, so a
            // rooted POSIX known folder/temp was rejected and
            // the tree fell to a relative "OMNIX" under the
            // working directory. Accept the rooted POSIX form
            // there; on Windows this branch never runs and an
            // all-unrooted candidate set still fails empty
            // instead of writing relative.
            if (Environment.OSVersion.Platform !=
                PlatformID.Win32NT)
            {
                string posixKnown = ExpandEnvironmentVariables(
                    knownFolder, userProfile);
                if (!string.IsNullOrEmpty(posixKnown) &&
                    posixKnown.StartsWith("/",
                        StringComparison.Ordinal))
                    return posixKnown.TrimEnd('/');
                string posixTemp = ExpandEnvironmentVariables(
                    tempPath, userProfile);
                if (!string.IsNullOrEmpty(posixTemp) &&
                    posixTemp.StartsWith("/",
                        StringComparison.Ordinal))
                    return posixTemp.TrimEnd('/');
            }
            return string.Empty;
        }

        // Expand %VAR% references a candidate base can carry
        // verbatim ("%USERPROFILE%\AppData\Local" from an
        // unexpanded REG_EXPAND_SZ profile value, "%LOCALAPPDATA%"
        // from policy): unexpanded, Canonical rejected the base
        // and the OMNIX tree fell to temp, split from the profile
        // tree uninstall sweeps. Unknown variables stay verbatim
        // (Canonical then rejects, never guesses). The explicit
        // userProfile argument wins for %USERPROFILE% so the
        // pure core stays testable and self-reference cannot loop.
        public static string ExpandEnvironmentVariables(
            string path, string userProfile)
        {
            if (string.IsNullOrEmpty(path) ||
                (path.IndexOf('%') < 0 && path.IndexOf('$') < 0 &&
                 !path.TrimStart().StartsWith("~",
                     StringComparison.Ordinal)))
                return path;
            string current = path.Trim();
            // PowerShell / shell forms a policy value can carry
            // ("$env:USERPROFILE\\...", "${USERPROFILE}\\...",
            // "~\\AppData\\Local"): unexpanded they were
            // rejected and the tree fell to temp, split from
            // the profile tree uninstall sweeps. Rewrite to
            // the %VAR% form the loop below already expands.
            if (current == "~" ||
                current.StartsWith("~\\", StringComparison.Ordinal) ||
                current.StartsWith("~/", StringComparison.Ordinal))
            {
                string home = !string.IsNullOrEmpty(userProfile)
                    ? userProfile
                    : Environment.GetEnvironmentVariable("USERPROFILE");
                if (!string.IsNullOrEmpty(home))
                    current = home + current.Substring(1);
            }
            current = RewriteDollarEnv(current);
            for (int pass = 0; pass < 4; pass++)
            {
                var sb = new System.Text.StringBuilder(
                    current.Length);
                bool changed = false;
                for (int i = 0; i < current.Length; i++)
                {
                    if (current[i] != '%')
                    {
                        sb.Append(current[i]);
                        continue;
                    }
                    int close = current.IndexOf('%', i + 1);
                    if (close <= i + 1)
                    {
                        sb.Append(current[i]);
                        continue;
                    }
                    string name = current.Substring(
                        i + 1, close - i - 1);
                    bool nameOk = true;
                    foreach (char c in name)
                        // Parentheses are part of real variable
                        // names ("%ProgramFiles(x86)%"): rejecting
                        // them left the classic 32-bit Program
                        // Files base unexpanded and split.
                        if (!char.IsLetterOrDigit(c) && c != '_' &&
                            c != '(' && c != ')')
                            nameOk = false;
                    string value = null;
                    if (nameOk)
                    {
                        if (string.Equals(name, "USERPROFILE",
                                StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrEmpty(userProfile) &&
                            !string.Equals(userProfile, current,
                                StringComparison.Ordinal))
                            value = userProfile;
                        else
                            value = Environment.GetEnvironmentVariable(
                                name);
                    }
                    if (string.IsNullOrEmpty(value))
                    {
                        sb.Append(current, i, close - i + 1);
                        i = close;
                        continue;
                    }
                    value = value.Trim();
                    while (value.Length >= 2 &&
                           ((value[0] == '"' &&
                             value[value.Length - 1] == '"') ||
                            (value[0] == '\'' &&
                             value[value.Length - 1] == '\'')))
                        value = value.Substring(
                            1, value.Length - 2).Trim();
                    sb.Append(value);
                    i = close;
                    changed = true;
                }
                current = sb.ToString();
                if (!changed) break;
            }
            return current;
        }

        // Canonical fully-qualified form, or null when the
        // candidate is not one. Fully qualified only:
        // Path.IsPathRooted accepts drive-relative "\Users\x",
        // which resolves against Office's current drive -- a
        // tree uninstall never sweeps. Require drive-letter or
        // UNC (server AND share) form. Lexical only: "." drops,
        // ".." pops but never above the drive root / UNC share,
        // repeated separators collapse, trailing dots/spaces
        // per segment strip the way Win32 strips them.
        private static string Canonical(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string t = path.Trim();
            // Quoted base (setx / policy artefact):
            // "\"C:\\Users\\x\\AppData\\Local\"" was rejected
            // and the tree fell to temp, split from the profile.
            while (t.Length >= 2 &&
                   ((t[0] == '"' && t[t.Length - 1] == '"') ||
                    (t[0] == '\'' && t[t.Length - 1] == '\'') ||
                    (t[0] == '<' && t[t.Length - 1] == '>') ||
                    (t[0] == '\u201C' && t[t.Length - 1] == '\u201D') ||
                    (t[0] == '\u00AB' && t[t.Length - 1] == '\u00BB') ||
                    (t[0] == '[' && t[t.Length - 1] == ']') ||
                    (t[0] == '`' && t[t.Length - 1] == '`')))
                t = t.Substring(1, t.Length - 2).Trim();
            // NT object form (\??\C:\..., \??\UNC\...) and a
            // file: URI base name the same folder as the plain
            // drive/UNC form; rejected, the tree fell to temp.
            if (t.StartsWith("file:",
                    StringComparison.OrdinalIgnoreCase))
            {
                string uriRest = t.Substring(5);
                if (uriRest.StartsWith("//", StringComparison.Ordinal))
                {
                    int slash = uriRest.IndexOf('/', 2);
                    string host = slash < 0 ? uriRest.Substring(2)
                        : uriRest.Substring(2, slash - 2);
                    string tail = slash < 0 ? "" : uriRest.Substring(slash);
                    if (host.Length == 0 ||
                        string.Equals(host, "localhost",
                            StringComparison.OrdinalIgnoreCase) ||
                        IsLoopbackServer(host) ||
                        (host.Length == 2 && char.IsLetter(host[0]) &&
                         (host[1] == ':' || host[1] == '|')))
                        t = host.Length == 2 && char.IsLetter(host[0])
                            ? host[0] + ":" + tail : tail;
                    else
                        t = "\\\\" + host + tail;
                }
                else t = uriRest;
                try { t = Uri.UnescapeDataString(t); }
                catch (UriFormatException) { }
                if (t.Length >= 3 && t[0] == '/' &&
                    char.IsLetter(t[1]) && (t[2] == ':' || t[2] == '|'))
                    t = t.Substring(1);
                else if (t.Length >= 4 && t[0] == '/' &&
                         char.IsLetter(t[1]) && t[2] == '$' &&
                         t[3] == '/')
                    t = t[1] + ":/" + t.Substring(4);
            }
            // Windows accepts forward-slash and mixed-separator
            // forms ("//server/share/profile" from a redirected
            // profile): canonical form is backslash throughout.
            t = t.Replace('/', '\\');
            if (t.StartsWith("\\??\\UNC\\",
                    StringComparison.OrdinalIgnoreCase))
                t = "\\\\" + t.Substring(8);
            else if (t.StartsWith("\\??\\",
                         StringComparison.Ordinal) &&
                     t.Length >= 7 && char.IsLetter(t[4]) &&
                     t[5] == ':' && t[6] == '\\')
                t = t.Substring(4);
            string prefix;
            string rest;
            if (t.StartsWith("\\\\?\\UNC\\",
                    StringComparison.OrdinalIgnoreCase) ||
                t.StartsWith("\\\\.\\UNC\\",
                    StringComparison.OrdinalIgnoreCase))
            {
                // Extended and device UNC forms are the plain
                // UNC share; the device form canonicalized to
                // a bogus "\\UNC\\server" tree before.
                prefix = "\\\\";
                rest = t.Substring(8);
            }
            else if ((t.StartsWith("\\\\?\\",
                          StringComparison.Ordinal) ||
                      t.StartsWith("\\\\.\\",
                          StringComparison.Ordinal)) &&
                     t.Length >= 7 && char.IsLetter(t[4]) &&
                     t[5] == ':' && t[6] == '\\')
            {
                // Extended-length / device drive form is the
                // same folder as the plain drive form.
                prefix = t.Substring(4, 2) + "\\";
                rest = t.Substring(7);
            }
            else if (t.StartsWith("\\\\", StringComparison.Ordinal))
            {
                prefix = "\\\\";
                rest = t.Substring(2);
            }
            else if (t.Length >= 3 && char.IsLetter(t[0]) &&
                     t[1] == ':' && t[2] == '\\')
            {
                prefix = t.Substring(0, 2) + "\\";
                rest = t.Substring(3);
            }
            else return null;

            var segments = new List<string>();
            int segmentIndex = 0;
            foreach (string raw in rest.Split('\\'))
            {
                // "." / ".." first: the trailing-dot strip below
                // would erase them before they can resolve.
                string segment = raw.TrimEnd(' ');
                if (segment == ".") continue;
                if (segment == "..")
                {
                    // Never pop the UNC server/share pair.
                    int floor = prefix == "\\\\" ? 2 : 0;
                    if (segments.Count > floor)
                        segments.RemoveAt(segments.Count - 1);
                    continue;
                }
                segment = segment.TrimEnd('.', ' ');
                if (segment.Length == 0) continue;
                // A segment Win32 can never create as a folder
                // (ADS colon "Ali:stream", wildcards, controls,
                // reserved device names CON/NUL.txt/COM1) built
                // a tree on a device/stream no uninstall sweep
                // matches; reject the base so resolution falls
                // back instead. The UNC server name is exempt
                // from the device check (it is not a folder).
                bool isUncServer = prefix == "\\\\" &&
                    segmentIndex == 0;
                // An unexpanded %VAR% reference mid-path
                // ("C:\Users\%UNKNOWN%\AppData\Local") is not
                // a literal folder: accepting it built the
                // OMNIX tree under a %...% folder uninstall
                // never sweeps. Only a leading variable was
                // rejected before (as unrooted). A lone '%'
                // ("100%") is a real folder name and stays.
                if (HasUnexpandedVariable(segment)) return null;
                foreach (char c in segment)
                    if (c < ' ' || c == '"' || c == '|' ||
                        c == '?' || c == '*' ||
                        // The UNC server may be a bracketed IPv6
                        // literal ("[::1]"): its colons/brackets
                        // are the address, not an ADS/stream.
                        (!isUncServer &&
                         (c == '<' || c == '>' || c == ':')))
                        return null;
                if (!isUncServer && IsReservedDeviceName(segment))
                    return null;
                segmentIndex++;
                segments.Add(segment);
            }
            if (prefix == "\\\\")
            {
                // UNC needs a share segment: "\\server" alone
                // combined into an invalid tree no sweep matches;
                // "\\?\..." / "\\.\..." leftovers are not shares.
                if (segments.Count < 2 || segments[0] == "?" ||
                    segments[0] == ".")
                    return null;
                if (IsLoopbackServer(segments[0]) &&
                    segments[1].Length == 2 &&
                    char.IsLetter(segments[1][0]) &&
                    segments[1][1] == '$')
                {
                    // \\localhost\C$\Users\... is the C:\ tree
                    // uninstall sweeps; canonicalizing it as UNC
                    // split settings/history/logs from that sweep.
                    // A remote server's C$ and a named localhost
                    // share are NOT rewritten (guarded in tests).
                    string drive = segments[1][0] + ":\\";
                    segments.RemoveRange(0, 2);
                    return segments.Count == 0
                        ? drive
                        : drive + string.Join(
                            "\\", segments.ToArray());
                }
                return prefix + string.Join("\\", segments.ToArray());
            }
            return segments.Count == 0
                ? prefix
                : prefix + string.Join("\\", segments.ToArray());
        }

        // Loopback in every spelling a share path can carry:
        // localhost, the whole 127/8 block (127.0.0.2 and
        // 127.5.6.7 are loopback too, not remote servers),
        // inet_aton short forms, ::1 and the IPv4-mapped form.
        internal static bool IsLoopbackServer(string server)
        {
            if (string.IsNullOrEmpty(server)) return false;
            if (string.Equals(server, "localhost",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(server, "localhost.",
                    StringComparison.OrdinalIgnoreCase) ||
                server == "0.0.0.0" || server == "[::1]" ||
                server == "[0:0:0:0:0:0:0:1]")
                return true;
            string host = server;
            if (host.StartsWith("[::ffff:",
                    StringComparison.OrdinalIgnoreCase) &&
                host.EndsWith("]", StringComparison.Ordinal))
                host = host.Substring(8, host.Length - 9);
            else if (host.StartsWith(
                         "[0:0:0:0:0:ffff:",
                         StringComparison.OrdinalIgnoreCase) &&
                     host.EndsWith("]", StringComparison.Ordinal))
                host = host.Substring(16, host.Length - 17);
            string[] parts = host.Split('.');
            if (parts.Length < 2 || parts.Length > 4) return false;
            foreach (string part in parts)
            {
                if (part.Length == 0 || part.Length > 3) return false;
                foreach (char c in part)
                    if (c < '0' || c > '9') return false;
                int n;
                if (!int.TryParse(part, out n) || n > 255)
                    return false;
            }
            return parts[0] == "127";
        }

        // "$env:NAME" / "${NAME}" -> "%NAME%" for the expansion
        // loop; anything else with a '$' stays verbatim.
        private static string RewriteDollarEnv(string path)
        {
            if (path.IndexOf('$') < 0) return path;
            var sb = new System.Text.StringBuilder(path.Length);
            for (int i = 0; i < path.Length; i++)
            {
                if (path[i] == '$' && i + 5 < path.Length &&
                    string.Equals(path.Substring(i + 1, 4), "env:",
                        StringComparison.OrdinalIgnoreCase))
                {
                    int j = i + 5;
                    while (j < path.Length &&
                           (char.IsLetterOrDigit(path[j]) ||
                            path[j] == '_' || path[j] == '(' ||
                            path[j] == ')'))
                        j++;
                    if (j > i + 5)
                    {
                        sb.Append('%');
                        sb.Append(path, i + 5, j - i - 5);
                        sb.Append('%');
                        i = j - 1;
                        continue;
                    }
                }
                if (path[i] == '$' && i + 2 < path.Length &&
                    path[i + 1] == '{')
                {
                    int close = path.IndexOf('}', i + 2);
                    if (close > i + 2)
                    {
                        sb.Append('%');
                        sb.Append(path, i + 2, close - i - 2);
                        sb.Append('%');
                        i = close;
                        continue;
                    }
                }
                sb.Append(path[i]);
            }
            return sb.ToString();
        }

        private static bool IsReservedDeviceName(string segment)
        {
            // Trim: "CON .txt" is the CON device to Win32, not
            // a folder. CONIN$/CONOUT$ are devices too, and
            // COM0/LPT0 plus superscript COM\u00B9/LPT\u00B2
            // forms are reserved alongside COM1-9/LPT1-9.
            string stem = segment.Split('.')[0].Trim()
                .ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" ||
                stem == "NUL" || stem == "CONIN$" ||
                stem == "CONOUT$" || stem == "CLOCK$")
                return true;
            return stem.Length == 4 &&
                (stem.StartsWith("COM", StringComparison.Ordinal) ||
                 stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                ((stem[3] >= '0' && stem[3] <= '9') ||
                 stem[3] == '\u00B9' || stem[3] == '\u00B2' ||
                 stem[3] == '\u00B3');
        }

        // A %NAME% reference expansion left verbatim (unknown
        // variable): name characters between two percent signs.
        private static bool HasUnexpandedVariable(string segment)
        {
            for (int i = 0; i < segment.Length; i++)
            {
                if (segment[i] != '%') continue;
                int close = segment.IndexOf('%', i + 1);
                if (close <= i + 1) continue;
                bool nameOk = true;
                for (int j = i + 1; j < close; j++)
                    if (!char.IsLetterOrDigit(segment[j]) &&
                        segment[j] != '_' && segment[j] != '(' &&
                        segment[j] != ')')
                        nameOk = false;
                if (nameOk) return true;
            }
            return false;
        }

        private static string Combine(string baseDir, string[] parts)
        {
            // No rooted candidate at all: propagate the empty
            // failure instead of manufacturing the relative
            // path "OMNIX" under the Office working directory,
            // where settings/history would never be swept.
            if (baseDir == null || baseDir.Length == 0)
                return string.Empty;
            string result = Path.Combine(baseDir, "OMNIX");
            if (parts != null)
                foreach (string part in parts)
                    if (!string.IsNullOrEmpty(part))
                        result = Path.Combine(result, part);
            return result;
        }
    }
}
