#Requires -Version 7.4

<#
.SYNOPSIS
Publishes an isolated TokenUsage.App build for UI proof with a task-owned fixture.

.DESCRIPTION
The fixture folder must hold IsolatedProof.targets. MSBuild imports it after the common targets,
so it can swap app sources for fixture sources. The fixture stays in the task scratch folder.

The script publishes the portable x64 profile with UI test fixtures into -Out, adds the
Windows App Runtime Insights resource, and links -Out\.dotnet to the machine .NET install,
because the portable app host looks for .NET in .dotnet beside the executable.

Remove the .dotnet junction with [IO.Directory]::Delete before any recursive delete of -Out.

.EXAMPLE
pwsh -File scripts\ui-proof.ps1 -Fixture .scratch\my-task\fixture -Out .scratch\my-task\render\ui -Name my-task
#>
param(
    [Parameter(Mandatory)]
    [string] $Fixture,

    [Parameter(Mandatory)]
    [string] $Out,

    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]*$')]
    [string] $Name = 'ui-proof'
)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$project = Join-Path $repoRoot 'src\TokenUsage.App\TokenUsage.App.csproj'
$dotnetRoot = Join-Path $env:ProgramFiles 'dotnet'
$Fixture = [IO.Path]::GetFullPath($Fixture, (Get-Location).Path)
$Out = [IO.Path]::GetFullPath($Out, (Get-Location).Path).TrimEnd('\')
$targets = Join-Path $Fixture 'IsolatedProof.targets'
$dotnetLink = Join-Path $Out '.dotnet'

if (-not (Test-Path -LiteralPath $targets -PathType Leaf)) { throw "The fixture has no IsolatedProof.targets: $Fixture" }
$source = Join-Path $repoRoot 'src'
if ($Out -eq $source -or $Out.StartsWith($source + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw "The output must be outside src: $Out"
}
if (-not (Test-Path -LiteralPath (Join-Path $dotnetRoot 'dotnet.exe'))) { throw "The .NET install was not found: $dotnetRoot" }
if ((Test-Path -LiteralPath $dotnetLink) -and (Get-Item -LiteralPath $dotnetLink -Force).LinkType -ne 'Junction') {
    throw "$dotnetLink exists and is not a junction."
}

Push-Location $repoRoot
try {
    & dotnet publish $project -c Release -p:Platform=x64 -p:PublishProfile=portable-x64 -p:EnableUiTestFixtures=true `
        "-p:BaseOutputPath=bin\$Name\" "-p:IntermediateOutputPath=obj\$Name\" `
        "-p:CustomAfterMicrosoftCommonTargets=$targets" -o $Out
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
}
finally { Pop-Location }

# The component publish omits the runtime resource that AppNotificationManager.Register needs.
# Take it from the restored Windows App SDK runtime, as scripts\release.ps1 does.
$assets = Get-Content -LiteralPath (Join-Path $repoRoot 'src\TokenUsage.App\obj\project.assets.json') -Raw | ConvertFrom-Json
$runtime = @($assets.libraries.PSObject.Properties | Where-Object Name -Like 'Microsoft.WindowsAppSDK.Runtime/*')
if ($runtime.Count -ne 1) { throw 'Expected one restored Windows App SDK runtime.' }
$runtimeMsix = @($assets.packageFolders.PSObject.Properties.Name | ForEach-Object {
    Join-Path $_ ($runtime[0].Value.path + '\tools\MSIX\win10-x64\Microsoft.WindowsAppRuntime.2.msix')
} | Where-Object { Test-Path -LiteralPath $_ })
if ($runtimeMsix.Count -ne 1) { throw 'The restored Windows App SDK runtime package was not found.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($runtimeMsix[0])
try {
    $entry = $archive.GetEntry('Microsoft.WindowsAppRuntime.Insights.Resource.dll')
    if (-not $entry) { throw 'The runtime package has no Insights resource.' }
    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $Out $entry.Name), $true)
}
finally { $archive.Dispose() }

if (-not (Test-Path -LiteralPath $dotnetLink)) {
    New-Item -ItemType Junction -Path $dotnetLink -Target $dotnetRoot | Out-Null
}
$exe = Join-Path $Out 'TokenUsage.App.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "The publish did not create $exe" }
Write-Host "Proof executable: $exe" -ForegroundColor Green
