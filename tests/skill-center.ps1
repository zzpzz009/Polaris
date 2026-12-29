$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$env:DOTNET_CLI_HOME=Join-Path $root 'work/skill-tests'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='1'
$env:APPDATA=$env:LOCALAPPDATA=$env:DOTNET_CLI_HOME
$env:NUGET_PACKAGES=Join-Path $env:DOTNET_CLI_HOME 'packages'
$env:TEMP=$env:TMP=$env:DOTNET_CLI_HOME
[void][IO.Directory]::CreateDirectory($env:TEMP)
dotnet build (Join-Path $root 'SkillCenter.Tests/SkillCenter.Tests.csproj') -c Release -p:UseSharedCompilation=false --disable-build-servers --source $root
if($LASTEXITCODE){exit $LASTEXITCODE}
dotnet (Join-Path $root 'SkillCenter.Tests/bin/Release/net9.0-windows/SkillCenter.Tests.dll')
exit $LASTEXITCODE
