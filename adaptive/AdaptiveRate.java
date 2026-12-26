package com.genymobile.scrcpy.video;

import android.media.MediaCodec;
import android.net.wifi.WifiInfo;
import android.net.wifi.WifiManager;
import android.os.Bundle;
import android.os.SystemClock;
import com.genymobile.scrcpy.FakeContext;
import com.genymobile.scrcpy.util.Ln;
import java.util.concurrent.locks.LockSupport;
import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

final class AdaptiveRate implements AutoCloseable {
    private final RatePolicy policy;
    private final RatePolicy.Pacer pacer;
    private long start = SystemClock.elapsedRealtime();
    private long written, blocked, peak, paced, lastPictureNs;
    private int applied;
    private final int maxBitrate;
    private volatile int rssi, tx;
    private volatile boolean done;
    private boolean fixed;
    private final Thread radio;

    AdaptiveRate(int cap,int maxBitrate) {
        this.maxBitrate=maxBitrate;
        policy = new RatePolicy(cap);
        pacer = new RatePolicy.Pacer(cap);
        applied = Math.min(policy.target(),maxBitrate);
        radio = new Thread(this::sample, "cast-wifi");
        radio.setDaemon(true);
        if(!EncoderChoice.wired)radio.start();
    }

    private void sample() {
        try {
            WifiManager wm = (WifiManager) FakeContext.get().getSystemService("wifi");
            if (wm == null) throw new IllegalStateException();
            while (!done) {
                WifiInfo info = wm.getConnectionInfo();
                if (info != null && info.getRssi() < 0 && info.getRssi() > -126) {
                    rssi = info.getRssi();
                    tx = info.getTxLinkSpeedMbps();
                } else {
                    rssi = tx = 0;
                }
                Thread.sleep(1800);
            }
        } catch (InterruptedException ignored) {
            // The encoder session finished.
        } catch (RuntimeException | LinkageError unavailable) {
            rssi = tx = 0;
            pollRadio();
        }
    }

    // Some ROMs reject WifiManager in the shell context. Only retain radio measurements.
    private volatile Process probe;
    private static final Pattern DBM = Pattern.compile("(?i)\\bRSSI[:= ]+(-?\\d+)");
    private static final Pattern TX = Pattern.compile("(?i)\\bTx Link speed[:= ]+(\\d+)");

    private void pollRadio() {
        int misses = 0;
        while (!done) {
            int level = 0, speed = 0;
            try {
                Process p = new ProcessBuilder("/system/bin/cmd", "wifi", "status").redirectErrorStream(true).start();
                probe = p;
                if (done) return;
                try (BufferedReader in = new BufferedReader(new InputStreamReader(p.getInputStream()))) {
                    String line;
                    while ((line = in.readLine()) != null && !done) {
                        Matcher signal = DBM.matcher(line), link = TX.matcher(line);
                        if (signal.find()) {
                            level = Integer.parseInt(signal.group(1));
                            if (link.find()) speed = Integer.parseInt(link.group(1));
                            break;
                        }
                    }
                }
            } catch (Exception ignored) {
                // Independent write feedback still works when radio information is unavailable.
            } finally {
                if (probe != null) probe.destroy();
                probe = null;
            }
            rssi = level < 0 && level > -126 ? level : 0;
            tx = rssi == 0 ? 0 : speed;
            misses = rssi == 0 ? misses + 1 : 0;
            try { Thread.sleep(misses < 3 ? 3000 : 20000); }
            catch (InterruptedException stop) { return; }
        }
    }

    private void apply(MediaCodec codec,int desired){
        if (!fixed && desired != applied) {
            Bundle update=new Bundle();
            update.putInt(MediaCodec.PARAMETER_KEY_VIDEO_BITRATE,desired);
            try{codec.setParameters(update);applied=desired;}
            catch(RuntimeException unsupported){
                fixed=true;Ln.w("Runtime bitrate update rejected, keeping payload pacing.");
            }
        }
    }
    void before(MediaCodec codec,int bytes,long pts) {
        long now = System.nanoTime();
        // Many small frames can block a multiplexed ADB connection just
        // as effectively as one large IDR. Include rotation startup.
        if(bytes>=32768||now-lastPictureNs<36000000L||lastPictureNs==0)
            com.genymobile.scrcpy.audio.LanAudio.protect();
        lastPictureNs=now;
        long delay = pacer.live(now,bytes);
        if(pts>0){
            if(policy.noteDelay(now/1000-pts+delay/1000,ClockBridge.pressure,now))
                apply(codec,Math.min(maxBitrate,policy.target()));
            ClockBridge.pressure=0;
        }
        if (delay <= 0) return;
        long end = now + delay;
        while (delay > 0 && !Thread.currentThread().isInterrupted()) {
            LockSupport.parkNanos(delay);
            delay = end - System.nanoTime();
        }
        paced += System.nanoTime() - now;
    }

    void after(MediaCodec codec, int bytes, long writeNs) {
        if(writeNs>=4000000)com.genymobile.scrcpy.audio.LanAudio.protect();
        written += bytes;
        blocked += writeNs;
        peak = Math.max(peak, writeNs);
        long now = SystemClock.elapsedRealtime();
        long elapsed = now - start;
        if (elapsed < 1000) return;
        long actual = written * 8000 / elapsed;
        int dbm = rssi, speed = tx;
        com.genymobile.scrcpy.audio.LanAudio.radio(dbm,speed,actual,policy.cap,
                blocked/1000000,peak/1000000,paced/1000000);
        int desired = Math.min(maxBitrate,policy.update(dbm, speed, blocked / 1000000, peak / 1000000, paced / 1000000, actual));
        apply(codec,desired);
        Ln.i("MC_RATE " + applied / 100000 + " " + actual / 100000 + " " + dbm + " " + speed + " " + (fixed ? 1 : 0));
        start = now;
        written = blocked = peak = paced = 0;
    }

    public void close() { done = true; radio.interrupt(); Process p = probe; if (p != null) p.destroy(); }
}

