$ErrorActionPreference = 'Stop'
$daemon = Join-Path $PSScriptRoot '../../ThirdParty/MSLX/MSLX.Daemon'
$output = New-Item (Join-Path $PSScriptRoot '../../../Temp/mslx-release') -ItemType Directory -Force
$stage = (New-Item (Join-Path $output ([IO.Path]::GetRandomFileName())) -ItemType Directory).FullName
try {
    dotnet publish $daemon -c Release -r win-x64 --self-contained false -p:DebugType=None -o $stage
    if ($LASTEXITCODE) { throw 'MSLX daemon publish failed.' }
    $assets=Get-Content "$daemon/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable -Depth 100
    $pack=$assets.project.frameworks['net8.0'].downloadDependencies | Where-Object name -eq 'Microsoft.AspNetCore.App.Runtime.win-x64'
    $version=([regex]::Match($pack.version,'\d+\.\d+\.\d+')).Value
    $lib=$assets.packageFolders.Keys | ForEach-Object {Join-Path $_ "microsoft.aspnetcore.app.runtime.win-x64/$version/runtimes/win-x64/lib/net8.0"} | Where-Object {Test-Path $_} | Select-Object -First 1
    if(!$lib){throw 'ASP.NET Core runtime pack missing'}
    # The desktop runtime supplies Microsoft.NETCore.App. Ship only the additional web assemblies.
    $config=Get-Content "$stage/MSLX-Daemon.runtimeconfig.json" -Raw | ConvertFrom-Json -AsHashtable
    $config.runtimeOptions.frameworks=@($config.runtimeOptions.frameworks | Where-Object name -ne 'Microsoft.AspNetCore.App')
    $config | ConvertTo-Json -Depth 20 | Set-Content "$stage/MSLX-Daemon.runtimeconfig.json" -Encoding utf8NoBOM
    $deps=Get-Content "$stage/MSLX-Daemon.deps.json" -Raw | ConvertFrom-Json -AsHashtable -Depth 100
    $target=$deps.targets[$deps.runtimeTarget.name]
    $runtime=$target[($target.Keys | Where-Object {$_ -like 'MSLX-Daemon/*'})].runtime
    foreach($dll in Get-ChildItem $lib -Filter *.dll){
        if(Test-Path "$stage/$($dll.Name)"){continue}
        Copy-Item $dll.FullName $stage
        $runtime[$dll.Name]=@{}
    }
    $deps | ConvertTo-Json -Depth 100 -Compress | Set-Content "$stage/MSLX-Daemon.deps.json" -Encoding utf8NoBOM
    $zip = "$stage.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::SmallestSize, $false)
    Move-Item -LiteralPath $zip -Destination (Join-Path $output 'MSLX-Daemon.zip') -Force
} finally {
    if ((Split-Path $stage -Parent) -eq $output.FullName) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
