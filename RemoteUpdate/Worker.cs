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
        private static readonly System.Collections.Generic.Dictionary<int, CancellationTokenSource> RowWorkers =
            new System.Collections.Generic.Dictionary<int, CancellationTokenSource>();
        private static readonly System.Collections.Generic.Dictionary<int, int> RowVersions =
            new System.Collections.Generic.Dictionary<int, int>();

        public static void Stop()
        {
            Shutdown.Cancel();
            Global.TimerUpdateGrid.Stop();
        }

        private static async Task MonitorAsync(Action tick, int delay, int interval, CancellationToken token)
        {
            try
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
                while (!token.IsCancellationRequested)
                {
                    try { tick(); }
                    catch (Exception error) when (error is System.Management.Automation.RuntimeException || error is System.Management.Automation.Runspaces.InvalidRunspaceStateException || error is PingException || error is ArgumentException || error is InvalidOperationException || error is FormatException)
                    {
                        Tasks.WriteLogFile(2, "Monitoring failed: " + error.Message, true);
                    }
                    await Task.Delay(interval, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
        public static void CreateBackgroundWorker(int line)
        {
            var source = CancellationTokenSource.CreateLinkedTokenSource(Shutdown.Token);
            RowWorkers.Add(line, source);
            _ = MonitorAsync(() => Uptime_Tick(line), 10000, 30000, source.Token);
            _ = MonitorAsync(() => Ping_Tick(line), 1000, 5000, source.Token);
        }
        public static void InvalidateRow(int line)
        {
            RowVersions.TryGetValue(line, out int version);
            RowVersions[line] = version + 1;
        }
        public static void RemoveBackgroundWorker(int line)
        {
            InvalidateRow(line);
            var source = RowWorkers[line];
            RowWorkers.Remove(line);
            source.Cancel();
            source.Dispose();
        }
        private sealed class HostSnapshot
        {
            internal string Server;
            internal string Address;
            internal string User;
            internal string Password;
            internal int Version;
        }

        private static HostSnapshot ReadHost(int line, bool includeCredentials)
        {
            var dispatcher = Global.TimerUpdateGrid.Dispatcher;
            if (Shutdown.IsCancellationRequested || dispatcher.HasShutdownStarted) return null;
            return dispatcher.Invoke(() =>
            {
                if (line >= Global.TableRuntime.Rows.Count) return null;
                var row = Global.TableRuntime.Rows[line];
                RowVersions.TryGetValue(line, out int version);
                return new HostSnapshot
                {
                    Version = version,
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
                RowVersions.TryGetValue(line, out int version);
                if (version != host.Version) return;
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

        private static readonly Brush NoAddressBrush = CreateStatusBrush(218, 97, 230);
        private static readonly Brush ReachableBrush = CreateStatusBrush(121, 255, 164);
        private static readonly Brush UnreachableBrush = CreateStatusBrush(240, 139, 139);

        private static Brush CreateStatusBrush(byte red, byte green, byte blue)
        {
            var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
            brush.Freeze();
            return brush;
        }

        public static void TimerUpdateGrid_Tick(Grid grid)
        {
            // Generated controls are direct children and are not registered in the XAML namescope.
            var controls = grid.Children.OfType<System.Windows.FrameworkElement>()
                .Where(control => control.Name.Length > 0)
                .ToDictionary(control => control.Name, StringComparer.Ordinal);

            for (int line = 0; line < Global.TableRuntime.Rows.Count; line++)
            {
                var row = Global.TableRuntime.Rows[line];
                string suffix = line.ToString(Global.cultures);
                var server = (TextBox)controls["TextBoxServer_" + suffix];
                var uptime = (Label)controls["LabelUptime_" + suffix];
                if (row["Servername"].ToString().Length == 0)
                {
                    server.Background = Brushes.White;
                    uptime.Content = "";
                }
                else if (row["IP"].ToString().Length == 0)
                {
                    server.Background = NoAddressBrush;
                    uptime.Content = "no IP";
                }
                else
                {
                    server.Background = row["Ping"].ToString() == "true" ? ReachableBrush : UnreachableBrush;
                    uptime.Content = row["Uptime"].ToString();
                }

                if (row["PID"].ToString() == "finished")
                {
                    Tasks.UpdateStatusGUI(line, "finished", grid);
                    ((Button)controls["ButtonTime_" + suffix]).Content = "Fin " + DateTime.Now.ToString("HH:mm:ss", Global.cultures);
                    row["PID"] = "";
                }
            }

            controls["LabelUpdate"].Visibility = Global.bNewVersionOnline
                ? System.Windows.Visibility.Visible : System.Windows.Visibility.Hidden;
        }
    }
}
