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
        ShowInTaskbar = false, Topmost = true, Title = "Painel do Monitor"
    };
    readonly LinkedList<(byte[] packet, bool? power)> pending = new();
    bool running;
    bool endingSession;
    bool needsOff;
    bool exiting;
    readonly System.Windows.Forms.Timer startupRetry = new() { Interval = 15000 };
    HwndSource sessionWindow;
    static byte[] PowerPacket(bool on) => on ? new byte[]{126,4,4,240,0,1,255,0,239}
        : new byte[]{126,4,4,0,0,0,255,0,239};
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

    readonly Icon trayIcon = LoadTrayIcon();

    static Icon LoadTrayIcon()
    {
        using var stream = typeof(Luz).Assembly.GetManifestResourceStream("monitor.ico");
        return new Icon(stream, SystemInformation.SmallIconSize);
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
        panel.ContentStack.SizeChanged += (s,e) => FitContent(e.NewSize.Height);
        panel.Reconnect += async () => await ProcessPending();
        panel.Power += enabled => {

            Enqueue(PowerPacket(enabled), enabled);
            if (enabled && panel.ActiveStyle is { } style) EnqueueStyle(style);
        };
        panel.StyleSelected += EnqueueStyle;
        panel.StyleSpeedChanged += value => Enqueue(SpeedPacket(value));
        panel.ColorSelected += c => Enqueue(ColorPacket(c));
        panel.Brightness += value => Enqueue(BrightnessPacket(value));
        popup.PreviewKeyDown += (s,e) => { if (e.Key == System.Windows.Input.Key.Escape) popup.Hide(); };
        menu.Items.Add("Abrir painel", null, (s,e) => ShowPanel());
        menu.Items.Add("Sair", null, (s,e) => ExitThread());
        icon.Icon = trayIcon;
        icon.Text = "Painel do Monitor";
        icon.ContextMenuStrip = menu;
        icon.MouseClick += (s,e) => {
            if (e.Button == MouseButtons.Left) {
                if (popup.IsVisible) popup.Hide(); else ShowPanel();
            }
        };
        ConfigureAutomation();
        icon.Visible = true;
        // A top-level hidden HWND receives session broadcasts even when the panel has never opened.
        sessionWindow = new HwndSource(new HwndSourceParameters("LuzMonitor.Session") {
            WindowStyle = 0, Width = 0, Height = 0, HwndSourceHook = SessionMessage
        });
    }

    static byte[] ColorPacket(Color c) => new byte[]{126,0,5,3,c.R,c.G,c.B,0,239};
    static byte[] BrightnessPacket(byte value) => new byte[]{126,4,1,value,1,255,255,0,239};

    static byte[] StylePacket(int id) => new byte[]{126,5,3,(byte)id,6,255,255,0,239};
    static byte[] SpeedPacket(int value) => new byte[]{126,4,2,(byte)value,255,255,255,0,239};
    // MELK controllers can drop a style when another command follows it at once.
    const int StyleSettleMs = 400;
    long styleSettled;

    void EnqueueStyle(LightPanel.StyleChoice style)
    {
        for (var node = pending.First; node != null;) {
            var next = node.Next;
            if (node.Value.packet[2] is 2 or 3) pending.Remove(node);
            node = next;
        }
        Enqueue(StylePacket(style.Id));
        Enqueue(SpeedPacket(style.Speed));
    }

    sealed record Schedule(bool Enabled = false, int Hour = 18, int Minute = 0);
    readonly System.Windows.Forms.Timer scheduleTimer = new() { Interval = 1000 };
    Schedule schedule = new();
    DateTime nextStart;
    static string ScheduleFile => Path.Combine(Path.GetDirectoryName(positionFile), "agendamento.json");

    void ConfigureAutomation()
    {
        try {
            var saved = JsonSerializer.Deserialize<Schedule>(File.ReadAllText(ScheduleFile));
            if (saved is { Hour: >= 0 and < 24, Minute: >= 0 and < 60 }) schedule = saved;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        panel.ScheduleEnabled.IsChecked = schedule.Enabled;
        panel.ScheduleHour.Value = schedule.Hour;
        panel.ScheduleMinute.Value = schedule.Minute;
        panel.SaveSchedule.Click += (s,e) => {
            var updated = new Schedule(panel.ScheduleEnabled.IsChecked == true, panel.ScheduleHour.Value, panel.ScheduleMinute.Value);
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(ScheduleFile));
                File.WriteAllText(ScheduleFile + ".tmp", JsonSerializer.Serialize(updated));
                File.Move(ScheduleFile + ".tmp", ScheduleFile, true);
                schedule = updated;
                ArmSchedule(DateTime.Now);
                panel.ScheduleFeedback.Text = schedule.Enabled ? $"Programado para {schedule.Hour:00}:{schedule.Minute:00}" : "Agendamento desativado";
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                panel.ScheduleFeedback.Text = "Não foi possível salvar o agendamento.";
            }
        };
        ArmSchedule(DateTime.Now);
        scheduleTimer.Tick += (s,e) => {
            var now = DateTime.Now;
            if (!schedule.Enabled || now < nextStart || endingSession || exiting) return;
            bool due = now - nextStart < TimeSpan.FromMinutes(1);
            ArmSchedule(now);
            if (!due || needsOff) return;
            pending.AddLast((PowerPacket(true), true));
            if (panel.RestoreSavedStyle() is { } style) {
                pending.AddLast((StylePacket(style.Id), null));
                pending.AddLast((SpeedPacket(style.Speed), null));
            } else if (panel.HasAdjustments) pending.AddLast((ColorPacket(panel.CurrentColor), null));
            if (panel.HasAdjustments) {
                pending.AddLast((BrightnessPacket(panel.CurrentBrightness), null));
            }
            _ = ProcessPending();
        };
        scheduleTimer.Start();
        startupRetry.Tick += async (s,e) => {
            if (running || endingSession || exiting) return;
            startupRetry.Interval = 15000;
            if (await ProcessPending()) startupRetry.Stop();
        };
    }

    void ArmSchedule(DateTime now)
    {
        nextStart = now.Date.AddHours(schedule.Hour).AddMinutes(schedule.Minute);
        if (nextStart <= now) nextStart = nextStart.AddDays(1);
    }

    void StartAtLogon()
    {
        startupRetry.Interval = 250;
        startupRetry.Start();
    }

    void RequireOff()
    {
        needsOff = true;
        pending.Clear();
        if (endingSession || exiting) return;
        startupRetry.Interval = 15000;
        startupRetry.Start();
    }
    IntPtr SessionMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int queryEndSession = 0x11, endSession = 0x16;
        if (message == endSession && wParam == IntPtr.Zero) endingSession = false;
        if (message != queryEndSession || endingSession || exiting) return IntPtr.Zero;
        endingSession = true;
        panel.FlushAdjustments();
        pending.Clear();
        pending.AddLast((PowerPacket(false), false));
        _ = ProcessPending();
        // Keep BLE and UI continuations moving, but always release Windows before the shutdown timeout.
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (running && deadline.ElapsedMilliseconds < 3800) {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        handled = true;
        return new IntPtr(1);
    }

    static async Task<ulong> FindStrip(bool shutdown)
    {
        var addresses = new HashSet<ulong>();
        var found = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        watcher.Received += (sender, ev) => {
            var name = ev.Advertisement.LocalName;
            if (name.StartsWith("OF10", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("MELK-OF10", StringComparison.OrdinalIgnoreCase))
                lock (addresses) { addresses.Add(ev.BluetoothAddress); found.TrySetResult(true); }
        };
        watcher.Start();
        try {
            if (shutdown) {
                await Task.WhenAny(found.Task, Task.Delay(1700));
                if (found.Task.IsCompleted) await Task.Delay(200);
            } else await Task.Delay(4500);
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
        address ??= await FindStrip(endingSession);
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
        if (!online) RequireOff();
        else if (needsOff && !running) _ = ProcessPending();
        panel.ShowConnection(online ? LightPanel.Link.Online : LightPanel.Link.Offline);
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
            icon.ShowBalloonTip(3000, "Painel do Monitor", "Não foi possível salvar a posição neste perfil.", ToolTipIcon.Warning);
        }
    }

    void DragPanel()
    {
        popup.DragMove();
        compactTop = null;
        if (popup.IsVisible) { SavePosition(); panel.RefreshDisplay(new WindowInteropHelper(popup).Handle); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    double? compactTop;
    void FitContent(double contentHeight)
    {
        if (!popup.IsVisible) return;
        var origin = popup.PointToScreen(new Wpf.Point());
        var area = Screen.FromPoint(new Point((int)origin.X,(int)origin.Y)).WorkingArea;
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(popup).DpiScaleY;
        var margin = panel.ContentStack.Margin;
        double height = Math.Min(contentHeight + margin.Top + margin.Bottom + 2, area.Height / scale);
        compactTop ??= popup.Top;
        double topLimit = popup.Top + (area.Top - origin.Y) / scale;
        popup.Top = Math.Clamp(compactTop.Value, topLimit, Math.Max(topLimit,topLimit + area.Height / scale - height));
        popup.Height = height;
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
        popup.Height = Math.Min(panel.ContentStack.DesiredSize.Height + 2, area.Height / scale);
        int width = Math.Min(area.Width, (int)Math.Ceiling(popup.Width * scale));
        int height = Math.Min(area.Height, (int)Math.Ceiling(popup.Height * scale));
        var target = chosenPosition ?? new Point(cursor.X - width, cursor.Y - height);
        SetWindowPos(handle, IntPtr.Zero, Math.Clamp(target.X,area.Left,area.Right-width),
            Math.Clamp(target.Y,area.Top,area.Bottom-height), width, height, 0x0014);
        popup.Show();
        popup.Activate();
        panel.RefreshDisplay(handle);
    }
    void Enqueue(byte[] packet, bool? power = null)
    {
        if (endingSession || exiting) return;
        if (pending.Last != null && pending.Last.Value.packet[2] == packet[2])
            pending.RemoveLast();
        pending.AddLast((packet,power));
        _ = ProcessPending();
    }

    async Task<bool> ProcessPending()
    {
        if (running) return false;
        running = true;
        try {
            await Connect();

            while (needsOff || pending.First != null) {
                if (needsOff) {
                    needsOff = false;
                    await Write(PowerPacket(false));
                    panel.ShowPower(false);
                    continue;
                }
                var next = pending.First.Value;
                long settling = styleSettled - Environment.TickCount64;
                if (settling > 0 && !next.power.HasValue) {
                    await Task.Delay((int)settling);
                    continue;
                }
                pending.RemoveFirst();
                await Write(next.packet);
                if (next.packet[2] == 3) styleSettled = Environment.TickCount64 + StyleSettleMs;
                if (next.power.HasValue) panel.ShowPower(next.power);

            }
        } catch (Exception ex) {
            RequireOff();
            ReleaseConnection();
            address = null;
            panel.ShowConnection(LightPanel.Link.Offline);
            panel.Retry.ToolTip = ex.Message;
            return false;
        } finally { running = false; }
        return true;
    }
    protected override void ExitThreadCore()
    {
        ReleaseConnection();
        panel.FlushAdjustments();
        exiting = true;
        startupRetry.Dispose();
        scheduleTimer.Dispose();
        sessionWindow.Dispose();
        icon.Visible = false;
        icon.Dispose();
        trayIcon.Dispose();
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
            if (Array.IndexOf(args, "--logon") >= 0) app.StartAtLogon();
            Application.Run(app);
        }
    }
}
