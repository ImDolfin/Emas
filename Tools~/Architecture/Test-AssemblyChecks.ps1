<#
.SYNOPSIS
Checks assembly ownership enforcement with resolved GUID, import and forbidden-reference scenarios.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$outputDirectory = Join-Path $repository 'TestResults\Architecture~\AssemblyChecks'
$checker = Join-Path $PSScriptRoot 'Check-Assemblies.ps1'
$runtimeGuid = '124fb91cbe20480d822e1ddc6bb68961'
$editorGuid = '89c1d9a51e694d50a6b27f2ad3b7c9a1'
$sampleGuid = 'f7f94215774546c5b22591d9df9c478d'
$supportGuid = '9fd3311011a54b7cac2723902bfceb35'
$cases = @(
    @{ Name = 'ResolvedGuidAndImportedCopies'; Expected = ''; Change = {} },
    @{ Name = 'ForbiddenGuidEdge'; Expected = 'Forbidden assembly edge Runtime -> Editor'; Change = {
            $runtime.references = @('GUID:' + $editorGuid)
        }
    },
    @{ Name = 'UnresolvedGuid'; Expected = 'Unresolved assembly reference'; Change = {
            $editor.references = @('GUID:ffffffffffffffffffffffffffffffff')
        }
    },
    @{ Name = 'AmbiguousGuid'; Expected = 'Ambiguous assembly name or GUID'; Change = {
            $editorGuidValue = $runtimeGuid
        }
    },
    @{ Name = 'UndeclaredRedirect'; Expected = 'Undeclared assembly ownership redirect'; Change = {
            $redirect = Join-Path $fixtureRoot 'Runtime\Nested.asmref'
            '{"reference":"Emas.Editor"}' | Set-Content -LiteralPath $redirect -Encoding UTF8
        }
    },
    @{ Name = 'SpoofedFilename'; Expected = 'Assembly name must match its source filename'; Change = {
            $editor.name = 'Other.Editor'
        }
    },
    @{ Name = 'RuntimeTestTooling'; Expected = 'Forbidden Unity test assembly reference'; Change = {
            $runtime.references = @('UnityEngine.TestRunner')
        }
    },
    @{ Name = 'RuntimeUsesTestSupport'; Expected = 'Forbidden assembly edge Runtime -> TestSupport'; Change = {
            $runtime.references = @('GUID:' + $supportGuid)
        }
    },
    @{ Name = 'TestSupportAutoReferenced'; Expected = 'Test support requires an explicit assembly reference'; Change = {
            $testSupport.autoReferenced = $true
        }
    }
)

$passed = 0
foreach ($case in $cases)
{
    $fixtureRoot = Join-Path $outputDirectory ($case.Name + '-' + [Guid]::NewGuid().ToString('N'))
    $runtime = @{ name = 'Emas.Runtime'; references = @(); includePlatforms = @() }
    $editor = @{ name = 'Emas.Editor'; references = @('GUID:' + $runtimeGuid); includePlatforms = @('Editor') }
    $sample = @{ name = 'Emas.Fixture'; references = @('Emas.Runtime'); includePlatforms = @() }
    $testSupport = @{
        name = 'Emas.Testing'; references = @('GUID:' + $runtimeGuid); optionalUnityReferences = @('TestAssemblies')
        defineConstraints = @('UNITY_INCLUDE_TESTS'); autoReferenced = $false
    }
    $editorGuidValue = $editorGuid
    New-Item -ItemType Directory -Path (Join-Path $fixtureRoot 'Runtime') -Force | Out-Null
    . $case.Change
    $definitions = @(
        @{ Path = 'Runtime/Emas.Runtime.asmdef'; Data = $runtime; Guid = $runtimeGuid },
        @{ Path = 'Editor/Emas.Editor.asmdef'; Data = $editor; Guid = $editorGuidValue },
        @{ Path = 'Samples~/Fixture/Emas.Fixture.asmdef'; Data = $sample; Guid = $sampleGuid },
        @{ Path = 'Tests/Unity~/Assets/Samples/Fixture/Emas.Fixture.asmdef'; Data = $sample; Guid = $sampleGuid },
        @{ Path = 'Tests/Support/Emas.Testing.asmdef'; Data = $testSupport; Guid = $supportGuid }
    )
    foreach ($definition in $definitions)
    {
        $path = Join-Path $fixtureRoot $definition.Path
        New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force | Out-Null
        $definition.Data | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $path -Encoding UTF8
        "fileFormatVersion: 2`nguid: $($definition.Guid)" | Set-Content -LiteralPath ($path + '.meta') -Encoding UTF8
    }

    $ErrorActionPreference = 'Continue'
    $output = & powershell -NoProfile -ExecutionPolicy Bypass -File $checker -RepositoryRoot $fixtureRoot 2>&1 | Out-String
    $nativeExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $output | Set-Content -LiteralPath (Join-Path $fixtureRoot 'result.log') -Encoding UTF8
    if (($case.Expected -eq '' -and ($nativeExit -ne 0 -or $output -notmatch 'IncludedProject: 4 definitions')) -or
        ($case.Expected -ne '' -and ($nativeExit -eq 0 -or !$output.Contains($case.Expected))))
    {
        throw "Assembly check fixture $($case.Name) failed its control: $output"
    }
    $passed++
}
Write-Output "Assembly checker fixtures: $passed/$($cases.Count) passed."
