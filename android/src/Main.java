package cn.mashiro.cast;
import android.app.*;
import android.content.*;
import android.graphics.*;
import android.graphics.drawable.*;
import android.net.wifi.WifiManager;
import android.os.*;
import android.provider.Settings;
import android.view.*;
import android.widget.*;
import java.util.*;
import java.util.concurrent.atomic.AtomicReference;

public class Main extends Activity {
    static final String[] LEVEL={"720,30,8,h264,1,0,0,0","720,60,20,h264,1,0,0,0","1080,60,20,h264,1,0,0,0",
        "1440,60,100,auto,1,0,0,0","0,60,100,auto,1,0,0,0"};
    static final String[][] OPTIONS={"0 720 1080 1440".split(" "),"30 45 60 90 120".split(" "),"8 20 50 100".split(" "),"h264 h265 av1 auto".split(" ")};
    static final int NAVY=0xff1d1b20,TEAL=0xff6750a4,MIST=0xffeaddff,INK=0xff49454f,BG=0xfffef7ff,SHEET=0xfff3edf7;
    SharedPreferences prefs;
    String myName,edit,saved;
    static final String[] KEYS={"config","adbConfig"},OUT={"pending","pendingAdb"};
    static final String DEFAULT_SHARE="1080,60,20,auto,1,0,0,0";
    final String[] drafts=new String[2];
    final Button[] profiles=new Button[2];
    int profile;
    static final int LIVE=0xff20675d;
    private String sessionValue;
    private int sessionLane;
    private boolean editNext;
    private Button undo,save;
    private TextView section;
    private CastPanel panel;
    private boolean showingSession(){return sessionValue!=null&&!editNext;}
    private void follow(String[] reply){
        boolean busy=reply!=null&&(reply[2].equals("STARTING")||reply[2].equals("RETRY")||reply[2].startsWith("ASK-"));
        panel.connecting(busy&&!Link.waiting(reply));
        int lane=profile;
        String next=null;
        if(reply!=null&&reply.length==10&&(busy||reply[2].equals("LIVE"))&&valid(reply[8])&&valid(reply[9])){
            lane=reply[5].equals("SHARE")?0:reply[5].equals("AUTO")?profile:1;
            next=reply[8+lane];
        }
        if(Objects.equals(next,sessionValue)&&lane==sessionLane)return;
        if(next==null||sessionValue==null)editNext=false;
        sessionLane=lane;sessionValue=next;render();
    }
    volatile long boundsKey;
    static String withoutSwitch(String value){
        String[] a=value.split(",");a[5]="0";return String.join(",",a);
    }
    void selectProfile(int next){
        if(next==profile)return;
        drafts[profile]=edit.equals(saved)?null:edit;
        profile=next;
        saved=prefs.getString(KEYS[next],next==0?DEFAULT_SHARE:LEVEL[4]);
        edit=drafts[next]==null?saved:drafts[next];
        render();
    }
    void syncProfile(int i,String value){
        if(prefs.contains(OUT[i]))return;
        if(!value.equals(prefs.getString(KEYS[i],"")))prefs.edit().putString(KEYS[i],value).apply();
        if(i==profile&&!value.equals(saved)){
            if(edit.equals(saved))edit=value;
            saved=value;render();
        }
    }
    // Only query codec capabilities when the requested dimensions or frame rate change.
    static String preferredHardware(long dimensions,String settings){
        try{
            String[] a=settings.split(",");
            if(!a[3].equals("auto"))return "h265";
            int[] dims=com.genymobile.scrcpy.video.FrameSize.fit((int)(dimensions>>>32),(int)dimensions,Integer.parseInt(a[0]));
            for(EncoderPlan plan:EncoderPlan.candidates("auto",dims[0],dims[1],Integer.parseInt(a[1]))){
                if(plan.info.isHardwareAccelerated()&&plan.exact&&plan.sizeOK)
                    return plan.kind==2?"h265":plan.kind==1?"h264":"av1";
            }
        }catch(RuntimeException ignored){}
        return "h265";
    }
    TextView title,info,note,profileSize;
    Button action;
    final InlineWheel[] fields=new InlineWheel[9];
    Quality quality;
    static final String[] SPEAKERS={"仅手机","双端播放","仅电脑"};
    String audioDraft;
    private static final String AUDIO_ASKED="audioPermissionAsked";
    private static final int STARTUP_PERMISSIONS=41;
    private boolean requestingPermissions;
    private TextView soundHint;
    private boolean canCaptureSound(){
        return checkSelfPermission(android.Manifest.permission.RECORD_AUDIO)==android.content.pm.PackageManager.PERMISSION_GRANTED;
    }
    private void openPermissions(){
        startActivity(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,android.net.Uri.fromParts("package",getPackageName(),null)));
    }
    private void refreshSoundHint(){
        boolean missing="1".equals(sound())&&!canCaptureSound();
        soundHint.setVisibility(!showingSession()&&(missing||"2".equals(sound()))?View.VISIBLE:View.GONE);
        soundHint.setText(missing?"系统共享时仅手机出声 · 去开启录音权限":"仅电脑需已授权 ADB，系统共享时手机仍会出声");
        soundHint.setTextColor(missing?TEAL:INK);
        soundHint.setOnClickListener(missing?v->openPermissions():null);
        soundHint.setClickable(missing);
    }
    String sound(){
        return audioDraft!=null?audioDraft:prefs.getString(KEYS[0],DEFAULT_SHARE).split(",")[4];
    }
    String applySound(String value){
        String[] v=value.split(",");v[4]=sound();return String.join(",",v);
    }
    String lastSound;
    void renderSound(){
        lastSound=showingSession()?sessionValue.split(",")[4]:sound();
        refreshSoundHint();
        fields[4].sync(Integer.parseInt(lastSound));
    }
    static final String[] WINDOWS_MODES={"窗口化","全屏","全屏窗口化"};
    // Capture on the UI thread. Neither the control worker nor a later sync can mutate this pair.
    String startCommand(String verb){
        String share=profile==0?edit:drafts[0]!=null?drafts[0]:prefs.getString(KEYS[0],DEFAULT_SHARE);
        String adb=profile==1?edit:drafts[1]!=null?drafts[1]:prefs.getString(KEYS[1],LEVEL[4]);
        return verb+":"+applySound(share)+":"+applySound(adb);
    }
    static final String[] PARTS={"自动分区","仅单路","双路分区","四路硬编"};
    static final String[] CODES={"0","1","2","4"};
    Toggle[] switches=new Toggle[4];
    boolean rendering,quick;
    volatile int round;
    Thread worker;
    final java.util.concurrent.Semaphore wake=new java.util.concurrent.Semaphore(0);
    final AtomicReference<String> command=new AtomicReference<>("GET");
    int dp(int d){return Math.round(getResources().getDisplayMetrics().density*d);}
    GradientDrawable box(int color,int radius){
        GradientDrawable d=new GradientDrawable();d.setColor(color);d.setCornerRadius(dp(radius));return d;
    }
    android.content.res.ColorStateList tint(int color){return android.content.res.ColorStateList.valueOf(color);}
    RippleDrawable ripple(int bg,int radius){
        return new RippleDrawable(tint(0x265d51b9),box(bg,radius),box(Color.WHITE,radius));
    }
    LinearLayout block(LinearLayout parent,boolean row){
        LinearLayout l=new LinearLayout(this);l.setOrientation(row?LinearLayout.HORIZONTAL:LinearLayout.VERTICAL);
        if(row)l.setGravity(Gravity.CENTER_VERTICAL);
        if(parent!=null)parent.addView(l,new LinearLayout.LayoutParams(-1,-2));return l;
    }
    Space space(LinearLayout p,int h){Space gap=new Space(this);p.addView(gap,new LinearLayout.LayoutParams(-1,dp(h)));return gap;}
    TextView text(LinearLayout p,String value,int size,int color,boolean bold){
        TextView v=new TextView(this);v.setText(value);v.setTextColor(color);v.setTextSize(size);
        v.setTypeface(getResources().getFont(R.font.rounded),bold?Typeface.BOLD:Typeface.NORMAL);
        v.setPadding(0,dp(3),0,dp(3));p.addView(v);return v;
    }
    void style(Button b,boolean main){
        b.setBackground(ripple(main?TEAL:Color.TRANSPARENT,26));b.setTextColor(main?Color.WHITE:TEAL);
    }
    static final android.view.animation.Interpolator EASE=new android.view.animation.PathInterpolator(.2f,0,.05f,1);
    class PressButton extends Button {
        PressButton(){super(Main.this);setTypeface(getResources().getFont(R.font.rounded),Typeface.BOLD);}
        @Override public void setPressed(boolean on){
            boolean change=isPressed()!=on;super.setPressed(on);
            if(change&&isLaidOut()){
                float scale=on?.948f:1;
                animate().scaleX(scale).scaleY(scale).setDuration(on?95:210).setInterpolator(EASE).start();
            }
        }
    }
    class Quality extends SeekBar {
        final Paint p=new Paint(Paint.ANTI_ALIAS_FLAG);
        final String[] names={"低","中","高","超高","极致"};
        android.animation.ValueAnimator motion;
        float pos;
        int goal=-1;
        Quality(){
            super(Main.this);p.setTypeface(getResources().getFont(R.font.rounded));setMax(4);setPadding(dp(23),0,dp(23),0);setBackground(null);
            setOnSeekBarChangeListener(new OnSeekBarChangeListener(){
                public void onStartTrackingTouch(SeekBar s){}
                public void onStopTrackingTouch(SeekBar s){}
                public void onProgressChanged(SeekBar s,int level,boolean user){
                    if(user&&!rendering)preset(level);
                }
            });
        }
        void level(int n){
            if(n==goal)return;
            goal=n;
            setProgress(n);setContentDescription("画质 · "+names[n]);
            if(motion!=null)motion.cancel();
            if(!isLaidOut()){pos=n;invalidate();return;}
            motion=android.animation.ValueAnimator.ofFloat(pos,n);motion.setDuration(190);motion.setInterpolator(EASE);
            motion.addUpdateListener(a->{pos=(float)a.getAnimatedValue();invalidate();});motion.start();
        }
        @Override protected void onDraw(Canvas c){
            int accent=showingSession()?LIVE:TEAL;
            float left=getPaddingLeft(),step=(getWidth()-2*left)/4f,y=dp(44),x=left+pos*step;
            p.setColor(showingSession()?0xffbcdfd7:0xffd0bcff);
            float gap=dp(6),r=dp(8);
            if(x+gap<left+step*4)c.drawRoundRect(x+gap,y-r,left+step*4+r,y+r,r,r,p);
            p.setColor(accent);
            if(x-gap>left)c.drawRoundRect(left-r,y-r,x-gap,y+r,r,r,p);
            p.setTextAlign(Paint.Align.CENTER);p.setTextSize(dp(14));
            for(int i=0;i<5;i++){
                float center=left+step*i;
                p.setColor(i==getProgress()?accent:INK);p.setFakeBoldText(i==getProgress());
                c.drawText(names[i],center,dp(17),p);
                if(Math.abs(x-center)>gap){p.setColor(i<pos?MIST:accent);c.drawCircle(center,y,dp(2),p);}
            }
            
            p.setColor(accent);float radius=dp(isPressed()?1:2);
            c.drawRoundRect(x-radius,y-dp(19),x+radius,y+dp(19),radius,radius,p);
        }
        @Override protected void onDetachedFromWindow(){if(motion!=null)motion.end();super.onDetachedFromWindow();}
    }
    Button button(LinearLayout p,String value,boolean main,Runnable fn){
        Button b=new PressButton();b.setStateListAnimator(null);b.setElevation(0);b.setMinWidth(0);b.setMinimumWidth(0);
        b.setText(value);b.setTextSize(14);b.setAllCaps(false);b.setLetterSpacing(0);b.setPadding(dp(4),0,dp(4),0);
        b.setOnClickListener(v->fn.run());style(b,main);
        boolean row=p.getOrientation()==LinearLayout.HORIZONTAL;
        LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(row?0:-1,dp(48),row?1:0);
        p.addView(b,lp);return b;
    }
    void mark(LinearLayout row,int size,int color){
        ImageView icon=new ImageView(this);icon.setImageResource(R.drawable.tile);icon.setColorFilter(color);
        row.addView(icon,dp(size),dp(size));
    }
    private String diagnostics="";
    void diagnose(){
        android.view.Display display=getDisplay();
        android.graphics.Rect bounds=getWindowManager().getMaximumWindowMetrics().getBounds();
        new Thread(()->{
            String report=EncoderPlan.describe(display,bounds.width(),bounds.height());
            runOnUiThread(()->{
                if(isDestroyed()||isFinishing())return;
                new AlertDialog.Builder(this).setTitle("屏幕与编码检测").setMessage((diagnostics.isEmpty()?"":diagnostics+"\n\n")+report)
                    .setPositiveButton("显示设置",(d,w)->{
                        try{startActivity(new Intent(Settings.ACTION_DISPLAY_SETTINGS));}catch(Exception ex){toast("请手动打开系统显示设置");}
                    }).setNegativeButton("关闭",null).show();
            });
        },"CastCheck").start();
    }
    private boolean reserved,scanning;
    private boolean canSwitch(){
        if(reserved||Projection.active){toast("请先停止投屏或取消连接");return false;}
        return true;
    }
    void switchComputer(){
        if(!canSwitch()||scanning)return;
        scanning=true;int generation=round;
        toast("正在搜索局域网电脑…");
        new Thread(()->{
            LinkedHashMap<String,Link.Peer> peers=new LinkedHashMap<>();
            try{for(Link.Peer p:Link.scan("",null))peers.put(p.pin,p);}catch(Exception ignored){}
            boolean usb=Link.usbPresent();
            runOnUiThread(()->{
                scanning=false;
                if(generation!=round||isFinishing()||isDestroyed()||!canSwitch())return;
                String active=prefs.getString("pin","");
                for(String key:prefs.getAll().keySet())if(key.startsWith("pc.")){
                    String hash=key.substring(3);
                    peers.putIfAbsent(hash,new Link.Peer(prefs.getString("host."+hash,""),prefs.getString(key,"电脑"),hash));
                }
                List<String> names=new ArrayList<>();
                List<Link.Peer> entries=new ArrayList<>(peers.values());
                if(usb)entries.add(new Link.Peer("127.0.0.1","USB 直连",""));
                int current=-1;
                for(Link.Peer p:entries){
                    if(!active.isEmpty()&&active.equals(p.pin))current=names.size();
                    names.add(p.name+" · "+(p.cable()?"USB":p.ip)+(prefs.contains("pc."+p.pin)?" · 已配对":""));
                }
                names.add("指定电脑 IP");names.add("重新搜索");
                choose("切换电脑",names.toArray(new String[0]),current,"新电脑需要核对配对码。切换后保留原电脑的配对。",i->{
                    if(!canSwitch())return;
                    if(i==entries.size()){manual();return;}
                    if(i>entries.size()){switchComputer();return;}
                    Link.Peer target=entries.get(i);selectComputer(target.pin,target.ip,"");
                });
            });
        },"ComputerScan").start();
    }
    private void selectComputer(String pin,String address,String manual){
        if(!canSwitch())return;
        stopWorker();
        SharedPreferences.Editor change=prefs.edit().putString("manual",manual).putString("last",address).remove("pin");
        // A discovered fingerprint is only a target. Trust follows TLS and desktop approval.
        change.putString("target",pin);
        if(!pin.isEmpty()&&prefs.contains("pc."+pin))change.putString("pin",pin);
        String previous=prefs.getString("pin","");
        for(String lane:OUT){
            if(!previous.isEmpty()&&prefs.contains(lane))change.putString(lane+"."+previous,prefs.getString(lane,""));
            if(!pin.isEmpty()&&pin.equals(previous))continue;
            change.remove(lane);
            if(!pin.isEmpty()&&prefs.contains(lane+"."+pin)){
                change.putString(lane,prefs.getString(lane+"."+pin,"")).remove(lane+"."+pin);
            }
        }
        change.apply();
        drafts[0]=drafts[1]=null;edit=saved;audioDraft=null;asking=warned="";quick=false;render();startWorker();
    }
    void settingsMenu(){
        String[] items={"无线调试 · 开发者选项","指定电脑 IP","声音与通知权限","忘记已配对的电脑"};
        if(tile!=null)items=new String[]{items[0],items[1],items[2],"添加到控制中心",items[3]};
        choose("连接设置",items,-1,"优先使用已授权的 USB，其次是无线 ADB，最后是系统共享。",which->{
            if(which==0)settings();else if(which==1)manual();else if(which==2)openPermissions();else if(which==3&&tile!=null)tile.performClick();else confirmForget();
        });
    }
    void confirmForget(){
        if(!canSwitch())return;
        new AlertDialog.Builder(this).setTitle("忘记电脑？").setMessage("保留串流设置。下次配对前，请同时在电脑上忘记手机。").setPositiveButton("忘记",(d,w)->{
            if(!canSwitch())return;
            String key=prefs.getString("pin","");
            prefs.edit().remove("key."+key).remove("pc."+key).remove("host."+key).remove("port."+key)
                .remove(OUT[0]).remove(OUT[1]).remove(OUT[0]+"."+key).remove(OUT[1]+"."+key)
                .putString(KEYS[1],withoutSwitch(prefs.getString(KEYS[1],LEVEL[4]))).apply();
            selectComputer("","","");
        }).setNegativeButton("取消",null).show();
    }
    String nativeSize(String value){
        int comma=value.indexOf(',');
        String next=comma<0?"":value;
        if(comma>0&&!value.startsWith("720,")&&!value.startsWith("1080,")&&!value.startsWith("1440,"))next="0"+value.substring(comma);
        String[] a=next.split(",",-1);
        if(a.length==8&&a[2].matches("4|8|12|16|20|25|30|40|50|60|80|100")){
            int old=Integer.parseInt(a[2]);a[2]=old<20?"8":old<50?"20":old<100?"50":"100";
            next=String.join(",",a);
        }
        return valid(next)?next:LEVEL[1];
    }
    // Keep one fixed panel. Measure the actual text (including permission and
    // fallback hints) before fitting, so no control can end up below the inset.
    final class CastPanel extends FrameLayout {
        int minimum;
        final Paint glow=new Paint(Paint.ANTI_ALIAS_FLAG);
        final Path ring=new Path(),section=new Path();
        final PathMeasure perimeter=new PathMeasure();
        final RectF border=new RectF();
        static final int BANDS=64;
        final int[] shades=new int[BANDS];
        final float[] weights=new float[BANDS];
        android.animation.ValueAnimator pulse;
        boolean waiting,lit;
        float length,unit;
        void connecting(boolean active){
            waiting=active;
            boolean visible=active&&isShown()&&getWindowVisibility()==View.VISIBLE;
            if(lit!=visible){lit=visible;invalidate();}
            if(!visible||!android.animation.ValueAnimator.areAnimatorsEnabled()){
                if(pulse!=null){pulse.cancel();pulse=null;invalidate();}
                return;
            }
            if(pulse!=null)return;
            pulse=android.animation.ValueAnimator.ofFloat(0f,1f);
            pulse.setDuration(3200);
            pulse.setInterpolator(new android.view.animation.LinearInterpolator());
            pulse.setRepeatCount(android.animation.ValueAnimator.INFINITE);
            pulse.addUpdateListener(a->invalidate());pulse.start();
        }
        @Override protected void onWindowVisibilityChanged(int visibility){
            super.onWindowVisibilityChanged(visibility);connecting(waiting);
        }
        @Override protected void onDetachedFromWindow(){connecting(false);super.onDetachedFromWindow();}
        void geometry(){
            float d=getResources().getDisplayMetrics().density;
            float left=getPaddingLeft()+5*d,top=getPaddingTop()+5*d;
            float right=getWidth()-getPaddingRight()-5*d,bottom=getHeight()-getPaddingBottom()-5*d;
            if(d==unit&&left==border.left&&top==border.top&&right==border.right&&bottom==border.bottom)return;
            unit=d;
            border.set(left,top,right,bottom);
            length=0;
            if(border.isEmpty())return;
            ring.rewind();
            ring.addRoundRect(border,22*d,22*d,Path.Direction.CW);
            perimeter.setPath(ring,true);
            length=perimeter.getLength();
            glow.setStyle(Paint.Style.STROKE);
            glow.setStrokeCap(Paint.Cap.ROUND);
            glow.setStrokeJoin(Paint.Join.ROUND);
            for(int i=0;i<BANDS;i++){
                float x=(i+1f)/BANDS,t=x*x*(3-2*x);
                shades[i]=Color.rgb(199-(int)(93*t),179-(int)(125*t),241-(int)(13*t));
                weights[i]=(2.7f+1.8f*t)*d;
            }
        }
        void segment(float start,float distance){
            section.rewind();
            if(start<0)start+=length;
            if(start>=length)start-=length;
            perimeter.getSegment(start,Math.min(length,start+distance),section,true);
            if(start+distance>length)perimeter.getSegment(0,start+distance-length,section,true);
        }
        void stroke(Canvas c,Path path,int color,float width){
            glow.setColor(color);glow.setStrokeWidth(width);c.drawPath(path,glow);
        }
        @Override protected void dispatchDraw(Canvas canvas){
            super.dispatchDraw(canvas);
            if(!lit)return;
            geometry();
            if(length<=0)return;
            stroke(canvas,ring,0xffc7b3f1,2.7f*unit);
            float phase=pulse==null?0:pulse.getAnimatedFraction();
            float trail=length*.25f,step=trail/BANDS;
            for(int arm=0;arm<2;arm++){
                float head=((phase+.185f+.5f*arm)%1f)*length;
                segment(head-trail,trail);
                stroke(canvas,section,0x227d40ef,8.6f*unit);
                stroke(canvas,section,0x2d7540e5,6.1f*unit);
                for(int i=0;i<BANDS;i++){
                    segment(head-trail+step*i,step);
                    stroke(canvas,section,shades[i],weights[i]);
                }
                segment(head-.011f*length,.009f*length);
                stroke(canvas,section,0xffebe1ff,1.45f*unit);
            }
        }
        CastPanel(int minWidth){super(Main.this);minimum=dp(minWidth);}
        @Override protected void onMeasure(int ws,int hs){
            int width=MeasureSpec.getSize(ws),height=MeasureSpec.getSize(hs);
            int w=Math.max(1,width-getPaddingLeft()-getPaddingRight());
            int h=Math.max(1,height-getPaddingTop()-getPaddingBottom());
            View page=getChildAt(0);
            int logical=Math.max(w,minimum);
            page.measure(MeasureSpec.makeMeasureSpec(logical,MeasureSpec.EXACTLY),MeasureSpec.UNSPECIFIED);
            float scale=Math.min(w/(float)logical,h/(float)Math.max(1,page.getMeasuredHeight()));
            if(scale<w/(float)logical){
                // Maintain full-width touch targets when vertical space is scarce.
                logical=Math.min(Math.round(logical*1.35f),(int)(w/scale));
                page.measure(MeasureSpec.makeMeasureSpec(logical,MeasureSpec.EXACTLY),MeasureSpec.UNSPECIFIED);
                scale=Math.min(w/(float)logical,h/(float)Math.max(1,page.getMeasuredHeight()));
            }
            page.setPivotX(0);page.setPivotY(0);page.setScaleX(scale);page.setScaleY(scale);
            setMeasuredDimension(width,height);
        }
        @Override protected void onLayout(boolean changed,int l,int t,int r,int b){
            View page=getChildAt(0);
            int x=getPaddingLeft()+Math.round((getWidth()-getPaddingLeft()-getPaddingRight()-page.getMeasuredWidth()*page.getScaleX())/2);
            int y=getPaddingTop();
            page.layout(x,y,x+page.getMeasuredWidth(),y+page.getMeasuredHeight());
        }
    }
    private Runnable reflow;
    @Override public void onConfigurationChanged(android.content.res.Configuration config){
        super.onConfigurationChanged(config);
        if(reflow!=null)reflow.run();
    }
    static void detach(View v){if(v!=null&&v.getParent()!=null)((ViewGroup)v.getParent()).removeView(v);}
    private Button tile;
    protected void onCreate(Bundle state){
        super.onCreate(state);
        registerReceiver(pendingLock,new IntentFilter(Intent.ACTION_SCREEN_OFF),RECEIVER_NOT_EXPORTED);
        prefs=getSharedPreferences("cast",MODE_PRIVATE);
        quick=this instanceof Quick&&!prefs.getString("pin","").isEmpty()&&state==null;
        myName=Settings.Global.getString(getContentResolver(),"device_name");
        if(myName==null||myName.trim().isEmpty())myName=Build.MODEL;
        if(myName.length()>72)myName=myName.substring(0,72);
        boolean old=prefs.contains("config")&&!prefs.contains("adbConfig");
        saved=nativeSize(prefs.getString("config",DEFAULT_SHARE));
        if(old)saved=withoutSwitch(saved);
        edit=saved;
        SharedPreferences.Editor migration=prefs.edit().putString("config",saved);
        migration.putString("adbConfig",nativeSize(prefs.getString("adbConfig",old?saved:LEVEL[4])));
        if(old&&prefs.contains("pending")){
            String prior=withoutSwitch(nativeSize(prefs.getString("pending","")));
            migration.putString("pending",prior).putString("pendingAdb",prior);
        }
        migration.apply();
        panel=new CastPanel(350);panel.setBackgroundColor(BG);
        panel.setOnApplyWindowInsetsListener((v,in)->{
            Insets i=in.getInsets(WindowInsets.Type.systemBars()|WindowInsets.Type.displayCutout());
            v.setPadding(i.left,i.top,i.right,i.bottom);return in;
        });
        LinearLayout page=block(null,false);page.setPadding(dp(18),dp(8),dp(18),dp(20));panel.addView(page);
        LinearLayout header=block(page,true);mark(header,28,TEAL);
        TextView brand=text(header,"MashiroCast",24,NAVY,true);brand.setPadding(dp(10),0,0,0);
        brand.setLayoutParams(new LinearLayout.LayoutParams(0,-2,1));
        Button more=button(header,"连接设置",false,this::settingsMenu);
        more.setTextSize(15);more.setLayoutParams(new LinearLayout.LayoutParams(dp(88),dp(48)));
        space(page,12);
        LinearLayout card=block(page,false);card.setBackground(box(MIST,28));card.setPadding(dp(20),dp(18),dp(20),dp(18));
        LinearLayout identity=block(card,true);
        ImageView screenIcon=new ImageView(this);screenIcon.setImageResource(R.drawable.monitor);
        screenIcon.setBackground(box(0xfffef7ff,24));screenIcon.setPadding(dp(10),dp(10),dp(10),dp(10));
        identity.addView(screenIcon,dp(46),dp(46));
        LinearLayout target=block(null,false);target.setPadding(dp(14),0,0,0);
        identity.addView(target,new LinearLayout.LayoutParams(0,-2,1));
        title=text(target,"正在寻找电脑",21,0xff21005d,true);title.setMaxLines(1);title.setEllipsize(android.text.TextUtils.TruncateAt.END);
        info=text(target,"在同一局域网打开电脑端",14,INK,false);
        action=button(card,"搜索中…",true,()->{});action.setEnabled(false);
        action.setSingleLine(true);action.setAutoSizeTextTypeUniformWithConfiguration(12,16,1,android.util.TypedValue.COMPLEX_UNIT_SP);
        space(page,16);
        soundHint=text(page,"",13,TEAL,false);
        soundHint.setPadding(dp(5),dp(6),dp(5),dp(6));soundHint.setMinHeight(dp(36));soundHint.setGravity(Gravity.CENTER_VERTICAL);
        LinearLayout head=block(page,false);
        LinearLayout tools=block(head,true);
        section=text(tools,"串流设置",20,NAVY,true);
        section.setLayoutParams(new LinearLayout.LayoutParams(0,-2,1));section.setPadding(dp(5),0,0,0);
        Button computers=button(tools,"切换电脑",false,this::switchComputer);
        computers.setTextSize(15);computers.setLayoutParams(new LinearLayout.LayoutParams(dp(84),dp(48)));
        Button check=button(tools,"屏幕检测",false,this::diagnose);
        check.setTextSize(15);check.setLayoutParams(new LinearLayout.LayoutParams(dp(90),dp(48)));
        LinearLayout segment=block(head,true);
        GradientDrawable border=box(BG,24);border.setStroke(dp(1),0xff79747e);segment.setBackground(border);
        segment.setPadding(dp(1),dp(1),dp(1),dp(1));
        for(int i=0;i<2;i++){
            final int k=i;
            if(i==1){View rule=new View(this);rule.setBackgroundColor(0xff79747e);segment.addView(rule,dp(1),dp(42));}
            profiles[i]=button(segment,i==0?"系统共享":"ADB",false,()->selectProfile(k));
            profiles[i].setSingleLine(true);
            profiles[i].setAutoSizeTextTypeUniformWithConfiguration(12,16,1,android.util.TypedValue.COMPLEX_UNIT_SP);
            profiles[i].setLayoutParams(new LinearLayout.LayoutParams(0,dp(42),1));
        }
        space(page,9);
        LinearLayout sheet=block(page,false);sheet.setBackground(box(SHEET,26));sheet.setPadding(dp(12),dp(12),dp(12),dp(8));
        quality=new Quality();
        LinearLayout description=block(sheet,true);
        profileSize=text(description,"",17,NAVY,true);profileSize.setPadding(dp(10),0,0,0);profileSize.setGravity(Gravity.CENTER_VERTICAL);
        profileSize.setSingleLine(true);
        profileSize.setAutoSizeTextTypeUniformWithConfiguration(12,17,1,android.util.TypedValue.COMPLEX_UNIT_SP);
        profileSize.setLayoutParams(new LinearLayout.LayoutParams(0,dp(40),1));
        TextView tip=text(description,"上下滑动调节",14,INK,false);tip.setPadding(0,0,dp(10),0);
        Space aboveTrack=space(sheet,2);sheet.addView(quality,new LinearLayout.LayoutParams(-1,dp(64)));
        Space belowTrack=space(sheet,10);
        LinearLayout video=block(sheet,true);
        for(int i=1;i<=3;i++){
            final int k=i;
            String[] labels=OPTIONS[k].clone();
            for(int j=0;j<labels.length;j++)labels[j]=display(k,labels[j]);
            wheel(video,k,new String[]{"","帧率","带宽上限","编码"}[k],labels,n->change(k,OPTIONS[k][n]));
        }
        Space aboveRule=space(sheet,16);
        LinearLayout output=block(sheet,true);
        wheel(output,4,"声音",SPEAKERS,n->{audioDraft=Integer.toString(n);render();});
        wheel(output,6,"显示模式",WINDOWS_MODES,n->change(6,Integer.toString(n)));
        wheel(output,8,"画面分区",PARTS,n->{
            String[] next=Arrays.copyOf(edit.split(","),9);next[8]=CODES[n];
            edit=String.join(",",next);render();
        });
        LinearLayout line=block(sheet,true);
        for(int i:new int[]{1,3}){
                final int k=i;
                Toggle t=new Toggle();switches[i]=t;
                t.setText(new String[]{"声音","反控 ADB","全屏","置顶"}[i]);t.setTextColor(NAVY);t.setTextSize(16);t.setSingleLine(true);t.setAutoSizeTextTypeUniformWithConfiguration(12,16,1,android.util.TypedValue.COMPLEX_UNIT_SP);
                t.setPadding(dp(10),0,dp(10),0);line.addView(t,new LinearLayout.LayoutParams(0,dp(48),1));
                t.setPaddingRelative(dp(8),0,dp(63),0);
                t.setOnCheckedChangeListener((v,on)->{if(rendering)return;
                    if(k==1&&profile==1&&on){
                        new AlertDialog.Builder(this).setTitle("启用 ADB 反控？")
                            .setMessage("仅 ADB 通道支持反控。请只授权可信电脑。")
                            .setPositiveButton("启用",(d,w)->change(5,"1"))
                            .setNegativeButton("取消",(d,w)->render()).setCancelable(false).show();
                    }else change(k+4,on?"1":"0");});
        }
        space(page,10);
        note=text(page,"",14,INK,false);space(page,6);
        LinearLayout buttons=block(page,true);
        undo=button(buttons,"撤销",false,()->{
            if(editNext){editNext=false;render();return;}
            audioDraft=null;edit=saved;render();
        });
        undo.setLayoutParams(new LinearLayout.LayoutParams(dp(94),dp(50)));undo.setTextSize(16);
        undo.setBackground(ripple(0xffe8def8,25));undo.setTextColor(0xff4a4458);
        buttons.addView(new Space(this),dp(12),1);
        save=button(buttons,"保存并同步",true,()->{
            if(showingSession()){editNext=true;render();return;}
            saved=edit=applySound(edit);drafts[profile]=null;
            int other=1-profile;
            String peer=applySound(prefs.getString(KEYS[other],other==0?DEFAULT_SHARE:LEVEL[4]));
            SharedPreferences.Editor e=prefs.edit().putString(KEYS[profile],saved).putString(OUT[profile],saved).putString(KEYS[other],peer);
            if(prefs.contains(OUT[other]))e.putString(OUT[other],peer);
            e.apply();audioDraft=null;render();wake.release();
        });
        save.setTextSize(16);save.setTypeface(Typeface.create(getResources().getFont(R.font.rounded),Typeface.BOLD));
        save.setLayoutParams(new LinearLayout.LayoutParams(0,dp(50),1));
        space(page,6);
        if(Build.VERSION.SDK_INT>=33){
            tile=button(page,"添加到控制中心",false,()->{
                try{getSystemService(StatusBarManager.class).requestAddTileService(new ComponentName(this,CastTile.class),"真白投屏",Icon.createWithResource(this,R.drawable.tile),getMainExecutor(),result->toast(result==2||result==1?"已添加快捷开关":"请在控制中心编辑并添加真白投屏"));}
                catch(Exception e){toast("请在控制中心编辑快捷开关");}
            });
            Drawable d=getDrawable(R.drawable.tile).mutate();d.setTint(TEAL);d.setBounds(0,0,dp(21),dp(21));
            tile.setCompoundDrawables(d,null,null,null);tile.setPadding(0,0,0,0);tile.setTextSize(13);tile.setBackground(ripple(Color.TRANSPARENT,24));
        }
        reflow=()->{
            Rect screen=getWindowManager().getMaximumWindowMetrics().getBounds();
            boundsKey=((long)screen.width()<<32)|(screen.height()&0xffffffffL);
            android.content.res.Configuration cfg=getResources().getConfiguration();
            boolean wide=cfg.orientation==android.content.res.Configuration.ORIENTATION_LANDSCAPE;
            boolean shortPanel=!wide&&cfg.screenHeightDp<820;
            boolean tight=wide||shortPanel;
            panel.minimum=dp(wide?736:350);
            for(View part:new View[]{header,card,head,sheet,note,buttons,tile,check,computers,soundHint,line})detach(part);
            page.removeAllViews();
            page.setOrientation(wide?LinearLayout.HORIZONTAL:LinearLayout.VERTICAL);
            page.setPadding(dp(18),dp(wide?4:8),dp(18),dp(tight?5:12));
            LinearLayout left=page,right=page;
            if(wide){
                left=block(null,false);right=block(null,false);
                page.addView(left,new LinearLayout.LayoutParams(0,-2,1));
                page.addView(new Space(this),dp(20),1);
                page.addView(right,new LinearLayout.LayoutParams(0,-2,1));
            }
            tools.setVisibility(wide?View.GONE:View.VISIBLE);
            sheet.setPadding(dp(12),dp(tight?4:12),dp(12),dp(tight?3:10));
            aboveTrack.setVisibility(wide?View.GONE:View.INVISIBLE);
            belowTrack.getLayoutParams().height=dp(tight?4:10);
            aboveRule.getLayoutParams().height=dp(tight?8:16);
            for(InlineWheel w:fields)if(w!=null)w.getLayoutParams().height=dp(wide?88:shortPanel?98:120);
            for(Toggle t:switches)if(t!=null)t.getLayoutParams().height=dp(wide?44:48);
            left.addView(header);space(left,wide?4:10);left.addView(card);
            detach(action);
            title.setMaxLines(1);title.setAutoSizeTextTypeUniformWithConfiguration(12,21,1,android.util.TypedValue.COMPLEX_UNIT_SP);
            info.setMinLines(1);
            action.setPadding(dp(4),0,dp(4),0);
            LinearLayout.LayoutParams connection=new LinearLayout.LayoutParams(dp(tight?94:108),dp(48));
            connection.setMargins(dp(6),0,0,0);identity.addView(action,connection);
            description.getLayoutParams().height=dp(tight?32:40);
            quality.getLayoutParams().height=dp(64);
            int side=dp(tight?10:16);
            card.setPadding(side,dp(tight?9:16),side,dp(tight?10:16));
            left.addView(soundHint,new LinearLayout.LayoutParams(-1,-2));
            if(!wide)space(left,shortPanel?2:10);
            right.addView(head);space(right,tight?4:12);right.addView(sheet);
            if(wide){
                space(left,6);left.addView(line,new LinearLayout.LayoutParams(-1,dp(50)));
                space(left,2);left.addView(note);space(left,6);left.addView(buttons);
                LinearLayout links=block(left,true);
                links.addView(computers,new LinearLayout.LayoutParams(0,dp(48),1));
                links.addView(check,new LinearLayout.LayoutParams(0,dp(48),1));
                if(tile!=null)links.addView(tile,new LinearLayout.LayoutParams(0,dp(48),1.65f));
            }else{
                tools.addView(computers,new LinearLayout.LayoutParams(dp(84),dp(48)));
                tools.addView(check,new LinearLayout.LayoutParams(dp(90),dp(48)));
                space(right,shortPanel?3:10);right.addView(note);
                space(left,6);left.addView(buttons);
                sheet.addView(line,new LinearLayout.LayoutParams(-1,dp(52)));
            }
            panel.requestLayout();panel.requestApplyInsets();
        };
        reflow.run();render();setContentView(panel);
        // Never request from a connection, a tile toggle, or a permission result.
        if(!(this instanceof Quick)){
            List<String> permissions=new ArrayList<>();
            if(!prefs.getBoolean(AUDIO_ASKED,false)&&!canCaptureSound())
                permissions.add(android.Manifest.permission.RECORD_AUDIO);
            if(Build.VERSION.SDK_INT>=33&&!prefs.getBoolean("notifyAsked",false)
                    &&checkSelfPermission(android.Manifest.permission.POST_NOTIFICATIONS)!=android.content.pm.PackageManager.PERMISSION_GRANTED)
                permissions.add(android.Manifest.permission.POST_NOTIFICATIONS);
            if(!permissions.isEmpty()){
                prefs.edit().putBoolean(AUDIO_ASKED,true).putBoolean("notifyAsked",Build.VERSION.SDK_INT>=33).apply();
                requestingPermissions=true;
                requestPermissions(permissions.toArray(new String[0]),STARTUP_PERMISSIONS);
            }
        }
        if(!quick&&state==null){page.setAlpha(0.4f);page.setTranslationY(dp(10));page.animate().alpha(1f).translationY(0).setDuration(240).setInterpolator(EASE).start();}
    }
    class Toggle extends CompoundButton {
        final Paint paint=new Paint(Paint.ANTI_ALIAS_FLAG);
        float slide;
        android.animation.ValueAnimator motion;
        Toggle(){
            super(Main.this);setButtonDrawable(null);setGravity(Gravity.CENTER_VERTICAL|Gravity.START);
            setBackground(ripple(Color.TRANSPARENT,16));setClickable(true);
        }
        public CharSequence getAccessibilityClassName(){return Switch.class.getName();}
        @Override public void setChecked(boolean checked){
            if(checked==isChecked())return;
            super.setChecked(checked);
            if(motion!=null)motion.cancel();
            float to=checked?1:0;
            if(!isLaidOut()){slide=to;invalidate();return;}
            motion=android.animation.ValueAnimator.ofFloat(slide,to);
            motion.setDuration(160);motion.setInterpolator(EASE);
            motion.addUpdateListener(anim->{slide=(float)anim.getAnimatedValue();invalidate();});
            motion.start();
        }
        @Override protected void onDraw(Canvas c){
            super.onDraw(c);
            float x=getWidth()-dp(61),y=getHeight()/2f;
            paint.setColor(slide>.5f?(showingSession()?LIVE:TEAL):0xff79747e);
            c.drawRoundRect(x,y-dp(16),x+dp(52),y+dp(16),dp(16),dp(16),paint);
            if(slide<=.5f){
                paint.setColor(0xffe6e0e9);
                c.drawRoundRect(x+dp(2),y-dp(14),x+dp(50),y+dp(14),dp(14),dp(14),paint);
            }
            paint.setColor(slide>.5f?Color.WHITE:0xff79747e);
            c.drawCircle(x+dp(16)+dp(20)*slide,y,dp(8)+dp(4)*slide,paint);
        }
    }
    void choose(String title,String[] items,int selected,String note,java.util.function.IntConsumer onPick){
        Dialog dialog=new Dialog(this);
        dialog.requestWindowFeature(Window.FEATURE_NO_TITLE);
        LinearLayout body=block(null,false);body.setPadding(dp(18),dp(16),dp(18),dp(12));
        body.setBackground(box(BG,28));
        TextView heading=text(body,title,20,NAVY,true);
        heading.setPadding(dp(10),dp(5),dp(10),dp(10));
        if(note!=null){
            TextView hint=text(body,note,13,INK,false);
            hint.setPadding(dp(10),0,dp(10),dp(10));
        }
        // No nested scrolling. Lay out actions in columns on short windows.
        boolean wide=getResources().getConfiguration().orientation==android.content.res.Configuration.ORIENTATION_LANDSCAPE;
        int columns=wide?2:1;
        int limit=Math.max(3,(getResources().getConfiguration().screenHeightDp-225)/48)*columns;
        if(wide){
            body.setPadding(dp(14),dp(6),dp(14),dp(4));
            if(note!=null)body.getChildAt(1).setVisibility(View.GONE);
        }
        LinearLayout rows=block(body,false);
        EditText filter=null;
        if(items.length>limit){
            filter=new EditText(this);filter.setHint("搜索设备名称或 IP");filter.setSingleLine();
            body.addView(filter,body.indexOfChild(rows),new LinearLayout.LayoutParams(-1,dp(48)));
        }
        Button[] choices=new Button[items.length];
        for(int i=0;i<items.length;i++){
            int k=i;
            Button b=choices[i]=button(rows,items[i],false,()->{dialog.dismiss();onPick.accept(k);});
            b.setTextSize(16);b.setMaxLines(2);b.setAutoSizeTextTypeUniformWithConfiguration(12,16,1,android.util.TypedValue.COMPLEX_UNIT_SP);b.setGravity(Gravity.CENTER_VERTICAL|Gravity.START);
            b.setPadding(dp(16),0,dp(16),0);
            if(selected==i){b.setBackground(ripple(MIST,24));b.setTextColor(TEAL);
                b.setCompoundDrawablesWithIntrinsicBounds(null,null,getDrawable(R.drawable.tick),null);
            }else b.setTextColor(NAVY);
        }
        java.util.function.Consumer<String> populate=query->{
            rows.removeAllViews();
            int count=0;
            LinearLayout row=null;
            for(Button b:choices){
                detach(b);
                if(!b.getText().toString().toLowerCase(Locale.ROOT).contains(query.trim().toLowerCase(Locale.ROOT)))continue;
                if(items.length>limit&&count>=limit-2&&b!=choices[choices.length-1]&&b!=choices[choices.length-2])continue;
                if(count++%columns==0)row=block(rows,true);
                row.addView(b,new LinearLayout.LayoutParams(0,dp(48),1));
            }
        };
        populate.accept("");
        if(filter!=null)filter.addTextChangedListener(new android.text.TextWatcher(){
            public void beforeTextChanged(CharSequence s,int a,int b,int c){}
            public void onTextChanged(CharSequence s,int a,int b,int c){populate.accept(s.toString());}
            public void afterTextChanged(android.text.Editable s){}
        });
        button(body,"取消",false,dialog::dismiss);
        dialog.setContentView(body);dialog.setCanceledOnTouchOutside(true);
        Window w=dialog.getWindow();w.setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));w.setDimAmount(.34f);
        dialog.show();w.setLayout(Math.min(dp(wide?700:420),getResources().getDisplayMetrics().widthPixels-dp(44)),-2);
        body.setTranslationY(dp(10));body.animate().translationY(0).setDuration(210).setInterpolator(EASE).start();
    }

    void settings(){
        try{startActivity(new Intent(Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS));}
        catch(Exception e){toast("请在系统设置中开启开发者选项");}
    }
    void manual(){
        if(!canSwitch())return;
        EditText ip=new EditText(this);ip.setHint("192.168.1.10");ip.setText(prefs.getString("manual",""));
        new AlertDialog.Builder(this).setTitle("电脑 IPv4 地址（留空自动发现）").setView(ip)
            .setMessage("已配对的电脑将保留，新电脑需核对配对码。")
            .setPositiveButton("确定",(d,w)->{
                String s=ip.getText().toString().trim();if(!s.isEmpty()&&!Link.local(s)){toast("请输入局域网地址");return;}
                selectComputer("","",s);
            }).setNegativeButton("取消",null).show();
    }
    void toast(String s){Toast.makeText(this,s,Toast.LENGTH_SHORT).show();}
    String display(int k,String v){

        if(k==1)return v+" FPS";
        if(k==2)return v+" Mbps";
        return v.equals("auto")?"自动":v.equals("h264")?"H.264":v.equals("av1")?"AV1":"H.265";
    }
    void wheel(LinearLayout row,int k,String title,String[] labels,java.util.function.IntConsumer change){
        fields[k]=new InlineWheel(this,title,labels,k==1,change);
        row.addView(fields[k],new LinearLayout.LayoutParams(0,dp(112),1));
    }
    void preset(int k){
        String[] a=edit.split(","),base=LEVEL[k].split(",");
        System.arraycopy(base,0,a,0,4);
        edit=String.join(",",a);render();
    }
    void change(int k,String v){String[] a=edit.split(",");a[k]=v;edit=String.join(",",a);render();}
    void render(){
        rendering=true;
        boolean live=showingSession();
        // Draw the active snapshot without replacing either draft or the user's saved preferences.
        int profile=live?sessionLane:this.profile;
        String edit=live?sessionValue:this.edit;
        section.setText(live?"本次投屏":"串流设置");
        section.setTextColor(live?LIVE:NAVY);profileSize.setTextColor(live?LIVE:NAVY);
        undo.setVisibility(live?View.GONE:View.VISIBLE);
        ((LinearLayout)undo.getParent()).getChildAt(1).setVisibility(live?View.GONE:View.VISIBLE);
        undo.setText(editNext?"返回本次":"撤销");
        save.setText(live?"调整下次投屏":"保存并同步");
        quality.setEnabled(!live);quality.invalidate();
        for(Toggle t:switches)if(t!=null)t.setEnabled(!live);
        for(InlineWheel wheel:fields)if(wheel!=null)wheel.setLive(live);
        for(Button b:profiles)b.setEnabled(!live);
        for(int i=0;i<2;i++){
            profiles[i].setSelected(profile==i);
            float radius=dp(22);
            GradientDrawable face=box(profile==i?(live?0xffd4ede6:0xffe8def8):BG,0);
            face.setCornerRadii(i==0?new float[]{radius,radius,0,0,0,0,radius,radius}:new float[]{0,0,radius,radius,radius,radius,0,0});
            profiles[i].setBackground(new RippleDrawable(tint(0x226750a4),face,null));
            profiles[i].setTextColor(profile==i?(live?LIVE:0xff4a4458):INK);
            profiles[i].setText((profile==i?"✓  ":"")+(i==0?"系统共享":"ADB"));
        }
        renderSound();switches[1].setText(profile==1?"反控 ADB":"仅用硬编");
        String[] a=edit.split(",");
        int chosen=a[0].equals("0")?4:a[0].equals("1440")?3:a[0].equals("1080")?2:a[1].equals("30")?0:1;
        profileSize.setText(new String[]{"720p","720p","1080p","1440 × 2560","原生分辨率"}[chosen]+"   ·   "+a[1]+" FPS");
        quality.level(chosen);
        fields[8].setVisibility(profile==0?View.VISIBLE:View.GONE);
        fields[8].sync(a.length==9?Arrays.asList(CODES).indexOf(a[8]):0);
        for(int i=1;i<=3;i++)fields[i].sync(Arrays.asList(OPTIONS[i]).indexOf(a[i]));
        for(int i:new int[]{1,3})switches[i].setChecked(a[i+4].equals("1"));
        fields[6].sync(Integer.parseInt(a[6]));
        note.setTextColor(live?LIVE:INK);
        note.setText(live?"已同步本次投屏参数 · 不会覆盖已保存的设置":audioDraft!=null?"声音尚未保存 · 手机发起时使用当前选择":!saved.equals(edit)&&a[1].equals("120")?"目标 120 FPS · 需系统高刷与编码支持":!saved.equals(edit)?"尚未保存 · 手机发起时使用当前设置":prefs.contains(OUT[profile])?"已保存，等待同步":profile==1?"ADB · 零视频缓冲，优先硬件解码":"系统共享 · 根据网络自动调整码率");
        rendering=false;
    }
    private String asking="",warned="",consentIp,consentPin;
    private boolean closeQuick;
    private boolean captureSound,consentPending;
    private final BroadcastReceiver pendingLock=new BroadcastReceiver(){
        @Override public void onReceive(Context c,Intent i){
            if(consentPending)cancelConsent(true);
        }
    };
    private void cancelConsent(boolean locked){
        consentPending=false;
        Link.reportEnd(prefs,consentPin,consentIp,myName,asking,locked);
        wake.release();
    }
    @Override protected void onDestroy(){
        unregisterReceiver(pendingLock);
        super.onDestroy();
    }
    private void ask(String nonce,Link.Peer peer,String mode){
        if(requestingPermissions||nonce.equals(asking)||isFinishing()||!hasWindowFocus()||Projection.active||!Link.unlocked(this))return;
        asking=nonce;consentPending=true;consentIp=peer.ip;consentPin=peer.pin;
        closeQuick=this instanceof Quick;
        captureSound="1".equals(mode)&&canCaptureSound();
        android.media.projection.MediaProjectionManager manager=getSystemService(android.media.projection.MediaProjectionManager.class);
        Intent consent=Build.VERSION.SDK_INT>=34?manager.createScreenCaptureIntent(android.media.projection.MediaProjectionConfig.createConfigForDefaultDisplay()):manager.createScreenCaptureIntent();
        startActivityForResult(consent,42);
    }
    public void onRequestPermissionsResult(int code,String[] permissions,int[] grants){
        super.onRequestPermissionsResult(code,permissions,grants);
        if(code==STARTUP_PERMISSIONS){requestingPermissions=false;refreshSoundHint();}
    }
    protected void onActivityResult(int code,int result,Intent data){
        super.onActivityResult(code,result,data);
        if(code!=42||!consentPending)return;
        if(!Link.unlocked(this)){cancelConsent(true);return;}
        consentPending=false;
        if(result==RESULT_OK&&data!=null&&!asking.isEmpty()){
            Intent run=new Intent(this,Projection.class).putExtra("consent",data).putExtra("nonce",asking)
                .putExtra("captureSound",captureSound).putExtra("ip",consentIp).putExtra("pin",consentPin).putExtra("device",myName);
            startForegroundService(run);
            if(closeQuick)finish();
        }else cancelConsent(false);
    }
    @Override protected void onResume(){super.onResume();refreshSoundHint();}
    protected void onStart(){super.onStart();startWorker();}
    protected void onStop(){panel.connecting(false);stopWorker();super.onStop();}
    synchronized void stopWorker(){round++;if(worker!=null)worker.interrupt();command.set("GET");}
    void startWorker(){
        int n=++round;show("正在寻找电脑","请在同一局域网打开 Windows 客户端","搜索中…",null);
        boolean auto=quick;quick=false;
        String quickRequest=auto?startCommand("TOGGLE3"):null;
        worker=new Thread(()->loop(n,quickRequest),"CastLink");worker.start();
    }
    void ui(int n,Runnable f){runOnUiThread(()->{if(round==n)f.run();});}
    void show(String name,String message,String label,Runnable fn){
        if(!name.contentEquals(title.getText())){title.setText(name);title.setAlpha(.55f);title.animate().alpha(1f).setDuration(180).setInterpolator(EASE).start();}
        if(!message.contentEquals(info.getText()))info.setText(message);
        if(!label.contentEquals(action.getText())){action.setText(label);action.setAlpha(fn==null?.76f:1f);}action.setEnabled(fn!=null);
        action.setOnClickListener(v->{action.setEnabled(false);if(fn!=null)fn.run();});
    }
    static boolean valid(String value){
        String[] a=value.split(",",-1);if(a.length!=8&&(a.length!=9||!Arrays.asList(CODES).contains(a[8])))return false;
        for(int i=0;i<4;i++)if(!Arrays.asList(OPTIONS[i]).contains(a[i])||!a[i+4].matches((i==2||i==0)?"[012]":"[01]"))return false;
        return true;
    }
    void loop(int n,String quickRequest){
        boolean auto=quickRequest!=null;
        int failures=0;long cooldown=0;long deadline=SystemClock.elapsedRealtime()+10000;
        while(n==round){
            String pin=prefs.getString("pin",prefs.getString("target","")),last=prefs.getString("last",""),manual=prefs.getString("manual","");
            try{
                Link.Peer peer=null;
                if(manual.isEmpty()&&SystemClock.elapsedRealtime()>=cooldown&&failures%2==0&&Link.usbPresent())peer=new Link.Peer("127.0.0.1","",pin);
                if(peer==null&&!pin.isEmpty()&&Link.local(last)&&failures==0)peer=new Link.Peer(last,"",pin);
                if(peer==null&&manual.isEmpty()&&pin.isEmpty()){
                    List<Link.Peer> nearby=Link.scan("",null);
                    if(nearby.size()>1){
                        ui(n,()->show("发现多台电脑","请选择要连接的电脑","选择电脑",this::switchComputer));
                        Thread.sleep(2000);continue;
                    }
                    if(!nearby.isEmpty())peer=nearby.get(0);
                }else if(peer==null)peer=Link.discover(manual,pin);
                if(peer==null)throw new java.io.IOException();
                final Link.Peer pc=peer;
                if(pc.cable())cooldown=SystemClock.elapsedRealtime()+20000;
                try(Link.Session link=new Link.Session(pc,myName,prefs)){
                    boolean authorized=false;long nextUsb=SystemClock.elapsedRealtime()+3000;
                    String lookup="",preference="h265";
                    while(round==n){
                        final int lane=prefs.contains(OUT[0])?0:1;
                        String pending=prefs.getString(OUT[lane],"");
                        String cmd=!authorized?(command.compareAndSet("CLAIM","GET")?"CLAIM":"GET"):!pending.isEmpty()?(lane==0?"SAVE_SHARE":"SAVE_ADB"):command.getAndSet("GET");
                        if(auto&&SystemClock.elapsedRealtime()>deadline)auto=false;
                        if(authorized&&auto&&cmd.equals("GET")){cmd=quickRequest;auto=false;}
                        if(round!=n)return;
                        String[] parts=cmd.split(":",-1);
                        cmd=parts[0];
                        String current=parts.length==3?parts[2]:prefs.getString(KEYS[1],LEVEL[4]);
                        long dims=boundsKey;
                        if(!lookup.equals(current+"/"+dims)){
                            preference=preferredHardware(dims,current);lookup=current+"/"+dims;
                        }
                        String payload="V3:"+preference+(parts.length==3?":"+parts[1]+":"+parts[2]:"");
                        String verb=authorized&&cmd.equals("GET")?"GET4":cmd;
                        if(!pc.pin.isEmpty())link.flushEnd(prefs,pc.pin);
                        if(n!=round)return;
                        String[] v=link.request(verb,cmd.startsWith("SAVE_")?pending:payload);
                        if(n!=round)return;
                        if(Link.waiting(v)&&!"STOP".equals(command.get())&&pc.pin.equals(prefs.getString("pin","")))
                            link.resume(this,v);
                        if(n!=round)return;
                        failures=0;
                        if(v[0].equals("STANDBY")||v[0].equals("OCCUPIED")){
                            authorized=false;auto=false;
                            boolean occupied=v[0].equals("OCCUPIED");
                            ui(n,()->{reserved=false;follow(null);show(link.computer,occupied?"其他手机正在投屏":"已配对 · 电脑正等待其他手机",occupied?"电脑使用中":"切换到本机",
                                occupied?null:()->{command.set("CLAIM");wake.release();});});
                        }else if(v[0].equals("BUSY")){
                            ui(n,()->{follow(null);show(link.computer,"电脑暂不可用，可切换到其他电脑","等待配对",null);});
                            Thread.sleep(2200);break;
                        }else if(v[0].equals("WAIT")){
                            auto=false;
                            ui(n,()->show(link.computer,"请在电脑上核对配对码，或点「新手机配对」","核对码   "+link.code,null));
                        }else if(v.length==4&&v[0].equals("OK")){
                            ui(n,()->show(link.computer,"请同时更新电脑端以使用分通道设置","等待更新",null));
                            Thread.sleep(1500);continue;
                        }else if((v.length==7||v.length==8||v.length==10)&&v[0].equals("OK")&&valid(v[1])&&valid(v[4])){
                            if(manual.isEmpty()&&!pc.cable()&&v[2].equals("IDLE")&&SystemClock.elapsedRealtime()>=nextUsb&&cmd.equals("GET")){
                                nextUsb=SystemClock.elapsedRealtime()+4000;
                                if(SystemClock.elapsedRealtime()>=cooldown&&Link.usbPresent())break;
                            }
                            if(pc.cable())cooldown=0;
                            if(!authorized){
                                synchronized(Main.this){
                                    if(n!=round)return;
                                    prefs.edit().putString("pin",pc.pin).remove("target").putString("last",pc.ip)
                                        .putString("pc."+pc.pin,link.computer).putString("host."+pc.pin,pc.ip).apply();
                                }
                                authorized=true;
                            }
                            boolean sent=cmd.startsWith("SAVE_");
                            boolean close=cmd.equals("TOGGLE3")&&v[2].equals("IDLE");
                            if(cmd.equals("TOGGLE3")&&v[2].equals("STARTING"))waitingQuick=n;
                            ui(n,()->{
                                CastStatus.observe(this,pc,link.computer,myName,v[2],v[5]);
                                reserved=!v[2].equals("IDLE")&&!v[2].equals("PAIR");
                                if(sent&&pending.equals(prefs.getString(OUT[lane],""))&&pending.equals(v[lane==0?1:4])){
                                    prefs.edit().remove(OUT[lane]).apply();
                                    if(profile==lane)render();
                                }
                                if(v.length==10||!reserved)follow(v);
                                else panel.connecting(!v[2].equals("LIVE"));
                                syncProfile(0,v[1]);syncProfile(1,v[4]);
                                if(!showingSession()&&!sound().equals(lastSound))renderSound();
                                if(v[2].equals("RETRY")){
                                    show(link.computer,v[3],Link.waiting(v)?"取消恢复":"取消重连",()->{command.set("STOP");wake.release();});return;
                                }
                                if(v[2].startsWith("ASK-")){
                                    String nonce=v[2].substring(4);
                                    boolean exclusive="2".equals(v[6]);
                                    String mode=exclusive&&canCaptureSound()?"1":exclusive?"0":v[6];
                                    Runnable cancel=()->{asking=nonce;consentPending=false;Link.end(prefs,pc.pin,nonce,false);wake.release();};
                                    show(link.computer,exclusive?"本次系统共享，手机仍会出声":"请在手机上确认系统屏幕共享","取消连接",cancel);
                                    if(!nonce.equals(warned)&&(exclusive||v.length>=8&&!v[7].isEmpty())){
                                        warned=nonce;toast(exclusive?"仅电脑播放需 ADB，本次"+("1".equals(mode)?"双端播放":"仅手机播放"):v[7]);
                                    }
                                    ask(nonce,pc,mode);
                                    return;
                                }
                                boolean live=v[2].equals("LIVE"),starting=v[2].equals("STARTING"),pair=v[2].equals("PAIR");
                                diagnostics=live?v[3]:"";
                                show(link.computer,live?(v[5].equals("USB")?"USB ADB · 正在投屏":v[5].equals("ADB")?"无线 ADB · 正在投屏":"系统共享 · 正在投屏"):(pc.cable()?"USB":pc.ip)+"  ·  "+v[3],live?"停止投屏":starting?"取消连接":pair?"已开启无线调试，重试":"连接投屏",
                                    ()->{panel.connecting(!live&&!starting);command.set(live||starting?"STOP":startCommand("START3"));wake.release();});
                                if(close||waitingQuick==n&&!starting){waitingQuick=-1;if(live||close){toast(live?"已发起投屏":"已停止投屏");finish();}}
                            });
                        }else throw new java.io.IOException();
                        if(!(auto&&authorized)){
                            boolean immediate=authorized&&(verb.equals("GET")||cmd.equals("START3")||cmd.equals("TOGGLE3"));
                            if(!immediate)wake.tryAcquire(v.length>2&&v[2].equals("STARTING")?180:550,java.util.concurrent.TimeUnit.MILLISECONDS);
                        }
                    }
                }
            }catch(InterruptedException e){return;}
            catch(Exception e){
                failures++;if(!"STOP".equals(command.get()))command.set("GET");
                ui(n,()->{reserved=false;follow(null);show("未找到电脑","请打开同一网络下的电脑端","搜索电脑",this::switchComputer);});
                try{Thread.sleep(Math.min(4000,350L<<Math.min(failures-1,4)));}catch(InterruptedException stop){return;}
            }
        }
    }
    volatile int waitingQuick=-1;
}



