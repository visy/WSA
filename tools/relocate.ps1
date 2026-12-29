# Windows PowerShell 5.1 / PowerShell 7. Copies the checkout without deleting the original.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [switch]$RegisterExplorer,
    [string]$SourceZip,
    [string]$LibZip
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath (Join-Path $PSScriptRoot '..')).FullName
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination).TrimEnd('\')
if ($target -notmatch '^[A-Za-z]:\\.' -or ($target + '\').StartsWith($root + '\',[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Choose a local directory outside the original checkout.'
}
if (!(Test-Path -LiteralPath "$root\.git" -PathType Container) -or
    (Test-Path -LiteralPath "$root\.git\objects\info\alternates")) {
    throw 'This operation needs an independent Git checkout.'
}
if (Test-Path -LiteralPath $target) {
    $dir = Get-Item -Force -LiteralPath $target
    if (!$dir.PSIsContainer -or ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $target -Force | Select-Object -First 1)) {
        throw "Destination must be new or empty. No changes were made to $target."
    }
}
foreach ($file in @($SourceZip, $LibZip) + $(if ($RegisterExplorer) {
    "$root\dist\AmigaSubsystem.exe"
    "$root\dist\AmigaShell.dll"
    "$root\dist\engine\winuae64.exe"
})) {
    if ($file -and !(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $file" }
}

function Get-WSARevision([string]$Folder) {
    $head = git -C $Folder rev-parse --verify HEAD
    if ($LASTEXITCODE) { throw "Cannot read Git HEAD in $Folder." }
    return $head
}
function Copy-WSATree([string]$From, [string]$To, [string[]]$Exclude) {
    $options = @('/E','/COPY:DAT','/DCOPY:DAT','/XJ','/R:2','/W:1','/NFL','/NDL','/NP','/NJH','/NJS')
    if ($Exclude) { $options += '/XD'; $options += $Exclude }
    & robocopy.exe $From $To @options
    if ($LASTEXITCODE -ge 8) { throw "Robocopy failed with code $LASTEXITCODE. Original retained at $root." }
}

$revision = Get-WSARevision $root
Write-Host "Copying $root to $target"
# Include hidden .git, local media, the runnable distribution and local edits.
# Intermediate projects and temporary guests contain paths to the old checkout.
$exclude = @('work','src\obj','src\bin','tests\obj','tests\bin','shell\obj','shell\bin','.vs') |
    ForEach-Object { Join-Path $root $_ }
Copy-WSATree $root $target $exclude
foreach ($part in 'demo','guest','firmware','engine\bin') {
    if (Test-Path -LiteralPath "$root\work\$part" -PathType Container) {
        Copy-WSATree "$root\work\$part" "$target\work\$part" @()
    }
}
if ($SourceZip -or $LibZip) {
    [void][IO.Directory]::CreateDirectory("$target\work\engine")
    if ($SourceZip) {
        $pin = '3e182d8e61ab611825b4462c24dcedbdd86d9c14'
        Copy-Item -LiteralPath $SourceZip -Destination "$target\work\engine\WinUAE-$pin.zip"
    }
    if ($LibZip) { Copy-Item -LiteralPath $LibZip -Destination "$target\work\engine\winuaeinclibs.zip" }
}
if ((Get-WSARevision $target) -ne $revision) { throw 'The copied revision differs.' }
git -C $target fsck --full --no-dangling
if ($LASTEXITCODE) { throw 'Git object verification failed.' }
$before = git -C $root status --porcelain=v1 -uall
if ($LASTEXITCODE) { throw 'Cannot read the original working tree.' }
$after = git -C $target status --porcelain=v1 -uall
if ($LASTEXITCODE -or (($before -join '|') -cne ($after -join '|'))) { throw 'Working trees differ.' }
foreach ($part in 'dist','media') {
    if (!(Test-Path -LiteralPath "$root\$part")) { continue }
    foreach ($item in (Get-ChildItem -LiteralPath "$root\$part" -Force -File -Recurse)) {
        $copy = $target + $item.FullName.Substring($root.Length)
        if ((Get-FileHash -LiteralPath $item.FullName).Hash -ne (Get-FileHash -LiteralPath $copy).Hash) {
            throw "Content mismatch in $copy"
        }
    }
}
Write-Host "Git, distribution and local media verified. Original retained at $root."
if ($RegisterExplorer) {
    # Never unregister first. Registration can update the paths in place.
    foreach ($verb in 'register','status') {
        $p = Start-Process -FilePath "$target\dist\AmigaSubsystem.exe" -ArgumentList $verb -WorkingDirectory $target -Wait -PassThru -WindowStyle Hidden
        if ($p.ExitCode -ne 0) { throw "The copy is intact. Explorer $verb failed with exit code $($p.ExitCode). Open $target\dist\AmigaSubsystem.exe to retry." }
    }
    Write-Host "Explorer registration verified for $target\dist."
    # A previous Save in Settings may have pinned the original bundled engine.
    # Preserve custom ROMs, shares and any user-supplied external engine.
    $path = Join-Path $env:LOCALAPPDATA 'AmigaSubsystem\settings.json'
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        $prefs = [IO.File]::ReadAllText($path) | ConvertFrom-Json
        if ($prefs.PSObject.Properties['Engine'] -and $prefs.Engine -eq "$root\dist\engine\winuae64.exe") {
            $prefs.Engine = "$target\dist\engine\winuae64.exe"
            $temp = $path + '.' + [guid]::NewGuid().ToString('N')
            [IO.File]::WriteAllText($temp,($prefs | ConvertTo-Json -Depth 20),[Text.UTF8Encoding]::new($false))
            [IO.File]::Replace($temp,$path,"$temp.bak")
            Write-Host "Updated the bundled engine path. Preferences backed up at $temp.bak."
        }
    }
}
Set-Location -LiteralPath $target
git status --short --branch
if ($LASTEXITCODE) { throw 'Unable to inspect the new checkout.' }
