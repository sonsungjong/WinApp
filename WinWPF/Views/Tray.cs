using Forms=System.Windows.Forms;
namespace WinWPF.Views;
public partial class MainWindow
{
    Forms.NotifyIcon? tray;
    bool terminating;
    void EnableTray(){
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("열기",null,(_,_)=>Dispatcher.BeginInvoke(Reopen));
        menu.Items.Add("공유 중지",null,(_,_)=>Dispatcher.BeginInvoke(()=>vm.End("공유를 중지했습니다.")));
        menu.Items.Add("종료",null,(_,_)=>Dispatcher.BeginInvoke(()=>{terminating=true;Close();}));
        tray=new Forms.NotifyIcon{Icon=System.Drawing.SystemIcons.Application,Text="OpenClaw · 화면 공유",ContextMenuStrip=menu,Visible=true};
        tray.DoubleClick+=(_,_)=>Dispatcher.BeginInvoke(Reopen);
        Closing+=(_,e)=>{
            if(!terminating){e.Cancel=true;Standby();}
        };
        Closed+=(_,_)=>{tray.Visible=false;tray.Dispose();menu.Dispose();};
        Application.Current.SessionEnding+=(_,_)=>terminating=true;
    }
    void Standby(){
        vm.End("대기 중입니다. 화면공유를 누르고 말씀하세요.");Hide();
    }
    void Reopen(){
        Show();WindowState=WindowState.Normal;Activate();Dock();if(vm.Idle){vm.Refresh();vm.Preload();}
    }
}
