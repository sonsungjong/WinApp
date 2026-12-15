using System.Windows.Automation;
using System.Windows.Threading;

namespace WinWPF.Services;
internal sealed partial class WorkTools
{
    [DllImport("oleaut32.dll",PreserveSig=false)]
    static extern void GetActiveObject(in Guid clsid,nint reserved,[MarshalAs(UnmanagedType.IUnknown)] out object app);
    // Read-only proof of the mouse selection. Never write through Office.
    internal record SpanProof(string Text,string? Body=null,int At=-1);
    internal async Task<string?> SelectedText(Source src,CancellationToken ct)=>(await Proof(src,false,ct))?.Text;
    internal async Task<SpanProof?> Proof(Source src,bool inspectBox,CancellationToken ct){
        var sta=await ready.Task.WaitAsync(ct);
        return await sta.InvokeAsync<SpanProof?>(()=>{
            Native.Check(src);
            if(Native.GetForegroundWindow()!=src.Handle)return null;
            using var proc=Process.GetProcessById((int)src.Pid);
            if(!proc.ProcessName.Equals("POWERPNT",StringComparison.OrdinalIgnoreCase)){
                var focus=AutomationElement.FocusedElement;
                if(focus==null||focus.Current.ProcessId!=src.Pid||focus.Current.IsPassword||
                   !focus.TryGetCurrentPattern(TextPattern.Pattern,out var p)||p is not TextPattern tp)return null;
                var spans=tp.GetSelection();
                return spans.Length==1?new SpanProof(spans[0].GetText(256)):null;
            }
            var type=Type.GetTypeFromProgID("PowerPoint.Application");
            if(type==null)return null;
            var guid=type.GUID;
            var refs=new List<object>();
            dynamic Hold(object o){refs.Add(o);return o;}
            try{
                GetActiveObject(guid,0,out object obj);
                dynamic pp=Hold(obj);
                dynamic win=Hold(pp.ActiveWindow);
                dynamic deck=Hold(win.Presentation);
                string title=Path.GetFileNameWithoutExtension((string)deck.Name);
                if(title.Length==0||!src.Title.Contains(title,StringComparison.OrdinalIgnoreCase))return null;
                dynamic sel=Hold(win.Selection);
                if((int)sel.Type!=3)return null;
                dynamic range=Hold(sel.TextRange);
                string piece=(string)range.Text;
                if(!inspectBox)return new SpanProof(piece);
                dynamic frame=Hold(range.Parent);
                dynamic full=Hold(frame.TextRange);
                if((int)full.Length>4000)return null;
                string body=(string)full.Text;
                int at=(int)range.Start-(int)full.Start;
                if(at<0||at+piece.Length>body.Length||!body.AsSpan(at,piece.Length).SequenceEqual(piece.AsSpan()))return null;
                return new SpanProof(piece,body,at);
            }catch(COMException){return null;}
            catch(Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){return null;}
            finally{for(int i=refs.Count-1;i>=0;i--)Drop(refs[i]);}
        },DispatcherPriority.Normal,ct).Task;
    }
}
