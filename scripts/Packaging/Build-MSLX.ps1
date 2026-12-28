$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '../../ThirdParty/MSLX'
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
    & (Join-Path $PSScriptRoot 'Pack-MSLX.ps1')
} finally {
    Pop-Location
}
