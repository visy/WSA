[CmdletBinding()]
param(
    [string]$OutDir = (Join-Path $PSScriptRoot '..\work\shell'),
    [string]$Compiler = 'C:\msys64\ucrt64\bin\g++.exe',
    [switch]$Test
)
$ErrorActionPreference = 'Stop'
$previousPath = $env:PATH
try {
    $Compiler = (Get-Command $Compiler -CommandType Application).Source
    $env:PATH = (Split-Path -Parent $Compiler) + ';' + $previousPath
    $OutDir = (New-Item -ItemType Directory -Force -Path $OutDir).FullName
    $dll = Join-Path $OutDir 'AmigaShell.dll'
    $common = @('-std=c++17','-Wall','-Wextra','-Wpedantic','-m64','-static','-Os','-s')
    $libs = @('-lole32','-luuid','-lshell32','-lshlwapi','-luser32')
    & $Compiler @common -shared -fno-rtti -fno-exceptions (Join-Path $PSScriptRoot 'Explorer.cpp') -o $dll @libs
    if ($LASTEXITCODE) { throw "AmigaShell.dll build failed ($LASTEXITCODE)" }
    if ($Test) {
        $smoke = Join-Path $OutDir 'Smoke.exe'
        & $Compiler @common -municode (Join-Path $PSScriptRoot 'Smoke.cpp') -o $smoke @libs
        if ($LASTEXITCODE) { throw "Explorer test build failed ($LASTEXITCODE)" }
        & $smoke
        if ($LASTEXITCODE) { throw "Explorer test failed ($LASTEXITCODE)" }
    }
}
finally {
    $env:PATH = $previousPath
}
