# Run from PowerShell 7 on Windows after dotnet build src -c Release.
# Uses only a temporary form and sample paths. Never saves or registers anything.
[CmdletBinding()]
param([string]$Assembly = (Join-Path $PSScriptRoot '..\src\bin\Release\net8.0-windows\AmigaSubsystem.dll'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::ThrowException)
[void][Windows.Forms.Application]::SetHighDpiMode([Windows.Forms.HighDpiMode]::PerMonitorV2)
[Windows.Forms.Application]::EnableVisualStyles()
$app = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Assembly).Path)
$settings = [Activator]::CreateInstance($app.GetType('AmigaSubsystem.Settings'))
$settings.Engine = 'C:\Applications\Windows Subsystem for Amiga\engine\winuae64.exe'
$settings.Exchange = 'C:\Example\Amiga\Work'
$type = $app.GetType('AmigaSubsystem.Setup+SettingsWindow')
$configure = $type.GetMethod('Configure',[Reflection.BindingFlags]'Instance,NonPublic')
$form = [Activator]::CreateInstance($type,@($settings,$true))

function Test-WSASettingsPages {
    $paths = $buttons = $options = 0
    foreach ($page in $form.Tabs.TabPages) {
        $form.Tabs.SelectedTab = $page
        $page.AutoScrollPosition = [Drawing.Point]::Empty
        [Windows.Forms.Application]::DoEvents()
        $page.PerformLayout()
        $sheet = $page.Controls[0]
        if ($page.HorizontalScroll.Visible -or $sheet.Width -gt $page.ClientSize.Width) {
            throw "$($page.Text) needs horizontal scrolling."
        }
        $seen = @()
        foreach ($item in $sheet.Controls) {
            $id = "$($page.Text) / $($item.Text)"
            if (!$sheet.ClientRectangle.Contains($item.Bounds)) { throw "$id exceeds the page." }
            foreach ($bounds in $seen) {
                if ($bounds.IntersectsWith($item.Bounds)) { throw "$id overlaps another control." }
            }
            $seen += $item.Bounds
            if ($item -is [Windows.Forms.TextBox]) {
                if (!$item.AccessibleName -or $item.Height -lt $item.PreferredHeight) { throw "$id is clipped or unnamed." }
                ++$paths
            } elseif ($item -is [Windows.Forms.Button]) {
                $size = [Windows.Forms.TextRenderer]::MeasureText($item.Text,$item.Font)
                if ($size.Width -gt $item.Width -or $size.Height -gt $item.Height) { throw "$id has a clipped button." }
                if ($item.Text -like 'Browse*') {
                    if (!$item.AccessibleName) { throw "$id is missing an accessible name." }
                    ++$buttons
                }
            } else {
                $width = $item.Width
                if ($item -is [Windows.Forms.CheckBox]) { ++$options; $width -= $item.Font.Height }
                $size = [Windows.Forms.TextRenderer]::MeasureText($item.Text,$item.Font,
                    [Drawing.Size]::new($width,32767),[Windows.Forms.TextFormatFlags]::WordBreak)
                if ($size.Width -gt $width -or $size.Height -gt $item.Height) { throw "$id has clipped text." }
            }
            $page.ScrollControlIntoView($item)
            if ($item.Top+$sheet.Top -lt 0 -or $item.Bottom+$sheet.Top -gt $page.ClientSize.Height) {
                throw "$id cannot scroll into view. Page $($page.ClientSize), sheet $($sheet.Bounds), item $($item.Bounds), scroll $($page.AutoScrollPosition)"
            }
            # A repeated DPI can leave an equal old font selected. Exercise
            # actual drawing after each change, including previously hidden tabs.
            $bitmap = [Drawing.Bitmap]::new($item.Width,$item.Height)
            try { $item.DrawToBitmap($bitmap,[Drawing.Rectangle]::new(0,0,$item.Width,$item.Height)) }
            finally { $bitmap.Dispose() }
        }
    }
    if ($paths -ne 8 -or $buttons -ne 8 -or $options -ne 10) { throw 'Missing settings or Browse actions.' }
    foreach ($button in $form.AcceptButton,$form.CancelButton) {
        if (!$form.ClientRectangle.Contains($button.Bounds) -or $button.Top -lt $form.Tabs.Bottom) {
            throw "$($button.Text) is outside the visible action area."
        }
    }
}

try {
    # Create real handles without showing, activating or parenting a desktop window.
    $form.ShowInTaskbar = $false
    $create = [Windows.Forms.Control].GetMethod('CreateControl',[Reflection.BindingFlags]'Instance,NonPublic',
        $null,[Type[]]@([bool]),$null)
    [void]$create.Invoke($form,@($true))
    $monitor = [Windows.Forms.Screen]::FromHandle($form.Handle)
    [void]$configure.Invoke($form,@($form.DeviceDpi,$monitor.WorkingArea,$true))
    Test-WSASettingsPages
    Write-Host "Native display $($form.DeviceDpi) DPI, $($form.Size) passed."
    foreach ($dpi in 96,120,144,168,192,216,240,192,96) {
        foreach ($work in [Drawing.Rectangle]::new(0,0,1920,1040),[Drawing.Rectangle]::new(-1024,0,1024,660)) {
            [void]$configure.Invoke($form,@($dpi,$work,$true))
            if (!$work.Contains($form.Bounds)) { throw "Window exceeds work area at $dpi DPI." }
            Test-WSASettingsPages
            $form.Size = $form.MinimumSize
            Test-WSASettingsPages
        }
        Write-Host "$dpi DPI passed at default and minimum sizes on both simulated work areas."
    }
}
finally { $form.Dispose() }
