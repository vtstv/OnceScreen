# Copyright (c) 2026 Murr. Licensed under MIT.
[CmdletBinding()]
param(
    [string]$Version = "",
    [int]$KeepCount = 3,
    [switch]$SkipTests,
    [switch]$SkipGitHubPrune
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
Set-Location -LiteralPath $root
[xml]$props = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw
$sourceVersion = [string]$props.Project.PropertyGroup.Version
if (-not $Version) { $Version = $sourceVersion }
if ($Version -ne $sourceVersion -or $Version -notmatch '^\d+\.\d+\.\d+$') {
    throw 'Version must match Directory.Build.props (major.minor.patch).'
}
$rid = 'win-x64'
$prefix = "OnceScreen-v$Version-$rid"
$release = Join-Path $root 'release'
New-Item -ItemType Directory -Path $release -Force | Out-Null
$out = Join-Path $release "v$Version"
if (Test-Path -LiteralPath $out) { throw "Release exists: $out. Move it before rebuilding." }
$staging = Join-Path $release ('.build-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging | Out-Null

function Invoke-Dotnet {
    param([string[]]$Arguments)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed: $($Arguments -join ' ')" }
}

function Write-Notices {
    param([string]$Directory, [bool]$SelfContained, [string]$AssetsPath)
    $assets = Get-Content -LiteralPath $AssetsPath -Raw | ConvertFrom-Json
    $packageRoots = @($assets.packageFolders.PSObject.Properties.Name)
    $packages = @($assets.libraries.PSObject.Properties | Where-Object { $_.Value.type -eq 'package' -and $_.Name -notmatch '^Microsoft\.NET\.ILLink\.Tasks/' })
    $noticePath = Join-Path $Directory 'THIRD-PARTY-NOTICES.txt'
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    $writer = New-Object System.IO.StreamWriter($noticePath, $false, $utf8)
    try {
        $writer.WriteLine('OnceScreen - Third-party licenses and notices')
        $writer.WriteLine('Components are distributed under their respective licenses.')
        foreach ($package in $packages) {
            $paths = @($packageRoots | ForEach-Object { Join-Path $_ $package.Value.path })
            $packageDir = $paths | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
            if (-not $packageDir) { throw "Package not found: $($package.Name)" }
            $writer.WriteLine()
            $writer.WriteLine("===== $($package.Name) =====")
            $license = $null
            $nuspec = Get-ChildItem -LiteralPath $packageDir -Filter '*.nuspec' -File | Select-Object -First 1
            if ($nuspec) {
                [xml]$spec = Get-Content -LiteralPath $nuspec.FullName -Raw
                $license = $spec.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='license']")
                if ($license) { $writer.WriteLine("License: $($license.InnerText)") }
                $url = $spec.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='licenseUrl']")
                if ($url) { $writer.WriteLine("License URL: $($url.InnerText)") }
                $copyright = $spec.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='copyright']")
                if ($copyright) { $writer.WriteLine($copyright.InnerText) }
            }
            $files = @(Get-ChildItem -LiteralPath $packageDir -Recurse -File | Where-Object {
                $_.Name -match '^(LICENSE|COPYING|NOTICE|THIRD[-_ ]?PARTY[-_ ]?NOTICES?)($|\.(txt|md|html|rst)$)'
            })
            if ($license -and $license.InnerText -eq 'MIT' -and -not ($files | Where-Object Name -Match '^(LICENSE|COPYING)')) {
                $ownerNotice = if ($package.Name -like 'Microsoft.*') { 'Copyright (c) .NET Foundation and contributors.' } elseif ($copyright) { $copyright.InnerText } else { throw "MIT copyright notice missing for $($package.Name)" }
                $writer.WriteLine((Get-Content -LiteralPath (Join-Path $root 'LICENSE') -Raw) -replace 'Copyright \(c\) 2026 Murr \(https://github.com/vtstv\)', $ownerNotice)
            }
            foreach ($file in $files) {
                $writer.WriteLine("---- $($file.Name) ----")
                $writer.WriteLine([IO.File]::ReadAllText($file.FullName))
            }
        }
        foreach ($notice in Get-ChildItem -LiteralPath (Join-Path $root 'licenses') -File | Sort-Object Name) {
            $writer.WriteLine()
            $writer.WriteLine("===== $($notice.Name) =====")
            $writer.WriteLine([IO.File]::ReadAllText($notice.FullName))
        }
        if ($SelfContained) {
            foreach ($dep in $assets.project.frameworks.PSObject.Properties.Value.downloadDependencies) {
                if ($dep.name -notmatch '^Microsoft\.(NETCore|WindowsDesktop)\.App\.Runtime\.win-x64$') { continue }
                $runtimeVersion = ($dep.version -replace '^[\[\(]', '').Split(',')[0].Trim()
                $relPath = Join-Path $dep.name.ToLowerInvariant() $runtimeVersion
                $runtimeDir = @($packageRoots | ForEach-Object { Join-Path $_ $relPath }) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
                if (-not $runtimeDir) { throw "Runtime pack not found: $($dep.name) $runtimeVersion" }
                $writer.WriteLine()
                $writer.WriteLine("===== $($dep.name)/$runtimeVersion =====")
                Get-ChildItem -LiteralPath $runtimeDir -File | Where-Object { $_.Name -match '^(LICENSE|THIRD[-_ ]?PARTY[-_ ]?NOTICES?)($|\.(txt|md)$)' } | ForEach-Object {
                    $writer.WriteLine("---- $($_.Name) ----")
                    $writer.WriteLine([IO.File]::ReadAllText($_.FullName))
                }
            }
        }
    }
    finally { $writer.Dispose() }
}

if (-not $SkipTests) {
    Invoke-Dotnet @('test', 'OnceScreen.sln', '-c', 'Release', '--nologo')
}
$project = Join-Path $root 'src\OnceScreen.App\OnceScreen.App.csproj'
$assetsPath = Join-Path (Split-Path -Parent $project) 'obj\project.assets.json'
foreach ($flavor in 'portable', 'framework-dependent') {
    $standalone = $flavor -eq 'portable'
    $bundle = Join-Path $staging $flavor
    $selfContained = $standalone.ToString().ToLowerInvariant()
    $dotnetArgs = @('publish', $project, '-c', 'Release', '-r', $rid,
        '--self-contained', $selfContained, '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        "-p:EnableCompressionInSingleFile=$selfContained",
        '-p:DebugType=none', '-p:DebugSymbols=false',
        '-p:ContinuousIntegrationBuild=true', "-p:OnceScreenFlavor=$flavor",
        '-o', $bundle, '--nologo')
    Invoke-Dotnet $dotnetArgs
    $exe = Join-Path $bundle 'OnceScreen.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Missing $flavor executable" }
    $unexpected = @(Get-ChildItem -LiteralPath $bundle -Force | Where-Object { $_.Name -ne 'OnceScreen.exe' })
    if ($unexpected.Count) { throw "Unexpected publish files: $($unexpected.Name -join ', ')" }
    Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $bundle
    Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $bundle
    Write-Notices $bundle $standalone $assetsPath
    $archive = Join-Path $staging "$prefix-$flavor.zip"
    Compress-Archive -Path "$bundle\*" -DestinationPath $archive -CompressionLevel Optimal
}
$zips = @(Get-ChildItem -LiteralPath $staging -Filter '*.zip' -File | Sort-Object Name)
if ($zips.Count -ne 2) { throw 'Expected both release archives.' }
$checksums = @($zips | ForEach-Object { "$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)" })
[IO.File]::WriteAllLines((Join-Path $staging 'SHA256SUMS.txt'), $checksums, [Text.Encoding]::ASCII)
Move-Item -LiteralPath $staging -Destination $out
Get-ChildItem -LiteralPath $out -Filter '*.zip' -File | Select-Object Name, @{n='MiB';e={[math]::Round($_.Length/1MB,2)}}
Write-Host "Release prepared: $out"

if ($KeepCount -lt 1) { throw 'KeepCount must be at least 1.' }

# Keep only the latest $KeepCount local release folders sorted by semantic version.
$localReleases = @(Get-ChildItem -LiteralPath $release -Directory |
    Where-Object { $_.Name -match '^v(\d+\.\d+\.\d+)$' } |
    Sort-Object { [version]($_.Name.Substring(1)) } -Descending)
if ($localReleases.Count -gt $KeepCount) {
    foreach ($oldDir in $localReleases | Select-Object -Skip $KeepCount) {
        Remove-Item -LiteralPath $oldDir.FullName -Recurse -Force
        Write-Host "Pruned old local release: $($oldDir.Name)"
    }
}

# Keep only the latest $KeepCount GitHub releases and remove older tags.
if (-not $SkipGitHubPrune -and (Get-Command gh -ErrorAction SilentlyContinue)) {
    try {
        $rawReleases = & gh release list --limit 100 --json tagName 2>$null
        if ($LASTEXITCODE -eq 0 -and $rawReleases) {
            $ghTags = @($rawReleases | ConvertFrom-Json |
                Where-Object { $_.tagName -match '^v(\d+\.\d+\.\d+)$' } |
                Sort-Object { [version]($_.tagName.Substring(1)) } -Descending)
            if ($ghTags.Count -gt $KeepCount) {
                foreach ($oldTag in $ghTags | Select-Object -Skip $KeepCount) {
                    & gh release delete $oldTag.tagName --yes --cleanup-tag
                    if ($LASTEXITCODE -eq 0) {
                        Write-Host "Pruned old GitHub release: $($oldTag.tagName)"
                    }
                    else {
                        Write-Warning "Failed to delete old GitHub release: $($oldTag.tagName)"
                    }
                }
            }
        }
    }
    catch {
        Write-Warning "GitHub release pruning skipped: $($_.Exception.Message)"
    }
}

