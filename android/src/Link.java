package cn.mashiro.cast;
import java.io.*;
import java.net.*;
import java.security.*;
import java.security.cert.X509Certificate;
import java.security.cert.CertificateException;
import java.util.*;
import javax.net.ssl.*;
import android.content.SharedPreferences;
import android.content.Context;
import com.genymobile.scrcpy.video.ScreenProbe;
import android.util.Base64;
import static java.nio.charset.StandardCharsets.UTF_8;

final class Link {
    static final int PORT=42751;
    static final int[] PORTS={PORT,PORT+2,PORT+3,PORT+4};
    static boolean allowedPort(int port){for(int p:PORTS)if(p==port)return true;return false;}
    // Waking the display (a notification or the always-on display) is not an unlock.
    enum End {
        NORMAL(""), LOCKED(":lock"), UNAVAILABLE(":check");
        final String suffix;
        End(String suffix){this.suffix=suffix;}
    }
    // null means the session may proceed. Missing services and exceptions
    // are not a lock event, and cannot acknowledge a wake challenge.
    static End screenBlock(Context context){
        String state=ScreenProbe.keyguard(context);
        if(ScreenProbe.OPEN.equals(state))return null;
        return ScreenProbe.LOCKED.equals(state)?End.LOCKED:End.UNAVAILABLE;
    }
    static boolean unlocked(Context context){return screenBlock(context)==null;}
    static boolean waiting(String[] v){
        return v.length>=8&&"OK".equals(v[0])&&"RETRY".equals(v[2])&&v[7].startsWith("WAKE5-");
    }
    // A delayed stop is safe to resend only for the original computer and projection.
    static synchronized void end(SharedPreferences prefs,String pin,String nonce,End reason){
        if(pin!=null&&nonce!=null&&!nonce.isEmpty())
            prefs.edit().putString("end."+pin,nonce+reason.suffix).apply();
    }
    static void reportEnd(SharedPreferences prefs,String pin,String ip,String device,String nonce,End reason){
        if(pin==null||ip==null||nonce==null||nonce.isEmpty())return;
        end(prefs,pin,nonce,reason);
        new Thread(()->{
            if(!pin.equals(prefs.getString("pin","")))return;
            try(Session control=new Session(new Peer(ip,"",pin),device,prefs)){
                control.flushEnd(prefs,pin);
            }catch(Exception ignored){} // Delivered on next poll if the network is down.
        },"CastEnd").start();
    }
    static synchronized void acknowledge(SharedPreferences prefs,String key,String value){
        if(value.equals(prefs.getString(key,"")))prefs.edit().remove(key).apply();
    }
    static boolean usbPresent(){
        try(Socket probe=new Socket()){
            probe.connect(new InetSocketAddress("127.0.0.1",PORT+1),160);return true;
        }catch(IOException e){return false;}
    }
    static String hex(byte[] a){
        StringBuilder out=new StringBuilder();
        for(byte b:a)out.append(String.format(Locale.ROOT,"%02X",b&255));
        return out.toString();
    }
    static String hash(byte[] b)throws GeneralSecurityException{return hex(MessageDigest.getInstance("SHA-256").digest(b));}
    static boolean local(String ip){
        try{return ip.matches("[0-9]{1,3}(\\.[0-9]{1,3}){3}")&&InetAddress.getByName(ip).isSiteLocalAddress();}
        catch(Exception e){return false;}
    }
    static class Peer {
        final String ip,name;String pin;int port;
        boolean cable(){return "127.0.0.1".equals(ip);}
        Peer(String ip,String name,String pin){this.ip=ip;this.name=name;this.pin=pin;}
    }
    static Peer discover(String manual,String preferred)throws Exception{
        List<Peer> found=scan(manual,preferred);
        return found.isEmpty()?null:found.get(0);
    }
    static List<Peer> scan(String manual,String preferred)throws Exception{
        Map<String,Peer> found=new LinkedHashMap<>();
        try(DatagramSocket s=new DatagramSocket()){
            s.setBroadcast(true);
            Set<InetAddress> hosts=new HashSet<>();
            if(local(manual))hosts.add(InetAddress.getByName(manual));
            else{
                hosts.add(InetAddress.getByName("255.255.255.255"));
                for(NetworkInterface n:Collections.list(NetworkInterface.getNetworkInterfaces()))
                    if(n.isUp())for(InterfaceAddress a:n.getInterfaceAddresses())
                        if(a.getBroadcast()!=null&&a.getAddress().isSiteLocalAddress())hosts.add(a.getBroadcast());
            }
            byte[] q="MASHIRO/1".getBytes(UTF_8);
            for(InetAddress host:hosts)for(int port:PORTS)try{s.send(new DatagramPacket(q,q.length,host,port));}catch(IOException ignored){}
            long end=android.os.SystemClock.elapsedRealtime()+1200;

            while(android.os.SystemClock.elapsedRealtime()<end){
                DatagramPacket p=new DatagramPacket(new byte[512],512);
                s.setSoTimeout(300);
                try{s.receive(p);}catch(SocketTimeoutException e){continue;}
                if(!p.getAddress().isSiteLocalAddress()||!allowedPort(p.getPort()))continue;
                String[] v=new String(p.getData(),0,p.getLength(),UTF_8).split("\t");
                if(v.length!=3||!v[0].equals("MC1")||!v[2].matches("[A-F0-9]{64}"))continue;
                Peer peer=new Peer(p.getAddress().getHostAddress(),v[1],v[2]);peer.port=p.getPort();
                if(preferred!=null){
                    if(preferred.isEmpty()||preferred.equals(peer.pin))return Collections.singletonList(peer);
                }else if(found.size()<64&&!peer.name.isEmpty()&&peer.name.length()<=80&&!peer.name.matches(".*\\p{C}.*"))
                    found.put(peer.pin,peer);
            }
            return new ArrayList<>(found.values());
        }
    }
    // Only a certificate matching the selected SHA-256 pin can receive that peer's credential.
    static class Session implements Closeable{
        final SSLSocket socket;
        final BufferedReader in;
        final BufferedWriter out;
        final String prefix,code,computer;
        Session(Peer peer,String device,SharedPreferences prefs)throws Exception{
            SSLContext ctx=SSLContext.getInstance("TLS");
            ctx.init(null,new TrustManager[]{new X509TrustManager(){
                public X509Certificate[] getAcceptedIssuers(){return new X509Certificate[0];}
                public void checkClientTrusted(X509Certificate[] chain,String a)throws CertificateException{throw new CertificateException();}
                public void checkServerTrusted(X509Certificate[] chain,String a)throws CertificateException{
                    try{
                        if(chain.length==0)throw new CertificateException();
                        String fingerprint=hash(chain[0].getEncoded());
                        if(peer.cable()&&peer.pin.isEmpty())peer.pin=fingerprint;
                        if(!peer.pin.equals(fingerprint))throw new CertificateException();
                        chain[0].checkValidity();
                    }catch(GeneralSecurityException e){throw new CertificateException(e);}
                }
            }},new SecureRandom());
            socket=(SSLSocket)ctx.getSocketFactory().createSocket();
            try{
                socket.setEnabledProtocols(new String[]{"TLSv1.2"});
                socket.setTcpNoDelay(true);socket.setSoTimeout(4500);
                int port=peer.port!=0?peer.port:prefs.getInt("port."+peer.pin,PORT);
                if(!allowedPort(port))port=PORT;
                socket.connect(new InetSocketAddress(peer.ip,peer.cable()?PORT+1:port),peer.cable()?600:1800);
                socket.startHandshake();
                if(!peer.cable()&&port!=prefs.getInt("port."+peer.pin,PORT))prefs.edit().putInt("port."+peer.pin,port).apply();
                in=new BufferedReader(new InputStreamReader(socket.getInputStream(),UTF_8));
                out=new BufferedWriter(new OutputStreamWriter(socket.getOutputStream(),UTF_8));
                String hello=read();
                if(!hello.startsWith("MC1\t"))throw new IOException();
                computer=hello.substring(4);
                String key="key."+peer.pin;
                String token=prefs.getString(key,null);
                if(token==null){
                    byte[] random=new byte[32];new SecureRandom().nextBytes(random);token=hex(random);
                    prefs.edit().putString(key,token).commit();
                }
                prefix=token+"\t"+Base64.encodeToString(device.getBytes(UTF_8),Base64.NO_WRAP)+"\t";
                code=hash((peer.pin+token).getBytes(UTF_8)).substring(0,8);
            }catch(Exception e){socket.close();throw e;}
        }
        String read()throws IOException{
            StringBuilder b=new StringBuilder();
            while(b.length()<1024){
                int c=in.read();if(c<0)throw new EOFException();
                if(c=='\n')return b.toString();if(c!='\r')b.append((char)c);
            }
            throw new IOException();
        }
        String[] request(String cmd,String value)throws IOException{
            out.write(prefix+cmd+"\t"+value+"\n");out.flush();
            return read().split("\t",-1);
        }
        void flushEnd(SharedPreferences prefs,String pin)throws IOException{
            String key="end."+pin;
            String value=prefs.getString(key,"");
            if(!value.isEmpty()){
                request("END5",value);
                // Older receivers recognize only the bare nonce and :lock.
                if(value.endsWith(End.UNAVAILABLE.suffix))
                    request("END5",value.substring(0,value.length()-End.UNAVAILABLE.suffix.length()));
                acknowledge(prefs,key,value);
            }
        }
        void resume(Context context,String[] reply)throws IOException{
            if(waiting(reply)&&unlocked(context))request("RESUME5",reply[7].substring(6));
        }
        public void close()throws IOException{socket.close();}
    }
}
