namespace WinWPF.Services;

[StructLayout(LayoutKind.Sequential)]
internal struct MouseTarget {
    public nint Window;
    public uint Pid;
    public Bounds Bounds;
    public int X,Y;
}

internal static partial class Native
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate int Permission();
    [DllImport(Dll,ExactSpelling=true,CharSet=CharSet.Unicode)]
    internal static extern int WD_Icon(string name,out MouseTarget target);
    [DllImport(Dll)] internal static extern int WD_Point(nint root,uint pid,int x,int y,out MouseTarget hit);
    [DllImport(Dll,EntryPoint="WD_Click",ExactSpelling=true,CharSet=CharSet.Unicode)]
    static extern int ClickNative(in MouseTarget expected,int count,string? iconName,Permission valid);
    [DllImport(Dll)] static extern void WD_ClickTiming(out long start,out long end);
    internal static int WD_Click(in MouseTarget expected,int count,string? iconName,Permission valid){
        var trace=Timing.Current;
        long from=Timing.Now;
        int result=ClickNative(expected,count,iconName,valid);
        if(trace!=null){
            long to=Timing.Now,apiStart=0,apiEnd=0;
            try{WD_ClickTiming(out apiStart,out apiEnd);}catch(EntryPointNotFoundException){}
            trace.Click(from,to,apiStart,apiEnd,result!=0,count==1?"DLL 클릭 검사":"DLL 더블클릭 검사");
        }
        return result;
    }
    [DllImport(Dll)] internal static extern int WD_Raise(nint hwnd,uint pid);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    internal static Bounds VirtualScreen(){
        int x=GetSystemMetrics(76), y=GetSystemMetrics(77);
        return new(){Left=x,Top=y,Right=x+GetSystemMetrics(78),Bottom=y+GetSystemMetrics(79)};
    }
}

internal sealed record PointerPlan(MouseTarget Hit,int Count,Bounds Screen,Int32Rect Patch,byte[] Pixels)
{
    internal static (int X,int Y) Physical(Bounds r,double x,double y){
        if(!(x>=0 && x<=1 && y>=0 && y<=1) || r.Right<=r.Left || r.Bottom<=r.Top)
            throw new UserNotice("클릭 위치가 화면 밖입니다.");
        return (r.Left+(int)Math.Round(x*(r.Right-r.Left-1)),r.Top+(int)Math.Round(y*(r.Bottom-r.Top-1)));
    }
    static byte[] Sample(BitmapSource image,Int32Rect patch){
        var pixels=new byte[patch.Width*patch.Height*4];
        image.CopyPixels(patch,pixels,patch.Width*4,0);
        return pixels;
    }
    internal static PointerPlan Prepare(Frame view,Source window,double x,double y,int count){
        if(window.Monitor || view.Desktop is not Bounds screen || !view.Source.Monitor ||
           !screen.Equals(Native.VirtualScreen()) || count is not (1 or 2))
            throw new UserNotice("공유 화면이 바뀌었습니다. 클릭을 취소했습니다.");
        Native.Check(window);
        var (px,py)=Physical(screen,x,y);
        if(Native.WD_Point(window.Handle,window.Pid,px,py,out var hit)==0)
            throw new UserNotice("지정한 위치에 해당 창이 보이지 않아 클릭하지 않았습니다.");
        var image=view.Image;
        int ix=(int)Math.Round(x*(image.PixelWidth-1)),iy=(int)Math.Round(y*(image.PixelHeight-1));
        var patch=new Int32Rect(Math.Clamp(ix-12,0,image.PixelWidth-25),Math.Clamp(iy-12,0,image.PixelHeight-25),25,25);
        return new(hit,count,screen,patch,Sample(image,patch));
    }
    internal void Click(Source window,Frame latest,Func<bool> valid){
        Native.Check(window);
        if(!latest.Source.Monitor || latest.Desktop is not Bounds b || !b.Equals(Screen) ||
           !b.Equals(Native.VirtualScreen()) || !Sample(latest.Image,Patch).AsSpan().SequenceEqual(Pixels) ||
           !valid() || Native.WD_Click(Hit,Count,null,()=>valid()?1:0)==0)
            throw new UserNotice("대상이나 권한이 바뀌어 클릭을 중단했습니다.");
    }
}
