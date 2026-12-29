# Run after building the desktop, helper JAR and APK from a clean checkout.
[CmdletBinding()]
param([string]$OutputDir)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$OutputDir) { $OutputDir = Join-Path $root 'dist' }
$files = @(
    'InputLab.exe','README.md','LICENSE','SECURITY.md','tools/README.md',
    'tools/input-mode.mjs','tools/input-policy.mjs','tools/position-session.mjs',
    'tools/position/session.sh','tools/position/snapshot.sh',
    'tools/out/configtool/configtool.jar','tools/out/position/position.apk'
)
foreach ($file in $files) {
    if (!(Test-Path -LiteralPath (Join-Path $root $file) -PathType Leaf)) {
        throw "Missing $file. Complete the builds in tools/README.md first."
    }
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
# Check the bytes that will ship, including compiled code inside the APK
# and JAR. Text-only source scanners may skip these files.
function Test-PackageEntry([string]$Name, [byte[]]$Data) {
    if ($Name -match '\.(apk|jar)$') {
        $stream = [IO.MemoryStream]::new($Data)
        $nested = [IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Read)
        try {
            foreach ($entry in $nested.Entries) {
                if ($entry.FullName -notmatch '^(AndroidManifest\.xml|res/drawable/input_lab\.xml|resources\.arsc|classes\.dex|lib/arm64-v8a/libposition\.so|META-INF/(MANIFEST\.MF|[\w-]+\.(SF|RSA|EC|DSA))?)$') {
                    throw "Unexpected content inside $Name. Inspect the archive before releasing."
                }
                $inputStream = $entry.Open()
                $buffer = [IO.MemoryStream]::new()
                try {
                    $inputStream.CopyTo($buffer)
                    Test-PackageEntry $entry.FullName $buffer.ToArray()
                } finally { $inputStream.Dispose(); $buffer.Dispose() }
            }
        } finally { $nested.Dispose(); $stream.Dispose() }
    }
    $text = [Text.Encoding]::ASCII.GetString($Data).Replace([string][char]0,'')
    if ($text -match '(?i)[a-z]:[\\/](users|devel|build|projects)[\\/]|\.debug_info|-----BEGIN [^-]*PRIVATE KEY-----|\bPB\d{4}[A-Z0-9]{8,}\b|\b192\.168\.\d{1,3}\.\d{1,3}\b' -or
        $text.Contains($root) -or $text.Contains($root.Replace('\','/'))) {
        throw "Local data or debug symbols detected in $Name"
    }
}
foreach ($file in $files) {
    Test-PackageEntry $file ([IO.File]::ReadAllBytes((Join-Path $root $file)))
}
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$path = Join-Path (Resolve-Path -LiteralPath $OutputDir).Path 'InputLab-win-x64.zip'
if (Test-Path -LiteralPath $path) { throw "Already exists. Use a new -OutputDir to preserve $path" }
$archive = [System.IO.Compression.ZipFile]::Open($path,'Create')
try {
    foreach ($file in $files) {
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $root $file), $file) | Out-Null
    }
} finally { $archive.Dispose() }
Get-FileHash -LiteralPath $path -Algorithm SHA256
