package com.genymobile.scrcpy.video;

import android.content.ContentProviderClient;
import android.content.Context;
import android.hardware.display.DisplayManager;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.RemoteException;
import android.view.Display;
import com.genymobile.scrcpy.FakeContext;
import com.genymobile.scrcpy.util.Ln;

// One guard per scrcpy process. A missing listener only affects scheduling,
// whereas an unreadable lock state must be verified independently in the APK.
public final class ScreenGuard implements DisplayManager.DisplayListener, Runnable {
    private static volatile ScreenGuard current;
    private final Handler handler=new Handler(Looper.myLooper());
    private final Context context;
    private DisplayManager listener;
    private ContentProviderClient app;
    private boolean closed,reportedFallback;

    private ScreenGuard(Context context){this.context=context;}

    static boolean unlocked(){
        ScreenGuard guard=current;
        return guard!=null && ScreenProbe.OPEN.equals(guard.read());
    }

    // The control/file threads use the same check as capture. Cache the Binder
    // client for this session only, never a previous positive answer.
    private synchronized String read(){
        if(closed)return ScreenProbe.UNKNOWN;
        String direct=ScreenProbe.read(context);
        if(ScreenProbe.OPEN.equals(direct)||ScreenProbe.LOCKED.equals(direct))return direct;
        try{
            if(app==null)app=context.getContentResolver().acquireContentProviderClient(ScreenProbe.AUTHORITY);
            if(app==null)return direct+".noApp";
            Bundle reply=app.call(ScreenProbe.METHOD,null,null);
            String result=reply==null?null:reply.getString("state");
            if(ScreenProbe.LOCKED.equals(result))return ScreenProbe.LOCKED;
            if(!ScreenProbe.OPEN.equals(result))return direct+".appUnknown";
            if(!reportedFallback){
                reportedFallback=true;
                Ln.i("MC_SCREEN verified_by_app "+direct);
            }
            return ScreenProbe.OPEN;
        }catch(RemoteException | RuntimeException | LinkageError e){
            return direct+".app."+e.getClass().getSimpleName();
        }
    }

    public static boolean install(){
        try{return install(FakeContext.get());}
        catch(RuntimeException | LinkageError e){
            Ln.w("MC_SCREEN unavailable context."+e.getClass().getSimpleName());
            return false;
        }
    }
    static boolean install(Context context){
        ScreenGuard guard=new ScreenGuard(context);
        try{
            DisplayManager dm=context.getSystemService(DisplayManager.class);
            if(dm!=null){
                dm.registerDisplayListener(guard,guard.handler);
                guard.listener=dm;
            }
        }catch(RuntimeException | LinkageError e){
            Ln.w("MC_SCREEN polling listener."+e.getClass().getSimpleName());
        }
        current=guard;
        return guard.check();
    }
    private boolean check(){
        handler.removeCallbacks(this);
        String state=read();
        if(ScreenProbe.OPEN.equals(state)){
            handler.postDelayed(this,listener==null?160:600);
            return true;
        }
        if(ScreenProbe.LOCKED.equals(state))Ln.i("MC_SCREEN locked");
        else Ln.w("MC_SCREEN unavailable "+state);
        stop();
        return false;
    }
    public static void stop(){
        ScreenGuard guard=current;
        current=null;
        if(guard!=null)guard.close();
    }
    private synchronized void close(){
        closed=true;
        handler.removeCallbacks(this);
        if(listener!=null)try{listener.unregisterDisplayListener(this);}catch(RuntimeException | LinkageError ignored){}
        if(app!=null)try{app.close();}catch(RuntimeException ignored){}
        app=null;
    }
    @Override public void run(){
        if(current==this&&!check())handler.getLooper().quit();
    }
    @Override public void onDisplayChanged(int id){if(id==Display.DEFAULT_DISPLAY)run();}
    @Override public void onDisplayAdded(int id){}
    @Override public void onDisplayRemoved(int id){if(id==Display.DEFAULT_DISPLAY)run();}
}
