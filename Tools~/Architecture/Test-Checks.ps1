<#
.SYNOPSIS
Checks architecture enforcement against compiled source fixtures with explicit ownership.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$outputDirectory = Join-Path $repository 'TestResults\Architecture~\SelfTests'
$compiler = Join-Path $repository 'TestResults\Architecture~\artifacts\bin\Architecture\debug\Architecture.dll'

dotnet build (Join-Path $PSScriptRoot 'Architecture.csproj') --nologo
if ($LASTEXITCODE -ne 0)
{
    throw 'Architecture tool compilation failed.'
}

# Every fixture shares a namespace so only resolved declarations and physical ownership can distinguish its modules.
$coreTemplate = @'
namespace Demo
{
    public class CoreData
    {
    }

    public class Consumer
    {
        CORE_MEMBER
    }
}
'@
$spatialTemplate = @'
namespace Demo
{
    public class Port PORT_BASE
    {
        internal static int Secret => 1;
        PORT_MEMBER
    }

    internal sealed class Engine
    {
    }
}
'@
$fixtures = @(
    @{ Name = 'AllowedContract'; Core = 'public Port Api;'; Base = ''; Member = ''; Expected = '' },
    @{ Name = 'ForbiddenEdge'; Core = ''; Base = ''; Member = 'public CoreData Data;'; Expected = 'Forbidden edge spatial -> core' },
    @{ Name = 'ImplementationType'; Core = 'private Engine _engine;'; Base = ''; Member = ''; Expected = 'accesses implementation type Demo.Engine' },
    @{ Name = 'ImplementationMember'; Core = "public int Read()`n        {`n            return Port.Secret;`n        }"; Base = ''; Member = ''; Expected = 'accesses implementation member Demo.Port.Secret' },
    @{ Name = 'InheritedDependency'; Core = ''; Base = ': CoreData'; Member = ''; Expected = 'Forbidden edge spatial -> core' },
    @{ Name = 'GenericSignature'; Core = ''; Base = ''; Member = 'public System.Func<CoreData[]> Read;'; Expected = 'Forbidden edge spatial -> core' },
    @{ Name = 'ResolvedCycle'; Core = 'public Port Api;'; Base = ''; Member = 'public CoreData Data;'; Expected = 'Module cycle:' },
    @{ Name = 'ValueDescriptor'; Core = ''; Base = ''; Member = 'public int Value;'; Expected = ''; Value = $true },
    @{ Name = 'DescriptorHandle'; Core = ''; Base = ''; Member = 'public object Value;'; Expected = 'Live handle in copied value contract'; Value = $true },
    @{ Name = 'StaticDescriptorHandle'; Core = ''; Base = ''; Member = 'public static object Source => null;'; Expected = 'Live handle in copied value contract'; Value = $true },
    @{ Name = 'DescriptorReferenceReturn'; Core = ''; Base = ''; Member = 'private static int _number; public static ref int Current => ref _number;'; Expected = 'Live handle returned by copied value contract'; Value = $true },
    @{ Name = 'DescriptorRefLikeResult'; Core = ''; Base = ''; Member = 'public ref struct Window { public int Number; } public Window Read() { return default(Window); }'; Expected = 'Live handle in copied value contract'; Value = $true },
    @{ Name = 'PublicGetter'; Core = 'public int Read(Port value) { return value.Value; }'; Base = ''; Member = 'public int Value { get; internal set; }'; Expected = '' },
    @{ Name = 'CompoundSetter'; Core = 'public void Write(Port value) { value.Value += 1; }'; Base = ''; Member = 'public int Value { get; internal set; }'; Expected = 'accesses implementation member Demo.Port.Value.set' },
    @{ Name = 'ExplicitSetter'; Core = 'public void Write(Port value) { value.Value = 1; }'; Base = ''; Member = 'public int Value { get; internal set; }'; Expected = ''; Members = @('M:Demo.Port.set_Value(System.Int32)') },
    @{ Name = 'StaleCompilerInputs'; Core = ''; Base = ''; Member = ''; Expected = 'Unity compiler inputs are stale'; OmitSource = $true },
    @{ Name = 'DeclaredCycle'; Core = 'public Port Api;'; Base = ''; Member = ''; Expected = 'Declared module cycle:'; AllowsCycle = $true }
    @{ Name = 'SystemNamedApplicationSdk'; Core = 'public ApplicationSdk.Service External;'; Base = ''; Member = ''; Expected = 'System.ApplicationSdk through ApplicationSdk.Service'; ExternalSdk = $true }
)

$passed = 0
foreach ($fixture in $fixtures)
{
    $fixtureRoot = Join-Path $outputDirectory $fixture.Name
    $coreDirectory = Join-Path $fixtureRoot 'Runtime\Core'
    $spatialDirectory = Join-Path $fixtureRoot 'Runtime\Spatial'
    $compilerDirectory = Join-Path $fixtureRoot 'Project\Library\Bee\artifacts\fixture'
    New-Item -ItemType Directory -Path $coreDirectory, $spatialDirectory, $compilerDirectory -Force | Out-Null
    $coreFile = Join-Path $coreDirectory 'Core.cs'
    $spatialFile = Join-Path $spatialDirectory 'Spatial.cs'
    $rulesFile = Join-Path $fixtureRoot 'rules.json'
    $responseFile = Join-Path $compilerDirectory 'Emas.Runtime.rsp'

    $coreTemplate.Replace('CORE_MEMBER', $fixture.Core) | Set-Content -LiteralPath $coreFile -Encoding UTF8
    $currentSpatial = $spatialTemplate.Replace('PORT_BASE', $fixture.Base).Replace('PORT_MEMBER', $fixture.Member)
    $values = @()
    if ($fixture.ContainsKey('Value'))
    {
        $currentSpatial = $currentSpatial.Replace('public class Port', 'public struct Port').Replace('internal static int Secret => 1;', '')
        $values = @('Demo.Port')
    }
    $currentSpatial |
        Set-Content -LiteralPath $spatialFile -Encoding UTF8
    $spatialDependencies = @()
    $internalMembers = @()
    if ($fixture.ContainsKey('Members'))
    {
        $internalMembers = $fixture.Members
    }
    if ($fixture.ContainsKey('AllowsCycle'))
    {
        $spatialDependencies = @('core')
    }
    @{
        valueContracts = $values
        modules        = @(
            @{ name = 'core'; roots = @('Runtime/Core'); allows = @('spatial'); exports = @('Demo.CoreData', 'Demo.Consumer') },
            @{ name = 'spatial'; roots = @('Runtime/Spatial'); allows = $spatialDependencies; exports = @('Demo.Port'); internalMembers = $internalMembers }
        )
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $rulesFile -Encoding UTF8
    $compilerArguments = @(
        '-target:library',
        '-langversion:8.0',
        '-define:UNITY_EDITOR',
        ('-r:"' + [object].Assembly.Location + '"'),
        ('"' + $coreFile + '"')
    )
    if (!$fixture.ContainsKey('OmitSource'))
    {
        $compilerArguments += ('"' + $spatialFile + '"')
    }
    if ($fixture.ContainsKey('ExternalSdk'))
    {
        $sdkDirectory = Join-Path $fixtureRoot 'Dependencies'
        New-Item -ItemType Directory -Path $sdkDirectory -Force | Out-Null
        $sdkSource = Join-Path $sdkDirectory 'Sdk.cs'
        $sdkAssembly = Join-Path $sdkDirectory 'System.ApplicationSdk.dll'
        "namespace ApplicationSdk`n{`n    /// <summary>Represents an application-owned SDK service.</summary>`n    public class Service`n    {`n    }`n}" |
            Set-Content -LiteralPath $sdkSource -Encoding UTF8
        $installedSdk = (& dotnet --list-sdks | Select-Object -Last 1)
        if ($installedSdk -notmatch '^([^ ]+) \[(.+)\]$')
        {
            throw 'Cannot locate the installed SDK compiler for the external-reference control.'
        }
        $sdkCompiler = Join-Path (Join-Path $Matches[2] $Matches[1]) 'Roslyn\bincore\csc.dll'
        & dotnet $sdkCompiler -nologo -target:library -langversion:8.0 -noconfig -nostdlib ('-r:' + [object].Assembly.Location) ('-out:' + $sdkAssembly) $sdkSource
        if ($LASTEXITCODE -ne 0)
        {
            throw 'The external application SDK control did not compile.'
        }
        $compilerArguments += ('-r:"' + $sdkAssembly + '"')
    }
    $compilerArguments | Set-Content -LiteralPath $responseFile -Encoding UTF8

    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $messages = & dotnet $compiler $fixtureRoot (Join-Path $fixtureRoot 'Project') $rulesFile 2>&1
    $exitCode = $LASTEXITCODE
    $ErrorActionPreference = $previousPreference
    $text = $messages | Out-String
    $matched = if ($fixture.Expected.Length -eq 0)
    {
        $exitCode -eq 0
    }
    else
    {
        $exitCode -ne 0 -and $text.Contains($fixture.Expected)
    }
    if (!$matched)
    {
        throw ($fixture.Name + ' did not enforce its declared dependency rule: ' + $text)
    }
    $passed++
    Write-Output ($fixture.Name + ': verified')
}
Write-Output ('Architecture enforcement fixtures passed: ' + $passed)
& (Join-Path $PSScriptRoot 'Test-RegressionChecks.ps1')
if ($LASTEXITCODE -ne 0)
{
    exit $LASTEXITCODE
}
exit 0
