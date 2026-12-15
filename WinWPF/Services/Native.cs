using Microsoft.Win32.SafeHandles;
namespace WinWPF.Services;

[StructLayout(LayoutKind.Sequential)]
internal struct Bounds {public int Left,Top,Right,Bottom;}
[StructLayout(LayoutKind.Sequential)]
internal struct Primitive { public int Kind;public float X,Y,U,V,Stroke;public uint Color; }

internal static partial class Native
{
    const string Dll="WinDXDLL.dll";
    [DllImport(Dll)] static extern int WD_List([Out] nint[] items,int capacity);
    [DllImport(Dll,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int WD_Info(nint hwnd,out uint pid,out Bounds rect,StringBuilder text,int capacity);
    [DllImport(Dll)] internal static extern int WD_Capture(nint hwnd,uint pid,[Out] byte[] pixels,int maxW,int maxH,out int width,out int height);
    [DllImport(Dll)] internal static extern int WD_Window(nint hwnd,uint pid,int action);
    [DllImport(Dll)] internal static extern int WD_Create(out nint canvas,out int hardware);
    [DllImport(Dll)] internal static extern void WD_Destroy(nint canvas);
    [DllImport(Dll)] internal static extern int WD_Render(Drawing canvas,int w,int h,Primitive[] shapes,int n,[Out] byte[] output,int size);

    public static Source? Inspect(nint h,out Bounds bounds){
        var title=new StringBuilder(512);
        return WD_Info(h,out uint pid,out bounds,title,title.Capacity)!=0 ? new Source(h,pid,title.ToString()):null;
    }
    public static void Check(Source src){
        if(!src.Monitor && Inspect(src.Handle,out _)!=src)
            throw new UserNotice("대상 창이 변경되거나 닫혔습니다. 다시 선택하세요.");
    }
    public static Source[] Choices(){
        nint[] list=new nint[160];
        return list.Take(WD_List(list,list.Length)).Select(h=>Inspect(h,out _)).OfType<Source>()
            .OrderBy(x=>x.Title).Append(new Source(0,0,"전체 데스크톱")).ToArray();
    }
}

internal sealed class Drawing:SafeHandleZeroOrMinusOneIsInvalid
{
    public bool Hardware {get;}
    public Drawing():base(true){
        Marshal.ThrowExceptionForHR(Native.WD_Create(out var h,out int gpu));
        SetHandle(h);Hardware=gpu!=0;
    }
    protected override bool ReleaseHandle(){Native.WD_Destroy(handle);return true;}
    static Primitive ConvertShape(Figure f){
        int k=f.Kind switch{"box"=>0,"ellipse"=>1,"line"=>2,"arrow"=>3,"fill"=>4,_=>-1};
        var c=f.Color?.TrimStart('#');
        if(k<0 || c==null || c.Length is not (6 or 8) ||
           !uint.TryParse(c,System.Globalization.NumberStyles.HexNumber,null,out uint argb) ||
           !new[]{f.X1,f.Y1,f.X2,f.Y2}.All(v=>v>=0&&v<=1) || !(f.Stroke>=1&&f.Stroke<=24))
            throw new UserNotice("도형·좌표·색상 값을 확인하세요.");
        return new Primitive{Kind=k,X=f.X1,Y=f.Y1,U=f.X2,V=f.Y2,Stroke=f.Stroke,Color=c.Length==6?argb|0xff000000:argb};
    }
    public BitmapSource Render(Figure[] fig,int w,int h){
        if(fig.Length is <1 or >64 || w<1 || h<1 || w>2048 || h>2048)throw new UserNotice("그림 범위를 확인하세요.");
        var shapes=fig.Select(ConvertShape).ToArray();var bytes=new byte[w*h*4];
        Marshal.ThrowExceptionForHR(Native.WD_Render(this,w,h,shapes,shapes.Length,bytes,bytes.Length));
        var img=BitmapSource.Create(w,h,96,96,PixelFormats.Pbgra32,null,bytes,w*4);
        img.Freeze();return img;
    }
}
