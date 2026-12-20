# SMAPI-NX Builder (GUI). Builds SMAPI-NX for the Switch from your own PC copy of Stardew Valley.
# Contains no game files; everything game-related is read from your installation while building.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()
[System.Windows.Forms.Application]::SetUnhandledExceptionMode([System.Windows.Forms.UnhandledExceptionMode]::CatchException)
[System.Windows.Forms.Application]::add_ThreadException({ param($s, $e) [void][System.Windows.Forms.MessageBox]::Show("Unexpected error: $($e.Exception.Message)", 'SMAPI-NX Builder', 'OK', 'Warning') })
$Here = Split-Path -Parent $MyInvocation.MyCommand.Path
$Core = Join-Path $Here 'Build-Core.ps1'
Add-Type -TypeDefinition @"
using System.Collections.Concurrent;
using System.Diagnostics;
namespace SmapiNx {
  public class LineQueue {
    public ConcurrentQueue<string> Q = new ConcurrentQueue<string>();
    public void Attach(Process p) {
      p.OutputDataReceived += (s, e) => { if (e.Data != null) Q.Enqueue(e.Data); };
      p.ErrorDataReceived += (s, e) => { if (e.Data != null) Q.Enqueue("! " + e.Data); };
    }
  }
}
"@

# ---------------------------------------------------------------- window
$f = New-Object Windows.Forms.Form
$f.Text = 'SMAPI-NX Builder'
$f.Size = New-Object Drawing.Size(760, 720)
$f.StartPosition = 'CenterScreen'
$f.Font = New-Object Drawing.Font('Segoe UI', 9.5)
$f.BackColor = [Drawing.Color]::FromArgb(255, 246, 228)
$f.FormBorderStyle = 'FixedSingle'; $f.MaximizeBox = $false

$head = New-Object Windows.Forms.Panel
$head.Dock = 'Top'; $head.Height = 74
$head.BackColor = [Drawing.Color]::FromArgb(92, 150, 236)
$f.Controls.Add($head)
$pic = New-Object Windows.Forms.PictureBox
$pic.Size = New-Object Drawing.Size(56, 56); $pic.Location = New-Object Drawing.Point(14, 9); $pic.SizeMode = 'Zoom'
$head.Controls.Add($pic)
$title = New-Object Windows.Forms.Label
$title.Text = 'SMAPI-NX Builder'; $title.ForeColor = 'White'
$title.Font = New-Object Drawing.Font('Segoe UI Semibold', 17)
$title.Location = New-Object Drawing.Point(80, 8); $title.AutoSize = $true
$head.Controls.Add($title)
$sub = New-Object Windows.Forms.Label
$sub.Text = 'Stardew Valley (PC) + SMAPI + mods for the Switch – from your own game files'
$sub.ForeColor = 'White'; $sub.Location = New-Object Drawing.Point(82, 44); $sub.AutoSize = $true
$head.Controls.Add($sub)

$y = 86
function Add-Row([string]$label, [string]$hint) {
  $l = New-Object Windows.Forms.Label
  $l.Text = $label; $l.Font = New-Object Drawing.Font('Segoe UI Semibold', 10)
  $l.Location = New-Object Drawing.Point(16, $script:y); $l.AutoSize = $true
  $f.Controls.Add($l)
  $tb = New-Object Windows.Forms.TextBox
  $tb.Location = New-Object Drawing.Point(18, ($script:y + 24)); $tb.Width = 590
  $f.Controls.Add($tb)
  $b = New-Object Windows.Forms.Button
  $b.Text = 'Browse…'; $b.Location = New-Object Drawing.Point(616, ($script:y + 22)); $b.Width = 110
  $f.Controls.Add($b)
  $h = New-Object Windows.Forms.Label
  $h.Text = $hint; $h.ForeColor = [Drawing.Color]::DimGray
  $h.Location = New-Object Drawing.Point(18, ($script:y + 50)); $h.AutoSize = $true
  $f.Controls.Add($h)
  $script:y += 78
  return @($tb, $b, $h)
}
function Pick-Folder([Windows.Forms.TextBox]$tb, [string]$desc) {
  $d = New-Object Windows.Forms.FolderBrowserDialog
  $d.Description = $desc
  if ($tb.Text -and (Test-Path -LiteralPath $tb.Text)) { $d.SelectedPath = $tb.Text }
  if ($d.ShowDialog() -eq 'OK') { $tb.Text = $d.SelectedPath }
}

$game = Add-Row '1. Stardew Valley (PC version 1.6.15)' 'Folder that contains "Stardew Valley.dll" (Steam or GOG).'
$mods = Add-Row '2. Mods (optional)' 'Your PC Mods folder (SMAPI mods and content packs).'
$dest = Add-Row '3. Target: SD card or folder' 'e.g. E:\ – SMAPI-NX goes to \switch\smapi-nx. Existing saves are kept.'
$game[1].Add_Click({ Pick-Folder $game[0] 'Stardew Valley' ; Update-Game })
$mods[1].Add_Click({ Pick-Folder $mods[0] 'Mods' })
$dest[1].Add_Click({ Pick-Folder $dest[0] 'SD card' })

# options
$opt = New-Object Windows.Forms.GroupBox
$opt.Text = '4. Options'; $opt.Location = New-Object Drawing.Point(16, $y); $opt.Size = New-Object Drawing.Size(710, 96)
$f.Controls.Add($opt)
$cbIcon = New-Object Windows.Forms.CheckBox
$cbIcon.Text = 'Use the game icon from your game files'; $cbIcon.Checked = $true
$cbIcon.Location = New-Object Drawing.Point(12, 22); $cbIcon.AutoSize = $true
$opt.Controls.Add($cbIcon)
$lt = New-Object Windows.Forms.Label
$lt.Text = 'Turbo:'; $lt.Location = New-Object Drawing.Point(12, 54); $lt.AutoSize = $true
$opt.Controls.Add($lt)
$turbo = New-Object Windows.Forms.ComboBox
$turbo.DropDownStyle = 'DropDownList'; $turbo.Location = New-Object Drawing.Point(64, 50); $turbo.Width = 630
$turboItems = @(
  @('auto', 'Automatic – JIT mode, fastest game, build 10–20 min (recommended)'),
  @('llvm', 'Classic LLVM – interpreter mode, build 20–40 min, 8 GB RAM'),
  @('fast', 'Classic quick – interpreter mode without LLVM, build 5–10 min'),
  @('off', 'Off – standard launcher only, no tools needed (much slower)'))
$turboItems | % { [void]$turbo.Items.Add($_[1]) }
$turbo.SelectedIndex = 0
$opt.Controls.Add($turbo)
$y += 106

# tools
$tools = New-Object Windows.Forms.GroupBox
$tools.Text = '5. Tools for turbo (WSL + devkitPro)'; $tools.Location = New-Object Drawing.Point(16, $y); $tools.Size = New-Object Drawing.Size(710, 58)
$f.Controls.Add($tools)
$toolLbl = New-Object Windows.Forms.Label
$toolLbl.Text = 'checking…'; $toolLbl.Location = New-Object Drawing.Point(12, 26); $toolLbl.Size = New-Object Drawing.Size(540, 22)
$tools.Controls.Add($toolLbl)
$btnTools = New-Object Windows.Forms.Button
$btnTools.Text = 'Install tools'; $btnTools.Location = New-Object Drawing.Point(560, 20); $btnTools.Width = 138
$tools.Controls.Add($btnTools)
$y += 68

$btn = New-Object Windows.Forms.Button
$btn.Text = 'Build'; $btn.Font = New-Object Drawing.Font('Segoe UI Semibold', 11)
$btn.Location = New-Object Drawing.Point(16, $y); $btn.Size = New-Object Drawing.Size(150, 36)
$btn.BackColor = [Drawing.Color]::FromArgb(96, 184, 48); $btn.ForeColor = 'White'; $btn.FlatStyle = 'Flat'
$f.Controls.Add($btn)
$bar = New-Object Windows.Forms.ProgressBar
$bar.Location = New-Object Drawing.Point(178, ($y + 6)); $bar.Size = New-Object Drawing.Size(548, 24)
$f.Controls.Add($bar)
$y += 44
$stepLbl = New-Object Windows.Forms.Label
$stepLbl.Location = New-Object Drawing.Point(16, $y); $stepLbl.Size = New-Object Drawing.Size(710, 20)
$stepLbl.Font = New-Object Drawing.Font('Segoe UI Semibold', 9.5)
$f.Controls.Add($stepLbl)
$y += 22
$log = New-Object Windows.Forms.TextBox
$log.Multiline = $true; $log.ScrollBars = 'Vertical'; $log.ReadOnly = $true; $log.WordWrap = $false
$log.Font = New-Object Drawing.Font('Consolas', 8.5); $log.BackColor = 'White'
$log.Location = New-Object Drawing.Point(16, $y); $log.Size = New-Object Drawing.Size(710, (650 - $y))
$f.Controls.Add($log)
$note = New-Object Windows.Forms.Label
$note.Text = 'SMAPI-NX contains no game files. Do not share the built smapi_nx.nro – it contains code compiled from the game.'
$note.ForeColor = [Drawing.Color]::DimGray; $note.Location = New-Object Drawing.Point(16, 654); $note.AutoSize = $true
$f.Controls.Add($note)

# ---------------------------------------------------------------- logic
function Update-Game {
  $p = $game[0].Text.Trim().Trim('"')
  if (-not $p) { $game[2].Text = 'Folder that contains "Stardew Valley.dll" (Steam or GOG).'; $game[2].ForeColor = [Drawing.Color]::DimGray; return }
  $dll = Join-Path $p 'Stardew Valley.dll'
  if (Test-Path -LiteralPath $dll) {
    $v = (Get-Item $dll).VersionInfo.FileVersion
    $game[2].Text = "Found: version $v" + $(if ($v -notlike '1.6.15*') { ' – only 1.6.15 is tested!' } else { ' ✓' })
    $game[2].ForeColor = $(if ($v -like '1.6.15*') { [Drawing.Color]::ForestGreen } else { [Drawing.Color]::DarkOrange })
    try {
      $i = [Drawing.Icon]::ExtractAssociatedIcon((Join-Path $p 'Stardew Valley.exe'))
      $b = $i.ToBitmap(); $big = New-Object Drawing.Bitmap(56, 56)
      $g = [Drawing.Graphics]::FromImage($big); $g.InterpolationMode = 'NearestNeighbor'; $g.PixelOffsetMode = 'Half'
      $g.DrawImage($b, 0, 0, 56, 56); $g.Dispose(); $pic.Image = $big
    } catch { }
  }
}
$game[0].Add_Leave({ Update-Game })

$script:proc = $null
function Run-Core([string[]]$coreArgs, [scriptblock]$onDone) {
  $psi = New-Object Diagnostics.ProcessStartInfo
  $psi.FileName = 'powershell.exe'
  $psi.Arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $Core + '" ' + (($coreArgs | % { $v = ($_ -replace '"', ''); if ($v -match '\\$') { $v += '.' }; '"' + $v + '"' }) -join ' ')  # a trailing \ would escape the closing quote ("H:\" -> H:\.)
  $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
  $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
  $psi.StandardOutputEncoding = [Text.Encoding]::UTF8; $psi.StandardErrorEncoding = [Text.Encoding]::UTF8
  $p = New-Object Diagnostics.Process
  $p.StartInfo = $psi; $p.EnableRaisingEvents = $true
  # output is collected by a small C# helper (PowerShell script blocks can't run on the reader threads)
  $lq = New-Object SmapiNx.LineQueue
  $lq.Attach($p)
  $script:queue = $lq.Q
  $script:onDone = $onDone
  [void]$p.Start(); $p.BeginOutputReadLine(); $p.BeginErrorReadLine()
  $script:proc = $p
  $timer.Start()
}
$timer = New-Object Windows.Forms.Timer
$timer.Interval = 150
$timer.Add_Tick({
  $line = $null
  $sb = New-Object Text.StringBuilder
  while ($script:queue -and $script:queue.TryDequeue([ref]$line)) {
    if ($line -match '^##STEP (.*)') { $stepLbl.Text = $Matches[1]; [void]$sb.AppendLine('== ' + $Matches[1]) }
    elseif ($line -match '^##PROGRESS (\d+)') { $bar.Value = [Math]::Min(100, [int]$Matches[1]) }
    elseif ($line -match '^##ERROR (.*)') { $stepLbl.Text = $Matches[1]; $stepLbl.ForeColor = 'Firebrick'; [void]$sb.AppendLine('FEHLER/ERROR: ' + $Matches[1]) }
    elseif ($line -match '^##GAME (.*)') { if (-not $game[0].Text) { $game[0].Text = $Matches[1]; Update-Game } }
    elseif ($line -eq '##TOOLS-OK') { $script:toolsOk = $true }
    elseif ($line -match '^##') { }
    else { [void]$sb.AppendLine($line) }
  }
  if ($sb.Length) { $log.AppendText($sb.ToString().Replace("`n", "`r`n").Replace("`r`r", "`r")) }
  if ($script:proc -and $script:proc.HasExited -and $script:queue.IsEmpty) {
    Start-Sleep -Milliseconds 200
    if (-not $script:queue.IsEmpty) { return }
    $timer.Stop(); $code = $script:proc.ExitCode; $script:proc = $null
    & $script:onDone $code
  }
})

function Set-Busy([bool]$busy) { $btn.Enabled = -not $busy; $btnTools.Enabled = -not $busy }

function Check-Tools {
  Set-Busy $true; $script:toolsOk = $false
  $toolLbl.Text = 'checking…'
  Run-Core @('-Mode', 'check') {
    param($code)
    Set-Busy $false
    $last = ($log.Lines | ? { $_ -match '^WSL' } | Select -Last 1)
    if ($script:toolsOk) { $toolLbl.Text = '✓ ' + $last; $toolLbl.ForeColor = 'ForestGreen'; $btnTools.Text = 'Check again' }
    else { $toolLbl.Text = 'Missing (only needed for turbo): ' + $last; $toolLbl.ForeColor = 'DarkOrange' }
  }
}

$btnTools.Add_Click({
  if ($script:toolsOk) { $log.Clear(); Check-Tools; return }
  $msg = "The builder will now install:`n`n• WSL with Ubuntu (Microsoft, needs administrator rights, maybe a restart)`n• the devkitPro Switch toolchain (devkitA64, libnx) inside Ubuntu`n`nAbout 1 GB download. Continue?"
  if ([Windows.Forms.MessageBox]::Show($msg, 'SMAPI-NX Builder', 'YesNo', 'Question') -ne 'Yes') { return }
  $log.Clear(); $stepLbl.ForeColor = 'Black'; $bar.Value = 0
  Set-Busy $true
  Run-Core @('-Mode', 'tools') { param($code) Set-Busy $false; Check-Tools }
})

$btn.Add_Click({
  $gp = $game[0].Text.Trim().Trim('"'); $tg = $dest[0].Text.Trim().Trim('"'); $md = $mods[0].Text.Trim().Trim('"')
  if (-not $gp -or -not (Test-Path -LiteralPath (Join-Path $gp 'Stardew Valley.dll'))) { [void][Windows.Forms.MessageBox]::Show('Please choose the folder of the PC version of Stardew Valley.', 'SMAPI-NX Builder'); return }
  if (-not $tg -or -not (Test-Path -LiteralPath $tg)) { [void][Windows.Forms.MessageBox]::Show('Please choose a target (SD card or folder).', 'SMAPI-NX Builder'); return }
  $a = @('-Mode', 'build', '-GamePath', $gp, '-Target', $tg, '-Turbo', $turboItems[$turbo.SelectedIndex][0])
  if ($md) { $a += @('-Mods', $md) }
  if (-not $cbIcon.Checked) { $a += '-NoIcon' }
  $log.Clear(); $stepLbl.ForeColor = 'Black'; $bar.Value = 0
  Set-Busy $true
  Run-Core $a {
    param($code)
    Set-Busy $false
    if ($code -eq 0) {
      $stepLbl.Text = 'Done! Put the SD card in the Switch, hold R, start any game, choose "smapi_nx".'; $stepLbl.ForeColor = 'ForestGreen'
    }
  }
})

# removable drive as default target
$rem = Get-WmiObject Win32_LogicalDisk -Filter 'DriveType=2' -ErrorAction SilentlyContinue | Select -First 1
if ($rem) { $dest[0].Text = $rem.DeviceID + '\' }

$f.Add_Shown({ Check-Tools })
$f.Add_FormClosing({ if ($script:proc -and -not $script:proc.HasExited) { try { $script:proc.Kill() } catch { } } })
[void]$f.ShowDialog()
