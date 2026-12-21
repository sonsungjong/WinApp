using System.Windows.Interop;

namespace WinWPF.Views;

internal partial class LocalInfoWindow : Window
{
    const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
    [DllImport("user32.dll")]
    static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    readonly LocalInfoStore store;
    readonly InputForm? request;
    readonly CancellationToken token;
    readonly Action? onSave;
    LocalGroup? selected;
    internal Guid? Reference { get; private set; }

    internal static Guid? Open(Window owner, LocalInfoStore store, InputForm? request, CancellationToken token, Action? onSave=null)
    {
        token.ThrowIfCancellationRequested();
        var window = new LocalInfoWindow(store, request, token, onSave);
        if (window.Reference == null)
        {
            window.Owner = owner;
            using var cancel = token.Register(() => window.Dispatcher.BeginInvoke(() =>
            {
                if (window.IsVisible) window.Close();
            }));
            window.ShowDialog();
        }
        else window.Close();
        return window.Reference;
    }

    internal LocalInfoWindow(LocalInfoStore store, InputForm? request = null, CancellationToken token = default, Action? onSave=null)
    {
        this.store = store;
        this.request = request;
        this.token = token;
        this.onSave = onSave;
        request?.Validate();
        var groups = store.Load();
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        SourceInitialized += (_, _) =>
        {
            if (!SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, WDA_EXCLUDEFROMCAPTURE))
                throw new UserNotice("창을 화면 캡처에서 보호할 수 없습니다.");
        };
        Closed += (_, _) => { Groups.ItemsSource = null; Fields.Children.Clear(); selected = null; };
        if (request == null)
        {
            Hint.Text = "비밀 항목은 새 값을 입력할 때만 변경됩니다.";
            Groups.ItemsSource = groups;
            Groups.SelectionChanged += (_, _) =>
            {
                if (Groups.SelectedItem is LocalGroup group) Edit(group);
            };
            if (groups.Count == 0) Edit(null);
            else Groups.SelectedIndex = 0;
            return;
        }

        GroupEditor.Visibility = AddField.Visibility = Visibility.Collapsed;
        RequestGroup.Visibility = Visibility.Visible;
        RequestGroup.Text = request.Group;
        Hint.Text = "저장되지 않은 항목만 입력하세요. AI에는 값이 전달되지 않습니다.";
        selected = groups.FirstOrDefault(g => InputForm.Same(g.Name, request.Group));
        foreach (var field in request.Fields)
            if (selected?.Items.Any(i => InputForm.Same(i.Field.Name, field.Name)) != true)
                Fields.Add(field, false);
        if (Fields.Children.Count == 0) Reference = selected!.Id;
    }

    void Edit(LocalGroup? group)
    {
        selected = group;
        GroupName.Text = group?.Name ?? "";
        Fields.Children.Clear();
        Status.Text = "";
        if (group == null) Fields.Add(new InputField(""), true);
        else foreach (var item in group.Items) Fields.Add(item.Field, true, item);
        Rows.ScrollToTop();
    }

    void CreateGroup(object sender, RoutedEventArgs e)
    {
        Groups.SelectedIndex = -1;
        Edit(null);
        GroupName.Focus();
    }

    void Append(object sender, RoutedEventArgs e)
    {
        Fields.Add(new InputField(""), true);
        Rows.ScrollToEnd();
    }

    void Save(object sender, RoutedEventArgs e)
    {
        if (token.IsCancellationRequested) { Close(); return; }
        try
        {
            var values = Fields.Read();
            if (request != null && selected != null) values = [.. selected.Items, .. values];
            string group = request == null ? GroupName.Text.Trim() : selected?.Name ?? request.Group;
            Reference = store.Save(selected, group, values).Id;
            onSave?.Invoke();
            Close();
        }
        catch (UserNotice notice) { Status.Text = notice.Message; }
        catch (Exception) { Status.Text = "입력한 항목을 확인하세요."; }
    }

    void Cancel(object sender, RoutedEventArgs e) => Close();
}
