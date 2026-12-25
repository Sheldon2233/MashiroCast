package com.genymobile.scrcpy.video;

/** All rate values are in bits per second. This controller never resizes a frame. */
public final class RatePolicy {
    public final int cap, floor;
    private int target, healthy, strikes;
    public final int safetyFloor;
    private double signal = Double.NaN;

    public RatePolicy(int ceiling) {
        cap = ceiling;
        floor = Math.min(cap, cap <= 8000000 ? 4000000 : cap <= 20000000 ? 8000000 : cap <= 40000000 ? 14000000 : 32000000);
        safetyFloor=Math.min(floor,cap<=8000000?2000000:cap<=20000000?4000000:8000000);
        target = Math.max(floor, cap * 7 / 10);
    }

    public int target() { return target; }

    // One sample per second of active transmission. Wi-Fi PHY speed is not throughput.
    public int update(int rssi, int txMbps, long blockedMs, long peakMs, long pacedMs, long sentBps) {
        int budget = cap;
        if (rssi < 0 && rssi > -126) {
            signal = Double.isNaN(signal) ? rssi : rssi<signal?signal*0.25+rssi*0.75:signal*0.65+rssi*0.35;
            double fraction = Math.min(1, Math.max(0, (signal + 79) / 19));
            budget = (int)(floor + fraction * (cap - floor));
        }
        if (txMbps > 0 && txMbps < 10000) {
            budget = (int)Math.min(budget, txMbps * 200000L);
        }
        budget = Math.max(floor, budget);
        boolean pressure = blockedMs >= 150 || peakMs >= 85 || pacedMs > 40 || sentBps > cap * 1.03;
        // RSSI alone never breaks the quality floor. Persistent sender stalls can.
        boolean stalled=blockedMs>=240||peakMs>=110;
        strikes=stalled?Math.min(4,strikes+1):Math.max(0,strikes-1);
        if (pressure) {
            healthy = 0;
            int allowed=target<floor||strikes>=2?safetyFloor:floor;
            if(strikes>=2&&sentBps>0)budget=(int)Math.min(budget,sentBps*83/100);
            target = Math.max(allowed, Math.min(budget, (int)((long)target*(stalled?60:75)/100)));
        } else if (budget < target * 0.94) {
            healthy = 0;
            target = budget;
        } else if (blockedMs < 60 && peakMs < 35 && pacedMs < 10 && budget > target + 150000) {
            if (++healthy >= 3) {
                target = Math.min(budget, target + Math.min(cap / 10,Math.max(500000,target/3)));
                healthy = 0;
            }
        } else {
            healthy = 0;
        }
        target = Math.min(cap, Math.max(safetyFloor, target / 100000 * 100000));
        return target;
    }

    /** Video payload token bucket. Allow 120 ms credit for I-frames. */
    public static final class Pacer {
        private final long rate, burst;
        private long next;
        public Pacer(int cap) { rate = cap; burst = 120000000L; }
        public long reserve(long nowNs, int bytes) {
            next = Math.max(next, nowNs - burst) + (bytes * 8000000000L + rate - 1) / rate;
            return Math.max(0L, next - nowNs);
        }
    }
}
