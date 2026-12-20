using System;
using System.Text;
using System.Text.RegularExpressions;

namespace OMNIX.Core.Security
{
    /// <summary>
    /// Pure (no COM/WPF) safety validation for the few write surfaces where a
    /// model-supplied string could otherwise reach outside the active
    /// document: hyperlink targets, Word field codes, Excel formulas and
    /// list-validation sources. OMNIX policy (docs/CAPABILITY-COVERAGE.md):
    /// no VBA/macros, no shell, no external connections, no mail merge, no
    /// export — a formula or field must not smuggle those back in
    /// (=WEBSERVICE/RTD/DDE/external-workbook refs, INCLUDETEXT/LINK/DDE
    /// fields, file:/ms-* hyperlinks). Every validator throws
    /// ArgumentException with a precise, model-repairable message and is
    /// called both at Prepare (before the user confirms) and at Apply.
    /// Unit-tested off-Windows in tests/OMNIX.DatabaseTests.
    /// </summary>
    public static class OfficeWriteSafety
    {
        public const int MaxHyperlinkChars = 2048;
        public const int MaxFieldCodeChars = 500;
        public const int MaxFormulaChars = 8192; // Excel's own formula limit

        // ---- Hyperlinks -------------------------------------------------
        // Allowed: http/https/mailto and in-document anchors (#Sheet!A1,
        // #bookmark). Everything else (file:, javascript:, vbscript:,
        // data:, ms-officecmd:, UNC, drive paths, protocol-relative //)
        // can launch local files/programs on click and is refused.
        public static string ValidateHyperlinkUrl(string url)
        {
            string u = (url ?? "").Trim();
            if (u.Length == 0)
                throw new ArgumentException("hyperlink.add requires a url (https://…, mailto:… or #anchor).");
            if (u.Length > MaxHyperlinkChars)
                throw new ArgumentException("Hyperlink url exceeds " + MaxHyperlinkChars + " characters.");
            foreach (char ch in u)
                if (char.IsControl(ch) || ch == ' ' || ch == '"' || ch == '<' || ch == '>')
                    throw new ArgumentException("Hyperlink url contains spaces or control characters; percent-encode it.");
            if (u.StartsWith("#", StringComparison.Ordinal))
            {
                if (u.Length < 2)
                    throw new ArgumentException("Hyperlink anchor is empty.");
                // Anchor = bookmark / sheet!cell only. A free-form fragment
                // ("#'C:\\[Book.xlsx]Sheet'!A1", "#file:///…") can smuggle an
                // external-workbook/file reference past the scheme check.
                foreach (char ch in u.Substring(1))
                    if (!char.IsLetterOrDigit(ch) && ch != '_' && ch != '-' && ch != '.' &&
                        ch != '!' && ch != '$' && ch != ':' && ch != '\'')
                        throw new ArgumentException("Hyperlink anchor may contain only a bookmark or sheet!cell reference.");
                return u;
            }
            int colon = u.IndexOf(':');
            if (colon <= 0)
                throw new ArgumentException("Hyperlink url must start with https://, http://, mailto: or # (in-document anchor). Relative and local-file links are not allowed.");
            string scheme = u.Substring(0, colon).ToLowerInvariant();
            if (scheme != "https" && scheme != "http" && scheme != "mailto")
                throw new ArgumentException("Hyperlink scheme '" + scheme + ":' is not allowed; use https://, http://, mailto: or a #anchor. Local files and program links are refused.");
            if (scheme == "mailto")
            {
                // One plain address only: no ?subject=/&cc= header prefill,
                // no extra recipients, no encoded line breaks.
                string address = u.Substring(colon + 1);
                if (!Regex.IsMatch(address,
                        @"^[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}$"))
                    throw new ArgumentException("mailto: hyperlink needs one plain email address (no headers or extra recipients).");
            }
            else
            {
                Uri uri;
                if (!Uri.TryCreate(u, UriKind.Absolute, out uri) || uri.Host.Length == 0)
                    throw new ArgumentException("Hyperlink url is not a valid absolute " + scheme + " URL with a host.");
                if (!string.IsNullOrEmpty(uri.UserInfo))
                    throw new ArgumentException("Hyperlink url must not embed credentials (user:password@host).");
            }
            return u;
        }

        // ---- Word field codes -------------------------------------------
        // Whitelist only: page/date/document-property/sequence/reference
        // fields that read the active document. INCLUDETEXT, LINK,
        // DDE/DDEAUTO, IMPORT, MACROBUTTON, AUTOTEXT and formula (=)
        // fields can pull external files/connections or run macros and
        // are refused by construction (not in the whitelist).
        private static readonly string[] SimpleFields =
        {
            "PAGE", "NUMPAGES", "SECTION", "SECTIONPAGES", "DATE", "TIME",
            "CREATEDATE", "SAVEDATE", "PRINTDATE", "EDITTIME", "TITLE",
            "AUTHOR", "SUBJECT", "KEYWORDS", "COMMENTS", "LASTSAVEDBY",
            "REVNUM", "NUMWORDS", "NUMCHARS", "NUMPARAS"
        };

        public static string ValidateWordFieldCode(string code)
        {
            string c = (code ?? "").Trim();
            if (c.Length == 0)
                throw new ArgumentException("field.insert requires a field code such as PAGE, NUMPAGES, DATE or SEQ Figure.");
            if (c.Length > MaxFieldCodeChars)
                throw new ArgumentException("Field code exceeds " + MaxFieldCodeChars + " characters.");
            foreach (char ch in c)
                if (char.IsControl(ch))
                    throw new ArgumentException("Field code contains control characters.");
            string[] parts = c.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            string head = parts[0].ToUpperInvariant();
            foreach (string simple in SimpleFields)
            {
                if (head != simple) continue;
                // Simple fields take only formatting switches (\@, \*, \#)
                // plus their quoted format argument.
                ValidateSwitches(parts, 1, head);
                return c;
            }
            if (head == "SEQ" || head == "REF" || head == "PAGEREF" || head == "NOTEREF")
            {
                if (parts.Length < 2 || !Regex.IsMatch(parts[1], "^[A-Za-z_][A-Za-z0-9_]*$"))
                    throw new ArgumentException("Field " + head + " needs one identifier/bookmark name (letters, digits, underscore).");
                ValidateSwitches(parts, 2, head);
                return c;
            }
            if (head == "STYLEREF")
            {
                // One style name (quoted or bare) plus switches only; extra
                // bare tokens could smuggle a second field instruction.
                if (!Regex.IsMatch(c,
                        "^STYLEREF\\s+(\"[^\"]+\"|[A-Za-z0-9_]+)(\\s+\\\\[@*#A-Za-z!](\\s+\"[^\"]*\")?)*$",
                        RegexOptions.IgnoreCase))
                    throw new ArgumentException("STYLEREF needs one style name plus switches only, e.g. STYLEREF \"Heading 1\".");
                return c;
            }
            throw new ArgumentException(
                "Field code '" + head + "' is not allowed. OMNIX inserts only document-local fields " +
                "(PAGE, NUMPAGES, DATE, TIME, TITLE, AUTHOR, SEQ <name>, REF <bookmark>, PAGEREF <bookmark>, STYLEREF \"Heading 1\"). " +
                "Fields that read external files/connections or run macros (INCLUDETEXT, LINK, DDE, MACROBUTTON, formula fields) are refused; use hyperlink.add for links and toc.insert for a table of contents.");
        }

        private static void ValidateSwitches(string[] parts, int start, string head)
        {
            bool inQuote = false;
            for (int i = start; i < parts.Length; i++)
            {
                if (inQuote)
                {
                    if (parts[i].EndsWith("\"", StringComparison.Ordinal)) inQuote = false;
                    continue;
                }
                if (Regex.IsMatch(parts[i], "^\\\\[@*#A-Za-z!]$")) continue;
                // Quoted format argument (may contain spaces), only right
                // after a formatting switch.
                if (i > start && parts[i].StartsWith("\"", StringComparison.Ordinal) &&
                    Regex.IsMatch(parts[i - 1], "^\\\\[@*#]$"))
                {
                    inQuote = !(parts[i].Length >= 2 &&
                        parts[i].EndsWith("\"", StringComparison.Ordinal));
                    continue;
                }
                throw new ArgumentException("Field " + head + " takes only formatting switches (\\@, \\*, \\#) and their quoted format.");
            }
            if (inQuote)
                throw new ArgumentException("Field " + head + " has an unterminated quoted format.");
        }

        // ---- Excel formulas ---------------------------------------------
        // Refuse anything that reaches outside the active workbook or the
        // network: external-workbook refs ([Book.xlsx]Sheet!A1, 'C:\…'),
        // DDE ('prog|topic'!item), WEBSERVICE, RTD, IMAGE (fetches a URL),
        // STOCKHISTORY, legacy CALL/REGISTER/SQL.REQUEST, and HYPERLINK()
        // (use the validated hyperlink.add capability instead). Structured
        // table refs (Table1[Amount], Table1[[#Totals],[Amount]]) and
        // string literals containing brackets/URLs stay legal.
        private static readonly string[] BlockedFunctions =
        {
            "WEBSERVICE", "RTD", "IMAGE", "STOCKHISTORY", "HYPERLINK",
            "CALL", "REGISTER", "REGISTER.ID", "SQL.REQUEST",
            // INDIRECT builds its reference dynamically (from a cell or by
            // concatenation), so no literal check can prove it stays in
            // this workbook; CUBE* queries external OLAP connections.
            "INDIRECT",
            "CUBEMEMBER", "CUBEVALUE", "CUBEMEMBERPROPERTY",
            "CUBERANKEDMEMBER", "CUBESET", "CUBESETCOUNT", "CUBEKPIMEMBER"
        };

        public static string ValidateExcelFormula(string formula)
        {
            string f = (formula ?? "").Trim();
            if (f.Length == 0 || f[0] != '=')
                throw new ArgumentException("Formula must begin with '='.");
            if (f.Length > MaxFormulaChars)
                throw new ArgumentException("Formula exceeds " + MaxFormulaChars + " characters.");
            foreach (char ch in f)
                if (char.IsControl(ch) && ch != '\t')
                    throw new ArgumentException("Formula contains control characters.");
            string code = StripStringLiterals(f);
            string upper = code.ToUpperInvariant();

            foreach (string fn in BlockedFunctions)
            {
                // Also catch the stored future-function spelling
                // _xlfn.WEBSERVICE( / _xlfn._xlws.IMAGE( that Excel writes
                // for newer functions in older file formats.
                if (Regex.IsMatch(upper, "(^|[^A-Z0-9_])(_XLFN\\.(_XLWS\\.)?)?" + Regex.Escape(fn) + "\\s*\\("))
                    throw new ArgumentException(
                        "Formula function " + fn + " is not allowed: OMNIX formulas stay inside the active workbook " +
                        "(no web/external data, no planted hyperlinks). Use hyperlink.add for a link.");
            }
            // External workbook reference: [Book.xlsx]Sheet!A1 or '[Book]Sheet'!A1.
            // A structured ref's [Column] is never followed by Sheet! and
            // never contains a workbook extension.
            if (Regex.IsMatch(code, "\\[[^\\]]*\\.(xlsx|xlsm|xlsb|xls|csv)\\]", RegexOptions.IgnoreCase) ||
                // [Book]Sheet!A1 with any (incl. Persian) sheet name, and
                // [Book]DefinedName: a bracket group that is not a
                // structured-ref column (those follow a table name).
                Regex.IsMatch(code, "(^|[^A-Za-z0-9_\\]])\\[[^\\]]+\\]\\s*('[^']*'|[^\\s!\\(\\),;]+)?\\s*!") ||
                Regex.IsMatch(code, "(^|[^A-Za-z0-9_\\]])\\[[^\\]]+\\][A-Za-z_\\u0080-\\uFFFF]"))
                throw new ArgumentException(
                    "Formula references another workbook ([Book]Sheet!…). OMNIX formulas may reference only sheets in the active workbook; copy the data in first.");
            // Quoted sheet name carrying a path / DDE topic: 'C:\dir\[b]S'!A1, 'prog|topic'!item.
            if (Regex.IsMatch(code, "'[^']*(\\\\|/|:|\\|)[^']*'\\s*!") ||
                code.IndexOf('|') >= 0)
                throw new ArgumentException(
                    "Formula contains a file path or DDE reference. OMNIX formulas may reference only sheets in the active workbook.");
            if (upper.IndexOf("HTTP://", StringComparison.Ordinal) >= 0 ||
                upper.IndexOf("HTTPS://", StringComparison.Ordinal) >= 0 ||
                upper.IndexOf("FILE:", StringComparison.Ordinal) >= 0)
                throw new ArgumentException(
                    "Formula contains a URL/file reference outside a string literal. OMNIX formulas stay inside the active workbook.");
            return f;
        }

        // ---- List-validation source --------------------------------------
        // Allowed: literal list ("a,b,c") or an in-workbook range
        // (=Sheet!$A$1:$A$9, =$A$1:$A$9, =NamedRange). External refs and
        // function calls (INDIRECT/OFFSET tricks) are refused.
        public static string ValidateValidationListSource(string source)
        {
            string s = (source ?? "").Trim();
            if (s.Length == 0)
                throw new ArgumentException("validation.list requires a source: a literal list like \"a,b,c\" or an in-workbook range like =Lists!$A$2:$A$9.");
            if (s.Length > 1000)
                throw new ArgumentException("validation.list source exceeds 1000 characters.");
            foreach (char ch in s)
                if (char.IsControl(ch))
                    throw new ArgumentException("validation.list source contains control characters.");
            if (s[0] != '=')
            {
                // Literal list, stored as text. A leading +/@ or a DDE pipe
                // can be re-interpreted as a formula by Excel.
                if (s[0] == '+' || s[0] == '@' || s.IndexOf('|') >= 0)
                    throw new ArgumentException("validation.list literal list must not start with +/@ or contain '|'.");
                return s;
            }
            string code = StripStringLiterals(s);
            if (code.IndexOf('(') >= 0)
                throw new ArgumentException("validation.list source must be a plain in-workbook range or named range, not a function call.");
            // Reuse the external-reference checks (formula must start with =).
            ValidateExcelFormula(s);
            if (!Regex.IsMatch(code, "^=(('[^']+'|[\\p{L}0-9_ .]+)!)?\\$?[A-Za-z]{1,3}\\$?[1-9][0-9]*(:\\$?[A-Za-z]{1,3}\\$?[1-9][0-9]*)?$") &&
                !Regex.IsMatch(code, "^=[\\p{L}_][\\p{L}0-9_.]*$"))
                throw new ArgumentException("validation.list source must be a literal list, an in-workbook range (=Sheet!$A$2:$A$9) or a named range.");
            return s;
        }

        /// <summary>Replace "..." string literals (with "" escapes) by ""
        /// so bracket/URL text inside a literal is not mistaken for code.</summary>
        private static string StripStringLiterals(string text)
        {
            var sb = new StringBuilder(text.Length);
            bool inString = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '"')
                {
                    if (inString && i + 1 < text.Length && text[i + 1] == '"') { i++; continue; }
                    inString = !inString;
                    sb.Append('"');
                    continue;
                }
                if (!inString) sb.Append(ch);
            }
            return sb.ToString();
        }
    }
}
