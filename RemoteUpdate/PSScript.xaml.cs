using System;
using System.Data;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace RemoteUpdate
{
    public partial class PSScript : Window
    {
        private readonly string scriptsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RemoteUpdateScripts.xml");
        private static DataTable scripts => Global.TableScripts;

        public PSScript()
        {
            InitializeComponent();
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Owner = Application.Current.MainWindow;
            LoadScripts();
        }

        private void ButtonCancel(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void ButtonOk(object sender, RoutedEventArgs e)
        {
            if (TextBoxScript.Text.Length > 32740)
            {
                MessageBox.Show(this, "The script is too long. The maximum length is 32740 characters.");
                return;
            }
            System.Management.Automation.Language.Parser.ParseInput(TextBoxScript.Text,
                out System.Management.Automation.Language.Token[] tokens,
                out System.Management.Automation.Language.ParseError[] errors);
            if (errors.Length != 0)
            {
                MessageBox.Show(this, errors[0].Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            DialogResult = true;
            Close();
        }

        private void ButtonSave_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TextBoxScript.Text))
            {
                MessageBox.Show(this, "Enter a script before saving it.");
                return;
            }
            string name = AskScriptName();
            if (name == null) return;
            var existing = scripts.AsEnumerable().FirstOrDefault(row =>
                string.Equals(row["Name"].ToString(), name, StringComparison.OrdinalIgnoreCase));
            if (existing != null && MessageBox.Show(this, "A script with this name already exists. Replace it?",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            using (var updated = scripts.Copy())
            {
                int index = existing == null ? -1 : scripts.Rows.IndexOf(existing);
                var row = index < 0 ? updated.NewRow() : updated.Rows[index];
                row["Name"] = name;
                row["Script"] = TextBoxScript.Text;
                if (index < 0) updated.Rows.Add(row);
                try
                {
                    if (!Tasks.WriteTableToXML(updated, scriptsPath))
                    {
                        MessageBox.Show(this, "The script could not be saved. Check the log and folder permissions.");
                        return;
                    }
                }
                catch (Exception error) when (error is DataException || error is ArgumentException || error is System.Xml.XmlException)
                {
                    Tasks.WriteLogFile(2, "Could not save scripts: " + error.Message);
                    MessageBox.Show(this, "The script could not be saved. Check the log for details.");
                    return;
                }
                if (existing == null)
                {
                    existing = scripts.NewRow();
                    existing["Name"] = name;
                    existing["Script"] = TextBoxScript.Text;
                    scripts.Rows.Add(existing);
                }
                else
                {
                    existing["Name"] = name;
                    existing["Script"] = TextBoxScript.Text;
                }
                ComboBoxScript.IsEnabled = true;
                ComboBoxScript.SelectedItem = scripts.DefaultView[scripts.Rows.IndexOf(existing)];
            }
        }

        private void LoadScripts()
        {
            scripts.Clear();
            if (File.Exists(scriptsPath))
            {
                try
                {
                    using (var loaded = new DataTable("Scripts"))
                    {
                        if (!Tasks.ReadXMLToTable(scriptsPath, loaded) ||
                            !loaded.Columns.Contains("Name") || !loaded.Columns.Contains("Script"))
                            throw new InvalidDataException();
                        foreach (DataRow row in loaded.Rows)
                            scripts.Rows.Add(row["Name"].ToString(), row["Script"].ToString());
                    }
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                    error is DataException || error is System.Xml.XmlException || error is InvalidOperationException)
                {
                    Tasks.WriteLogFile(2, "Could not load scripts: " + error.Message);
                    ButtonSave.IsEnabled = false;
                    MessageBox.Show(this, "The scripts file could not be loaded. Saving is disabled to protect existing scripts.");
                    return;
                }
            }
            ComboBoxScript.ItemsSource = scripts.DefaultView;
            ComboBoxScript.IsEnabled = scripts.Rows.Count > 0;
        }

        private void ComboBoxScript_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ComboBoxScript.SelectedItem is DataRowView row)
                TextBoxScript.Text = row["Script"].ToString();
        }

        private string AskScriptName()
        {
            var dialog = new Window
            {
                Owner = this,
                Title = "Save script",
                Width = 360,
                Height = 145,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Style = (Style)FindResource("DialogWindowStyle")
            };
            var panel = new StackPanel { Margin = new Thickness(15) };
            var nameBox = new TextBox { Text = ComboBoxScript.Text, Margin = new Thickness(0, 5, 0, 10) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Content = "Cancel", Width = 75, IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
            var save = new Button { Content = "Save", Width = 75, IsDefault = true };
            save.Click += (sender, args) =>
            {
                if (string.IsNullOrWhiteSpace(nameBox.Text))
                {
                    MessageBox.Show(dialog, "Enter a name for the script.");
                    return;
                }
                dialog.DialogResult = true;
            };
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);
            panel.Children.Add(new Label { Content = "Script name:", Padding = new Thickness(0) });
            panel.Children.Add(nameBox);
            panel.Children.Add(buttons);
            dialog.Content = panel;
            dialog.Loaded += (sender, args) => { nameBox.Focus(); nameBox.SelectAll(); };
            return dialog.ShowDialog() == true ? nameBox.Text.Trim() : null;
        }
    }
}
