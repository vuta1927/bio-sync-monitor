param(
    [string]$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "../.."))
)

$ErrorActionPreference = "Stop"
$testsRoot = Join-Path $RepositoryRoot "tests"
$output = Join-Path $PSScriptRoot "parity-manifest.json"
$existingById = @{}
if (Test-Path -LiteralPath $output) {
    $existing = Get-Content -LiteralPath $output -Raw | ConvertFrom-Json
    foreach ($entry in $existing.tests) {
        $id = if ($entry.id) { $entry.id } else { $entry.source -replace ":\d+::", "::" }
        $existingById[$id] = $entry
    }
}

$entries = foreach ($file in Get-ChildItem -LiteralPath $testsRoot -Filter "*.py" -Recurse) {
    $relativePath = [IO.Path]::GetRelativePath($RepositoryRoot, $file.FullName).Replace("\", "/")
    $lineNumber = 0
    foreach ($line in Get-Content -LiteralPath $file.FullName) {
        $lineNumber++
        if ($line -match "^(?:async )?def (test_[A-Za-z0-9_]+)\(") {
            $name = $Matches[1]
            $className = [IO.Path]::GetFileNameWithoutExtension($file.Name) -replace "^test_", ""
            $id = "${relativePath}::$name"
            $prior = $existingById[$id]
            [ordered]@{
                id = $id
                source = "${relativePath}:${lineNumber}::$name"
                target = "BioQueueMonitor.$className.$name"
                status = if ($prior) { $prior.status } else { "pending" }
                evidence = if ($prior) { $prior.evidence } else { $null }
            }
        }
    }
}

$manifest = [ordered]@{
    schema_version = 1
    generated_from_commit = (git -C $RepositoryRoot rev-parse --short HEAD)
    source_test_count = @($entries).Count
    allowed_statuses = @("pending", "ported", "consolidated", "deviation")
    tests = @($entries)
}

$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $output -Encoding utf8
Write-Output "Wrote $(@($entries).Count) entries to $output"
