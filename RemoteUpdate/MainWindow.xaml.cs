using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RemoteUpdate
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    /// 
    public partial class MainWindow : Window
    {
        // MainWindow Grid
        internal Grid GridMainWindow;
        private readonly TranslateTransform headerOffset = new TranslateTransform();
        private readonly TranslateTransform footerOffset = new TranslateTransform();
        private string[] savedConfiguration;
        private bool hasUnreadableCredentials;
        private bool hasLegacyCredentials;
        private bool serverListLoadFailed;
        private bool settingsLoadFailed;
        public MainWindow()
        {
            InitializeComponent();
            if (!Tasks.CreateLogFile())
            {
                this.ButtonSave.IsEnabled = false;
                MessageBox.Show("Directory is not writable therefore no settings can be saved or log file can be written");
            }
            // Global.TableScripts Columns Creation
            Global.TableScripts.Columns.Add("Name");
            Global.TableScripts.Columns.Add("Script");
            // Global.TableRuntime Columns Creation
            Global.TableRuntime.Columns.Add("Servername");
            Global.TableRuntime.Columns.Add("IP");
            Global.TableRuntime.Columns.Add("Username");
            Global.TableRuntime.Columns.Add("Password");
            Global.TableRuntime.Columns.Add("Ping");
            Global.TableRuntime.Columns.Add("Uptime");
            Global.TableRuntime.Columns.Add("PID");
            Global.TableRuntime.Columns.Add("Bootorder");
            // Get Grid to add more Controls
            GridMainWindow = ServerGrid;
            ConfigureFixedAreas();
            TextBoxServer_0.TextChanged += ServerTextChanged;
            // Load Schema and Data from XML RemoteUpdateSettings.xml
            string defaultSettingsPath = AppDomain.CurrentDomain.BaseDirectory + "RemoteUpdateSettings.xml";
            bool settingsRead = Tasks.ReadXMLToTable(defaultSettingsPath, Global.TableSettings);
            if (settingsRead && !new[] { "SMTPServer", "SMTPPort", "MailFrom", "MailTo", "PSVirtualAccountName", "PSWUCommands", "VerboseLog" }
                .Any(column => Global.TableSettings.Columns.Contains(column))) settingsRead = false;
            if (!settingsRead)
            {
                settingsLoadFailed = System.IO.File.Exists(defaultSettingsPath);
                Global.TableSettings.Reset();
                Global.TableSettings.Columns.Add("SMTPServer");
                Global.TableSettings.Columns.Add("SMTPPort");
                Global.TableSettings.Columns.Add("MailFrom");
                Global.TableSettings.Columns.Add("MailTo");
                Global.TableSettings.Columns.Add("PSVirtualAccountName");
                Global.TableSettings.Columns.Add("PSWUCommands");
                Global.TableSettings.Columns.Add("VerboseLog");
                Global.TableSettings.Rows.Add(Global.TableSettings.NewRow());
                Global.TableSettings.Rows[0]["PSVirtualAccountName"] = "VirtualAccount";
                if (settingsLoadFailed)
                {
                    ButtonSave.IsEnabled = false;
                    MessageBox.Show(this, "The settings file could not be loaded. Saving is disabled to protect the existing file.");
                }
            }
            foreach (string column in new[] { "SMTPServer", "SMTPPort", "MailFrom", "MailTo", "PSWUCommands", "VerboseLog" })
                EnsureSettingColumn(column, "");
            if (!Global.TableSettings.Columns.Contains("PSVirtualAccountName"))
                EnsureSettingColumn("PSVirtualAccountName", "VirtualAccount");
            if (Global.TableSettings.Columns.Contains("VerboseBootorder"))
            {
                if (!Global.TableSettings.Columns.Contains("StrictBootorder"))
                    Global.TableSettings.Columns["VerboseBootorder"].ColumnName = "StrictBootorder";
                else
                {
                    foreach (System.Data.DataRow row in Global.TableSettings.Rows)
                        if (string.IsNullOrWhiteSpace(row["StrictBootorder"].ToString()))
                            row["StrictBootorder"] = row["VerboseBootorder"];
                    Global.TableSettings.Columns.Remove("VerboseBootorder");
                }
            }
            EnsureSettingColumn("StrictBootorder", "False");
            EnsureSettingColumn("StrictInstallorder", "False");
            // Set Verbose Logging if it is true in Settings file
            bool bVerboseLog = bool.TryParse(Global.TableSettings.Rows[0]["VerboseLog"].ToString(), out bool bParse);
            if (bParse)
            {
                Global.bVerboseLog = bVerboseLog;
            }
            // Initialize Datatable for XML Load
            System.Data.DataTable LoadTable = new System.Data.DataTable();
            // Initialize Servernumber
            int ServerNumber;
            string decryptionPassword = null;
            // Load Schema and Data from XML RemoteUpdateServer.xml
            string defaultServerPath = AppDomain.CurrentDomain.BaseDirectory + "RemoteUpdateServer.xml";
            bool bReadXML = Tasks.ReadXMLToTable(defaultServerPath, LoadTable);
            string[] serverColumns = { "Server", "Username", "Password", "Accept", "Drivers", "Reboot", "GUI", "Mail", "Enabled" };
            string[] booleanColumns = { "Accept", "Drivers", "Reboot", "GUI", "Mail", "Enabled" };
            if (bReadXML && (serverColumns.Any(column => !LoadTable.Columns.Contains(column)) ||
                LoadTable.Rows.Cast<System.Data.DataRow>().Any(row => booleanColumns.Any(column => !bool.TryParse(row[column].ToString(), out bool value)))))
                bReadXML = false;
            if (!bReadXML && System.IO.File.Exists(defaultServerPath))
            {
                serverListLoadFailed = true;
                ButtonSave.IsEnabled = false;
                MessageBox.Show(this, "The default server list could not be loaded. Saving it is disabled to protect the existing file.");
            }
            // Only if Load of XML was successfull and RowCount is at least 1
            if (bReadXML == true && LoadTable.Rows.Count > 0)
            {
                // Temporary bool if Encryption Password is needed
                bool bPassword = false;
                // Check if in any Row is a saved Password, if yes, ask for the Password to encrypt
                for (int ii = 0; ii < LoadTable.Rows.Count; ii++)
                {
                    if (LoadTable.Rows[ii]["Password"].ToString().Length > 0)
                    {
                        bPassword = true;
                        if (!LoadTable.Rows[ii]["Password"].ToString().StartsWith("RU2:", StringComparison.Ordinal))
                            hasLegacyCredentials = true;
                    }
                }
                if (bPassword && GetPassword(false, out string enteredPassword) && enteredPassword.Length != 0)
                    decryptionPassword = enteredPassword;

                // Set Servernumber according to Rows from XML
                ServerNumber = LoadTable.Rows.Count;
                // Set Values for first Row
                movingRows = true;
                try
                {
                    this.TextBoxServer_0.Text = LoadTable.Rows[0]["Server"].ToString();
                    this.CheckboxAccept_0.IsChecked = Convert.ToBoolean(LoadTable.Rows[0]["Accept"], Global.cultures);
                    this.CheckboxDrivers_0.IsChecked = Convert.ToBoolean(LoadTable.Rows[0]["Drivers"], Global.cultures);
                    this.CheckboxReboot_0.IsChecked = Convert.ToBoolean(LoadTable.Rows[0]["Reboot"], Global.cultures);
                    this.CheckboxGUI_0.IsChecked = Convert.ToBoolean(LoadTable.Rows[0]["GUI"], Global.cultures);
                    this.CheckboxMail_0.IsChecked = Convert.ToBoolean(LoadTable.Rows[0]["Mail"], Global.cultures);
                    this.CheckboxEnabled_0.IsChecked = Convert.ToBoolean(LoadTable.Rows[0]["Enabled"], Global.cultures);
                }
                finally { movingRows = false; }
                // Create first DataRow in Global.TableRuntime
                System.Data.DataRow dtrow = Global.TableRuntime.NewRow();
                dtrow["Servername"] = LoadTable.Rows[0]["Server"].ToString();
                dtrow["IP"] = "";
                dtrow["Username"] = LoadTable.Rows[0]["Username"].ToString();
                dtrow["Password"] = decryptionPassword == null ? "" : Tasks.Decrypt(LoadTable.Rows[0]["Password"].ToString(), LoadTable.Rows[0]["Server"].ToString(), decryptionPassword);
                hasUnreadableCredentials |= LoadTable.Rows[0]["Password"].ToString().Length > 0 && dtrow["Password"].ToString().Length == 0;
                dtrow["Ping"] = "";
                dtrow["Uptime"] = "";
                dtrow["Bootorder"] = ReadBootorder(LoadTable.Rows[0]);
                Global.TableRuntime.Rows.Add(dtrow);
                Tasks.WriteLogFile(0, "Row 1 filled with values", true);
            }
            else
            {
                // If no XML could be read, set the Servernumber to 0
                ServerNumber = 0;
                // Create Empty Data Row
                Global.TableRuntime.Rows.Add(Global.TableRuntime.NewRow());
                Tasks.WriteLogFile(0, "Empty row 1 created", true);
            }
            // Create BackgroundWorker (Ping and Uptime)
            Worker.CreateBackgroundWorker(0);
            // Add Controls for each Server loaded
            for (int ii = 1; ii < ServerNumber + 1; ii++)
            {
                // ServerName Textbox creation
                string tmpText = "";
                bool tmpBool = false;
                bool tmpBoolGUI = true;
                if (ii < ServerNumber) { tmpText = LoadTable.Rows[ii]["Server"].ToString(); }
                // Textbox Servername creation
                CreateTextbox("TextBoxServer_" + ii, tmpText, 18, 120, 20, 30 * (ii + 1));
                // Uptime Label creation
                CreateLabel("LabelUptime_" + ii, "", 26, 90, 150, 30 * (ii + 1) - 4, Visibility.Visible);
                // Accept Checkbox creation
                if (ii < ServerNumber) { tmpBool = Convert.ToBoolean(LoadTable.Rows[ii]["Accept"], Global.cultures); }
                CreateCheckbox("CheckboxAccept_" + ii, 250, 30 * (ii + 1), tmpBool);
                // Drivers Checkbox creation
                if (ii < ServerNumber) { tmpBool = Convert.ToBoolean(LoadTable.Rows[ii]["Drivers"], Global.cultures); }
                CreateCheckbox("CheckboxDrivers_" + ii, 310, 30 * (ii + 1), tmpBool);
                // Reboot Checkbox creation
                if (ii < ServerNumber) { tmpBool = Convert.ToBoolean(LoadTable.Rows[ii]["Reboot"], Global.cultures); }
                CreateCheckbox("CheckboxReboot_" + ii, 370, 30 * (ii + 1), tmpBool);
                // GUI Checkbox creation
                if (ii < ServerNumber) { tmpBoolGUI = Convert.ToBoolean(LoadTable.Rows[ii]["GUI"], Global.cultures); }
                CreateCheckbox("CheckboxGUI_" + ii, 430, 30 * (ii + 1), tmpBoolGUI);
                // Mail Checkbox creation
                if (ii < ServerNumber) { tmpBool = Convert.ToBoolean(LoadTable.Rows[ii]["Mail"], Global.cultures); }
                CreateCheckbox("CheckboxMail_" + ii, 490, 30 * (ii + 1), tmpBool);
                // Credentials Button creation
                CreateButton("ButtonCredentials_" + ii, "Credentials", 70, 530, 30 * ((ii + 1) - 1) + 29, new RoutedEventHandler(GetCredentials), System.Windows.Visibility.Visible);
                // Start Button creation
                CreateButton("ButtonStart_" + ii, "Update", 70, 620, 30 * ((ii + 1) - 1) + 29, new RoutedEventHandler(ButtonStartClick), System.Windows.Visibility.Visible);
                // Time Button creation
                CreateButton("ButtonTime_" + ii, "12:12:12", 70, 620, 30 * ((ii + 1) - 1) + 29, new RoutedEventHandler(ButtonTime_Click), System.Windows.Visibility.Hidden);
                // ComboBox creation
                CreateComboBox("ComboBox_" + ii, 620, 30 * ((ii + 1) - 1) + 29, new SelectionChangedEventHandler(ComboBox_SelectionChanged));
                // Enabled Checkbox creation
                if (ii < ServerNumber) { tmpBool = Convert.ToBoolean(LoadTable.Rows[ii]["Enabled"], Global.cultures); }
                CreateCheckbox("CheckboxEnabled_" + ii, 740, 30 * (ii + 1), tmpBool);
                CreateButton("ButtonDelete_" + ii, "X", 26, 782, 30 * ii + 28, DeleteRow_Click,
                    string.IsNullOrWhiteSpace(tmpText) ? Visibility.Hidden : Visibility.Visible);
                // If Servernumber is Even, create Light Grey Rectangle Background
                if ((ii + 1) % 2 == 0)
                {
                    // Light Grey Rectangle creation
                    CreateRectangle("BackgroundRectangle_" + ii, 30, double.NaN, 0, 24 + 30 * ii, new SolidColorBrush(Color.FromRgb(238, 242, 247)), 0);
                    CreateGifImage("gifImage_" + ii, 710, 30 * ((ii + 1) - 1) + 29);
                }
                else
                {
                    CreateGifImage("gifImage_" + ii, 710, 30 * ((ii + 1) - 1) + 29);
                }
                // Create new Row in TableRuntime
                System.Data.DataRow dtrow = Global.TableRuntime.NewRow();
                if (ii < LoadTable.Rows.Count)
                {
                    dtrow["Servername"] = LoadTable.Rows[ii]["Server"].ToString();
                    dtrow["IP"] = "";
                    dtrow["Username"] = LoadTable.Rows[ii]["Username"].ToString();
                    dtrow["Password"] = decryptionPassword == null ? "" : Tasks.Decrypt(LoadTable.Rows[ii]["Password"].ToString(), LoadTable.Rows[ii]["Server"].ToString(), decryptionPassword);
                    hasUnreadableCredentials |= LoadTable.Rows[ii]["Password"].ToString().Length > 0 && dtrow["Password"].ToString().Length == 0;
                    dtrow["Ping"] = "";
                    dtrow["Uptime"] = "";
                    dtrow["Bootorder"] = ReadBootorder(LoadTable.Rows[ii]);
                }
                Global.TableRuntime.Rows.Add(dtrow);
                // Write Verbose Log
                Tasks.WriteLogFile(0, "Row " + (ii + 1) + " filled with values", true);
                // Create BackgroundWorker (Ping and Uptime)
                Worker.CreateBackgroundWorker(ii);
            }
            LoadTable.Dispose();
            if (hasUnreadableCredentials)
                MessageBox.Show(this, "Some saved credentials could not be decrypted. Check the password and keep the original file until the credentials are restored.",
                    Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            for (int line = 0; line < Global.TableRuntime.Rows.Count; line++)
                CreateBootorderCombo(line);
            ApplyBootorderLayout();
            UpdateServerGridHeight();
            // Timer Creation for Interface Updates
            Global.TimerUpdateGrid.Interval = TimeSpan.FromSeconds(5);
            Global.TimerUpdateGrid.Tick += (sender, e) => { Worker.TimerUpdateGrid_Tick(GridMainWindow); };
            Global.TimerUpdateGrid.Start();
            Tasks.WriteLogFile(0, "Timer for Grid Update created", true);
            // Check WinRM Status and write Info Message into Label
            Loaded += MainWindow_Loaded;
            new System.Threading.Tasks.Task(Tasks.CheckLatestVersion).Start();
            // Add Items to first and last Combobox
            ComboBox_0.ItemsSource = new System.Collections.Generic.List<string> { "Update", "Pending", "Reboot", "Script" };
            ComboBox_All.ItemsSource = new System.Collections.Generic.List<string> { "Update All", "Pending All", "Reboot All", "Script All" };
            savedConfiguration = CaptureConfiguration().ToArray();
        }

        private static void EnsureSettingColumn(string name, string defaultValue)
        {
            if (!Global.TableSettings.Columns.Contains(name)) Global.TableSettings.Columns.Add(name);
            if (Global.TableSettings.Rows.Count == 0) Global.TableSettings.Rows.Add(Global.TableSettings.NewRow());
            if (string.IsNullOrWhiteSpace(Global.TableSettings.Rows[0][name].ToString()))
                Global.TableSettings.Rows[0][name] = defaultValue;
        }

        private static int ReadBootorder(System.Data.DataRow row)
        {
            if (row.Table.Columns.Contains("Bootorder") &&
                int.TryParse(row["Bootorder"].ToString(), out int value) && value >= 0 && value <= 99)
                return value;
            return 0;
        }

        private void CreateBootorderCombo(int line)
        {
            int value = ReadBootorder(Global.TableRuntime.Rows[line]);
            Global.TableRuntime.Rows[line]["Bootorder"] = value.ToString(Global.cultures);
            var combo = new ComboBox
            {
                Name = "Bootorder_" + line,
                ItemsSource = Enumerable.Range(0, 100).ToArray(),
                SelectedIndex = value,
                Width = 42,
                Height = 20,
                Margin = new Thickness(611, 29 + line * 30, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                ToolTip = "Boot order"
            };
            combo.SelectionChanged += BootorderSelectionChanged;
            GridMainWindow.Children.Add(combo);
        }

        private void BootorderSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (movingRows) return;
            var combo = (ComboBox)sender;
            int line = int.Parse(combo.Name.Split('_')[1], Global.cultures);
            if (line < Global.TableRuntime.Rows.Count && combo.SelectedIndex >= 0)
                Global.TableRuntime.Rows[line]["Bootorder"] = combo.SelectedIndex.ToString(Global.cultures);
        }

        private readonly System.Collections.Generic.Dictionary<FrameworkElement, double> originalLeftMargins =
            new System.Collections.Generic.Dictionary<FrameworkElement, double>();

        private void ApplyBootorderLayout()
        {
            bool visible = bool.TryParse(Global.TableSettings.Rows[0]["StrictBootorder"].ToString(), out bool enabled) && enabled;
            LabelBootorder.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
            foreach (var element in GridMainWindow.Children.OfType<FrameworkElement>())
            {
                if (element.Name.StartsWith("Bootorder_", StringComparison.Ordinal))
                {
                    element.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
                    continue;
                }
                bool shift = element.Name == "LabelEnabled" || element.Name == "LabelDelete" ||
                    element.Name == "CheckboxEnabled" || element.Name == "ButtonSave" || element.Name == "ButtonSaveAs" ||
                    element.Name.StartsWith("CheckboxEnabled_", StringComparison.Ordinal) ||
                    element.Name.StartsWith("ButtonDelete_", StringComparison.Ordinal) ||
                    element.Name.StartsWith("ButtonStart_", StringComparison.Ordinal) ||
                    element.Name.StartsWith("ButtonTime_", StringComparison.Ordinal) ||
                    element.Name.StartsWith("ComboBox_", StringComparison.Ordinal) ||
                    element.Name.StartsWith("gifImage_", StringComparison.Ordinal);
                if (!shift) continue;
                if (!originalLeftMargins.TryGetValue(element, out double left))
                    originalLeftMargins[element] = left = element.Margin.Left;
                Thickness margin = element.Margin;
                margin.Left = left + (visible ? 43 : 0);
                element.Margin = margin;
            }
            ServerGrid.MinWidth = visible ? 868 : 825;
        }

        private void ConfigureFixedAreas()
        {
            FrameworkElement[] headers = { HeaderBackground, LabelServername, LabelUptime, LabelAccept,
                LabelDrivers, LabelReboot, LabelGUI, LabelMail, LabelEnabled, LabelDelete, LabelBootorder };
            foreach (var element in headers)
            {
                element.RenderTransform = headerOffset;
                if (element != HeaderBackground) Panel.SetZIndex(element, 4);
            }
            FrameworkElement[] footer = { FooterBackground, CheckboxAccept, CheckboxDrivers, CheckboxReboot,
                CheckboxGUI, CheckboxMail, CheckboxEnabled, ButtonStart_All, ComboBox_All, TextboxInfoMessage,
                ButtonFixIt, ButtonAbout, ButtonSettings, ButtonSave, ButtonSaveAs, ButtonLoad, LabelUpdate };
            foreach (var element in footer)
            {
                element.RenderTransform = footerOffset;
                if (element != FooterBackground && element != ComboBox_All) Panel.SetZIndex(element, 5);
            }
            // The action selector remains behind its button but must sit above the fixed footer.
            Panel.SetZIndex(ComboBox_All, 4);
        }

        private void ServerScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.OriginalSource != ServerScrollViewer) return;
            headerOffset.Y = e.VerticalOffset;
            footerOffset.Y = e.VerticalOffset - ServerScrollViewer.ScrollableHeight;
        }
        /// <summary>
        /// Function to change all Checkboxes IsChecked Status in the same name range
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void CheckBoxChanged(object sender, RoutedEventArgs e)
        {
            var list = GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name.Contains((sender as CheckBox).Name + "_")).ToArray();
            if (((CheckBox)sender).IsChecked == true)
            {
                for (int ii = 0; ii < list.Length; ii++)
                {
                    list[ii].IsChecked = true;
                }
            }
            else
            {
                for (int ii = 0; ii < list.Length; ii++)
                {
                    list[ii].IsChecked = false;
                }
            }
        }
        /// <summary>
        /// Function to Uncheck CheckboxAll if one Checkbox_? is unchecked
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void CheckBoxChangedServer(object sender, RoutedEventArgs e)
        {
            if (movingRows) return;
            string strCheckBoxName = (sender as CheckBox).Name.Split('_')[0];
            var list = GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name == strCheckBoxName).FirstOrDefault();
            if (list.IsChecked == true)
            {
                list.Unchecked -= CheckBoxChanged;
                list.IsChecked = false;
                list.Unchecked += CheckBoxChanged;
            }
        }
        private void SaveSettings(object sender, EventArgs e)
        {
            TrySaveSettings();
        }

        private bool TrySaveSettings()
        {
            if (settingsLoadFailed)
            {
                MessageBox.Show(this, "The settings file was not loaded. Restore or repair it before saving.");
                return false;
            }
            if (serverListLoadFailed)
            {
                MessageBox.Show(this, "The default server list was not loaded. Import a valid server list before saving.");
                return false;
            }
            if (!TrySaveServerList(AppDomain.CurrentDomain.BaseDirectory + "RemoteUpdateServer.xml")) return false;
            hasUnreadableCredentials = false;
            hasLegacyCredentials = false;
            if (!Tasks.WriteTableToXML(Global.TableSettings, AppDomain.CurrentDomain.BaseDirectory + "RemoteUpdateSettings.xml"))
            {
                MessageBox.Show("Server list saved, but application settings could not be saved.");
                return false;
            }
            savedConfiguration = CaptureConfiguration().ToArray();
            return true;
        }

        private bool TrySaveServerList(string path)
        {
            if (hasLegacyCredentials && MessageBox.Show(this,
                "These credentials were loaded from an older format that cannot verify the decryption password. Verify the credentials and keep a backup of the original file before saving. Continue?",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return false;
            if (hasUnreadableCredentials && MessageBox.Show(
                "Some saved passwords could not be decrypted. Saving will replace them with the passwords currently shown. Continue?",
                Properties.Resources.ResourceManager.GetString("UnsavedChangesTitle", Global.cultures),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                return false;
            }
            bool bIsCredential = false;
            using (System.Data.DataTable SaveTable = new System.Data.DataTable("RemoteUpdateServer"))
            {
                SaveTable.Columns.Add("Server");
                SaveTable.Columns.Add("Accept");
                SaveTable.Columns.Add("Drivers");
                SaveTable.Columns.Add("Reboot");
                SaveTable.Columns.Add("GUI");
                SaveTable.Columns.Add("Mail");
                SaveTable.Columns.Add("Username");
                SaveTable.Columns.Add("Password");
                SaveTable.Columns.Add("Enabled");
                SaveTable.Columns.Add("Bootorder");
                var tblist = GridMainWindow.Children.OfType<TextBox>().Where(tb => tb.Name.Contains("TextBoxServer_"));
                // Check if Credentials are there, if yes, then set bool to true
                for (int ii = 0; ii < tblist.Count(); ii++)
                {
                    string tmpPassword = Global.TableRuntime.Rows[ii]["Password"].ToString();
                    if (tmpPassword.Length > 0)
                    {
                        bIsCredential = true;
                        break;
                    }
                }
                // If bIsCredential is true, ask for password with which it should be saved
                string strEncryptionPassword = "";
                if (bIsCredential)
                {
                    if (!GetPassword(true, out strEncryptionPassword))
                    {
                        return false;
                    }
                }
                if (bIsCredential && strEncryptionPassword.Length == 0)
                {
                    MessageBox.Show("Enter a password to protect the saved credentials.");
                    return false;
                }
                // Create DataTable to write it to XML
                for (int ii = 0; ii < tblist.Count(); ii++)
                {
                    string tmpServername = GridMainWindow.Children.OfType<TextBox>().Where(tb => tb.Name == "TextBoxServer_" + ii).FirstOrDefault().Text;
                    string tmpPassword = Global.TableRuntime.Rows[ii]["Password"].ToString();
                    if (tmpServername.Length == 0) { continue; }
                    System.Data.DataRow dtrow = SaveTable.NewRow();
                    dtrow["Server"] = tmpServername;
                    dtrow["Accept"] = GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name == "CheckboxAccept_" + ii).FirstOrDefault().IsChecked;
                    dtrow["Drivers"] = GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name == "CheckboxDrivers_" + ii).FirstOrDefault().IsChecked;
                    dtrow["Reboot"] = GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name == "CheckboxReboot_" + ii).FirstOrDefault().IsChecked;
                    dtrow["GUI"] = GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name == "CheckboxGUI_" + ii).FirstOrDefault().IsChecked;
                    dtrow["Mail"] = GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name == "CheckboxMail_" + ii).FirstOrDefault().IsChecked;
                    dtrow["Username"] = Global.TableRuntime.Rows[ii]["Username"].ToString();
                    if (strEncryptionPassword.Length > 0)
                    {
                        string encrypted = Tasks.Encrypt(tmpPassword, tmpServername, strEncryptionPassword);
                        if (tmpPassword.Length > 0 && encrypted.Length == 0)
                        {
                            MessageBox.Show("Could not encrypt the credentials. The server list was not saved.");
                            return false;
                        }
                        dtrow["Password"] = encrypted;
                    }
                    else
                    {
                        dtrow["Password"] = "";
                    }
                    dtrow["Enabled"] = GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name == "CheckboxEnabled_" + ii).FirstOrDefault().IsChecked;
                    dtrow["Bootorder"] = ReadBootorder(Global.TableRuntime.Rows[ii]).ToString(Global.cultures);
                    SaveTable.Rows.Add(dtrow);
                }
                if (!Tasks.WriteTableToXML(SaveTable, path))
                {
                    MessageBox.Show("Could not save the server list.");
                    return false;
                }
            }
            return true;
        }

        private void SaveServersAs(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "XML files (*.xml)|*.xml",
                DefaultExt = ".xml",
                AddExtension = true,
                FileName = "RemoteUpdateServers.xml"
            };
            if (dialog.ShowDialog(this) != true) return;
            string destination = System.IO.Path.GetFullPath(dialog.FileName);
            string[] managedFiles = { "RemoteUpdateServer.xml", "RemoteUpdateSettings.xml", "RemoteUpdateScripts.xml" };
            if (managedFiles.Any(name => string.Equals(destination,
                System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name)), StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this, "Choose a separate file for the exported server list.");
                return;
            }
            TrySaveServerList(destination);
        }

        private sealed class ImportedServer
        {
            public string Name;
            public string Username;
            public string Password;
            public int Bootorder;
            public bool[] Options;
        }

        private void LoadServers(object sender, RoutedEventArgs e)
        {
            if (orderedUpdatesRunning || checkingRows.Count != 0 || Global.TableRuntime.Rows.Cast<System.Data.DataRow>()
                .Any(row => int.TryParse(row["PID"].ToString(), out int ignored)))
            {
                MessageBox.Show(this, "Wait until the current server operations finish before loading a server list.");
                return;
            }
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "XML files (*.xml)|*.xml", CheckFileExists = true };
            if (dialog.ShowDialog(this) != true) return;
            var imported = new System.Collections.Generic.List<ImportedServer>();
            bool importedLegacyCredentials = false;
            string[] options = { "Accept", "Drivers", "Reboot", "GUI", "Mail", "Enabled" };
            using (var table = new System.Data.DataTable())
            {
                try
                {
                    if (!Tasks.ReadXMLToTable(dialog.FileName, table) ||
                        new[] { "Server", "Username", "Password" }.Concat(options).Any(name => !table.Columns.Contains(name)))
                        throw new System.IO.InvalidDataException();
                    bool encrypted = table.Rows.Cast<System.Data.DataRow>().Any(row => row["Password"].ToString().Length != 0);
                    string password = "";
                    if (encrypted && (!GetPassword(false, out password) || password.Length == 0)) return;
                    foreach (System.Data.DataRow row in table.Rows)
                    {
                        string name = row["Server"].ToString();
                        if (string.IsNullOrWhiteSpace(name)) throw new System.IO.InvalidDataException();
                        bool[] values = new bool[options.Length];
                        for (int index = 0; index < options.Length; index++)
                            if (!bool.TryParse(row[options[index]].ToString(), out values[index]))
                                throw new System.IO.InvalidDataException();
                        string cipher = row["Password"].ToString();
                        if (cipher.Length != 0 && !cipher.StartsWith("RU2:", StringComparison.Ordinal))
                            importedLegacyCredentials = true;
                        string decrypted = Tasks.Decrypt(cipher, name, password);
                        if (cipher.Length != 0 && decrypted.Length == 0)
                            throw new System.Security.Cryptography.CryptographicException();
                        imported.Add(new ImportedServer { Name = name, Username = row["Username"].ToString(),
                            Password = decrypted, Bootorder = ReadBootorder(row), Options = values });
                    }
                }
                catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException ||
                    error is System.Data.DataException || error is System.Xml.XmlException || error is ArgumentException ||
                    error is InvalidOperationException || error is System.Security.Cryptography.CryptographicException)
                {
                    Tasks.WriteLogFile(2, "Could not import server list: " + error.Message);
                    MessageBox.Show(this, "The server list could not be loaded. Check the file and decryption password.");
                    return;
                }
            }
            if (MessageBox.Show(this, "Replace the current server list with the selected file? Unsaved server changes will be lost.",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            ReplaceServers(imported, options);
            hasLegacyCredentials = importedLegacyCredentials;
        }

        private void ReplaceServers(System.Collections.Generic.List<ImportedServer> imported, string[] options)
        {
            movingRows = true;
            try
            {
                for (int index = Global.TableRuntime.Rows.Count - 1; index >= 0; index--)
                {
                    Worker.InvalidateRow(index);
                    if (index > 0) Worker.RemoveBackgroundWorker(index);
                }
                dnsRequests.Clear();
                latestLookup.Clear();
                foreach (var element in GridMainWindow.Children.OfType<FrameworkElement>()
                    .Where(item => int.TryParse(item.Name.Split('_').Last(), out int index) && index > 0).ToArray())
                {
                    originalLeftMargins.Remove(element);
                    GridMainWindow.Children.Remove(element);
                }
                Global.TableRuntime.Rows.Clear();
                Global.TableRuntime.Rows.Add(Global.TableRuntime.NewRow());
                foreach (string option in options)
                    GridMainWindow.Children.OfType<CheckBox>().First(item => item.Name == "Checkbox" + option).IsChecked = false;
                TextBoxServer_0.Text = "";
                ComboBox_0.SelectedIndex = -1;
                ButtonStart_0.Content = "Update";
                HideTime(0);
                foreach (string option in options)
                    GridMainWindow.Children.OfType<CheckBox>().First(item => item.Name == "Checkbox" + option + "_0").IsChecked = option == "GUI";
                GridMainWindow.Children.OfType<ComboBox>().First(item => item.Name == "Bootorder_0").SelectedIndex = 0;
                Global.TableRuntime.Rows[0]["Bootorder"] = "0";
                for (int index = 0; index < imported.Count; index++)
                {
                    var server = imported[index];
                    var box = GridMainWindow.Children.OfType<TextBox>().First(item => item.Name == "TextBoxServer_" + index);
                    var row = Global.TableRuntime.Rows[index];
                    box.Text = server.Name;
                    row["Servername"] = server.Name;
                    row["Username"] = server.Username;
                    row["Password"] = server.Password;
                    row["Bootorder"] = server.Bootorder.ToString(Global.cultures);
                    for (int option = 0; option < options.Length; option++)
                        GridMainWindow.Children.OfType<CheckBox>().First(item => item.Name == "Checkbox" + options[option] + "_" + index).IsChecked = server.Options[option];
                    GridMainWindow.Children.OfType<ComboBox>().First(item => item.Name == "Bootorder_" + index).SelectedIndex = server.Bootorder;
                    CreateNewLine(box, null);
                }
                hasUnreadableCredentials = false;
                serverListLoadFailed = false;
                ButtonSave.IsEnabled = Global.bDirectoryWritable && !settingsLoadFailed;
                UpdateServerGridHeight();
                Worker.TimerUpdateGrid_Tick(GridMainWindow);
            }
            finally { movingRows = false; }
            for (int index = 0; index < imported.Count; index++)
                _ = ResolveServerAsync(GridMainWindow.Children.OfType<TextBox>().First(item => item.Name == "TextBoxServer_" + index));
        }
        private void CreateTextbox(string tbname, string tbtext, int tbheight, int tbwidth, int tbmarginleft, int tbmargintop)
        {
            TextBox Textbox1 = new TextBox()
            {
                Height = tbheight,
                Width = tbwidth,
                Name = tbname,
                Text = tbtext,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                VerticalAlignment = System.Windows.VerticalAlignment.Top,
                Margin = new Thickness(tbmarginleft, tbmargintop, 0, 0),
                TextWrapping = System.Windows.TextWrapping.NoWrap
            };
            Textbox1.LostFocus += TextboxLostFocus;
            Textbox1.TextChanged += ServerTextChanged;
            GridMainWindow.Children.Add(Textbox1);
        }
        private void CreateLabel(string lblname, string lblContent, int lblheight, int lblwidth, int lblmarginleft, int lblmargintop, Visibility lblvisibility)
        {
            Label Label1 = new Label()
            {
                Height = lblheight,
                Width = lblwidth,
                Name = lblname,
                Content = lblContent,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                VerticalAlignment = System.Windows.VerticalAlignment.Top,
                Margin = new Thickness(lblmarginleft, lblmargintop, 0, 0),
                Visibility = lblvisibility,
            };
            GridMainWindow.Children.Add(Label1);
        }
        private void CreateCheckbox(string cbname, int cbmarginleft, int cbmargintop, bool cbchecked)
        {
            CheckBox CheckBox1 = new CheckBox()
            {
                Name = cbname,
                IsChecked = cbchecked,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                VerticalAlignment = System.Windows.VerticalAlignment.Top,
                Margin = new Thickness(cbmarginleft, cbmargintop, 0, 0),
            };
            if (cbname.StartsWith("CheckboxAccept_", StringComparison.Ordinal) || cbname.StartsWith("CheckboxGUI_", StringComparison.Ordinal))
            {
                CheckBox1.Checked += CheckboxChangedGUIAccept;
                CheckBox1.Unchecked += CheckboxChangedGUIAccept;
            }
            else
            {
                CheckBox1.Unchecked += CheckBoxChangedServer;
            }
            GridMainWindow.Children.Add(CheckBox1);
        }
        private void CreateButton(string btnname, string btntext, int btnwidth, int btnmarginleft, int rtmargintop, RoutedEventHandler btnevent, System.Windows.Visibility btnvisibility)
        {
            Button Button1 = new Button()
            {
                Name = btnname,
                Width = btnwidth,
                Content = btntext,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                VerticalAlignment = System.Windows.VerticalAlignment.Top,
                Margin = new Thickness(btnmarginleft, rtmargintop, 0, 0),
                Visibility = btnvisibility
            };
            if (btnname.StartsWith("ButtonCredentials_", StringComparison.Ordinal) ||
                btnname.StartsWith("ButtonStart_", StringComparison.Ordinal) ||
                btnname.StartsWith("ButtonTime_", StringComparison.Ordinal))
            {
                Button1.Height = 20;
                Button1.Padding = new Thickness(4, 0, 4, 0);
            }
            Button1.Click += btnevent;
            GridMainWindow.Children.Add(Button1);
        }
        private void CreateRectangle(string rtname, int rtheight, double rtwidth, int rtmarginleft, int rtmargintop, SolidColorBrush rtfill, int rtstroke)
        {
            Rectangle Rectangle1 = new Rectangle()
            {
                Name = rtname,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
                VerticalAlignment = System.Windows.VerticalAlignment.Top,
                Height = rtheight,
                Width = rtwidth,
                Margin = new Thickness(rtmarginleft, rtmargintop, 0, 0),
                Fill = rtfill,
                StrokeThickness = rtstroke,
            };
            Panel.SetZIndex(Rectangle1, -3);
            GridMainWindow.Children.Add(Rectangle1);
        }
        private void CreateGifImage(string strname, int imarginleft, int imargintop)
        {
            GifImage GifImage1 = new GifImage()
            {
                Name = strname,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                VerticalAlignment = System.Windows.VerticalAlignment.Top,
                Width = 20,
                Height = 20,
                Margin = new Thickness(imarginleft, imargintop, 0, 0),
                AutoStart = false,
                Visibility = Visibility.Hidden
            };
            GridMainWindow.Children.Add(GifImage1);
        }
        private void CreateComboBox(string strname, int imarginleft, int imargintop, SelectionChangedEventHandler btnevent)
        {
            ComboBox ComboBox1 = new ComboBox()
            {
                Name = strname,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                VerticalAlignment = System.Windows.VerticalAlignment.Top,
                Width = 88,
                Height = 20,
                Margin = new Thickness(imarginleft, imargintop, 0, 0)
                // Panel.ZIndex="-1"
            };
            Panel.SetZIndex(ComboBox1, -1);
            ComboBox1.ItemsSource = new System.Collections.Generic.List<string> { "Update", "Pending", "Reboot", "Script" };
            ComboBox1.SelectionChanged += btnevent;
            GridMainWindow.Children.Add(ComboBox1);
        }
        /// <summary>
        /// Event Function that calls two functions for Textbox LostFocus Handling
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private static readonly SemaphoreSlim DnsSlots = new SemaphoreSlim(4);
        private readonly System.Collections.Generic.Dictionary<int, object> dnsRequests = new System.Collections.Generic.Dictionary<int, object>();
        private readonly System.Collections.Generic.Dictionary<int, System.Threading.Tasks.Task> latestLookup =
            new System.Collections.Generic.Dictionary<int, System.Threading.Tasks.Task>();

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            Loaded -= MainWindow_Loaded;
            var lookups = GridMainWindow.Children.OfType<TextBox>()
                .Where(box => box.Name.StartsWith("TextBoxServer_", StringComparison.Ordinal))
                .Select(box => ResolveServerAsync(box)).ToArray();
            await System.Threading.Tasks.Task.WhenAll(lookups.Concat(new[] { RefreshWinRMStatusAsync() })).ConfigureAwait(true);
        }

        private async void TextboxLostFocus(object sender, RoutedEventArgs e)
        {
            var box = (TextBox)sender;
            box.Text = box.Text.Trim();
            CreateNewLine(sender, e);
            await ResolveServerAsync(box).ConfigureAwait(true);
        }

        private void ServerTextChanged(object sender, TextChangedEventArgs e)
        {
            var box = (TextBox)sender;
            string buttonName = "ButtonDelete_" + box.Name.Split('_')[1];
            var button = GridMainWindow.Children.OfType<Button>().FirstOrDefault(item => item.Name == buttonName);
            if (button != null)
                button.Visibility = string.IsNullOrWhiteSpace(box.Text) ? Visibility.Hidden : Visibility.Visible;
        }

        private System.Threading.Tasks.Task ResolveServerAsync(TextBox box)
        {
            int line = int.Parse(box.Name.Split('_')[1], Global.cultures);
            return latestLookup[line] = ResolveServerAsync(box, line);
        }

        private async System.Threading.Tasks.Task ResolveServerAsync(TextBox box, int line)
        {
            var row = Global.TableRuntime.Rows[line];
            string server = box.Text;
            var request = new object();
            dnsRequests[line] = request;
            if (server != row["Servername"].ToString())
            {
                row["IP"] = "";
                row["Ping"] = "";
                row["Uptime"] = "";
            }
            row["Servername"] = server;
            await DnsSlots.WaitAsync().ConfigureAwait(true);
            try
            {
                if (!IsLoaded || !dnsRequests.TryGetValue(line, out var current) || current != request || box.Text != server) return;
                string address = await System.Threading.Tasks.Task.Run(() => Tasks.GetIPfromHostname(server)).ConfigureAwait(true);
                if (IsLoaded && dnsRequests.TryGetValue(line, out current) && current == request && box.Text == server)
                    row["IP"] = address;
            }
            finally
            {
                DnsSlots.Release();
            }
        }
        /// <summary>
        /// Creates a new Line of Controls when it is the last one
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void CreateNewLine(object sender, RoutedEventArgs e)
        {
            TextBox tborigin = sender as TextBox;
            if (tborigin.Text.Length == 0) { return; }
            var list = GridMainWindow.Children.OfType<TextBox>().Where(tb => tb.Name.Contains((sender as TextBox).Name.Split('_')[0])).ToArray();
            // Compare the sender and the last element if the Textbox Name is the same
            if (tborigin.Name == list[list.Length - 1].Name)
            {
                // Textbox Servername creation
                CreateTextbox("TextBoxServer_" + list.Length, "", 18, 120, 20, 30 * (list.Length + 1));
                // Uptime Label creation
                CreateLabel("LabelUptime_" + list.Length, "", 26, 90, 150, 30 * (list.Length + 1) - 4, Visibility.Visible);
                // Accept Checkbox creation
                CreateCheckbox("CheckboxAccept_" + list.Length, 250, 30 * (list.Length + 1), false);
                // Drivers Checkbox creation
                CreateCheckbox("CheckboxDrivers_" + list.Length, 310, 30 * (list.Length + 1), false);
                // Reboot Checkbox creation
                CreateCheckbox("CheckboxReboot_" + list.Length, 370, 30 * (list.Length + 1), false);
                // GUI Checkbox creation
                CreateCheckbox("CheckboxGUI_" + list.Length, 430, 30 * (list.Length + 1), true);
                // Mail Checkbox creation
                CreateCheckbox("CheckboxMail_" + list.Length, 490, 30 * (list.Length + 1), false);
                // Credentials Button creation
                CreateButton("ButtonCredentials_" + list.Length, "Credentials", 70, 530, 30 * ((list.Length + 1) - 1) + 29, new RoutedEventHandler(GetCredentials), System.Windows.Visibility.Visible);
                // Start Button creation
                CreateButton("ButtonStart_" + list.Length, "Update", 70, 620, 30 * ((list.Length + 1) - 1) + 29, new RoutedEventHandler(ButtonStartClick), System.Windows.Visibility.Visible);
                // Time Button creation
                CreateButton("ButtonTime_" + list.Length, "12:12:12", 70, 620, 30 * ((list.Length + 1) - 1) + 29, new RoutedEventHandler(ButtonTime_Click), System.Windows.Visibility.Hidden);
                // ComboBox creation
                CreateComboBox("ComboBox_" + list.Length, 620, 30 * ((list.Length + 1) - 1) + 29, new SelectionChangedEventHandler(ComboBox_SelectionChanged));
                // Enabled Checkbox creation
                CreateCheckbox("CheckboxEnabled_" + list.Length, 740, 30 * (list.Length + 1), false);
                CreateButton("ButtonDelete_" + list.Length, "X", 26, 782, 30 * list.Length + 28, DeleteRow_Click, Visibility.Hidden);
                if ((list.Length + 1) % 2 == 0)
                {
                    // Light Grey Rectangle creation
                    CreateRectangle("BackgroundRectangle_" + list.Length, 30, double.NaN, 0, 24 + 30 * list.Length, new SolidColorBrush(Color.FromRgb(238, 242, 247)), 0);
                    CreateGifImage("gifImage_" + list.Length, 710, 30 * ((list.Length + 1) - 1) + 29);
                }
                else
                {
                    CreateGifImage("gifImage_" + list.Length, 710, 30 * ((list.Length + 1) - 1) + 29);
                }
                System.Data.DataRow dtrow = Global.TableRuntime.NewRow();
                dtrow["Servername"] = "";
                dtrow["IP"] = "";
                dtrow["Username"] = "";
                dtrow["Password"] = "";
                Global.TableRuntime.Rows.Add(dtrow);
                CreateBootorderCombo(list.Length);
                ApplyBootorderLayout();
                Worker.CreateBackgroundWorker(list.Length);
                UpdateServerGridHeight();
            }
        }

        private void UpdateServerGridHeight()
        {
            ServerGrid.MinHeight = Math.Max(200, 125 + Global.TableRuntime.Rows.Count * 30);
        }

        private bool movingRows;

        private void DeleteRow_Click(object sender, RoutedEventArgs e)
        {
            int line = int.Parse(((Button)sender).Name.Split('_')[1], Global.cultures);
            int last = Global.TableRuntime.Rows.Count - 1;
            var boxes = GridMainWindow.Children.OfType<TextBox>().Where(box => box.Name.StartsWith("TextBoxServer_", StringComparison.Ordinal))
                .ToDictionary(box => box.Name, StringComparer.Ordinal);
            if (boxes["TextBoxServer_" + line].Text.Length == 0) return;
            if (checkingRows.Count != 0 || Global.TableRuntime.Rows.Cast<System.Data.DataRow>()
                .Any(row => int.TryParse(row["PID"].ToString(), out int ignored)))
            {
                MessageBox.Show(this, "Wait until the current server operations finish before deleting a row.");
                return;
            }

            var checks = GridMainWindow.Children.OfType<CheckBox>().ToDictionary(box => box.Name, StringComparer.Ordinal);
            var buttons = GridMainWindow.Children.OfType<Button>().ToDictionary(button => button.Name, StringComparer.Ordinal);
            var combos = GridMainWindow.Children.OfType<ComboBox>().ToDictionary(combo => combo.Name, StringComparer.Ordinal);
            string[] options = { "Accept", "Drivers", "Reboot", "GUI", "Mail", "Enabled" };
            movingRows = true;
            try
            {
                for (int index = line; index <= last; index++)
                {
                    Worker.InvalidateRow(index);
                    dnsRequests[index] = new object();
                    latestLookup.Remove(index);
                }
                for (int index = line; index < last; index++)
                {
                    Global.TableRuntime.Rows[index].ItemArray = Global.TableRuntime.Rows[index + 1].ItemArray;
                    boxes["TextBoxServer_" + index].Text = boxes["TextBoxServer_" + (index + 1)].Text;
                    foreach (string option in options)
                        checks["Checkbox" + option + "_" + index].IsChecked = checks["Checkbox" + option + "_" + (index + 1)].IsChecked;
                    combos["ComboBox_" + index].SelectedIndex = combos["ComboBox_" + (index + 1)].SelectedIndex;
                    combos["Bootorder_" + index].SelectedIndex = combos["Bootorder_" + (index + 1)].SelectedIndex;
                    buttons["ButtonStart_" + index].Content = buttons["ButtonStart_" + (index + 1)].Content;
                    HideTime(index);
                }
                if (last == 0)
                {
                    Global.TableRuntime.Rows[0].ItemArray = new object[Global.TableRuntime.Columns.Count];
                    boxes["TextBoxServer_0"].Text = "";
                    foreach (string option in options) checks["Checkbox" + option + "_0"].IsChecked = option == "GUI";
                    combos["Bootorder_0"].SelectedIndex = 0;
                    Global.TableRuntime.Rows[0]["Bootorder"] = "0";
                    HideTime(0);
                }
                else
                {
                    Worker.RemoveBackgroundWorker(last);
                    Global.TableRuntime.Rows.RemoveAt(last);
                    foreach (var element in GridMainWindow.Children.OfType<FrameworkElement>()
                        .Where(item => item.Name.EndsWith("_" + last.ToString(Global.cultures), StringComparison.Ordinal)).ToArray())
                    {
                        originalLeftMargins.Remove(element);
                        GridMainWindow.Children.Remove(element);
                    }
                    dnsRequests.Remove(last);
                }
            }
            finally
            {
                movingRows = false;
            }
            foreach (string option in options)
            {
                var master = checks["Checkbox" + option];
                if (master.IsChecked == true && Enumerable.Range(0, Global.TableRuntime.Rows.Count)
                    .Any(index => checks["Checkbox" + option + "_" + index].IsChecked != true))
                {
                    master.Unchecked -= CheckBoxChanged;
                    master.IsChecked = false;
                    master.Unchecked += CheckBoxChanged;
                }
            }
            UpdateServerGridHeight();
            Worker.TimerUpdateGrid_Tick(GridMainWindow);
            for (int index = line; index < Global.TableRuntime.Rows.Count; index++)
            {
                var box = boxes["TextBoxServer_" + index];
                if (box.Text.Length != 0 && Global.TableRuntime.Rows[index]["IP"].ToString().Length == 0)
                    _ = ResolveServerAsync(box);
            }
        }
        private void GetCredentials(object sender, RoutedEventArgs e)
        {
            int iLabelID = Int32.Parse((sender as Button).Name.Split('_')[1], Global.cultures);
            string tmpServer = Global.TableRuntime.Rows[iLabelID]["Servername"].ToString().ToUpper(Global.cultures);
            Credentials AskCred = new Credentials(iLabelID);
            AskCred.Title = tmpServer + " Credentials";
            AskCred.ShowDialog();
        }
        private static bool GetPassword(bool bEncrypt, out string strCryptPassword)
        {
            Password AskPassword = new Password(bEncrypt);
            if (AskPassword.ShowDialog() == true)
            {
                strCryptPassword = AskPassword.PasswordBoxPassword.Password.ToString(Global.cultures);
                return true;
            }
            else
            {
                strCryptPassword = "";
                return false;
            }
        }
        private readonly System.Collections.Generic.HashSet<int> checkingRows = new System.Collections.Generic.HashSet<int>();
        private System.Threading.Tasks.Task lastConnectionCheck = System.Threading.Tasks.Task.CompletedTask;

        private async System.Threading.Tasks.Task CheckAndStartAsync(int line, string action, bool requireAddress)
        {
            if (!checkingRows.Add(line)) return;
            var button = GridMainWindow.Children.OfType<Button>().First(item => item.Name == "ButtonStart_" + line);
            var serverBox = GridMainWindow.Children.OfType<TextBox>().First(item => item.Name == "TextBoxServer_" + line);
            var row = Global.TableRuntime.Rows[line];
            var target = new Tasks.ConnectionTarget(row, Global.TableSettings.Rows[0]["PSVirtualAccountName"].ToString());
            bool IsCurrent() => IsLoaded && target.Matches(row) && serverBox.Text == target.Server;

            button.IsEnabled = false;
            try
            {
                bool update = action == "Update";
                var options = update ? Tasks.CaptureUpdateOptions(line, GridMainWindow, target) : null;
                var previous = lastConnectionCheck;
                var completed = new System.Threading.Tasks.TaskCompletionSource<bool>(
                    System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                lastConnectionCheck = completed.Task;
                try
                {
                    await previous.ConfigureAwait(true);
                    if (latestLookup.TryGetValue(line, out var lookup) && !lookup.IsCompleted)
                        await lookup.ConfigureAwait(true);
                    if (!IsLoaded || !target.MatchesIdentity(row) || serverBox.Text != target.Server) return;
                    target = new Tasks.ConnectionTarget(row, target.Configuration);
                    if (requireAddress && target.Address.Length == 0) return;
                    if (!IsCurrent()) return;
                    if (action == "Reboot")
                    {
                        if (target.Address.Length > 0)
                            await System.Threading.Tasks.Task.Run(() => Tasks.StartReboot(target)).ConfigureAwait(true);
                        return;
                    }
                    string failure = null;
                    bool ready = await System.Threading.Tasks.Task.Run(() =>
                        Tasks.CheckPSConnection(target)).ConfigureAwait(true);
                    if (!IsCurrent()) return;
                    if (!ready)
                        ready = await System.Threading.Tasks.Task.Run(() =>
                            Tasks.CreatePSConnectionPrerequisites(target, out failure)).ConfigureAwait(true);
                    if (!IsCurrent()) return;
                    if (!ready)
                    {
                        if (update) row["PID"] = "error";
                        Tasks.UpdateStatusGUI(line, "error", GridMainWindow);
                        MessageBox.Show(this, "Can't connect to " + target.Server + " (" + failure +
                            "). Please check your credentials, firewall rules and WinRM settings.");
                        return;
                    }
                    if (update)
                    {
                        _ = Tasks.OpenPowerShellUpdate(line, GridMainWindow, target, options);
                    }
                    else
                    {
                        string status = await System.Threading.Tasks.Task.Run(() => Tasks.AskPendingStatus(target)).ConfigureAwait(true);
                        if (IsCurrent()) Tasks.UpdateStatusGUI(line, status, GridMainWindow);
                    }
                }
                finally
                {
                    completed.SetResult(true);
                }
            }
            catch (Exception error) when (error is System.Management.Automation.RuntimeException ||
                error is InvalidOperationException || error is System.Security.Cryptography.CryptographicException ||
                error is System.ComponentModel.Win32Exception || error is System.IO.IOException)
            {
                Tasks.WriteLogFile(2, "Request for " + target.Server + " failed: " + error.Message);
                if (IsCurrent()) Tasks.UpdateStatusGUI(line, "error", GridMainWindow);
            }
            finally
            {
                checkingRows.Remove(line);
                button.IsEnabled = true;
            }
        }
        private void ButtonTime_Click(object sender, RoutedEventArgs e)
        {
            HideTime(Int32.Parse((sender as Button).Name.Split('_')[1], Global.cultures));
        }

        private bool orderedUpdatesRunning;

        private static async System.Threading.Tasks.Task<T> AwaitRemoteReadAsync<T>(System.Threading.Tasks.Task<T> operation)
        {
            if (await System.Threading.Tasks.Task.WhenAny(operation, System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(60))).ConfigureAwait(true) != operation)
            {
                _ = operation.ContinueWith(task => Tasks.WriteLogFile(2, "Timed-out remote read failed: " + task.Exception.GetBaseException().Message),
                    System.Threading.CancellationToken.None, System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted,
                    System.Threading.Tasks.TaskScheduler.Default);
                throw new TimeoutException();
            }
            return await operation.ConfigureAwait(true);
        }

        private async System.Threading.Tasks.Task<bool> InstallOrderedAsync(int line)
        {
            var row = Global.TableRuntime.Rows[line];
            var serverBox = GridMainWindow.Children.OfType<TextBox>().First(item => item.Name == "TextBoxServer_" + line);
            if (latestLookup.TryGetValue(line, out var lookup) && !lookup.IsCompleted)
                await lookup.ConfigureAwait(true);
            var target = new Tasks.ConnectionTarget(row, Global.TableSettings.Rows[0]["PSVirtualAccountName"].ToString());
            if (!IsLoaded || target.Address.Length == 0 || serverBox.Text != target.Server)
            {
                Tasks.WriteLogFile(2, "Update preparation failed: no valid address for " + target.Server);
                Tasks.UpdateStatusGUI(line, "error", GridMainWindow);
                return false;
            }
            try
            {
                string failure = null;
                bool ready = await System.Threading.Tasks.Task.Run(() => Tasks.CheckPSConnection(target)).ConfigureAwait(true);
                if (!ready)
                    ready = await System.Threading.Tasks.Task.Run(() => Tasks.CreatePSConnectionPrerequisites(target, out failure)).ConfigureAwait(true);
                if (!ready || !IsLoaded || !target.Matches(row) || serverBox.Text != target.Server)
                {
                    Tasks.WriteLogFile(2, "Update preparation failed for " + target.Server + ": " + failure);
                    Tasks.UpdateStatusGUI(line, "error", GridMainWindow);
                    return false;
                }
                var options = Tasks.CaptureUpdateOptions(line, GridMainWindow, target, true);
                return await Tasks.OpenPowerShellUpdate(line, GridMainWindow, target, options).ConfigureAwait(true);
            }
            catch (Exception error) when (error is System.Management.Automation.RuntimeException || error is InvalidOperationException ||
                error is System.Security.Cryptography.CryptographicException || error is System.ComponentModel.Win32Exception || error is System.IO.IOException)
            {
                Tasks.WriteLogFile(2, "Ordered update failed for " + target.Server + ": " + error.Message);
                Tasks.UpdateStatusGUI(line, "error", GridMainWindow);
                return false;
            }
        }

        private async System.Threading.Tasks.Task<bool> RestartOrderedAsync(int line)
        {
            var reboot = GridMainWindow.Children.OfType<CheckBox>().First(item => item.Name == "CheckboxReboot_" + line);
            if (reboot.IsChecked != true) return true;
            var row = Global.TableRuntime.Rows[line];
            var target = new Tasks.ConnectionTarget(row, Global.TableSettings.Rows[0]["PSVirtualAccountName"].ToString());
            try
            {
                Tasks.UpdateStatusGUI(line, "progress", GridMainWindow);
                string pending = await AwaitRemoteReadAsync(System.Threading.Tasks.Task.Run(() => Tasks.AskPendingStatus(target))).ConfigureAwait(true);
                if (pending == "clear")
                {
                    Tasks.WriteLogFile(0, "No reboot required for " + target.Server);
                    Tasks.UpdateStatusGUI(line, "finished", GridMainWindow);
                    return true;
                }
                if (pending != "pending")
                {
                    Tasks.WriteLogFile(2, "Could not determine whether a reboot is required for " + target.Server);
                    Tasks.UpdateStatusGUI(line, "error", GridMainWindow);
                    return false;
                }
                var previousBoot = await AwaitRemoteReadAsync(System.Threading.Tasks.Task.Run(() => Tasks.GetBootTime(target))).ConfigureAwait(true);
                await System.Threading.Tasks.Task.Run(() => Tasks.ScheduleOrderedReboot(target)).ConfigureAwait(true);
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                while (IsLoaded && elapsed.Elapsed < TimeSpan.FromMinutes(30))
                {
                    await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(true);
                    try
                    {
                        var currentBoot = await AwaitRemoteReadAsync(System.Threading.Tasks.Task.Run(() => Tasks.GetBootTime(target))).ConfigureAwait(true);
                        if (currentBoot > previousBoot)
                        {
                            Tasks.UpdateStatusGUI(line, "finished", GridMainWindow);
                            return true;
                        }
                    }
                    catch (Exception error) when (error is System.Management.Automation.RuntimeException || error is InvalidOperationException || error is TimeoutException)
                    {
                        Tasks.WriteLogFile(0, "Waiting for " + target.Server + ": " + error.Message, true);
                    }
                }
                Tasks.WriteLogFile(2, "Restart confirmation timed out for " + target.Server);
            }
            catch (Exception error) when (error is System.Management.Automation.RuntimeException || error is InvalidOperationException || error is TimeoutException)
            {
                Tasks.WriteLogFile(2, "Restart failed for " + target.Server + ": " + error.Message);
            }
            Tasks.UpdateStatusGUI(line, "error", GridMainWindow);
            return false;
        }

        private async System.Threading.Tasks.Task RunOrderedUpdatesAsync(int[] lines, bool strictInstall)
        {
            if (lines.GroupBy(index => Global.TableRuntime.Rows[index]["Servername"].ToString().Trim(), StringComparer.OrdinalIgnoreCase)
                .Any(group => group.Count() > 1))
            {
                MessageBox.Show(this, "Remove duplicate servers before starting ordered updates.");
                return;
            }
            if (strictInstall && lines.Where(index => ReadBootorder(Global.TableRuntime.Rows[index]) > 0)
                .Any(index => GridMainWindow.Children.OfType<CheckBox>().First(item => item.Name == "CheckboxReboot_" + index).IsChecked != true))
            {
                MessageBox.Show(this, "Enable Reboot for all ordered servers before using strict install order.");
                return;
            }
            if (checkingRows.Count != 0 || Global.TableRuntime.Rows.Cast<System.Data.DataRow>()
                .Any(row => int.TryParse(row["PID"].ToString(), out int ignored)))
            {
                MessageBox.Show(this, "Wait until the current server operations finish before starting ordered updates.");
                return;
            }
            string arguments = Global.TableSettings.Rows[0]["PSWUCommands"].ToString();
            var parsed = System.Management.Automation.Language.Parser.ParseInput("Install-WindowsUpdate " + arguments,
                out System.Management.Automation.Language.Token[] tokens,
                out System.Management.Automation.Language.ParseError[] errors);
            string[] rebootParameters = { "AutoReboot", "IgnoreReboot", "Reboot" };
            bool rebootParameter = parsed.FindAll(node => node is System.Management.Automation.Language.CommandParameterAst, true)
                .Cast<System.Management.Automation.Language.CommandParameterAst>()
                .Any(parameter => rebootParameters.Any(name => name.StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase)));
            if (errors.Length != 0 || rebootParameter || System.Text.RegularExpressions.Regex.IsMatch(arguments, @"(?i)\brestart\b"))
            {
                MessageBox.Show(this, "Check PS WU Commands for syntax errors and remove reboot arguments before starting ordered updates.");
                return;
            }
            orderedUpdatesRunning = true;
            ServerGrid.IsEnabled = false;
            bool failed = false;
            try
            {
                var installations = new System.Collections.Generic.Dictionary<int, System.Threading.Tasks.Task<bool>>();
                foreach (int line in lines.Where(index => !strictInstall || ReadBootorder(Global.TableRuntime.Rows[index]) == 0))
                    installations.Add(line, InstallOrderedAsync(line));

                var independent = lines.Where(index => ReadBootorder(Global.TableRuntime.Rows[index]) == 0)
                    .Select(async index => await installations[index].ConfigureAwait(true) && await RestartOrderedAsync(index).ConfigureAwait(true)).ToArray();
                bool orderedSuccess = true;
                foreach (var group in lines.Where(index => ReadBootorder(Global.TableRuntime.Rows[index]) > 0)
                    .GroupBy(index => ReadBootorder(Global.TableRuntime.Rows[index])).OrderBy(group => group.Key))
                {
                    int[] members = group.ToArray();
                    if (strictInstall)
                        foreach (int line in members) installations.Add(line, InstallOrderedAsync(line));
                    bool[] installed = await System.Threading.Tasks.Task.WhenAll(members.Select(index => installations[index])).ConfigureAwait(true);
                    if (installed.Any(success => !success)) { orderedSuccess = false; break; }
                    bool[] restarted = await System.Threading.Tasks.Task.WhenAll(members.Select(RestartOrderedAsync)).ConfigureAwait(true);
                    if (restarted.Any(success => !success)) { orderedSuccess = false; break; }
                }
                bool[] independentResults = await System.Threading.Tasks.Task.WhenAll(independent).ConfigureAwait(true);
                await System.Threading.Tasks.Task.WhenAll(installations.Values).ConfigureAwait(true);
                failed = !orderedSuccess || independentResults.Any(success => !success);
            }
            finally
            {
                ServerGrid.IsEnabled = true;
                orderedUpdatesRunning = false;
            }
            if (failed)
                MessageBox.Show(this, "Ordered updates stopped because an installation or restart failed. Check the log before continuing.");
        }

        private async void ButtonStartClick(object sender, RoutedEventArgs e)
        {
            string strButtonLine = (sender as Button).Name.Split('_')[1];
            string strButtonFunction = (sender as Button).Content.ToString().Split(' ')[0];
            string strScriptBlock = "";
            if (strButtonFunction == "Script")
            {
                PSScript GetScript = new PSScript();
                GetScript.ShowDialog();
                if (GetScript.DialogResult == true)
                {
                    strScriptBlock = GetScript.TextBoxScript.Text;
                }
                else
                {
                    return;
                }
            }
            if (strButtonLine == "All")
            {
                if (strButtonFunction == "Update" && bool.TryParse(Global.TableSettings.Rows[0]["StrictBootorder"].ToString(), out bool ordered) && ordered)
                {
                    int[] lines = Enumerable.Range(0, Global.TableRuntime.Rows.Count)
                        .Where(index => GridMainWindow.Children.OfType<CheckBox>().First(item => item.Name == "CheckboxEnabled_" + index).IsChecked == true &&
                            Global.TableRuntime.Rows[index]["Servername"].ToString().Length != 0).ToArray();
                    bool strictInstall = bool.TryParse(Global.TableSettings.Rows[0]["StrictInstallorder"].ToString(), out bool strict) && strict;
                    await RunOrderedUpdatesAsync(lines, strictInstall).ConfigureAwait(true);
                    return;
                }
                var requests = new System.Collections.Generic.List<System.Threading.Tasks.Task>();
                for (int ii = 0; ii < Global.TableRuntime.Rows.Count; ii++)
                {
                    if ((bool)GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name == "CheckboxEnabled_" + ii.ToString(Global.cultures)).FirstOrDefault().IsChecked)
                    {
                        if (Global.TableRuntime.Rows[ii]["Servername"].ToString().Length != 0 &&
                            (Global.TableRuntime.Rows[ii]["IP"].ToString().Length != 0 ||
                             (strButtonFunction != "Script" && latestLookup.TryGetValue(ii, out var lookup) && !lookup.IsCompleted)))
                        {
                            requests.Add(ButtonClickedAsync(ii, strButtonFunction, strScriptBlock, true));
                        }
                    }
                }
                await System.Threading.Tasks.Task.WhenAll(requests).ConfigureAwait(true);
            }
            else
            {
                await ButtonClickedAsync(Int32.Parse(strButtonLine, Global.cultures), strButtonFunction, strScriptBlock).ConfigureAwait(true);
            }
        }
        private async System.Threading.Tasks.Task ButtonClickedAsync(int line, string btnContent, string strScript, bool requireAddress = false)
        {
            string strTmpServername = Global.TableRuntime.Rows[line]["Servername"].ToString().ToUpper(Global.cultures);
            if (strTmpServername.Length == 0 || checkingRows.Contains(line) ||
                int.TryParse(Global.TableRuntime.Rows[line]["PID"].ToString(), out int ignored))
            {
                return;
            }
            switch (btnContent)
            {
                case "Update":
                case "Pending":
                case "Reboot":
                    await CheckAndStartAsync(line, btnContent, requireAddress).ConfigureAwait(true);
                    return;
                case "Script":
                    Tasks.OpenPowerShellScript(line, GridMainWindow, strScript);
                    return;
                default:
                    return;
            }
        }
        private void ButtonSettings_Click(object sender, RoutedEventArgs e)
        {
            RemoteUpdate.Settings ShowSettings = new RemoteUpdate.Settings();
            ShowSettings.ShowDialog();
            ApplyBootorderLayout();
        }
        private void ButtonAbout_Click(object sender, RoutedEventArgs e)
        {
            RemoteUpdate.About ShowAbout = new RemoteUpdate.About(Global.TableSettings.Rows[0]["PSVirtualAccountName"].ToString());
            ShowAbout.ShowDialog();
        }
        private void CheckboxChangedGUIAccept(object sender, RoutedEventArgs e)
        {
            if (movingRows) return;
            string strCheckBoxName = (sender as CheckBox).Name.Split('_')[0];
            string line = (sender as CheckBox).Name.Split('_')[1];
            bool bCheckBoxState = (bool)(sender as CheckBox).IsChecked;
            // If CheckboxAccept and Unchecked
            if (strCheckBoxName == "CheckboxAccept" && !bCheckBoxState)
            {
                GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name == "CheckboxGUI_" + line).FirstOrDefault().IsChecked = true;
                CheckBoxChangedServer(sender, e);
            }
            // If CheckboxGUI and Unchecked
            else if (strCheckBoxName == "CheckboxGUI" && !bCheckBoxState)
            {
                GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name == "CheckboxAccept_" + line).FirstOrDefault().IsChecked = true;
                CheckBoxChangedServer(sender, e);
                // If CheckboxGUI and Checked
            }
        }
        private async void ButtonFixIt_Click(object sender, RoutedEventArgs e)
        {
            Fixit ShowFixit = new Fixit();
            ShowFixit.ShowDialog();
            if (ShowFixit.DialogResult == true)
            {
                if (Tasks.IsAdministrator())
                {
                    if ((bool)ShowFixit.WinRMServiceStartupType.IsChecked)
                    {
                        Tasks.SetServiceStartup("winrm", "auto");
                    }
                    if ((bool)ShowFixit.WinRMServiceStart.IsChecked)
                    {
                        Tasks.StartService("winrm");
                    }
                    if ((bool)ShowFixit.WinRMTrustedHosts.IsChecked)
                    {
                        Tasks.SetTrustedHosts("*");
                    }
                    await RefreshWinRMStatusAsync().ConfigureAwait(true);
                }
                else
                {
                    string strArguments = "";
                    if ((bool)ShowFixit.WinRMServiceStartupType.IsChecked)
                    {
                        strArguments += "WinRMService ";
                    }
                    if ((bool)ShowFixit.WinRMServiceStart.IsChecked)
                    {
                        strArguments += "WinRMStart ";
                    }
                    if ((bool)ShowFixit.WinRMTrustedHosts.IsChecked)
                    {
                        strArguments += "TrustedHosts";
                    }
                    if (strArguments.Length > 0)
                    {
                        Tasks.Elevate(strArguments);
                        await RefreshWinRMStatusAsync().ConfigureAwait(true);
                    }
                }
            }
        }
        private int winrmStatusRequest;
        private async System.Threading.Tasks.Task RefreshWinRMStatusAsync()
        {
            int request = ++winrmStatusRequest;
            string message = null;
            bool ready = await System.Threading.Tasks.Task.Run(() => Tasks.CheckWinRMStatus(out message)).ConfigureAwait(true);
            if (!IsLoaded || request != winrmStatusRequest) return;
            TextboxInfoMessage.Text = message;
            ButtonFixIt.Visibility = ready ? Visibility.Hidden : Visibility.Visible;
            TextboxInfoMessage.Margin = new Thickness(ready ? 24 : 60, 0, 315, 0);
        }
        private string stagedUpdate;
        private Action cancelUpdateDownload;

        private async void LabelUpdate_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (cancelUpdateDownload != null) return;
            LabelUpdate.IsEnabled = false;
            try
            {
                using (var updateDownload = new System.Net.WebClient())
                {
                    cancelUpdateDownload = updateDownload.CancelAsync;
                    var url = new Uri("https://github.com/aimaat/RemoteUpdate/releases/latest/download/RemoteUpdate.exe");
                    byte[] download = await updateDownload.DownloadDataTaskAsync(url).ConfigureAwait(true);
                    if (!IsLoaded) return;
                    stagedUpdate = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                        "RemoteUpdate-" + System.IO.Path.GetRandomFileName() + ".stage");
                    using (var stream = new System.IO.FileStream(stagedUpdate, System.IO.FileMode.CreateNew,
                        System.IO.FileAccess.Write, System.IO.FileShare.None))
                        stream.Write(download, 0, download.Length);
                    Tasks.ValidateUpdate(stagedUpdate);
                    Close();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is System.Net.WebException || error is System.IO.IOException ||
                error is UnauthorizedAccessException || error is BadImageFormatException || error is System.IO.InvalidDataException)
            {
                if (IsLoaded) MessageBox.Show(this, error.Message);
            }
            finally
            {
                cancelUpdateDownload = null;
                LabelUpdate.IsEnabled = true;
                if (stagedUpdate != null)
                {
                    try { System.IO.File.Delete(stagedUpdate); }
                    catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException)
                    { Tasks.WriteLogFile(1, "Could not remove staged update: " + error.Message); }
                    stagedUpdate = null;
                }
            }
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (e == null) throw new ArgumentNullException(nameof(e));
            base.OnClosing(e);
            if (e.Cancel) return;
            if (stagedUpdate == null)
            {
                cancelUpdateDownload?.Invoke();
                return;
            }
            try
            {
                Tasks.StartUpdateInstaller(stagedUpdate);
                stagedUpdate = null; // The installer now owns the file.
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception || error is InvalidOperationException ||
                error is System.IO.IOException || error is UnauthorizedAccessException)
            {
                e.Cancel = true;
                MessageBox.Show(this, error.Message);
            }
        }

        private void ComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (movingRows) return;
            string strline = (sender as ComboBox).Name.Split('_')[1];
            if (strline == "All")
            {
                ButtonStart_All.Content = (sender as ComboBox).SelectedItem.ToString();
            }
            else
            {
                int line = Int32.Parse(strline, Global.cultures);
                GridMainWindow.Children.OfType<Button>().Where(btn => btn.Name.Equals("ButtonStart_" + line.ToString(Global.cultures), StringComparison.Ordinal)).FirstOrDefault().Content = (sender as ComboBox).SelectedItem.ToString();
                HideTime(line);
            }
        }

        private void HideTime(int line)
        {
            GridMainWindow.Children.OfType<Button>().Where(btn => btn.Name.Equals("ButtonTime_" + line.ToString(Global.cultures), StringComparison.Ordinal)).FirstOrDefault().Visibility = System.Windows.Visibility.Hidden;
            GridMainWindow.Children.OfType<Button>().Where(btn => btn.Name.Equals("ButtonStart_" + line.ToString(Global.cultures), StringComparison.Ordinal)).FirstOrDefault().Visibility = System.Windows.Visibility.Visible;
            GridMainWindow.Children.OfType<GifImage>().Where(gif => gif.Name.Equals("gifImage_" + line.ToString(Global.cultures), StringComparison.Ordinal)).FirstOrDefault().Visibility = System.Windows.Visibility.Hidden;
        }

        private System.Collections.Generic.IEnumerable<string> CaptureConfiguration()
        {
            foreach (object value in Global.TableSettings.Rows[0].ItemArray)
                yield return value.ToString();
            for (int line = 0; line < Global.TableRuntime.Rows.Count; line++)
            {
                var server = GridMainWindow.Children.OfType<TextBox>().First(tb => tb.Name == "TextBoxServer_" + line);
                if (server.Text.Length == 0) continue;
                yield return server.Text;
                yield return Global.TableRuntime.Rows[line]["Username"].ToString();
                yield return Global.TableRuntime.Rows[line]["Password"].ToString();
                yield return ReadBootorder(Global.TableRuntime.Rows[line]).ToString(Global.cultures);
                foreach (string option in new[] { "Accept", "Drivers", "Reboot", "GUI", "Mail", "Enabled" })
                    yield return GridMainWindow.Children.OfType<CheckBox>().First(cb => cb.Name == "Checkbox" + option + "_" + line).IsChecked.ToString();
            }
        }

        private void RemoteUpdate_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (orderedUpdatesRunning)
            {
                e.Cancel = true;
                MessageBox.Show(this, "Wait for ordered updates to finish before closing the application.");
                return;
            }
            if (savedConfiguration == null || savedConfiguration.SequenceEqual(CaptureConfiguration())) return;
            var choice = MessageBox.Show("There are unsaved changes. Do you want to save them?",
                Properties.Resources.ResourceManager.GetString("UnsavedChangesTitle", Global.cultures), MessageBoxButton.YesNoCancel);
            e.Cancel = choice == MessageBoxResult.Cancel || (choice == MessageBoxResult.Yes && !TrySaveSettings());
        }
    }
}
