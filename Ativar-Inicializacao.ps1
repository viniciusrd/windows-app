$ErrorActionPreference = 'Stop'
$widget = Join-Path $PSScriptRoot 'bin\Release\net8.0-windows10.0.19041.0\Painel Setup Gamer.exe'
if (!(Test-Path -LiteralPath $widget)) { throw 'Compile o widget antes de configurar a inicialização.' }
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
New-ItemProperty -Path $key -Name 'PainelSetupGamer' -PropertyType String -Value ('"' + $widget + '" --logon') -Force | Out-Null

# Substitui a entrada criada pelas versões anteriores após registrar o novo executável.
foreach ($old in 'PainelDoMonitor', 'LuzDoMonitorOF10') {
    if ((Get-Item -LiteralPath $key).GetValueNames() -contains $old) {
        Remove-ItemProperty -LiteralPath $key -Name $old
    }
}
