package com.genymobile.scrcpy.video;

import android.net.LocalServerSocket;
import android.net.LocalSocket;
import android.os.Environment;
import android.system.Os;

import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;

// Lives only inside the control-enabled scrcpy shell process. One request
// per ADB stream. No TCP listener, paths in shell commands or APK installs.
public final class FilesBridge {
    private static final String[] PUBLIC = {"DCIM","Pictures","Download","Movies","Music",
            "Documents","Recordings","Audiobooks","Podcasts","Bluetooth","Ringtones"};
    private static final int PAGE=200;
    private static final long LIMIT=128L<<30;
    private static final String INBOX="Download/MashiroCast";
    private final File root=Environment.getExternalStorageDirectory().getCanonicalFile();

    private static volatile boolean closing;
    private static volatile LocalSocket current;
    private static volatile File staging;
    private FilesBridge() throws IOException {}
    static boolean available(){return !closing && ScreenGuard.unlocked();}
    public static void stop(){
        closing=true;
        SelectionTransfer.stop();
        LocalSocket socket=current;
        if(socket!=null){
            try{socket.shutdownInput();}catch(IOException ignored){}
            try{socket.shutdownOutput();}catch(IOException ignored){}
        }
        // The shell process may exit before the daemon receives EOF on lock.
        // Unlink only this session's unpublished file, never a final name.
        File file=staging;
        if(file!=null)file.delete();
    }
    static void start(String id) {
        if(!id.matches("[0-9a-f]{32}"))return;
        Thread worker=new Thread(()->{
            android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_BACKGROUND);
            try(LocalServerSocket server=new LocalServerSocket("mcf_"+id)){
                FilesBridge bridge=new FilesBridge();
                while(!closing){
                    try(LocalSocket socket=server.accept()){
                        current=socket;
                        if(closing)break;
                        int uid=socket.getPeerCredentials().getUid();
                        if((uid==2000 || uid==0) && ScreenGuard.unlocked()){
                            socket.setSoTimeout(20000);
                            bridge.serve(socket);
                        }
                    }catch(IOException | RuntimeException ignored){ /* peer cancelled */ }
                    finally{current=null;}
                }
            }catch(IOException | RuntimeException ignored){ /* file service is optional */ }
        },"mc-files");
        worker.setDaemon(true);
        worker.start();
    }

    // Lengths are big endian. Strings are plain UTF-8, including supplementary characters.
    private static String read(DataInputStream in,int limit)throws IOException{
        int bytes=in.readInt();
        if(bytes<0||bytes>limit)throw new IOException();
        byte[] b=new byte[bytes];
        in.readFully(b);
        String value=new String(b,StandardCharsets.UTF_8);
        if(!Arrays.equals(b,value.getBytes(StandardCharsets.UTF_8)))throw new IOException();
        return value;
    }
    private static void write(DataOutputStream out,String s)throws IOException{
        byte[] bytes=s.getBytes(StandardCharsets.UTF_8);
        out.writeInt(bytes.length);
        out.write(bytes);
    }
    private static boolean valid(String s){
        return !s.isEmpty() && s.charAt(0)!='.' && s.indexOf('/')<0 && s.indexOf('\\')<0
                && !s.chars().anyMatch(c->c<32 || c==127);
    }
    private File resolve(String relative)throws IOException{
        if(relative.isEmpty())return root;
        String[] parts=relative.split("/",-1);
        if(!Arrays.asList(PUBLIC).contains(parts[0]))throw new IOException();
        File file=root;
        for(String part:parts){
            if(!valid(part))throw new IOException();
            file=new File(file,part);
        }
        if(!file.equals(file.getCanonicalFile()))throw new IOException();
        return file;
    }
    private void serve(LocalSocket client)throws IOException{
        DataInputStream in=new DataInputStream(client.getInputStream());
        DataOutputStream out=new DataOutputStream(new BufferedOutputStream(client.getOutputStream(),32768));
        int op=in.readUnsignedByte();
        String path=read(in,op==4?131072:4096);
        try{
            if(op==1)list(out,resolve(path),in.readInt());
            else if(op==2)send(out,resolve(path),in.readBoolean());
            else if(op==3||op==5)receive(in,out,path,in.readLong(),op==5);
            else if(op==4 && !path.isEmpty() && path.indexOf(0)<0){
                int state=DropInput.text(path);
                out.writeByte(0);
                out.writeByte(state);
            }
            else throw new IOException();
        }catch(IOException | RuntimeException ex){
            // Once a payload begins, EOF is the only safe failure marker.
            if(out.size()!=0)throw ex;
            out.writeByte(1);
        }
        out.flush();
    }
    private void list(DataOutputStream out,File directory,int offset)throws IOException{
        if(offset<0||!directory.isDirectory())throw new IOException();
        String[] names=directory.equals(root)?PUBLIC:directory.list();
        if(names==null)throw new IOException();
        // Avoid a stat for every photo when opening large camera rolls.
        if(names!=PUBLIC)Arrays.sort(names,java.util.Collections.reverseOrder());
        out.writeByte(0);
        int n=0,i=offset;
        while(i<names.length && n<PAGE){
            String name=names[i++];
            if(!valid(name))continue;
            File f=new File(directory,name);
            boolean folder=f.isDirectory();
            if((!folder && !f.isFile())||!f.equals(f.getCanonicalFile()))continue;
            out.writeByte(folder?1:2);
            write(out,name);
            out.writeLong(folder?0:f.length());
            out.writeLong(f.lastModified());
            n++;
        }
        out.writeByte(0);
        out.writeInt(i<names.length?i:-1);
    }
    private static void copy(InputStream src,OutputStream dst,long size,int bytesPerSecond)throws IOException{
        byte[] buf=new byte[32768];
        long check=System.nanoTime(),due=check;
        while(size>0){
            if(closing)throw new IOException();
            if(System.nanoTime()>=check){
                if(!ScreenGuard.unlocked())throw new IOException();
                check=System.nanoTime()+250000000L;
            }
            int count=src.read(buf,0,(int)Math.min(size,buf.length));
            if(count<1)throw new EOFException();
            dst.write(buf,0,count);
            size-=count;
            // Pace at the sender. Sleeping in Explorer's IStream.Read would
            // let adbd accumulate a burst ahead of the audio and video.
            if(bytesPerSecond>0 && size>0){
                long now=System.nanoTime();
                due=Math.max(due,now-10000000L)+count*1000000000L/bytesPerSecond;
                if(due>now)java.util.concurrent.locks.LockSupport.parkNanos(due-now);
            }
        }
    }
    private void send(DataOutputStream out,File file,boolean wired)throws IOException{
        if(!file.isFile())throw new IOException();
        try(FileInputStream stream=new FileInputStream(file)){
            long size=stream.getChannel().size(),modified=file.lastModified();
            if(size<0||size>LIMIT)throw new IOException();
            out.writeByte(0);
            out.writeLong(size);
            copy(stream,out,size,(wired?32:5)*1024*1024);
            if(stream.getChannel().size()!=size||file.lastModified()!=modified)throw new IOException();
            out.writeByte(0);
        }
    }
    private void receive(DataInputStream in,DataOutputStream out,String name,long size,boolean paste)throws IOException{
        if(!valid(name)||size<0||size>LIMIT||name.getBytes(StandardCharsets.UTF_8).length>255)
            throw new IOException();
        File dir=resolve(INBOX);
        if(!dir.isDirectory() && !dir.mkdirs())throw new IOException();
        if(!dir.equals(resolve(INBOX)) || dir.getUsableSpace()<size+(8L<<20))throw new IOException();
        DropInput target=paste?DropInput.image(name):null;
        File temp=File.createTempFile(".mc-", ".part",dir);
        try{
            staging=temp;
            if(closing)throw new IOException();
            try(FileOutputStream stream=new FileOutputStream(temp)){
                out.writeByte(0);
                out.flush();
                copy(in,stream,size,0);
                // A disconnected sender never publishes an incomplete file.
                if(in.read()!=0 || closing || !ScreenGuard.unlocked())throw new IOException();
            }
            int dot=name.lastIndexOf('.');
            String base=dot>0?name.substring(0,dot):name,ext=name.substring(base.length());
            for(int i=0;i<10000;i++){
                String chosen=i==0?name:base+" ("+i+")"+ext;
                File file=new File(dir,chosen);
                if(!file.createNewFile())continue;
                try{Os.rename(temp.getAbsolutePath(),file.getAbsolutePath());}
                catch(android.system.ErrnoException e){file.delete();throw new IOException(e);}
                out.writeByte(0);
                write(out,chosen);
                if(!paste)out.flush();
                int state=DropInput.scan(file,target);
                if(paste)out.writeByte(state);
                out.flush();
                return;
            }
            throw new IOException();
        }finally{staging=null;temp.delete();}
    }
}
