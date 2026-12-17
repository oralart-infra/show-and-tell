# Builds Show & Tell, installs it in %LOCALAPPDATA%\Programs\Show & Tell, adds it to the Start menu and starts it.
# Run from anywhere: powershell -ExecutionPolicy Bypass -File windows\install.ps1
$ErrorActionPreference = 'Stop'
$target = Join-Path $env:LOCALAPPDATA 'Programs\Show & Tell'

dotnet publish "$PSScriptRoot\ShowAndTell.csproj" -c Release -o "$PSScriptRoot\bin\publish" --nologo -v quiet
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Quit the running copy so its files can be replaced.
Get-Process ShowAndTell -ErrorAction Ignore | Stop-Process -Force
Start-Sleep -Milliseconds 300
New-Item -ItemType Directory -Force $target | Out-Null
Copy-Item "$PSScriptRoot\bin\publish\*" $target -Recurse -Force

$exe = Join-Path $target 'ShowAndTell.exe'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'Show & Tell.lnk'))
$shortcut.TargetPath = $exe
$shortcut.Save()
Start-Process $exe
