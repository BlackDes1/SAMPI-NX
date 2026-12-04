# SMAPI-NX turbo build (Windows): runs build_turbo.sh in WSL. Usage: Build-Turbo.cmd H:\switch\smapi-nx
param([string]$Sd)
if (-not $Sd) { "Usage: Build-Turbo.cmd <SD card>\switch\smapi-nx   (e.g. Build-Turbo.cmd H:\switch\smapi-nx)"; exit 1 }
$Sd = $Sd.Trim('"').TrimEnd('\')
if (-not (Test-Path "$Sd\game\Stardew Valley.dll")) { "Not found: $Sd\game\Stardew Valley.dll (install SMAPI-NX on the SD card first)"; exit 1 }
function ToWsl([string]$p) { $p = (Resolve-Path -LiteralPath $p).Path; "/mnt/" + $p.Substring(0,1).ToLower() + ($p.Substring(2) -replace '\\','/') }
# removable drives (SD card readers) are not always mounted in WSL
$d = $Sd.Substring(0,1).ToLower()
wsl -u root -e sh -c "mountpoint -q /mnt/$d || { mkdir -p /mnt/$d && mount -t drvfs ${d}: /mnt/$d; }"
wsl -e bash (ToWsl "$PSScriptRoot\build_turbo.sh") (ToWsl $Sd)
