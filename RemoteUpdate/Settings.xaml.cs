using System.Windows;
using System.Windows.Media;

namespace RemoteUpdate
{
    /// <summary>
    /// Interaction logic for Settings.xaml
    /// </summary>
    public partial class Settings : Window
    {
        public Settings()
        {
            InitializeComponent();
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Owner = Application.Current.MainWindow;
            if (Global.TableSettings.Rows[0]["SMTPPort"].ToString().Length != 0)
            {
                TextboxSMTPPort.Text = Global.TableSettings.Rows[0]["SMTPPort"].ToString();
            }
            TextboxSMTPServer.Text = Global.TableSettings.Rows[0]["SMTPServer"].ToString();
            TextboxMailFrom.Text = Global.TableSettings.Rows[0]["MailFrom"].ToString();
            TextboxMailTo.Text = Global.TableSettings.Rows[0]["MailTo"].ToString();
            TextboxVirtualAccount.Text = Global.TableSettings.Rows[0]["PSVirtualAccountName"].ToString();
            TextboxPSWUCommands.Text = Global.TableSettings.Rows[0]["PSWUCommands"].ToString();
            bool bVerboseLog = bool.TryParse(Global.TableSettings.Rows[0]["VerboseLog"].ToString(), out bool bParse);
            if (bParse)
            {
                CheckboxVerboseLog.IsChecked = bVerboseLog;
            }
            CheckboxStrictBootorder.IsChecked = bool.TryParse(Global.TableSettings.Rows[0]["StrictBootorder"].ToString(), out bool bootorder) && bootorder;
            CheckboxStrictInstallorder.IsChecked = bool.TryParse(Global.TableSettings.Rows[0]["StrictInstallorder"].ToString(), out bool strict) && strict;
        }
        private void ButtonOk(object sender, RoutedEventArgs e)
        {
            Global.TableSettings.Rows[0]["SMTPPort"] = TextboxSMTPPort.Text;
            Global.TableSettings.Rows[0]["SMTPServer"] = TextboxSMTPServer.Text;
            Global.TableSettings.Rows[0]["MailFrom"] = TextboxMailFrom.Text;
            Global.TableSettings.Rows[0]["MailTo"] = TextboxMailTo.Text;
            Global.TableSettings.Rows[0]["PSVirtualAccountName"] = TextboxVirtualAccount.Text;
            Global.TableSettings.Rows[0]["PSWUCommands"] = TextboxPSWUCommands.Text;
            Global.TableSettings.Rows[0]["VerboseLog"] = CheckboxVerboseLog.IsChecked.ToString();
            Global.TableSettings.Rows[0]["StrictBootorder"] = (CheckboxStrictBootorder.IsChecked == true).ToString(Global.cultures);
            Global.TableSettings.Rows[0]["StrictInstallorder"] = (CheckboxStrictInstallorder.IsChecked == true).ToString(Global.cultures);
            Global.bVerboseLog = CheckboxVerboseLog.IsChecked == true;
            this.Close();
        }
        private void ButtonCancel(object sender, RoutedEventArgs e)
        {
            this.Close();
        }
        private async void ButtonSendMail_Click(object sender, RoutedEventArgs e)
        {
            string server = TextboxSMTPServer.Text;
            string port = TextboxSMTPPort.Text;
            string from = TextboxMailFrom.Text;
            string to = TextboxMailTo.Text;
            if (server.Length == 0 || port.Length == 0 || from.Length == 0 || to.Length == 0) return;

            ButtonSendMail.IsEnabled = false;
            try
            {
                bool sent = await System.Threading.Tasks.Task.Run(() => Tasks.SendTestMail(server, port, from, to))
                    .ConfigureAwait(true);
                if (IsLoaded && server == TextboxSMTPServer.Text && port == TextboxSMTPPort.Text &&
                    from == TextboxMailFrom.Text && to == TextboxMailTo.Text)
                    ButtonSendMail.Background = new SolidColorBrush(sent ? Color.FromRgb(121, 255, 164) : Color.FromRgb(240, 139, 139));
            }
            catch (System.Exception error) when (error is System.ArgumentException || error is System.InvalidOperationException ||
                error is System.Net.Mail.SmtpException)
            {
                Tasks.WriteLogFile(2, "Test mail failed: " + error.Message);
                if (IsLoaded && server == TextboxSMTPServer.Text && port == TextboxSMTPPort.Text &&
                    from == TextboxMailFrom.Text && to == TextboxMailTo.Text)
                    ButtonSendMail.Background = new SolidColorBrush(Color.FromRgb(240, 139, 139));
            }
            finally
            {
                ButtonSendMail.IsEnabled = true;
            }
        }
    }
}
