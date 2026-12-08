<#
.SYNOPSIS
Verifies resolved accessor, signature, descriptor, profile and Unity metadata boundaries.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repository = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$reviewRoot = Join-Path $repository 'TestResults/Architecture~/RegressionChecks'
New-Item -ItemType Directory -Path $reviewRoot -Force | Out-Null
$compiler = Join-Path $repository 'TestResults/Architecture~/artifacts/bin/Architecture/debug/Architecture.dll'
$fixturesRoot = Join-Path $reviewRoot 'fixtures'
$reference = [object].Assembly.Location
$encoding = New-Object System.Text.UTF8Encoding($false)

function Write-ProbeFile
{
    param([string]$Path, [string]$Text)
    New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force | Out-Null
    [System.IO.File]::WriteAllText($Path, $Text, $encoding)
}

$fixtures = @(
    @{ Name = 'ControlAllowed'; Core = 'public class CoreData {} public class Consumer {}'; Spatial = 'public class Port { public int Value; }'; Value = $false; Expected = 'pass' },
    @{ Name = 'ControlForbidden'; Core = 'public class CoreData {} public class Consumer {}'; Spatial = 'public class Port { public CoreData Value; }'; Value = $false; Expected = 'fail' },
    @{ Name = 'ControlStoredHandle'; Core = 'public class CoreData {} public class Consumer {}'; Spatial = 'public struct Port { public object Value; }'; Value = $true; Expected = 'fail' },
    @{ Name = 'ValueGetterHandle'; Core = 'public class CoreData {} public class Consumer {}'; Spatial = 'public struct Port { public int Value; public object Source => null; }'; Value = $true; Expected = 'fail' },
    @{ Name = 'ValueMethodDelegate'; Core = 'public class CoreData {} public class Consumer {}'; Spatial = 'public struct Port { public int Value; public System.Action Callback() { return null; } }'; Value = $true; Expected = 'fail' },
    @{ Name = 'ValueArrayReference'; Core = 'public class CoreData {} public class Consumer {}'; Spatial = 'public struct Port { public int[] Values; }'; Value = $true; Expected = 'fail' },
    @{ Name = 'ProtectedInternalAccess'; Core = 'public class CoreData {} public class Consumer { public int Read() { return Port.Secret; } }'; Spatial = 'public class Port { protected internal static int Secret => 1; }'; Value = $false; Expected = 'fail' },
    @{ Name = 'InternalSetterAccess'; Core = 'public class CoreData {} public class Consumer { public void Write(Port port) { port.Value = 1; } }'; Spatial = 'public class Port { public int Value { get; internal set; } }'; Value = $false; Expected = 'fail' },
    @{ Name = 'CustomDelegateClosure'; Core = 'public class CoreData {} public class Consumer { public Callback Handler; }'; Spatial = 'public delegate void Callback(Detail data);'; Value = $false; Expected = 'fail'; Third = $true; Export = 'Demo.Callback' },
    @{ Name = 'UnboundConstraintClosure'; Core = 'public class CoreData {} public class Consumer { public System.Type Contract => typeof(Port<>); }'; Spatial = 'public class Port<T> where T : Detail {}'; Value = $false; Expected = 'fail'; Third = $true; Export = 'Demo.Port`1' },
    @{ Name = 'IgnoredCompilerOption'; Core = 'public class CoreData {} public class Consumer {}'; Spatial = 'public class Port { public int Value; }'; Value = $false; Expected = 'fail'; ExtraCompilerOption = '-this-is-not-a-csharp-option' },
    @{ Name = 'ProfileSelection'; Core = 'public class CoreData {} public class Consumer { public Port Api; }'; Spatial = "public class Port {`n#if !UNITY_EDITOR`npublic CoreData PlayerDependency;`n#endif`n}"; Value = $false; Expected = 'fail'; Profiles = $true }
)

$results = @()
foreach ($fixture in $fixtures)
{
    $root = Join-Path $fixturesRoot $fixture.Name
    $project = Join-Path $root 'Project'
    $coreFile = Join-Path $root 'Runtime\Core\Core.cs'
    $spatialFile = Join-Path $root 'Runtime\Spatial\Spatial.cs'
    Write-ProbeFile $coreFile ('namespace Demo { ' + $fixture.Core + ' }')
    Write-ProbeFile $spatialFile ('namespace Demo { ' + $fixture.Spatial + ' }')
    $sources = @($coreFile, $spatialFile)
    $exports = @('Demo.Port')
    if ($fixture.ContainsKey('Export'))
    {
        $exports = @($fixture.Export)
    }
    $spatialAllows = @()
    if ($fixture.ContainsKey('Third'))
    {
        $detailFile = Join-Path $root 'Runtime\Details\Details.cs'
        Write-ProbeFile $detailFile 'namespace Demo { public class Detail {} }'
        $sources += $detailFile
        $spatialAllows = @('details')
    }
    $modules = @(
        @{ name = 'core'; roots = @('Runtime/Core'); allows = @('spatial'); exports = @('Demo.CoreData', 'Demo.Consumer') },
        @{ name = 'spatial'; roots = @('Runtime/Spatial'); allows = $spatialAllows; exports = $exports }
    )
    if ($fixture.ContainsKey('Third'))
    {
        $modules += @{ name = 'details'; roots = @('Runtime/Details'); allows = @(); exports = @('Demo.Detail') }
    }
    $values = @()
    if ($fixture.Value)
    {
        $values = @('Demo.Port')
    }
    $rulesPath = Join-Path $root 'rules.json'
    Write-ProbeFile $rulesPath (@{ modules = $modules; valueContracts = $values } | ConvertTo-Json -Depth 8)
    $arguments = @('-target:library', '-langversion:8.0', ('-r:"' + $reference + '"'))
    $arguments += @($sources | ForEach-Object { '"' + $_ + '"' })
    if ($fixture.ContainsKey('ExtraCompilerOption'))
    {
        $arguments += $fixture.ExtraCompilerOption
    }
    $response = Join-Path $project 'Library\Bee\artifacts\Editor\Emas.Runtime.rsp'
    $editorArguments = @($arguments) + '-define:UNITY_EDITOR'
    if ($fixture.ContainsKey('Profiles'))
    {
        # The second response intentionally represents a Player compilation.
        $playerResponse = Join-Path $project 'Library\Bee\artifacts\Player\Emas.Runtime.rsp'
        Write-ProbeFile $playerResponse ([string]::Join([char]10, $arguments))
        [System.IO.File]::SetLastWriteTimeUtc($playerResponse, [DateTime]::UtcNow.AddMinutes(-1))
    }
    Write-ProbeFile $response ([string]::Join([char]10, $editorArguments))

    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $output = & dotnet $compiler $root $project $rulesPath 2>&1
    $exitCode = $LASTEXITCODE
    $ErrorActionPreference = $previous
    $text = $output | Out-String
    Write-ProbeFile (Join-Path $root 'actual.log') $text
    $actual = if ($exitCode -eq 0)
    {
        'pass'
    }
    else
    {
        'fail'
    }
    $record = [PSCustomObject]@{ Name = $fixture.Name; Expected = $fixture.Expected; Actual = $actual; ExitCode = $exitCode; Message = $text.Trim(); Fixture = $root; ConfirmedGap = ($fixture.Expected -eq 'fail' -and $exitCode -eq 0) }
    $results += $record
    Write-Output ($fixture.Name + ': expected=' + $fixture.Expected + ', actual=' + $actual)

    if ($fixture.ContainsKey('Profiles'))
    {
        [System.IO.File]::SetLastWriteTimeUtc($playerResponse, [DateTime]::UtcNow.AddMinutes(1))
        $ErrorActionPreference = 'Continue'
        $playerOutput = & dotnet $compiler $root $project $rulesPath 2>&1
        $playerExit = $LASTEXITCODE
        $ErrorActionPreference = $previous
        $playerText = $playerOutput | Out-String
        Write-ProbeFile (Join-Path $root 'player-selected.log') $playerText
        $results += [PSCustomObject]@{ Name = 'ProfileSelectionPlayerSelected'; Expected = 'fail'; Actual = $(if ($playerExit -eq 0)
                {
                    'pass'
                }
                else
                {
                    'fail'
                }); ExitCode = $playerExit; Message = $playerText.Trim(); Fixture = $root; ConfirmedGap = $false
        }
    }
}
$profileRoot = Join-Path $fixturesRoot 'ProfileRequirements'
$profileProject = Join-Path $profileRoot 'Project'
$profileSource = Join-Path $profileRoot 'Runtime/Value.cs'
$profileRules = Join-Path $profileRoot 'rules.json'
$editorResponse = Join-Path $profileProject 'Library/Bee/artifacts/Editor/Emas.Runtime.rsp'
$staleResponse = Join-Path $profileProject 'Library/Bee/artifacts/StaleEditor/Emas.Runtime.rsp'
$playerResponse = Join-Path $profileProject 'Library/Bee/artifacts/Player/Emas.Runtime.rsp'
$historicalResponse = Join-Path $profileProject 'Library/Bee/artifacts/Historical/Emas.Runtime.rsp'
Write-ProbeFile $profileSource 'public struct Value { public int Number; }'
Write-ProbeFile $profileRules '{"modules":[{"name":"values","roots":["Runtime"],"exports":["Value"]}]}'
$baseArguments = @('-target:library', '-langversion:8.0', ('-r:"' + $reference + '"'))
Write-ProbeFile $editorResponse ([string]::Join([char]10, $baseArguments + '-define:UNITY_EDITOR' + ('"' + $profileSource + '"')))
Write-ProbeFile $staleResponse ([string]::Join([char]10, $baseArguments + '-define:UNITY_EDITOR'))
Write-ProbeFile $playerResponse ([string]::Join([char]10, $baseArguments))
Write-ProbeFile (Join-Path $profileProject 'ProjectSettings/ProjectVersion.txt') 'm_EditorVersion: 2022.3.62f3'
Write-ProbeFile $historicalResponse ([string]::Join([char]10, $baseArguments + '-define:UNITY_EDITOR,UNITY_2021_3_1' + ('"' + $profileSource + '"')))
[System.IO.File]::SetLastWriteTimeUtc($staleResponse, [DateTime]::UtcNow.AddMinutes(2))
foreach ($required in @($false, $true))
{
    $arguments = @($compiler, $profileRoot, $profileProject, $profileRules)
    if ($required)
    {
        $arguments += '--require-player'
    }
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $output = & dotnet @arguments 2>&1
    $exitCode = $LASTEXITCODE
    $ErrorActionPreference = $previous
    if (($required -and $exitCode -eq 0) -or (!$required -and $exitCode -ne 0))
    {
        throw ('Stale optional/required Player or superseded Editor selection failed: ' + ($output | Out-String))
    }
    Write-Output ('Stale Player required=' + $required + ': verified')
}
$results | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $reviewRoot 'probe-results.json') -Encoding UTF8

if (@($results | Where-Object { $_.Actual -ne $_.Expected }).Count -gt 0)
{
    throw 'Enforcement regression checks failed.'
}
$checker = Join-Path $repository 'Tools~/Check-PackageMetadata.ps1'
$fixturesRoot = Join-Path $reviewRoot 'metadata-fixtures'
$encoding = New-Object System.Text.UTF8Encoding($false)
$valid = '1234567890abcdef1234567890abcdef'
$other = 'abcdef1234567890abcdef1234567890'

function Write-MetadataProbeFile
{
    param([string]$Root, [string]$Relative, [string]$Text)
    $target = Join-Path $Root $Relative
    New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
    [System.IO.File]::WriteAllText($target, $Text, $encoding)
}

$fixtures = @(
    @{ Name = 'ControlValid'; Expected = 'pass'; Files = @{'Runtime\Data.cs' = 'class Data {}'; 'Runtime\Data.cs.meta' = "fileFormatVersion: 2`nguid: $valid`n" } },
    @{ Name = 'ControlMalformed'; Expected = 'fail'; Files = @{'Runtime\Data.cs' = 'class Data {}'; 'Runtime\Data.cs.meta' = "fileFormatVersion: 2`nguid: ${valid}0`n" } },
    @{ Name = 'ControlImportedDuplicate'; Expected = 'fail'; Files = @{'Runtime\Data.cs' = 'class Data {}'; 'Runtime\Data.cs.meta' = "fileFormatVersion: 2`nguid: $valid`n"; 'Editor\Tool.cs' = 'class Tool {}'; 'Editor\Tool.cs.meta' = "fileFormatVersion: 2`nguid: $valid`n" } },
    @{ Name = 'AllowedSampleOriginalCopy'; Expected = 'pass'; Files = @{'Samples~\Example\Part.prefab' = 'Prefab'; 'Samples~\Example\Part.prefab.meta' = "fileFormatVersion: 2`nguid: $valid`n"; 'Tests\Unity~\Assets\Samples\Example\Part.prefab' = 'Prefab'; 'Tests\Unity~\Assets\Samples\Example\Part.prefab.meta' = "fileFormatVersion: 2`nguid: $valid`n" } },
    @{ Name = 'DuplicateWithinShippedSample'; Expected = 'fail'; Files = @{'Samples~\Example\First.prefab' = 'Prefab'; 'Samples~\Example\First.prefab.meta' = "fileFormatVersion: 2`nguid: $valid`n"; 'Samples~\Example\Second.prefab' = 'Prefab'; 'Samples~\Example\Second.prefab.meta' = "fileFormatVersion: 2`nguid: $valid`n" } },
    @{ Name = 'MissingPrefabMetadata'; Expected = 'fail'; Files = @{'Runtime\Part.prefab' = 'Prefab' } },
    @{ Name = 'MissingAsmrefMetadata'; Expected = 'fail'; Files = @{'Runtime\Part.asmref' = '{"reference":"Emas.Runtime"}' } },
    @{ Name = 'InvalidRootFolderMetadata'; Expected = 'fail'; Files = @{'Runtime\Data.cs' = 'class Data {}'; 'Runtime\Data.cs.meta' = "fileFormatVersion: 2`nguid: $valid`n"; 'Runtime.meta' = "fileFormatVersion: 2`nguid: ${other}0`n" } },
    @{ Name = 'IgnoredSubfolderFalsePositive'; Expected = 'pass'; Files = @{'Runtime\Development~\Scratch.cs' = 'class Scratch {}' } }
)

$results = @()
foreach ($fixture in $fixtures)
{
    $root = Join-Path $fixturesRoot $fixture.Name
    New-Item -ItemType Directory -Path $root -Force | Out-Null
    foreach ($entry in $fixture.Files.GetEnumerator())
    {
        Write-MetadataProbeFile $root $entry.Key $entry.Value
    }
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $output = & powershell -NoProfile -ExecutionPolicy Bypass -File $checker -RepositoryRoot $root 2>&1
    $exitCode = $LASTEXITCODE
    $ErrorActionPreference = $previous
    $text = $output | Out-String
    Write-MetadataProbeFile $root 'actual.log' $text
    $actual = if ($exitCode -eq 0)
    {
        'pass'
    }
    else
    {
        'fail'
    }
    $results += [PSCustomObject]@{ Name = $fixture.Name; Expected = $fixture.Expected; Actual = $actual; ExitCode = $exitCode; Message = $text.Trim(); Fixture = $root; ConfirmedGap = ($fixture.Expected -ne $actual) }
    Write-Output ($fixture.Name + ': expected=' + $fixture.Expected + ', actual=' + $actual)
}
$results | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $reviewRoot 'metadata-probe-results.json') -Encoding UTF8

if (@($results | Where-Object { $_.Actual -ne $_.Expected }).Count -gt 0)
{
    throw 'Enforcement regression checks failed.'
}
exit 0
