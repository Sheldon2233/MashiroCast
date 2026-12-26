package cn.mashiro.mixertest;

import android.app.*;
import android.content.Intent;
import android.media.*;
import android.os.*;

// Disposable emulator fixture. Each APK has a separate UID, one silent
// looping stereo playback track and no recording or network permission.
public final class MixerSource extends Service implements Runnable {
    private final Handler timer=new Handler(Looper.getMainLooper());
    private AudioTrack track;
    private int left;
    @Override public IBinder onBind(Intent ignored){return null;}
    @Override public int onStartCommand(Intent request,int flags,int id){
        getSystemService(NotificationManager.class).createNotificationChannel(
            new NotificationChannel("test","Test",NotificationManager.IMPORTANCE_LOW));
        startForeground(1,new Notification.Builder(this,"test").setSmallIcon(android.R.drawable.ic_media_play)
                .setContentTitle("Silent mixer test").build());
        if(track!=null)return START_NOT_STICKY;
        int rate=request.getIntExtra("rate",48000)==44100?44100:48000;
        left=Math.max(1,Math.min(120,request.getIntExtra("seconds",35)));
        int usage=request.getBooleanExtra("game",false)?AudioAttributes.USAGE_GAME:AudioAttributes.USAGE_MEDIA;
        track=new AudioTrack.Builder().setAudioAttributes(new AudioAttributes.Builder().setUsage(usage).build())
                .setAudioFormat(new AudioFormat.Builder().setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                    .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO).setSampleRate(rate).build())
                .setTransferMode(AudioTrack.MODE_STATIC).setBufferSizeInBytes(rate*4).build();
        byte[] silence=new byte[rate*4];
        if(track.write(silence,0,silence.length)!=silence.length||track.setLoopPoints(0,rate,-1)!=0)
            throw new IllegalStateException("Loop unavailable");
        track.play();
        timer.postDelayed(this,1000);
        return START_NOT_STICKY;
    }
    public void run(){
        android.util.Log.i("MixerProbe",getPackageName()+" rate="+track.getSampleRate()+
            " frames="+track.getPlaybackHeadPosition()+" underrun="+track.getUnderrunCount());
        if(--left==0)stopSelf();else timer.postDelayed(this,1000);
    }
    @Override public void onDestroy(){
        timer.removeCallbacks(this);
        if(track!=null)track.release();
        super.onDestroy();
    }
}
