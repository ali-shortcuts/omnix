using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using OMNIX.Core.Diagnostics;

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

        /// <summary>Release family of the running Excel host, set by the
        /// host at startup (major floor first, then refined from
        /// Click-to-Run ProductReleaseIds by the environment self-check).
        /// Defaults to the Office 2013 floor so a formula using a newer
        /// function (XLOOKUP on 2013, TEXTJOIN on 2016, TEXTSPLIT on 2021)
        /// is refused with a fallback hint instead of being written and
        /// showing #NAME?. Catalog-generated formulas are 2013-safe and
        /// never trip this gate.</summary>
        public static OfficeRelease HostRelease = OfficeRelease.Office2013;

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
                // A planted link to a cloud metadata / link-local service
                // is never a legitimate document link; one click would
                // make the browser/Office issue a GET at it.
                if (EndpointPolicy.IsMetadataHost(uri.Host))
                    throw new ArgumentException("Hyperlink url points at a metadata/link-local address, which is never a legitimate document link.");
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
            // Field braces inside a quoted switch argument
            // (DATE \@ "{ INCLUDETEXT ... }") are how a second, nested
            // field would be smuggled past the whitelist; no whitelisted
            // field ever needs a brace.
            if (c.IndexOf('{') >= 0 || c.IndexOf('}') >= 0)
                throw new ArgumentException("Field code must not contain field braces { } (nested fields are refused).");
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
            "CUBERANKEDMEMBER", "CUBESET", "CUBESETCOUNT", "CUBEKPIMEMBER",
            // PY runs Python in Microsoft's cloud; TRANSLATE /
            // DETECTLANGUAGE send cell text to a cloud service;
            // FIELDVALUE reads linked-data-type (Stocks/Geography)
            // values fetched from the network.
            "PY", "TRANSLATE", "DETECTLANGUAGE", "FIELDVALUE",
            // Legacy XLM macro functions: not callable in a plain
            // worksheet formula on modern Excel, but reachable through
            // defined names / older file formats, so never plant them.
            "EVALUATE", "EXEC", "RUN", "GET.CELL", "GET.WORKBOOK",
            "GET.WORKSPACE", "GET.DOCUMENT"
        };

        /// <summary>Word bookmark name rules (Microsoft Learn,
        /// Bookmarks.Add): at most 40 characters, must begin with a
        /// letter, then letters/digits/underscore only. Validated
        /// BEFORE bookmark.add deletes an existing bookmark of the
        /// same name — an invalid name previously destroyed the old
        /// bookmark and then threw.</summary>
        public static string ValidateBookmarkName(string name)
        {
            string n = (name ?? "").Trim();
            if (n.Length == 0 || n.Length > 40 ||
                !char.IsLetter(n[0]) ||
                n.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
                throw new ArgumentException(
                    "Bookmark name must be 1-40 characters, begin with " +
                    "a letter, and contain only letters, digits and " +
                    "underscores.");
            return n;
        }

        /// <summary>Custom data-validation formula: Excel caps
        /// validation Formula1 at 255 characters, far below the cell
        /// formula limit, so a long check must live in a helper cell
        /// and the validation formula only read it.</summary>
        public static string ValidateValidationCustomFormula(string formula)
        {
            string f = ValidateExcelFormula(formula);
            if (f.Length > 255)
                throw new ArgumentException(
                    "validation.custom_formula exceeds Excel's 255-character validation limit; put the long check in a helper cell and validate against it (e.g. =X5=TRUE).");
            return f;
        }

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
            // A drive/UNC path anywhere outside a string literal, incl.
            // hiding behind a doubled apostrophe in a quoted sheet name
            // ('Sheet''C:\evil'!A1) that the quoted-name regex above
            // cannot span. No in-workbook formula needs a backslash or
            // a drive colon outside a literal.
            if (Regex.IsMatch(code, "[A-Za-z]:[\\\\/]") ||
                code.IndexOf("\\\\", StringComparison.Ordinal) >= 0)
                throw new ArgumentException(
                    "Formula contains a file path. OMNIX formulas may reference only sheets in the active workbook.");
            string tooNew = OfficeCompatibility.TooNewFunction(f, HostRelease);
            if (tooNew != null)
                throw new ArgumentException(
                    OfficeCompatibility.FormulaTooNewMessage(false, tooNew, HostRelease) +
                    " Rewrite the formula with functions this Excel has; OMNIX never writes a formula that would show #NAME?.");
            return f;
        }

        // ---- Literal cell text that Excel would re-parse -----------------
        // Assigning a string to Range.Value2 (or splitting text with
        // TextToColumns, or editing a cell with Range.Replace) makes
        // Excel parse it exactly like typed input: "=WEBSERVICE(…)",
        // "+cmd|'/C calc'!A0" (DDE), "-SUM(A1)" and "@SUM(A1)" become
        // live formulas, bypassing ValidateExcelFormula, and "00123" /
        // "2026-01-01" / "TRUE" silently change type. Every OMNIX path
        // that writes a string as literal text must therefore set
        // NumberFormat="@" BEFORE the Value2 assignment (the pattern
        // write_to_cell, sheet.heading and the table builder already
        // use); this predicate identifies the formula-shaped subset for
        // the paths that cannot do that (TextToColumns fields, table
        // column names, find/replace results). Leading whitespace/tab/
        // CR is trimmed first: trim_text can strip it and expose the
        // marker, and CSV-style "\t=…" / "\r=…" prefixes are a known
        // formula-injection smuggling shape.
        public static bool IsFormulaLikeCellText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            int i = 0;
            while (i < text.Length &&
                   (char.IsWhiteSpace(text[i]) || text[i] == '\u00A0' ||
                    text[i] == '\uFEFF'))
                i++;
            if (i >= text.Length) return false;
            char first = text[i];
            return first == '=' || first == '+' || first == '-' || first == '@';
        }

        /// <summary>TextToColumns parses each split field with the
        /// General format, so a field starting with =/+/-/@ would become
        /// a live formula that never passed ValidateExcelFormula (e.g.
        /// the text cell "a,=WEBSERVICE(…)" split on comma). There is no
        /// per-field NumberFormat="@" without also freezing legitimate
        /// number/date conversion for every column, so formula-shaped
        /// fields are refused before anything is written; the user can
        /// insert a real formula through the validated formula path.
        /// Splitting mirrors Excel's double-quote text qualifier
        /// (quoted delimiters do not split, "" is an escaped quote) and
        /// is deliberately conservative: a quoted formula-shaped field
        /// is refused too.</summary>
        public static void RejectFormulaLikeTextToColumnsFields(
            string text, char delimiter)
        {
            if (string.IsNullOrEmpty(text)) return;
            var field = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i <= text.Length; i++)
            {
                char ch = i < text.Length ? text[i] : delimiter;
                if (inQuotes)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"')
                        { field.Append('"'); i++; }
                        else inQuotes = false;
                    }
                    else field.Append(ch);
                    continue;
                }
                if (ch == '"' && field.ToString().Trim().Length == 0)
                { field.Length = 0; inQuotes = true; continue; }
                if (ch == delimiter)
                {
                    if (IsFormulaLikeCellText(field.ToString()))
                        throw new ArgumentException(
                            "range.text_to_columns would turn the field \"" +
                            field.ToString().Trim() + "\" into a live Excel " +
                            "formula. OMNIX formulas go through the validated " +
                            "formula path only; remove or reword that field first.");
                    field.Length = 0;
                    continue;
                }
                field.Append(ch);
            }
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
            // Excel caps validation Formula1 at 255 characters (literal
            // list or range alike); a longer source passed preview and
            // deterministically threw at Apply after confirmation.
            if (s.Length > 255)
                throw new ArgumentException("validation.list source exceeds Excel's 255-character validation limit; put long lists on a sheet and reference the range.");
            foreach (char ch in s)
                if (char.IsControl(ch))
                    throw new ArgumentException("validation.list source contains control characters.");
            if (s[0] != '=')
            {
                // Inline literal lists ride Validation.Add Formula1,
                // which Microsoft caps at 255 characters; a longer
                // list threw inside COM mid-apply. Range sources are
                // the fix (the database compiler already moves long
                // choice lists to a reference sheet).
                if (s.Length > 255)
                    throw new ArgumentException(
                        "validation.list inline list is " + s.Length +
                        " characters; Excel caps it at 255. Fix: put the " +
                        "options in a worksheet range and pass " +
                        "source=Sheet!$A$2:$A$9 instead.");
                // Literal list, stored as text. A leading +/@ or a DDE pipe
                // can be re-interpreted as a formula by Excel.
                if (s[0] == '+' || s[0] == '@' || s[0] == '-' || s.IndexOf('|') >= 0)
                    throw new ArgumentException("validation.list literal list must not start with +/@/- or contain '|'.");
                return s;
            }
            string code = StripStringLiterals(s);
            if (code.IndexOf('(') >= 0)
                throw new ArgumentException("validation.list source must be a plain in-workbook range or named range, not a function call.");
            // Reuse the external-reference checks (formula must start with =).
            ValidateExcelFormula(s);
            // Unquoted sheet names cannot contain spaces or start with a
            // digit in Excel (=My Sheet!A1, =1403!A1 are parse errors);
            // quote them (='My Sheet'!$A$1:$A$9). References must also
            // sit on the grid (XFD1048576), and a named range cannot be
            // an R1C1/A1 look-alike (R1C1, C, R) — all of these passed
            // preview and threw inside Validation.Add at Apply.
            var rangeMatch = Regex.Match(code,
                "^=(('(?:[^']|'')+'|[\\p{L}_][\\p{L}0-9_.]*)!)?" +
                "\\$?([A-Za-z]{1,3})\\$?([1-9][0-9]*)" +
                "(:\\$?([A-Za-z]{1,3})\\$?([1-9][0-9]*))?$");
            if (rangeMatch.Success)
            {
                foreach (int group in new[] { 3, 6 })
                {
                    string column = rangeMatch.Groups[group].Value;
                    string row = rangeMatch.Groups[group + 1].Value;
                    if (column.Length == 0) continue;
                    int columnIndex = 0;
                    foreach (char ch in column.ToUpperInvariant())
                        columnIndex = columnIndex * 26 + (ch - 'A' + 1);
                    long rowIndex;
                    if (columnIndex > 16384 ||
                        !long.TryParse(row, out rowIndex) ||
                        rowIndex > 1048576)
                        throw new ArgumentException("validation.list source range is outside the Excel grid (A1:XFD1048576).");
                }
                return s;
            }
            string name = code.Substring(1);
            if (!Regex.IsMatch(code, "^=[\\p{L}_][\\p{L}0-9_.]*$") ||
                Regex.IsMatch(name, "^[Rr][0-9]+[Cc][0-9]+$") ||
                string.Equals(name, "R", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "C", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Print_Area", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Print_Titles", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "_FilterDatabase", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("validation.list source must be a literal list, an in-workbook range (=Sheet!$A$2:$A$9) or a named range.");
            return s;
        }

        // ---- Find/replace smuggling --------------------------------------
        // Word interprets ^ codes in BOTH find and replacement even with
        // wildcards off: ^c inserts the clipboard contents at every match,
        // ^& re-inserts the match, ^p/^l/^m insert structural marks,
        // ^g/^d match graphics/fields. A model (or injected document
        // text steering it) must not turn a plain-text replace into a
        // clipboard paste or structural edit the preview cannot show.
        // ^^ (a literal caret) stays legal.
        public static void ValidateWordFindReplace(string find, string replace)
        {
            RejectWordCaretCodes(find, "find");
            RejectWordCaretCodes(replace, "replace");
            // Literal structural/bidi characters are the same smuggling
            // as ^p/^c spelled out: a paragraph/cell/section mark or a
            // bidi override in plain-text find/replace must not pass
            // just because it is not caret-coded. Tab stays legal.
            RejectStructuralOrSpoofing(find, "find");
            RejectStructuralOrSpoofing(replace, "replace");
            if ((replace ?? "").Length > 20000)
                throw new ArgumentException(
                    "text.find_replace replace must be at most 20000 characters.");
        }

        private static void RejectStructuralOrSpoofing(string text,
            string argName)
        {
            string s = text ?? "";
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\t') continue;
                if (char.IsControl(c) ||
                    (c >= '\u202A' && c <= '\u202E') ||
                    (c >= '\u2066' && c <= '\u2069') ||
                    c == '\u200E' || c == '\u200F' || c == '\uFEFF' ||
                    c == '\u061C' ||
                    (char.IsHighSurrogate(c) &&
                     (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1]))) ||
                    (char.IsLowSurrogate(c) &&
                     (i == 0 || !char.IsHighSurrogate(s[i - 1]))))
                    throw new ArgumentException(
                        "text.find_replace " + argName + " must be plain text: " +
                        "paragraph/cell/section marks, control and " +
                        "bidi-override characters are refused.");
            }
        }

        private static void RejectWordCaretCodes(string text, string argName)
        {
            string s = text ?? "";
            for (int i = 0; i + 1 < s.Length; i++)
            {
                if (s[i] != '^') continue;
                char next = s[i + 1];
                if (next == '^') { i++; continue; }
                if (char.IsLetter(next) || char.IsDigit(next) ||
                    next == '&' || next == '#' || next == '_' ||
                    next == '$' || next == '+' || next == '~' || next == '-')
                    throw new ArgumentException(
                        "text.find_replace " + argName + " must be plain text: Word ^ codes " +
                        "(^c clipboard, ^& match, ^p paragraph, ^g graphics…) are refused. " +
                        "Use ^^ for a literal caret.");
            }
        }

        // Excel Range.Replace searches formulas by default, so a replace
        // can rewrite a formula into an external one (SUM -> WEBSERVICE)
        // or turn a text cell into a live formula/DDE cell (=…, +cmd|…).
        // The replacement text is therefore held to the same boundary as
        // insert_formula: no leading formula/DDE marker, no blocked
        // function name, no external-ref brackets/pipe/URL/path.
        public static void ValidateExcelFindReplace(string find, string replace)
        {
            string r = (replace ?? "").TrimStart();
            // '-' alone is ordinary text ("- متن"); only a formula-shaped
            // "-2+3" / "-A1" is re-parsed by Excel as a formula.
            bool minusFormula = r.Length > 1 && r[0] == '-' &&
                (char.IsDigit(r[1]) || char.IsLetter(r[1]) || r[1] == '(');
            if (r.Length > 0 && (r[0] == '=' || r[0] == '+' || r[0] == '@' || minusFormula))
            {
                // A full formula replacement is judged as a formula; a
                // bare +/@ DDE shape never is. "-SUM(A1)" is a formula
                // too; only a plain negative number stays legal.
                if (r[0] == '=') ValidateExcelFormula(r);
                else if (r[0] == '-' && Regex.IsMatch(r,
                             @"^-[0-9]+(\.[0-9]*)?([eE][+-]?[0-9]+)?$")) { }
                else throw new ArgumentException(
                    "range.find_replace replacement must not start with +, @ or - (Excel would re-interpret it as a formula/DDE cell).");
            }
            string upper = (replace ?? "").ToUpperInvariant();
            foreach (string fn in BlockedFunctions)
                if (Regex.IsMatch(upper, "(^|[^A-Z0-9_])" + Regex.Escape(fn) + "([^A-Z0-9_]|$)"))
                    throw new ArgumentException(
                        "range.find_replace replacement contains " + fn +
                        "; OMNIX formulas stay inside the active workbook.");
            if ((replace ?? "").IndexOf('|') >= 0 ||
                (replace ?? "").IndexOf('[') >= 0 ||
                upper.IndexOf("HTTP://", StringComparison.Ordinal) >= 0 ||
                upper.IndexOf("HTTPS://", StringComparison.Ordinal) >= 0 ||
                upper.IndexOf("FILE:", StringComparison.Ordinal) >= 0 ||
                Regex.IsMatch(replace ?? "", "[A-Za-z]:[\\\\/]") ||
                (replace ?? "").IndexOf("\\\\", StringComparison.Ordinal) >= 0)
                throw new ArgumentException(
                    "range.find_replace replacement contains an external reference, DDE pipe or file path; replacements stay inside the active workbook.");
        }

        // ---- Excel print header/footer codes ------------------------------
        // PageSetup header/footer strings interpret & codes at print
        // time: &F file name, &[Path] full path, &A sheet name, &P/&N
        // pages, &[Picture] image. Model text must not plant a path
        // disclosure (or picture) into every printed page. Formatting
        // codes (&B &I &U &S, &"font", &Krrggbb colour, &<size>, &&
        // literal ampersand) stay legal.
        public static string ValidateExcelHeaderFooterText(string text)
        {
            string s = text ?? "";
            if (s.Length > 1000)
                throw new ArgumentException("Header/footer text exceeds 1000 characters.");
            foreach (char ch in s)
                if (char.IsControl(ch) && ch != '\n')
                    throw new ArgumentException("Header/footer text contains control characters.");
            for (int i = 0; i + 1 < s.Length; i++)
            {
                if (s[i] != '&') continue;
                char next = s[i + 1];
                if (next == '&' || next == 'B' || next == 'I' || next == 'U' ||
                    next == 'S' || next == 'E' || next == 'X' || next == 'Y' ||
                    char.IsDigit(next))
                { i++; continue; }
                if (next == '"')
                {
                    int close = s.IndexOf('"', i + 2);
                    if (close < 0)
                        throw new ArgumentException("Header/footer font code &\"…\" is unterminated.");
                    i = close;
                    continue;
                }
                if (next == 'K')
                {
                    // &Krrggbb or &Kxx themed colour.
                    int j = i + 2;
                    while (j < s.Length && j < i + 8 &&
                           Uri.IsHexDigit(s[j])) j++;
                    if (j == i + 2)
                        throw new ArgumentException("Header/footer colour code &K needs hex digits.");
                    i = j - 1;
                    continue;
                }
                throw new ArgumentException(
                    "Header/footer text must not contain Excel & codes (&F file, &[Path], &A sheet, &P page, &[Picture]…); " +
                    "only formatting (&B &I &U, &\"font\", &K colour, &size, &&) is allowed.");
            }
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
