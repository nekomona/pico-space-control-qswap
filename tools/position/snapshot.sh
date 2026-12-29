#!/system/bin/sh
echo model=$(getprop ro.product.model)
echo version=$(getprop ro.build.display.id)
dumpsys pvrtracking | grep ^system
echo ui=$(settings get global spatial_interaction_model)
dumpsys xrtruntime info_only | grep 'Controller connection status'
dumpsys ConfigurationService | grep -oE 'sys_tracking_hand_enable.{0,25}' || true
if [ -f /data/local/tmp/inputdock-session.jar ]; then
    echo session=1
    tail -n 1 /data/local/tmp/inputlab-position/events 2>/dev/null
    echo uptime=$(cut -d. -f1 /proc/uptime)
fi
