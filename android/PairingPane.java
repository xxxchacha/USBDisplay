package local.usbdisplay.pad;

import android.app.Activity;
import android.content.*;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.*;
import android.net.nsd.*;
import android.os.*;
import android.provider.Settings;
import android.view.*;
import android.widget.*;
import java.net.Inet4Address;
import java.util.ArrayDeque;
import java.util.HashSet;
import java.util.Set;

// Only show services whose resolved address is a Wi-Fi address of this tablet.
// Pairing codes live entirely in Android Settings, never in this process.
final class PairingPane extends ScrollView {
    private static final String CONNECT="_adb-tls-connect._tcp.";
    private static final String PAIR="_adb-tls-pairing._tcp.";
    private final Activity owner;
    private final NsdManager manager;
    private final Handler main=new Handler(Looper.getMainLooper());
    private final TextView endpoint,pairing,caption;
    private final Set<String> present=new HashSet<>();
    private final ArrayDeque<NsdServiceInfo> pending=new ArrayDeque<>();
    private Search connections,pairs;
    private boolean resolving;
    private String ip="",port="",pairPort="",connectName="",pairName="";
    private final Runnable timeout=this::end;
    private final SharedPreferences history;
    private int dp(int n){return Math.round(n*getResources().getDisplayMetrics().density);}
    private TextView row(LinearLayout root,String text,int size,int color,boolean bold,int margin){
        TextView v=new TextView(owner);
        v.setText(text);v.setTextColor(color);v.setTextSize(size);
        if(bold)v.setTypeface(Typeface.DEFAULT_BOLD);
        LinearLayout.LayoutParams p=new LinearLayout.LayoutParams(-1,-2);
        p.topMargin=dp(margin);root.addView(v,p);return v;
    }
    private Button button(String title,boolean filled){
        Button b=new Button(owner);b.setText(title);b.setAllCaps(false);
        b.setTextColor(filled?0xff082c35:0xffd8f7ee);b.setTextSize(16);
        GradientDrawable bg=new GradientDrawable();bg.setCornerRadius(dp(12));
        bg.setColor(filled?0xff60e2c6:0xff244557);b.setBackground(bg);
        return b;
    }
    PairingPane(Activity activity){
        super(activity);owner=activity;manager=owner.getSystemService(NsdManager.class);
        history=owner.getSharedPreferences("wifi",Context.MODE_PRIVATE);
        setFillViewport(true);setBackgroundColor(0xff0c1c2c);
        LinearLayout outer=new LinearLayout(owner);outer.setGravity(Gravity.CENTER);
        outer.setPadding(dp(20),dp(40),dp(20),dp(36));addView(outer,new LayoutParams(-1,-2));
        boolean narrow=getResources().getConfiguration().smallestScreenWidthDp<540;
        LinearLayout box=new LinearLayout(owner);box.setOrientation(LinearLayout.VERTICAL);
        int inset=dp(narrow?16:28);box.setPadding(inset,dp(22),inset,dp(24));
        GradientDrawable bg=new GradientDrawable();bg.setCornerRadius(dp(24));bg.setColor(0xff142e40);box.setBackground(bg);
        outer.addView(box,new LinearLayout.LayoutParams(-1,-2));
        outer.addOnLayoutChangeListener((v,l,t,r,b,ol,ot,or,ob)->{
            int width=Math.max(1,Math.min(dp(640),r-l-dp(40)));
            if(box.getLayoutParams().width!=width){
                box.setLayoutParams(new LinearLayout.LayoutParams(width,-2));
            }
        });
        String model=Build.MODEL;String brand=Build.BRAND;
        if(!model.regionMatches(true,0,brand,0,brand.length()))model=brand+" "+model;
        row(box,"USBDisplay     /     "+model,16,0xff61dfc2,true,0);
        row(box,"连接到电脑",28,0xffffffff,true,9);
        row(box,"电脑端选择 USB 数据线，或在同一局域网内点击「Wi-Fi 连接」。",15,0xffbfd4df,false,8);
        row(box,"IP 地址和连接端口",15,0xff9cbfcc,true,23);
        endpoint=row(box,"正在获取本机地址…",narrow?20:25,0xffffffff,true,5);
        endpoint.setTextIsSelectable(true);
        caption=row(box,"",14,0xffbfd4df,false,4);
        row(box,"首次配对",15,0xff9cbfcc,true,22);
        pairing=row(box,"配对端口和 6 位配对码",19,0xffffffff,true,5);
        row(box,"在开发者选项中点「无线调试」这一行，再点「使用配对码配对设备」。将弹窗中的端口和 6 位码填到电脑上。已配对可跳过。",15,0xffbfd4df,false,7);
        LinearLayout actions=new LinearLayout(owner);
        LinearLayout.LayoutParams buttons=new LinearLayout.LayoutParams(-1,dp(50));buttons.topMargin=dp(21);
        box.addView(actions,buttons);
        Button settings=button("打开开发者选项查看配对码",true),refresh=button("刷新地址",false);
        if(narrow){
            actions.setOrientation(LinearLayout.VERTICAL);buttons.height=dp(108);
            actions.addView(settings,new LinearLayout.LayoutParams(-1,dp(50)));
            LinearLayout.LayoutParams second=new LinearLayout.LayoutParams(-1,dp(48));second.topMargin=dp(10);
            actions.addView(refresh,second);
        }else{
        actions.addView(settings,new LinearLayout.LayoutParams(0,-1,2.5f));
        LinearLayout.LayoutParams side=new LinearLayout.LayoutParams(0,-1,1f);side.leftMargin=dp(12);
        actions.addView(refresh,side);
        }
        settings.setOnClickListener(v->{
            try{
                Intent intent=new Intent(Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS);
                intent.putExtra(":settings:fragment_args_key","toggle_adb_wireless");
                owner.startActivity(intent);
            }catch(ActivityNotFoundException|SecurityException e){
                Toast.makeText(owner,"请在系统设置中搜索「无线调试」",Toast.LENGTH_LONG).show();
            }
        });
        refresh.setOnClickListener(v->{end();begin();});
    }
    private String localIp(){
        try{
            ConnectivityManager cm=owner.getSystemService(ConnectivityManager.class);
            for(Network n:cm.getAllNetworks()){
                NetworkCapabilities c=cm.getNetworkCapabilities(n);
                LinkProperties p=cm.getLinkProperties(n);
                if(c==null || p==null || !c.hasTransport(NetworkCapabilities.TRANSPORT_WIFI))continue;
                for(LinkAddress a:p.getLinkAddresses())if(a.getAddress() instanceof Inet4Address)
                    return a.getAddress().getHostAddress();
            }
        }catch(RuntimeException ignored){}
        return "";
    }
    void remember(String address){
        if(address!=null && address.matches("[0-9.]{7,15}:[0-9]{1,5}") && address.startsWith(localIp()+":"))
            history.edit().putString("last",address).apply();
    }
    private void render(){
        String previous=history.getString("last","");
        boolean haveLast=!ip.isEmpty() && previous.startsWith(ip+":");
        if(ip.isEmpty()){
            endpoint.setText("请连接 Wi-Fi");caption.setText("使用 USB 数据线投屏时无需无线配对。");
        }else if(!port.isEmpty()){
            endpoint.setText(ip+":"+port);caption.setText("已发现本机无线调试服务。请填入电脑的第一栏。");
        }else if(haveLast){
            endpoint.setText(previous);caption.setText("上次连接地址。请在「无线调试」主页核对当前端口。");
        }else{
            endpoint.setText(ip);caption.setText("连接端口请查看「无线调试」主页的「IP 地址和端口」。");
        }
        pairing.setText(pairPort.isEmpty()?"配对端口和 6 位配对码":"配对端口  "+pairPort+"     ·     6 位码见系统弹窗");
    }
    void begin(){
        String current=localIp();
        if(connections!=null && !current.equals(ip))end();
        ip=current;render();
        if(ip.isEmpty()||manager==null)return;
        if(connections==null){
            connections=new Search(CONNECT);pairs=new Search(PAIR);
            connections.start();pairs.start();
        }
        main.removeCallbacks(timeout);main.postDelayed(timeout,180000);
    }
    void end(){
        main.removeCallbacks(timeout);
        if(connections!=null)connections.stop();
        if(pairs!=null)pairs.stop();
        connections=pairs=null;present.clear();pending.clear();
        port=pairPort=connectName=pairName="";
    }
    private final class Search implements NsdManager.DiscoveryListener {
        final String type;
        Search(String type){this.type=type;}
        void start(){try{manager.discoverServices(type,NsdManager.PROTOCOL_DNS_SD,this);}catch(RuntimeException ignored){}}
        void stop(){try{manager.stopServiceDiscovery(this);}catch(RuntimeException ignored){}}
        public void onStartDiscoveryFailed(String t,int e){}
        public void onStopDiscoveryFailed(String t,int e){}
        public void onDiscoveryStarted(String t){}
        public void onDiscoveryStopped(String t){}
        public void onServiceFound(NsdServiceInfo info){
            main.post(()->{
                if(this!=connections && this!=pairs)return;
                if(present.add(info.getServiceType()+info.getServiceName())){pending.add(info);next();}
            });
        }
        public void onServiceLost(NsdServiceInfo info){
            main.post(()->{
                if(this!=connections && this!=pairs)return;
                String id=info.getServiceType()+info.getServiceName();present.remove(id);
                if(id.equals(connectName))port=connectName="";
                if(id.equals(pairName))pairPort=pairName="";
                render();
            });
        }
    }
    private void next(){
        if(resolving || pending.isEmpty() || connections==null)return;
        NsdServiceInfo item=pending.removeFirst();
        String id=item.getServiceType()+item.getServiceName();
        resolving=true;
        try{
            manager.resolveService(item,new NsdManager.ResolveListener(){
                public void onResolveFailed(NsdServiceInfo info,int error){main.post(()->{resolving=false;next();});}
                public void onServiceResolved(NsdServiceInfo info){
                    main.post(()->{
                        if(present.contains(id)&&info.getHost()!=null&&ip.equals(info.getHost().getHostAddress())&&info.getPort()>0){
                            if(item.getServiceType().contains("_adb-tls-pairing")){
                                pairName=id;pairPort=Integer.toString(info.getPort());
                            }else if(item.getServiceType().contains("_adb-tls-connect")){
                                connectName=id;port=Integer.toString(info.getPort());
                            }
                            render();
                        }
                        resolving=false;next();
                    });
                }
            });
        }catch(RuntimeException ignored){resolving=false;main.post(this::next);}
    }
}
