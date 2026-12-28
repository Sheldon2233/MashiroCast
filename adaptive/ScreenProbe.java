package com.genymobile.scrcpy.video;

import android.app.KeyguardManager;
import android.content.Context;
import android.hardware.display.DisplayManager;
import android.os.PowerManager;
import android.view.Display;

// Shared by the app and the ADB worker. Only OPEN is positive evidence.
// Diagnostics contain the failing API and exception type, never exception messages.
public final class ScreenProbe {
    public static final String AUTHORITY="cn.mashiro.cast.screen";
    public static final String METHOD="screen_state_v1";
    public static final String OPEN="open", LOCKED="locked", UNKNOWN="unknown";
    private ScreenProbe(){}

    // MediaProjection already owns its display. Its preflight and reconnect
    // checks should not depend on scrcpy's display listener or display query.
    public static String keyguard(Context context){
        String step="power";
        try {
            PowerManager power=context.getSystemService(PowerManager.class);
            if(power==null)return step+".missing";
            if(!power.isInteractive())return LOCKED;
            step="keyguard";
            KeyguardManager keys=context.getSystemService(KeyguardManager.class);
            if(keys==null)return step+".missing";
            if(keys.isKeyguardLocked())return LOCKED;
            step="device";
            if(keys.isDeviceLocked())return LOCKED;
            return OPEN;
        }catch(RuntimeException | LinkageError e){
            return step+"."+e.getClass().getSimpleName();
        }
    }

    public static String read(Context context){
        String state=keyguard(context);
        if(!OPEN.equals(state))return state;
        try{
            DisplayManager displays=context.getSystemService(DisplayManager.class);
            Display display=displays==null?null:displays.getDisplay(Display.DEFAULT_DISPLAY);
            if(display==null)return "display.missing";
            int power=display.getState();
            if(power==Display.STATE_UNKNOWN)return "display.unknown";
            return power==Display.STATE_ON?OPEN:LOCKED;
        }catch(RuntimeException | LinkageError e){
            return "display."+e.getClass().getSimpleName();
        }
    }
}
