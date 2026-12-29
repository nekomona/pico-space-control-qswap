package dev.inputdock.configtool;

import dev.inputdock.position.PoseDistance;

public final class ProximityTest {
    static final int X_PRESS = 4, GRIP = 16, X_TOUCH = 128, TRIGGER_TOUCH = 1024;
    private static void expect(Proximity p,long time,int left,int right,int l,int r,String mode) {
        String result = p.mode(left,right,l,r,time);
        if (!result.equals(mode)) throw new AssertionError("At "+time+" expected "+mode+" got "+result);
    }
    private static void hold(Proximity p,long start,long end,int left,int right,String mode) {
        for (long t=start;t<=end;t+=50) expect(p,t,left,right,0,0,mode);
    }

    private static void measure() {
        long now = 10_000_000_000L;
        if (PoseDistance.measure(now,now,1,9.95,1,200,-500,-600,.23,-.46,-.48,now,0,0,0,1) != 130 ||
            PoseDistance.measure(now,now,1,9.95,0,0,0,0,0,0,.3,now,0,0,0,1) != -1 ||
            PoseDistance.measure(now,now,1,9.4,1,0,0,0,0,0,.3,now,0,0,0,1) != -1 ||
            PoseDistance.measure(now,0,1,9.95,1,0,0,0,0,0,.3,now,0,0,0,1) != -2 ||
            PoseDistance.measure(now,now,0,9.95,1,0,0,0,0,0,.3,now,0,0,0,1) != -2 ||
            PoseDistance.measure(now,now,0,9.95,0,0,0,0,0,0,.3,now,0,0,0,1) != -1 ||
            PoseDistance.measure(now,now,0,9.95,1,0,0,0,0,0,1.3,now,0,0,0,1) != -4 ||
            PoseDistance.measure(now,now,1,9.95,1,0,0,0,0,0,.05,now,0,0,0,1) != -4 ||
            PoseDistance.measure(now,now,1,9.95,1,0,0,0,0,0,.3,0,0,0,0,1) != -3 ||
            PoseDistance.measure(now,now,1,9.95,1,0,0,0,Double.NaN,0,0,now,0,0,0,1) != -3)
            throw new AssertionError("Distance or tracking validity mismatch");
    }

    private static void instantDrop() {
        Proximity p = new Proximity(140,false);
        expect(p,0,100,500,0,0,"2");
        expect(p,15,100,500,X_TOUCH,0,"0"); // unrelated side is already far
        expect(p,30,300,500,0,0,"0");       // exactly 1.5 times drop
        expect(p,45,301,500,0,0,"2");       // first sample beyond the threshold
        if (!p.reason().equals("left-instant-drop")) throw new AssertionError("Missing instant drop reason");
        expect(p,60,100,100,0,GRIP,"0");
        expect(p,75,100,301,0,0,"2");       // no intermediate reading required
        if (!p.reason().equals("right-instant-drop")) throw new AssertionError("Wrong instant drop side");

        p = new Proximity(130,210,325,false);
        expect(p,0,100,100,0,0,"2");
        expect(p,15,100,100,GRIP,GRIP,"0");
        expect(p,30,326,100,0,GRIP,"0");    // right still engaged
        expect(p,45,100,325,0,GRIP,"0");
        expect(p,60,100,326,0,0,"2");

        p = new Proximity(140,true);
        expect(p,0,100,-1,0,0,"0");
        for (int code : new int[]{-1,-2,-3,-4,-5})
            expect(p,50-code*10,code,500,0,0,"0");
        expect(p,115,301,500,0,0,"2");
        for (int[] invalid : new int[][]{{140,140,300},{140,201,200},{140,200,200},{140,601,700},{140,200,1201}}) {
            try { new Proximity(invalid[0],invalid[1],invalid[2],false); throw new AssertionError("Invalid distances accepted"); }
            catch (IllegalArgumentException ok) {}
        }
        p = new Proximity(140,false);
        expect(p,0,150,400,GRIP,0,"2");
        p.setLimits(160,230,350);
        expect(p,50,150,400,GRIP,0,"2"); // already held before tuning
        expect(p,100,150,400,0,0,"2");
        expect(p,150,150,400,GRIP,0,"0");
        hold(p,200,1100,320,500,"0");
        p.setLimits(160,250,350);
        hold(p,1150,1500,320,500,"0"); // dwell reset
        p.setLimits(160,250,310);
        expect(p,1550,320,500,0,0,"2"); // next measured sample
    }

    private static void fallback(int confidence) {
        long now = 10_000_000_000L;
        // A pocketed controller reported a fresh pose only 61 mm from the hand.
        int estimated = PoseDistance.measure(now,now,1,9.95,1,61,0,300,0,0,.3,now,0,0,0,confidence);
        int distant = PoseDistance.measure(now,now,1,9.95,1,500,0,300,0,0,.3,now,0,0,0,confidence);
        if (estimated != -5 || distant != -5 ||
            PoseDistance.measure(now,now,1,9.95,0,20,0,300,0,0,.3,now,0,0,0,confidence) != -1 ||
            PoseDistance.measure(now,now,1,9.95,1,20,0,300,0,0,1.3,now,0,0,0,confidence) != -4)
            throw new AssertionError("Invalid hand or controller evidence at confidence " + confidence);
        Proximity pocket = new Proximity(140,false);
        expect(pocket,0,estimated,100,0,0,"2");
        expect(pocket,50,estimated,100,X_TOUCH,0,"2");
        expect(pocket,100,100,100,X_TOUCH,0,"2"); // no pickup on recovery with held button
        expect(pocket,150,100,100,X_PRESS,0,"0");
        hold(pocket,200,1100,distant,100,"0"); // no instant release
        hold(pocket,1150,1300,-1,100,"0");
        hold(pocket,1350,2350,estimated,100,"0");
        expect(pocket,2351,estimated,100,0,0,"2");
        if (!pocket.reason().equals("left-low-confidence")) throw new AssertionError("Missing confidence reason");
    }

    public static void main(String[] args) {
        measure();
        instantDrop();
        for (int confidence : new int[]{0,2,3,5,255}) fallback(confidence);
        Proximity p = new Proximity(140,false);
        hold(p,0,2000,99,426,"2"); // motion or hover alone
        expect(p,2050,99,426,0,TRIGGER_TOUCH,"2"); // wrong side
        expect(p,2100,300,426,X_TOUCH,0,"2"); // outside pickup
        expect(p,2150,105,426,X_TOUCH,0,"2"); // already touching
        expect(p,2200,140,426,X_TOUCH | X_PRESS,0,"0"); // fresh press at boundary
        hold(p,2250,3700,199,426,"0"); // release of button and hysteresis
        hold(p,3750,4750,200,426,"0"); // exactly one second
        expect(p,4751,200,426,0,0,"2");
        expect(p,4800,400,100,0,GRIP,"0");
        hold(p,4850,7050,400,-1,"0"); // hand occlusion cannot release
        hold(p,7100,8150,400,-4,"0"); // outside usable reach
        hold(p,8200,9150,400,-2,"0");
        expect(p,9200,400,-1,0,0,"0"); // interruption restarts dwell
        hold(p,9250,10250,400,-2,"0");
        expect(p,10251,400,-2,0,0,"2"); // only controller lost
        if (!p.reason().equals("right-lost")) throw new AssertionError("Missing release reason");

        p = new Proximity(140,true);
        hold(p,0,500,110,400,"0");
        hold(p,550,1500,250,400,"0");
        hold(p,1800,2800,250,400,"0"); // no dwell across a sample gap
        expect(p,2801,250,400,0,0,"2");
        expect(p,3000,100,100,X_PRESS,0,"2"); // baseline after gap
        expect(p,3050,100,100,0,0,"2");
        expect(p,3100,100,100,X_TOUCH,TRIGGER_TOUCH,"0");
        hold(p,3150,4350,400,110,"0"); // right still in use
        hold(p,4400,5400,400,300,"0");
        expect(p,5401,400,300,0,0,"2");

        p = new Proximity(140,true);
        hold(p,0,1300,-1,-1,"0");
        hold(p,1350,2200,240,-1,"0");
        hold(p,2250,3250,-1,230,"0"); // don't combine sides
        expect(p,3251,-1,230,0,0,"2");

        for (int bit=1;bit<=1024;bit*=2) {
            p = new Proximity(140,false);
            expect(p,0,99,99,bit,0,"2");
            expect(p,20,99,99,0,0,"2");
            expect(p,40,99,99,bit,0,"0");
        }
        for (int invalid : new int[]{49,301}) {
            try { new Proximity(invalid,false); throw new AssertionError("Invalid threshold accepted"); }
            catch (IllegalArgumentException ok) {}
        }
        System.out.println("Proximity tests passed");
    }
}
