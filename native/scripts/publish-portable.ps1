[CmdletBinding()]
param(
    [ValidateSet("full", "lite", "all")]
    [string]$Edition = "lite",
    [ValidateSet("win-x64", "osx-arm64", "osx-x64", "linux-x64")]
    [string]$Runtime = "win-x64",
    [switch]$SkipZip,
    [switch]$SkipMirror
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$ProjectsRoot = Split-Path -Parent $RepoRoot
$DesktopProj = Join-Path $RepoRoot "src\Merch.Desktop.Avalonia\Merch.Desktop.Avalonia.csproj"
$ReleaseDir = Join-Path $RepoRoot "release_package"
$ReleaseMeta = Get-Content -LiteralPath (Join-Path $RepoRoot "build\release.json") -Raw -Encoding UTF8 | ConvertFrom-Json
$Version = [string]$ReleaseMeta.version

function Assert-NotReparsePoint([string]$Path) {
    if (Test-Path -LiteralPath $Path) {
        $item = Get-Item -LiteralPath $Path -Force
        if (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Refusing to operate on symlink/reparse point: $Path"
        }
    }
}

function Publish-Edition([string]$Ed) {
    $IsLite = $Ed -eq "lite"
    $MsbuildEd = if ($IsLite) { "Lite" } else { "Full" }
    $Label = if ($IsLite) { "精简版" } else { "完整版" }
    $OutFolderName = if ($Runtime -eq "win-x64") {
        "明日方舟周边生成器-v2-$Label"
    } else {
        "arknights-merch-v2-$Ed-$Runtime"
    }
    $OutDir = Join-Path $ProjectsRoot $OutFolderName
    $ExeName = if ($Runtime -eq "win-x64") {
        "明日方舟周边生成器-v2-$Label"
    } else {
        "arknights-merch-v2-$Ed"
    }
    $HostFile = if ($Runtime -eq "win-x64") { "$ExeName.exe" } else { "Merch.Desktop.Avalonia" }
    $StageDir = Join-Path $RepoRoot ("obj\publish-stage-$Ed-$Runtime-" + [guid]::NewGuid().ToString("N").Substring(0, 8))

    Write-Host "=== Publishing $MsbuildEd ($Runtime) -> $OutDir ===" -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $StageDir | Out-Null
    try {
        dotnet publish $DesktopProj `
            -c Release `
            -r $Runtime `
            --self-contained true `
            -p:MerchEdition=$MsbuildEd `
            -p:PublishSingleFile=true `
            -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:EnableCompressionInSingleFile=true `
            -p:DebugType=none `
            -p:DebugSymbols=false `
            -o $StageDir
        if ($LASTEXITCODE -ne 0) { throw "Desktop publish failed for $MsbuildEd ($Runtime)" }

        # Rename single-file host executable cleanly for Windows end users.
        if ($Runtime -eq "win-x64") {
            $SrcExe = Join-Path $StageDir "Merch.Desktop.Avalonia.exe"
            $DstExe = Join-Path $StageDir "$ExeName.exe"
            if (-not (Test-Path -LiteralPath $SrcExe)) {
                throw "Expected Windows executable missing: $SrcExe"
            }
            Move-Item -LiteralPath $SrcExe -Destination $DstExe -Force
        }

        $HostPath = Join-Path $StageDir $HostFile
        if (-not (Test-Path -LiteralPath $HostPath -PathType Leaf)) {
            throw "Expected host executable missing in stage: $HostPath"
        }

        # Remove any native debug PDB files (e.g. libSkiaSharp.pdb / libHarfBuzzSharp.pdb) to keep packages lean.
        Get-ChildItem -LiteralPath $StageDir -Filter "*.pdb" -File | Remove-Item -Force

        # Create clean empty portable data directories for the zip archive.
        New-Item -ItemType Directory -Force -Path (Join-Path $StageDir "user-data") | Out-Null
        New-Item -ItemType Directory -Force -Path (Join-Path $StageDir "external-templates") | Out-Null

        # Write edition manifest for quick inspection.
        $Manifest = @{
            name = if ($IsLite) { "TerraForge Lite" } else { "TerraForge" }
            nameZh = if ($IsLite) { "泰拉造物工坊 精简版" } else { "泰拉造物工坊" }
            edition = $Ed
            version = $Version
            runtime = $Runtime
            framework = "net10.0"
            builtAt = (Get-Date -Format "o")
        } | ConvertTo-Json -Depth 3
        [System.IO.File]::WriteAllText((Join-Path $StageDir "assets\edition.json"), $Manifest, [System.Text.UTF8Encoding]::new($false))

        # Strict font & asset closure guard.
        $FontsDir = Join-Path $StageDir "assets\fonts"
        $SerifPath = Join-Path $FontsDir "SourceHanSerifSC-Bold.otf"
        $MiSansPath = Join-Path $FontsDir "MiSansVF.ttf"
        $CatalogPath = Join-Path $StageDir "assets\catalog.json"
        if (-not (Test-Path -LiteralPath $CatalogPath -PathType Leaf)) {
            throw "Package is missing assets/catalog.json!"
        }
        $FontCount = (Get-ChildItem -LiteralPath $FontsDir -File).Count
        if (-not (Test-Path -LiteralPath $MiSansPath)) {
            throw "Package is missing shared font MiSansVF.ttf!"
        }
        if ($IsLite -and ($FontCount -ne 2 -or (Test-Path -LiteralPath $SerifPath))) {
            throw "Lite package must contain exactly 2 fonts (BebasNeue-Bold.otf + MiSansVF.ttf) without SourceHanSerifSC-Bold.otf (found $FontCount)!"
        }
        if (-not $IsLite -and ($FontCount -ne 7 -or -not (Test-Path -LiteralPath $SerifPath))) {
            throw "Full package must contain exactly 7 fonts including SourceHanSerifSC-Bold.otf (found $FontCount)!"
        }
        Write-Host "Verified host & font closure: $HostFile, $FontCount fonts in $MsbuildEd." -ForegroundColor Green

        # Archive from the clean staging directory into a temp .zip (required by Compress-Archive) before replacing the final ZIP.
        if (-not $SkipZip) {
            New-Item -ItemType Directory -Force -Path $ReleaseDir | Out-Null
            $ZipName = if ($Runtime -eq "win-x64") { "TerraForge-$MsbuildEd-v$Version-Portable-$Runtime.zip" } else { "明日方舟周边生成器-v2.0-$Label-$Runtime.zip" }
            $ZipPath = Join-Path $ReleaseDir $ZipName
            $TmpZip = Join-Path $ReleaseDir ("__staging-$Ed-$Runtime-" + [guid]::NewGuid().ToString("N").Substring(0, 8) + ".zip")
            try {
                Compress-Archive -Path (Join-Path $StageDir "*") -DestinationPath $TmpZip -CompressionLevel Optimal
                Add-Type -AssemblyName System.IO.Compression.FileSystem
                $arch = [System.IO.Compression.ZipFile]::OpenRead($TmpZip)
                try {
                    $entries = $arch.Entries | ForEach-Object { $_.FullName -replace '\\', '/' }
                    if ($entries -notcontains $HostFile) { throw "ZIP missing host executable: $HostFile" }
                    if ($entries -notcontains "assets/catalog.json") { throw "ZIP missing assets/catalog.json" }
                } finally {
                    $arch.Dispose()
                }
                Move-Item -LiteralPath $TmpZip -Destination $ZipPath -Force
                $SizeMb = [math]::Round((Get-Item -LiteralPath $ZipPath).Length / 1MB, 2)
                Write-Host "Verified & created ZIP: $ZipPath ($SizeMb MB)" -ForegroundColor Green
            } finally {
                if (Test-Path -LiteralPath $TmpZip) { Remove-Item -LiteralPath $TmpZip -Force }
            }
        }

        if ($SkipMirror) { return }

        # Pre-check reparse points on target root and all staged replacement destinations before modifying OutDir.
        Assert-NotReparsePoint $OutDir
        foreach ($entry in (Get-ChildItem -LiteralPath $StageDir -Force)) {
            Assert-NotReparsePoint (Join-Path $OutDir $entry.Name)
        }
        New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
        foreach ($entry in (Get-ChildItem -LiteralPath $StageDir -Force)) {
            if ($entry.Name -in @("user-data", "external-templates")) {
                New-Item -ItemType Directory -Force -Path (Join-Path $OutDir $entry.Name) | Out-Null
                continue
            }
            $dst = Join-Path $OutDir $entry.Name
            if ($entry.PSIsContainer) {
                if (Test-Path -LiteralPath $dst) { Remove-Item -LiteralPath $dst -Recurse -Force }
                Copy-Item -LiteralPath $entry.FullName -Destination $dst -Recurse -Force
            } else {
                Copy-Item -LiteralPath $entry.FullName -Destination $dst -Force
            }
        }
        Write-Host "Synced portable folder (preserved user-data & external-templates): $OutDir" -ForegroundColor Green
    } finally {
        if (Test-Path -LiteralPath $StageDir) {
            Remove-Item -LiteralPath $StageDir -Recurse -Force
        }
    }
}

$Targets = if ($Edition -eq "all") { @("full", "lite") } else { @($Edition) }
foreach ($t in $Targets) {
    Publish-Edition $t
}
Write-Host "=== All requested packages complete ===" -ForegroundColor Green
