package com.genymobile.scrcpy.video;

import android.content.ClipData;
import android.content.ClipDescription;
import android.content.ClipboardManager;
import android.media.MediaScannerConnection;
import android.net.Uri;
import android.os.PersistableBundle;
import android.os.SystemClock;
import android.text.InputType;
import android.view.Display;
import android.view.KeyEvent;
import android.view.accessibility.AccessibilityNodeInfo;
import android.webkit.MimeTypeMap;
import com.genymobile.scrcpy.FakeContext;
import com.genymobile.scrcpy.device.Device;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.Locale;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicReference;

// Only explicit drops, keyboard pastes and IME commits from the controlled player.
// No IME replacement, accessibility service, clipboard polling or Enter key.
public final class DropInput {
    static final int PASTED=0, NO_EDITOR=1, PROTECTED=2, UNSUPPORTED=3, CHANGED=4, FAILED=5;
    final String mime,identity;
    final int state;
    final long started=SystemClock.elapsedRealtime();

    private DropInput(String mime,String identity,int state){
        this.mime=mime;this.identity=identity;this.state=state;
    }
    private static String field(String line,String prefix){
        int start=line.indexOf(prefix);
        if(start<0)return "";
        start+=prefix.length();
        int stop=line.indexOf(' ',start);
        return line.substring(start,stop<0?line.length():stop);
    }
    static boolean secret(int input){
        int kind=input&InputType.TYPE_MASK_CLASS,variation=input&InputType.TYPE_MASK_VARIATION;
        return (kind==InputType.TYPE_CLASS_TEXT && (variation==InputType.TYPE_TEXT_VARIATION_PASSWORD
              || variation==InputType.TYPE_TEXT_VARIATION_WEB_PASSWORD
              || variation==InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD))
              || (kind==InputType.TYPE_CLASS_NUMBER && variation==InputType.TYPE_NUMBER_VARIATION_PASSWORD);
    }
    // The shell can inspect the current IME binding without taking over a
    // user's accessibility services. Stop before the history / client dumps.
    // Inspect at paste time. Unknown formats and non-editors fail closed.
    static DropInput focus(String mime){
        DropInput none=new DropInput(mime,"",NO_EDITOR);
        Process proc=null;
        try{
            if(!FilesBridge.available())return none;
            proc=new ProcessBuilder("/system/bin/dumpsys","-t","1","input_method").start();
            try(BufferedReader reader=new BufferedReader(new InputStreamReader(
                    proc.getInputStream(),StandardCharsets.UTF_8),4096)){
                String owner="",window="",client="",types="",target="",user="";
                boolean repository=false,activeUser=true;
                boolean editor=false;
                int input=0;
                for(int n=0;n<2048;n++){
                    String line=reader.readLine();
                    if(line==null)break;
                    line=line.trim();
                    if(!editor){
                        if(line.startsWith("mCurrentImeUserId="))user=field(line,"mCurrentImeUserId=");
                        if(line.equals("mUserDataRepository:"))repository=true;
                        if(repository&&line.startsWith("userId=")){
                            activeUser=user.isEmpty()||user.equals(field(line,"userId="));
                            client="";
                        }
                        if(!activeUser)continue;
                        if(line.startsWith("curClient="))client=line.substring("curClient=".length());
                        else if(line.equals("curEditorInfo:"))editor=true;
                        else if(line.startsWith("imeBindingState:"))break;
                        continue;
                    }
                    if(line.startsWith("inputType="))input=(int)Long.decode(field(line,"inputType=")).longValue();
                    else if(line.startsWith("packageName="))owner=field(line,"packageName=")+"/"
                            +field(line,"autofillId=")+"/"+field(line,"fieldId=");
                    else if(line.startsWith("contentMimeTypes="))types=line.substring("contentMimeTypes=".length());
                    else if(line.startsWith("mFocusedWindow="))window=field(line,"mFocusedWindow=");
                    else if(line.startsWith("mFocusedWindowClient=")){
                        target=line.substring("mFocusedWindowClient=".length());break;
                    }
                }
                if(!editor||client.isEmpty()||client.equals("null")||!client.equals(target)
                        ||owner.isEmpty()||owner.startsWith("/")||owner.startsWith("null/")||window.isEmpty()||window.equals("null")
                        ||(input&InputType.TYPE_MASK_CLASS)==InputType.TYPE_NULL)return none;
                if(secret(input))return new DropInput(mime,"",PROTECTED);
                if(mime!=null){
                    boolean supported=false;
                    for(String t:types.replace("[","").replace("]","").split(",")){
                        String accept=t.trim().toLowerCase(Locale.ROOT);
                        if(accept.equals("image/*")||accept.equals("*/*")||accept.equals(mime))supported=true;
                    }
                    if(!supported)return new DropInput(mime,"",UNSUPPORTED);
                }
                return new DropInput(mime,owner+"/"+window+"/"+client,PASTED);
            }
        }catch(IOException|RuntimeException ignored){return none;}
        finally{if(proc!=null)proc.destroy();}
    }
    private int paste(ClipData clip){
        return state==PASTED?paste(clip,null):state;
    }
    static int insert(String value,AccessibilityNodeInfo node){
        return paste(ClipData.newPlainText("MashiroCast",value),node);
    }
    private static int paste(ClipData clip,AccessibilityNodeInfo node){
        try{
            ClipboardManager manager=FakeContext.get().getSystemService(ClipboardManager.class);
            if(manager==null||!FilesBridge.available())return FAILED;
            PersistableBundle flags=new PersistableBundle();
            flags.putBoolean(ClipDescription.EXTRA_IS_SENSITIVE,true);
            clip.getDescription().setExtras(flags);
            manager.setPrimaryClip(clip);
            if(!FilesBridge.available())return CHANGED;
            if(node!=null){
                int a=node.getTextSelectionStart(),b=node.getTextSelectionEnd();
                if(node.performAction(AccessibilityNodeInfo.ACTION_PASTE))return PASTED;
                if(!node.refresh() || !node.isFocused() || !node.isEditable() || node.isPassword()
                        || node.isAccessibilityDataSensitive() || secret(node.getInputType())
                        || a!=node.getTextSelectionStart() || b!=node.getTextSelectionEnd()
                        || !FilesBridge.available())return CHANGED;
            }
            return Device.pressReleaseKeycode(KeyEvent.KEYCODE_PASTE,Display.DEFAULT_DISPLAY,
                    Device.INJECT_MODE_WAIT_FOR_FINISH)?PASTED:FAILED;
        }catch(RuntimeException | LinkageError ignored){return FAILED;}
    }
    // Unicode committed by the Windows IME or an explicit desktop paste.
    // This runs inline, so Backspace cannot race the clipboard operation.
    public static boolean keyboard(String selection){
        if(selection==null||selection.isEmpty()||selection.length()>131072||selection.indexOf(0)>=0)return false;
        return text(selection)==PASTED;
    }
    static int text(String selection){
        long began=SystemClock.elapsedRealtime();
        int state=SelectionTransfer.insert(selection);
        if(state!=SelectionTransfer.UNAVAILABLE)return state;
        DropInput target=focus(null);
        if(target.state!=PASTED)return target.state;
        if(SystemClock.elapsedRealtime()-began>900)return CHANGED;
        return target.paste(ClipData.newPlainText("MashiroCast",selection));
    }
    static DropInput image(String name){
        int dot=name.lastIndexOf('.');
        String mime=dot<0?null:MimeTypeMap.getSingleton().getMimeTypeFromExtension(
                name.substring(dot+1).toLowerCase(Locale.ROOT));
        return mime!=null&&mime.startsWith("image/")?focus(mime):null;
    }
    // Use MediaStore's grantable content URI. A plain EditText must never
    // receive a content:// string instead of an actual image.
    static int scan(File file,DropInput target){
        try{
            CountDownLatch scanned=new CountDownLatch(1);
            AtomicReference<Uri> result=new AtomicReference<>();
            MediaScannerConnection.scanFile(FakeContext.get(),new String[]{file.getAbsolutePath()},null,
                (path,uri)->{result.set(uri);scanned.countDown();});
            if(target==null)return UNSUPPORTED;
            if(target.state!=PASTED)return target.state;
            if(!scanned.await(1600,TimeUnit.MILLISECONDS))return FAILED;
            Uri uri=result.get();
            if(uri==null||!"content".equals(uri.getScheme())||!"media".equals(uri.getAuthority()))return FAILED;
            String resolved=FakeContext.get().getContentResolver().getType(uri);
            if(!target.mime.equals(resolved))return FAILED;
            DropInput current=focus(target.mime);
            if(current.state!=PASTED||!current.identity.equals(target.identity)
                    ||SystemClock.elapsedRealtime()-target.started>8000)return CHANGED;
            return current.paste(new ClipData("MashiroCast",new String[]{target.mime},new ClipData.Item(uri)));
        }catch(InterruptedException interrupted){Thread.currentThread().interrupt();return FAILED;}
        catch(RuntimeException|LinkageError ignored){return FAILED;}
    }
}
