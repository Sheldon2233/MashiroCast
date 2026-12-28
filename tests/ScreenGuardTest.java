package com.genymobile.scrcpy.video;

import android.content.Context;
import android.content.ContextWrapper;
import android.os.Handler;
import android.os.Looper;
import com.genymobile.scrcpy.FakeContext;
import com.genymobile.scrcpy.Server;
import com.genymobile.scrcpy.Workarounds;
import java.lang.reflect.Method;

// Run only in a disposable emulator's app_process. Never included in the
// server or APK. The only simulated failures are shell context exceptions.
public final class ScreenGuardTest {
    public static void main(String[] args) throws Exception {
        Method prepare=Server.class.getDeclaredMethod("prepareMainLooper");
        prepare.setAccessible(true);
        prepare.invoke(null);
        Workarounds.apply();
        final String mode=args[0];
        boolean expected=Boolean.parseBoolean(args[1]);
        Context original=FakeContext.get();
        Context context=new ContextWrapper(original){
            boolean first=true;
            @Override public Object getSystemService(String name){
                if(KEYGUARD_SERVICE.equals(name)&&"keyguard".equals(mode))throw new SecurityException();
                if(DISPLAY_SERVICE.equals(name)){
                    if("display".equals(mode))throw new IllegalStateException();
                    if("listener".equals(mode)&&first){first=false;throw new SecurityException();}
                }
                return super.getSystemService(name);
            }
        };
        boolean opened=ScreenGuard.install(context);
        if(opened!=expected||ScreenGuard.unlocked()!=expected)throw new AssertionError("unexpected guard result: "+mode);
        System.out.println("PASS "+mode+" open="+opened);
        if(args.length>2&&opened){
            new Handler(Looper.myLooper()).postDelayed(()->Looper.myLooper().quit(),8000);
            Looper.loop();
            if(ScreenGuard.unlocked())throw new AssertionError("capture continued after lock");
            System.out.println("PASS closed after screen off");
        }
        ScreenGuard.stop();
        if(ScreenGuard.unlocked())throw new AssertionError("file access survived teardown");
    }
}
