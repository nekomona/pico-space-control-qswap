#!/system/bin/sh
# The ADB launch shell has exited by the time the reader starts.
cd /data/local/tmp/inputlab-position || exit 1
umask 077
jar=/data/local/tmp/inputdock-session.jar
trap 'rm -f stop limits limits.read session.sh session.boot "$jar"' EXIT
cat /proc/sys/kernel/random/boot_id > session.boot
rm -f limits limits.read
drop=${3:-$(($2 + 60))}
instant=${4:-$((drop * 3 / 2))}
CLASSPATH="$jar" app_process /system/bin dev.inputdock.configtool.ConfigTool position "$1" "$2" "$(getprop sys.pxr.tracking.active_input_device)" "$drop" "$instant"
