param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../../Temp/release'),
    [string]$MicrosoftClientId = $env:BCCL_MS_CLIENT_ID,
    [string]$MicrosoftOAuthConfig = (Join-Path $PSScriptRoot 'MicrosoftOAuth.local.json'),
    [switch]$AllowUnconfiguredMicrosoftLogin,
    [long]$MaximumExecutableBytes = 250000000
)

$ErrorActionPreference = 'Stop'
# Fail before publishing a launcher whose Microsoft login cannot start.
# This value is a public application ID, never an OAuth client secret.
if ([string]::IsNullOrWhiteSpace($MicrosoftClientId) -and (Test-Path -LiteralPath $MicrosoftOAuthConfig -PathType Leaf)) {
    $oauthConfig = Get-Content -LiteralPath $MicrosoftOAuthConfig -Raw | ConvertFrom-Json
    $MicrosoftClientId = [string]$oauthConfig.clientId
}
if ([string]::IsNullOrWhiteSpace($MicrosoftClientId) -and !$AllowUnconfiguredMicrosoftLogin) {
    throw '发布包缺少 Microsoft 登录配置。请设置 BCCL_MS_CLIENT_ID、提供 -MicrosoftClientId，或填写 scripts/MicrosoftOAuth.local.json。'
}
if (![string]::IsNullOrWhiteSpace($MicrosoftClientId)) {
$clientGuid = [Guid]::Empty
if (![Guid]::TryParse($MicrosoftClientId.Trim(), [ref]$clientGuid) -or $clientGuid -eq [Guid]::Empty) {
    throw 'MicrosoftClientId 必须是 Microsoft Entra 应用注册页提供的有效应用程序（客户端）ID。'
}
$MicrosoftClientId = $clientGuid.ToString('D')
} else {
    Write-Warning '此包是未配置 Microsoft 登录的测试包。'
}
$repositoryRoot = Split-Path $PSScriptRoot -Parent
$project = Join-Path $repositoryRoot 'BCCL/BCCL.csproj'
$outputPath = [System.IO.Path]::GetFullPath($OutputDirectory)
# Always publish into a fresh folder. Stale hostfxr/coreclr DLLs can make a
# framework-dependent app search the wrong location for the installed runtime.
$temporaryRoot = [System.IO.Path]::GetFullPath((Join-Path $repositoryRoot '../Temp'))
$publishPath = Join-Path $temporaryRoot ('publish-' + [Guid]::NewGuid().ToString('N'))

# Keep the EXE, splash and in-app logos on the same rounded silhouette.
& powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Branding/Build-Icons.ps1')
if ($LASTEXITCODE -ne 0) { throw 'BCCL icon generation failed.' }
& node (Join-Path $PSScriptRoot 'MCTier/Sync-Branding.mjs')
if ($LASTEXITCODE -ne 0) { throw 'Multiplayer icon synchronization failed.' }

& (Join-Path $PSScriptRoot 'Packaging/Build-MSLX.ps1')

# Bundle the complete verified multiplayer runtime before compiling the launcher.
# Only the final launcher EXE needs to be copied to the user's computer.
$multiplayerBundle = & (Join-Path $PSScriptRoot 'MCTier/Pack-SingleFile.ps1')
if (!$multiplayerBundle.Archive -or !$multiplayerBundle.Manifest) { throw 'Multiplayer bundle preparation failed.' }

$previousMicrosoftClientId = $env:BCCL_MS_CLIENT_ID
try {
    $env:BCCL_MS_CLIENT_ID = $MicrosoftClientId
    & dotnet publish $project -c Release -r win-x64 --self-contained false `
        "-p:AllowUnconfiguredMicrosoftLogin=$($AllowUnconfiguredMicrosoftLogin.IsPresent)" `
        "-p:MCTierBundleArchive=$($multiplayerBundle.Archive)" `
        "-p:MCTierBundleManifest=$($multiplayerBundle.Manifest)" `
        -p:PublishProfile=BCCL -o $publishPath --nologo -v minimal `
        '-clp:ErrorsOnly;Summary'
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed: $LASTEXITCODE" }
} finally {
    $env:BCCL_MS_CLIENT_ID = $previousMicrosoftClientId
}

$publishedExe = Join-Path $publishPath 'BCCL.exe'
if (!(Test-Path -LiteralPath $publishedExe -PathType Leaf)) {
    throw 'The single-file executable was not generated.'
}
if ($MaximumExecutableBytes -gt 0 -and (Get-Item -LiteralPath $publishedExe).Length -ge $MaximumExecutableBytes) {
    throw "The complete single-file EXE exceeds the size budget ($MaximumExecutableBytes bytes)."
}
$externalLibraries = @(Get-ChildItem -LiteralPath $publishPath -Filter '*.dll' -Recurse -File)
if ($externalLibraries.Count -gt 0) {
    throw 'Publish left external DLLs. Expected a single-file EXE.'
}

New-Item -ItemType Directory -Path $outputPath -Force | Out-Null
$destination = Join-Path $outputPath 'Boat Chris Craft Launcher.exe'
Copy-Item -LiteralPath $publishedExe -Destination $destination -Force
# A Low integrity label inherited from the output directory makes Windows prompt before launch.
& icacls.exe $destination /setintegritylevel M | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Could not set the published launcher to normal Windows integrity.' }
# Rename only the apphost; the bundled assembly name must match WPF pack URIs.
Copy-Item -LiteralPath (Join-Path $repositoryRoot 'LICENSE') -Destination (Join-Path $outputPath 'LICENSE-UPSTREAM.txt') -Force
Copy-Item -LiteralPath (Join-Path $repositoryRoot 'BCCL/LICENCE') -Destination (Join-Path $outputPath 'LICENCE-UPSTREAM.txt') -Force
Get-FileHash -LiteralPath $destination -Algorithm SHA256
Get-Item -LiteralPath $destination | Select-Object FullName, Length
Write-Output "Multiplayer payload embedded: $($multiplayerBundle.FileCount) files, SHA256 $($multiplayerBundle.Sha256)"
