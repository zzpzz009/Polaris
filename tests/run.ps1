$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$env:DOTNET_CLI_HOME=Join-Path $PSScriptRoot '../work/tests/dotnet'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='1'
$env:APPDATA=$env:LOCALAPPDATA=$env:DOTNET_CLI_HOME
$env:NUGET_PACKAGES=Join-Path $PSScriptRoot '../work/tests/pkg'
$env:TEMP=$env:TMP=$env:DOTNET_CLI_HOME
[void][IO.Directory]::CreateDirectory($env:TEMP)
dotnet build Tests.csproj -c Release -p:NuGetAudit=false -p:TargetPlatformDisplayName=Windows -p:UseSharedCompilation=false --disable-build-servers --source $PSScriptRoot
if($LASTEXITCODE){exit $LASTEXITCODE}
dotnet .\bin\Release\net9.0-windows\Tests.dll
exit $LASTEXITCODE
