Set-Location $PSScriptRoot
dotnet build Luz.csproj -c Release
exit $LASTEXITCODE
