using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
namespace WinWPF.ViewModels;
public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName]string? name=null)=>PropertyChanged?.Invoke(this,new(name));
    protected bool Set<T>(ref T field,T value,[CallerMemberName]string? name=null){
        if(EqualityComparer<T>.Default.Equals(field,value))return false;
        field=value;Raise(name);return true;
    }
}
public sealed class RelayCommand(Action act,Func<bool>? enabled=null):ICommand{
    public bool CanExecute(object? p)=>enabled?.Invoke()??true;
    public void Execute(object? p){if(CanExecute(p))act();}
    public event EventHandler? CanExecuteChanged{add=>CommandManager.RequerySuggested+=value;remove=>CommandManager.RequerySuggested-=value;}
}
