<#
.SYNOPSIS
Inspect PICO input configuration and watch the tracking service and UI.
Only reads data. Numeric mappings below are observations on B3110 6.3.3.
.EXAMPLE
./Inspect-PicoInput.ps1 -WatchSeconds 60
#>
[CmdletBinding()]
param(
    [string]$Serial,
    [ValidateRange(0,3600)][int]$WatchSeconds = 0,
    [switch]$LiveOnly
)
$ErrorActionPreference = 'Stop'
$targets = foreach ($line in (adb devices)) {
    if ($line -match '^(\S+)\s+device\s*$') { $Matches[1] }
}
if (!$Serial -and @($targets).Count -eq 1) { $Serial = @($targets)[0] }
if (!$Serial -or $Serial -notin @($targets)) {
    throw 'Connect and authorize one headset in USB debugging, or select an online headset with -Serial.'
}

function Read-PicoShell {
    $result = adb -s $Serial shell @args
    if ($LASTEXITCODE -ne 0) { throw "Failed to read $args" }
    $result
}

$pattern = 'hand(?!le)|gesture|controller|interact|input[._-]?(mode|device|type|source)|tracking|somatosensory|\u624b\u67c4|\u624b\u52bf|\u4ea4\u4e92'
function Get-PicoInteractionSettings {
    $values = @{}
    foreach ($area in 'system','secure','global') {
        foreach ($entry in (Read-PicoShell settings list $area)) {
            $key,$value = $entry -split '=',2
            if ($key -notlike 'need_hand_shank_*' -and $key -match $pattern -and $value -match '^[a-zA-Z0-9._+-]{0,64}$') {
                $values["$area/$key"] = $value
            }
        }
    }
    $values
}

function Get-PicoLiveState {
    # One shell round trip. A change during sampling can produce a mixed row.
    $lines = Read-PicoShell 'dumpsys pvrtracking | grep ^system; echo ui=$(settings get global spatial_interaction_model); echo gesture=$(getprop sys.pxr.trackingservice.gesturemode); echo active=$(getprop sys.pxr.tracking.active_input_device); echo handStatus=$(getprop sys.pxr.tracking.status.hand_tracking); echo controllerStatus=$(getprop sys.pxr.tracking.status.controller_tracking); dumpsys xrtruntime info_only | grep connection || true'
    $row = [ordered]@{tracking='?'; ui='?'; gesture='?'; active='?'; handStatus='?'; controllerStatus='?'; connectedLR='?'}
    foreach ($line in $lines) {
        if ($line -match 'input device (\d+)') { $row.tracking = $Matches[1] }
        if ($line -match '^(ui|gesture|active|handStatus|controllerStatus)=(\d+)$') { $row[$Matches[1]] = $Matches[2] }
        if ($line -match 'Controller connection status: (\d+) (\d+)') { $row.connectedLR = $Matches[1] + $Matches[2] }
    }
    $label = switch ($row.tracking) { '1' {'hands'} '2' {'controllers'} default {'unknown'} }
    "$label  " + (($row.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join '  ')
}

function Show-PicoConfiguration {
    $config = Read-PicoShell dumpsys ConfigurationService | Where-Object { $_ -like '*"keyName"*' } | Select-Object -First 1
    if (!$config) { Write-Warning 'No PICO ConfigurationService data.'; return }
    'PICO ConfigurationService (distinct from Android settings)'
    foreach ($entry in ($config | ConvertFrom-Json)) {
        if ($entry.keyName -in 'space_os_body_interaction','space_os_controller_interaction','sys_tracking_hand_enable','space_os_quick_gesture_switch','sys_tracking_enable_controller_hand_both_running') {
            "$($entry.keyName) = $($entry.keyValue)"
            if ($entry.keyName -eq 'sys_tracking_hand_enable') {
                $mode = switch ($entry.keyValue) { '0' {'controllers'} '1' {'automatic'} '2' {'hands'} default {'unknown'} }
                "Configured input policy = $mode"
            }
        }
    }
}

function Show-PicoFunctions {
    if (!(Get-Command pico-cli.cmd -ErrorAction SilentlyContinue)) { Write-Warning 'Skipping App Functions. pico-cli.cmd missing.'; return }
    $reply = pico-cli.cmd app-function list -d $Serial --format json | ConvertFrom-Json
    if ($reply.tool_status -eq 'SUCCESS' -and $null -ne $reply.data) {
        'Registered App Functions matching the input filter'
        foreach ($package in $reply.data.PSObject.Properties) {
            foreach ($fn in $package.Value) {
                $meta = $fn.("AppFunctionStaticMetadata-" + $package.Name)
                $name = if ($meta.schemaName) { $meta.schemaName } else { $meta.functionId }
                if ($name -match $pattern) { "$($package.Name) $name" }
            }
        }
    } else { Write-Warning "App Function listing unavailable. $($reply.summary)" }
}

foreach ($prop in 'ro.product.model','ro.build.display.id','ro.build.version.incremental') {
    "$prop = $(Read-PicoShell getprop $prop)"
}
if (!$LiveOnly) {
    Show-PicoFunctions
    Show-PicoConfiguration
    'Input-related Android settings'
    $previous = Get-PicoInteractionSettings
    foreach ($key in ($previous.Keys | Sort-Object)) { "$key = $($previous[$key])" }
}
'Live input (tracking = pvrtracking, ui = spatial_interaction_model)'
$lastState = Get-PicoLiveState
'{0:HH:mm:ss.fff} {1}' -f (Get-Date),$lastState
if (!$WatchSeconds) { return }
"Watching for changes for $WatchSeconds seconds."
$timer = [Diagnostics.Stopwatch]::StartNew()
while ($timer.Elapsed.TotalSeconds -lt $WatchSeconds) {
    Start-Sleep -Milliseconds 250
    $state = Get-PicoLiveState
    if ($state -ne $lastState) {
        '{0:HH:mm:ss.fff} {1}' -f (Get-Date),$state
        $lastState = $state
    }
    if ($LiveOnly) { continue }
    $current = Get-PicoInteractionSettings
    foreach ($key in (@($previous.Keys) + @($current.Keys) | Sort-Object -Unique)) {
        if ($previous[$key] -cne $current[$key]) {
            '{0:HH:mm:ss.fff} {1} [{2}] -> [{3}]' -f (Get-Date),$key,$previous[$key],$current[$key]
        }
    }
    $previous = $current
}
