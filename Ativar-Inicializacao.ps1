$ErrorActionPreference = 'Stop'
$widget = Join-Path $PSScriptRoot 'bin\Release\net8.0-windows10.0.19041.0\Luz do monitor.exe'
if (!(Test-Path -LiteralPath $widget)) { throw 'Compile o widget antes de configurar a inicialização.' }
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
New-ItemProperty -Path $key -Name 'LuzDoMonitorOF10' -PropertyType String -Value ('"' + $widget + '" --logon') -Force | Out-Null
