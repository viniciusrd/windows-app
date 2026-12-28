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

    static async Task Send(bool enabled)
    {
        ulong address = await FindStrip();
        using (var device = await BluetoothLEDevice.FromBluetoothAddressAsync(address)) {
            if (device == null) throw new Exception("A fita ficou indisponível.");
            var services = await device.GetGattServicesForUuidAsync(BluetoothUuidHelper.FromShortId(0xfff0));
            if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
                throw new Exception("Serviço Bluetooth da fita indisponível.");
            using (var service = services.Services[0]) {
                var result = await service.GetCharacteristicsForUuidAsync(BluetoothUuidHelper.FromShortId(0xfff3));
                if (result.Status != GattCommunicationStatus.Success || result.Characteristics.Count == 0)
                    throw new Exception("Canal de controle da fita indisponível.");
                var channel = result.Characteristics[0];
                var mode = channel.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse)
                    ? GattWriteOption.WriteWithoutResponse : GattWriteOption.WriteWithResponse;
                var packet = enabled ? new byte[]{126,4,4,240,0,1,255,0,239} : new byte[]{126,4,4,0,0,0,255,0,239};
                foreach (var bytes in new[]{new byte[]{126,7,131}, new byte[]{126,4,4}, packet}) {
                    if (await channel.WriteValueAsync(bytes.AsBuffer(), mode) != GattCommunicationStatus.Success)
                        throw new Exception("Falha no envio. Verifique a conexão da fita.");
                }
            }
        }
    }

    async Task Power(bool enabled)
    {
        if (running) return;
        running = true;
        on.Enabled = off.Enabled = false;
        status.Text = "Procurando a fita OF10…";
        try {
            await Send(enabled);
            status.Text = enabled ? "Comando de ligar enviado" : "Comando de desligar enviado";
        } catch (Exception ex) {
            status.Text = "Falha ao controlar a fita";
            MessageBox.Show(ex.Message, "Luz do monitor", MessageBoxButtons.OK, MessageBoxIcon.Information);
        } finally {
            running = false;
            on.Enabled = off.Enabled = true;
        }
    }

    protected override void ExitThreadCore()
    {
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

