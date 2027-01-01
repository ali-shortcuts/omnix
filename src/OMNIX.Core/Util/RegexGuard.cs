using System;
using System.Text.RegularExpressions;

namespace OMNIX.Core.Util
{
    /// <summary>
    /// Time-boxed regex for untrusted text (model dialect replies,
    /// provider error bodies, long user prompts). A pattern that
    /// backtracks catastrophically on a marker flood must fail
    /// closed (no match / unchanged text) in bounded time instead
    /// of hanging the gateway or Office UI thread (ReDoS).
    /// Legitimate matches finish in well under the cap.
    /// </summary>
    public static class RegexGuard
    {
        public static readonly TimeSpan Timeout =
            TimeSpan.FromMilliseconds(250);

        public static Match Match(string input, string pattern,
            RegexOptions options = RegexOptions.None)
        {
            if (string.IsNullOrEmpty(input)) return System.Text.RegularExpressions.Match.Empty;
            try
            {
                return Regex.Match(input, pattern, options, Timeout);
            }
            catch (RegexMatchTimeoutException)
            {
                return System.Text.RegularExpressions.Match.Empty;
            }
        }

        public static MatchCollection Matches(string input,
            string pattern,
            RegexOptions options = RegexOptions.None)
        {
            // MatchCollection is lazy: enumeration can still throw
            // on timeout, so materialize through a timed Regex and
            // let callers that enumerate inside try/catch, or use
            // MatchList. Kept for API symmetry; prefer MatchList.
            return new Regex(pattern, options, Timeout)
                .Matches(input ?? "");
        }

        public static System.Collections.Generic.List<Match>
            MatchList(string input, string pattern,
                RegexOptions options = RegexOptions.None)
        {
            var list =
                new System.Collections.Generic.List<Match>();
            if (string.IsNullOrEmpty(input)) return list;
            try
            {
                foreach (Match m in new Regex(pattern, options,
                             Timeout).Matches(input))
                    list.Add(m);
            }
            catch (RegexMatchTimeoutException)
            {
                // Fail closed: partial flood matches are not
                // trustworthy protocol.
                list.Clear();
            }
            return list;
        }

        public static bool IsMatch(string input, string pattern,
            RegexOptions options = RegexOptions.None)
        {
            if (string.IsNullOrEmpty(input)) return false;
            try
            {
                return Regex.IsMatch(input, pattern, options,
                    Timeout);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        public static string Replace(string input, string pattern,
            string replacement,
            RegexOptions options = RegexOptions.None)
        {
            if (string.IsNullOrEmpty(input)) return input ?? "";
            try
            {
                return Regex.Replace(input, pattern, replacement,
                    options, Timeout);
            }
            catch (RegexMatchTimeoutException)
            {
                return input;
            }
        }
    }
}
