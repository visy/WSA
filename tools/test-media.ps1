# Download and stage the optional guest fixtures, or verify them entirely offline.
# Never installs guest libraries, executes a file, or writes to Workbench.
[CmdletBinding()]
param(
    [switch]$Offline,
    [ValidateSet('hippoplayer','pt23d','BPaint','deminer','Gridder','Fizzleboot','Copperophilia','Useless','Boing','Battle','Sweeper')]
    [string[]]$Only
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$tar = Join-Path ([Environment]::SystemDirectory) 'tar.exe'
if (-not [IO.File]::Exists($tar)) { throw 'Windows tar.exe with libarchive LHA and ZIP support is required.' }
$media = Join-Path (Split-Path -Parent $PSScriptRoot) 'media'
$archives = Join-Path $media 'archives'
$staged = Join-Path $media 'staged'

# The digests identify the exact archives tested. Check every new revision
# before changing a pin or extending this fixed set of extraction patterns.
$fixtures = @(
    @{
        Id = 'hippoplayer'
        Uri = 'https://aminet.net/mus/play/hippoplayer.lha'
        Digest = '837913AFD07A68168EE8F6451896268E762CC3542FB28B7E041E70841F53B387'
        Members = @('HippoPlayer','HippoPlayer.info','HippoSupport/Libs','hippoplayer.readme')
        Targets = @('HippoPlayer/HiP')
    }
    @{
        Id = 'pt23d'
        Uri = 'https://aminet.net/mus/edit/pt23d.lha'
        Digest = '1C8619EA6D253CB1AF0D23F7FB9FC959057E12F1D99B5B13CB6489C1E169D649'
        Members = @('PROTRACKER_23D','PROTRACKER_23D.info','PT.config-01')
        Targets = @('PROTRACKER_23D/PT2.3D')
    }
    @{
        Id = 'BPaint'
        Uri = 'https://aminet.net/gfx/edit/BPaint.lha'
        Digest = 'D587634EC65AC132D0A94FA7D140D52010DC8E774B5FFE75F79C5BFAF2E94CAF'
        Members = @('BPaint','BPaint.info','BPaint.readme','Docs','Libs/Add.txt')
        Targets = @("BPaint/Belle's Paint")
    }
    @{
        Id = 'deminer'
        Uri = 'https://aminet.net/game/think/deminer.lha'
        Digest = '88BC106770EADD39F2FA3697188DD221A79433042CE8131F954C5905B24B6EDB'
        Members = @('DeMiner')
        Targets = @('DeMiner/DeMiner')
    }
    @{
        Id = 'Gridder'
        Uri = 'https://aminet.net/game/actio/CRB-GridderGame.lha'
        Digest = 'E8A90DE7AF42E5187DF013F1BF42D611786FB226F01708F8A4721BFF84DE570D'
        Members = @('CRB-GridderGame.exe')
        Targets = @('CRB-GridderGame.exe')
    }
    @{
        Id = 'Fizzleboot'
        Uri = 'https://aminet.net/demo/intro/Void-Fizzleboot.zip'
        Digest = 'CD0DAED5C485185746BBD7E47ECC082359FA572988CC09BF6A57223EC8336535'
        Members = @('Fizzleboot')
        Targets = @('Fizzleboot/Fizzleboot.adf','Fizzleboot/Fizzleboot.exe')
    }
    @{
        Id = 'Copperophilia'
        Uri = 'https://files.scene.org/get:de-https/parties/2012/assembly12/in1k/copperophilia_by_spaceballs.zip'
        Digest = 'EC2C57F9479EB6A9482D2EBF6F9A54E1D381FFEAF6DE4406CCD87639738C1D42'
        Members = @('SpbCphilia.adf','scene.org.txt')
        Targets = @('SpbCphilia.adf')
    }
    @{
        Id = 'Useless'
        Uri = 'https://aminet.net/demo/aga/apx-usel.lha'
        Digest = 'D2B835579B2C3391C1F51DE1DB3CFCE90CBD437BF09736E48DF8D025289DA74C'
        Members = @('Useless.exe','Useless.txt')
        Targets = @('Useless.exe')
    }
    @{
        Id = 'Boing'
        Uri = 'https://aminet.net/demo/intro/3D-Boing.lha'
        Digest = '714042CA85D9FA8FA483A5A237F1F11581DD73C42DF7C79E07D5D27E562D2B85'
        Members = @('3d-boing')
        Targets = @('3d-boing/3D-Boing.exe')
    }
    @{
        Id = 'Battle'
        Uri = 'https://aminet.net/game/2play/3DSpaceBattle.lha'
        Digest = '8EC59235A55FC62F618B3C852095C06C59E214A9482F3F0E884CCD98A5A4E63D'
        Members = @('3DSB.readme','3DSpaceBattle','3DSpaceBattle.info','Fonts')
        Targets = @('3DSpaceBattle')
    }
    @{
        Id = 'Sweeper'
        Uri = 'https://aminet.net/game/think/A_Sweeper_1.05.lha'
        Digest = '7B428D6FA8821DB92790A6BC7C06A3D91EBC5F143C212121BE0CFADCD8534207'
        Members = @('A_SweepDir_1.05/A_Sweeper','A_SweepDir_1.05/A_Sweeper.info','A_SweepDir_1.05/A_Sweeper.ReadMe','A_SweepDir_1.05/Gadgets')
        Targets = @('A_SweepDir_1.05/A_Sweeper')
    }
)

function Assert-RegularPath([string]$Path) {
    if ([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint) {
        throw "Refusing to follow a link at $Path"
    }
}

function Get-FixtureArchive($Fixture) {
    $name = $Fixture.Uri.Split('/')[-1]
    $path = Join-Path $archives $name
    if (-not [IO.File]::Exists($path)) {
        if ($Offline) { throw "Missing $path in offline mode." }
        $partial = Join-Path $archives ([guid]::NewGuid().ToString('N') + '.part')
        try {
            Write-Verbose "Downloading $name"
            Invoke-WebRequest -UseBasicParsing -Uri $Fixture.Uri -OutFile $partial -TimeoutSec 90
            if ((Get-FileHash -Algorithm SHA256 -LiteralPath $partial).Hash -ne $Fixture.Digest) {
                throw "Unexpected SHA256 for $name. Check the upstream release before changing the pin."
            }
            [IO.File]::Move($partial, $path)
        } finally {
            if ([IO.File]::Exists($partial)) { [IO.File]::Delete($partial) }
        }
    }
    Assert-RegularPath $path
    return $path
}

function Assert-GuestTarget([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    if ($Path.EndsWith('.adf')) {
        if ($bytes.Length -ne 901120 -or [BitConverter]::ToString($bytes, 0, 4) -ne '44-4F-53-00') {
            throw "Unexpected floppy geometry or header at $Path"
        }
        [long]$sum = 0
        for ($i = 0; $i -lt 1024; $i += 4) {
            $sum += [long]$bytes[$i] * 16777216 + $bytes[$i+1] * 65536 + $bytes[$i+2] * 256 + $bytes[$i+3]
            if ($sum -gt 4294967295) { $sum -= 4294967295 }  # end-around carry
        }
        if ($sum -ne 4294967295) { throw "Invalid floppy boot checksum at $Path" }
    } elseif ($bytes.Length -lt 36 -or [BitConverter]::ToString($bytes, 0, 4) -ne '00-00-03-F3') {
        throw "Expected an Amiga HUNK_HEADER at $Path"
    }
}

function Expand-Fixture($Fixture, [string]$Archive, [string]$Destination) {
    # Keep one read-only handle open from verification through extraction.
    $handle = [IO.File]::OpenRead($Archive)
    try {
        if ((Get-FileHash -Algorithm SHA256 -InputStream $handle).Hash -ne $Fixture.Digest) {
            throw "SHA256 mismatch for $Archive. Preserve the file for inspection and obtain the pinned release."
        }
        $parts = $Fixture.Members
        $names = @(& $tar -tf $Archive -- @parts)
        if ($LASTEXITCODE -ne 0 -or $names.Count -eq 0) { throw "Cannot list $Archive with Windows tar.exe." }
        $details = @(& $tar -tvf $Archive -- @parts)
        if ($LASTEXITCODE -ne 0 -or $details.Count -ne $names.Count) { throw "Cannot verify entries in $Archive." }
        $seen = @{}
        for ($i = 0; $i -lt $names.Count; $i++) {
            $name = $names[$i].TrimEnd('/')
            if ($details[$i] -notmatch '^[-d]' -or $details[$i] -match ' link to ' -or
                $name -match '[\\:*?"<>|\x00-\x1f]' -or $seen.ContainsKey($name)) {
                throw "Unexpected archive member in $Archive ($name)"
            }
            foreach ($part in $name.Split('/')) {
                if (-not $part -or $part -match '[. ]$|^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\.|$)') {
                    throw "Unsafe archive path in $Archive ($name)"
                }
            }
            $seen[$name] = $true
        }
        & $tar -xkf $Archive -C $Destination -- @parts
        if ($LASTEXITCODE -ne 0) { throw "Failed to unpack $Archive with Windows tar.exe." }
    } finally { $handle.Dispose() }
    foreach ($target in $Fixture.Targets) { Assert-GuestTarget (Join-Path $Destination $target) }
}

function Assert-UnchangedStage([string]$New, [string]$Existing) {
    Assert-RegularPath $Existing
    foreach ($item in Get-ChildItem -LiteralPath $New -Force) {
        $other = Join-Path $Existing $item.Name
        if (-not (Test-Path -LiteralPath $other)) { throw "Missing staged item $other. Move the old fixture aside and retry." }
        Assert-RegularPath $other
        if ($item.PSIsContainer) { Assert-UnchangedStage $item.FullName $other }
        elseif (-not [IO.File]::Exists($other) -or
            (Get-FileHash -LiteralPath $item.FullName).Hash -ne (Get-FileHash -LiteralPath $other).Hash) {
            throw "Local changes at $other. Move the old fixture aside and retry."
        }
    }
}

foreach ($directory in @($media, $archives, $staged)) {
    [void][IO.Directory]::CreateDirectory($directory)
    Assert-RegularPath $directory
}
foreach ($fixture in $fixtures) {
    if ($Only -and $fixture.Id -notin $Only) { continue }
    $archive = Get-FixtureArchive $fixture
    $destination = Join-Path $staged $fixture.Id
    $temporary = Join-Path $staged ('.tmp-' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($temporary)
    try {
        Expand-Fixture $fixture $archive $temporary
        if ([IO.Directory]::Exists($destination)) { Assert-UnchangedStage $temporary $destination }
        else { [IO.Directory]::Move($temporary, $destination) }
        foreach ($target in $fixture.Targets) {
            [pscustomobject]@{ Fixture = $fixture.Id; Path = Join-Path $destination $target }
        }
    } finally {
        if ([IO.Directory]::Exists($temporary)) {
            Assert-RegularPath $temporary
            $resolved = (Resolve-Path -LiteralPath $temporary).ProviderPath
            if ((Split-Path -Parent $resolved) -ne $staged -or (Split-Path -Leaf $resolved) -notmatch '^\.tmp-[a-f0-9]{32}$') {
                throw "Unrecognized temporary folder $resolved"
            }
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
