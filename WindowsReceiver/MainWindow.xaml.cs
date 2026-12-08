using System;
using System.Collections.Generic;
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
using System.Text.RegularExpressions;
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
        private readonly HashSet<string> _seenImeis = new HashSet<string>(StringComparer.Ordinal);
        private bool _blockDuplicateImeis = true;
        private bool _loadingSettings;
        private string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WiFiBarcodeReceiver", "settings.ini");

        public MainWindow()
        {
            InitializeComponent();
            _blockDuplicateImeis = LoadDuplicateSetting();
            _loadingSettings = true;
            DuplicateMode.IsChecked = _blockDuplicateImeis;
            _loadingSettings = false;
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
            string sourceDevice = String.IsNullOrWhiteSpace(device) ? "Android" : device;
            MatchCollection matches = Regex.Matches(value, @"(?<!\d)\d{15}(?!\d)");
            if (matches.Count == 1 || matches.Count == 10)
            {
                var accepted = _blockDuplicateImeis
                    ? matches.Cast<Match>().Select(m => m.Value).Distinct(StringComparer.Ordinal).Where(imei => _seenImeis.Add(imei)).ToArray()
                    : matches.Cast<Match>().Select(m => m.Value).ToArray();

                if (accepted.Length == 0)
                {
                    FooterText.Text = "IMEI sudah pernah discan — duplikat diabaikan";
                    return;
                }

                foreach (string imei in accepted)
                {
                    var imeiItem = new ScanItem { Number = ++_counter, Time = time.ToString("yyyy-MM-dd HH:mm:ss"), Value = imei, Format = format, Device = sourceDevice };
                    _items.Insert(0, imeiItem);
                }

                CountText.Text = _items.Count + " barcode";
                FooterText.Text = accepted.Length < matches.Count
                    ? "Scan diterima: " + accepted.Length + " IMEI baru • duplikat diabaikan"
                    : "Scan diterima: " + accepted.Length + " IMEI • " + sourceDevice;
                if (KeyboardMode.IsChecked == true) KeyboardOutput.TypeText(String.Join("\n", accepted));
                return;
            }

            var item = new ScanItem { Number = ++_counter, Time = time.ToString("yyyy-MM-dd HH:mm:ss"), Value = value, Format = format, Device = sourceDevice };
            _items.Insert(0, item);
            CountText.Text = _items.Count + " barcode";
            FooterText.Text = "Barcode diterima dari " + item.Device + " • " + item.Time;
            if (KeyboardMode.IsChecked == true) KeyboardOutput.TypeText(value);
        }

        private bool LoadDuplicateSetting()
        {
            try
            {
                if (!File.Exists(SettingsFile)) return true;
                return !String.Equals(File.ReadAllText(SettingsFile).Trim(), "false", StringComparison.OrdinalIgnoreCase);
            }
            catch { return true; }
        }

        private void DuplicateMode_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingSettings) return;
            _blockDuplicateImeis = DuplicateMode.IsChecked == true;
            if (_blockDuplicateImeis)
            {
                _seenImeis.Clear();
                foreach (var item in _items)
                {
                    MatchCollection existing = Regex.Matches(item.Value ?? "", @"(?<!\\d)\\d{15}(?!\\d)");
                    foreach (Match match in existing) _seenImeis.Add(match.Value);
                }
            }
            try
            {
                string directory = Path.GetDirectoryName(SettingsFile);
                Directory.CreateDirectory(directory);
                File.WriteAllText(SettingsFile, _blockDuplicateImeis ? "true" : "false");
            }
            catch { }
            FooterText.Text = _blockDuplicateImeis ? "Blokir IMEI duplikat aktif" : "Blokir IMEI duplikat nonaktif";
        }

        private void CopyIp_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(IpAddress.Text); FooterText.Text = "Alamat IP disalin"; } catch { }
        }

        private void Clear_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Hapus seluruh daftar scan?", "Konfirmasi", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _items.Clear(); _seenImeis.Clear(); _counter = 0; CountText.Text = "0 barcode";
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
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_UNICODE = 0x0004;
        private const ushort VK_RETURN = 0x0D;

        public static void TypeText(string text)
        {
            if (String.IsNullOrEmpty(text)) return;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(80);

                // QR dus HP dapat berisi 10 IMEI. Jika tepat 10 IMEI 15 digit
                // ditemukan, kirim satu IMEI per baris. Selain itu, pertahankan
                // teks barcode asli sebagai satu nilai utuh.
                MatchCollection matches = Regex.Matches(text, @"(?<!\d)\d{15}(?!\d)");
                string[] values = text.Contains("\n")
                    ? text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    : matches.Count == 10
                        ? matches.Cast<Match>().Select(m => m.Value).ToArray()
                        : new[] { text };

                var list = new List<INPUT>();

                foreach (string value in values)
                {
                    foreach (char c in value)
                    {
                        list.Add(new INPUT
                        {
                            type = INPUT_KEYBOARD,
                            U = new InputUnion
                            {
                                ki = new KEYBDINPUT
                                {
                                    wVk = 0,
                                    wScan = c,
                                    dwFlags = KEYEVENTF_UNICODE,
                                    time = 0,
                                    dwExtraInfo = IntPtr.Zero
                                }
                            }
                        });
                        list.Add(new INPUT
                        {
                            type = INPUT_KEYBOARD,
                            U = new InputUnion
                            {
                                ki = new KEYBDINPUT
                                {
                                    wVk = 0,
                                    wScan = c,
                                    dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP,
                                    time = 0,
                                    dwExtraInfo = IntPtr.Zero
                                }
                            }
                        });
                    }

                    // ENTER setelah setiap IMEI agar Excel pindah ke baris berikutnya.
                    list.Add(MakeKeyDown(VK_RETURN));
                    list.Add(MakeKeyUp(VK_RETURN));
                }

                INPUT[] arr = list.ToArray();
                SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(INPUT)));
            });
        }

        private static INPUT MakeKeyDown(ushort vk)
        {
            return new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = vk,
                        wScan = 0,
                        dwFlags = 0,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            };
        }

        private static INPUT MakeKeyUp(ushort vk)
        {
            return new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = vk,
                        wScan = 0,
                        dwFlags = KEYEVENTF_KEYUP,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            };
        }
    }
}
