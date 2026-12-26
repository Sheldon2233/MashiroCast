package com.genymobile.scrcpy.audio;

import java.io.DataInputStream;
import java.io.IOException;
import java.io.OutputStream;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.TrustManager;
import javax.net.ssl.X509TrustManager;

/** Optional, deadline-limited copies for wireless ADB. The original socket
 * always carries every sample. The SSL worker never blocks the recorder. */
public final class LanAudio {
    private static final ByteBuffer[] ring=new ByteBuffer[4];
    private static volatile int head,tail;
    private static volatile boolean running,ready,weak;
    private static volatile long protectUntil,rotationUntil;
    private static final ByteBuffer prior=ByteBuffer.allocate(4116);
    private static long previous,lastCopy,lastOffer,reliefUntil;
    private static volatile Socket transport;
    private static Thread worker;
    private static final java.util.concurrent.CountDownLatch prepared=
            new java.util.concurrent.CountDownLatch(1);
    private LanAudio(){}

    private static X509TrustManager pinned(final byte[] fingerprint){
        return new X509TrustManager(){
            public X509Certificate[] getAcceptedIssuers(){return new X509Certificate[0];}
            public void checkClientTrusted(X509Certificate[] c,String auth)throws CertificateException{
                throw new CertificateException();
            }
            public void checkServerTrusted(X509Certificate[] c,String auth)throws CertificateException{
                if(c==null||c.length==0)throw new CertificateException();
                try{
                    c[0].checkValidity();
                    if(!MessageDigest.isEqual(fingerprint,MessageDigest.getInstance("SHA-256").digest(c[0].getEncoded())))
                        throw new CertificateException("Receiver certificate changed");
                }catch(java.security.NoSuchAlgorithmException ex){throw new CertificateException(ex);}
            }
        };
    }
    private static String line(DataInputStream in)throws IOException{
        StringBuilder s=new StringBuilder();
        for(int i=0;i<256;i++){
            int b=in.readUnsignedByte();
            if(b=='\n')return s.toString();
            if(b!='\r')s.append((char)b);
        }
        throw new IOException("Invalid receiver greeting");
    }
    public static void start(DataInputStream cue)throws IOException{
        byte[] offer=new byte[cue.readUnsignedByte()];
        cue.readFully(offer);
        for(int i=0;i<ring.length;i++)ring[i]=ByteBuffer.allocate(4116);
        running=true;
        worker=new Thread(()->connect(offer),"pcm-backup");
        worker.setDaemon(true);
        worker.start();
        // Cold TLS provider initialization can suspend Java threads.
        // Do it while the encoder is opening, before AudioRecord starts.
        // An unavailable optional receiver never stalls a live PCM read.
        try{prepared.await(600,java.util.concurrent.TimeUnit.MILLISECONDS);}
        catch(InterruptedException end){Thread.currentThread().interrupt();}
    }

    private static void connect(byte[] offer){
        try{
            android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_DEFAULT);
            String[] f=new String(offer,StandardCharsets.US_ASCII).split(",");
            if(f.length!=4||!f[0].matches("[0-9.]{7,15}")||!f[2].matches("[0-9A-F]{64}")||
               !f[3].matches("[a-zA-Z0-9+/]{43}="))return;
            InetAddress address=InetAddress.getByName(f[0]);
            if(!address.isSiteLocalAddress()&&!address.isLoopbackAddress())return;
            byte[] pin=new byte[32];
            for(int i=0;i<32;i++)pin[i]=(byte)Integer.parseInt(f[2].substring(i*2,i*2+2),16);
            int port=Integer.parseInt(f[1]);
            SSLContext ctx=SSLContext.getInstance("TLS");
            ctx.init(null,new TrustManager[]{pinned(pin)},null);
            Socket raw=new Socket();
            transport=raw;
            if(!running)return;
            raw.setTcpNoDelay(true);
            raw.setSendBufferSize(16384);
            raw.connect(new InetSocketAddress(address,port),450);
            SSLSocket socket=(SSLSocket)ctx.getSocketFactory().createSocket(raw,f[0],port,true);
            socket.setSoTimeout(900);
            socket.setEnabledProtocols(new String[]{"TLSv1.2"});
            socket.startHandshake();
            DataInputStream in=new DataInputStream(socket.getInputStream());
            if(!line(in).startsWith("MC1\t"))throw new IOException();
            OutputStream out=socket.getOutputStream();
            out.write(("ADBAUDIO1\t"+f[3]+"\n").getBytes(StandardCharsets.US_ASCII));
            out.flush();
            if(!"PCM".equals(line(in)))throw new IOException();
            protectUntil=System.nanoTime()+2500000000L;
            ready=true;
            prepared.countDown();
            while(running){
                int t=tail;
                if(t==head){
                    java.util.concurrent.locks.LockSupport.park();
                    continue;
                }
                ByteBuffer b=ring[t&3];
                // Drop an expired *copy* only. Its original was always sent.
                if(System.nanoTime()/1000-b.getLong(0)<85000)
                    out.write(b.array(),0,b.position());
                tail=t+1;
            }
        }catch(Exception unavailable){
            // The unmodified ADB channel requires no renegotiation.
        }finally{
            prepared.countDown();
            ready=false;
            close();
        }
    }
    public static void radio(int rssi,int rate,long video,int cap,long blocked,long peak,long paced){
        // The advertised PHY rate can be stale. Use actual write pressure,
        // remaining bandwidth and signal together. A busy link gets no
        // continuous redundancy even on the 100 Mbps preset.
        boolean slow=rate>0&&rate<50;
        weak=rssi< -70||video+3600000L>=cap||blocked>=100||peak>=40||paced>25||
                (slow&&(rssi==0||rssi< -60||blocked>=45||peak>=18));
    }
    public static void protect(){
        if(ready)protectUntil=System.nanoTime()+300000000L;
    }
    public static void rotate(){
        long now=System.nanoTime();
        if(ready&&now>rotationUntil+1000000000L)rotationUntil=now+500000000L;
    }
    private static void copy(ByteBuffer packet,long pts,long before,ByteBuffer data){
        int pos=data.position();
        packet.clear();
        packet.putLong(pts).putLong(before).putInt(data.remaining()).put(data);
        data.position(pos);
    }
    public static void offer(long pts,ByteBuffer data){
        long before=previous;
        previous=pts;
        if(!ready)return;
        long now=System.nanoTime();
        // A sparse real packet keeps a quiet connection alive. At high
        // video load, copy bursts only when the radio has headroom.
        if(data.remaining()>4096)return;
        // A late phone cannot recover time by encrypting more copies.
        // Back off on the next bursts, while retaining the brief rotation aid.
        if(lastOffer!=0 && now-lastOffer>45000000L && now/1000-pts>42000)
            reliefUntil=now+2500000000L;
        lastOffer=now;
        boolean urgent=now<=rotationUntil;
        boolean quiet=weak||now<reliefUntil||(now>protectUntil&&now/1000-pts<31000);
        if(!urgent&&quiet&&now-lastCopy<3000000000L){
            // Keep a single recent predecessor locally. If a display reset
            // interrupts ADB right here, send this packet before its successor.
            copy(prior,pts,before,data);
            return;
        }
        int w=head;
        if(urgent && prior.position()>0 && prior.getLong(0)==before &&
           now/1000-before<65000 && w-tail<ring.length-1){
            ByteBuffer rescue=ring[w++&3];
            rescue.clear();
            rescue.put(prior.array(),0,prior.position());
        }
        prior.clear();
        if(w-tail>=ring.length)return;
        copy(ring[w&3],pts,before,data);
        lastCopy=now;
        head=w+1;
        java.util.concurrent.locks.LockSupport.unpark(worker);
    }
    public static void close(){
        running=ready=false;
        java.util.concurrent.locks.LockSupport.unpark(worker);
        Socket raw=transport;
        if(raw!=null)try{raw.close();}catch(IOException ignored){}
    }
}
