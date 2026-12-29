[CmdletBinding()]
param(
    [string]$Sdk = $env:ANDROID_HOME,
    [string]$BuildTools = '37.0.0'
)
# Builds tools/out/configtool/configtool.jar, a dex jar run on the headset with
#   CLASSPATH=/data/local/tmp/configtool.jar app_process /system/bin dev.inputdock.configtool.ConfigTool
$ErrorActionPreference = 'Stop'
if (!$Sdk) { $Sdk = Join-Path $env:LOCALAPPDATA 'Android/Sdk' }
$bt = Join-Path $Sdk "build-tools/$BuildTools"
$android = Join-Path $Sdk 'platforms/android-35/android.jar'
function Invoke-ToolBuildStep([string]$Exe) {
    & $Exe @args
    if ($LASTEXITCODE) { throw "$Exe failed with exit code $LASTEXITCODE" }
}
$work = Join-Path $PSScriptRoot 'out/configtool'
New-Item -ItemType Directory -Force -Path $work | Out-Null
Push-Location $work
try {
    Invoke-ToolBuildStep javac --release 11 -classpath $android -d . ../../ConfigTool.java ../../Proximity.java ../../Wireless.java ../../Headset.java
    $classes = Get-ChildItem dev/inputdock/configtool -Filter '*.class' | ForEach-Object FullName
    Invoke-ToolBuildStep java -cp "$bt/lib/d8.jar" com.android.tools.r8.D8 --min-api 31 --lib $android --output . @classes
    if (Test-Path -LiteralPath configtool.jar) { Remove-Item -LiteralPath configtool.jar }
    Invoke-ToolBuildStep jar cf configtool.jar classes.dex
    Get-Item configtool.jar | Select-Object FullName,Length
} finally { Pop-Location }
