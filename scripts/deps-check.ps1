# Lists direct package updates for every active project in the solution.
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
$json = dotnet list $solution package --outdated --format json | Out-String
if ($LASTEXITCODE -ne 0) { throw "NuGet dependency check failed with exit code $LASTEXITCODE.`n$json" }
$result = $json | ConvertFrom-Json
if (@($result.projects).Count -ne $projectCount) {
    throw "NuGet reported $(@($result.projects).Count) of $projectCount projects."
}

$pending = @(foreach ($project in $result.projects) {
    foreach ($framework in $project.frameworks) {
        foreach ($package in $framework.topLevelPackages) {
            [pscustomobject]@{
                Project = [System.IO.Path]::GetFullPath($project.path).Substring($root.Length + 1)
                Package = $package.id
                Current = $package.resolvedVersion
                Latest = $package.latestVersion
            }
        }
    }
})
if ($pending.Count -gt 0) {
    $pending | Format-Table -AutoSize | Out-String -Width 240 | Write-Host
    exit 1
}

Write-Host "No direct package updates reported for $projectCount managed projects." -ForegroundColor Green
