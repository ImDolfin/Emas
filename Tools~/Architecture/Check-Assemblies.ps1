<#
.SYNOPSIS
Checks resolved assembly ownership, references and cycles in package and imported-sample contexts.
.PARAMETER RepositoryRoot
The UPM package root containing the declared Runtime, Editor, test and sample owners.
#>
[CmdletBinding()]
param(
    [string]$RepositoryRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($RepositoryRoot))
{
    $RepositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
}
$RepositoryRoot = [System.IO.Path]::GetFullPath($RepositoryRoot)

# Imported samples intentionally repeat package names and GUIDs in a separate Unity import context.
$sharedRoots = @('Runtime', 'Editor', 'Tests/Runtime', 'Tests/Editor', 'Tests/Support')
$contexts = @(
    @{ Name = 'Package'; Roots = $sharedRoots + @('Samples~') },
    @{ Name = 'IncludedProject'; Roots = $sharedRoots + @('Tests/Unity~/Assets') }
)
$owners = @(
    @{ Root = 'Runtime'; Name = 'Runtime'; Canonical = 'Emas.Runtime'; Allows = @(); Test = $false; Editor = $false },
    @{ Root = 'Editor'; Name = 'Editor'; Canonical = 'Emas.Editor'; Allows = @('Runtime'); Test = $false; Editor = $true },
    @{ Root = 'Tests/Support'; Name = 'TestSupport'; Canonical = 'Emas.Testing'; Allows = @('Runtime'); Test = $true; Editor = $false },
    @{ Root = 'Tests/Runtime'; Name = 'RuntimeTests'; Canonical = 'Emas.Tests.Runtime'; Allows = @('Runtime', 'TestSupport'); Test = $true; Editor = $false },
    @{ Root = 'Tests/Editor'; Name = 'EditorTests'; Canonical = 'Emas.Tests.Editor'; Allows = @('Runtime', 'Editor'); Test = $true; Editor = $true },
    @{ Root = 'Samples~'; Name = 'Samples'; Canonical = $null; Allows = @('Runtime'); Test = $false; Editor = $false },
    @{ Root = 'Tests/Unity~/Assets/Samples'; Name = 'Samples'; Canonical = $null; Allows = @('Runtime'); Test = $false; Editor = $false },
    @{ Root = 'Tests/Unity~/Assets/Tests/Runtime'; Name = 'SampleRuntimeTests'; Canonical = 'Emas.Tests.Samples.Runtime'; Allows = @('Runtime', 'Samples', 'TestSupport'); Test = $true; Editor = $false },
    @{ Root = 'Tests/Unity~/Assets/Tests/Editor'; Name = 'SampleEditorTests'; Canonical = 'Emas.Tests.Samples.Editor'; Allows = @('Runtime', 'Editor', 'Samples'); Test = $true; Editor = $true }
)
$builtInTests = @('UnityEngine.TestRunner', 'UnityEditor.TestRunner')
foreach ($context in $contexts)
{
    $definitions = @()
    foreach ($root in $context.Roots)
    {
        $directory = Join-Path $RepositoryRoot $root
        if (!(Test-Path -LiteralPath $directory -PathType Container))
        {
            continue
        }
        foreach ($file in Get-ChildItem -LiteralPath $directory -Recurse -File -Filter '*.asmdef')
        {
            $relative = $file.FullName.Substring($RepositoryRoot.Length + 1).Replace('\', '/')
            $owner = @($owners | Where-Object { $relative.StartsWith($_.Root + '/', [StringComparison]::OrdinalIgnoreCase) } |
                    Sort-Object { $_.Root.Length } -Descending | Select-Object -First 1)
            if ($owner.Count -ne 1)
            {
                throw "Unowned assembly definition: $relative"
            }
            $owner = $owner[0]
            $data = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
            $name = [string]$data.name
            if ([string]::IsNullOrWhiteSpace($name) -or $name -ne $file.BaseName)
            {
                throw "Assembly name must match its source filename: $relative"
            }
            if ($null -ne $owner.Canonical -and $name -ne $owner.Canonical)
            {
                throw "Assembly owner $($owner.Name) requires $($owner.Canonical): $relative"
            }
            if ($null -ne $owner.Canonical -and $relative -ne ($owner.Root + '/' + $owner.Canonical + '.asmdef'))
            {
                throw "Assembly definition must remain at its declared owner root: $relative"
            }
            $meta = $file.FullName + '.meta'
            $guid = if (Test-Path -LiteralPath $meta)
            {
                [regex]::Match((Get-Content -LiteralPath $meta -Raw), '(?m)^guid: ([a-f0-9]{32})\r?$').Groups[1].Value
            }
            else
            {
                ''
            }
            if ($guid.Length -ne 32)
            {
                throw "Assembly definition requires valid source metadata: $relative"
            }
            $properties = @($data.PSObject.Properties.Name)
            $platforms = @(if ($properties -contains 'includePlatforms')
                {
                    $data.includePlatforms
                })
            $expectedPlatforms = @(if ($owner.Editor)
                {
                    'Editor'
                })
            if (@(Compare-Object $platforms $expectedPlatforms).Count -ne 0)
            {
                throw "Assembly platform ownership mismatch: $relative"
            }
            $excluded = @(if ($properties -contains 'excludePlatforms')
                {
                    $data.excludePlatforms
                })
            if ($excluded.Count -ne 0)
            {
                throw "Undeclared assembly platform exclusion: $relative"
            }
            $optional = @(if ($properties -contains 'optionalUnityReferences')
                {
                    $data.optionalUnityReferences
                })
            if (($optional -contains 'TestAssemblies') -ne $owner.Test)
            {
                throw "Assembly test ownership mismatch: $relative"
            }
            $constraints = @(if ($properties -contains 'defineConstraints')
                {
                    $data.defineConstraints
                })
            $expectedConstraints = @(if ($owner.Test)
                {
                    'UNITY_INCLUDE_TESTS'
                })
            if (@(Compare-Object $constraints $expectedConstraints).Count -ne 0)
            {
                throw "Undeclared assembly compilation constraint: $relative"
            }
            $precompiled = @(if ($properties -contains 'precompiledReferences')
                {
                    $data.precompiledReferences
                })
            $expectedPrecompiled = @(if ($owner.Test -and $owner.Name -ne 'TestSupport')
                {
                    'nunit.framework.dll'
                })
            if (@(Compare-Object $precompiled $expectedPrecompiled).Count -ne 0)
            {
                throw "Undeclared precompiled assembly reference: $relative"
            }
            if ($owner.Name -eq 'TestSupport' -and ($properties -notcontains 'autoReferenced' -or $data.autoReferenced -ne $false))
            {
                throw "Test support requires an explicit assembly reference: $relative"
            }
            $references = @(if ($properties -contains 'references')
                {
                    $data.references
                })
            $definitions += [pscustomobject]@{ Name = $name; Guid = $guid; Path = $relative; Owner = $owner; References = $references }
        }
        $redirects = @(Get-ChildItem -LiteralPath $directory -Recurse -File -Filter '*.asmref')
        if ($redirects.Count -ne 0)
        {
            throw "Undeclared assembly ownership redirect: $($redirects[0].FullName)"
        }
    }

    foreach ($owner in $owners | Where-Object { $null -ne $_.Canonical })
    {
        $inContext = @($context.Roots | Where-Object { $owner.Root -eq $_ -or $owner.Root.StartsWith($_ + '/', [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
        if ($inContext -and (Test-Path -LiteralPath (Join-Path $RepositoryRoot $owner.Root) -PathType Container))
        {
            $expected = $owner.Root + '/' + $owner.Canonical + '.asmdef'
            if (@($definitions | Where-Object { $_.Path -eq $expected }).Count -ne 1)
            {
                throw "Missing declared assembly owner: $expected"
            }
        }
    }

    $byName = @{}
    $byGuid = @{}
    foreach ($definition in $definitions)
    {
        if ($byName.ContainsKey($definition.Name) -or $byGuid.ContainsKey($definition.Guid))
        {
            throw "Ambiguous assembly name or GUID in $($context.Name): $($definition.Path)"
        }
        $byName.Add($definition.Name, $definition)
        $byGuid.Add($definition.Guid, $definition)
    }
    if (!$byName.ContainsKey('Emas.Runtime'))
    {
        throw "Missing Runtime assembly in $($context.Name)."
    }

    $edges = @{}
    foreach ($definition in $definitions)
    {
        $edges[$definition.Name] = @()
        foreach ($reference in $definition.References)
        {
            if ($builtInTests -contains $reference)
            {
                if (!$definition.Owner.Test -or $definition.Owner.Name -eq 'TestSupport' -or
                    ($reference -eq 'UnityEditor.TestRunner' -and !$definition.Owner.Editor))
                {
                    throw "Forbidden Unity test assembly reference: $($definition.Path) -> $reference"
                }
                continue
            }
            $target = if ($reference.StartsWith('GUID:', [StringComparison]::Ordinal))
            {
                $byGuid[$reference.Substring(5)]
            }
            else
            {
                $byName[$reference]
            }
            if ($null -eq $target)
            {
                throw "Unresolved assembly reference: $($definition.Path) -> $reference"
            }
            $edges[$definition.Name] += $target.Name
            if ($definition.Owner.Allows -notcontains $target.Owner.Name)
            {
                throw "Forbidden assembly edge $($definition.Owner.Name) -> $($target.Owner.Name): $($definition.Path) -> $($target.Path)"
            }
        }
    }

    # Resolve each transitive path by assembly identity; directory position grants no access.
    foreach ($origin in $edges.Keys)
    {
        $pending = New-Object 'System.Collections.Generic.Queue[string]'
        $seen = New-Object 'System.Collections.Generic.HashSet[string]'
        foreach ($target in $edges[$origin])
        {
            $pending.Enqueue($target)
        }
        while ($pending.Count -gt 0)
        {
            $target = $pending.Dequeue()
            if ($target -eq $origin)
            {
                throw "Assembly cycle in $($context.Name): $origin"
            }
            if ($seen.Add($target))
            {
                foreach ($next in $edges[$target])
                {
                    $pending.Enqueue($next)
                }
            }
        }
    }
    Write-Output "Assembly ownership $($context.Name): $($definitions.Count) definitions, resolved names/GUIDs, 0 violations."
}
