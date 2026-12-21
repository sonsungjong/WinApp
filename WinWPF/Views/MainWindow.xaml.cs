using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace WinWPF.Views;
public partial class MainWindow:Window
{
    readonly MainViewModel vm;
    bool docked=true,registered;
    Point? expandedPosition;
    Window? layer;
    readonly DispatcherTimer expire=new(){Interval=TimeSpan.FromSeconds(5)};
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint h,int id,uint mod,uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint h,int id);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] static extern nint GetStyle(nint h,int field);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")] static extern nint SetStyle(nint h,int field,nint value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint h,nint order,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int n);
    internal MainWindow(MainViewModel viewModel,bool test=false){
        InitializeComponent();vm=viewModel;
        vm.PropertyChanged+=PanelModeChanged;
        DataContext=vm;
        vm.ShowLocalInfo=(form,token)=>LocalInfoWindow.Open(this,new LocalInfoStore(),form,token,vm.LoginFormSaved);
        MaxHeight=SystemParameters.WorkArea.Height-22;
        SizeChanged+=(_,_)=>Dock();
        SourceInitialized+=(_,_)=>{
            var h=new WindowInteropHelper(this).Handle;
            if(!test){
                registered=RegisterHotKey(h,14,0x4003,0x77);
                if(!registered)Shortcut.Text="중지 · 이 창에서 Esc";
                HwndSource.FromHwnd(h)?.AddHook(Hook);
            }
        };
        Loaded+=(_,_)=>{Dock();if(!test){vm.Refresh();vm.Preload();}};
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){vm.End("공유를 중지했습니다.");e.Handled=true;}};
        expire.Tick+=(_,_)=>HideDrawing();
        vm.Overlay+=Draw;
        SystemEvents.SessionSwitch+=Lock;
        if(!test)EnableTray();
        Closing+=(_,e)=>{
            if(e.Cancel)return;
            SystemEvents.SessionSwitch-=Lock;vm.Overlay-=Draw;vm.PropertyChanged-=PanelModeChanged;HideDrawing();
            if(registered)UnregisterHotKey(new WindowInteropHelper(this).Handle,14);
            vm.ShowLocalInfo=null;
            vm.Dispose();
        };
    }
    async void OpenSettings(object sender,RoutedEventArgs e)=>await vm.EditLocalInfo();
    void Lock(object sender,SessionSwitchEventArgs e){
        if(e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect)
            Dispatcher.BeginInvoke(()=>vm.End("세션 잠금으로 중지했습니다."));
    }
    nint Hook(nint hwnd,int msg,nint key,nint data,ref bool handled){
        if(msg==0x312&&key==14){vm.End("단축키로 공유를 중지했습니다.");handled=true;}
        return 0;
    }
    void PanelModeChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs e){
        if(e.PropertyName!=nameof(MainViewModel.IsCompact))return;
        Width=vm.IsCompact?316:396;
        if(vm.IsCompact){
            expandedPosition=docked?null:new Point(Left,Top);
        }else if(expandedPosition is Point location){
            docked=false;Left=location.X;Top=location.Y;return;
        }
        // SizeChanged re-anchors the panel as the answer or layout changes.
        docked=true;Dock();
    }
    void Dock(){
        if(!docked)return;
        var a=SystemParameters.WorkArea;
        Left=a.Right-ActualWidth-18;Top=Math.Max(a.Top,a.Bottom-ActualHeight-18);
    }
    void MovePanel(object sender,MouseButtonEventArgs e){
        if(e.ClickCount==2){docked=true;Dock();return;}
        if(e.LeftButton==MouseButtonState.Pressed){docked=false;DragMove();}
    }
    void SubmitOnRelease(object sender,KeyEventArgs e){
        if(e.Key==Key.Enter&&vm.AskCommand.CanExecute(null)){e.Handled=true;vm.AskCommand.Execute(null);}
    }
    void ExitPanel(object sender,RoutedEventArgs e)=>Close();
    void HideDrawing(){expire.Stop();layer?.Close();layer=null;}
    void Draw(Source? s,BitmapSource? image){
        HideDrawing();if(s==null||image==null)return;
        Bounds r=new(){Left=GetSystemMetrics(76),Top=GetSystemMetrics(77),Right=GetSystemMetrics(76)+GetSystemMetrics(78),Bottom=GetSystemMetrics(77)+GetSystemMetrics(79)};
        if(!s.Monitor && Native.Inspect(s.Handle,out r)!=s)return;
        layer=new Window{WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,AllowsTransparency=true,Background=Brushes.Transparent,
            Topmost=true,Focusable=false,IsHitTestVisible=false,ShowInTaskbar=false,ShowActivated=false,
            Content=new System.Windows.Controls.Image{Source=image,Stretch=Stretch.Fill},Width=1,Height=1};
        var h=new WindowInteropHelper(layer).EnsureHandle();
        SetStyle(h,-20,GetStyle(h,-20)|(nint)0x080000a0);
        layer.Show();SetWindowPos(h,-1,r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top,0x0010);
        expire.Start();
    }
}
