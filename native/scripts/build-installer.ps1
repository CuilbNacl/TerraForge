[CmdletBinding()]
param(
    [ValidateSet("full", "lite", "all")]
    [string]$Edition = "lite",
    [string]$IsccPath = ""
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$DesktopProj = Join-Path $RepoRoot "src\Merch.Desktop.Avalonia\Merch.Desktop.Avalonia.csproj"
$IssPath = Join-Path $PSScriptRoot "ArknightsMerch.iss"
$ReleaseDir = Join-Path $RepoRoot "release_package"

$ReleaseMeta = Get-Content -LiteralPath (Join-Path $RepoRoot "build\release.json") -Raw -Encoding UTF8 | ConvertFrom-Json
$Version = [string]$ReleaseMeta.version
$VersionTag = [string]$ReleaseMeta.versionTag

# Ensure UTF-8 BOM on .iss so Inno Setup 6 parses Simplified Chinese strings cleanly.
$utf8Bom = New-Object System.Text.UTF8Encoding($true)
$issText = [System.IO.File]::ReadAllText($IssPath, [System.Text.Encoding]::UTF8)
[System.IO.File]::WriteAllText($IssPath, $issText, $utf8Bom)

# Locate Inno Setup 6 compiler
if ([string]::IsNullOrWhiteSpace($IsccPath)) {
    foreach ($cand in @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    )) {
        if (Test-Path -LiteralPath $cand -PathType Leaf) { $IsccPath = $cand; break }
    }
}
if ([string]::IsNullOrWhiteSpace($IsccPath) -or -not (Test-Path -LiteralPath $IsccPath -PathType Leaf)) {
    throw "未找到 Inno Setup 6 编译器 ISCC.exe。"
}
Write-Host "Using ISCC: $IsccPath" -ForegroundColor Cyan

function Build-EditionInstaller([string]$Ed) {
    $IsLite = $Ed -eq "lite"
    $MsbuildEd = if ($IsLite) { "Lite" } else { "Full" }
    $Label = if ($IsLite) { "精简版" } else { "完整版" }
    $AsmName = if ($IsLite) { "TerraForgeLite" } else { "TerraForge" }
    $PayloadDir = Join-Path $RepoRoot ("obj\installer-payload-$Ed-" + [guid]::NewGuid().ToString("N").Substring(0, 8))

    Write-Host "=== Publishing self-contained directory payload: $MsbuildEd ($AsmName) ===" -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $PayloadDir | Out-Null
    try {
        # Publish NON-single-file self-contained directory so ZERO .NET native extraction ever hits C:\Users\...\Temp\.net!
        dotnet publish $DesktopProj `
            -c Release `
            -r win-x64 `
            --self-contained true `
            -p:MerchEdition=$MsbuildEd `
            -p:MerchAssemblyName=$AsmName `
            -p:PublishSingleFile=false `
            -p:DebugType=none `
            -p:DebugSymbols=false `
            -o $PayloadDir
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $MsbuildEd" }

        # Remove any stray PDBs
        Get-ChildItem -LiteralPath $PayloadDir -Filter "*.pdb" -File | Remove-Item -Force

        # Verify critical payload files
        foreach ($req in @(
            "$AsmName.exe",
            "$AsmName.dll",
            "$AsmName.deps.json",
            "$AsmName.runtimeconfig.json",
            "libSkiaSharp.dll",
            "libHarfBuzzSharp.dll",
            "assets\catalog.json",
            "assets\fonts\MiSansVF.ttf"
        )) {
            $p = Join-Path $PayloadDir $req
            if (-not (Test-Path -LiteralPath $p -PathType Leaf)) {
                throw "Installer payload missing required file: $req"
            }
        }

        # Strict font closure guard
        $FontsDir = Join-Path $PayloadDir "assets\fonts"
        $SerifPath = Join-Path $FontsDir "SourceHanSerifSC-Bold.otf"
        $FontCount = (Get-ChildItem -LiteralPath $FontsDir -File).Count
        if ($IsLite -and ($FontCount -ne 2 -or (Test-Path -LiteralPath $SerifPath))) {
            throw "Lite payload must contain exactly 2 fonts (BebasNeue-Bold.otf + MiSansVF.ttf) without SourceHanSerifSC-Bold.otf (found $FontCount)"
        }
        if (-not $IsLite -and ($FontCount -ne 7 -or -not (Test-Path -LiteralPath $SerifPath))) {
            throw "Full payload must contain exactly 7 fonts including SourceHanSerifSC-Bold.otf (found $FontCount)"
        }

        # Write edition marker
        $manifest = @{
            name = if ($IsLite) { "TerraForge Lite" } else { "TerraForge" }
            nameZh = if ($IsLite) { "泰拉造物工坊 精简版" } else { "泰拉造物工坊" }
            edition = $Ed
            version = $Version
            runtime = "win-x64"
            packaging = "installer-self-contained-dir"
            builtAt = (Get-Date -Format "o")
        } | ConvertTo-Json -Depth 3
        [System.IO.File]::WriteAllText((Join-Path $PayloadDir "assets\edition.json"), $manifest, [System.Text.UTF8Encoding]::new($false))

        New-Item -ItemType Directory -Force -Path $ReleaseDir | Out-Null
        Write-Host "=== Compiling Inno Setup installer for $MsbuildEd ===" -ForegroundColor Cyan
        & $IsccPath "/DEdition=$Ed" "/DPayloadDir=$PayloadDir" "/DOutputDir=$ReleaseDir" "/DAppVersion=$Version" "/DVersionTag=$VersionTag" $IssPath
        if ($LASTEXITCODE -ne 0) { throw "ISCC compilation failed for $MsbuildEd" }

        $SetupName = if ($IsLite) { "TerraForge-Lite-$VersionTag-Setup-win-x64.exe" } else { "TerraForge-Full-$VersionTag-Setup-win-x64.exe" }
        $SetupPath = Join-Path $ReleaseDir $SetupName
        if (-not (Test-Path -LiteralPath $SetupPath -PathType Leaf)) {
            throw "Expected installer not created: $SetupPath"
        }
        $SizeMb = [math]::Round((Get-Item -LiteralPath $SetupPath).Length / 1MB, 2)
        Write-Host "Built installer: $SetupPath ($SizeMb MB, $FontCount fonts)" -ForegroundColor Green
    } finally {
        if (Test-Path -LiteralPath $PayloadDir) {
            Remove-Item -LiteralPath $PayloadDir -Recurse -Force
        }
    }
}

$Targets = if ($Edition -eq "all") { @("full", "lite") } else { @($Edition) }
foreach ($t in $Targets) { Build-EditionInstaller $t }
Write-Host "=== All installers built successfully ===" -ForegroundColor Green
