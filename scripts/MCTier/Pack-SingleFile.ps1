param()
$ErrorActionPreference = 'Stop'
$sourceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$work = Join-Path (Split-Path $sourceRoot -Parent) ('Temp/MCTier-embedded/SingleFile/' + [Guid]::NewGuid().ToString('N'))
$stage = Join-Path $work 'stage'
New-Item -ItemType Directory -Path $stage -Force | Out-Null
& (Join-Path $PSScriptRoot 'Stage-Embedded.ps1') -OutputDirectory $stage | Out-Null
$runtime = Join-Path $stage 'Extensions/Multiplayer/MCTier'
# Only strip the verified upstream pack from the staged executable.
if (-not ('BCCL.Build.Multiplayer.EmbeddedEmojiVerifier' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot 'EmbeddedEmojiVerifier.cs')
}
$embeddedEmojiHash = [BCCL.Build.Multiplayer.EmbeddedEmojiVerifier]::Verify(
    (Join-Path $runtime 'MCTier.exe'), (Join-Path $runtime 'builtin-emoji/builtin-v3.pack.gz'))
Write-Host "Verified cloud emoji pack: $embeddedEmojiHash"
$executable = Join-Path $runtime 'MCTier.exe'
[BCCL.Build.Multiplayer.EmbeddedEmojiVerifier]::RemoveStagedPack($executable)
$stampPath = Join-Path $runtime 'embedded-build.json'
$stamp = Get-Content -LiteralPath $stampPath -Raw | ConvertFrom-Json
$stamp.sha256 = (Get-FileHash -LiteralPath $executable).Hash
$stamp | ConvertTo-Json | Set-Content -LiteralPath $stampPath -Encoding utf8
& (Join-Path $PSScriptRoot 'Pack-CompactPayload.ps1') -RuntimeDirectory $runtime -OutputDirectory $work
