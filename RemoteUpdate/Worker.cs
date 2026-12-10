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
        private sealed class HostSnapshot
        {
            internal string Server;
            internal string Address;
            internal string User;
            internal string Password;
        }

        private static HostSnapshot ReadHost(int line, bool includeCredentials)
        {
            var dispatcher = Global.TimerUpdateGrid.Dispatcher;
            if (Shutdown.IsCancellationRequested || dispatcher.HasShutdownStarted) return null;
            return dispatcher.Invoke(() =>
            {
                if (line >= Global.TableRuntime.Rows.Count) return null;
                var row = Global.TableRuntime.Rows[line];
                return new HostSnapshot
                {
                    Server = row["Servername"].ToString(),
                    Address = row["IP"].ToString(),
                    User = includeCredentials ? row["Username"].ToString() : null,
                    Password = includeCredentials ? row["Password"].ToString() : null
                };
            });
        }

        private static void PublishStatus(int line, HostSnapshot host, string column, string value)
        {
            var dispatcher = Global.TimerUpdateGrid.Dispatcher;
            if (Shutdown.IsCancellationRequested || dispatcher.HasShutdownStarted) return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                if (line >= Global.TableRuntime.Rows.Count) return;
                var row = Global.TableRuntime.Rows[line];
                if (row["Servername"].ToString() != host.Server || row["IP"].ToString() != host.Address) return;
                if (host.User != null && (row["Username"].ToString() != host.User || row["Password"].ToString() != host.Password)) return;
                row[column] = value;
            }));
        }

        public static void Ping_Tick(int line)
        {
            var host = ReadHost(line, false);
            if (host == null || host.Server.Length == 0) return;
            string status = "noIP";
            if (host.Address.Length != 0)
            {
                try
                {
                    using (var ping = new Ping())
                    {
                        var reply = ping.Send(host.Address, 1000, PingBuffer, new PingOptions { DontFragment = true });
                        status = reply.Status == IPStatus.Success ? "true" : "false";
                    }
                }
                catch (PingException error)
                {
                    status = "false";
                    Tasks.WriteLogFile(2, "Ping error with " + host.Server + ": " + error.Message, true);
                }
            }
            PublishStatus(line, host, "Ping", status);
        }

        private static readonly byte[] PingBuffer = Encoding.ASCII.GetBytes("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");

        public static void Uptime_Tick(int line)
        {
            var host = ReadHost(line, true);
            if (host == null || host.Address.Length == 0) return;
            string status = "no connection";
            try
            {
                using (var runspace = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault()))
                {
                    runspace.Open();
                    using (var pipeline = runspace.CreatePipeline())
                    {
                        Tasks.ConfigureRemotePipeline(pipeline, host.Server, host.User, host.Password,
                            "(Get-Date) - (Get-CimInstance Win32_OperatingSystem).LastBootUpTime");
                        var results = pipeline.Invoke();
                        TimeSpan uptime;
                        if (results.Count == 1 && TimeSpan.TryParse(results[0].ToString(), Global.cultures, out uptime))
                            status = uptime.Days + "d " + uptime.Hours + "h " + uptime.Minutes + "m";
                    }
                }
            }
            catch (Exception error) when (error is System.Management.Automation.RuntimeException || error is InvalidOperationException)
            {
                Tasks.WriteLogFile(2, "Uptime check error with " + host.Server + ": " + error.Message, true);
            }
            PublishStatus(line, host, "Uptime", status);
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
