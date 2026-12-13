<#
.SYNOPSIS
Checks Unity source and asset metadata before cached imports can hide invalid GUIDs.
.PARAMETER RepositoryRoot
The UPM package root containing the included test project.
#>
[CmdletBinding()]
param(
    [string]$RepositoryRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($RepositoryRoot))
{
    $RepositoryRoot = Split-Path -Parent $PSScriptRoot
}
$RepositoryRoot = (Resolve-Path -LiteralPath $RepositoryRoot).ProviderPath
$folders = @('Runtime', 'Editor', 'Tests\Runtime', 'Tests\Editor', 'Tests\Support', 'Samples~', 'Tests\Unity~\Assets')
$seen = @{}
$count = 0
$failures = New-Object 'System.Collections.Generic.List[string]'
$files = New-Object 'System.Collections.Generic.List[System.IO.FileInfo]'

# Unity skips hidden and tilde-suffixed directories. Samples~ is checked explicitly as shipped source.
function Add-ImportedFiles
{
    <#
    .SYNOPSIS
    Adds importable files while pruning directories Unity excludes.
    .PARAMETER Directory
    The explicit import root or one of its visible child directories.
    #>
    param([string]$Directory)
    foreach ($item in Get-ChildItem -LiteralPath $Directory -Force)
    {
        if ($item.PSIsContainer)
        {
            if (!$item.Name.StartsWith('.') -and !$item.Name.EndsWith('~'))
            {
                Add-ImportedFiles $item.FullName
            }
        }
        elseif (!$item.Name.StartsWith('.') -and !$item.Name.EndsWith('~'))
        {
            $files.Add($item)
        }
    }
}

foreach ($folder in $folders)
{
    $directory = Join-Path $RepositoryRoot $folder
    if (!(Test-Path -LiteralPath $directory -PathType Container))
    {
        continue
    }

    Add-ImportedFiles $directory
    if (Test-Path -LiteralPath ($directory + '.meta') -PathType Leaf)
    {
        $files.Add((Get-Item -LiteralPath ($directory + '.meta')))
    }
}

foreach ($file in $files)
{
    $relative = $file.FullName.Substring($RepositoryRoot.Length + 1).Replace('\', '/')
    if ($file.Extension -ne '.meta' -and $file.Name -ne 'csc.rsp' -and $relative -ne 'Samples~/README.md')
    {
        if (!(Test-Path -LiteralPath ($file.FullName + '.meta') -PathType Leaf))
        {
            $failures.Add('Missing asset metadata: ' + $relative)
        }
    }
    if ($file.Extension -ne '.meta')
    {
        continue
    }

    $count++
    $lines = [regex]::Matches([System.IO.File]::ReadAllText($file.FullName), '(?m)^guid:[ \t]*([^\r\n]*)')
    if ($lines.Count -ne 1 -or $lines[0].Groups[1].Value.Trim() -cnotmatch '^[0-9a-f]{32}$')
    {
        $failures.Add('Invalid Unity GUID: ' + $relative)
        continue
    }

    $guid = $lines[0].Groups[1].Value.Trim()
    if ($seen.ContainsKey($guid))
    {
        $original = $seen[$guid]
        $mirror = if ($original.StartsWith('Samples~/'))
        {
            'Tests/Unity~/Assets/Samples/' + $original.Substring('Samples~/'.Length)
        }
        else
        {
            ''
        }
        if ($relative -ne $mirror)
        {
            $failures.Add('Duplicate imported GUID: ' + $relative + ' and ' + $original)
        }
    }
    else
    {
        $seen[$guid] = $relative
    }
}

foreach ($failure in $failures)
{
    [Console]::Error.WriteLine($failure)
}
Write-Output ('Unity metadata: ' + $count + ' files, ' + $failures.Count + ' violations.')
if ($failures.Count -gt 0)
{
    exit 1
}
exit 0
