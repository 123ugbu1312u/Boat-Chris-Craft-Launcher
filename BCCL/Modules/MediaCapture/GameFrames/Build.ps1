param([Parameter(Mandatory)][string]$Libraries)
$ErrorActionPreference = 'Stop'
$build = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '../../../../../Temp/recording-real-frames/agent-build')).FullName
$parts = Join-Path $build ([Guid]::NewGuid().ToString('N'))
$transform = [IO.Directory]::CreateDirectory((Join-Path $parts 'transform')).FullName
$render = [IO.Directory]::CreateDirectory((Join-Path $parts 'render')).FullName
$asm = (Resolve-Path (Join-Path $Libraries 'org/ow2/asm/asm/9.10.1/asm-9.10.1.jar')).Path
$lwjgl = @('lwjgl', 'lwjgl-opengl', 'lwjgl-glfw') | ForEach-Object {
    (Resolve-Path (Join-Path $Libraries "org/lwjgl/$_/3.3.3/$_-3.3.3.jar")).Path
}
[IO.Compression.ZipFile]::ExtractToDirectory($asm, $transform)
Remove-Item -LiteralPath (Join-Path $transform 'module-info.class')
Copy-Item (Join-Path $PSScriptRoot 'ASM-LICENSE.txt') $transform
& javac --release 17 -d $parts (Join-Path $PSScriptRoot 'CaptureAgent.java')
if ($LASTEXITCODE) { throw 'Agent compile failed' }
& javac --release 17 -classpath $asm -d $transform (Join-Path $PSScriptRoot 'Transform.java')
if ($LASTEXITCODE) { throw 'Transformer compile failed' }
& javac --release 17 -classpath ($lwjgl -join ';') -d $render (Join-Path $PSScriptRoot 'FrameTap.java')
if ($LASTEXITCODE) { throw 'OpenGL capture compile failed' }
$manifest = Join-Path $build 'MANIFEST.MF'
Set-Content -LiteralPath $manifest -Encoding ascii -Value 'Premain-Class: bccl.capture.CaptureAgent'
& jar --create --file (Join-Path $PSScriptRoot '../../../Resources/game-frames.jar') --manifest $manifest -C $parts .
if ($LASTEXITCODE) { throw 'Agent packaging failed' }
