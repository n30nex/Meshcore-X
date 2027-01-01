#requires -Version 7.4
# Only the isolated feature preview may also be packaged from a local checkout.
param([switch]$LocalPreview)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Set-Location (Split-Path -Parent $PSScriptRoot)
$revision = git rev-parse --verify HEAD
if ($LocalPreview -and ($env:XcanPatchPreview -ne 'true' -or $env:GITHUB_ACTIONS)) {
    throw 'Local packaging is restricted to an isolated feature preview outside Actions.'
}
if ($LASTEXITCODE -ne 0 -or $revision -notmatch '^[0-9a-f]{40}$' -or (!$LocalPreview -and $revision -ne $env:GITHUB_SHA)) {
    throw 'The checkout does not match the Actions commit.'
}
git diff --quiet HEAD --
if ($LASTEXITCODE -ne 0) { throw 'Tracked build inputs changed after checkout.' }

$name = 'MeshCore-XCAN'
$product = $name
$props = [xml](Get-Content -LiteralPath Directory.Build.props -Raw)
$version = $props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($env:XcanPatchPreview -eq 'true' -or $env:XcanUpdaterPreview -eq 'true' -or $env:PerformancePreview -eq 'true') {
    $label = if ($env:XcanPatchPreview -eq 'true') { 'XcanPatchPreview' }
        elseif ($env:XcanUpdaterPreview -eq 'true') { 'UpdaterPreview' } else { 'PerformancePreview' }
    $preview = $props.SelectSingleNode("/Project/PropertyGroup[@Label='$label']")
    $product = $preview.Product
    $name = $product.Replace(' ', '-')
    $version = $preview.Version
} elseif ($env:XcanUiPreview -eq 'true') {
    $name = 'MeshCore-XCAN-UI-Preview-8'
    $product = 'MeshCore-XCAN UI Preview 8'
    $version = '1.9.1-xcan.preview.8'
}
if ($version -like '1.5.0-xcan.preview.*') {
    if ($env:GITHUB_EVENT_NAME -ne 'pull_request') { throw 'Preview packages are for pull request validation only.' }
    $name = 'MeshCore-XCAN-1.5-Preview-3'
    $product = 'MeshCore-XCAN 1.5 Preview 3'
}
$program = Get-Item -LiteralPath "dist/$name-x64.exe"
if ($program.VersionInfo.ProductName -ne $product) {
    throw 'The product does not match the selected XCAN build.'
}
if ($program.VersionInfo.ProductVersion -ne "$version+$revision") {
    throw 'The program version and source commit do not match the checkout.'
}

$work = New-Item -ItemType Directory -Path "artifacts/xcan/$name"
$zip = Join-Path $program.DirectoryName "$name-x64.zip"
# Only tracked source goes into the source archive. Never copy the workspace or a runtime profile.
$tracked = git ls-files
if ($LASTEXITCODE -ne 0 -or $tracked -match '(?i)(^|/)(\.tokensave/|\.env($|\.)|settings\.json$|secrets\.bin$|[^/]*\.(db(-.*)?|sqlite3?|mc1backup|log|pfx|p12|pem|key)$)') {
    throw 'Check the source tree for profile data or private files before packaging.'
}
git archive --format=zip "--prefix=$name-source/" "--output=$work/$name-source.zip" $revision
if ($LASTEXITCODE -ne 0) { throw 'Could not archive the corresponding source.' }

Copy-Item -LiteralPath $program.FullName, 'XCAN.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md' -Destination $work
if ($name -eq 'MeshCore-XCAN-1.5-Preview-3') {
    Copy-Item -LiteralPath 'XCAN-1.5-PREVIEW.md' -Destination $work
}
Copy-Item -LiteralPath licenses -Recurse -Destination $work
@(
    "$name $version for Windows x64"
    'Unsigned community build. See LICENSE and THIRD-PARTY-NOTICES.md.'
    "Source commit $revision"
    "Source archive $name-source.zip"
    if ($env:XcanPatchPreview -eq 'true') {
        "Preview. Uses $($preview.XcanProfile). Disconnect any other app before connecting the same radio."
    } else {
        "$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/tree/$revision"
        "$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID"
    }
) | Set-Content -LiteralPath "$work/BUILD.txt" -Encoding utf8NoBOM

# Hash each payload file and check the actual compressed entries before upload.
$hashes = [ordered]@{}
Get-ChildItem -LiteralPath $work -File -Recurse -Force | Sort-Object FullName | ForEach-Object {
    $relative = [IO.Path]::GetRelativePath($work.FullName, $_.FullName).Replace('\', '/')
    $hashes[$relative] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
}
$manifest = "$work/SHA256SUMS.txt"
$hashes.Keys | ForEach-Object { "$($hashes[$_])  $_" } | Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
$hashes['SHA256SUMS.txt'] = (Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.Compression.ZipFile]::CreateFromDirectory($work.FullName, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    foreach ($file in $hashes.Keys) {
        $stream = $archive.GetEntry("$name/$file").Open()
        try { $actual = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
        if ($hashes[$file] -ne $actual) { throw "Archive verification failed for $file." }
    }
} finally { $archive.Dispose() }

$checksum = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
"$checksum  $name-x64.zip" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
Write-Output "$name $version ($revision) SHA-256 $checksum"

# The isolated preview already carries its version in the archive name.
if ($env:XcanPatchPreview -eq 'true') {
    if ($env:GITHUB_OUTPUT) { "download=dist/$name-x64.zip" >> $env:GITHUB_OUTPUT }
    return
}
# The updater still needs the original ZIP and checksum under their exact names.
$download = python -IB "$PSScriptRoot/zip_download.py" $zip $version
if ($LASTEXITCODE -ne 0 -or !$download) { throw 'Failed to prepare versioned Windows download.' }
if ($env:GITHUB_OUTPUT) { "download=dist/$download" >> $env:GITHUB_OUTPUT }
