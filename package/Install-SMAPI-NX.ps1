# SMAPI-NX installer: copies SMAPI-NX to a Switch SD card (or a folder) and adds the game files from YOUR PC copy of
# Stardew Valley. Game files are never shipped with SMAPI-NX; they come from your own install.
#
# Usage (PowerShell):
#   .\Install-SMAPI-NX.ps1 -Target E:\                     # SD card drive (or any folder to copy to the SD later)
#   .\Install-SMAPI-NX.ps1 -Target E:\ -GamePath "D:\Games\Stardew Valley" -Mods "D:\Downloads\Mods"
param(
  [Parameter(Mandatory = $true)][string]$Target,
  [string]$GamePath,
  [string]$Mods
)
$ErrorActionPreference = "Stop"
# normalize paths: no quotes/spaces around, "E:" means the drive root
function Fix([string]$p) { if (-not $p) { return $p }; $p = $p.Trim().Trim('"').Trim(); if ($p -match '^[A-Za-z]:$') { $p += '\' }; return $p }
$Target = Fix $Target; $GamePath = Fix $GamePath; $Mods = Fix $Mods
if (-not (Test-Path $Target)) { throw "Target not found: $Target" }
$Here = Split-Path -Parent $MyInvocation.MyCommand.Path

# find the PC game
if (-not $GamePath) {
  $candidates = @(
    "${env:ProgramFiles(x86)}\Steam\steamapps\common\Stardew Valley",
    "$env:ProgramFiles\Steam\steamapps\common\Stardew Valley",
    "${env:ProgramFiles(x86)}\GOG Galaxy\Games\Stardew Valley",
    "$env:ProgramFiles\GOG Galaxy\Games\Stardew Valley"
  )
  $GamePath = $candidates | ? { Test-Path "$_\Stardew Valley.dll" } | Select -First 1
}
if (-not $GamePath -or -not (Test-Path "$GamePath\Stardew Valley.dll")) {
  throw "PC Stardew Valley not found. Pass -GamePath with the folder that contains 'Stardew Valley.dll' (PC version 1.6.15)."
}
$ver = (Get-Item "$GamePath\Stardew Valley.dll").VersionInfo.FileVersion
Write-Host "PC game: $GamePath (version $ver)"
if ($ver -notlike '1.6.15*') { Write-Warning "SMAPI-NX was tested with PC Stardew Valley 1.6.15. Other versions may not work." }

$A = Join-Path $Target "switch\smapi-nx"
$G = Join-Path $A "game"

# 1. SMAPI-NX files
Write-Host "Copying SMAPI-NX to $A ..."
New-Item -ItemType Directory -Force $A | Out-Null
robocopy "$Here\SD\switch\smapi-nx" $A /E /NFL /NDL /NJH /NJS /NP | Out-Null
New-Item -ItemType Directory -Force (Join-Path $Target "tmp"), "$A\home\.config", "$A\home\.local\share" | Out-Null

# 2. game files from the PC install (managed DLLs the Switch runtime doesn't provide, plus Content)
Write-Host "Copying game files from your PC install ..."
$fw = @{}
Get-ChildItem "$A\mono\framework_net9.0", "$A\mono\lib_net9.0" -Filter *.dll | % { $fw[$_.Name] = 1 }
$copied = 0
Get-ChildItem $GamePath -Filter *.dll | ? { -not $fw[$_.Name] } | % {
  try { [Reflection.AssemblyName]::GetAssemblyName($_.FullName) | Out-Null; Copy-Item $_.FullName "$G\" -Force; $copied++ } catch { }
}
Copy-Item "$GamePath\Stardew Valley.deps.json" "$G\" -Force
Copy-Item "$GamePath\Stardew Valley.deps.json" "$G\StardewModdingAPI.deps.json" -Force
Write-Host "  $copied game DLLs"
Write-Host "  Content folder (about 600 MB, this takes a while) ..."
robocopy "$GamePath\Content" "$G\Content" /E /NFL /NDL /NJH /NJS /NP | Out-Null

# 3. optional mods
if ($Mods) {
  Write-Host "Copying mods from $Mods ..."
  robocopy $Mods "$G\Mods" /E /XF *.zip /NFL /NDL /NJH /NJS /NP | Out-Null
}

Write-Host ""
Write-Host "Done. On the Switch: hold R while starting any game, then choose 'smapi_nx' in the Homebrew Menu."
Write-Host "Mods go to: switch\smapi-nx\game\Mods   Saves: switch\smapi-nx\home\.config\StardewValley\Saves"
