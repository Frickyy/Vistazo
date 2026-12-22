# Compila Vistazo.exe con el compilador de C# que ya trae Windows. No hace falta instalar nada.
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot 'src'
$exe = Join-Path $PSScriptRoot 'Vistazo.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /nowarn:649 /codepage:65001 `
    "/out:$exe" "/win32icon:$src\vistazo.ico" "/win32manifest:$src\app.manifest" /r:System.Windows.Forms.dll /r:System.Drawing.dll "$src\*.cs"
if ($LASTEXITCODE) { throw 'La compilacion ha fallado' }
Copy-Item "$src\app.config" "$exe.config" -Force
# Antes se llamaba Reproductor.exe: si Windows todavia abre los archivos con ese nombre, que sea esta misma version.
$old = Join-Path $PSScriptRoot 'Reproductor.exe'
if (Test-Path $old) { Copy-Item $exe $old -Force; Copy-Item "$exe.config" "$old.config" -Force }
Write-Output "Listo: $exe"
