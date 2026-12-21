using System.Globalization;
using System.Windows.Automation;
using System.Windows.Controls;

namespace WinWPF.Views;

// The editor and planner use the same four native controls. Labels are always literal text.
internal sealed class RuntimeForm : StackPanel
{
    public RuntimeForm() { }

    internal void Add(InputField field, bool editable, LocalValue? saved = null)
    {
        var row = new FieldRow(field, editable, saved);
        if (editable)
        {
            var remove = new Button { Content = "−", ToolTip = "항목 삭제", Width = 28, Padding = new Thickness(0) };
            remove.Click += (_, _) => Children.Remove(row);
            Grid.SetColumn(remove, 3);
            row.Children.Add(remove);
        }
        Children.Add(row);
        row.BringIntoView();
    }

    internal LocalValue[] Read() => Children.Cast<FieldRow>().Select(r => r.Read()).ToArray();

    internal sealed class FieldRow : Grid
    {
        readonly InputField field;
        readonly LocalValue? saved;
        readonly TextBox? name;
        internal Control Editor { get; private set; }

        internal FieldRow(InputField field, bool editable, LocalValue? saved)
        {
            this.field = field;
            this.saved = saved;
            Margin = new Thickness(0, 0, 0, 9);
            ColumnDefinitions.Add(new() { Width = new GridLength(148) });
            ColumnDefinitions.Add(new());
            ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            if (editable)
            {
                name = new TextBox { Text = field.Name, Margin = new Thickness(0, 0, 8, 0), IsUndoEnabled = false };
                AutomationProperties.SetName(name, "항목 이름");
                Children.Add(name);
            }
            else Children.Add(new TextBlock { Text = field.Name, TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });

            Editor = field.Type switch
            {
                "text" => new TextBox { Text = saved?.Value ?? "", IsUndoEnabled = false },
                "secret" => new PasswordBox(),
                "date" => new DatePicker { SelectedDate = saved == null ? null :
                    DateTime.ParseExact(saved.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture) },
                "choice" => new ComboBox { ItemsSource = field.Choices, SelectedItem = saved?.Value },
                _ => throw new UserNotice("지원하지 않는 항목입니다.")
            };
            Attach();
            if (editable && field.Type is "text" or "secret")
            {
                var mask = new CheckBox { Content = "비밀", IsChecked = field.Type == "secret",
                    Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                mask.Checked += (_, _) => Switch(new PasswordBox { Password = ((TextBox)Editor).Text });
                // Never transfer a password into a text control, even when changing the field type.
                mask.Unchecked += (_, _) => Switch(new TextBox { IsUndoEnabled = false });
                SetColumn(mask, 2);
                Children.Add(mask);
            }
        }

        void Switch(Control next)
        {
            Children.Remove(Editor);
            Editor = next;
            Attach();
        }

        void Attach()
        {
            Editor.Margin = new Thickness(0, 0, 8, 0);
            Editor.MinWidth = 100;
            SetColumn(Editor, 1);
            AutomationProperties.SetName(Editor, name == null ? field.Name : "값");
            Children.Add(Editor);
        }

        internal LocalValue Read()
        {
            string type = Editor switch { PasswordBox => "secret", TextBox => "text", _ => field.Type };
            string value = Editor switch
            {
                PasswordBox box => box.Password,
                TextBox text => text.Text,
                DatePicker date => date.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                ComboBox choice => choice.SelectedItem as string ?? "",
                _ => throw new InvalidOperationException()
            };
            if (type == "secret" && value.Length == 0 && saved?.Field.Type == "secret") value = saved.Value;
            return new LocalValue(field with { Name = name?.Text.Trim() ?? field.Name, Type = type }, value);
        }
    }
}
