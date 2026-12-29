param(
    [string] $OutDir = (Join-Path $PSScriptRoot '..\work\native'),
    [string] $Compiler = 'C:\msys64\ucrt64\bin\g++.exe'
)
$ErrorActionPreference = 'Stop'
$previous = $env:PATH
try {
    $compiler = (Get-Command $Compiler -CommandType Application).Source
    $env:PATH = (Split-Path -Parent $compiler) + ';' + $previous
    $dir = [IO.Directory]::CreateDirectory($OutDir).FullName
    $exe = Join-Path $dir 'MenuTests.exe'
    & $compiler -std=c++20 -Wall -Wextra -Wpedantic -static -Os -s (Join-Path $PSScriptRoot 'MenuTests.cpp') -o $exe -luser32
    if ($LASTEXITCODE) { throw 'Menu test compilation failed.' }
    & $exe
    if ($LASTEXITCODE) { throw 'Menu test failed.' }
}
finally { $env:PATH = $previous }
