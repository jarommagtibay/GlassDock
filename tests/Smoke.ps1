$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\artifacts\1.0.0").Path
$dir = "$env:LOCALAPPDATA\Programs\GlassDock"
$reg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\GlassDock.jarommagtibay_is1'
$link = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\GlassDock.lnk"
$profileDir = "$env:APPDATA\GlassDock"
$cfg = "$profileDir\config.json"
$setup = "$root\GlassDock-Setup.exe"
$exe = "$dir\GlassDock.exe"
$work = Join-Path $env:TEMP ("GlassDockSmoke-" + [guid]::NewGuid())
if ((Test-Path $dir) -or (Test-Path $reg) -or (Test-Path $link) -or (Get-Process GlassDock -ErrorAction SilentlyContinue)) { throw 'Existing installation or process' }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$backup = Join-Path $profileDir 'config.backup.json'
if (!(Test-Path $backup)) { throw 'Use a test account with a saved profile and backup' }
$backupBytes = [IO.File]::ReadAllBytes($backup)
$original = [IO.File]::ReadAllBytes($cfg)
$settings = Get-Content $cfg -Raw | ConvertFrom-Json
if ($settings.Behavior.LaunchAtStartup -or $settings.Behavior.HideWindowsTaskbar -or $settings.Behavior.ReserveScreenSpace -or (Test-Path "$profileDir\taskbar-hidden")) { throw 'Unsafe test profile' }
$hash = (Get-FileHash $cfg).Hash
$expected = (Get-FileHash "$root\publish\GlassDock.exe").Hash
function Invoke-SetupCheck($file) {
    $proc = Start-Process -FilePath $file -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /MERGETASKS="!startup,!desktopicon"' -WindowStyle Hidden -Wait -PassThru
    if ($proc.ExitCode) { throw "Setup failed $($proc.ExitCode)" }
}
function Get-AppWindow($app, $title) {
    $byProcess = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $app.Id)
    $until = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $windows = [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $byProcess)
        foreach ($window in $windows) {
            if ($window.Current.Name -eq $title) { return $window }
        }
        Start-Sleep -Milliseconds 250
    } while (!$app.HasExited -and [DateTime]::UtcNow -lt $until)
    throw "Missing window $title"
}
function Select-Option($window, $name) {
    $byName = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $name)
    $elements = $window.FindAll([Windows.Automation.TreeScope]::Descendants, $byName)
    foreach ($element in $elements) {
        if ($element.Current.ControlType -ne [Windows.Automation.ControlType]::RadioButton) { continue }
        $selection = $element.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)
        $selection.Select()
        Start-Sleep -Milliseconds 450
        if (!$selection.Current.IsSelected) { throw "Selection failed for $name" }
        return
    }
    throw "Missing option $name"
}
function Test-Styles($app) {
    $shell = Get-AppWindow $app 'GlassDock Settings'
    $dock = Get-AppWindow $app 'GlassDock'
    $initial = $dock.Current.BoundingRectangle
    foreach ($tab in 'Dock','Widgets','About','Items','Look') { Select-Option $shell $tab }
    'PASS all Settings tabs'
    foreach ($mode in 'Clear','Frosted','Solid','Clear','Solid','Frosted','Clear','Frosted','Solid','Clear',$settings.Appearance.GlassStyle) {
        Select-Option $shell $mode
        $saved = (Get-Content $cfg -Raw | ConvertFrom-Json).Appearance
        $bounds = $dock.Current.BoundingRectangle
        if (!$app.Responding -or $bounds.IsEmpty -or $bounds.Height -gt $initial.Height + 2 -or $bounds.Width -gt $initial.Width + 150) { throw "Dock bounds changed $initial -> $bounds" }
        if ($saved.GlassStyle -ne $mode -or $saved.ReducedTransparency -ne ($mode -eq 'Solid')) { throw "Style persistence failed for $mode" }
        "PASS $mode persisted, dock $bounds"
    }
}
function Test-DockLaunch($file) {
    if ((Get-FileHash $file).Hash -ne $expected) { throw 'Binary mismatch' }
    $app = Start-Process -FilePath $file -PassThru
    try {
        Start-Sleep 5
        if ($app.HasExited) { throw "Launch failed $($app.ExitCode)" }
        $other = Start-Process -FilePath $file -PassThru
        if (!$other.WaitForExit(10000) -or $other.ExitCode) { throw 'Second launch failed' }
        Start-Sleep 2
        $app.Refresh()
        Test-Styles $app
        "PASS hash, launch, single instance and Settings. Working set $([math]::Round($app.WorkingSet64/1MB)) MiB"
    } finally {
        if (!$app.HasExited) {
            Start-Process -FilePath $file -ArgumentList '--exit' -Wait -WindowStyle Hidden
            if (!$app.WaitForExit(10000) -or $app.ExitCode) { throw 'Shutdown failed' }
            'PASS exit'
        }
        if ($app.HasExited) {
            [IO.File]::WriteAllBytes($backup, $backupBytes)
            if ((Get-FileHash $cfg).Hash -ne $hash) {
                [IO.File]::WriteAllBytes($cfg, $original)
                throw 'Profile changed unexpectedly and was restored'
            }
        }
    }
}
New-Item -ItemType Directory -Path $work | Out-Null
try {
    Expand-Archive "$root\GlassDock-Portable-win-x64.zip" "$work\portable"
    'Portable'
    Test-DockLaunch "$work\portable\GlassDock.exe"
    'Installer'
    Invoke-SetupCheck $setup
    if (!(Test-Path $link) -or !(Test-Path $reg)) { throw 'Registration missing' }
    if ((Get-ItemProperty $reg).Publisher -cne '2xOps' -or (Get-Item $exe).VersionInfo.CompanyName -cne '2xOps') { throw 'Incorrect publisher' }
    'PASS publisher 2xOps'
    "PASS Start Menu and registration $((Get-ItemProperty $reg).DisplayVersion)"
    Test-DockLaunch $exe
    Invoke-SetupCheck $setup
    if ((Get-FileHash $cfg).Hash -ne $hash) { throw 'Preferences changed' }
    'PASS reinstall and preferences'
    Invoke-SetupCheck "$dir\unins000.exe"
    if ((Test-Path $exe) -or (Test-Path $link) -or (Test-Path $reg) -or (Get-FileHash $cfg).Hash -ne $hash) { throw 'Uninstall verification failed' }
    'PASS uninstall and preferences'
} finally {
    if (Test-Path "$work\portable\GlassDock.exe") { Remove-Item -LiteralPath "$work\portable\GlassDock.exe" }
    if (Test-Path "$work\portable") { Remove-Item -LiteralPath "$work\portable" }
    Remove-Item -LiteralPath $work
}
