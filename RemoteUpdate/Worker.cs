using System;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.Linq;
using System.Management.Automation.Runspaces;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;

namespace RemoteUpdate
{
    class Worker
    {
        private static readonly CancellationTokenSource Shutdown = new CancellationTokenSource();

        public static void Stop()
        {
            Shutdown.Cancel();
            Global.TimerUpdateGrid.Stop();
        }

        private static async Task MonitorAsync(Action tick, int delay, int interval)
        {
            try
            {
                await Task.Delay(delay, Shutdown.Token).ConfigureAwait(false);
                while (!Shutdown.IsCancellationRequested)
                {
                    try { tick(); }
                    catch (Exception error) when (error is System.Management.Automation.RuntimeException || error is System.Management.Automation.Runspaces.InvalidRunspaceStateException || error is PingException || error is ArgumentException || error is InvalidOperationException || error is FormatException)
                    {
                        Tasks.WriteLogFile(2, "Monitoring failed: " + error.Message, true);
                    }
                    await Task.Delay(interval, Shutdown.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (Shutdown.IsCancellationRequested) { }
        }
        public static void CreateBackgroundWorker(int line)
        {
            CreateBackgroundWorkerUptime(line);
            CreateBackgroundWorkerPing(line);
        }
        /// <summary>
        /// Create a new BackgroundWorker for Uptime of the host xyz
        /// </summary>
        /// <param name="trline"></param>
        public static void CreateBackgroundWorkerUptime(int line)
        {
            _ = MonitorAsync(() => Uptime_Tick(line), 10000, 30000);
            Tasks.WriteLogFile(0, "BackgroundWorker Uptime for row " + (line + 1) + " created", true);
        }
        /// <summary>
        /// Create a new BackgroundWorker for Ping of the host xyz
        /// </summary>
        /// <param name="trline"></param>
        public static void CreateBackgroundWorkerPing(int line)
        {
            _ = MonitorAsync(() => Ping_Tick(line), 1000, 5000);
            Tasks.WriteLogFile(0, "BackgroundWorker Ping for row " + (line + 1) + " created", true);
        }
        public static void CreateBackgroundWorkerProcess()
        {
            _ = MonitorAsync(Process_Tick, 30000, 20000);
            Tasks.WriteLogFile(0, "BackgroundWorker Process created", true);
        }
        public static void Ping_Tick(int line)
        {
            var row = ReadRow(line);
            if (row == null) return;
            string strTmpIP = row["IP"].ToString();
            string strTmpServername = row["Servername"].ToString();
            if (strTmpIP.Length == 0 && strTmpServername.Length == 0)
            {
                return;
            }
            if (strTmpIP.Length == 0)
            {
                Tasks.LockAndWriteDataTable(Global.TableRuntime, line, "Ping", "noIP", 100);
                return;
            }
            try
            {
            using (Ping pingSender = new Ping())
            {
            PingOptions options = new PingOptions();
            options.DontFragment = true;
            byte[] buffer = Encoding.ASCII.GetBytes("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            PingReply reply = pingSender.Send(strTmpIP, 1000, buffer, options);
                if (reply.Status == IPStatus.Success)
                {
                    Tasks.LockAndWriteDataTable(Global.TableRuntime, line, "Ping", "true", 100);
                }
                else
                {
                    Tasks.LockAndWriteDataTable(Global.TableRuntime, line, "Ping", "false", 100);
                }
            }
            }
            catch (PingException ee)
            {
                Tasks.LockAndWriteDataTable(Global.TableRuntime, line, "Ping", "false", 100);
                Tasks.WriteLogFile(2, "Ping error with " + strTmpServername + "/" + strTmpIP + ": " + ee.Message, true);
                return;
            }
        }
        public static void Uptime_Tick(int line)
        {
            var row = ReadRow(line);
            if (row == null || row["IP"].ToString().Length == 0) return;
            string strTmpServername = row["Servername"].ToString();
            string strTmpUsername = row["Username"].ToString();
            string strTmpPassword = row["Password"].ToString();
            var sessionState = InitialSessionState.CreateDefault();
            using (var psRunspace = RunspaceFactory.CreateRunspace(sessionState))
            {
                psRunspace.Open();
                using (Pipeline pipeline = psRunspace.CreatePipeline())
                {
                if (strTmpUsername.Length != 0 && strTmpPassword.Length != 0)
                {
                    using (var password = new System.Security.SecureString())
                    {
                        foreach (char character in strTmpPassword) password.AppendChar(character);
                        password.MakeReadOnly();
                        psRunspace.SessionStateProxy.SetVariable("Cred", new System.Management.Automation.PSCredential(strTmpUsername, password));
                    }
                    psRunspace.SessionStateProxy.SetVariable("TargetComputer", strTmpServername);
                    pipeline.Commands.AddScript("Invoke-Command -Credential $Cred -ComputerName $TargetComputer { (get-date) - (gcim Win32_OperatingSystem).LastBootUpTime };");
                }
                else
                {
                    psRunspace.SessionStateProxy.SetVariable("TargetComputer", strTmpServername);
                    pipeline.Commands.AddScript("Invoke-Command -ComputerName $TargetComputer { (get-date) - (gcim Win32_OperatingSystem).LastBootUpTime };");
                }
                try
                {
                    var exResults = pipeline.Invoke();
                    if (exResults.Count != 0)
                    {
                        TimeSpan tstmp = TimeSpan.Parse(exResults[0].BaseObject.ToString(), Global.cultures);
                        Tasks.LockAndWriteDataTable(Global.TableRuntime, line, "Uptime", tstmp.Days + "d " + tstmp.Hours + "h " + tstmp.Minutes + "m", 100);
                    }
                    else
                    {
                        Tasks.LockAndWriteDataTable(Global.TableRuntime, line, "Uptime", "no connection", 100);
                    }
                }
                catch (InvalidPipelineStateException ee)
                {
                    Tasks.WriteLogFile(2, "Uptime check error with " + strTmpServername + ": " + ee.Message, true);
                    return;
                }
                }
            }
        }
        private static DataRow ReadRow(int line)
        {
            var dispatcher = System.Windows.Application.Current.Dispatcher;
            if (Shutdown.IsCancellationRequested || dispatcher.HasShutdownStarted) return null;
            return dispatcher.Invoke(() => line < Global.TableRuntime.Rows.Count
                ? Global.TableRuntime.Copy().Rows[line] : null);
        }
        public static void Process_Tick()
        {
            var dispatcher = System.Windows.Application.Current.Dispatcher;
            if (Shutdown.IsCancellationRequested || dispatcher.HasShutdownStarted) return;
            using (var snapshot = dispatcher.Invoke(() => Global.TableRuntime.Copy()))
            for (int ii = 0; ii < snapshot.Rows.Count; ii++)
            {
                string tmpPID = snapshot.Rows[ii]["PID"].ToString();
                if (tmpPID.Length > 0)
                {
                    if (tmpPID != "error" && tmpPID != "finished")
                    {
                        try
                        {
                            using (Process tmpProcess = Process.GetProcessById(int.Parse(tmpPID, Global.cultures))) { }
                        }
                        catch (ArgumentException)
                        {
                            Tasks.LockAndWriteDataTable(Global.TableRuntime, ii, "PID", "finished", 100);
                        }
                    }
                }
            }

        }
        public static void BackgroundWorkerUptime(int line)
        {
            CreateBackgroundWorkerUptime(line);
        }
        public static void BackgroundWorkerPing(int line)
        {
            CreateBackgroundWorkerPing(line);
        }
        public static void BackgroundWorkerProcess()
        {
            CreateBackgroundWorkerProcess();
        }
        public static void TimerUpdateGrid_Tick(Grid GridMainWindow)
        {
            Global.TimerUpdateGrid.Stop();
            try
            {
                for (int ii = 0; ii < Global.TableRuntime.Rows.Count; ii++)
                {
                    if (Global.TableRuntime.Rows[ii]["Servername"].ToString().Length == 0)
                    {
                        GridMainWindow.Children.OfType<TextBox>().Where(tb => tb.Name == "TextBoxServer_" + ii).FirstOrDefault().Background = new SolidColorBrush(Color.FromRgb(255, 255, 255)); // #FFFFFF
                        GridMainWindow.Children.OfType<Label>().Where(lbl => lbl.Name == "LabelUptime_" + ii).FirstOrDefault().Content = "";
                        continue;
                    }
                    if (Global.TableRuntime.Rows[ii]["IP"].ToString().Length == 0)
                    {
                        GridMainWindow.Children.OfType<TextBox>().Where(tb => tb.Name == "TextBoxServer_" + ii).FirstOrDefault().Background = new SolidColorBrush(Color.FromRgb(218, 97, 230)); // 
                        GridMainWindow.Children.OfType<Label>().Where(lbl => lbl.Name == "LabelUptime_" + ii).FirstOrDefault().Content = "no IP";
                        continue;
                    }
                    if (Global.TableRuntime.Rows[ii]["Ping"].ToString() == "true")
                    {
                        GridMainWindow.Children.OfType<TextBox>().Where(tb => tb.Name == "TextBoxServer_" + ii).FirstOrDefault().Background = new SolidColorBrush(Color.FromRgb(121, 255, 164)); // #FF79FFA4
                        GridMainWindow.Children.OfType<Label>().Where(lbl => lbl.Name == "LabelUptime_" + ii).FirstOrDefault().Content = Global.TableRuntime.Rows[ii]["Uptime"].ToString();
                    }
                    else
                    {
                        GridMainWindow.Children.OfType<TextBox>().Where(tb => tb.Name == "TextBoxServer_" + ii).FirstOrDefault().Background = new SolidColorBrush(Color.FromRgb(240, 139, 139)); // #FFF08B8B
                        GridMainWindow.Children.OfType<Label>().Where(lbl => lbl.Name == "LabelUptime_" + ii).FirstOrDefault().Content = Global.TableRuntime.Rows[ii]["Uptime"].ToString();
                    }
                    if (Global.TableRuntime.Rows[ii]["PID"].ToString() == "finished")
                    {
                        Tasks.UpdateStatusGUI(ii, "finished", GridMainWindow);
                        Global.TableRuntime.Rows[ii]["PID"] = "";
                        GridMainWindow.Children.OfType<Button>().Where(btn => btn.Name.Equals("ButtonTime_" + ii.ToString(Global.cultures), StringComparison.Ordinal)).FirstOrDefault().Content = "Fin " + DateTime.Now.ToString("HH:mm:ss", Global.cultures);
                    }
                }
                // Show if online is a new update available
                if (Global.bNewVersionOnline)
                {
                    GridMainWindow.Children.OfType<Label>().Where(lbl => lbl.Name == "LabelUpdate").FirstOrDefault().Visibility = System.Windows.Visibility.Visible;
                }
                else
                {
                    GridMainWindow.Children.OfType<Label>().Where(lbl => lbl.Name == "LabelUpdate").FirstOrDefault().Visibility = System.Windows.Visibility.Hidden;
                }
            }
            catch (DataException ee)
            {
                Tasks.WriteLogFile(2, "Update Grid error : " + ee.Message, true);
                return;
            }
            finally
            {
                Global.TimerUpdateGrid.Start();
            }
        }
    }
}
