using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace WiFiBarcodeReceiver
{
    public class ScanItem
    {
        public int Number { get; set; }
        public string Time { get; set; }
        public string Value { get; set; }
        public string Format { get; set; }
        public string Device { get; set; }
    }

    public partial class MainWindow : Window
    {
        private const int Port = 5055;
        private readonly ObservableCollection<ScanItem> _items = new ObservableCollection<ScanItem>();
        private TcpListener _listener;
        private CancellationTokenSource _cancel;
        private int _counter;

        public MainWindow()
        {
            InitializeComponent();
            ScanGrid.ItemsSource = _items;
            IpAddress.Text = GetLocalIPv4();
            StartServer();
        }

        private string GetLocalIPv4()
        {
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation ip in ni.GetIPProperties().UnicastAddresses)
                        if (ip.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip.Address)) return ip.Address.ToString();
                }
            }
            catch { }
            return "IP tidak ditemukan";
        }

        private void StartServer()
        {
            try
            {
                _cancel = new CancellationTokenSource();
                _listener = new TcpListener(IPAddress.Any, Port);
                _listener.Start();
                Task.Run(() => AcceptClients(_cancel.Token));
                ServerState.Text = "● SERVER AKTIF";
                FooterText.Text = "Server aktif pada port 5055 • Izinkan aplikasi di Windows Firewall (Private network)";
            }
            catch (Exception ex)
            {
                ServerState.Text = "● SERVER GAGAL";
                FooterText.Text = "Tidak dapat membuka port 5055: " + ex.Message;
            }
        }

        private async Task AcceptClients(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    Task.Run(() => HandleClient(client, token));
                }
                catch (ObjectDisposedException) { break; }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(new Action(() => FooterText.Text = "Koneksi server: " + ex.Message));
                    await Task.Delay(500).ConfigureAwait(false);
                }
            }
        }

        private async Task HandleClient(TcpClient client, CancellationToken token)
        {
            string remote = client.Client.RemoteEndPoint == null ? "Android" : client.Client.RemoteEndPoint.ToString();
            using (client)
            using (NetworkStream stream = client.GetStream())
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
            {
                while (!token.IsCancellationRequested && client.Connected)
                {
                    string line;
                    try { line = await reader.ReadLineAsync().ConfigureAwait(false); }
                    catch { break; }
                    if (line == null) break;
                    try
                    {
                        string[] parts = line.Split('\t');
                        if (parts.Length != 5 || parts[0] != "SCAN") continue;
                        string value = Encoding.UTF8.GetString(Convert.FromBase64String(parts[1]));
                        string format = parts[2];
                        string device = Encoding.UTF8.GetString(Convert.FromBase64String(parts[3]));
                        long millis;
                        DateTime time = long.TryParse(parts[4], out millis) ? DateTimeOffset.FromUnixTimeMilliseconds(millis).LocalDateTime : DateTime.Now;
                        if (String.IsNullOrWhiteSpace(value)) continue;
                        Dispatcher.BeginInvoke(new Action(() => AddScan(value, format, device, time)));
                    }
                    catch { /* Ignore malformed input; keep other client sessions alive. */ }
                }
            }
        }

        private void AddScan(string value, string format, string device, DateTime time)
        {
            var item = new ScanItem { Number = ++_counter, Time = time.ToString("yyyy-MM-dd HH:mm:ss"), Value = value, Format = format, Device = String.IsNullOrWhiteSpace(device) ? "Android" : device };
            _items.Insert(0, item);
            CountText.Text = _items.Count + " barcode";
            FooterText.Text = "Barcode diterima dari " + item.Device + " • " + item.Time;
            if (KeyboardMode.IsChecked == true) KeyboardOutput.TypeText(value);
        }

        private void CopyIp_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(IpAddress.Text); FooterText.Text = "Alamat IP disalin"; } catch { }
        }

        private void Clear_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Hapus seluruh daftar scan?", "Konfirmasi", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _items.Clear(); _counter = 0; CountText.Text = "0 barcode";
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "barcode-scan-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".csv" };
            if (dialog.ShowDialog() != true) return;
            var lines = new StringBuilder();
            lines.AppendLine("No,Waktu,Barcode,Format,Perangkat");
            foreach (var x in _items.Reverse()) lines.AppendLine(String.Join(",", new[] { x.Number.ToString(), Csv(x.Time), Csv(x.Value), Csv(x.Format), Csv(x.Device) }));
            File.WriteAllText(dialog.FileName, "\uFEFF" + lines.ToString(), Encoding.UTF8);
            FooterText.Text = "Data diekspor: " + dialog.FileName;
        }

        private string Csv(string value) { return "\"" + (value ?? "").Replace("\"", "\"\"") + "\""; }

        protected override void OnClosed(EventArgs e)
        {
            if (_cancel != null) _cancel.Cancel();
            if (_listener != null) _listener.Stop();
            base.OnClosed(e);
        }
    }

    internal static class KeyboardOutput
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT { public uint type; public InputUnion U; }
        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion { [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
        private const uint INPUT_KEYBOARD = 1, KEYEVENTF_UNICODE = 4, KEYEVENTF_KEYUP = 2;
        private const ushort VK_RETURN = 0x0D;

        public static void TypeText(string text)
        {
            if (String.IsNullOrEmpty(text)) return;
            // Small delay lets the receiver finish updating its grid before typing into the foreground application.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(80);
                foreach (char c in text)
                {
                    INPUT down = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE } } };
                    INPUT up = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } } };
                    SendInput(1, new[] { down }, Marshal.SizeOf(typeof(INPUT)));
                    SendInput(1, new[] { up }, Marshal.SizeOf(typeof(INPUT)));
                }
                INPUT enterDown = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_RETURN } } };
                INPUT enterUp = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_RETURN, dwFlags = KEYEVENTF_KEYUP } } };
                SendInput(1, new[] { enterDown }, Marshal.SizeOf(typeof(INPUT)));
                SendInput(1, new[] { enterUp }, Marshal.SizeOf(typeof(INPUT)));
            });
        }
    }
}
