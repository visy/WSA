# Run in PowerShell 7 from a checkout. All generated files go in work/ or dist/.
[CmdletBinding()]
param(
    [string] $SourceZip, [string] $LibZip, [string] $Engine,
    [string] $ArosCpp, [switch] $Test, [switch] $Live,
    [string] $Compiler = 'C:\msys64\ucrt64\bin\g++.exe'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
function Assert-WSAExit([string] $step) {
    if ($LASTEXITCODE) { throw "$step failed with exit code $LASTEXITCODE." }
}
Push-Location $PSScriptRoot
try {
    if (!$Engine) {
        & .\tools\build-engine.ps1 -SourceZip $SourceZip -LibZip $LibZip
        $Engine = 'work\engine\bin\winuae64.exe'
    }
    if (!$ArosCpp) { $ArosCpp = 'work\engine\stage\src\aros.rom.cpp' }
    $ArosCpp = (Resolve-Path -LiteralPath $ArosCpp).Path
    $Engine = (Resolve-Path -LiteralPath $Engine).Path
    $dest = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'dist')).FullName
    foreach ($dir in 'engine','firmware','examples','licenses','docs') {
        [void][IO.Directory]::CreateDirectory((Join-Path $dest $dir))
    }
    foreach ($generator in 'make_demo','make_window','make_wbstart') {
        python -B ".\tools\$generator.py"
        Assert-WSAExit $generator
    }
    python -B .\firmware\build.py $ArosCpp work\firmware
    Assert-WSAExit 'Firmware build'
    & .\shell\build.ps1 -Test:$Test -Compiler $Compiler
    $common = @('-c','Release','-p:TargetPlatformDisplayName=Windows','-p:NuGetAudit=false',
                '-p:UseSharedCompilation=false','--ignore-failed-sources')
    if ($Test -or $Live) {
        dotnet build tests @common
        Assert-WSAExit 'Test build'
        $run = '.\tests\bin\Release\net8.0-windows\Tests.exe'
        & $run
        Assert-WSAExit 'Host tests'
        if ($Test) {
            # Use a fresh STA process so the DPI tests own WinForms initialization.
            & (Join-Path $PSHOME 'pwsh.exe') -NoProfile -STA -File .\tests\SetupLayout.ps1
            Assert-WSAExit 'Settings layout and DPI changes'
            & .\native\test-menu.ps1 -Compiler $Compiler
            python -B native\cursor_patch.py --test
            Assert-WSAExit 'Native pointer tests'
            python -B firmware\test.py $ArosCpp work\firmware
            Assert-WSAExit 'Firmware ABI tests'
        }
        if ($Live) {
            & $run --live $Engine --parallel --checkpoint
            Assert-WSAExit 'Concurrent Amiga boot and host I/O tests'
            foreach ($variant in 'open','aga','fast') {
                & $run --window work\demo\WindowTest $variant 20 --engine $Engine --expect-crop
                Assert-WSAExit "Live Intuition window test ($variant)"
            }
            & $run --window work\demo\WindowTest open 20 --engine $Engine --test-scale
            Assert-WSAExit "Live window scale and persistence"
            foreach ($target in 'WindowTest','FirstLight.adf') {
                $verb = if ($target -eq 'WindowTest') { 'open' } else { 'boot' }
                & $run --window "work\demo\$target" $verb 25 --engine $Engine --test-maximize
                Assert-WSAExit "Window maximize, fullscreen and restore ($target)"
            }
            & $run --window work\demo\FirstLight.adf boot 35 --engine $Engine --test-button
            Assert-WSAExit 'Integer scale caption button'
            $reuse = [guid]::NewGuid().ToString()
            foreach ($variant in 'boot-ocs','boot-aga') {
                & $run --window work\demo\FirstLight.adf $variant 15 --engine $Engine --reuse $reuse --expect-disk
                Assert-WSAExit "Cold disk and direct DMA ($variant)"
                & $run --window work\demo\FirstLight.adf $variant 15 --engine $Engine --reuse $reuse --expect-disk --expect-restore
                Assert-WSAExit "Restored disk and direct DMA ($variant)"
            }
        }
    }
    dotnet publish src @common -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o work\publish
    Assert-WSAExit 'Windows host publish'
    Copy-Item -LiteralPath $Engine -Destination dist\engine\winuae64.exe -Force
    Copy-Item -LiteralPath work\publish\AmigaSubsystem.exe,work\shell\AmigaShell.dll,README.md,COPYING -Destination $dest -Force
    Copy-Item -LiteralPath work\demo\FirstLight.adf,work\demo\WindowTest -Destination dist\examples -Force
    Copy-Item -LiteralPath work\firmware\WSA.rom,work\firmware\WSA.ext.rom,work\firmware\WSAProbe,work\firmware\WSABootstrap,firmware\LICENSE,firmware\LEGAL,firmware\README.md -Destination dist\firmware -Force
    Copy-Item -Path docs\*.md -Destination dist\docs -Force
    $assets = Get-Content src\obj\project.assets.json -Raw | ConvertFrom-Json -AsHashtable
    foreach ($name in 'Microsoft.NETCore.App','Microsoft.WindowsDesktop.App') {
        $pack = "$name.Runtime.win-x64"
        $record = $assets.project.frameworks.Values.downloadDependencies | Where-Object { $_.name -eq $pack } | Select-Object -First 1
        if (!$record) { throw "Cannot find runtime $pack in the NuGet assets file." }
        $version = $record.version.Trim('[',']').Split(',')[0]
        $folder = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ "$pack\$version" } |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        foreach ($notice in (Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Name -match '^(LICENSE|THIRD-PARTY-NOTICES)' })) {
            Copy-Item -LiteralPath $notice.FullName -Destination "dist\licenses\$name-$($notice.Name)" -Force
        }
    }
    Write-Host "Built $dest\AmigaSubsystem.exe"
}
finally { Pop-Location }
