$ErrorActionPreference = 'Stop'
$widget = Join-Path $PSScriptRoot 'bin\Release\net8.0-windows10.0.19041.0\Painel do Monitor.exe'
if (!(Test-Path -LiteralPath $widget)) { throw 'Compile o widget antes de configurar a inicialização.' }
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
New-ItemProperty -Path $key -Name 'PainelDoMonitor' -PropertyType String -Value ('"' + $widget + '" --logon') -Force | Out-Null

# Substitui a entrada criada pelas versões anteriores após registrar o novo executável.
if ((Get-Item -LiteralPath $key).GetValueNames() -contains 'LuzDoMonitorOF10') {
    Remove-ItemProperty -LiteralPath $key -Name 'LuzDoMonitorOF10'
}
