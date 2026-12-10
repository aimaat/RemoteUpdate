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
            finally
            {
                ButtonSendMail.IsEnabled = true;
            }
        }
    }
}
