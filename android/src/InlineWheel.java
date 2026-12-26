package cn.mashiro.cast;

import android.animation.ValueAnimator;
import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.os.Bundle;
import android.view.*;
import android.view.accessibility.AccessibilityEvent;
import android.view.accessibility.AccessibilityNodeInfo;
import java.util.function.IntConsumer;

/** An embedded wheel. Only user commits update the draft. */
final class InlineWheel extends View {
    private final String caption;
    private final boolean loop;
    private final android.graphics.Typeface regular,bold;
    private final String[] labels;
    private final IntConsumer onChange;
    private final Paint paint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final float density;
    private final int slop;
    private ValueAnimator animation;
    private int index=-1, pointer=-1;
    private float position,down,start,scroll;
    private boolean dragging;

    InlineWheel(Context context,String title,String[] choices,boolean cyclic,IntConsumer change){
        super(context);
        loop=cyclic;
        regular=getResources().getFont(R.font.rounded);
        bold=android.graphics.Typeface.create(regular,android.graphics.Typeface.BOLD);
        caption=title;labels=choices;onChange=change;
        density=getResources().getDisplayMetrics().density;
        slop=ViewConfiguration.get(context).getScaledTouchSlop();
        paint.setTextAlign(Paint.Align.CENTER);
        setFocusable(true);setClickable(true);
        setContentDescription(title);
        setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_YES);
    }
    private boolean live;
    void setLive(boolean active){
        if(live==active)return;
        live=active;setEnabled(!active);
        if(active){release();if(animation!=null)animation.cancel();position=index;}
        invalidate();
    }
    void sync(int n){
        if(index==n)return;
        if(animation!=null)animation.cancel();
        release();
        boolean animate=index>=0&&isLaidOut()&&isShown();
        index=n;setStateDescription(labels[n]);scroll=0;
        if(!animate){position=n;invalidate();return;}
        if(loop)position+=Math.round((n-position)/labels.length)*labels.length;
        // Programmatic motion never commits a user edit, vibrates or echoes a save.
        animation=ValueAnimator.ofFloat(position,n);
        animation.setInterpolator(Main.EASE);animation.setDuration(265);
        animation.addUpdateListener(a->{position=(float)a.getAnimatedValue();invalidate();});
        animation.start();
    }
    private float pitch(){return getHeight()*.268f;}
    private float center(){return getHeight()*.596f;}
    private void settle(int n){
        if(animation!=null)animation.cancel();
        if(loop){
            int slot=Math.floorMod(n,labels.length);
            position+=slot-n;n=slot;
        }else n=Math.max(0,Math.min(labels.length-1,n));
        boolean changed=index!=n;
        index=n;
        if(changed){
            setStateDescription(labels[n]);
            performHapticFeedback(HapticFeedbackConstants.CLOCK_TICK);
            sendAccessibilityEvent(AccessibilityEvent.TYPE_VIEW_SELECTED);
        }
        if(position!=n){
            animation=ValueAnimator.ofFloat(position,n);
            animation.setInterpolator(Main.EASE);animation.setDuration(loop?210:175);
            animation.addUpdateListener(a->{position=(float)a.getAnimatedValue();invalidate();});
            animation.start();
        }else invalidate();
        if(changed)onChange.accept(n);
    }
    private void release(){
        if(pointer<0)return;
        pointer=-1;setPressed(false);
        if(getParent()!=null)getParent().requestDisallowInterceptTouchEvent(false);
    }
    @Override public boolean onTouchEvent(MotionEvent event){
        if(live)return false;
        int action=event.getActionMasked();
        if(action==MotionEvent.ACTION_DOWN){
            getParent().requestDisallowInterceptTouchEvent(true);
            if(animation!=null)animation.cancel();
            pointer=event.getPointerId(0);down=event.getY();start=position;dragging=false;
            setPressed(true);invalidate();return true;
        }
        int slot=event.findPointerIndex(pointer);
        if(slot<0||action==MotionEvent.ACTION_CANCEL||action==MotionEvent.ACTION_POINTER_DOWN){
            release();settle(index);return true;
        }
        float y=event.getY(slot),dy=down-y;
        if(Math.abs(dy)>slop)dragging=true;
        if(action==MotionEvent.ACTION_MOVE&&dragging){
            float raw=start+dy/pitch();
            if(loop){
                float offset=raw-Math.round(raw);
                position=raw-.075f*(float)Math.sin(2*Math.PI*offset);
            }else position=Math.max(0,Math.min(labels.length-1,raw));
            invalidate();
        }else if(action==MotionEvent.ACTION_UP){
            release();
            if(dragging){
                int n=Math.round(start+dy/pitch());
                if(n==index&&Math.abs(dy)>pitch()*.34f)n+=dy>0?1:-1;
                settle(n);
            }else{
                if(down<getHeight()*.18f){settle(index);return true;}
                performClick();
                settle(index+(y<center()-pitch()/2?-1:y>center()+pitch()/2?1:0));
            }
        }
        return true;
    }
    @Override public boolean performClick(){super.performClick();return true;}
    @Override public boolean onGenericMotionEvent(MotionEvent e){
        if(live)return false;
        if(e.getAction()!=MotionEvent.ACTION_SCROLL)return super.onGenericMotionEvent(e);
        scroll+=e.getAxisValue(MotionEvent.AXIS_VSCROLL);
        int steps=(int)scroll;scroll-=steps;
        if(steps!=0)settle(index-steps);
        return true;
    }
    @Override public boolean onKeyDown(int key,KeyEvent e){
        if(live)return false;
        if(key==KeyEvent.KEYCODE_DPAD_UP&&(loop||index>0)){settle(index-1);return true;}
        if(key==KeyEvent.KEYCODE_DPAD_DOWN&&(loop||index+1<labels.length)){settle(index+1);return true;}
        return super.onKeyDown(key,e);
    }
    @Override public void onInitializeAccessibilityNodeInfo(AccessibilityNodeInfo info){
        super.onInitializeAccessibilityNodeInfo(info);
        info.setClassName("android.widget.SeekBar");info.setScrollable(!live);if(live)return;
        info.setRangeInfo(new AccessibilityNodeInfo.RangeInfo(AccessibilityNodeInfo.RangeInfo.RANGE_TYPE_INT,0,labels.length-1,index));
        if(loop||index>0)info.addAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_SCROLL_BACKWARD);
        if(loop||index<labels.length-1)info.addAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_SCROLL_FORWARD);
    }
    @Override public boolean performAccessibilityAction(int action,Bundle args){
        if(live)return false;
        if(action==AccessibilityNodeInfo.ACTION_SCROLL_FORWARD&&(loop||index<labels.length-1)){settle(index+1);return true;}
        if(action==AccessibilityNodeInfo.ACTION_SCROLL_BACKWARD&&(loop||index>0)){settle(index-1);return true;}
        return super.performAccessibilityAction(action,args);
    }
    @Override protected void onDetachedFromWindow(){
        release();if(animation!=null)animation.cancel();position=index;super.onDetachedFromWindow();
    }
    private void label(Canvas c,String text,float y,float size,int color,boolean bold){
        paint.setTypeface(bold?this.bold:regular);paint.setTextSize(size);paint.setColor(color);
        float width=paint.measureText(text);
        if(width>getWidth()-8*density)paint.setTextSize(size*(getWidth()-8*density)/width);
        c.drawText(text,getWidth()*.5f,y-(paint.ascent()+paint.descent())*.5f,paint);
    }
    @Override protected void onDraw(Canvas c){
        float h=pitch(),y=center(),s=Math.min(density*1.12f,Math.max(density*.9f,getResources().getDisplayMetrics().scaledDensity));
        if(getHeight()<density*95)s=Math.min(s,density*.9f);
        boolean active=isPressed()||isFocused();
        label(c,caption,getHeight()*.10f,15*s,active?Main.TEAL:Main.INK,true);
        paint.setColor(live?0xffd4ede6:active?0xffdcccfa:0xffe9dff9);
        c.drawRect(0,y-h/2,getWidth(),y+h/2,paint);
        paint.setColor(live?0xff77aea2:active?Main.TEAL:0xffbbaad4);paint.setStrokeWidth(Math.max(1,s));
        c.drawLine(0,y-h/2,getWidth(),y-h/2,paint);c.drawLine(0,y+h/2,getWidth(),y+h/2,paint);
        c.clipRect(0,getHeight()*.19f,getWidth(),getHeight());
        int middle=Math.round(position);
        for(int i=middle-2;i<=middle+2;i++){
            if(!loop&&(i<0||i>=labels.length))continue;
            float d=Math.abs(i-position);
            if(d>1.6f)continue;
            float strength=Math.max(0,1-d);
            label(c,labels[Math.floorMod(i,labels.length)],y+(i-position)*h,(14+4*strength)*s,
                live&&d<.5f?Main.LIVE:valueColor(d),d<.5f);
        }
    }
    private int valueColor(float distance){
        return (Math.round(255*Math.max(0,1-.45f*distance))<<24)|0x21005d;
    }
}
