$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.dotnet'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$project = Join-Path $PSScriptRoot 'InputLab.csproj'
$props = @('-p:RuntimeIdentifier=win-x64', '-p:PublishSingleFile=true',
           '-p:EnableSingleFileAnalyzer=false', '-p:SelfContained=false', '-p:DebugType=None')
dotnet restore $project --source $PSScriptRoot @props
if ($LASTEXITCODE) { throw 'Desktop restore failed' }
dotnet publish $project -c Release --no-restore @props
if ($LASTEXITCODE) { throw 'Desktop publish failed' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'bin/Release/net9.0-windows/win-x64/publish/InputLab.exe') -Destination (Split-Path -Parent $PSScriptRoot) -Force
