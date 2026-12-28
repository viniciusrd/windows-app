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
    readonly ToolStripItem status, on, off;
    bool running;
    BluetoothLEDevice device;
    GattDeviceService service;
    GattCharacteristic channel;
    ulong? address;

    void ReleaseConnection()
    {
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
        status = menu.Items.Add("Luz do monitor · OF10");
        status.Enabled = false;
        menu.Items.Add(new ToolStripSeparator());
        on = menu.Items.Add("Ligar LEDs", null, async (s,e) => await Power(true));
        off = menu.Items.Add("Desligar LEDs", null, async (s,e) => await Power(false));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Cor da fita").Enabled = false;
        var palette = new FlowLayoutPanel {
            AutoSize = true, WrapContents = false, Padding = new Padding(4),
            AccessibleName = "Cores rápidas"
        };
        var tips = new ToolTip();
        palette.Disposed += (s,e) => tips.Dispose();
        foreach (var color in new[] { Color.Red, Color.Orange, Color.Gold, Color.Lime, Color.Cyan, Color.Blue, Color.Magenta, Color.White }) {
            var swatch = new Button { BackColor = color, Size = new Size(25, 28),
                FlatStyle = FlatStyle.Flat, Margin = new Padding(2), AccessibleName = color.Name };
            tips.SetToolTip(swatch, color.Name);
            swatch.Click += async (s,e) => await SetColor(color);
            palette.Controls.Add(swatch);
        }
        menu.Items.Add(new ToolStripControlHost(palette));
        menu.Items.Add("Escolher outra cor…", null, async (s,e) => {
            using var picker = new ColorDialog { FullOpen = true, Color = lastColor };
            if (picker.ShowDialog() == DialogResult.OK) await SetColor(picker.Color);
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Sair", null, (s,e) => ExitThread());
        icon.Icon = MonitorIcon();
        icon.Text = "Luz do monitor · OF10";
        icon.ContextMenuStrip = menu;
        icon.MouseClick += (s,e) => { if (e.Button == MouseButtons.Left) menu.Show(Cursor.Position); };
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
    }

    async Task Write(byte[] bytes)
    {
        var mode = channel.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse)
            ? GattWriteOption.WriteWithoutResponse : GattWriteOption.WriteWithResponse;
        if (await channel.WriteValueAsync(bytes.AsBuffer(), mode) != GattCommunicationStatus.Success)
            throw new Exception("Falha no envio. Verifique a conexão da fita.");
    }

    Color lastColor = Color.White;
    Task SetColor(Color color)
    {
        lastColor = color;
        return Send(new byte[]{126,0,5,3,color.R,color.G,color.B,0,239}, "Cor enviada · " + ColorTranslator.ToHtml(color));
    }

    Task Power(bool enabled) => Send(enabled ? new byte[]{126,4,4,240,0,1,255,0,239}
        : new byte[]{126,4,4,0,0,0,255,0,239}, enabled ? "Comando de ligar enviado" : "Comando de desligar enviado");

    async Task Send(byte[] packet, string success)
    {
        if (running) return;
        running = true;
        foreach (ToolStripItem item in menu.Items) if (item != status) item.Enabled = false;
        status.Text = channel == null ? "Conectando à fita…" : "Enviando…";
        try {
            await Connect();
            await Write(packet);
            status.Text = success;
        } catch (Exception ex) {
            ReleaseConnection();
            address = null;
            status.Text = "Falha ao controlar a fita";
            MessageBox.Show(ex.Message, "Luz do monitor", MessageBoxButtons.OK, MessageBoxIcon.Information);
        } finally {
            running = false;
            foreach (ToolStripItem item in menu.Items)
                item.Enabled = item != status && item.Text != "Cor da fita";
        }
    }
    protected override void ExitThreadCore()
    {
        ReleaseConnection();
        icon.Visible = false;
        icon.Dispose();
        menu.Dispose();
        base.ExitThreadCore();
    }

    [STAThread]
    static void Main()
    {
        bool first;
        using (var mutex = new Mutex(true, "Local\\LuzMonitorOF10", out first)) {
            if (!first) return;
            Application.EnableVisualStyles();
            Application.Run(new Luz());
        }
    }
}


