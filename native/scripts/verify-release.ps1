#requires -Version 7.2
[CmdletBinding(DefaultParameterSetName="Source")]
param(
    [Parameter(Mandatory)][ValidateSet('full','lite')][string]$Edition,
    [string]$Runtime = 'win-x64',
    [Parameter(Mandatory,ParameterSetName="Published")][string]$Payload,
    [Parameter(Mandatory,ParameterSetName="Local")][string]$BuildDirectory
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$meta = Get-Content -LiteralPath "$root/build/release.json" -Raw | ConvertFrom-Json
$spec = $meta.editions.$Edition
if (!$spec -or $spec.msbuildEdition -ne $Edition) { throw "Edition unavailable in this checkout: $Edition" }
if ($meta.version -notmatch '^[0-9]+[.][0-9]+[.][0-9]+$' -or $meta.versionTag -cne "v$($meta.version)") { throw 'Invalid release version or tag.' }

# Query MSBuild without restore or compilation. Resolve the SDK from this checkout's global.json.
Push-Location -LiteralPath $root
try {
    $json = & dotnet msbuild src/Merch.Desktop.Avalonia/Merch.Desktop.Avalonia.csproj -nologo `
        -getItem:Content -getProperty:Version,TargetFramework,MerchEdition -p:Configuration=Release `
        "-p:MerchEdition=$($spec.msbuildEdition)" "-p:RuntimeIdentifier=$Runtime"
    if ($LASTEXITCODE) { throw 'Cannot evaluate the desktop project.' }
    $build = ($json | Out-String) | ConvertFrom-Json
} finally { Pop-Location }
if ($build.Properties.Version -cne $meta.version -or $build.Properties.TargetFramework -cne $meta.targetFramework -or
    $build.Properties.MerchEdition -cne $spec.msbuildEdition) { throw 'MSBuild and release.json disagree.' }
$titles = Get-Content -LiteralPath "$root/src/Merch.Core/I18n.cs" -Raw
$versions = [regex]::Matches($titles, 'TerraForge[^"]*? (v[0-9]+[.][0-9]+[.][0-9]+)')
if ($versions.Count -ne 4 -or @($versions | Where-Object { $_.Groups[1].Value -cne $meta.versionTag }).Count) {
    throw 'Check the four Chinese and English window titles in I18n.cs.'
}
$catalog = Get-Content -LiteralPath "$root/assets/catalog.json" -Raw | ConvertFrom-Json
$templates = @($catalog.templates | Where-Object { $_.editions -contains $Edition })
$ids = @($templates.id | Sort-Object -Unique)
if ($ids.Count -ne $spec.expectedTemplates -or $ids.Count -ne $templates.Count) { throw 'Wrong template set.' }
if ($Edition -eq 'lite' -and ($ids -join ',') -cne 'elite,pass1,pass2,ram') { throw 'Unexpected Lite template IDs.' }
$fonts = @(@($catalog.sharedFonts) + @($templates | ForEach-Object { $_.privateFonts }) | Sort-Object -Unique)
if ($fonts.Count -ne $spec.expectedFonts -or ($fonts -contains 'SourceHanSerifSC-Bold.otf') -ne $spec.expectsSourceHanSerif) {
    throw 'Font metadata mismatch.'
}
if (!$meta.editions.full -and ($fonts -join ',') -cne 'BebasNeue-Bold.otf,MiSansVF.ttf') { throw 'Public Lite allows only Bebas Neue and MiSans.' }

$files = @{}
foreach ($item in $build.Items.Content) {
    if ($item.CopyToPublishDirectory -notin 'Always','PreserveNewest','IfDifferent') { continue }
    $name = $item.Link.Replace('\','/')
    if ($name -notmatch '^assets/.+[.](json|ttf|otf|ico|png|svg)$' -or $name -eq 'assets/edition.json' -or
        $files.ContainsKey($name) -or !(Test-Path -LiteralPath $item.FullPath -PathType Leaf)) { throw "Invalid release asset: $name" }
    $files[$name] = $item.FullPath
}
foreach ($name in 'assets/catalog.json','assets/shared/app-icon.png','assets/shared/app-icon.ico','assets/templates/topo-bg.svg') {
    if (!$files.ContainsKey($name)) { throw "Missing asset: $name" }
}
$publishedFonts = @($files.Keys | Where-Object { $_ -match '[.](otf|ttf)$' } | Sort-Object)
if (($publishedFonts -join ',') -cne (($fonts | ForEach-Object { "assets/fonts/$_" }) -join ',')) { throw 'MSBuild font selection differs from the catalog.' }
if ($Payload -or $BuildDirectory) {
    $target = if ($Payload) { $Payload } else { $BuildDirectory }
    $dir = (Get-Item -LiteralPath $target).FullName
    if ($Payload -and !(Test-Path -LiteralPath "$dir/assets/edition.json" -PathType Leaf)) { throw 'Missing edition marker.' }
    $remaining = $files.Clone()
    foreach ($file in Get-ChildItem -LiteralPath $dir -File -Force -Recurse) {
        $name = [IO.Path]::GetRelativePath($dir,$file.FullName).Replace('\','/')
        if ($name -match '(^|/)(user-data|external-templates|release_package)/|[.](akmt|tfproj)$' -or ($Payload -and $file.Extension -eq '.pdb')) { throw "Excluded file: $name" }
        if ($name -eq 'assets/edition.json') {
            $marker = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
            if ($marker.edition -ne $Edition -or $marker.version -cne $meta.version -or $marker.runtime -ne $Runtime) { throw 'Wrong edition marker.' }
            continue
        }
        if ($name -notlike 'assets/*' -and $name -notmatch '[.](otf|ttf)$') { continue }
        if (!$remaining.ContainsKey($name) -or (Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $remaining[$name]).Hash) {
            throw "Unexpected or changed release asset: $name"
        }
        $remaining.Remove($name)
    }
    if ($remaining.Count) { throw "Missing payload assets: $($remaining.Keys -join ', ')" }
}
[pscustomobject]@{
    Edition = $spec.msbuildEdition
    Version = $meta.versionTag
    Runtime = $Runtime
    Templates = $ids.Count
    Fonts = $fonts.Count
    Assets = $files.Count
    Checked = if ($Payload) { "Payload" } elseif ($BuildDirectory) { "Build" } else { "Source" }
}
