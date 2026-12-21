# OMNIX Office search retrieval anti-drift contract.
# Salvaged from audit/feature/office-search-retrieval, adapted to main:
# search lives inside the three shipped host adapters (no decorator layer),
# bounds live in the pure DocumentSearchPolicy, and behavior is covered by
# the deterministic test suite (SalvageTests) instead of a compiled
# acceptance harness. This gate pins the structural invariants.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$failures = New-Object System.Collections.Generic.List[string]

function Read-Repo([string]$relative) {
    $path = Join-Path $root $relative
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        $failures.Add("Missing: $relative")
        return ''
    }
    return Get-Content -LiteralPath $path -Raw -Encoding UTF8
}
function Require([string]$relative,[string]$needle,[string]$reason) {
    $text = Read-Repo $relative
    if ($text.IndexOf($needle,[StringComparison]::Ordinal) -lt 0) {
        $failures.Add("${relative}: missing '$needle' - $reason")
    }
}
function Forbid([string]$relative,[string]$needle,[string]$reason) {
    $text = Read-Repo $relative
    if ($text.IndexOf($needle,[StringComparison]::OrdinalIgnoreCase) -ge 0) {
        $failures.Add("${relative}: forbidden '$needle' - $reason")
    }
}

$contracts = 'src/OMNIX.Core/Context/IHostAdapter.cs'
$tools = 'src/OMNIX.Core/Tools/Tools.cs'
$schemas = 'src/OMNIX.Core/Tools/ToolSchemas.cs'
$policy = 'src/OMNIX.Core/Tools/DocumentSearch.cs'
$executor = 'src/OMNIX.Core/Tools/ToolExecutor.cs'
$excel = 'src/OMNIX.Core/Context/ExcelHostAdapter.cs'
$word = 'src/OMNIX.Core/Context/WordHostAdapter.cs'
$ppt = 'src/OMNIX.Core/Context/PowerPointHostAdapter.cs'
$coreProject = 'src/OMNIX.Core/OMNIX.Core.csproj'
$gateway = 'src/OMNIX.Core/AiGateway/AiGateway.cs'

# Tool stays read-only and crosses the same cancellation/document-scope
# boundary as every other read.
Require $contracts 'IDocumentSearchProvider' 'targeted search must be an explicit optional read capability.'
Require $tools 'public const string SearchDocument = "search_document"' 'search_document must have one canonical tool name.'
Require $tools 'ReadSelection, ReadDocument, ReadPresentation, SearchDocument' 'search_document must be whitelisted with the read tools.'
Require $schemas 'ToolNames.SearchDocument' 'search_document must carry a typed native schema.'
Require $schemas '"max_results"' 'the typed schema must name max_results.'
Require $policy 'QueryMaxChars = 200' 'search query size must be bounded before Office COM.'
Require $policy 'ResultMaxCount = 20' 'search result count must be bounded.'
Require $policy 'ResultDefaultCount = 8' 'search default page must stay 8.'
Require $policy 'OutputMaxChars = 6000' 'model-visible search output must be bounded.'
Require $policy 'EscapeExcelFindText' 'Excel wildcard characters must be escaped for literal search.'
Require $executor 'case ToolNames.SearchDocument:' 'ToolExecutor must own search validation and scope enforcement.'
Require $executor 'adapter as IDocumentSearchProvider' 'search must require a search-capable Office adapter and fail closed otherwise.'
Require $executor 'DocumentSearchPolicy.QueryError(query)' 'the executor must reject empty/overlong queries before COM.'
Require $executor 'UntrustedData.Wrap(' 'search output must remain untrusted Office data.'
Require $executor '"SEARCH_DOCUMENT RESULT", text' 'search output must carry its own untrusted fence label.'
Require $coreProject 'Tools\DocumentSearch.cs' 'the search policy must compile into OMNIX.Core.'

# Native bounded retrieval inside each shipped adapter (no decorator).
Require $excel 'IDocumentSearchProvider' 'Excel adapter must implement search directly.'
Require $excel 'used.Find(' 'Excel retrieval must use native Range.Find.'
Require $excel 'Excel.XlFindLookIn.xlValues' 'Excel must search values.'
Require $excel 'Excel.XlFindLookIn.xlFormulas' 'Excel must search formulas as well as displayed values.'
Require $excel 'EscapeExcelFindText(query)' 'Excel search must escape wildcards for a literal query.'
Require $word 'IDocumentSearchProvider' 'Word adapter must implement search directly.'
Require $word 'Word.WdFindWrap.wdFindStop' 'Word Find must stop rather than wrap forever.'
Require $word 'finder.MatchWildcards = false' 'Word search must not interpret the query as wildcard syntax.'
Require $word 'doc.Range(nextStart, documentEnd)' 'Word search must advance instead of repeatedly matching one range.'
Require $ppt 'IDocumentSearchProvider' 'PowerPoint adapter must implement search directly.'
Require $ppt 'range.Find(query, after,' 'PowerPoint must use TextRange.Find for targeted text retrieval.'
Require $ppt 'shape.HasTable == Office.MsoTriState.msoTrue' 'PowerPoint search must include table cells.'
Require $ppt 'speaker notes' 'PowerPoint search must include speaker notes.'
Require $ppt 'msoGroup' 'PowerPoint search must descend into grouped shapes.'

# Models need to know targeted search exists, or it would rarely be used.
Require $gateway 'search_document {query,max_results}' 'system prompt must advertise targeted document search.'
Require $gateway 'not proof that the whole file was inspected' 'system prompt must not let snippets pose as whole-file proof.'

# No decorator resurrection, no whole-file materialization, no broad OS
# capability entering through retrieval.
Forbid $excel 'SearchableExcelHostAdapter' 'search belongs in the shipped adapter, not a decorator.'
Forbid $word 'SearchableWordHostAdapter' 'search belongs in the shipped adapter, not a decorator.'
Forbid $ppt 'SearchablePowerPointHostAdapter' 'search belongs in the shipped adapter, not a decorator.'
Forbid $policy 'Process.Start' 'document search may not execute processes.'
Forbid $policy 'HttpClient' 'document search must remain local to the active Office host.'

if ($failures.Count -gt 0) {
    Write-Host 'OMNIX OFFICE-SEARCH-RETRIEVAL CONTRACT: FAIL' -ForegroundColor Red
    foreach ($failure in $failures) { Write-Host " - $failure" -ForegroundColor Red }
    exit 1
}
Write-Host 'OMNIX OFFICE-SEARCH-RETRIEVAL-CONTRACT-001: PASS'
Write-Host 'Targeted search remains read-only, bounded, host-native inside the shipped adapters, scope-aware and untrusted-data wrapped.'
exit 0
