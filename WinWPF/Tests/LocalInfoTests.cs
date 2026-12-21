#if LOCAL_INFO_TESTS
// Build with StartupObject=WinWPF.Tests.LocalInfoTests. No visible windows, capture, model calls or user files.
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Windows.Controls;
using WinWPF.Services.Voice;

namespace WinWPF.Tests;

internal static class LocalInfoTests
{
    static string Unique() => Guid.NewGuid().ToString("N");
    static int failedLine;
    static void Check(bool ok, [CallerLineNumber] int line = 0)
    {
        if (ok) return;
        failedLine = line;
        throw new InvalidOperationException();
    }
    static void Reject(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is UserNotice or JsonException) { return; }
        Check(false);
    }
    static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static RuntimeForm.FieldRow Row(LocalInfoWindow window, int index) =>
        (RuntimeForm.FieldRow)window.Fields.Children[index];
    static TextBox Name(RuntimeForm.FieldRow row) => (TextBox)row.Children[0];
    static void Layout(LocalInfoWindow window)
    {
        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(540, 720));
        root.Arrange(new Rect(root.DesiredSize));
        Check(!window.IsVisible && Row(window, 0).Editor.ActualWidth >= 100);
    }
    static InputForm Parse(string group, params InputField[] fields) =>
        Assistant.Parse(JsonSerializer.Serialize(new { text = "입력", action = "inputForm",
            form = new InputForm(group, fields) }, LocalBridge.Json)).Form!;

    static void CheckPanel(MainWindow main, MainViewModel vm)
    {
        // Measure the real XAML without showing a window, starting a share or synthesizing input.
        void Arrange()
        {
            main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            var root = (FrameworkElement)main.Content;
            root.Measure(new Size(main.Width, 900));
            root.Arrange(new Rect(0, 0, main.Width, root.DesiredSize.Height));
            Check(!main.IsVisible && vm.Idle && !vm.WithMic && !vm.AskCommand.CanExecute(null));
        }
        string draft = vm.Typed = Unique();
        Arrange();
        Check(main.Width == 396 && main.ModeButton.Content.ToString()!.Contains("최소화"));
        Check(main.ModeButton.Command == vm.ToggleCompactCommand && main.MicCheck.IsChecked == false);
        Check(main.PanelDetails.Visibility == Visibility.Visible && main.SettingsButton.ActualWidth > 0);
        main.ModeButton.Command.Execute(null);
        Arrange();
        Check(vm.IsCompact && main.Width == 316 && main.ModeButton.Content.ToString()!.Contains("복원"));
        Check(main.ShareSettings.Visibility == Visibility.Collapsed && main.PanelDetails.Visibility == Visibility.Collapsed);
        Check(main.Composer.Visibility == Visibility.Visible && main.Draft.Text == draft && main.Draft.ActualWidth > 0);
        main.ModeButton.Command.Execute(null);
        Arrange();
        Check(!vm.IsCompact && main.Width == 396 && vm.Typed == draft);
        Check(main.PanelDetails.Visibility == Visibility.Visible && main.ShareSettings.Visibility == Visibility.Visible &&
            main.SettingsButton.ActualWidth > 0 && main.MicCheck.ActualWidth > 0);
        Console.WriteLine("PASS minimize 396 -> 316, restore 396, preserved draft, mic off, Settings in expanded panel");
    }

    static void Exercise(string path)
    {
        var store = new LocalInfoStore(path);
        var group = Unique();
        var label = Unique();
        var masked = Unique();
        var value = Unique();
        var secret = Unique();
        var vm = new MainViewModel("WinWPF.Test." + Unique());
        var main = new MainWindow(vm, test: true);
        CheckPanel(main, vm);
        Check(main.SettingsButton.Content as string == "설정" && main.SettingsButton.Visibility == Visibility.Visible);
        Check(vm.ShowLocalInfo != null);
        LocalInfoWindow? editor = null;
        vm.ShowLocalInfo = (request, token) =>
        {
            Check(request == null);
            editor = new LocalInfoWindow(store, request, token);
            return null;
        };
        Click(main.SettingsButton);
        Check(editor != null && !main.IsVisible && !File.Exists(path));
        var window = editor!;
        window.GroupName.Text = group;
        Name(Row(window, 0)).Text = label;
        ((TextBox)Row(window, 0).Editor).Text = value;
        Click(window.AddField);
        var row = Row(window, 1);
        Name(row).Text = masked;
        row.Children.OfType<CheckBox>().Single().IsChecked = true;
        ((PasswordBox)row.Editor).Password = secret;
        Layout(window);
        Click(window.SaveButton);
        Check(window.Reference != null);
        main.Close();

        var file = File.ReadAllText(path);
        Check(new[] { group, label, value, masked, secret }.All(s => !file.Contains(s)));
        using (var document = JsonDocument.Parse(file))
        {
            var data = document.RootElement.GetProperty("Data").GetBytesFromBase64();
            var raw = ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser);
            try { Check(Encoding.UTF8.GetString(raw).Contains(secret)); }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }
        store = new LocalInfoStore(path);
        var original = store.Load().Single();
        Check(original.Id == window.Reference && original.Items[0].Value == value && original.Items[1].Value == secret);
        Console.WriteLine("PASS Settings button, native editor, DPAPI CurrentUser, no plaintext, reload");

        window = new LocalInfoWindow(store);
        Click(window.NewGroup);
        string other = Unique(), otherValue = Unique();
        window.GroupName.Text = other;
        Name(Row(window, 0)).Text = label;
        ((TextBox)Row(window, 0).Editor).Text = otherValue;
        Click(window.SaveButton);
        Check(store.Load().Count == 2);
        window = new LocalInfoWindow(store);
        window.Groups.SelectedIndex = 1;
        Check(window.GroupName.Text == other);
        window.Groups.SelectedIndex = 0;
        Check(((PasswordBox)Row(window, 1).Editor).Password.Length == 0);
        string replacement = Unique(), renamed = Unique();
        Name(Row(window, 0)).Text = renamed;
        ((TextBox)Row(window, 0).Editor).Text = replacement;
        Click(window.SaveButton);
        var saved = store.Load();
        Check(saved[0].Id == original.Id && saved[0].Items[0].Field.Name == renamed &&
            saved[0].Items[0].Value == replacement && saved[0].Items[1].Value == secret);
        Check(saved[1].Name == other && saved[1].Items.Single().Value == otherValue);
        Reject(() => store.Save(original, group, original.Items));
        file = File.ReadAllText(path);
        window = new LocalInfoWindow(store);
        ((PasswordBox)Row(window, 1).Editor).Password = Unique();
        Click(window.CancelButton);
        Check(window.Reference == null && File.ReadAllText(path) == file);
        Console.WriteLine("PASS new group, revisit, edit, masked preservation, isolation, stale write, cancel");

        var options = new[] { Unique(), Unique() };
        var request = Parse(group.ToUpperInvariant(), new(renamed), new(masked, "secret"),
            new(Unique(), "date"), new(Unique(), "choice", options));
        window = new LocalInfoWindow(store, request);
        Check(window.Fields.Children.Count == 2 && window.GroupEditor.Visibility == Visibility.Collapsed);
        Layout(window);
        ((DatePicker)Row(window, 0).Editor).SelectedDate = new DateTime(2032, 2, 29);
        ((ComboBox)Row(window, 1).Editor).SelectedIndex = 1;
        Click(window.SaveButton);
        var updated = store.Load().First();
        Check(window.Reference == original.Id && updated.Items.Length == 4 &&
            updated.Items[1].Value == secret && updated.Items[2].Value == "2032-02-29" && updated.Items[3].Value == options[1]);
        window = new LocalInfoWindow(store);
        Layout(window);
        Check(((DatePicker)Row(window, 2).Editor).SelectedDate == new DateTime(2032, 2, 29));
        Check(((ComboBox)Row(window, 3).Editor).SelectedIndex == 1);
        row = Row(window, 1);
        var mask = row.Children.OfType<CheckBox>().Single();
        mask.IsChecked = false;
        Check(((TextBox)row.Editor).Text.Length == 0);
        mask.IsChecked = true;
        string changedSecret = Unique();
        ((PasswordBox)row.Editor).Password = changedSecret;
        Click(window.SaveButton);
        updated = store.Load().First();
        Check(updated.Items[1].Value == changedSecret && updated.Items[0].Value == replacement &&
            store.Load()[1].Items.Single().Value == otherValue && !File.ReadAllText(path).Contains(changedSecret));
        Console.WriteLine("PASS secret replacement without reveal, date and choice reload");
        window = new LocalInfoWindow(store, request);
        Check(window.Reference == original.Id && window.Fields.Children.Count == 0);
        window.Close();
        file = File.ReadAllText(path);
        var second = Parse(Unique(), new(Unique()), new(Unique(), "secret"));
        using var cancelled = new CancellationTokenSource();
        window = new LocalInfoWindow(store, second, cancelled.Token);
        Layout(window);
        ((TextBox)Row(window, 0).Editor).Text = Unique();
        ((PasswordBox)Row(window, 1).Editor).Password = Unique();
        cancelled.Cancel();
        Click(window.SaveButton);
        Check(window.Reference == null && File.ReadAllText(path) == file);
        Reject(() => Parse(group, new InputField(label, "script")));
        Reject(() => Parse(group, new InputField(label, "choice")));
        Reject(() => Parse(group, new(label), new(label)));
        Reject(() => Assistant.Parse("""{"text":"입력","action":"inputForm","form":{"group":"a","fields":[{"name":"b","value":"x"}]}}"""));
        var history = MainViewModel.PlanningHistory(Unique(), null, null, null,
            [JsonSerializer.Serialize(MainViewModel.FormResult(Unique(), 1, updated.Id)),
             JsonSerializer.Serialize(MainViewModel.FormResult(Unique(), 2, null))], []);
        Check(history.Contains("completed") && history.Contains("cancelled") && history.Contains(updated.Id.ToString()));
        Check(new[] { group, label, masked, secret, changedSecret, replacement, renamed, options[1] }.All(s => !history.Contains(s)));
        Console.WriteLine("PASS two declarative forms, four controls, missing-only reuse, cancellation, schema and redacted result");

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject(() => store.Save(updated, group, updated.Items));
        Check(File.ReadAllText(path) == file && Directory.GetFiles(Path.GetDirectoryName(path)!).Length == 1);
        TestLoginForm(store);
        File.WriteAllText(path, "{}");
        Reject(() => store.Save(null, Unique(), original.Items));
        Check(File.ReadAllText(path) == "{}");
        Console.WriteLine("PASS atomic replacement failure and unreadable-file preservation");
    }

    static void TestLoginForm(LocalInfoStore store)
    {
        var site = new Site(Guid.NewGuid(), Unique(), [], new Uri("https://" + Unique() + ".invalid/entry"));
        var login = new LoginInfo(store);
        var request = login.Missing(site)!;
        var id = store.Save(null, site.Origin, [new(request.Fields[0], Unique())]).Id;
        var missing = login.Missing(site)!;
        int resets = 0;
        var fence = new InputFence(23, 65, 91, true);
        InputFence Take() { resets++; return fence; }
        Guid? Form(InputForm form, Action save, bool cancel)
        {
            var window = new LocalInfoWindow(store, form, default, save);
            Layout(window);
            Check(!window.IsVisible && window.RequestGroup.Text == site.Origin && window.Fields.Children.Count == 1);
            var editor = (PasswordBox)Row(window, 0).Editor;
            Check(editor.Password.Length == 0);
            editor.Password = Unique();
            Click(cancel ? window.CancelButton : window.SaveButton);
            return window.Reference;
        }
        InputFence? Run(bool cancel) => login.Collect(site, missing, (form, commit) =>
            Task.FromResult(Form(form, commit, cancel)), Take, default).GetAwaiter().GetResult();
        Check(Run(true) == null && resets == 0 && login.Missing(site)!.Fields.Length == 1);
        Check(Run(false) == fence && resets == 1 && login.Missing(site) == null);
        Check(store.Load().Single(g => g.Id == id).Items.All(i => i.Field.Type == "secret"));
        Console.WriteLine("PASS login modal controls, missing-only, cancel and resume only on save");
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--offline-test"]) return Integration.Offline();
        if (args is ["--self-test", "--memory"]) return Integration.Run();
        if (args.Length != 0) return 2;
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "synthetic-" + Unique()));
        string path = Path.Combine(folder.FullName, "local-info.json");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try { Exercise(path); return 0; }
        catch (Exception e)
        {
            Console.WriteLine($"FAIL {e.GetType().Name} at check {failedLine}");
            return 1;
        }
        finally
        {
            app.Shutdown();
            File.Delete(path);
            folder.Delete();
        }
    }
}
#endif
