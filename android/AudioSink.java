package local.usbdisplay.pad;

import android.media.AudioAttributes;
import android.media.AudioFormat;
import android.media.AudioTrack;
import android.net.LocalServerSocket;
import android.net.LocalSocket;
import java.io.DataInputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;

// A separate ADB socket keeps audio scheduling out of the video decoder.
final class AudioSink extends Thread {
    private final String key;
    private volatile LocalServerSocket server;
    private volatile LocalSocket peer;
    private volatile boolean stopped,visible=true;
    private AudioTrack track;
    private long written;
    AudioSink(String key) throws IOException {
        super("usbdisplay-audio");
        this.key=key;
        server=new LocalServerSocket("usbdisplay.audio."+key);
    }
    synchronized void visible(boolean now) {
        visible=now;
        if(!now&&track!=null)flush();
    }
    private void flush(){
        try{track.pause();track.flush();}catch(IllegalStateException ignored){}
        written=0;
    }
    void cancel(){
        stopped=true;
        visible(false);
        try{if(peer!=null){peer.shutdownInput();peer.close();}}catch(IOException ignored){}
        try{if(server!=null)server.close();}catch(IOException ignored){}
        interrupt();
    }
    public void run(){
        try{
            if(stopped)return;
            peer=server.accept();
            if(stopped)return;
            int uid=peer.getPeerCredentials().getUid();
            if(uid!=2000&&uid!=0)return;
            peer.getOutputStream().write(key.getBytes(StandardCharsets.US_ASCII));
            DataInputStream in=new DataInputStream(peer.getInputStream());
            int rate=in.readInt();
            if(rate<8000||rate>192000)return;
            int min=AudioTrack.getMinBufferSize(rate,AudioFormat.CHANNEL_OUT_STEREO,AudioFormat.ENCODING_PCM_16BIT);
            if(min<=0)return;
            synchronized(this){
                if(stopped)return;
                track=new AudioTrack.Builder()
                    .setAudioAttributes(new AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA)
                        .setContentType(AudioAttributes.CONTENT_TYPE_MOVIE).build())
                    .setAudioFormat(new AudioFormat.Builder().setSampleRate(rate).setChannelMask(AudioFormat.CHANNEL_OUT_STEREO)
                        .setEncoding(AudioFormat.ENCODING_PCM_16BIT).build())
                    .setTransferMode(AudioTrack.MODE_STREAM).setBufferSizeInBytes(Math.max(min,rate*4/20))
                    .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY).build();
                track.setBufferSizeInFrames(Math.max(rate/40,min/8));
            }
            peer.getOutputStream().write(1);
            byte[] bytes=new byte[65536];
            boolean first=true;
            while(!stopped){
                int len=in.readInt();
                long due=in.readLong();
                if(len<=0||len>bytes.length||len%4!=0)break;
                in.readFully(bytes,0,len);
                if(!visible||stopped)continue;
                long wait=due==0?0:due-System.nanoTime()/1000000L;
                if(wait < -100)continue;
                if(wait>18&&wait<220)Thread.sleep(wait-18);
                synchronized(this){
                    if(!visible||stopped)continue;
                    if(written-(track.getPlaybackHeadPosition()&0xffffffffL)>rate/18)flush();
                    if(track.getPlayState()!=AudioTrack.PLAYSTATE_PLAYING)track.play();
                }
                int n=track.write(bytes,0,len,AudioTrack.WRITE_BLOCKING);
                if(n<0)break;
                synchronized(this){if(visible)written+=n/4;}
                if(first&&n>0){peer.getOutputStream().write(2);first=false;}
            }
        }catch(Exception e){
            if(!stopped)android.util.Log.w("USBDisplay","Audio stopped: "+e.getClass().getSimpleName());
        }finally{
            cancel();
            synchronized(this){if(track!=null){track.release();track=null;}}
        }
    }
}
