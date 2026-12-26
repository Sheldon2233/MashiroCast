package com.genymobile.scrcpy.video;

import android.app.KeyguardManager;
import android.hardware.display.DisplayManager;
import android.os.Handler;
import android.os.Looper;
import android.os.PowerManager;
import android.view.Display;
import com.genymobile.scrcpy.FakeContext;
import com.genymobile.scrcpy.util.Ln;

// Runs on scrcpy's quit-capable main looper, including with --no-control.
// One server process per cast. Quit via Server's normal teardown so audio
// routing and encoder surfaces are released even on a static screen.
public final class ScreenGuard implements DisplayManager.DisplayListener, Runnable {
    private final Handler handler=new Handler(Looper.myLooper());
    private final DisplayManager displays=FakeContext.get().getSystemService(DisplayManager.class);
    private final PowerManager power=FakeContext.get().getSystemService(PowerManager.class);
    private final KeyguardManager keys=FakeContext.get().getSystemService(KeyguardManager.class);

    private static volatile ScreenGuard current;
    static boolean unlocked(){
        ScreenGuard guard=current;
        return guard!=null && guard.available();
    }
    private boolean available(){
        Display screen=displays.getDisplay(Display.DEFAULT_DISPLAY);
        return screen!=null && screen.getState()==Display.STATE_ON && power.isInteractive()
            && !keys.isKeyguardLocked() && !keys.isDeviceLocked();
    }
    public static boolean install(){
        try{
            ScreenGuard guard=new ScreenGuard();
            guard.displays.registerDisplayListener(guard,guard.handler);
            if(!guard.available()){Ln.i("MC_SCREEN locked");return false;}
            current=guard;
            guard.handler.postDelayed(guard,600);
            return true;
        }catch(RuntimeException error){
            Ln.w("MC_SCREEN unavailable",error);
            return false;
        }
    }
    @Override public void run(){
        handler.removeCallbacks(this);
        try{
            if(available()){
                // Also cover keyguard-only transitions with no display event.
                handler.postDelayed(this,600);
                return;
            }
            Ln.i("MC_SCREEN locked");
        }catch(RuntimeException error){Ln.w("MC_SCREEN unavailable",error);}
        current=null;
        handler.getLooper().quit();
    }
    @Override public void onDisplayChanged(int id){if(id==Display.DEFAULT_DISPLAY)run();}
    @Override public void onDisplayAdded(int id){}
    @Override public void onDisplayRemoved(int id){if(id==Display.DEFAULT_DISPLAY)run();}
}
