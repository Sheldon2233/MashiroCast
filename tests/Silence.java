import android.media.AudioAttributes;
import android.media.AudioFormat;
import android.media.AudioTrack;

/** Emulator-only: keep the media mixer active without playing audible content. */
public final class Silence {
    public static void main(String[] args) {
        int rate=48000;
        AudioFormat fmt=new AudioFormat.Builder().setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO).setSampleRate(rate).build();
        AudioTrack track=new AudioTrack.Builder().setAudioFormat(fmt).setBufferSizeInBytes(19200)
                .setAudioAttributes(new AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).build())
                .setTransferMode(AudioTrack.MODE_STREAM).build();
        byte[] zeros=new byte[1920];
        try{
            long start=System.nanoTime();
            track.play();
            for(int i=0;i<6000;i++){
                if(track.write(zeros,0,zeros.length)!=zeros.length)throw new IllegalStateException("AudioTrack write");
                if(i%500==499)System.out.println((i+1)+" blocks, elapsed "+(System.nanoTime()-start)/1000000+
                        " ms, mixer underruns "+track.getUnderrunCount());
            }
        }finally{track.stop();track.release();}
    }
}
