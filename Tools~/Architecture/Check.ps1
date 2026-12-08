<#
.SYNOPSIS
Builds and verifies the architecture checker, then checks actual Unity Runtime compiler profiles.
.PARAMETER RepositoryRoot
The UPM package root.
.PARAMETER ProjectPath
The compiled Unity project whose actual Runtime response file is analyzed.
.PARAMETER RequirePlayer
Requires a current actual Player compiler profile as well as Editor inputs.
#>
[CmdletBinding()]
param(
    [string]$RepositoryRoot,
    [string]$ProjectPath,
    [switch]$RequirePlayer
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($RepositoryRoot))
{
    $RepositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
}
if ([string]::IsNullOrWhiteSpace($ProjectPath))
{
    $ProjectPath = Join-Path $RepositoryRoot 'Tests\Unity~'
}

& (Join-Path $PSScriptRoot 'Test-Checks.ps1')
if ($LASTEXITCODE -ne 0)
{
    exit $LASTEXITCODE
}

& (Join-Path $PSScriptRoot 'Test-AssemblyChecks.ps1')
& (Join-Path $PSScriptRoot 'Check-Assemblies.ps1') -RepositoryRoot $RepositoryRoot

$compiler = Join-Path $RepositoryRoot 'TestResults\Architecture~\artifacts\bin\Architecture\debug\Architecture.dll'
$rules = Join-Path $PSScriptRoot 'modules.json'
$reportDirectory = Join-Path $RepositoryRoot 'TestResults\Validation~'
New-Item -ItemType Directory -Path $reportDirectory -Force | Out-Null
$profileReceipt = Join-Path $RepositoryRoot 'TestResults\Architecture~\profiles.json'
if (Test-Path -LiteralPath $profileReceipt)
{
    Remove-Item -LiteralPath $profileReceipt -Force
}
$arguments = @($compiler, $RepositoryRoot, $ProjectPath, $rules)
if ($RequirePlayer)
{
    $arguments += '--require-player'
}
$ErrorActionPreference = 'Continue'
& dotnet @arguments 2>&1 | Tee-Object -FilePath (Join-Path $reportDirectory 'Architecture.log')
$result = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $profileReceipt)
{
    Copy-Item -LiteralPath $profileReceipt -Destination (Join-Path $reportDirectory 'ArchitectureProfiles.json') -Force
}
exit $result
