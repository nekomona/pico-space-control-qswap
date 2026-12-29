package dev.inputdock.configtool;

// A global policy, with independent evidence for each hand/controller pair.
// Only -2 (lost) and -5 (low confidence) imply a usable hand without
// reliable controller position. Neither can authorize pickup.
final class Proximity {
    private int near, far, instant;
    private final int[] keys = {-1,-1};
    private final long[] away = {-1,-1};
    private long previous = -1;
    private int engaged;
    private boolean controllers;
    private String reason = "startup";

    Proximity(int near, boolean controllers) {
        this(near,near + 60,(near + 60) * 3 / 2,controllers);
    }

    Proximity(int near, int far, int instant, boolean controllers) {
        setLimits(near,far,instant);
        this.controllers = controllers;
    }

    static void validate(int near, int far, int instant) {
        if (near < 50 || near > 300 || far <= near || far > 600 || instant <= far || instant > 1200 ||
                near % 10 != 0 || far % 10 != 0 || instant % 5 != 0)
            throw new IllegalArgumentException("Expected pickup < drop < instant drop");
    }

    void setLimits(int near, int far, int instant) {
        validate(near,far,instant);
        if (near == this.near && far == this.far && instant == this.instant) return;
        this.near = near;
        this.far = far;
        this.instant = instant;
        // A partially elapsed dwell belongs to the previous thresholds.
        // Preserve the engaged sides and button edges through a live adjustment.
        away[0] = away[1] = -1;
    }

    String reason() { return reason; }

    private int pickup(int side, int mm, int mask) {
        // Establish a baseline on startup and after a gap. A button already
        // down when a hand enters pickup range must not count as a new edge.
        int rising = keys[side] < 0 || mask < 0 ? 0 : mask & ~keys[side];
        keys[side] = mask;
        return mm >= 0 && mm <= near ? rising : 0;
    }

    private boolean released(int side, int mm, long now) {
        // Only measured separations can skip the dwell. Lost and estimated
        // controllers have negative codes and still require a usable hand.
        if (mm > instant) return true;
        if (mm != -2 && mm != -5 && mm < far) {
            away[side] = -1;
            return false;
        }
        if (away[side] < 0) away[side] = now;
        return now - away[side] > 1000;
    }

    String mode(int left, int right, int leftKeys, int rightKeys, long now) {
        if (previous >= 0 && (now <= previous || now - previous > 100)) {
            away[0] = away[1] = -1;
            keys[0] = keys[1] = -1;
        }
        previous = now;
        int l = pickup(0,left,leftKeys), r = pickup(1,right,rightKeys);
        if (l != 0 || r != 0) {
            if (!controllers) reason = (l != 0 ? "left-" : "right-") +
                    (((l | r) & 127) != 0 ? "press" : "touch");
            controllers = true;
            if (l != 0) engaged |= 1;
            if (r != 0) engaged |= 2;
        }
        if (!controllers) return "2";

        // A session started in Controllers has no pickup history. Infer the
        // held side from close pairs, or let either usable hand show release.
        if (engaged == 0) {
            if (left >= 0 && left < far) engaged |= 1;
            if (right >= 0 && right < far) engaged |= 2;
        }
        int clear = (released(0,left,now) ? 1 : 0) | (released(1,right,now) ? 2 : 0);
        if (engaged != 0) clear &= engaged;
        engaged &= ~clear;
        if (clear != 0 && engaged == 0) {
            controllers = false;
            away[0] = away[1] = -1;
            int distance = (clear & 1) != 0 ? left : right;
            reason = ((clear & 1) != 0 ? "left-" : "right-") +
                    (distance > instant ? "instant-drop" : distance == -2 ? "lost" :
                            distance == -5 ? "low-confidence" : "away");
        }
        return controllers ? "0" : "2";
    }
}
