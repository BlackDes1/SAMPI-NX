# SMAPI-NX builder core (used by the GUI, also runs on its own).
# Builds a SMAPI-NX installation for the Switch from the user's OWN PC copy of Stardew Valley.
# The builder contains no game files: game DLLs, Content and the icon are read from the user's installation.
#
#   Build-Core.ps1 -Mode check
#   Build-Core.ps1 -Mode tools                      # install WSL Ubuntu + devkitPro (downloads, asks for admin)
#   Build-Core.ps1 -Mode build -GamePath "D:\Steam\steamapps\common\Stardew Valley" -Target E:\ [-Mods D:\Mods]
#                  [-NoIcon]
param(
  [ValidateSet('check', 'tools', 'build')][string]$Mode = 'build',
  [string]$GamePath, [string]$Target, [string]$Mods,
  [switch]$NoIcon
)
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }
$Here = Split-Path -Parent $MyInvocation.MyCommand.Path
$Root = Split-Path -Parent $Here
$Payload = Join-Path $Root 'payload\SD\switch\smapi-nx'
$Kit = Join-Path $Root 'turbo-kit'
$Distro = $null

function Step([string]$t) { Write-Output "##STEP $t" }
function Progress([int]$p) { Write-Output "##PROGRESS $p" }
function Info([string]$t) { Write-Output $t }
function Fail([string]$t) { Write-Output "##ERROR $t"; exit 1 }
function Fix([string]$p) { if (-not $p) { return $p }; $p = $p.Trim(); if ($p.IndexOf('"') -gt 0) { $p = $p.Substring(0, $p.IndexOf('"')) }; $p = $p.Trim('"').Trim(); if ($p -match '\\\.$') { $p = $p.Substring(0, $p.Length - 1) }; if ($p -match '^[A-Za-z]:$') { $p += '\' }; return $p }

# ---------------------------------------------------------------- WSL helpers
function Get-WslDistro {
  if (-not (Get-Command wsl.exe -ErrorAction SilentlyContinue)) { return $null }
  $list = (& wsl.exe -l -q 2>$null) | % { ($_ -replace "`0", '').Trim() } | ? { $_ }
  if ($LASTEXITCODE -ne 0 -or -not $list) { return $null }
  $u = $list | ? { $_ -eq 'Ubuntu' } | Select -First 1
  if (-not $u) { $u = $list | ? { $_ -like 'Ubuntu*' } | Select -First 1 }
  return $u
}
function ToWsl([string]$p) {
  $p = (Resolve-Path -LiteralPath $p).Path
  '/mnt/' + $p.Substring(0, 1).ToLower() + ($p.Substring(2) -replace '\\', '/')
}
function WslRoot([string]$cmd) { & wsl.exe -d $script:Distro -u root -- bash -c $cmd 2>&1 | % { ($_ -replace "`0", '') } }
function Mount-Drive([string]$path) {
  # removable drives (SD card readers) are not always mounted in WSL
  $d = $path.Substring(0, 1).ToLower()
  WslRoot "mountpoint -q /mnt/$d || { mkdir -p /mnt/$d && mount -t drvfs ${d}: /mnt/$d; }" | Out-Null
}
function Test-Tools {
  $script:Distro = Get-WslDistro
  if (-not $script:Distro) { return @{ ok = $false; wsl = $false; text = 'WSL/Ubuntu: not installed' } }
  $out = WslRoot "bash '$(ToWsl (Join-Path $Here 'wsl-check.sh'))'"
  $mem = 0; $cpus = 0
  foreach ($l in $out) { if ($l -match 'mem_mb=(\d+) cpus=(\d+)') { $mem = [int]$Matches[1]; $cpus = [int]$Matches[2] } }
  $ok = [bool]($out | ? { $_ -eq '##TOOLS-OK' })
  $missing = ($out | ? { $_ -like 'missing:*' }) -join ', '
  return @{ ok = $ok; wsl = $true; mem = $mem; cpus = $cpus; text = $(if ($ok) { "WSL $($script:Distro): OK, devkitPro OK, RAM $mem MB, $cpus CPUs" } else { "WSL $($script:Distro): $missing" }) }
}

# ---------------------------------------------------------------- game detection
function Find-Game {
  $c = @(
    "${env:ProgramFiles(x86)}\Steam\steamapps\common\Stardew Valley",
    "$env:ProgramFiles\Steam\steamapps\common\Stardew Valley",
    "${env:ProgramFiles(x86)}\GOG Galaxy\Games\Stardew Valley",
    "$env:ProgramFiles\GOG Galaxy\Games\Stardew Valley")
  # Steam can be installed anywhere, and has more libraries on other drives
  $steam = "$((Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath)" -replace '/', '\'
  if ($steam) { $c += "$steam\steamapps\common\Stardew Valley" }
  foreach ($vdf in @("$steam\steamapps\libraryfolders.vdf", "${env:ProgramFiles(x86)}\Steam\steamapps\libraryfolders.vdf")) {
    if (Test-Path -LiteralPath $vdf) { Select-String -LiteralPath $vdf -Pattern '"path"\s+"([^"]+)"' | % { $c += ($_.Matches[0].Groups[1].Value -replace '\\\\', '\') + '\steamapps\common\Stardew Valley' } }
  }
  $c | ? { Test-Path -LiteralPath "$_\Stardew Valley.dll" } | Select -First 1  # no Join-Path: it fails for a drive that isn't there
}

# ---------------------------------------------------------------- icon
function Make-Icon([string]$game, [string]$outJpg) {
  Add-Type -Path (Join-Path $Here 'NxTools.cs') -ReferencedAssemblies System.Drawing -ErrorAction SilentlyContinue
  $ico = $null
  $exe = Join-Path $game 'Stardew Valley.exe'
  if (Test-Path $exe) { $ico = [SmapiNx.NxTools]::ExtractLargestIconFromExe($exe) }
  if (-not $ico) { $g = Get-ChildItem $game -Filter 'goggame-*.ico' | Select -First 1; if ($g) { $ico = [IO.File]::ReadAllBytes($g.FullName) } }
  if (-not $ico) { return $false }
  $bmp = [SmapiNx.NxTools]::IcoToBitmap($ico)
  [IO.File]::WriteAllBytes($outJpg, [SmapiNx.NxTools]::MakeHomebrewIcon($bmp))
  return $true
}
function Set-Icon([string]$nro, [string]$jpg) {
  Add-Type -Path (Join-Path $Here 'NxTools.cs') -ReferencedAssemblies System.Drawing -ErrorAction SilentlyContinue
  [SmapiNx.NxTools]::SetNroIcon($nro, [IO.File]::ReadAllBytes($jpg))
}

# ================================================================ modes
if ($Mode -eq 'check') {
  $t = Test-Tools
  Info $t.text
  $g = Find-Game
  if ($g) { Info "##GAME $g" }
  if ($t.ok) { Info '##TOOLS-OK' }
  exit 0
}

if ($Mode -eq 'tools') {
  Step 'WSL'
  $script:Distro = Get-WslDistro
  if (-not $script:Distro) {
    Info 'Installing WSL + Ubuntu (needs administrator rights) ...'
    $p = Start-Process wsl.exe -ArgumentList '--install', '-d', 'Ubuntu', '--no-launch' -Verb RunAs -Wait -PassThru
    Info "wsl --install: exit $($p.ExitCode)"
    $script:Distro = Get-WslDistro
    if (-not $script:Distro -and (Get-Command ubuntu.exe -ErrorAction SilentlyContinue)) {
      # app-based Ubuntu: register the distribution without creating a user
      Start-Process ubuntu.exe -ArgumentList 'install', '--root' -Wait -NoNewWindow
      $script:Distro = Get-WslDistro
    }
    if (-not $script:Distro) {
      Info '##REBOOT'
      Fail 'WSL was set up. Restart the PC, then press "Install tools" again.'
    }
  }
  Info "WSL: $($script:Distro)"
  Progress 20
  Step 'devkitPro (Switch toolchain, ~400 MB download)'
  $script = ToWsl (Join-Path $Here 'wsl-setup.sh')
  & wsl.exe -d $script:Distro -u root -- bash $script 2>&1 | % { ($_ -replace "`0", '') }
  $t = Test-Tools
  Info $t.text
  if (-not $t.ok) { Fail 'The tools could not be installed (see the log).' }
  Progress 100
  Info '##TOOLS-OK'
  Info '##DONE'
  exit 0
}

# ---------------------------------------------------------------- build
$GamePath = Fix $GamePath; $Target = Fix $Target; $Mods = Fix $Mods
if (-not $GamePath) { $GamePath = Find-Game }
if (-not $GamePath -or -not (Test-Path (Join-Path $GamePath 'Stardew Valley.dll'))) { Fail 'PC game not found: choose the folder that contains "Stardew Valley.dll".' }
if (-not $Target -or -not (Test-Path $Target)) { Fail "Target not found: $Target" }
if (-not (Test-Path (Join-Path $Payload 'smapi_nx.nro'))) { Fail "The builder is incomplete (missing $Payload). Unzip the whole package again." }
# the game only runs with the turbo build (the plain launcher crashes after a save loads), so the tools are required
$t = Test-Tools
if (-not $t.ok) { Fail "The tools are missing ($($t.text)). Press ""Install tools"" first." }
$ver = (Get-Item (Join-Path $GamePath 'Stardew Valley.dll')).VersionInfo.FileVersion
Info "Game: $GamePath ($ver)"
if ($ver -notlike '1.6.15*') { Info "WARNING: SMAPI-NX is tested with 1.6.15, found $ver" }

$A = Join-Path $Target 'switch\smapi-nx'
$G = Join-Path $A 'game'

Step '1/5 SMAPI-NX'
New-Item -ItemType Directory -Force $A, "$A\home\.config", "$A\home\.local\share", (Join-Path $Target 'tmp') | Out-Null
robocopy $Payload $A /E /NFL /NDL /NJH /NJS /NP | Out-Null
# the plain launcher crashes in game; drop the copy older builder versions kept (it showed up in the Homebrew Menu)
Remove-Item (Join-Path $A 'smapi_nx.standard.nro') -ErrorAction SilentlyContinue
Progress 10

Step '2/5 Game files'
$fw = @{}
Get-ChildItem "$A\mono\framework_net9.0", "$A\mono\lib_net9.0" -Filter *.dll | % { $fw[$_.Name] = 1 }
$n = 0
# not the DLLs the builder brings itself: with SMAPI installed on the PC, its StardewModdingAPI.dll is in the game folder too
Get-ChildItem $GamePath -Filter *.dll | ? { -not $fw[$_.Name] -and -not (Test-Path "$Payload\game\$($_.Name)") } | % {
  try { [Reflection.AssemblyName]::GetAssemblyName($_.FullName) | Out-Null; Copy-Item $_.FullName "$G\" -Force; $n++ } catch { }
}
Copy-Item (Join-Path $GamePath 'Stardew Valley.deps.json') "$G\" -Force
Copy-Item (Join-Path $GamePath 'Stardew Valley.deps.json') "$G\StardewModdingAPI.deps.json" -Force
Info "  $n DLLs"
Info '  Content (~600 MB) ...'
robocopy (Join-Path $GamePath 'Content') "$G\Content" /E /NFL /NDL /NJH /NJS /NP | Out-Null
Progress 35

Step '3/5 Mods'
if ($Mods) {
  if (-not (Test-Path $Mods)) { Fail "Mods folder not found: $Mods" }
  # ConsoleCommands and SaveBackup (installed with SMAPI on the PC) are optional and not tested on the Switch
  robocopy $Mods "$G\Mods" /E /XF *.zip /XD ConsoleCommands SaveBackup /NFL /NDL /NJH /NJS /NP | Out-Null
  Info "  $((Get-ChildItem "$G\Mods" -Directory).Count) mod folders"
} else { Info '  (none)' }
Progress 40

# The code that reads and writes save files is generated from the game and the mods. Make it here, so the turbo build
# compiles it; without this step the console makes it itself, and that is slow until the next build.
$save = Join-Path $Root 'savecode\savecode.exe'
if (Test-Path $save) {
  Info '  Save code ...'
  $ErrorActionPreference = 'Continue'
  & $save $G "$G\Mods" "$A\home\smapi-nx-aot" 2>&1 | % { "$_" } | ? { $_ -notmatch 'XmlSerializer: code' } | % { Info $_ }
  if ($LASTEXITCODE -ne 0) { Info '  Save code: not complete, the console makes the rest (loading and saving are slower)' }
  $ErrorActionPreference = 'Stop'
}
Progress 42

Step '4/5 Icon'
$icon = Join-Path $A 'icon.jpg'
if (-not $NoIcon) {
  if (Make-Icon $GamePath $icon) {
    Set-Icon (Join-Path $A 'smapi_nx.nro') $icon
    Info '  Icon taken from your game'
  } else { Info '  No icon found, the default icon is kept'; $icon = $null }
} else { $icon = $null }
Progress 45

Step '5/5 Turbo'
Info "  $($t.text)"
# ARM64 JIT mode (the fastest build); LLVM for the framework needs RAM
$llvm = if ($t.mem -ge 7000) { 1 } else { 0 }; $jit = 1
Info "  Mode: JIT (fastest), LLVM for the framework: $(if ($llvm) { 'on' } else { 'off (less than 7 GB RAM for WSL, ~20 % slower)' }) (10-20 min)"
if ($Target.Length -ge 2 -and $Target[1] -eq ':') { Mount-Drive $Target }
$sd = ToWsl $A; $kitw = ToWsl $Kit
$iconw = if ($icon) { ToWsl $icon } else { '' }
$jobs = if ($llvm) { 3 } else { [Math]::Max(1, $t.cpus) }
$cmd = "export TURBO_LLVM=$llvm TURBO_JIT=$jit TURBO_JOBS=$jobs" + $(if ($iconw) { " TURBO_ICON='$iconw'" } else { '' }) + "; bash '$kitw/build_turbo.sh' '$sd'"
$count = 0
# a crashing compiler writes to stderr; with 'Stop' that would silently end the whole builder
$ErrorActionPreference = 'Continue'
& wsl.exe -d $script:Distro -u root -- bash -c $cmd 2>&1 | % {
  $l = $_ -replace "`0", ''
  if ($l -match '^== compiling (\d+)') { $script:total = [int]$Matches[1] }
  if ($l -match '^  (ok|skip) ') { $count++; if ($script:total) { Progress (45 + [int](50 * $count / $script:total)) } }
  Info $l
}
$ErrorActionPreference = 'Stop'
if ($LASTEXITCODE -ne 0) {
  # no playable launcher without turbo: remove it so a broken build is not started by mistake
  Remove-Item (Join-Path $A 'smapi_nx.nro'), (Join-Path $A 'jit') -ErrorAction SilentlyContinue
  Fail 'Turbo build failed (see the log above). Restart the PC (WSL) and build again.'
}
Progress 100
Info ''
Info "Done: $A"
Info 'On the Switch: hold R while starting any game, then pick "smapi_nx" in the Homebrew Menu.'
Info '##DONE'
