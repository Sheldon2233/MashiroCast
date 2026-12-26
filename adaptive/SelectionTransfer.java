package com.genymobile.scrcpy.video;

import android.app.UiAutomation;
import android.content.ClipData;
import android.content.ClipDescription;
import android.content.ClipboardManager;
import com.genymobile.scrcpy.wrappers.SelectionImage;
import android.net.Uri;
import android.os.Looper;
import android.os.Handler;
import android.os.Bundle;
import android.text.InputType;
import android.accessibilityservice.AccessibilityServiceInfo;
import android.os.SystemClock;
import android.view.Display;
import android.view.KeyEvent;
import android.view.accessibility.AccessibilityNodeInfo;
import com.genymobile.scrcpy.FakeContext;
import com.genymobile.scrcpy.device.Device;
import java.io.DataOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;

// Explicit Ctrl+C and committed desktop text only. No clipboard listener,
// node traversal, selection cache, screen dump or permanent accessibility service.
public final class SelectionTransfer {
    private static final int EMPTY=0,TEXT=1,IMAGE=2,END=3,PROTECTED=4;
    private static final int BLOCKED=-2;
    private static final int LIMIT=32<<20,MAX_TEXT=131072;
    private static boolean automationUnavailable;
    static final int UNAVAILABLE=-1;
    private static UiAutomation session;
    private static Method disconnect;
    private static Handler expiry;
    private static final Runnable RELEASE=SelectionTransfer::expire;
    private static long lastUse;
    private static final int IDLE=5000;
    static synchronized void stop(){
        if(expiry!=null)expiry.removeCallbacks(RELEASE);
        UiAutomation ui=session;
        session=null;
        if(ui!=null){
            try{disconnect.invoke(ui);}
            catch(ReflectiveOperationException|RuntimeException ignored){automationUnavailable=true;}
        }
    }
    private static synchronized void expire(){
        long remaining=lastUse+IDLE-SystemClock.uptimeMillis();
        if(session!=null && remaining>0)expiry.postDelayed(RELEASE,remaining);
        else stop();
    }
    private final int request;
    private final long start=SystemClock.elapsedRealtime();
    private int result;
    private byte[] text;
    private Uri image;
    private boolean tryShortcut;
    private SelectionTransfer(int id){request=id;}

    private boolean current(long maxAge){
        return SystemClock.elapsedRealtime()-start<maxAge && FilesBridge.available();
    }
    private void accept(CharSequence value){
        if(value==null || value.length()==0 || value.length()>MAX_TEXT)return;
        String str=value.toString();
        if(str.indexOf(0)>=0)return;
        byte[] data=str.getBytes(StandardCharsets.UTF_8);
        if(data.length<=MAX_TEXT){
            text=data;
            result=TEXT;
        }
    }
    // Only query the focused node in response to an explicit edit gesture.
    // Do not suppress other services or register as an accessibility tool.
    private static void ensureSession()throws ReflectiveOperationException{
        if(session==null){
            Class<?> api=UiAutomation.class;
            Class<?> connection=Class.forName("android.app.IUiAutomationConnection");
            Object local=Class.forName("android.app.UiAutomationConnection").getConstructor().newInstance();
            Method connect=api.getMethod("connectWithTimeout",int.class,long.class);
            disconnect=api.getMethod("disconnect");
            session=(UiAutomation)api.getConstructor(Looper.class,connection).newInstance(Looper.getMainLooper(),local);
            final int NOT_ACCESSIBILITY_TOOL=4;
            connect.invoke(session,UiAutomation.FLAG_DONT_SUPPRESS_ACCESSIBILITY_SERVICES|NOT_ACCESSIBILITY_TOOL,350L);
            AccessibilityServiceInfo info=session.getServiceInfo();
            info.eventTypes=0;
            session.setServiceInfo(info);
            expiry=new Handler(Looper.getMainLooper());
        }
        lastUse=SystemClock.uptimeMillis();
        expiry.removeCallbacks(RELEASE);
        expiry.postDelayed(RELEASE,IDLE);
    }
    private interface Edit { int perform(AccessibilityNodeInfo node); }
    private static synchronized int focused(Edit edit){
        if(!FilesBridge.available())return BLOCKED;
        if(automationUnavailable)return UNAVAILABLE;
        long start=SystemClock.elapsedRealtime();
        try{
            if(session==null){
                try{ensureSession();}
                catch(ReflectiveOperationException|RuntimeException|LinkageError unavailable){
                    automationUnavailable=true;
                    stop();
                    return UNAVAILABLE;
                }
            }else{
                lastUse=SystemClock.uptimeMillis();
            }
            AccessibilityNodeInfo node=null;
            for(int i=0;i<4 && SystemClock.elapsedRealtime()-start<480;i++){
                if(i!=0)SystemClock.sleep(i*14);
                session.clearCache();
                node=session.findFocus(AccessibilityNodeInfo.FOCUS_INPUT);
                if(node!=null)break;
            }
            // One full display/keyguard check on entry. Replies check again
            // immediately before publishing. Mutations also check immediately
            // before the editor action. Avoid duplicate system IPC between.
            if(SystemClock.elapsedRealtime()-start>550)return BLOCKED;
            if(node==null)return UNAVAILABLE;
            if(!node.isVisibleToUser() || !node.isEnabled() || node.isPassword() ||
                    node.isAccessibilityDataSensitive() || DropInput.secret(node.getInputType()))return BLOCKED;
            // An exception after issuing an action is ambiguous. Do not
            // repeat it via a second route; that could paste twice.
            try{return edit.perform(node);}
            catch(RuntimeException|LinkageError failed){return BLOCKED;}
        }catch(RuntimeException|LinkageError unavailable){
            stop();
            return UNAVAILABLE;
        }finally{
            if(session!=null)try{session.clearCache();}catch(RuntimeException ignored){stop();}
        }
    }
    private boolean fromSelection(){
        int status=focused(node->{
            // Custom viewers may handle keyboard shortcuts only. Never
            // synthesize a letter when the focused view is an editor.
            tryShortcut=!node.isEditable() && node.getInputType()==InputType.TYPE_NULL;
            int a=node.getTextSelectionStart(),b=node.getTextSelectionEnd();
            if(a<0 || b<0 || a==b || !node.getActionList().contains(
                    AccessibilityNodeInfo.AccessibilityAction.ACTION_COPY))return UNAVAILABLE;
            CharSequence content=node.getText();
            if(content==null || Math.max(a,b)>content.length())return UNAVAILABLE;
            accept(content.subSequence(Math.min(a,b),Math.max(a,b)));
            return result;
        });
        if(status==BLOCKED)result=PROTECTED;
        return status!=UNAVAILABLE;
    }
    private static boolean blank(AccessibilityNodeInfo node){
        int cursor=node.getTextSelectionStart();
        CharSequence content=node.getText();
        // An empty EditText can report no cursor (-1,-1) before the first
        // character. Confirm both its contents and its focus before writing.
        return node.isFocused() && node.isEditable() && !node.isPassword() && !node.isAccessibilityDataSensitive()
                && node.isEnabled() && node.isVisibleToUser() && cursor==node.getTextSelectionEnd()
                && (cursor==0 || cursor==-1) && (content==null || content.length()==0 || node.isShowingHintText())
                && (node.getInputType() & (InputType.TYPE_MASK_CLASS|InputType.TYPE_MASK_VARIATION))==InputType.TYPE_CLASS_TEXT
                && "android.widget.EditText".equals(String.valueOf(node.getClassName()));
    }
    static int insert(String value){
        int state=focused(node->{
            if(!node.isFocused() || !node.isEditable() || (node.getInputType() & InputType.TYPE_MASK_CLASS)==0)
                return UNAVAILABLE;
            // Never rebuild existing text, rich spans or undo history.
            if(blank(node) && node.getActionList().contains(AccessibilityNodeInfo.AccessibilityAction.ACTION_SET_TEXT)){
                if(!node.refresh() || !blank(node) || !FilesBridge.available())return DropInput.CHANGED;
                Bundle args=new Bundle();
                args.putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE,value);
                if(node.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT,args))return DropInput.PASTED;
                if(!node.refresh() || !blank(node))return DropInput.CHANGED;
            }
            return DropInput.insert(value,node);
        });
        return state==BLOCKED?DropInput.PROTECTED:state;
    }
    private static boolean sensitive(ClipDescription d){
        return d==null || (d.getExtras()!=null && d.getExtras().getBoolean(ClipDescription.EXTRA_IS_SENSITIVE,false));
    }
    // Custom views and image editors generally implement Copy themselves.
    // Never send a pre-existing clip, a sensitive clip, a URI as text, or
    // data coerced from an Intent, HTML document, file path or network URL.
    private void fromCopyKey(){
        ClipboardManager cm=FakeContext.get().getSystemService(ClipboardManager.class);
        if(cm==null || !current(900))return;
        ClipDescription before=cm.getPrimaryClipDescription();
        long previous=before==null?0:before.getTimestamp();
        long sent=System.currentTimeMillis();
        if(!Device.pressReleaseKeycode(KeyEvent.KEYCODE_COPY,Display.DEFAULT_DISPLAY,
                Device.INJECT_MODE_WAIT_FOR_FINISH))return;
        long shortcutAt=SystemClock.elapsedRealtime()+30;
        long until=shortcutAt+60;
        do{
            ClipDescription d=cm.getPrimaryClipDescription();
            if(d!=null && d.getTimestamp()>previous && d.getTimestamp()>=sent){
                if(sensitive(d) || !current(1050)){result=PROTECTED;return;}
                ClipData clip=cm.getPrimaryClip();
                if(clip==null || clip.getItemCount()!=1 || sensitive(clip.getDescription())
                        || clip.getDescription().getTimestamp()!=d.getTimestamp())return;
                ClipData.Item item=clip.getItemAt(0);
                if(item.getUri()!=null){
                    if("content".equals(item.getUri().getScheme()) && d.hasMimeType("image/*")){
                        image=item.getUri();
                        result=IMAGE;
                    }
                }else if(item.getIntent()==null && d.hasMimeType("text/*"))accept(item.getText());
                return;
            }
            if(tryShortcut && SystemClock.elapsedRealtime()>=shortcutAt && current(950)){
                tryShortcut=false;
                int mods=KeyEvent.META_CTRL_ON|KeyEvent.META_CTRL_LEFT_ON;
                int wait=Device.INJECT_MODE_WAIT_FOR_FINISH;
                if(!Device.injectKeyEvent(KeyEvent.ACTION_DOWN,KeyEvent.KEYCODE_C,0,mods,Display.DEFAULT_DISPLAY,wait))
                    return;
                Device.injectKeyEvent(KeyEvent.ACTION_UP,KeyEvent.KEYCODE_C,0,mods,Display.DEFAULT_DISPLAY,wait);
                until=SystemClock.elapsedRealtime()+50;
                continue;
            }
            SystemClock.sleep(8);
        }while(SystemClock.elapsedRealtime()<until && SystemClock.elapsedRealtime()-start<1050);
    }
    public static SelectionTransfer capture(int request){
        SelectionTransfer data=new SelectionTransfer(request);
        try{
            if(!data.fromSelection())data.fromCopyKey();
        }catch(RuntimeException|LinkageError ignored){data.result=EMPTY;}
        return data;
    }

    // Each frame fits in scrcpy's existing 256 KiB receive buffer. Send
    // original compressed image bytes in bounded chunks on the return path.
    private void frame(DataOutputStream out,int kind,byte[] data,int size)throws IOException{
        out.writeByte(3);
        out.writeInt(request);
        out.writeByte(kind);
        out.writeInt(size);
        if(size>0)out.write(data,0,size);
        out.flush();
    }
    public void write(DataOutputStream out)throws IOException{
        if(!current(1500))result=EMPTY;
        if(result!=IMAGE){
            frame(out,result,text,result==TEXT?text.length:0);
            return;
        }
        int total=0;
        boolean complete=false;
        try(SelectionImage resolver=new SelectionImage(image)){
            String mime=resolver.getType(image);
            if(mime!=null && mime.startsWith("image/")){
                InputStream in=resolver.openInputStream(image);
                try{
                    byte[] buf=new byte[32768];
                    while(in!=null && current(12000)){
                        int n;
                        try{n=in.read(buf);}catch(IOException ex){break;}
                        if(n<0){complete=total>0;break;}
                        if(n==0 || total>LIMIT-n)break;
                        frame(out,IMAGE,buf,n);
                        total+=n;
                    }
                }finally{if(in!=null)try{in.close();}catch(IOException ignored){complete=false;}}
            }
        }catch(java.io.FileNotFoundException|RuntimeException|LinkageError ignored){complete=false;}
        frame(out,complete && current(12000)?END:EMPTY,null,0);
    }
}
