#requires -Version 7.2
<#
.SYNOPSIS
Run offline win-x64 regression tests. Only the per-edition build tree is reused.
.EXAMPLE
pwsh -File scripts/verify-local.ps1 -Edition Lite -RunId qa15-01
.EXAMPLE
pwsh -File scripts/verify-local.ps1 -MeasureOnly
#>
[CmdletBinding()]
param(
    [ValidateSet('Full','Lite')] [string]$Edition,
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,47}$')]
    [string]$RunId = (Get-Date -Format 'yyyyMMdd-HHmmss-fff'),
    [switch]$MeasureOnly
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$release = Get-Content -LiteralPath "$root/build/release.json" -Raw | ConvertFrom-Json
if (!$Edition) { $Edition = if ($release.editions.full) { 'Full' } else { 'Lite' } }
$spec = $release.editions.$Edition
if (!$spec) { throw "This checkout does not provide $Edition." }
$Edition = $spec.msbuildEdition
$slot = "obj/qa-local/$Edition"
$work = Join-Path $root $slot
$evidence = Join-Path $root "obj/qa-evidence/$RunId/$Edition"
$projects = @(Get-ChildItem -Path "$root/src/*/*.csproj","$root/tests/*/*.csproj" -File)
$trees = @($work) + @($projects | ForEach-Object { Join-Path $_.DirectoryName $slot })
$drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($root))

function Measure-LocalFiles([string[]]$Paths) {
    $bytes = 0L
    foreach ($path in $Paths) {
        if ([IO.Directory]::Exists($path)) {
            foreach ($file in Get-ChildItem -LiteralPath $path -Recurse -File -Force) {
                $bytes += $file.Length
            }
        }
    }
    return $bytes
}

function Invoke-LoggedDotnet([string]$Step, [string[]]$Arguments) {
    $log = Join-Path $evidence "$Step.log"
    & dotnet @Arguments 2>&1 | Tee-Object -FilePath $log | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Step failed ($LASTEXITCODE). See $log" }
}

$before = Measure-LocalFiles $trees
Write-Host ("{0} reusable files {1:N2} MiB, drive free {2:N2} GiB" -f $Edition,($before/1MB),($drive.AvailableFreeSpace/1GB))
if ($MeasureOnly) {
    $probes = Measure-LocalFiles (Join-Path $root "obj/qa-local/probes/$Edition")
    $reports = Measure-LocalFiles (Join-Path $root 'obj/qa-evidence')
    Write-Host ("{0} probe cache {1:N2} MiB, all local evidence in this checkout {2:N2} MiB" -f $Edition,($probes/1MB),($reports/1MB))
    return
}
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Use the normal build on platforms other than Windows x64.'
}
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' }
if (![IO.Directory]::Exists($packages)) { throw "Offline packages missing at $packages" }
if (Test-Path -LiteralPath $evidence) { throw "Run already exists. Choose a new RunId. $evidence" }
$lock = $null
$oldTmp = $env:TMP
$oldTemp = $env:TEMP
Push-Location -LiteralPath $root
try {
    [void][IO.Directory]::CreateDirectory($work)
    # A file lock also works across separate PowerShell sessions.
    $lock = [IO.File]::Open("$work/verify.lock",'OpenOrCreate','ReadWrite','None')
    # A developer might have launched a build manually in portable mode.
    foreach ($tree in $trees) {
        if (!(Test-Path -LiteralPath "$tree/bin")) { continue }
        $personal = Get-ChildItem -LiteralPath "$tree/bin" -Recurse -Force |
            Where-Object {
                # Merch.Tests writes content-addressed AKMT font caches beside its assembly.
                $fontCache = $tree -eq (Join-Path $root "tests/Merch.Tests/$slot") -and
                    $_.FullName -match '\\user-data\\font-cache\\[0-9a-f]{24}\.otf$'
                !$_.PSIsContainer -and !$fontCache -and
                    ($_.FullName -match '\\(user-data|portable)\\' -or $_.Name -eq 'ui-prefs.json' -or
                     $_.Extension -in '.tfproj','.akmt')
            } |
            Select-Object -First 1
        if ($personal) { throw "Review user files before reusing this slot: $($personal.FullName)" }
    }
    [void](New-Item -ItemType Directory -Path $evidence)
    Write-Host "Evidence $evidence"
    $env:TMP = $env:TEMP = [IO.Directory]::CreateDirectory("$work/tmp").FullName
    $options = @('-m:1','-p:NuGetAudit=false','-p:UseSharedCompilation=false',
        "-p:MerchEdition=$Edition",
        "-p:BaseOutputPath=$slot/bin/","-p:BaseIntermediateOutputPath=$slot/intermediate/",
        "-p:CustomAfterDirectoryBuildProps=$root/build/LocalVerification.targets")
    $solution = 'Arknights.Merch.Native.sln'
    Invoke-LoggedDotnet restore (@('restore',$solution,"-p:RestoreSources=$packages") + $options)
    Invoke-LoggedDotnet build (@('build',$solution,'-c','Release','--no-restore') + $options)
    $relativeBin = "$slot/bin/Release/$($release.targetFramework)/win-x64"
    $bin = Join-Path $root "src/Merch.Desktop.Avalonia/$relativeBin"
    foreach ($library in 'libSkiaSharp.dll','libHarfBuzzSharp.dll','av_libglesv2.dll') {
        if (![IO.File]::Exists((Join-Path $bin $library))) { throw "Missing native dependency $library" }
    }
    $assets = Join-Path $bin 'assets'
    $fonts = @(Get-ChildItem -LiteralPath "$assets/fonts" -File | Sort-Object Name | Select-Object -ExpandProperty Name)
    if ($fonts.Count -ne $spec.expectedFonts -or
        (!$release.editions.full -and ($fonts -join ',') -ne 'BebasNeue-Bold.otf,MiSansVF.ttf')) {
        throw "Unexpected fonts in $assets"
    }
    foreach ($project in $projects) {
        $output = Join-Path $project.DirectoryName $relativeBin
        $unexpected = Get-ChildItem -LiteralPath $output -File -Recurse |
            Where-Object { $_.Name -match '^(libSkiaSharp|libHarfBuzzSharp)\.pdb$|\.(akmt|so|dylib)$' }
        if ($unexpected) { throw "Unexpected local build files in $output. Inspect before reuse." }
    }
    $files = @(Get-ChildItem -LiteralPath $bin -File -Recurse | Sort-Object FullName)
    $files | ForEach-Object {
        '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName).Hash,[IO.Path]::GetRelativePath($bin,$_.FullName)
    } | Set-Content -LiteralPath "$evidence/desktop.sha256" -Encoding utf8
    Invoke-LoggedDotnet test (@('test','tests/Merch.Tests/Merch.Tests.csproj','-c','Release',
        '--no-build','--no-restore','--results-directory',$evidence,'--logger','trx;LogFileName=results.trx') + $options)
    $counters = ([xml](Get-Content -LiteralPath "$evidence/results.trx" -Raw)).TestRun.ResultSummary.Counters
    if ([int]$counters.total -lt 1 -or $counters.passed -ne $counters.total) {
        throw 'No tests, skipped tests or failures. Inspect results.trx.'
    }
    $after = Measure-LocalFiles $trees
    $summary = [ordered]@{
        edition = $Edition; runId = $RunId; sdk = (dotnet --version)
        target = 'win-x64'; desktop = $bin; fonts = $fonts
        passed = [int]$counters.passed; total = [int]$counters.total
        buildBytes = $after; growthBytes = $after - $before
        driveFreeBytes = $drive.AvailableFreeSpace
    }
    $summary | ConvertTo-Json | Set-Content -LiteralPath "$evidence/summary.json" -Encoding utf8
    Write-Host ("Build {0:N2} MiB, change {1:N2} MiB, evidence {2:N2} MiB" -f ($after/1MB),(($after-$before)/1MB),((Measure-LocalFiles $evidence)/1MB))
    Write-Host "Desktop $bin"
} finally {
    $env:TMP = $oldTmp
    $env:TEMP = $oldTemp
    if ($lock) { $lock.Dispose() }
    Pop-Location
}
