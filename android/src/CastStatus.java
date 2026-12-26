package cn.mashiro.cast;

import android.app.*;
import android.content.*;
import android.content.pm.ServiceInfo;
import android.os.*;

// ADB capture runs outside the APK. Hold only a control connection when the
// activity goes away, never a second capture or a second video stream.
public final class CastStatus extends Service {
    private static final int ID=18;
    private static String watching="";
    private static volatile long lastReply;
    private volatile int generation;
    private String displayed="";
    private Thread worker;
    // A screen transition can end the quiet interval early. The broadcast is
    // only a scheduling hint. Power and keyguard are checked again before ACK.
    private final Object signal=new Object();
    private final BroadcastReceiver screen=new BroadcastReceiver(){
        @Override public void onReceive(Context c,Intent intent){
            synchronized(signal){signal.notifyAll();}
        }
    };
    @Override public void onCreate(){
        super.onCreate();
        IntentFilter filter=new IntentFilter(Intent.ACTION_USER_PRESENT);
        filter.addAction(Intent.ACTION_SCREEN_ON);
        registerReceiver(screen,filter,RECEIVER_NOT_EXPORTED);
    }
    private void waitForPoll(long ms)throws InterruptedException{
        synchronized(signal){signal.wait(ms);}
    }

    // USER_PRESENT can precede KeyguardManager clearing its flag. While the
    // screen is lit, re-check locally instead of waiting another network poll.
    private void awaitUnlock(int token)throws InterruptedException{
        PowerManager power=getSystemService(PowerManager.class);
        long deadline=SystemClock.elapsedRealtime()+4200;
        synchronized(signal){
            while(generation==token&&!Link.unlocked(this)){
                long left=deadline-SystemClock.elapsedRealtime();
                if(left<=0)return;
                signal.wait(power.isInteractive()?Math.min(left,160):left);
            }
        }
    }

    static Notification notification(Context c,String pc,String route,String state,PendingIntent stop){
        NotificationManager nm=c.getSystemService(NotificationManager.class);
        nm.createNotificationChannel(new NotificationChannel("display","投屏状态",NotificationManager.IMPORTANCE_LOW));
        PendingIntent open=PendingIntent.getActivity(c,0,new Intent(c,Main.class)
            .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP|Intent.FLAG_ACTIVITY_SINGLE_TOP),PendingIntent.FLAG_IMMUTABLE);
        Notification.Builder b=new Notification.Builder(c,"display").setContentTitle(state+" · "+pc)
            .setSmallIcon(R.drawable.tile).setContentText(route+" · 点按返回投屏面板")
            .setOngoing(true).setShowWhen(false).setOnlyAlertOnce(true).setContentIntent(open)
            .setCategory(Notification.CATEGORY_SERVICE).setVisibility(Notification.VISIBILITY_PRIVATE);
        if(stop!=null)b.addAction(new Notification.Action.Builder(null,"停止投屏",stop).build());
        if(Build.VERSION.SDK_INT>=31)b.setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE);
        return b.build();
    }
    private static String label(String state,String route){
        if("SHARE".equals(route))return "";
        if("RETRY".equals(state))return "正在重连";
        if("STARTING".equals(state))return "正在连接";
        if("LIVE".equals(state)&&("USB".equals(route)||"ADB".equals(route)))return "正在投屏";
        return "";
    }
    static void observe(Activity c,Link.Peer peer,String pc,String device,String state,String route){
        String title=label(state,route);
        if(title.isEmpty()||!c.getSystemService(NotificationManager.class).areNotificationsEnabled()){
            if(!watching.isEmpty()){
                watching="";
                c.stopService(new Intent(c,CastStatus.class));
            }
            return;
        }
        lastReply=SystemClock.elapsedRealtime();
        String key=peer.pin+"|"+peer.ip+"|"+pc+"|"+title+"|"+route;
        if(watching.equals(key))return;
        try{
            c.startForegroundService(new Intent(c,CastStatus.class)
                .putExtra("pin",peer.pin).putExtra("ip",peer.ip).putExtra("pc",pc)
                .putExtra("device",device).putExtra("title",title).putExtra("route",route));
            watching=key;
        }catch(IllegalStateException|SecurityException ignored){watching="";}
    }
    private void display(String pc,String title,String route){
        String text="USB".equals(route)?"USB ADB":"ADB".equals(route)?"无线 ADB":"自动选择通道";
        String key=title+pc+text;
        if(displayed.equals(key))return;
        displayed=key;
        startForeground(ID,notification(this,pc,text,title,null),ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE);
    }
    @Override public IBinder onBind(Intent i){return null;}
    @Override public int onStartCommand(Intent i,int flags,int id){
        if(i==null){stopSelf(id);return START_NOT_STICKY;}
        String pc=i.getStringExtra("pc");
        display(pc,i.getStringExtra("title"),i.getStringExtra("route"));
        int token=++generation;
        if(worker!=null)worker.interrupt();
        worker=new Thread(()->monitor(i,pc,token,id),"CastStatus");
        worker.start();
        return START_NOT_STICKY;
    }
    private void monitor(Intent i,String pc,int token,int id){
        SharedPreferences prefs=getSharedPreferences("cast",MODE_PRIVATE);
        String pin=i.getStringExtra("pin");
        Link.Peer peer=new Link.Peer(i.getStringExtra("ip"),pc,pin);
        int failures=0;long expires=0;
        try{
            while(generation==token&&pin.equals(prefs.getString("pin",""))){
                waitForPoll(1400);
                if(generation!=token||SystemClock.elapsedRealtime()-lastReply<1600)continue;
                if(expires!=0&&SystemClock.elapsedRealtime()>=expires)return;
                try{
                    if(failures!=0&&failures%3==0&&Link.unlocked(this)){
                        Link.Peer again=Link.discover(prefs.getString("manual",""),pin);
                        if(again!=null)peer=again;
                    }
                    try(Link.Session link=new Link.Session(peer,i.getStringExtra("device"),prefs)){
                        while(generation==token&&pin.equals(prefs.getString("pin",""))&&SystemClock.elapsedRealtime()-lastReply>=1600){
                            String[] reply=link.request("GET4","V2");
                            if(generation!=token||!pin.equals(prefs.getString("pin","")))return;
                            if(reply.length<6||!"OK".equals(reply[0]))return;
                            boolean paused=Link.waiting(reply);
                            String title=paused?"已暂停，等待解锁":label(reply[2],reply[5]);
                            if(title.isEmpty())return;
                            failures=0;expires=0;
                            getMainExecutor().execute(()->{if(generation==token)display(pc,title,reply[5]);});
                            if(paused){
                                awaitUnlock(token);
                                if(generation!=token||!pin.equals(prefs.getString("pin","")))return;
                                if(SystemClock.elapsedRealtime()-lastReply<1600)break;
                                if(!Link.unlocked(this))continue;
                                link.resume(this,reply);
                                waitForPoll(350);
                            }else waitForPoll(1500);
                        }
                    }
                }catch(InterruptedException stop){return;}
                catch(Exception lost){
                    if(expires==0)expires=SystemClock.elapsedRealtime()+60000;
                    failures++;
                    waitForPoll(Math.min(4200,350L<<Math.min(4,failures-1)));
                }
            }
        }catch(InterruptedException ignored){}
        finally{getMainExecutor().execute(()->{if(generation==token)stopSelf(id);});}
    }
    @Override public void onDestroy(){
        generation++;watching="";
        if(worker!=null)worker.interrupt();
        unregisterReceiver(screen);
        stopForeground(STOP_FOREGROUND_REMOVE);super.onDestroy();
    }
}
