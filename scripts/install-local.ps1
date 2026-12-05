#Requires -Version 7.6

<#
.SYNOPSIS
Replaces the registered local TokenUsage package with an MSIX build and keeps the user's data.

.DESCRIPTION
The script reads the MSIX, stages it into .local\install-<Name>-<version>\AppX, checks the
payload hashes, and backs up LocalState to %LOCALAPPDATA%\TokenUsage\Backups\<Name>-<version>.
Then it stops the processes that run from the registered layout, registers the new layout, and
checks the databases, the app start, and `tokenusage report`. If a step after the stop fails,
it registers the previous layout again.

After success it keeps only the new and the previous .local\install-* layout and the two newest
backup folders. It never deletes the layout that Get-AppxPackage reports as InstallLocation.

The package version comes from the MSIX manifest. When that version is not higher than the
registered version, the staged manifest gets the registered version plus one revision, because
Windows does not register the same or a lower version over an existing layout.

Use -WhatIf to print the plan without changes.

.EXAMPLE
pwsh -File scripts\install-local.ps1 -Msix src\TokenUsage.Package\AppPackages\TokenUsage.Package_0.0.1.0_x64_Test\TokenUsage.Package_0.0.1.0_x64.msix -WhatIf
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [string] $Msix,

    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]*$')]
    [string] $Name = 'local'
)

$ErrorActionPreference = 'Stop'
$packageName = 'GVASTETHECREATOR.TokenUsage'
$repoRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$localRoot = Join-Path $repoRoot '.local'
$backupRoot = Join-Path $env:LOCALAPPDATA 'TokenUsage\Backups'
$backupsToKeep = 2
Add-Type -AssemblyName System.IO.Compression.FileSystem
# -WhatIf only prints the plan below. Clear the preference so modules do not report their own setup.
$planOnly = [bool] $WhatIfPreference
$WhatIfPreference = $false

function Write-Step([string] $Text) { Write-Host "==> $Text" -ForegroundColor Cyan }

function Test-IsInside([string] $Path, [string] $Root) {
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    $parent = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    return $full.StartsWith($parent, [StringComparison]::OrdinalIgnoreCase)
}

function Format-Size([long] $Bytes) { '{0:N2} GB' -f ($Bytes / 1GB) }

function Read-MsixManifest([string] $Path) {
    $archive = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $entry = $archive.GetEntry('AppxManifest.xml')
        if (-not $entry) { throw "The MSIX has no AppxManifest.xml: $Path" }
        $reader = [IO.StreamReader]::new($entry.Open())
        try { $xml = [xml]::new(); $xml.LoadXml($reader.ReadToEnd()) } finally { $reader.Dispose() }
        return , $xml
    }
    finally { $archive.Dispose() }
}

function Get-MakeAppx {
    $assetsPath = Join-Path $repoRoot 'src\TokenUsage.App\obj\project.assets.json'
    if (-not (Test-Path -LiteralPath $assetsPath)) {
        throw "makeappx.exe comes from the restored app project. Build the MSIX with scripts\package.ps1 first. Missing: $assetsPath"
    }
    $assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json
    $library = @($assets.libraries.PSObject.Properties | Where-Object Name -Like 'Microsoft.Windows.SDK.BuildTools/*')
    if ($library.Count -ne 1) { throw 'Expected one restored Microsoft.Windows.SDK.BuildTools package.' }
    $tools = @(foreach ($folder in $assets.packageFolders.PSObject.Properties.Name) {
        $bin = Join-Path $folder ($library[0].Value.path + '\bin')
        if (Test-Path -LiteralPath $bin) { Get-ChildItem -Path (Join-Path $bin '*\x64\makeappx.exe') -File }
    })
    if ($tools.Count -ne 1) { throw 'Expected one restored x64 makeappx.exe.' }
    return $tools[0].FullName
}

function Get-LocalStateFiles([string] $LocalState) {
    $links = @(Get-ChildItem -LiteralPath $LocalState -Recurse -Force -Attributes ReparsePoint)
    if ($links) { throw "LocalState contains a link; refusing to back it up: $($links[0].FullName)" }
    # SQLite backups include the -wal content. Temporary files are partial writes.
    Get-ChildItem -LiteralPath $LocalState -Recurse -File -Force |
        Where-Object { $_.Name -notmatch '-(wal|shm)$' -and $_.Extension -ne '.tmp' }
}

function Test-SqliteFile([string] $Path) {
    $stream = [IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite, Delete')
    try { $header = [byte[]]::new(16); $read = $stream.Read($header, 0, 16) } finally { $stream.Dispose() }
    return $read -eq 16 -and [Text.Encoding]::ASCII.GetString($header) -eq "SQLite format 3`0"
}

function Import-Sqlite([string] $Directory) {
    # Use the SQLite build that ships with the registered app.
    if ('Microsoft.Data.Sqlite.SqliteConnection' -as [type]) { return }
    $native = Join-Path $Directory 'e_sqlite3.dll'
    $assemblies = @('SQLitePCLRaw.core', 'SQLitePCLRaw.provider.e_sqlite3', 'SQLitePCLRaw.batteries_v2', 'Microsoft.Data.Sqlite')
    foreach ($file in @($native) + @($assemblies | ForEach-Object { Join-Path $Directory "$_.dll" })) {
        if (-not (Test-Path -LiteralPath $file)) { throw "The registered layout has no SQLite library: $file" }
    }
    [void][Runtime.InteropServices.NativeLibrary]::Load($native)
    foreach ($assembly in $assemblies) { Add-Type -LiteralPath (Join-Path $Directory "$assembly.dll") }
    ('SQLitePCL.Batteries_V2' -as [type])::Init()
}

function Open-Sqlite([string] $Path, [switch] $ReadOnly) {
    $builder = New-Object Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
    $builder.DataSource = $Path
    $builder.Mode = if ($ReadOnly) { 'ReadOnly' } else { 'ReadWriteCreate' }
    $builder.Pooling = $false
    $connection = New-Object Microsoft.Data.Sqlite.SqliteConnection $builder.ToString()
    $connection.Open()
    return $connection
}

function Get-SqliteScalar($Connection, [string] $Sql) {
    $command = $Connection.CreateCommand()
    try {
        $command.CommandText = $Sql
        $command.CommandTimeout = 900
        return $command.ExecuteScalar()
    }
    finally { $command.Dispose() }
}

function Get-UsageEventCount([string] $Database) {
    if (-not (Test-Path -LiteralPath $Database)) { throw "The usage database is missing: $Database" }
    $connection = Open-Sqlite $Database -ReadOnly
    try { return [long](Get-SqliteScalar $connection 'SELECT COUNT(*) FROM usage_event') } finally { $connection.Dispose() }
}

function Backup-LocalState([string] $LocalState, [string] $Target, [hashtable] $Details) {
    $entries = [Collections.Generic.List[object]]::new()
    foreach ($file in Get-LocalStateFiles $LocalState) {
        $relative = [IO.Path]::GetRelativePath($LocalState, $file.FullName)
        $destination = Join-Path $Target "LocalState\$relative"
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
        $isDatabase = Test-SqliteFile $file.FullName
        if ($isDatabase) {
            # The SQLite backup API copies a consistent snapshot, including the -wal content.
            $source = Open-Sqlite $file.FullName -ReadOnly
            $copy = Open-Sqlite $destination
            try {
                $source.BackupDatabase($copy)
                [void](Get-SqliteScalar $copy 'PRAGMA journal_mode=DELETE')
                $check = Get-SqliteScalar $copy 'PRAGMA integrity_check'
            }
            finally { $copy.Dispose(); $source.Dispose() }
            if ($check -ne 'ok') { throw "The backup of $relative failed integrity_check: $check" }
        }
        else {
            $before = Get-Item -LiteralPath $file.FullName -Force
            Copy-Item -LiteralPath $file.FullName -Destination $destination
            $after = Get-Item -LiteralPath $file.FullName -Force
            if ($before.Length -ne $after.Length -or $before.LastWriteTimeUtc -ne $after.LastWriteTimeUtc) {
                throw "$relative changed during the backup. Run the install again."
            }
        }
        $entries.Add([ordered]@{ path = $relative; database = $isDatabase; bytes = (Get-Item -LiteralPath $destination).Length })
    }
    $events = Get-UsageEventCount (Join-Path $Target 'LocalState\scanner\usage.v1.db')
    $summary = [ordered]@{
        createdAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
        localState = $LocalState
        usageEvents = $events
        files = $entries
    }
    foreach ($key in $Details.Keys) { $summary[$key] = $Details[$key] }
    $summary | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $Target 'manifest.json') -Encoding utf8
    Write-Host ("Backed up {0} files ({1} databases), {2} usage events." -f $entries.Count, @($entries | Where-Object database).Count, $events)
    return $events
}

function Test-Payload([string] $MsixPath, [xml] $Manifest, [string] $Layout, [string] $Version) {
    $expectedManifest = $Manifest.Clone()
    $expectedManifest.Package.Identity.SetAttribute('Version', $Version)
    $archive = [IO.Compression.ZipFile]::OpenRead($MsixPath)
    try {
        $verified = 0
        foreach ($entry in $archive.Entries) {
            if ($entry.FullName.EndsWith('/') -or $entry.FullName -eq '[Content_Types].xml') { continue }
            $relative = [Uri]::UnescapeDataString($entry.FullName)
            $path = [IO.Path]::GetFullPath((Join-Path $Layout $relative))
            if (-not (Test-IsInside $path $Layout)) { throw "The MSIX has an unexpected path: $relative" }
            if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "The staged layout is missing $relative." }
            if ($relative -eq 'AppxManifest.xml') {
                $staged = [xml]::new()
                $staged.Load($path)
                if ($staged.DocumentElement.OuterXml -ne $expectedManifest.DocumentElement.OuterXml) {
                    throw 'The staged manifest differs from the MSIX beyond Identity Version.'
                }
                continue
            }
            $packaged = $entry.Open()
            try { $expected = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($packaged)) } finally { $packaged.Dispose() }
            $actual = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
            if ($actual -ne $expected) { throw "Payload hash mismatch: $relative" }
            $verified++
        }
        return $verified
    }
    finally { $archive.Dispose() }
}

function Assert-SelfContained([string] $Layout) {
    foreach ($entry in @(@{ Folder = 'TokenUsage.App'; Name = 'TokenUsage.App' }, @{ Folder = 'TokenUsage.Cli'; Name = 'tokenusage' })) {
        $directory = Join-Path $Layout $entry.Folder
        $runtime = Get-Content -LiteralPath (Join-Path $directory "$($entry.Name).runtimeconfig.json") -Raw | ConvertFrom-Json
        if ('Microsoft.NETCore.App' -notin $runtime.runtimeOptions.includedFrameworks.name) {
            throw "$($entry.Name) is not self-contained. Build the MSIX with scripts\package.ps1."
        }
        foreach ($file in @('hostfxr.dll', 'coreclr.dll')) {
            if (-not (Test-Path -LiteralPath (Join-Path $directory $file))) { throw "$($entry.Name) is missing $file." }
        }
    }
}

function Get-LayoutProcesses([string] $Layout) {
    @(Get-Process | Where-Object { $_.Path -and (Test-IsInside $_.Path $Layout) })
}

function Stop-LayoutProcesses([string] $Layout) {
    foreach ($process in Get-LayoutProcesses $Layout) {
        Write-Host "Stopping $($process.ProcessName) ($($process.Id))"
        $process | Stop-Process -Force
    }
    $deadline = (Get-Date).AddSeconds(15)
    while (Get-LayoutProcesses $Layout) {
        if ((Get-Date) -gt $deadline) { throw "TokenUsage processes from $Layout are still running." }
        Start-Sleep -Milliseconds 250
    }
}

function Register-Layout([string] $Layout, [switch] $AllowDowngrade) {
    $arguments = @{ Path = (Join-Path $Layout 'AppxManifest.xml'); Register = $true; ForceTargetApplicationShutdown = $true }
    if ($AllowDowngrade) { $arguments.ForceUpdateFromAnyVersion = $true }
    Add-AppxPackage @arguments
    $package = Get-AppxPackage -Name $packageName
    if (-not $package -or $package.InstallLocation -ne $Layout) { throw "Windows did not register $Layout." }
    return $package
}

function Test-LiveData([string] $LocalState, [long] $BaselineEvents) {
    $databases = @(Get-LocalStateFiles $LocalState | Where-Object { Test-SqliteFile $_.FullName })
    foreach ($database in $databases) {
        $connection = Open-Sqlite $database.FullName -ReadOnly
        try { $check = Get-SqliteScalar $connection 'PRAGMA integrity_check' } finally { $connection.Dispose() }
        if ($check -ne 'ok') { throw "integrity_check failed for $($database.FullName): $check" }
    }
    $events = Get-UsageEventCount (Join-Path $LocalState 'scanner\usage.v1.db')
    if ($events -lt $BaselineEvents) { throw "usage_event dropped from $BaselineEvents to $events." }
    Write-Host "integrity_check ok on $($databases.Count) databases; usage events $BaselineEvents -> $events."
}

function Start-InstalledApp($Package, [string] $ApplicationId, [string] $Executable) {
    if (-not ('TokenUsageActivation' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

[ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ITokenUsageActivationManager {
    [PreserveSig]
    int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
        [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options, out uint processId);
}

public static class TokenUsageActivation {
    public static uint Launch(string appId) {
        var type = Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"), true);
        object manager = Activator.CreateInstance(type);
        try {
            int result = ((ITokenUsageActivationManager)manager).ActivateApplication(appId, null, 0, out uint processId);
            Marshal.ThrowExceptionForHR(result);
            return processId;
        }
        finally { Marshal.ReleaseComObject(manager); }
    }
}
'@
    }
    $started = Get-Date
    $expectedPath = Join-Path $Package.InstallLocation $Executable
    $processId = [TokenUsageActivation]::Launch("$($Package.PackageFamilyName)!$ApplicationId")
    $deadline = (Get-Date).AddSeconds(75)
    while ($true) {
        $process = Get-Process -Id $processId
        if ($process.Path -ne $expectedPath) { throw "Windows started an unexpected executable: $($process.Path)" }
        $modules = @($process.Modules.ModuleName)
        if ('coreclr.dll' -in $modules -and 'Microsoft.UI.Xaml.dll' -in $modules -and $process.Responding) { break }
        if ((Get-Date) -gt $deadline) { throw 'The app did not load .NET and WinUI within 75 seconds.' }
        Start-Sleep -Seconds 2
    }
    Start-Sleep -Seconds 5
    $process = Get-Process -Id $processId
    if (-not $process.Responding) { throw 'The app stopped responding after start.' }
    try {
        $crashes = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $started; Id = 1000, 1001, 1026 } |
            Where-Object Message -Match 'TokenUsage\.App\.exe|GVASTETHECREATOR\.TokenUsage')
    }
    catch {
        if ($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound*') { throw }
        $crashes = @()
    }
    if ($crashes) { throw "Windows recorded an app error after start: $($crashes[0].Message)" }
    Write-Host "App is running from $expectedPath (process $processId)."
}

function Test-CliReport {
    $alias = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\tokenusage.exe'
    if (-not (Test-Path -LiteralPath $alias)) { throw "The tokenusage CLI alias is missing: $alias" }
    $text = (& $alias report --days 7 --format json) -join "`n"
    if ($LASTEXITCODE -ne 0) { throw "tokenusage report failed with exit code $LASTEXITCODE." }
    $null = $text | ConvertFrom-Json
    if ($text -notmatch 'tokenusage\.report\.v1') { throw 'tokenusage report did not return the tokenusage.report.v1 schema.' }
    Write-Host 'tokenusage report returned a valid tokenusage.report.v1 report.'
}

function Get-RetentionPlan([string[]] $KeepLayouts, [string] $NewBackup) {
    $registered = (Get-AppxPackage -Name $packageName).InstallLocation
    $keep = @($KeepLayouts + $registered | Where-Object { $_ })
    $layouts = @()
    if (Test-Path -LiteralPath $localRoot) {
        $layouts = @(Get-ChildItem -LiteralPath $localRoot -Directory -Filter 'install-*' | Where-Object {
            $folder = $_.FullName
            -not ($keep | Where-Object { $_ -eq $folder -or (Test-IsInside $_ $folder) })
        })
    }
    $backups = @()
    if (Test-Path -LiteralPath $backupRoot) {
        $backups = @(Get-ChildItem -LiteralPath $backupRoot -Directory | Where-Object FullName -NE $NewBackup |
            Sort-Object CreationTimeUtc -Descending | Select-Object -Skip ($backupsToKeep - 1))
    }
    return [pscustomobject]@{ Layouts = $layouts; Backups = $backups }
}

function Remove-OwnedFolder([string] $Path) {
    $registered = (Get-AppxPackage -Name $packageName).InstallLocation
    if ($registered -and ($registered -eq $Path -or (Test-IsInside $registered $Path))) {
        throw "Refusing to delete the registered layout: $Path"
    }
    $root = Get-Item -LiteralPath $Path -Force
    $links = @(Get-ChildItem -LiteralPath $Path -Recurse -Force -Attributes ReparsePoint)
    if (($root.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $links) {
        throw "Refusing to delete a folder that contains links: $Path"
    }
    Remove-Item -LiteralPath $Path -Recurse -Force
}

# Read the inputs and the registered state. Nothing changes in this part.
if (-not (Test-Path -LiteralPath $Msix -PathType Leaf)) { throw "The MSIX was not found: $Msix" }
$msixPath = (Resolve-Path -LiteralPath $Msix).Path
$manifest = Read-MsixManifest $msixPath
$identity = $manifest.Package.Identity
$current = @(Get-AppxPackage -Name $packageName)
if ($current.Count -ne 1) {
    throw "Expected one registered $packageName package, found $($current.Count). This script replaces an existing local registration."
}
$current = $current[0]
if ($identity.Name -ne $current.Name -or $identity.Publisher -ne $current.Publisher -or $identity.ProcessorArchitecture -ne $current.Architecture) {
    throw "The MSIX identity ($($identity.Name), $($identity.Publisher), $($identity.ProcessorArchitecture)) does not match the registered package, so LocalState would not carry over."
}
if (-not $current.IsDevelopmentMode) {
    throw 'The registered package was not registered from a local layout, so a rollback would not be possible.'
}
$previousLayout = $current.InstallLocation
$msixVersion = [version] $identity.Version
$registeredVersion = [version] $current.Version
if ($msixVersion -gt $registeredVersion) {
    $version = $msixVersion
}
elseif ($registeredVersion.Revision -lt 65535) {
    $version = [version]::new($registeredVersion.Major, $registeredVersion.Minor, $registeredVersion.Build, $registeredVersion.Revision + 1)
}
else {
    throw "The registered version $registeredVersion has no free revision. Raise the version in Package.appxmanifest."
}
$label = "$Name-$version"
$layoutRoot = Join-Path $localRoot "install-$label"
$layout = Join-Path $layoutRoot 'AppX'
$backup = Join-Path $backupRoot $label
$localState = Join-Path $env:LOCALAPPDATA "Packages\$($current.PackageFamilyName)\LocalState"
if (Test-Path -LiteralPath $layoutRoot) { throw "The layout folder already exists: $layoutRoot. Use another -Name." }
if (Test-Path -LiteralPath $backup) { throw "The backup folder already exists: $backup. Use another -Name." }
if (-not (Test-Path -LiteralPath $localState)) { throw "LocalState was not found: $localState" }

foreach ($dependency in $manifest.Package.Dependencies.PackageDependency) {
    $installed = @(Get-AppxPackage -Name $dependency.Name | Where-Object {
        $_.Publisher -eq $dependency.Publisher -and $_.Version -ge [version] $dependency.MinVersion -and $_.Architecture -eq $current.Architecture
    })
    if (-not $installed) { throw "Install the package dependency first: $($dependency.Name) $($dependency.MinVersion)" }
}
$application = @($manifest.Package.Applications.Application | Where-Object Executable -Like '*\TokenUsage.App.exe')
if ($application.Count -ne 1) { throw 'The MSIX manifest must have one TokenUsage.App application.' }
$makeAppx = Get-MakeAppx

$stateFiles = @(Get-LocalStateFiles $localState)
$stateDatabases = @($stateFiles | Where-Object { Test-SqliteFile $_.FullName })
$stateBytes = [long](Get-ChildItem -LiteralPath $localState -Recurse -File -Force | Measure-Object Length -Sum).Sum
$archive = [IO.Compression.ZipFile]::OpenRead($msixPath)
try { $payloadBytes = [long]($archive.Entries | Measure-Object Length -Sum).Sum } finally { $archive.Dispose() }
$needs = @{}
foreach ($item in @(@{ Path = $backupRoot; Bytes = $stateBytes }, @{ Path = $localRoot; Bytes = $payloadBytes })) {
    $drive = [IO.Path]::GetPathRoot([IO.Path]::GetFullPath($item.Path))
    $needs[$drive] = [long]$needs[$drive] + $item.Bytes + [Math]::Max([long]($item.Bytes / 10), 256MB)
}
$spaceLines = foreach ($drive in $needs.Keys) {
    $free = [IO.DriveInfo]::new($drive).AvailableFreeSpace
    if ($free -lt $needs[$drive]) {
        throw "Not enough free space on $drive. Need $(Format-Size $needs[$drive]), have $(Format-Size $free)."
    }
    "$drive needs $(Format-Size $needs[$drive]), has $(Format-Size $free)"
}
$running = Get-LayoutProcesses $previousLayout
$retention = Get-RetentionPlan @($layoutRoot, $previousLayout) $backup

Write-Host 'Install plan' -ForegroundColor Cyan
Write-Host "  MSIX:        $msixPath"
Write-Host "  SHA256:      $((Get-FileHash -LiteralPath $msixPath -Algorithm SHA256).Hash)"
Write-Host "  Version:     MSIX $msixVersion, registered $registeredVersion, install as $version"
Write-Host "  Registered:  $($current.PackageFullName)"
Write-Host "               $previousLayout"
Write-Host "  1. Stage:    $layout (payload $(Format-Size $payloadBytes), then check payload hashes)"
Write-Host "  2. Back up:  $($stateFiles.Count) files, $($stateDatabases.Count) SQLite databases ($(Format-Size $stateBytes))"
Write-Host "               from $localState"
Write-Host "               to   $backup"
Write-Host "  Free space:  $($spaceLines -join '; ')"
if ($running) {
    Write-Host '  3. Stop:     ' -NoNewline
    Write-Host (($running | ForEach-Object { "$($_.ProcessName) ($($_.Id))" }) -join ', ')
}
else { Write-Host '  3. Stop:     no process runs from the registered layout' }
Write-Host "  4. Register: Add-AppxPackage -Register $layout\AppxManifest.xml"
Write-Host "  5. Verify:   integrity_check on every database, usage_event count >= backup, app start, tokenusage report"
Write-Host "  On failure:  register $previousLayout again"
Write-Host "  6. Retain:   layouts $layoutRoot and $(Split-Path -Parent $previousLayout)"
foreach ($folder in $retention.Layouts) { Write-Host "               remove $($folder.FullName)" }
Write-Host "               backups: the new one and the newest existing one"
foreach ($folder in $retention.Backups) { Write-Host "               remove $($folder.FullName)" }

if ($planOnly) {
    Write-Host 'WhatIf: no changes were made.' -ForegroundColor Yellow
    return
}

# Stage and back up. A failure here leaves the registration untouched.
try {
    Write-Step "Stage $layout"
    New-Item -ItemType Directory -Path $layoutRoot | Out-Null
    $unpackLog = & $makeAppx unpack /p $msixPath /d $layout 2>&1
    if ($LASTEXITCODE -ne 0) {
        $unpackLog | Select-Object -Last 20 | ForEach-Object { Write-Host $_ }
        throw "makeappx unpack failed with exit code $LASTEXITCODE."
    }
    $stagedManifestPath = Join-Path $layout 'AppxManifest.xml'
    $stagedManifest = [xml]::new()
    $stagedManifest.PreserveWhitespace = $true
    $stagedManifest.Load($stagedManifestPath)
    $stagedManifest.Package.Identity.SetAttribute('Version', $version.ToString())
    $stagedManifest.Save($stagedManifestPath)
    Assert-SelfContained $layout
    $verifiedFiles = Test-Payload $msixPath $manifest $layout $version.ToString()
    Write-Host "Payload hashes match for $verifiedFiles files."

    Write-Step "Back up LocalState to $backup"
    Import-Sqlite (Join-Path $previousLayout 'TokenUsage.Cli')
    $baselineEvents = Backup-LocalState $localState $backup @{
        msix = $msixPath
        previousPackage = $current.PackageFullName
        previousLayout = $previousLayout
        newVersion = $version.ToString()
    }
}
catch {
    $failure = $_
    Write-Host "Install failed before any change to the registration: $failure" -ForegroundColor Red
    foreach ($folder in @($layoutRoot, $backup)) {
        if (Test-Path -LiteralPath $folder) {
            Write-Host "Removing $folder (created by this run)"
            Remove-OwnedFolder $folder
        }
    }
    throw $failure
}

# Replace the registration. A failure here registers the previous layout again.
try {
    $now = Get-AppxPackage -Name $packageName
    if ($now.PackageFullName -ne $current.PackageFullName -or $now.InstallLocation -ne $previousLayout) {
        throw 'The registered package changed while this script ran.'
    }
    Write-Step 'Stop TokenUsage processes from the registered layout'
    Stop-LayoutProcesses $previousLayout
    Write-Step "Register $layout"
    $installed = Register-Layout $layout
    if ($installed.Version -ne $version -or $installed.PackageFamilyName -ne $current.PackageFamilyName) {
        throw "Windows registered $($installed.PackageFullName), not version $version."
    }
    Write-Step 'Check databases'
    Test-LiveData $localState $baselineEvents
    Write-Step 'Start the app'
    Start-InstalledApp $installed $application[0].Id $application[0].Executable
    Write-Step 'Run tokenusage report'
    Test-CliReport
}
catch {
    $failure = $_
    Write-Host "Install failed: $failure" -ForegroundColor Red
    $now = Get-AppxPackage -Name $packageName
    if ($now -and $now.InstallLocation -eq $previousLayout) {
        Write-Host "The previous layout is still registered: $previousLayout" -ForegroundColor Yellow
    }
    else {
        Write-Host "Rolling back: registering $previousLayout again." -ForegroundColor Yellow
        try {
            $null = Register-Layout $previousLayout -AllowDowngrade
            Write-Host "Rolled back to $($current.PackageFullName) at $previousLayout." -ForegroundColor Yellow
        }
        catch {
            Write-Host "Rollback failed: $_" -ForegroundColor Red
            Write-Host "Register it by hand: Add-AppxPackage -Register '$previousLayout\AppxManifest.xml' -ForceUpdateFromAnyVersion" -ForegroundColor Red
        }
    }
    Write-Host "LocalState was not restored. Its backup is at $backup."
    Write-Host "The new layout stays at $layoutRoot. Start TokenUsage from the Start menu if it is not running."
    throw $failure
}

Write-Step 'Apply retention'
$retention = Get-RetentionPlan @($layoutRoot, $previousLayout) $backup
foreach ($folder in @($retention.Layouts) + @($retention.Backups)) {
    Write-Host "Removing $($folder.FullName)"
    try { Remove-OwnedFolder $folder.FullName }
    catch { throw "Installed $version, but retention could not remove $($folder.FullName): $_" }
}
Write-Host "Installed $($installed.PackageFullName) from $layout. Backup: $backup" -ForegroundColor Green
