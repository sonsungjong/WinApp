namespace WinWPF.Services;

internal sealed class CaptureService
{
    private readonly SemaphoreSlim single=new(1,1);
    long sequence;
    public async Task<Frame> Capture(Source src,CancellationToken ct){
        var start=Timing.Now;
        await single.WaitAsync(ct);
        try{
            Native.Check(src);
            int mw=src.Monitor?3840:1536,mh=src.Monitor?1440:960;
            Bounds? layout=src.Monitor?Native.VirtualScreen():null;
            var bytes=new byte[mw*mh*4];var at=DateTimeOffset.UtcNow;
            Marshal.ThrowExceptionForHR(Native.WD_Capture(src.Handle,src.Pid,bytes,mw,mh,out var w,out var h));
            ct.ThrowIfCancellationRequested();Native.Check(src);
            var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bytes,w*4);image.Freeze();
            ct.ThrowIfCancellationRequested();Native.Check(src);
            if(layout.HasValue&&!layout.Value.Equals(Native.VirtualScreen()))throw new UserNotice("모니터 배치가 변경됐습니다.");
            return new Frame(Interlocked.Increment(ref sequence),at,src,image,[],layout,Timing.Ms(Timing.Now-start));
        }finally{single.Release();}
    }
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
