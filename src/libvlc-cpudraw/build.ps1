# Builds libcpudraw_plugin.dll (x64) next to this file, with the C compiler of Zig:
#   pip install ziglang==0.17.1
#   ./build.ps1 [-Zig path\to\zig.exe]
param([string]$Zig)
$ErrorActionPreference = 'Stop'
$sdk = Join-Path $env:USERPROFILE '.nuget\packages\videolan.libvlc.windows\3.0.24\build\x64'
$arguments = 'cc', '-target', 'x86_64-windows-gnu', '-shared', '-O3', '-s', '-std=gnu11', '-Wall',
    '-D__PLUGIN__', '-DMODULE_STRING="cpudraw"', '-DMODULE_NAME=cpudraw', '-DMODULE_SYMBOL=3_0_0f', 
    '-I', "$sdk\include\vlc\plugins", '-o', "$PSScriptRoot\libcpudraw_plugin.dll", "$PSScriptRoot\cpudraw.c", "$sdk\libvlccore.lib", "-lgdi32", "-Wno-deprecated-declarations"
if ($Zig) { & $Zig @arguments } else { & python -m ziglang @arguments }
if ($LASTEXITCODE) { throw "zig cc: $LASTEXITCODE" }
Remove-Item "$PSScriptRoot\*.pdb", "$PSScriptRoot\*.lib" -ErrorAction Ignore
