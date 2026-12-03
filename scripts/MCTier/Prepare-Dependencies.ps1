param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$cache = Join-Path $PSScriptRoot '../../../Temp/MCTier-embedded/Dependencies'
New-Item -ItemType Directory -Path $cache, $OutputDirectory -Force | Out-Null
$vcUrl = 'https://download.visualstudio.microsoft.com/download/pr/45d3b8dd-bced-4b37-9974-142f748d710c/4aaf54db0bfc9435f7c3660e1a00237a4b556042bfeea64bde44c2e0194e6ee5/Microsoft.VC.14.44.17.14.CRT.Redist.X64.base.vsix'
$vcHash = '4AAF54DB0BFC9435F7C3660E1A00237A4B556042BFEEA64BDE44C2E0194E6EE5'
$archive = Join-Path $cache 'vc-runtime-x64.vsix'
if (!(Test-Path -LiteralPath $archive)) { Invoke-WebRequest $vcUrl -OutFile $archive }
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $vcHash) { throw 'VC runtime archive checksum mismatch.' }
Add-Type -AssemblyName System.IO.Compression
$zip = [IO.Compression.ZipFile]::OpenRead([IO.Path]::GetFullPath($archive))
try {
    $libraries = @($zip.Entries | Where-Object FullName -Match '^Contents/VC/Redist/MSVC/[^/]+/x64/Microsoft\.VC143\.CRT/[^/]+\.dll$')
    if (!($libraries.Name -contains 'vcruntime140.dll') -or !($libraries.Name -contains 'vcruntime140_1.dll')) { throw 'VC runtime package is incomplete.' }
    foreach ($library in $libraries) {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($library, (Join-Path $OutputDirectory $library.Name), $true)
    }
} finally { $zip.Dispose() }
$webViewUrl = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703'
$bootstrapper = Join-Path $cache 'MicrosoftEdgeWebview2Setup.exe'
if (!(Test-Path -LiteralPath $bootstrapper)) { Invoke-WebRequest $webViewUrl -OutFile $bootstrapper }
$signature = Get-AuthenticodeSignature -LiteralPath $bootstrapper
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation(?:,|$)') {
    throw 'WebView2 bootstrapper has no valid Microsoft signature.'
}
$prerequisites = Join-Path $OutputDirectory 'prerequisites'
New-Item -ItemType Directory -Path $prerequisites -Force | Out-Null
Copy-Item -LiteralPath $bootstrapper -Destination $prerequisites -Force
@"
Microsoft Visual C++ Runtime 14.44.35211 x64
Source: $vcUrl
Archive SHA256: $vcHash
Redistribution terms: https://learn.microsoft.com/visualstudio/releases/2022/redistribution

Microsoft Edge WebView2 Evergreen Bootstrapper
Source: $webViewUrl
SHA256: $((Get-FileHash -LiteralPath $bootstrapper -Algorithm SHA256).Hash)
License and distribution: https://developer.microsoft.com/microsoft-edge/webview2/
The Microsoft-signed installer runs only when the WebView2 Runtime is absent.
"@ | Set-Content -LiteralPath (Join-Path $prerequisites 'Microsoft-runtime-notices.txt') -Encoding utf8NoBOM
Write-Output 'Verified Microsoft VC++ app-local libraries and signed WebView2 bootstrapper.'
