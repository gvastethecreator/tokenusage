#Requires -Version 5.1

# Partner Center rejects a package whose first version part is 0, and it reserves
# the fourth part. The Store package therefore shifts the major part by one
# (0.1.0 -> 1.1.0.0), which stays monotonic across later product releases.

[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $ProductVersion
)

$ErrorActionPreference = 'Stop'

if ($ProductVersion -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
    throw "Product version must use major.minor.patch: $ProductVersion"
}
$major = [long] $Matches[1] + 1
$minor = [long] $Matches[2]
$patch = [long] $Matches[3]
if ($major -gt 65535 -or $minor -gt 65535 -or $patch -gt 65535) {
    throw "Product version $ProductVersion does not fit a Store package version."
}

"$major.$minor.$patch.0"
