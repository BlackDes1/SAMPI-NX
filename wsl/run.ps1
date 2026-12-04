# Start a WSL script (as root) detached; output goes to wsl/logs/<name>.log. Usage: run.ps1 <script.sh>
param([string]$Script)
$N = (Resolve-Path "$PSScriptRoot\..").Path
$name = [IO.Path]::GetFileNameWithoutExtension($Script)
$wslN = "/mnt/" + $N.Substring(0,1).ToLower() + ($N.Substring(2) -replace '\\','/')
$cmd = "cd '$wslN/wsl' && bash '$Script' > 'logs/$name.log' 2>&1; echo EXIT=`$? >> 'logs/$name.log'"
Start-Process wsl.exe -ArgumentList @('-d','Ubuntu','-u','root','--','bash','-c',"`"$cmd`"") -WindowStyle Hidden
"started $Script -> wsl/logs/$name.log ($wslN)"
