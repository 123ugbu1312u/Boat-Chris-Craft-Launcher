$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '../../ThirdParty/MSLX'
$output = Join-Path $PSScriptRoot '../../../Temp/mslx-release'
Push-Location (Join-Path $source 'MSLX.WebPanel')
try {
    pnpm install --ignore-scripts --frozen-lockfile
    if ($LASTEXITCODE) { throw 'MSLX dependency installation failed.' }
    node sync-version.js
    if ($LASTEXITCODE) { throw 'MSLX version sync failed.' }
    pnpm exec vite build --mode release
    if ($LASTEXITCODE) { throw 'MSLX web panel build failed.' }
    node generate-build-info.js
    if ($LASTEXITCODE -or !(Test-Path '../MSLX.Daemon/Frontend/index.html')) { throw 'MSLX panel packaging failed.' }
    dotnet publish ../MSLX.Daemon -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o $output
    if ($LASTEXITCODE) { throw 'MSLX daemon publish failed.' }
} finally {
    Pop-Location
}
