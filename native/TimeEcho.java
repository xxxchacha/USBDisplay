/** Exchange only monotonic timestamps. Stop immediately when the ADB pipe closes. */
public final class TimeEcho {
    public static void main(String[] args) throws Exception {
        // Some Windows ADB builds translate every LF to CR LF, including in
        // raw binary integers. Use numbered ASCII lines so a newline is safe.
        System.out.println("UDCLOCK1");
        System.out.flush();
        int seq=0;
        while(System.in.read()==1){
            long now=System.nanoTime();
            System.out.println((++seq)+" "+now);
            System.out.flush();
        }
    }
}
