using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Windows.Interop;
using Wpf = System.Windows;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;

class Luz : ApplicationContext
{
    readonly NotifyIcon icon = new NotifyIcon();
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly LightPanel panel = new();
    readonly Wpf.Window popup = new() {
        WindowStyle = Wpf.WindowStyle.None, ResizeMode = Wpf.ResizeMode.NoResize,
        AllowsTransparency = true, Background = System.Windows.Media.Brushes.Transparent,
        ShowInTaskbar = false, Topmost = true, Title = "Luz do monitor"
    };
    readonly LinkedList<(byte[] packet, string message, bool? power)> pending = new();
    bool running;
    BluetoothLEDevice device;
    GattDeviceService service;
    GattCharacteristic channel;
    ulong? address;

    void ReleaseConnection()
    {
        if (device != null) device.ConnectionStatusChanged -= ConnectionChanged;
        channel = null;
        service?.Dispose();
        service = null;
        device?.Dispose();
        device = null;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);

    static Icon MonitorIcon()
    {
        using (var bitmap = new Bitmap(32, 32))
        using (var graphics = Graphics.FromImage(bitmap))
        using (var frame = new Pen(Color.Aquamarine, 3))
        {
            graphics.Clear(Color.Transparent);
            graphics.FillRectangle(Brushes.MidnightBlue, 3, 5, 26, 18);
            graphics.DrawRectangle(frame, 3, 5, 26, 18);
            graphics.DrawLine(frame, 16, 24, 16, 28);
            graphics.DrawLine(frame, 9, 28, 23, 28);
            var handle = bitmap.GetHicon();
            try { return (Icon)Icon.FromHandle(handle).Clone(); }
            finally { DestroyIcon(handle); }
        }
    }

    Luz()
    {
        popup.Content = panel;
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(popup);
        popup.Closing += (s,e) => { if (popup.IsVisible) SavePosition(); };
        popup.Closed += (s,e) => ExitThread();
        panel.MinimizeRequested += popup.Hide;
        panel.CloseRequested += popup.Close;
        panel.DragRequested += DragPanel;
        panel.ResizeEditor += ResizeEditor;
        panel.Reconnect += ProcessPending;
        panel.Power += enabled => Enqueue(enabled ? new byte[]{126,4,4,240,0,1,255,0,239}
            : new byte[]{126,4,4,0,0,0,255,0,239}, enabled ? "Comando de ligar enviado" : "Comando de desligar enviado", enabled);
        panel.ColorSelected += c => Enqueue(new byte[]{126,0,5,3,c.R,c.G,c.B,0,239}, "Cor enviada");
        panel.Brightness += value => Enqueue(new byte[]{126,4,1,value,1,255,255,0,239}, "Brilho enviado · " + value + "%");
        popup.PreviewKeyDown += (s,e) => { if (e.Key == System.Windows.Input.Key.Escape) popup.Hide(); };
        menu.Items.Add("Abrir painel", null, (s,e) => ShowPanel());
        menu.Items.Add("Sair", null, (s,e) => ExitThread());
        icon.Icon = MonitorIcon();
        icon.Text = "Luz do monitor · OF10";
        icon.ContextMenuStrip = menu;
        icon.MouseClick += (s,e) => {
            if (e.Button == MouseButtons.Left) {
                if (popup.IsVisible) popup.Hide(); else ShowPanel();
            }
        };
        icon.Visible = true;
    }

    static async Task<ulong> FindStrip()
    {
        var addresses = new HashSet<ulong>();
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        watcher.Received += (sender, ev) => {
            var name = ev.Advertisement.LocalName;
            if (name.StartsWith("OF10", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("MELK-OF10", StringComparison.OrdinalIgnoreCase))
                lock (addresses) addresses.Add(ev.BluetoothAddress);
        };
        watcher.Start();
        try {
            await Task.Delay(4500);
            if (watcher.Status == BluetoothLEAdvertisementWatcherStatus.Aborted)
                throw new Exception("Ative o Bluetooth do Windows e tente novamente.");
            lock (addresses) {
                if (addresses.Count > 1) throw new Exception("Há várias fitas OF10 próximas. Deixe só a desejada alimentada.");
                foreach (ulong address in addresses) return address;
            }
            throw new Exception("OF10 não encontrada. Confira a alimentação e feche o Magic Lantern no iPhone.");
        } finally { watcher.Stop(); }
    }

    async Task Connect()
    {
        if (channel != null && device.ConnectionStatus == BluetoothConnectionStatus.Connected) return;
        ReleaseConnection();
        panel.ShowConnection(LightPanel.Link.Connecting);
        address ??= await FindStrip();
        device = await BluetoothLEDevice.FromBluetoothAddressAsync(address.Value);
        if (device == null) throw new Exception("A fita ficou indisponível.");
        var services = await device.GetGattServicesForUuidAsync(BluetoothUuidHelper.FromShortId(0xfff0));
        if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
            throw new Exception("Serviço Bluetooth da fita indisponível.");
        service = services.Services[0];
        var result = await service.GetCharacteristicsForUuidAsync(BluetoothUuidHelper.FromShortId(0xfff3));
        if (result.Status != GattCommunicationStatus.Success || result.Characteristics.Count == 0)
            throw new Exception("Canal de controle da fita indisponível.");
        channel = result.Characteristics[0];
        await Write(new byte[]{126,7,131});
        await Write(new byte[]{126,4,4});
        device.ConnectionStatusChanged += ConnectionChanged;
        UpdateLink(device);
    }

    void ConnectionChanged(BluetoothLEDevice sender, object args)
    {
        panel.Dispatcher.BeginInvoke(new Action(() => UpdateLink(sender)));
    }

    void UpdateLink(BluetoothLEDevice sender)
    {
        if (!ReferenceEquals(device, sender) || channel == null) return;
        bool online = sender.ConnectionStatus == BluetoothConnectionStatus.Connected;
        panel.ShowConnection(online ? LightPanel.Link.Online : LightPanel.Link.Offline);
        if (!online) panel.Status.Text = "";
    }

    async Task Write(byte[] bytes)
    {
        var mode = channel.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse)
            ? GattWriteOption.WriteWithoutResponse : GattWriteOption.WriteWithResponse;
        if (await channel.WriteValueAsync(bytes.AsBuffer(), mode) != GattCommunicationStatus.Success)
            throw new Exception("Falha no envio. Verifique a conexão da fita.");
    }

    static readonly string positionFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Luz do monitor", "posicao.json");
    Point? chosenPosition = LoadPosition();

    static Point? LoadPosition()
    {
        try {
            var xy = JsonSerializer.Deserialize<int[]>(File.ReadAllText(positionFile));
            return xy is { Length: 2 } ? new Point(xy[0], xy[1]) : null;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            return null;
        }
    }

    void SavePosition()
    {
        var origin = popup.PointToScreen(new Wpf.Point(0, 0));
        chosenPosition = new Point((int)Math.Round(origin.X), (int)Math.Round(origin.Y));
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(positionFile));
            string temp = positionFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new[] { chosenPosition.Value.X, chosenPosition.Value.Y }));
            File.Move(temp, positionFile, true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            panel.Status.Text = "Não foi possível salvar a posição neste perfil.";
        }
    }

    void DragPanel()
    {
        popup.DragMove();
        compactTop = null;
        if (popup.IsVisible) SavePosition();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    double compactHeight;
    double? compactTop;
    void ResizeEditor(double height, bool opening)
    {
        var origin = popup.PointToScreen(new Wpf.Point());
        var area = Screen.FromPoint(new Point((int)origin.X,(int)origin.Y)).WorkingArea;
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(popup).DpiScaleY;
        double desired = compactHeight + height;
        desired = Math.Min(desired, area.Height / scale);
        if (opening) compactTop ??= popup.Top;
        double topLimit = popup.Top + (area.Top - origin.Y) / scale;
        double bottomLimit = popup.Top + (area.Bottom - origin.Y) / scale - desired;
        double top = Math.Clamp(compactTop ?? popup.Top, topLimit, Math.Max(topLimit,bottomLimit));
        LightPanel.Transition(popup,Wpf.Window.TopProperty,top);
        LightPanel.Transition(popup,Wpf.FrameworkElement.HeightProperty,desired);
        if (!opening) compactTop = null;
    }

    void ShowPanel()
    {
        var cursor = Cursor.Position;
        var area = Screen.FromPoint(chosenPosition ?? cursor).WorkingArea;
        var handle = new WindowInteropHelper(popup).EnsureHandle();
        const uint keepSizeOrderAndFocus = 0x0015;
        var anchor = chosenPosition ?? cursor;
        SetWindowPos(handle, IntPtr.Zero, Math.Clamp(anchor.X,area.Left,area.Right-1),
            Math.Clamp(anchor.Y,area.Top,area.Bottom-1), 0, 0, keepSizeOrderAndFocus);
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(popup).DpiScaleX;
        popup.Width = Math.Min(376, area.Width / scale);
        panel.ContentStack.Measure(new Wpf.Size(popup.Width - 2, double.PositiveInfinity));
        popup.Height = Math.Min(panel.ContentStack.DesiredSize.Height + 32, area.Height / scale);
        compactHeight = panel.ContentStack.DesiredSize.Height + 32 - panel.Editor.Height;
        int width = Math.Min(area.Width, (int)Math.Ceiling(popup.Width * scale));
        int height = Math.Min(area.Height, (int)Math.Ceiling(popup.Height * scale));
        var target = chosenPosition ?? new Point(cursor.X - width, cursor.Y - height);
        SetWindowPos(handle, IntPtr.Zero, Math.Clamp(target.X,area.Left,area.Right-width),
            Math.Clamp(target.Y,area.Top,area.Bottom-height), width, height, 0x0014);
        popup.Show();
        popup.Activate();
    }
    void Enqueue(byte[] packet, string message, bool? power = null)
    {
        if (pending.Last != null && pending.Last.Value.packet[2] == packet[2])
            pending.RemoveLast();
        pending.AddLast((packet,message,power));
        ProcessPending();
    }

    async void ProcessPending()
    {
        if (running) return;
        running = true;
        try {
            panel.Status.Text = channel == null ? "Conectando à fita…" : "Enviando…";
            await Connect();
            panel.Status.Text = "";
            while (pending.First != null) {
                var next = pending.First.Value;
                pending.RemoveFirst();
                await Write(next.packet);
                if (next.power.HasValue) panel.ShowPower(next.power);
                panel.Status.Text = next.message;
            }
        } catch (Exception ex) {
            pending.Clear();
            ReleaseConnection();
            address = null;
            panel.ShowConnection(LightPanel.Link.Offline);
            panel.Status.Text = ex.Message;
        } finally { running = false; }
    }
    protected override void ExitThreadCore()
    {
        ReleaseConnection();
        icon.Visible = false;
        icon.Dispose();
        if (popup.IsVisible) popup.Hide();
        menu.Dispose();
        base.ExitThreadCore();
    }

    [STAThread]
    static void Main(string[] args)
    {
        bool first;
        using (var mutex = new Mutex(true, "Local\\LuzMonitorOF10", out first)) {
            if (!first) return;
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            var app = new Luz();
            if (Array.IndexOf(args, "--painel") >= 0) app.ShowPanel();
            Application.Run(app);
        }
    }
}
