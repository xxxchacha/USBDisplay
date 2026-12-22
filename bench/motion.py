import screen as l
import time,tkinter as tk
def motion(x,y,w,h):
    root=tk.Tk()
    root.withdraw()
    root.overrideredirect(True)
    root.geometry(f'{w}x{h}+{x}+{y}')
    root.attributes('-topmost',True)
    can=tk.Canvas(root,width=w,height=h,bg='#0d2331',highlightthickness=0)
    can.pack()
    can.create_text(w//2,280,text="USBDisplay   /   120 Hz   连续运动测试",fill='white',font=('Microsoft YaHei UI',32))
    can.create_text(w//2,820,text="测试窗口将在 7 秒后关闭",fill='#94b9c4',font=('Microsoft YaHei UI',18))
    codes=[can.create_rectangle(160+i*160,720,320+i*160,738,fill='#182c3b',outline='') for i in range(10)]
    objects=[can.create_rectangle(0,0,10,10,fill=('#25c7b7' if j%5==0 else '#408294'),outline='') for j in range(27)]
    root.deiconify();root.update()
    assert root.winfo_rootx()==x and root.winfo_rooty()==y
    events={}
    try:
        start=l.now()+500
        for i in range(1,721):
            deadline=start+i*1000/120
            left=deadline-l.now()
            if left>1:time.sleep((left-.6)/1000)
            if l.now()>deadline+7:continue
            while l.now()<deadline:pass
            gray=i^(i>>1)
            for j,code in enumerate(codes): can.itemconfig(code,fill='#95c7cc' if gray&(1<<j) else '#182c3b')
            for j,obj in enumerate(objects):
                px=(j*60+i*8)%1620+145
                can.coords(obj,px,460-j%5*14,px+23,610+j%5*14)
            events[gray]=l.now()
            root.update()
        time.sleep(.3)
    finally:root.destroy()
    return events
