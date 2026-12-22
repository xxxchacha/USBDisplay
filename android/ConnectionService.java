package local.usbdisplay.pad;

import android.app.*;
import android.content.Intent;
import android.os.IBinder;

// Keep only the current, user-started PC connection alive while its activity
// is hidden. No boot receiver, no automatic restart, no network listener.
public final class ConnectionService extends Service {
    private static final String CHANNEL="pc_connection";
    @Override public void onCreate(){
        super.onCreate();
        NotificationManager nm=getSystemService(NotificationManager.class);
        nm.createNotificationChannel(new NotificationChannel(CHANNEL,"电脑投屏连接",NotificationManager.IMPORTANCE_LOW));
        Intent back=new Intent(this,Main.class).setAction(Intent.ACTION_MAIN)
           .addCategory(Intent.CATEGORY_LAUNCHER).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK|Intent.FLAG_ACTIVITY_SINGLE_TOP);
        PendingIntent open=PendingIntent.getActivity(this,0,back,PendingIntent.FLAG_IMMUTABLE|PendingIntent.FLAG_UPDATE_CURRENT);
        Notification notice=new Notification.Builder(this,CHANNEL)
           .setSmallIcon(android.R.drawable.ic_menu_view)
           .setContentTitle("USBDisplay 已连接电脑")
           .setContentText("点按返回投屏，切到后台时暂停画面。")
           .setContentIntent(open).setOngoing(true).setOnlyAlertOnce(true).build();
        startForeground(7,notice);
    }
    @Override public int onStartCommand(Intent intent,int flags,int id){return START_NOT_STICKY;}
    @Override public IBinder onBind(Intent intent){return null;}
}
