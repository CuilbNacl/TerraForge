#requires -Version 7.2
<#
.SYNOPSIS
Run one trusted local C# probe with an existing verify-local desktop and isolated evidence.
.DESCRIPTION
The probe takes three arguments (desktop, input file, evidence directory).
Run from the checkout that owns the probe and its input. The desktop can belong
to a second checkout. No source or input is placed in the desktop folder.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$DesktopRun,
    [Parameter(Mandatory)][string]$InputFile,
    [string]$Template,
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,47}$')]
    [string]$RunId = (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$run = (Get-Item -LiteralPath $DesktopRun).FullName
$sourcePath = (Get-Item -LiteralPath $Source).FullName
$inputPath = (Get-Item -LiteralPath $InputFile).FullName
if ($Template) {
    $templatePath = (Get-Item -LiteralPath $Template).FullName
    if ([IO.Path]::GetExtension($templatePath) -ne '.akmt' -or
        !(Get-Content -Raw -LiteralPath "$root/build/release.json" | ConvertFrom-Json).editions.full) {
        throw 'External templates require an isolated private checkout.'
    }
}
$summary = Get-Content -Raw -LiteralPath "$run/summary.json" | ConvertFrom-Json
$bin = $summary.desktop
$edition = $summary.edition
if ($edition -notin 'Full','Lite' -or $summary.target -ne 'win-x64' -or $summary.passed -lt 1 -or
    $summary.passed -ne $summary.total) { throw 'A successful local desktop run is required.' }
if ([IO.Path]::GetExtension($sourcePath) -ne '.cs') { throw 'Expected a C# probe.' }
$checkout = [IO.Path]::GetFullPath("$run/../../../..")
$desktopRoot = [IO.Path]::GetFullPath("$checkout/src/Merch.Desktop.Avalonia/obj/qa-local/$edition/bin/")
if (!$bin.StartsWith($desktopRoot,[StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected desktop location.' }
$evidence = Join-Path $root "obj/qa-evidence/$RunId/probe-$edition"
if (Test-Path -LiteralPath $evidence) { throw "Evidence exists at $evidence" }
$work = Join-Path $root "obj/qa-local/probes/$edition"
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' }
$oldTmp = $env:TMP
$oldTemp = $env:TEMP
$guard = $lock = $null
Push-Location -LiteralPath $root
try {
    $guard = [IO.File]::Open("$checkout/obj/qa-local/$edition/verify.lock",'Open','Read','Read')
    [void][IO.Directory]::CreateDirectory($work)
    $lock = [IO.File]::Open("$work/probe.lock",'OpenOrCreate','ReadWrite','None')
    $manifest = Get-Content -LiteralPath "$run/desktop.sha256"
    $actual = Get-ChildItem -LiteralPath $bin -Recurse -File | Sort-Object FullName | ForEach-Object {
        '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName).Hash,[IO.Path]::GetRelativePath($bin,$_.FullName)
    }
    if (Compare-Object $manifest $actual -CaseSensitive) { throw 'Desktop changed. Select a matching verification run.' }
    [void](New-Item -ItemType Directory -Path $evidence)
    $env:TMP = $env:TEMP = [IO.Directory]::CreateDirectory("$work/tmp").FullName
    $options = @('-m:1','-p:NuGetAudit=false','-p:UseSharedCompilation=false',
        "-p:MerchEdition=$edition","-p:QaBin=$bin","-p:ProbeSource=$sourcePath",
        "-p:BaseOutputPath=$work/bin/","-p:BaseIntermediateOutputPath=$work/intermediate/",
        "-p:RestoreSources=$packages")
    # Different probes can have older timestamps than the previous assembly.
    & dotnet build build/LocalProbe.csproj -c Release --no-incremental @options 2>&1 |
        Tee-Object -FilePath "$evidence/build.log" | Out-Host
    if ($LASTEXITCODE) { throw 'Probe compilation failed.' }
    $tfm = (Get-Content -LiteralPath "$root/build/release.json" -Raw | ConvertFrom-Json).targetFramework
    $dll = "$work/bin/Release/$tfm/LocalProbe.dll"
    $app = "$bin/Merch.Desktop.Avalonia"
    $inputs = @($sourcePath,$dll,$inputPath,"$run/desktop.sha256")
    if ($Template) {
        $templates = [IO.Directory]::CreateDirectory("$evidence/portable/user-data/templates")
        Copy-Item -LiteralPath $templatePath -Destination $templates.FullName
        $inputs += $templatePath
    }
    Get-FileHash -LiteralPath $inputs |
        Select-Object Path,Hash | ConvertTo-Json | Set-Content -LiteralPath "$evidence/inputs.json"
    & dotnet exec --depsfile "$app.deps.json" --runtimeconfig "$app.runtimeconfig.json" $dll $bin $inputPath $evidence 2>&1 |
        Tee-Object -FilePath "$evidence/result.log" | Out-Host
    if ($LASTEXITCODE) { throw "Probe failed. See $evidence/result.log" }
    Write-Host "Probe evidence $evidence"
} finally {
    $env:TMP = $oldTmp
    $env:TEMP = $oldTemp
    if ($lock) { $lock.Dispose() }
    if ($guard) { $guard.Dispose() }
    Pop-Location
}
