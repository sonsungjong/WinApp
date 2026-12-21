using System.Drawing.Imaging;
namespace WinWPF.Services;

internal sealed class CaptureService
{
    private readonly SemaphoreSlim single=new(1,1);
    long sequence;
    internal readonly LoginShield Shield=new();
    sealed class Hold(SemaphoreSlim gate):IDisposable{
        public void Dispose()=>gate.Release();
    }
    internal async Task<IDisposable> Pause(CancellationToken ct){
        await single.WaitAsync(ct).ConfigureAwait(false);
        return new Hold(single);
    }
    // Read the physical display directly. Cropping the scaled virtual overview
    // loses the small controls on portrait, high-DPI and very wide desktops.
    static byte[] Physical(PhysicalDisplay display){
        int w=display.Width,h=display.Height;
        using var bitmap=new System.Drawing.Bitmap(w,h,System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using(var dc=System.Drawing.Graphics.FromImage(bitmap))
            dc.CopyFromScreen(display.Area.Left,display.Area.Top,0,0,bitmap.Size);
        var data=bitmap.LockBits(new(0,0,w,h),ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        try{
            var result=new byte[checked(w*h*4)];
            if(data.Stride!=w*4)throw new ScreenChanged();
            Marshal.Copy(data.Scan0,result,0,result.Length);
            return result;
        }finally{bitmap.UnlockBits(data);}
    }
    public async Task<Frame> Capture(Source src,CancellationToken ct,DisplayPin? pin=null){
        var start=Timing.Now;
        await single.WaitAsync(ct);
        try{
            Native.Check(src);
            pin?.Check();
            var layout=src.Monitor?PhysicalDisplay.Layout():null;
            Bounds? desktop=src.Monitor?Native.VirtualScreen():null;
            var area=pin?.Display.Area??desktop??WindowArea(src);
            var masks=Shield.Regions();
            ct.ThrowIfCancellationRequested();
            var at=DateTimeOffset.UtcNow;
            int w,h;
            byte[] bytes;
            if(pin!=null){
                w=pin.Display.Width;h=pin.Display.Height;
                bytes=Physical(pin.Display);
            }else{
                int mw=src.Monitor?3840:1536,mh=src.Monitor?1440:960;
                bytes=new byte[mw*mh*4];
                Marshal.ThrowExceptionForHR(Native.WD_Capture(src.Handle,src.Pid,bytes,mw,mh,out w,out h));
            }
            ct.ThrowIfCancellationRequested();Native.Check(src);
            if(!src.Monitor&&!WindowArea(src).Equals(area))throw new ScreenChanged();
            if(layout!=null&&(!layout.SequenceEqual(PhysicalDisplay.Layout())||!desktop.Equals(Native.VirtualScreen())))throw new ScreenChanged();
            pin?.Check();
            // Only redacted pixels become a WPF bitmap (preview, OCR, bridge and both planners).
            LoginShield.Mask(bytes,w,h,area,masks,Shield.Regions());
            var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,bytes,w*4);image.Freeze();
            ct.ThrowIfCancellationRequested();Native.Check(src);
            return new Frame(Interlocked.Increment(ref sequence),at,src,image,[],desktop,Timing.Ms(Timing.Now-start),layout,pin,Shield.Protects(src));
        }finally{single.Release();}
    }
    // Request-time set: do not slice up a downscaled composite, or retain unmasked frames.
    internal async Task<VisionPacket> AcrossDisplays(Frame view, CancellationToken ct)
    {
        if(view.Layout is not { Length:>0 } layout || !view.Source.Monitor || view.Pin!=null)
            throw new ScreenChanged();
        using var held = await Pause(ct).ConfigureAwait(false);
        return await Task.Run(() => {
            if(!layout.SequenceEqual(PhysicalDisplay.Layout())) throw new ScreenChanged();
            var images=new List<BitmapSource>(layout.Length);
            foreach(var d in layout){
                ct.ThrowIfCancellationRequested();
                var masks=Shield.Regions();
                var raw=Physical(d);
                try{
                    LoginShield.Mask(raw,d.Width,d.Height,d.Area,masks,Shield.Regions());
                    var b=BitmapSource.Create(d.Width,d.Height,96,96,PixelFormats.Bgr32,null,raw,d.Width*4);
                    b.Freeze();
                    images.Add(VisionPacket.Thumbnail(b));
                }finally{Array.Clear(raw);}
            }
            if(!layout.SequenceEqual(PhysicalDisplay.Layout())) throw new ScreenChanged();
            ct.ThrowIfCancellationRequested();
            return new VisionPacket(images.ToArray());
        },ct).ConfigureAwait(false);
    }
    static Bounds WindowArea(Source src)=>Native.Inspect(src.Handle,out var r)==src?r:throw new ScreenChanged();
    public static string Preview(BitmapSource bitmap){
        for(int size=640;size>=80;size/=2){
            double ratio=Math.Min(1.0,(double)size/Math.Max(bitmap.PixelWidth,bitmap.PixelHeight));
            var reduced=new TransformedBitmap(bitmap,new ScaleTransform(ratio,ratio));
            var data=Jpeg(reduced);
            if(data.Length<=12500)return data;
        }
        throw new UserNotice("미리보기를 만들 수 없습니다.");
    }
    public static string Jpeg(BitmapSource bitmap){
        var encoder=new JpegBitmapEncoder{QualityLevel=78};encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var buffer=new MemoryStream();encoder.Save(buffer);return Convert.ToBase64String(buffer.ToArray());
    }
}
