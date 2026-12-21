global using System.IO;
global using System.Windows;
global using System.Windows.Media;
global using System.Windows.Media.Imaging;
global using System.Diagnostics;
global using System.Runtime.InteropServices;
global using System.Text;
global using System.Text.Json;
global using WinWPF.Models;
global using WinWPF.Services;
global using WinWPF.Services.Api;
global using WinWPF.ViewModels;
global using WinWPF.Views;
namespace WinWPF.Models;

public record Source(nint Handle,uint Pid,string Title){
    public bool Monitor=>Handle==0;
    public override string ToString()=>Title;
}
public record Line(string Text,double X,double Y,double Width,double Height);
internal record Frame(long Seq,DateTimeOffset At,Source Source,BitmapSource Image,Line[] Lines,Bounds? Desktop=null,double CaptureMs=0,
    PhysicalDisplay[]? Layout=null,DisplayPin? Pin=null,bool PrivateTitle=false){
    internal string PublicTitle=>PrivateTitle?"브라우저":Source.Title;
}
public record Figure(string Kind,float X1,float Y1,float X2,float Y2,float Stroke=4,string Color="#FF62E5CD");
public record Request(string Op,string? Text=null,string? Name=null,Figure[]? Shapes=null,long After=0,bool Overlay=false,string? Target=null,double? X=null,double? Y=null);
public sealed class UserNotice(string message):Exception(message);
