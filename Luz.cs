using System;
using System.Collections.Generic;
using System.Drawing;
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
    readonly Form popup = new() { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
        StartPosition = FormStartPosition.Manual, TopMost = true, Text = "Luz do monitor" };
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
        popup.Controls.Add(new System.Windows.Forms.Integration.ElementHost { Dock = DockStyle.Fill, Child = panel });
        panel.MinimizeRequested += popup.Hide;
        panel.CloseRequested += ExitThread;
        panel.DragRequested += DragPanel;
        panel.Reconnect += ProcessPending;
        panel.Power += enabled => Enqueue(enabled ? new byte[]{126,4,4,240,0,1,255,0,239}
            : new byte[]{126,4,4,0,0,0,255,0,239}, enabled ? "Comando de ligar enviado" : "Comando de desligar enviado", enabled);
        panel.ColorSelected += c => Enqueue(new byte[]{126,0,5,3,c.R,c.G,c.B,0,239}, "Cor enviada");
        panel.Brightness += value => Enqueue(new byte[]{126,4,1,value,1,255,255,0,239}, "Brilho enviado · " + value + "%");
        popup.KeyPreview = true;
        popup.KeyDown += (s,e) => { if (e.KeyCode == Keys.Escape) popup.Hide(); };
        menu.Items.Add("Abrir painel", null, (s,e) => ShowPanel());
        menu.Items.Add("Sair", null, (s,e) => ExitThread());
        icon.Icon = MonitorIcon();
        icon.Text = "Luz do monitor · OF10";
        icon.ContextMenuStrip = menu;
        icon.MouseClick += (s,e) => {
            if (e.Button == MouseButtons.Left) {
                if (popup.Visible) popup.Hide(); else ShowPanel();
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

    Point? chosenPosition;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool ReleaseCapture();

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr parameter, IntPtr coordinates);

    void DragPanel()
    {
        const uint nonClientLeftButtonDown = 0x00A1;
        const int caption = 2;
        var cursor = Cursor.Position;
        var start = popup.Location;
        ReleaseCapture();
        SendMessage(popup.Handle, nonClientLeftButtonDown, new IntPtr(caption),
            new IntPtr((cursor.Y << 16) | (cursor.X & 0xffff)));
        if (popup.Location != start) chosenPosition = popup.Location;
    }

    void ShowPanel()
    {
        var cursor = Cursor.Position;
        var area = Screen.FromPoint(chosenPosition ?? cursor).WorkingArea;
        float scale = popup.DeviceDpi / 96f;
        int width = Math.Min(area.Width, (int)Math.Ceiling(376 * scale));
        panel.ContentStack.Measure(new System.Windows.Size(width / scale, double.PositiveInfinity));
        int height = (int)Math.Ceiling((panel.ContentStack.DesiredSize.Height + 32) * scale);
        popup.ClientSize = new Size(width, Math.Min(area.Height, height));
        var target = chosenPosition ?? new Point(cursor.X - popup.Width, cursor.Y - popup.Height);
        popup.Location = new Point(Math.Clamp(target.X,area.Left,area.Right-popup.Width),
            Math.Clamp(target.Y,area.Top,area.Bottom-popup.Height));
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
        popup.Dispose();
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
