using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using Windows.Globalization;
using BitmapDecoder=Windows.Graphics.Imaging.BitmapDecoder;
namespace WinWPF.Services;

internal sealed class CaptureService
{
    private readonly SemaphoreSlim single=new(1,1);
    private OcrEngine? engine;
    long sequence;
    public async Task<Frame> Capture(Source src,CancellationToken ct,bool useOcr=false){
        await single.WaitAsync(ct);
        try{
            Native.Check(src);
            int mw=src.Monitor?3840:1536,mh=src.Monitor?1440:960;
            Bounds? layout=src.Monitor?Native.VirtualScreen():null;
            var bytes=new byte[mw*mh*4];var at=DateTimeOffset.UtcNow;
            Marshal.ThrowExceptionForHR(Native.WD_Capture(src.Handle,src.Pid,bytes,mw,mh,out var w,out var h));
            ct.ThrowIfCancellationRequested();Native.Check(src);
            var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bytes,w*4);image.Freeze();
            var lines=new List<Line>();
            if(useOcr)engine??=OcrEngine.TryCreateFromLanguage(new Language("ko"))??OcrEngine.TryCreateFromUserProfileLanguages();
            if(useOcr && engine!=null){
                using var writer=new DataWriter();writer.WriteBytes(bytes.AsSpan(0,w*h*4).ToArray());
                using var bmp=SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(),BitmapPixelFormat.Bgra8,w,h,BitmapAlphaMode.Ignore);
                var result=await engine.RecognizeAsync(bmp);
                foreach(var line in result.Lines.Take(300)){
                    if(line.Words.Count==0)continue;
                    var boxes=line.Words.Select(b=>b.BoundingRect).ToArray();
                    double x=boxes.Min(b=>b.Left),y=boxes.Min(b=>b.Top);
                    lines.Add(new Line(line.Text,x/w,y/h,(boxes.Max(b=>b.Right)-x)/w,(boxes.Max(b=>b.Bottom)-y)/h));
                }
            }
            ct.ThrowIfCancellationRequested();Native.Check(src);
            if(layout.HasValue&&!layout.Value.Equals(Native.VirtualScreen()))throw new UserNotice("모니터 배치가 변경됐습니다.");
            return new Frame(Interlocked.Increment(ref sequence),at,src,image,lines.ToArray(),layout);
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
