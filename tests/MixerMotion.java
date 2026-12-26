package cn.mashiro.mixertest;

import android.app.Activity;
import android.content.pm.ActivityInfo;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.os.Bundle;
import android.os.SystemClock;
import android.view.View;

// Emulator-only moving test pattern. Paces updates on VSYNC, independent
// of the three playback services. No inputs, network, or audio capture.
public final class MixerMotion extends Activity {
    @Override protected void onCreate(Bundle state){
        super.onCreate(state);
        final long begin=SystemClock.elapsedRealtime();
        final boolean rotate=getIntent().getBooleanExtra("rotate",false);
        setContentView(new View(this){
            private final Paint paint=new Paint();
            private int stage=0;
            @Override protected void onDraw(Canvas canvas){
                long ms=SystemClock.elapsedRealtime()-begin;
                if(ms>26000){finish();return;}
                if(rotate&&stage<4&&ms>5000L*(stage+1)){
                    stage++;
                    setRequestedOrientation((stage&1)==1?
                        ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE:ActivityInfo.SCREEN_ORIENTATION_PORTRAIT);
                }
                int w=getWidth(),h=getHeight();
                canvas.drawColor(0xff203243);
                for(int i=0;i<20;i++){
                    float x=w*((ms+i*210)%3000)/3000f;
                    paint.setColor((i&1)==0?0xff97d3c9:0xffcebeff);
                    canvas.drawRect(x,h*i/20f,x+w/8f,h*(i+1)/20f,paint);
                }
                postInvalidateOnAnimation();
            }
        });
    }
}
