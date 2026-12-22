package local.usbdisplay.pad;

import android.view.MotionEvent;
import android.view.View;
import java.io.DataOutputStream;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.util.ArrayDeque;

// A complete snapshot allows Windows to identify each contact by ID even if
// pointer indices change. UI events never write to the USB socket directly.
final class TouchWire extends Thread {
    private final DataOutputStream output;
    private final Runnable disconnect;
    private final ArrayDeque<byte[]> queue=new ArrayDeque<>();
    private boolean done,ignore,moveLast;
    private final ArrayDeque<Integer> states=new ArrayDeque<>();
    synchronized void visibility(boolean visible,boolean remote){
        if(done)return;
        if(remote)cancelTouches();
        states.add(visible?-1002:-1001);
        notifyAll();
    }
    private static final byte[] CANCEL=ByteBuffer.allocate(8).putInt(-1000).putInt(-1).array();
    TouchWire(DataOutputStream out,Runnable onFailure){
        super("touch-output");
        output=out;disconnect=onFailure;
    }
    private static int coordinate(float value,int size){
        return Math.max(0,Math.min(65535,Math.round(value*65535f/Math.max(1,size-1))));
    }
    private byte[] packet(View view,MotionEvent e,int skip){
        int n=e.getPointerCount()-(skip<0?0:1);
        ByteBuffer b=ByteBuffer.allocate(8+12*n).putInt(-1000).putInt(n);
        for(int i=0;i<e.getPointerCount();i++)if(i!=skip){
            b.putInt(e.getPointerId(i)+1);
            b.putInt(coordinate(e.getX(i),view.getWidth()));
            b.putInt(coordinate(e.getY(i),view.getHeight()));
        }
        return b.array();
    }
    synchronized void cancelTouches(){
        if(done)return;
        queue.clear();queue.add(CANCEL);ignore=true;moveLast=false;notifyAll();
    }
    synchronized void event(View view,MotionEvent e){
        if(done)return;
        int a=e.getActionMasked();
        if(a==MotionEvent.ACTION_DOWN)ignore=false;
        if(ignore)return;
        if(a==MotionEvent.ACTION_CANCEL || e.getPointerCount()>10 || queue.size()>48){
            cancelTouches();return;
        }
        boolean move=a==MotionEvent.ACTION_MOVE;
        boolean up=a==MotionEvent.ACTION_UP || a==MotionEvent.ACTION_POINTER_UP;
        if(!move&&!up&&a!=MotionEvent.ACTION_DOWN&&a!=MotionEvent.ACTION_POINTER_DOWN)return;
        if(move && moveLast && !queue.isEmpty())queue.removeLast();
        queue.add(packet(view,e,-1));
        if(up)queue.add(packet(view,e,e.getActionIndex()));
        moveLast=move;
        notifyAll();
    }
    synchronized void shutdown(){done=true;queue.clear();notifyAll();}
    public void run(){
        byte[] held=null;
        try{
            for(;;){
                byte[] b;
                synchronized(this){
                    while(!done && queue.isEmpty() && states.isEmpty()){
                        if(held==null)wait();
                        else {wait(55);break;}
                    }
                    if(done)return;
                    if(!states.isEmpty()){
                        b=ByteBuffer.allocate(4).putInt(states.removeFirst()).array();
                    }else b=queue.isEmpty()?held:queue.removeFirst();
                }
                if(b==null)continue;
                held=b.length>8?b:null;
                synchronized(output){output.write(b);}
            }
        }catch(InterruptedException ex){Thread.currentThread().interrupt();}
        catch(IOException ex){disconnect.run();}
    }
}
