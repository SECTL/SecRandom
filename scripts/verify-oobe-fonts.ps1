[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string[]]$PublishDirectories
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$requiredAssets = @(
    'Assets/Fonts/MacintoshSkeletal/MacintoshSkeletalFilled.otf',
    'Assets/Fonts/OobeHandwriting/OobeHandwriting.ttf',
    'Assets/Fonts/OobeHandwriting/OFL.txt'
)

foreach ($directory in $PublishDirectories) {
    foreach ($relativePath in $requiredAssets) {
        $source = Join-Path "$repositoryRoot/SecRandom" $relativePath
        $published = Join-Path $directory $relativePath
        if (!(Test-Path -LiteralPath $published -PathType Leaf)) {
            throw "OOBE font asset was not published: $published"
        }
        if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne
            (Get-FileHash -LiteralPath $published -Algorithm SHA256).Hash) {
            throw "Published OOBE font asset differs from source: $published"
        }
    }
    Write-Host "Verified OOBE font assets: $directory"
}
