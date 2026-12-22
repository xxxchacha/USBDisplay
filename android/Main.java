package local.usbdisplay.pad;

import android.app.Activity;
import android.content.Intent;
import android.content.pm.ActivityInfo;
import android.content.IntentFilter;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.graphics.Color;
import android.media.*;
import android.net.*;
import android.os.*;
import android.view.*;
import android.widget.*;
import java.io.*;
import java.nio.ByteBuffer;
import java.util.Arrays;

public final class Main extends Activity implements SurfaceHolder.Callback {
    private SurfaceView video;
    private TextView title;
    private PairingPane info;
    private Session session;
    private boolean ready, foreground;
    private int width=0, height=0;
    private final BroadcastReceiver screenOff=new BroadcastReceiver(){
        @Override public void onReceive(Context context,Intent intent){
            if(session!=null){stop();finish();}
        }
    };
    private String id() {return getIntent().getStringExtra("session");}
    @Override public void onCreate(Bundle b) {
        super.onCreate(b);
        setDirection();
        WindowManager.LayoutParams lp=getWindow().getAttributes();
        lp.layoutInDisplayCutoutMode=WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS;
        getWindow().setAttributes(lp);
        registerReceiver(screenOff,new IntentFilter(Intent.ACTION_SCREEN_OFF));
        FrameLayout frame = new FrameLayout(this);
        frame.setBackgroundColor(Color.BLACK);
        video = new SurfaceView(this);
        video.getHolder().addCallback(this);
        frame.addView(video);
        title = new TextView(this);
        title.setTextColor(0xffdbeefd);
        title.setGravity(Gravity.CENTER);
        title.setTextSize(20);
        title.setBackgroundColor(0xff102033);
        frame.addView(title);
        info=new PairingPane(this);frame.addView(info);
        setContentView(frame);
        frame.addOnLayoutChangeListener((v,l,t,r,bot,ol,ot,or,ob)->fit());
        video.setLongClickable(false);
        video.setOnTouchListener((v,e)->{
            Session s=session;
            if(s!=null && foreground && s.playing && !s.stopped){
                TouchWire touch=s.touch;
                if(touch!=null && s.allowInput)touch.event(v,e);
            }
            return true;
        });
        status("在电脑上选择 USB 或 Wi-Fi，连接后点击「开始投屏」");
        getWindow().setDecorFitsSystemWindows(false);
        WindowInsetsController ctrl=getWindow().getInsetsController();
        if(ctrl!=null) {
            ctrl.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
            ctrl.hide(WindowInsets.Type.systemBars());
        }
    }
    private void setDirection(){
        boolean idle=id()==null;
        int direction=idle?ActivityInfo.SCREEN_ORIENTATION_FULL_USER:
            getIntent().getBooleanExtra("portrait",false)?ActivityInfo.SCREEN_ORIENTATION_SENSOR_PORTRAIT:
            ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE;
        if(getRequestedOrientation()!=direction)setRequestedOrientation(direction);
    }
    void fit() {
        View v=(View)video.getParent();
        if(width==0||v==null||v.getWidth()==0||v.getHeight()==0)return;
        double scale=Math.min((double)v.getWidth()/width,(double)v.getHeight()/height);
        int w=(int)Math.round(width*scale), h=(int)Math.round(height*scale);
        if(getIntent().getBooleanExtra("fill",true)){w=v.getWidth();h=v.getHeight();}
        if(video.getLayoutParams().width!=w||video.getLayoutParams().height!=h)
            video.setLayoutParams(new FrameLayout.LayoutParams(w,h,Gravity.CENTER));
    }
    void status(String s) {
        info.setVisibility(View.GONE);
        title.setText("USBDisplay\n\n"+s);
        title.setVisibility(View.VISIBLE);
        video.setKeepScreenOn(false);
    }
    void requestMode(int fps, Surface surface) {
        Display display=video.getDisplay();
        if(display==null || !surface.isValid())return;
        Display.Mode active=display.getMode();
        WindowManager.LayoutParams params=getWindow().getAttributes();
        params.preferredDisplayModeId=0;
        float best=active.getRefreshRate();
        for(Display.Mode mode:display.getSupportedModes()){
            if(mode.getPhysicalWidth()!=active.getPhysicalWidth() ||
                mode.getPhysicalHeight()!=active.getPhysicalHeight())continue;
            if(Math.abs(mode.getRefreshRate()-fps)<=Math.abs(best-fps)){
                best=mode.getRefreshRate();
                params.preferredDisplayModeId=mode.getModeId();
            }
        }
        params.preferredRefreshRate=best;
        getWindow().setAttributes(params);
        try {
            if(Build.VERSION.SDK_INT>=31)
                surface.setFrameRate(best,Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE,Surface.CHANGE_FRAME_RATE_ALWAYS);
            else surface.setFrameRate(best,Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE);
        }catch(IllegalStateException|IllegalArgumentException ignored){}
    }
    @Override public void onWindowFocusChanged(boolean hasFocus){
        super.onWindowFocusChanged(hasFocus);
        if(!hasFocus && session!=null && session.allowInput && session.touch!=null)session.touch.cancelTouches();
    }
    @Override protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        String key=intent.getStringExtra("session");
        // A tap on the launcher icon or notification returns to the current task.
        if(key==null || (session!=null && key.equals(session.key)))return;
        stop();setIntent(intent);setDirection();start();
    }
    @Override public void onResume(){super.onResume();foreground=true;start();}
    @Override public void onPause(){foreground=false;hideVideo();super.onPause();}
    @Override public void onBackPressed(){
        if(session!=null && session.keep)moveTaskToBack(true);
        else super.onBackPressed();
    }
    @Override protected void onDestroy(){
        unregisterReceiver(screenOff);info.end();stop();super.onDestroy();
    }
    public void surfaceCreated(SurfaceHolder holder){ready=true;start();}
    public void surfaceDestroyed(SurfaceHolder holder){ready=false;hideVideo();}
    void hideVideo(){
        if(session==null)return;
        if(!session.keep){stop();return;}
        session.show(null);
        status("已保持连接，正在等待返回投屏…");
    }
    public void surfaceChanged(SurfaceHolder holder,int f,int w,int h){}
    void stop(){
        Session s=session;
        session=null;
        if(s!=null){s.cancel();stopService(new Intent(this,ConnectionService.class));}
        status("在电脑上选择 USB 或 Wi-Fi，连接后点击「开始投屏」");
    }
    void start(){
        String key=id();
        if(!foreground)return;
        if(key==null||!key.matches("[0-9a-f]{32}")){
            info.setVisibility(View.VISIBLE);info.begin();return;
        }
        if(!ready)return;
        info.end();info.setVisibility(View.GONE);
        if(session!=null){
            if(session.target==null && !session.stopped){
                Surface v=video.getHolder().getSurface();
                status("正在恢复画面…");fit();requestMode(Math.max(session.fps,60),v);
                session.show(v);
            }
            return;
        }
        status("正在连接电脑…");
        Session s=new Session(key,video.getHolder().getSurface());
        session=s;
        s.start();
        title.postDelayed(()->{if(session==s && !s.connected){stop();status("连接超时，请在电脑端重新开始");}},18000);
    }
    // The holder may reuse its Surface object. A fresh token prevents old
    // decoder callbacks from touching a later incarnation of the surface.
    static final class Target {
        final Surface surface;
        Target(Surface surface){this.surface=surface;}
    }
    final class Session extends Thread {
        final String key;
        final boolean allowInput=getIntent().getBooleanExtra("remote",false);
        final boolean keep=getIntent().getBooleanExtra("background",false);
        volatile Target target;
        volatile LocalServerSocket server;
        volatile LocalSocket socket;
        volatile boolean stopped,playing,connected;
        volatile String failure;
        volatile TouchWire touch;
        volatile AudioSink audio;
        final boolean playAudio=getIntent().getBooleanExtra("audio",false);
        DataOutputStream out;
        int w,h;
        volatile int fps;
        long step;
        byte[] config;
        Decoder decoder;
        Session(String k, Surface v){key=k;target=new Target(v);}
        synchronized void show(Surface surface){
            if(stopped || (surface==null)==(target==null))return;
            playing=false;
            target=surface==null?null:new Target(surface);
            if(audio!=null)audio.visible(surface!=null);
            if(touch!=null)touch.visibility(surface!=null,allowInput);
        }
        void closeSockets(){
            try{if(socket!=null){socket.shutdownInput();socket.shutdownOutput();}}catch(Exception ignored){}
            try{if(socket!=null)socket.close();}catch(Exception ignored){}
            try{if(server!=null)server.close();}catch(Exception ignored){}
        }
        void cancel(){stopped=true;if(audio!=null)audio.cancel();if(touch!=null)touch.shutdown();closeSockets();}
        void ui(Runnable f){runOnUiThread(()->{if(session==this)f.run();});}
        void reply(int value) throws IOException {synchronized(out){out.writeInt(value);}}
        final class Decoder {
            final Target bound;
            MediaCodec codec;
            boolean latency;
            volatile boolean closed;
            Thread drain;
            Decoder(Target t){bound=t;}
            void open() throws IOException {
                Surface surface=bound.surface;
                MediaFormat fmt=MediaFormat.createVideoFormat("video/avc",w,h);
                fmt.setInteger(MediaFormat.KEY_FRAME_RATE,fps);
                fmt.setInteger(MediaFormat.KEY_OPERATING_RATE,Math.max(60,fps));
                fmt.setInteger(MediaFormat.KEY_PRIORITY,0);
                fmt.setInteger(MediaFormat.KEY_MAX_INPUT_SIZE,4*1024*1024);
                // Prefer a supported low-latency decoder, then ordinary hardware,
                // then the platform default. Some OEM codecs reject tuning keys.
                MediaCodecInfo[] list=new MediaCodecList(MediaCodecList.REGULAR_CODECS).getCodecInfos();
                for(int pass=0;pass<3&&codec==null;pass++){
                    for(MediaCodecInfo candidate:list){
                        if(candidate.isEncoder()||(!candidate.isHardwareAccelerated()&&pass<2))continue;
                        MediaCodec trial=null;
                        try{
                            MediaCodecInfo.CodecCapabilities caps=candidate.getCapabilitiesForType("video/avc");
                            if(caps.isFeatureRequired(MediaCodecInfo.CodecCapabilities.FEATURE_SecurePlayback)||
                               caps.isFeatureRequired(MediaCodecInfo.CodecCapabilities.FEATURE_TunneledPlayback))continue;
                            boolean ll=pass==0;
                            if(ll&&!caps.isFeatureSupported(MediaCodecInfo.CodecCapabilities.FEATURE_LowLatency))continue;
                            if(pass<2&&!caps.getVideoCapabilities().isSizeSupported(w,h))continue;
                            if(ll)fmt.setInteger(MediaFormat.KEY_LOW_LATENCY,1);
                            else fmt.removeKey(MediaFormat.KEY_LOW_LATENCY);
                            if(pass==2){
                                fmt.removeKey(MediaFormat.KEY_OPERATING_RATE);
                                fmt.removeKey(MediaFormat.KEY_PRIORITY);
                            }
                            trial=MediaCodec.createByCodecName(candidate.getName());
                            trial.configure(fmt,surface,null,0);trial.start();
                            codec=trial;latency=ll;break;
                        }catch(RuntimeException|IOException unsupported){
                            if(trial!=null)try{trial.release();}catch(RuntimeException ignored){}
                        }
                    }
                }
                if(codec==null)throw new IOException("设备无法解码当前画面，请降低分辨率或帧率。");
                codec.setVideoScalingMode(MediaCodec.VIDEO_SCALING_MODE_SCALE_TO_FIT);
                drain=new Thread(this::output,"surface-output");drain.start();
            }
            void queue(byte[] data,int len,int seq) throws IOException {
                int n=codec.dequeueInputBuffer(1000000);
                if(n<0)throw new IOException("解码器未响应");
                ByteBuffer b=codec.getInputBuffer(n);
                b.clear();b.put(data,0,len);
                codec.queueInputBuffer(n,0,len,seq*step,seq==0?MediaCodec.BUFFER_FLAG_CODEC_CONFIG:0);
            }
            void output(){
                MediaCodec.BufferInfo meta=new MediaCodec.BufferInfo();
                long nextReport=0;
                try{
                    while(!closed && !stopped && target==bound){
                        int n=codec.dequeueOutputBuffer(meta,10000);
                        if(n<0)continue;
                        boolean render;
                        synchronized(Session.this){
                            render=!closed && target==bound && bound.surface.isValid();
                            codec.releaseOutputBuffer(n,render);
                            if(render && !playing){
                                playing=true;
                                ui(()->{if(target==bound){title.setVisibility(View.GONE);video.setKeepScreenOn(true);}});
                            }
                        }
                        if(!render)continue;
                        reply((int)(meta.presentationTimeUs/step));
                        if(SystemClock.uptimeMillis()>=nextReport){
                            nextReport=SystemClock.uptimeMillis()+750;
                            Display display=video.getDisplay();
                            if(display!=null)reply(-Math.round(display.getRefreshRate()));
                        }
                    }
                }catch(Exception ex){
                    if(!stopped && !closed && target==bound){failure=ex.toString();closeSockets();}
                }
            }
            void close(){
                closed=true;
                if(drain!=null)try{drain.join(500);}catch(InterruptedException ignored){}
                if(codec!=null)try{codec.release();}catch(Exception ignored){}
            }
        }
        void releaseDecoder(){
            if(decoder!=null){decoder.close();decoder=null;}
        }
        boolean keyFrame(byte[] data,int len){
            for(int i=2;i+1<len;i++)
                if(data[i]==1 && data[i-1]==0 && data[i-2]==0 && (data[i+1]&31)==5)return true;
            return false;
        }
        void frame(byte[] data,int len,int seq) throws Exception {
            if(seq==0)config=Arrays.copyOf(data,len);
            Target current=target;
            if(decoder!=null && decoder.bound!=current)releaseDecoder();
            if(current==null){if(seq>0)reply(seq);return;}
            try{
                if(decoder==null){
                    if(config==null || seq==0)return;
                    if(!keyFrame(data,len)){reply(seq);return;}
                    decoder=new Decoder(current);decoder.open();decoder.queue(config,config.length,0);
                }
                decoder.queue(data,len,seq);
            }catch(Exception error){
                if(current==target)throw error;
                releaseDecoder();if(seq>0)reply(seq);
            }
        }
        public void run(){
            try{
                server=new LocalServerSocket("usbdisplay."+key);
                if(stopped)return;
                socket=server.accept();
                server.close();server=null;
                if(stopped)return;
                int uid=socket.getPeerCredentials().getUid();
                if(uid!=2000 && uid!=0)throw new IOException("需要通过已授权的调试连接");
                socket.setSoTimeout(12000);
                DataInputStream in=new DataInputStream(socket.getInputStream());
                out=new DataOutputStream(socket.getOutputStream());
                out.writeBytes(key);
                if(in.readInt()!=0x55445031)throw new IOException("客户端版本不兼容");
                w=in.readInt();h=in.readInt();fps=in.readInt();
                if(fps!=120 && fps!=90 && fps!=60 && fps!=30)throw new IOException("帧率无效");
                step=Math.round(1000000.0/fps);
                if(w<16||h<16||w>4096||h>4096)throw new IOException("画面尺寸无效");
                Target initial=target;
                if(initial==null)throw new IOException("请在投屏连接建立后再切换应用");
                ui(()->{
                    if(keep)info.remember(getIntent().getStringExtra("wifiEndpoint"));
                    width=w;height=h;fit();requestMode(Math.max(fps,60),initial.surface);
                    if(keep)try{
                        startForegroundService(new Intent(Main.this,ConnectionService.class));
                    }catch(RuntimeException e){
                        android.util.Log.w("USBDisplay","Background service unavailable",e);
                    }
                });
                decoder=new Decoder(initial);decoder.open();
                if(playAudio&&!stopped)try{
                    audio=new AudioSink(key);audio.visible(target!=null);
                    if(stopped)audio.cancel();else audio.start();
                }catch(IOException e){android.util.Log.w("USBDisplay","Audio unavailable");}
                out.writeBytes("READY "+decoder.codec.getName()+" "+(decoder.latency?"LL":"normal")+
                    (audio!=null?" AUDIO1":"")+(keep?" BG1":"")+(allowInput?" TOUCH1":"")+"\n");
                synchronized(this){
                    if(stopped)return;
                    if(allowInput||keep){
                        touch=new TouchWire(out,this::closeSockets);
                        touch.start();
                        if(target!=initial)touch.visibility(target!=null,allowInput);
                    }
                    connected=true;
                }
                // A background app can be suspended for longer than the
                // handshake timeout. The ADB socket still signals EOF on close.
                if(keep)socket.setSoTimeout(0);
                byte[] buf=new byte[4194304];
                while(!stopped){
                    int len=in.readInt(),seq=in.readInt();
                    if(len==0)break;
                    if(keep && len==-1 && seq==0){
                        if(decoder!=null && decoder.bound!=target)releaseDecoder();
                        reply(-1003);continue;
                    }
                    if(len<0||len>buf.length)throw new IOException("视频帧长度异常");
                    in.readFully(buf,0,len);
                    frame(buf,len,seq);
                }
            }catch(Exception e){
                if(!stopped && !(e instanceof EOFException) && failure==null)failure=e.toString();
            }finally{
                cancel();releaseDecoder();
                ui(()->{
                    session=null;stopService(new Intent(Main.this,ConnectionService.class));
                    getIntent().removeExtra("session");setDirection();
                    if(failure!=null)status("投屏中断\n"+failure+"\n请在电脑端重新开始");
                    else if(foreground){video.setKeepScreenOn(false);start();}
                    else finish();
                });
            }
        }
    }
}
