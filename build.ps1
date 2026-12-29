param([switch]$Stage)
$ErrorActionPreference='Stop'
$env:DOTNET_CLI_HOME=Join-Path $PSScriptRoot 'work/dotnet'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:APPDATA=$env:LOCALAPPDATA=$env:DOTNET_CLI_HOME
$project=Join-Path $PSScriptRoot 'src/AIWorkspace.csproj'
$version=([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version
if($version -notmatch '^\d+\.\d+\.\d+$'){throw 'Expected a three-part desktop version'}
$output=Join-Path $PSScriptRoot $(if($Stage){"work/releases/$version/app"}else{'app'})
dotnet publish $project -c Release --no-self-contained -o $output -p:NuGetAudit=false -p:TargetPlatformDisplayName=Windows -p:UseSharedCompilation=false --source $PSScriptRoot
if($LASTEXITCODE){exit $LASTEXITCODE}
$app=Get-Item (Join-Path $output 'AIWorkspace.exe')
if($app.VersionInfo.ProductVersion -ne $version){throw 'Unexpected application version'}
Write-Host "Polaris v$version  $($app.FullName)"

$center=Join-Path $output 'SkillCenter'
dotnet publish (Join-Path $PSScriptRoot 'SkillCenter/SkillCenter.csproj') -c Release --no-self-contained -o $center -p:NuGetAudit=false -p:UseSharedCompilation=false --source $PSScriptRoot
if($LASTEXITCODE){exit $LASTEXITCODE}
if(!(Test-Path -LiteralPath (Join-Path $center 'SkillCenter.exe') -PathType Leaf)){throw 'Missing SkillCenter.exe'}
