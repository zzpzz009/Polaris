$ErrorActionPreference='Stop'
$env:DOTNET_CLI_HOME=Join-Path $PSScriptRoot 'work/dotnet'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:APPDATA=$env:LOCALAPPDATA=$env:DOTNET_CLI_HOME
dotnet publish "$PSScriptRoot/src/AIWorkspace.csproj" -c Release --no-self-contained -o "$PSScriptRoot/app" -p:NuGetAudit=false -p:TargetPlatformDisplayName=Windows -p:UseSharedCompilation=false --source $PSScriptRoot
exit $LASTEXITCODE
