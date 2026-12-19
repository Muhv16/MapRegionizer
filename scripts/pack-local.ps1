[CmdletBinding()]
param(
    [string]$VersionPrefix,
    [string]$Label = 'dev',
    [switch]$Stable,
    [Nullable[int]]$SuffixNumber,
    [string]$Configuration,
    [string]$OutputDir = 'artifacts/packages',
    [Nullable[int]]$KeepLast,
    [switch]$Zip,
    [switch]$SkipCacheCheck
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($Stable -and $null -ne $SuffixNumber) {
    throw 'Cannot combine -Stable with -SuffixNumber.'
}

if ($null -ne $SuffixNumber -and $SuffixNumber -lt 1) {
    throw '-SuffixNumber must be greater than or equal to 1.'
}

if ($null -ne $KeepLast -and $KeepLast -lt 1) {
    throw '-KeepLast must be greater than or equal to 1.'
}

if (-not $Stable -and ($Label -notmatch '^[0-9A-Za-z-]+$')) {
    throw "Invalid -Label '$Label'. Use only letters, digits, and hyphens."
}

$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

function Get-DefaultVersionPrefix {
    param([Parameter(Mandatory)][string]$PropsPath)

    if (-not (Test-Path $PropsPath)) {
        throw "Directory.Build.props was not found at '$PropsPath'."
    }

    [xml]$propsXml = Get-Content -Path $PropsPath -Raw
    foreach ($propertyGroup in $propsXml.Project.PropertyGroup) {
        if ($null -ne $propertyGroup.PSObject.Properties['VersionPrefix'] -and -not [string]::IsNullOrWhiteSpace($propertyGroup.VersionPrefix)) {
            return $propertyGroup.VersionPrefix.Trim()
        }
    }

    throw "No <VersionPrefix> element was found in '$PropsPath'. Pass -VersionPrefix explicitly or set it in Directory.Build.props."
}

function Invoke-DotNet {
    param([Parameter(Mandatory)][string[]]$Arguments)

    Write-Host "> dotnet $($Arguments -join ' ')"
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

function Read-PackState {
    param([Parameter(Mandatory)][string]$StatePath)

    $counters = @{}
    if (-not (Test-Path $StatePath)) {
        return $counters
    }

    try {
        $raw = Get-Content -Path $StatePath -Raw
        if ([string]::IsNullOrWhiteSpace($raw)) {
            return $counters
        }

        $parsed = $raw | ConvertFrom-Json
        if ($null -ne $parsed -and $null -ne $parsed.PSObject.Properties['counters'] -and $null -ne $parsed.counters) {
            foreach ($prop in $parsed.counters.PSObject.Properties) {
                $counters[$prop.Name] = [int]$prop.Value
            }
        }
    }
    catch {
        Write-Warning "Could not parse state file '$StatePath'; falling back to scanning packages and caches. Details: $_"
    }

    return $counters
}

function Write-PackState {
    param(
        [Parameter(Mandatory)][string]$StatePath,
        [Parameter(Mandatory)][hashtable]$Counters,
        [Parameter(Mandatory)][string]$LastVersion
    )

    $orderedCounters = [ordered]@{}
    foreach ($key in ($Counters.Keys | Sort-Object)) {
        $orderedCounters[$key] = [int]$Counters[$key]
    }

    $stateObject = [ordered]@{
        counters     = $orderedCounters
        lastVersion  = $LastVersion
        updatedAtUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    }

    $stateObject | ConvertTo-Json -Depth 4 | Set-Content -Path $StatePath -Encoding UTF8
}

function Get-MaxSuffixFromOutputDir {
    param(
        [Parameter(Mandatory)][string]$Directory,
        [Parameter(Mandatory)][string[]]$PackageIds,
        [Parameter(Mandatory)][string]$Prefix,
        [Parameter(Mandatory)][string]$PrereleaseLabel
    )

    if (-not (Test-Path $Directory)) {
        return 0
    }

    $escapedIds = ($PackageIds | ForEach-Object { [regex]::Escape($_) }) -join '|'
    $escapedPrefix = [regex]::Escape($Prefix)
    $escapedLabel = [regex]::Escape($PrereleaseLabel)
    $pattern = "^(?:$escapedIds)\.$escapedPrefix-$escapedLabel\.?(\d+)\.nupkg$"

    $maxNumber = 0
    foreach ($file in (Get-ChildItem -Path $Directory -Filter '*.nupkg' -File -ErrorAction SilentlyContinue)) {
        if ($file.Name -match $pattern) {
            $num = [int]$Matches[1]
            if ($num -gt $maxNumber) {
                $maxNumber = $num
            }
        }
    }

    return $maxNumber
}

function Get-MaxSuffixFromNuGetCaches {
    param(
        [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)][string[]]$PackageIds,
        [Parameter(Mandatory)][string]$Prefix,
        [Parameter(Mandatory)][string]$PrereleaseLabel
    )

    $cacheRoots = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($env:NUGET_PACKAGES)) {
        $cacheRoots.Add($env:NUGET_PACKAGES)
    }
    if (-not [string]::IsNullOrWhiteSpace($HOME)) {
        $cacheRoots.Add((Join-Path $HOME '.nuget/packages'))
    }
    $cacheRoots.Add((Join-Path $RepoRoot '.dotnet-home/.nuget/packages'))

    $existingCacheRoots = $cacheRoots |
        Where-Object { Test-Path $_ } |
        ForEach-Object { (Resolve-Path $_).Path } |
        Select-Object -Unique

    $escapedPrefix = [regex]::Escape($Prefix)
    $escapedLabel = [regex]::Escape($PrereleaseLabel)
    $versionPattern = "^$escapedPrefix-$escapedLabel\.?(\d+)$"

    $maxNumber = 0
    foreach ($cacheRoot in $existingCacheRoots) {
        foreach ($packageId in $PackageIds) {
            $pkgDir = Join-Path $cacheRoot $packageId.ToLowerInvariant()
            if (-not (Test-Path $pkgDir)) {
                continue
            }

            foreach ($verDir in (Get-ChildItem -Path $pkgDir -Directory -ErrorAction SilentlyContinue)) {
                if ($verDir.Name -match $versionPattern) {
                    $num = [int]$Matches[1]
                    if ($num -gt $maxNumber) {
                        $maxNumber = $num
                    }
                }
            }
        }
    }

    return $maxNumber
}

$libraryProjects = @(
    @{ Id = 'MapRegionizer.Core'; Path = 'src/MapRegionizer.Core/MapRegionizer.Core.csproj' }
    @{ Id = 'MapRegionizer.GeoJson'; Path = 'src/MapRegionizer.GeoJson/MapRegionizer.GeoJson.csproj' }
    @{ Id = 'MapRegionizer.Rendering'; Path = 'src/MapRegionizer.Rendering/MapRegionizer.Rendering.csproj' }
    @{ Id = 'MapRegionizer.Rendering.ImageSharp'; Path = 'src/MapRegionizer.Rendering.ImageSharp/MapRegionizer.Rendering.ImageSharp.csproj' }
    @{ Id = 'MapRegionizer.Runner'; Path = 'src/MapRegionizer.Runner/MapRegionizer.Runner.csproj' }
)
$packageIds = @($libraryProjects | ForEach-Object { $_.Id })

if ([string]::IsNullOrWhiteSpace($VersionPrefix)) {
    $VersionPrefix = Get-DefaultVersionPrefix -PropsPath (Join-Path $repositoryRoot 'Directory.Build.props')
}

if ($VersionPrefix -notmatch '^\d+\.\d+\.\d+(?:\.\d+)?$') {
    throw "Invalid -VersionPrefix '$VersionPrefix'. Expected format like '0.2.0'."
}

if ([string]::IsNullOrWhiteSpace($Configuration)) {
    $Configuration = if ($Stable) { 'Release' } else { 'Debug' }
}

$resolvedOutputDir = if ([System.IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir
}
else {
    Join-Path $repositoryRoot $OutputDir
}

New-Item -ItemType Directory -Force -Path $resolvedOutputDir | Out-Null
$resolvedOutputDir = (Resolve-Path $resolvedOutputDir).Path

$statePath = Join-Path $resolvedOutputDir '.pack-state.json'
$counters = Read-PackState -StatePath $statePath
$counterKey = "$VersionPrefix|$Label"

$versionSuffix = ''
$selectedNumber = $null

if ($Stable) {
    $packageVersion = $VersionPrefix
}
else {
    $stateMax = if ($counters.ContainsKey($counterKey)) { [int]$counters[$counterKey] } else { 0 }
    $dirMax = Get-MaxSuffixFromOutputDir -Directory $resolvedOutputDir -PackageIds $packageIds -Prefix $VersionPrefix -PrereleaseLabel $Label
    $cacheMax = if ($SkipCacheCheck) {
        0
    }
    else {
        Get-MaxSuffixFromNuGetCaches -RepoRoot $repositoryRoot -PackageIds $packageIds -Prefix $VersionPrefix -PrereleaseLabel $Label
    }

    $observedMax = [Math]::Max($stateMax, [Math]::Max($dirMax, $cacheMax))

    if ($null -ne $SuffixNumber) {
        $selectedNumber = [int]$SuffixNumber
        if ($selectedNumber -le $observedMax) {
            Write-Warning "Explicit -SuffixNumber $selectedNumber is <= highest observed suffix ($observedMax) for $VersionPrefix-$Label. NuGet cache collisions may occur."
        }
    }
    else {
        $selectedNumber = $observedMax + 1
    }

    $versionSuffix = "$Label.$selectedNumber"
    $packageVersion = "$VersionPrefix-$versionSuffix"

    Write-Host "Resolved next local version: $packageVersion (state=$stateMax, outputDir=$dirMax, nugetCache=$cacheMax)"
}

$generatedPackages = New-Object System.Collections.Generic.List[string]
$stagingDir = Join-Path $resolvedOutputDir ('.staging-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $stagingDir | Out-Null

Push-Location $repositoryRoot
try {
    $env:DOTNET_CLI_HOME = Join-Path $repositoryRoot '.dotnet-home'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:LOCALAPPDATA = Join-Path $repositoryRoot '.localappdata'
    New-Item -ItemType Directory -Force -Path $env:LOCALAPPDATA | Out-Null

    $stagedPackages = New-Object System.Collections.Generic.List[string]
    foreach ($project in $libraryProjects) {
        $packArgs = @(
            'pack',
            $project.Path,
            '-c', $Configuration,
            '-o', $stagingDir,
            "-p:VersionPrefix=$VersionPrefix",
            "-p:VersionSuffix=$versionSuffix"
        )
        Invoke-DotNet -Arguments $packArgs

        $expectedStagedPackage = Join-Path $stagingDir "$($project.Id).$packageVersion.nupkg"
        if (-not (Test-Path $expectedStagedPackage)) {
            throw "Expected package was not created: '$expectedStagedPackage'."
        }

        $stagedPackages.Add($expectedStagedPackage)
    }

    foreach ($stagedPackage in $stagedPackages) {
        $destinationPath = Join-Path $resolvedOutputDir (Split-Path -Leaf $stagedPackage)
        Move-Item -Path $stagedPackage -Destination $destinationPath -Force
        $generatedPackages.Add($destinationPath)
    }
}
finally {
    Pop-Location
    if (Test-Path $stagingDir) {
        Remove-Item -Path $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if (-not $Stable) {
    $previousRecorded = if ($counters.ContainsKey($counterKey)) { [int]$counters[$counterKey] } else { 0 }
    $counters[$counterKey] = [Math]::Max($previousRecorded, [int]$selectedNumber)
    Write-PackState -StatePath $statePath -Counters $counters -LastVersion $packageVersion
}

if (-not $Stable -and $null -ne $KeepLast) {
    $escapedIds = ($packageIds | ForEach-Object { [regex]::Escape($_) }) -join '|'
    $escapedPrefix = [regex]::Escape($VersionPrefix)
    $escapedLabel = [regex]::Escape($Label)
    $prunePattern = "^(?:$escapedIds)\.$escapedPrefix-$escapedLabel\.?(\d+)\.s?nupkg$"

    $matchedFiles = @()
    foreach ($file in (Get-ChildItem -Path $resolvedOutputDir -File -ErrorAction SilentlyContinue)) {
        if ($file.Name -match $prunePattern) {
            $matchedFiles += [pscustomobject]@{
                File   = $file
                Number = [int]$Matches[1]
            }
        }
    }

    $distinctNumbers = @($matchedFiles | Select-Object -ExpandProperty Number -Unique | Sort-Object -Descending)
    $numbersToKeep = New-Object 'System.Collections.Generic.HashSet[int]'
    [void]$numbersToKeep.Add([int]$selectedNumber)
    foreach ($num in $distinctNumbers) {
        if ($numbersToKeep.Count -ge [int]$KeepLast) {
            break
        }
        [void]$numbersToKeep.Add([int]$num)
    }

    $removedCount = 0
    foreach ($item in $matchedFiles) {
        if (-not $numbersToKeep.Contains($item.Number)) {
            Remove-Item -Path $item.File.FullName -Force
            $removedCount++
        }
    }

    if ($removedCount -gt 0) {
        Write-Host "Pruned $removedCount older '$VersionPrefix-$Label.*' package file(s) from '$resolvedOutputDir'."
    }
}

$zipPath = $null
if ($Zip) {
    $zipPath = Join-Path $resolvedOutputDir 'packages.zip'
    Compress-Archive -Path $generatedPackages.ToArray() -DestinationPath $zipPath -Force
}

Write-Host ''
Write-Host "Packed version: $packageVersion ($Configuration)"
Write-Host "Output folder : $resolvedOutputDir"
foreach ($pkg in $generatedPackages) {
    Write-Host "  - $(Split-Path -Leaf $pkg)"
}
if ($null -ne $zipPath) {
    Write-Host "Archive       : $zipPath"
}

Write-Host ''
Write-Host 'PackageReference snippet:'
foreach ($id in $packageIds) {
    Write-Host "  <PackageReference Include=`"$id`" Version=`"$packageVersion`" />"
}
if (-not $Stable) {
    Write-Host ''
    Write-Host "Floating prerelease range (auto-picks latest $VersionPrefix-$Label.* on restore):"
    Write-Host "  Version=`"$VersionPrefix-$Label.*`""
}
