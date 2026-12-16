using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace WinWPF.Services;

internal sealed class FrameOcr
{
    OcrEngine? engine;

    // Called on a worker with the frozen BGRA pixels published by CaptureService.
    internal async Task<Line[]> Read(BitmapSource image,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        engine??=OcrEngine.TryCreateFromLanguage(new Language("ko"))??OcrEngine.TryCreateFromUserProfileLanguages();
        if(engine==null)throw new UserNotice("Windows에서 사용할 수 있는 문자 인식 언어가 없습니다.");

        int w=image.PixelWidth,h=image.PixelHeight;
        var pixels=new byte[w*h*4];
        image.CopyPixels(pixels,w*4,0);
        using var writer=new DataWriter();
        writer.WriteBytes(pixels);
        using var bitmap=SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(),BitmapPixelFormat.Bgra8,w,h,BitmapAlphaMode.Ignore);
        ct.ThrowIfCancellationRequested();
        var result=await engine.RecognizeAsync(bitmap).AsTask(ct);
        var lines=new List<Line>();
        foreach(var line in result.Lines.Take(300)){
            ct.ThrowIfCancellationRequested();
            if(Normalize(line.Text,line.Words.Select(word=>word.BoundingRect),w,h) is {} normalized)
                lines.Add(normalized);
        }
        return lines.ToArray();
    }

    internal static Line? Normalize(string text,IEnumerable<Windows.Foundation.Rect> words,int w,int h){
        double left=w,top=h,right=0,bottom=0;
        foreach(var box in words){
            left=Math.Min(left,box.Left);top=Math.Min(top,box.Top);
            right=Math.Max(right,box.Right);bottom=Math.Max(bottom,box.Bottom);
        }
        left=Math.Max(0,left);top=Math.Max(0,top);
        right=Math.Min(w,right);bottom=Math.Min(h,bottom);
        if(!(left<right&&top<bottom)||string.IsNullOrWhiteSpace(text))return null;
        return new Line(text,left/w,top/h,(right-left)/w,(bottom-top)/h);
    }
}
