[CmdletBinding()]
param(
    [string]$Sdk = $env:ANDROID_HOME,
    [string]$BuildTools = '37.0.0',
    [string]$Zig,
    [string]$KeyStore
)
$ErrorActionPreference = 'Stop'
if (!$Zig) { $Zig = "$PSScriptRoot/out/native-build/ziglang/zig.exe" }
if (!$Sdk) { $Sdk = Join-Path $env:LOCALAPPDATA 'Android/Sdk' }
if (!$KeyStore) { $KeyStore = Join-Path $PSScriptRoot 'out/position/debug.p12' }
else { $KeyStore = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($KeyStore) }
foreach ($library in 'libtrackingclient.pxr.so','libpxrcontrollerclient.pxr.so') {
    if (!(Test-Path -LiteralPath "$PSScriptRoot/../firmware/pose/$library")) {
        throw "Missing $library. See the headset library setup in tools/README.md."
    }
}
$bt = Join-Path $Sdk "build-tools/$BuildTools"
$android = Join-Path $Sdk 'platforms/android-35/android.jar'
function Invoke-PositionBuildStep([string]$Exe) {
    & $Exe @args
    if ($LASTEXITCODE) { throw "$Exe failed with exit code $LASTEXITCODE" }
}
$work = Join-Path $PSScriptRoot 'out/position'
New-Item -ItemType Directory -Force -Path "$work/lib/arm64-v8a" | Out-Null
$env:ZIG_GLOBAL_CACHE_DIR="$PSScriptRoot/out/zig-cache"
$env:ZIG_LOCAL_CACHE_DIR="$PSScriptRoot/out/zig-cache-local"
Push-Location $work
try {
    # Do not embed local build paths in the distributed native library.
    Invoke-PositionBuildStep $Zig cc -target aarch64-linux-android -shared -fPIC -nostdlib -O2 -g0 -s -fno-sanitize=all '-Wl,-z,max-page-size=16384' -o lib/arm64-v8a/libposition.so ../../position/pose.c ../../../firmware/pose/libtrackingclient.pxr.so ../../../firmware/pose/libpxrcontrollerclient.pxr.so
    $sources = Get-ChildItem ../../position -Filter '*.java' | ForEach-Object FullName
    Invoke-PositionBuildStep javac --release 11 -encoding UTF-8 -classpath $android -d . @sources
    $classes = Get-ChildItem dev/inputdock/position -Filter '*.class' | Where-Object { $_.Name -notlike 'PositionService*' } | ForEach-Object FullName
    Invoke-PositionBuildStep java -cp "$bt/lib/d8.jar" com.android.tools.r8.D8 --min-api 31 --lib $android --output . @classes
    Invoke-PositionBuildStep "$bt/aapt2.exe" compile --dir ../../position/res -o resources.zip
    Invoke-PositionBuildStep "$bt/aapt2.exe" link -I $android --manifest ../../position/AndroidManifest.xml -o unsigned.apk resources.zip
    Invoke-PositionBuildStep jar uf unsigned.apk classes.dex lib/arm64-v8a/libposition.so
    Invoke-PositionBuildStep "$bt/zipalign.exe" -f 4 unsigned.apk aligned.apk
    # Let the tools prompt interactively or use a process-local environment
    # variable. Neither the password nor the private key belongs in the ZIP.
    $generateOptions = @()
    $signOptions = @()
    if ($env:INPUTLAB_STORE_PASSWORD) {
        $generateOptions = @('-storepass:env','INPUTLAB_STORE_PASSWORD','-keypass:env','INPUTLAB_STORE_PASSWORD')
        $signOptions = @('--ks-pass','env:INPUTLAB_STORE_PASSWORD')
    }
    if (!(Test-Path -LiteralPath $KeyStore)) {
        Invoke-PositionBuildStep keytool -genkeypair -storetype PKCS12 -keystore $KeyStore @generateOptions -alias inputlab -keyalg RSA -keysize 3072 -validity 10000 -dname 'CN=Input Lab'
    }
    Invoke-PositionBuildStep java -jar "$bt/lib/apksigner.jar" sign --ks $KeyStore @signOptions --out position.apk aligned.apk
    Invoke-PositionBuildStep java -jar "$bt/lib/apksigner.jar" verify position.apk
    Get-Item position.apk | Select-Object FullName,Length
} finally { Pop-Location }
