# Checks the builder's folder detection with fake Steam folders. Run: powershell -ExecutionPolicy Bypass -File tools\test-builder-paths.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$B = Join-Path $PSScriptRoot '..\builder'
function Get-FunctionText([string]$file, [string]$name) {
  $ast = [Management.Automation.Language.Parser]::ParseFile((Resolve-Path (Join-Path $B $file)).Path, [ref]$null, [ref]$null)
  $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name }.GetNewClosure(), $true).Extent.Text
}
function Check([string]$what, $is, $want) { if ("$is" -ne "$want") { throw "FAILED $what`: '$is', expected '$want'" }; "ok   $what" }
. ([scriptblock]::Create((Get-FunctionText 'Build-Core.ps1' 'Find-Game')))
. ([scriptblock]::Create((Get-FunctionText 'Builder.ps1' 'Update-Game')))

$T = Join-Path $env:TEMP "smapinx-paths-$PID"
$old = ${env:ProgramFiles(x86)}, $env:ProgramFiles
function New-Game([string]$p, [switch]$Mods) { New-Item -ItemType Directory -Force $p | Out-Null; Set-Content "$p\Stardew Valley.dll" x; if ($Mods) { New-Item -ItemType Directory "$p\Mods" | Out-Null }; $p }
try {
  ${env:ProgramFiles(x86)} = "$T\pf86"; $env:ProgramFiles = "$T\pf"
  $script:steam = $null
  function Get-ItemProperty { if ($script:steam) { [pscustomobject]@{ SteamPath = $script:steam } } }
  Check 'nothing installed' (Find-Game) ''
  $lib = New-Game "$T\lib2\steamapps\common\Stardew Valley" -Mods
  New-Item -ItemType Directory -Force "$T\steam\steamapps" | Out-Null
  Set-Content "$T\steam\steamapps\libraryfolders.vdf" ('"path"  "Q:\\Gone"', ('"path"  "' + "$T\lib2".Replace('\', '\\') + '"'))
  $script:steam = "$T\steam".Replace('\', '/')
  Check 'Steam elsewhere, second library, missing drive' (Find-Game) $lib
  $own = New-Game "$T\steam\steamapps\common\Stardew Valley"
  Check 'Steam elsewhere, own library' (Find-Game) $own
  $std = New-Game "$T\pf86\Steam\steamapps\common\Stardew Valley" -Mods
  Check 'standard Steam folder first' (Find-Game) $std

  $script:autoMods = ''; $pic = [pscustomobject]@{ Image = $null }
  $game = @([pscustomobject]@{ Text = $std }, $null, [pscustomobject]@{ Text = ''; ForeColor = $null }); $mods = @([pscustomobject]@{ Text = '' })
  Update-Game; Check 'Mods filled in' $mods[0].Text "$std\Mods"
  $game[0].Text = $lib; Update-Game; Check 'Mods follow the game folder' $mods[0].Text "$lib\Mods"
  $game[0].Text = $own; Update-Game; Check 'no Mods folder: empty' $mods[0].Text ''
  $game[0].Text = $std; Update-Game; $mods[0].Text = ''; Update-Game; Check 'cleared by the user stays empty' $mods[0].Text ''
  $mods[0].Text = 'D:\MyMods'; $game[0].Text = $lib; Update-Game; Check 'chosen by the user stays' $mods[0].Text 'D:\MyMods'
  'all ok'
} finally {
  ${env:ProgramFiles(x86)} = $old[0]; $env:ProgramFiles = $old[1]
  Remove-Item $T -Recurse -Force -ErrorAction SilentlyContinue
}
