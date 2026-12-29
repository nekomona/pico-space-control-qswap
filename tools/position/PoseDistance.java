package dev.inputdock.position;

// Same-side hand root and controller origin. Neither missing coordinates nor
// stale poses should be interpreted as a zero-distance pickup.
public final class PoseDistance {
    public static int measure(long now, double controllerTime, int flags, double handTimeSeconds,
            int active, double cx, double cy, double cz, double hx, double hy, double hz,
            double headTime, double x, double y, double z, int confidence) {
        double age = now / 1e9 - handTimeSeconds;
        if ((active & 1) == 0 || !(age >= -0.05 && age <= .25)) return -1;
        if (headTime < 0 || !(Math.abs(now-headTime) <= 250_000_000)) return -3;
        double range = (hx-x)*(hx-x) + (hy-y)*(hy-y) + (hz-z)*(hz-z);
        if (!Double.isFinite(range)) return -3;
        if (range < 0.01 || range > 1.44) return -4;
        // -2 is release evidence only after the independent hand checks pass.
        if ((flags & 1) == 0 || !(Math.abs(now - controllerTime) <= 250_000_000)) return -2;
        // On the B3110 a hidden controller still returns fresh coordinates
        // with code 2. Only code 1 qualified during verified pickups. Unknown
        // codes cannot authorize pickup or bypass the release dwell.
        if (confidence != 1) return -5;
        double dx = cx - 1000*hx, dy = cy - 1000*hy, dz = cz - 1000*hz;
        double squared = dx*dx + dy*dy + dz*dz;
        return squared < 100000000 ? (int)Math.round(Math.sqrt(squared)) : -3;
    }
}
