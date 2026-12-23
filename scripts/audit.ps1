# Audits every active project for known NuGet vulnerabilities.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root 'TokenUsage.slnx'

if (-not (Test-Path -LiteralPath $solution -PathType Leaf)) {
    throw "Missing solution: $solution"
}

# Packaging tools are PackageReferences in the app and are included here.
[xml] $solutionXml = Get-Content -LiteralPath $solution -Raw
$projectCount = @($solutionXml.SelectNodes('//Project')).Count
if ($projectCount -eq 0) { throw 'No managed projects found in the solution.' }

# One query for the whole solution asks NuGet about each package once.
$json = dotnet list $solution package --vulnerable --include-transitive --format json | Out-String
if ($LASTEXITCODE -ne 0) { throw "NuGet audit failed with exit code $LASTEXITCODE.`n$json" }
$result = $json | ConvertFrom-Json
if (@($result.projects).Count -ne $projectCount) {
    throw "NuGet audited $(@($result.projects).Count) of $projectCount projects."
}

$failed = $false
foreach ($project in $result.projects) {
    $name = [System.IO.Path]::GetFullPath($project.path).Substring($root.Length + 1)
    $vulnerable = @(foreach ($framework in $project.frameworks) {
        @($framework.topLevelPackages) + @($framework.transitivePackages) |
            Where-Object { $_.vulnerabilities }
    })
    if ($vulnerable.Count -gt 0) {
        $failed = $true
        Write-Warning "Vulnerable packages in ${name}:"
        $vulnerable | Select-Object id, resolvedVersion, vulnerabilities | ConvertTo-Json -Depth 6
    } else {
        Write-Host "${name}: no known vulnerable packages."
    }
}
if ($failed) { exit 1 }
Write-Host "NuGet audit passed for $projectCount managed projects." -ForegroundColor Green
