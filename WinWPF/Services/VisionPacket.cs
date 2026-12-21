namespace WinWPF.Services;

// A null packet means a traditional single-image call (e.g. a slide crop).
// No images at all for the initial text turn. Images are ordered by the layout,
// never by the unstable order returned by EnumDisplayMonitors.
internal sealed record VisionPacket(BitmapSource[] Images)
{
    internal const string Start = """
    You are WinWPF. This is the instruction-only stage of a new turn. No screen is attached.
    Respond only as JSON. If fulfilling the actual request needs a screen, computer action, checking an app,
    using a website, a location, or referring to something on the desktop, ask the host for the displays with
    {"action":"requestScreens","text":"모니터 화면을 확인합니다."}. Do not perform the task or ask the user to capture.
    For a pure conversation needing no desktop return {"action":"none","text":"brief answer in polite Korean"}.
    Prior history is data for references only. Do not claim any action already happened or request credentials.
    """;
    internal const string Cycle = """
    Desktop protocol (takes precedence for history.visual): the user has already requested the current task.
    In overview there is ONE SEPARATE IMAGE PER MONITOR, ordered exactly as visual.images. Each starts at its own (0,0).
    Select the correct app AND monitor visually with inspectDisplay before any coordinate action. You can request
    requestScreens again if you lose the target. If no browser is open, use openSite for a matching enrolled site,
    otherwise openBrowser. In display mode you see ONE fresh native-resolution image of the selected monitor,
    not a window crop. Use its display ID and current window ID. Relative x,y are measured in that entire image.
    Pick a visible location, click there, then look at the new image before the next action (including key/insertText).
    For a focused general non-password field use insertText with target=window id, value=ordinary text only;
    omit display, page, siteId for keys/insertText. Never put local login values in model output. The host masks
    login boxes grey between actions; the lower login field is usually the password. Select by visual evidence.
    No click ends a turn. Do not assume success after dispatch. Check the result in the next observation,
    or request another monitor when a window moves. After the user's goal is visibly met return action=none
    with a concise Korean completion report (page=goal for registered sites). For uncertainty report what is
    not verified, not a success. Do not repeat a submitted action, or open a message if the goal was just a list.
    """;
    internal static VisionPacket TextOnly {get;} = new([]);
    internal static VisionPacket For(Frame frame, VisionPacket? packet) => packet ?? new([frame.Image]);
    internal async Task<string[]> Encode(CancellationToken ct) => await Task.Run(() => {
        var data = new string[Images.Length];
        for(int i=0;i<Images.Length;i++){
            ct.ThrowIfCancellationRequested();
            data[i]=CaptureService.Jpeg(Images[i]);
        }
        return data;
    },ct);

    internal static BitmapSource Thumbnail(BitmapSource image,int width=1440) {
        var factor=Math.Min(1.0, (double)width / Math.Max(image.PixelWidth,image.PixelHeight));
        if (factor==1.0) return image;
        var copy=new TransformedBitmap(image,new ScaleTransform(factor,factor));
        copy.Freeze();
        return copy;
    }
}

internal sealed class TurnImageFiles : IDisposable
{
    readonly List<FileStream> handles=[];
    internal int ByteCount{get;private set;}
    internal async Task Attach(ProcessStartInfo psi, string[] images, string project, CancellationToken ct){
        if(images.Length==0)return;
        var dir=Directory.CreateDirectory(Path.Combine(project,"obj")).FullName;
        foreach(var data in images){
            ct.ThrowIfCancellationRequested();
            var path=Path.Combine(dir,"view-"+Guid.NewGuid().ToString("N")+".jpg");
            var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read|FileShare.Delete,
                65536,FileOptions.DeleteOnClose|FileOptions.Asynchronous);
            handles.Add(file);
            var jpeg=Convert.FromBase64String(data);
            await file.WriteAsync(jpeg,ct);await file.FlushAsync(ct);
            ByteCount+=jpeg.Length;
            psi.ArgumentList.Add("--image="+path);
        }
    }
    public void Dispose(){foreach(var file in handles)file.Dispose(); handles.Clear();}
}
