# Builds the self-contained single-file MeshCore programs into .\dist — precompiled (ReadyToRun) and uncompressed so they
# start quickly (bigger files, faster starts).
param([string[]]$Runtimes = @("win-arm64", "win-x64"))
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$version = ([xml](Get-Content -LiteralPath "$root\Directory.Build.props" -Raw)).Project.PropertyGroup[0].Version
$name = if ($env:XcanPatchPreview -eq 'true') { ([xml](Get-Content -LiteralPath "$root/Directory.Build.props" -Raw)).SelectSingleNode("/Project/PropertyGroup[@Label='XcanPatchPreview']").Product.Replace(' ', '-') }
    elseif ($env:XcanUpdaterPreview -eq 'true') { 'MeshCore-XCAN-Updater-Preview' }
    elseif ($env:PerformancePreview -eq 'true') { 'MeshCore-XCAN-Performance-Preview-8' }
    elseif ($env:XcanUiPreview -eq 'true') { 'MeshCore-XCAN-UI-Preview-8' }
    elseif ($version -like '1.5.0-xcan.preview.*') { 'MeshCore-XCAN-1.5-Preview-3' }
    else { 'MeshCore-XCAN' }
New-Item -ItemType Directory -Force -Path "$root\dist" | Out-Null
foreach ($rid in $Runtimes) {
    $out = "$root\artifacts\$rid"
    dotnet publish "$root\src\MC1.Windows\MC1.Windows.csproj" -c Release -f net10.0-windows10.0.19041.0 -r $rid --self-contained `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishReadyToRun=true -p:PublishReadyToRunComposite=false -p:DebugType=none -o $out
    if ($LASTEXITCODE -ne 0) { throw "publish failed for $rid" }
    $arch = $rid.Replace("win-", "")
    Copy-Item "$out\MeshCoreOne.exe" "$root\dist\$name-$arch.exe" -Force
    Write-Host "dist\$name-$arch.exe"
}
