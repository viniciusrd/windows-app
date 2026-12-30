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
        ShowInTaskbar = false, Topmost = true, Title = "Painel Setup Gamer"
    };
    readonly LinkedList<(byte[] packet, bool? power)> pending = new();
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern uint WTSGetActiveConsoleSessionId();

    readonly int sessionId = System.Diagnostics.Process.GetCurrentProcess().SessionId;
    [System.Runtime.InteropServices.DllImport("wtsapi32.dll")]
    static extern bool WTSRegisterSessionNotification(IntPtr hwnd, uint flags);
    [System.Runtime.InteropServices.DllImport("wtsapi32.dll")]
    static extern bool WTSUnRegisterSessionNotification(IntPtr hwnd);
    bool receivesSessionChanges;
    bool consoleDetached;
    bool sessionActive;
    CancellationTokenSource sessionWork = new();

    bool IsConsoleOwner => WTSGetActiveConsoleSessionId() == (uint)sessionId;

    void TrackConsoleSession()
    {
        bool active = !consoleDetached && IsConsoleOwner;
        if (sessionActive == active) return;
        sessionActive = active;
        if (active) {
            manuallyDisconnected = false;
            StartAtLogon();
            ArmSchedule(DateTime.Now);
            return;
        }
        panel.FlushAdjustments();
        deferProfileUntilOn = false;
        DropConnection();
    }

    // Cancels everything in progress and frees the strip for another device.
    void DropConnection()
    {
        startupRetry.Stop();
        sessionWork.Cancel();
        sessionWork.Dispose();
        sessionWork = new();
        pending.Clear();
        needsOff = false;
        restoreProfile = true;
        relight = false;
        ReleaseConnection();
        panel.ShowConnection(LightPanel.Link.Offline);
    }

    // Sleep and hibernation. Windows allows about two seconds before it suspends.
    bool suspending;
    bool reconnectOnResume;
    // The light was on when Windows suspended or signed out. Stays set until the strip is on again.
    bool relight;

    void Suspend()
    {
        if (suspending || endingSession || exiting || !sessionActive || manuallyDisconnected) return;
        suspending = reconnectOnResume = true;
        panel.FlushAdjustments();
        relight |= panel.IsOn;
        TurnOffAndRelease(1500);
    }

    void Resume(bool userPresent)
    {
        suspending = false;
        // Windows may wake by itself. The strip stays free until someone uses the computer.
        if (!userPresent || !reconnectOnResume) return;
        reconnectOnResume = false;
        if (channel == null) ReconnectAfterOff();
    }

    // Turns the light on again if it was on. Otherwise it stays off until the next power command.
    void ReconnectAfterOff()
    {
        if (endingSession || exiting || !sessionActive || manuallyDisconnected) return;
        RequireOff();
        StartAtLogon();
    }

    // Windows is waiting inside a sent message here. Bluetooth calls on this thread can fail or never return in that
    // state, so another thread cancels the current work, sends OFF and closes the connection. This one only waits.
    void TurnOffAndRelease(int milliseconds)
    {
        startupRetry.Stop();
        pending.Clear();
        needsOff = false;
        restoreProfile = true;
        var work = sessionWork;
        sessionWork = new();
        var (link, gatt, strip) = (channel, service, device);
        channel = null;
        service = null;
        device = null;
        var cancel = Task.Run(work.Cancel);
        var release = Task.Run(async () => {
            try {
                if (link != null) {
                    await Send(link, PowerPacket(false), CancellationToken.None);
                    // Unacknowledged writes need a moment on the air before the connection closes.
                    await Task.Delay(200);
                }
            } finally {
                if (strip != null) strip.ConnectionStatusChanged -= ConnectionChanged;
                gatt?.Dispose();
                strip?.Dispose();
            }
        });
        try { Task.WaitAll(new[] { cancel, release }, milliseconds); }
        catch (AggregateException) { } // The strip was already out of reach.
        panel.ShowConnection(LightPanel.Link.Offline);
    }

    bool running;
    bool manuallyDisconnected;
    bool endingSession;
    bool needsOff;
    bool restoreProfile = true;
    bool deferProfileUntilOn;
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
        panel.Disconnect += () => {
            manuallyDisconnected = true;
            DropConnection();
        };
        panel.Reconnect += async () => {
            manuallyDisconnected = false;
            if (running) StartAtLogon();
            else await ProcessPending();
        };
        panel.Power += enabled => {
            // A style still waiting must not hold back the OFF. Turning on queues it again.
            if (!enabled) DropPendingStyle();
            relight = false;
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
        icon.Text = "Painel Setup Gamer";
        icon.ContextMenuStrip = menu;
        icon.MouseClick += (s,e) => {
            if (e.Button == MouseButtons.Left) {
                if (popup.IsVisible) popup.Hide(); else ShowPanel();
            }
        };
        sessionActive = IsConsoleOwner;
        ConfigureAutomation();
        icon.Visible = true;
        // A top-level hidden HWND receives session broadcasts even when the panel has never opened.
        sessionWindow = new HwndSource(new HwndSourceParameters("LuzMonitor.Session") {
            WindowStyle = 0, Width = 0, Height = 0, HwndSourceHook = SessionMessage
        });
        receivesSessionChanges = WTSRegisterSessionNotification(sessionWindow.Handle, 0);
    }

    static byte[] ColorPacket(Color c) => new byte[]{126,0,5,3,c.R,c.G,c.B,0,239};
    static byte[] BrightnessPacket(byte value) => new byte[]{126,4,1,value,1,255,255,0,239};

    static byte[] StylePacket(int id) => new byte[]{126,5,3,(byte)id,6,255,255,0,239};
    static byte[] SpeedPacket(int value) => new byte[]{126,4,2,(byte)value,255,255,255,0,239};
    // MELK controllers can drop a style when another command follows it at once.
    const int StyleSettleMs = 400;
    long styleSettled;

    void DropPendingStyle()
    {
        for (var node = pending.First; node != null;) {
            var next = node.Next;
            if (node.Value.packet[2] is 2 or 3) pending.Remove(node);
            node = next;
        }
    }

    void EnqueueStyle(LightPanel.StyleChoice style)
    {
        DropPendingStyle();
        Enqueue(StylePacket(style.Id));
        Enqueue(SpeedPacket(style.Speed));
    }

    // Puts the active style, or the color when there is none, and the brightness ahead of the queue.
    // A color would end the style on the strip, so only one of them is sent.
    void QueueProfile()
    {
        if (panel.HasAdjustments) pending.AddFirst((BrightnessPacket(panel.CurrentBrightness), null));
        if (panel.ActiveStyle is { } style) {
            foreach (var item in pending) if (item.packet[2] == 3) return; // Already queued.
            pending.AddFirst((SpeedPacket(style.Speed), null));
            pending.AddFirst((StylePacket(style.Id), null));
        } else if (panel.HasAdjustments) pending.AddFirst((ColorPacket(panel.CurrentColor), null));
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
            TrackConsoleSession();
            if (!sessionActive) return;
            var now = DateTime.Now;
            if (!schedule.Enabled || now < nextStart || endingSession || exiting || suspending) return;
            bool due = now - nextStart < TimeSpan.FromMinutes(1);
            ArmSchedule(now);
            if (!due || needsOff) return;
            manuallyDisconnected = false;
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

    static string SignOutFile => Path.Combine(Path.GetDirectoryName(positionFile), "retomar.json");
    sealed record SignOut(LightPanel.StyleChoice Style);

    void SaveSignOut()
    {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(SignOutFile));
            File.WriteAllText(SignOutFile, JsonSerializer.Serialize(new SignOut(panel.ActiveStyle)));
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // Valid only for the first start after signing out with the light on.
    void ResumeSignOut(bool logon)
    {
        try {
            if (!File.Exists(SignOutFile)) return;
            var last = JsonSerializer.Deserialize<SignOut>(File.ReadAllText(SignOutFile));
            File.Delete(SignOutFile);
            if (!logon || last == null || last.Style is { Speed: < 0 or > 100 }) return;
            panel.UseStyle(last.Style);
            relight = true;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    void StartAtLogon()
    {
        startupRetry.Interval = 250;
        startupRetry.Start();
    }

    void RequireOff()
    {
        needsOff = true;
        deferProfileUntilOn = true;
        pending.Clear();
        if (endingSession || exiting || suspending || !sessionActive || !IsConsoleOwner) return;
        startupRetry.Interval = 15000;
        startupRetry.Start();
    }
    IntPtr SessionMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int sessionChange = 0x02B1, consoleConnect = 1, consoleDisconnect = 2;
        if (message == sessionChange && lParam.ToInt64() == sessionId) {
            long reason = wParam.ToInt64();
            if (reason == consoleDisconnect || reason == consoleConnect) {
                consoleDetached = reason == consoleDisconnect;
                TrackConsoleSession();
            }
            return IntPtr.Zero;
        }
        const int powerBroadcast = 0x218, suspend = 4, resumeByUser = 7, resumeAutomatic = 0x12;
        if (message == powerBroadcast) {
            long change = wParam.ToInt64();
            if (change == suspend) Suspend();
            else if (change is resumeByUser or resumeAutomatic) Resume(change == resumeByUser);
            else return IntPtr.Zero;
            handled = true;
            return new IntPtr(1);
        }
        const int queryEndSession = 0x11, endSession = 0x16;
        if (message == endSession && wParam == IntPtr.Zero && endingSession) {
            // Another program cancelled the sign-out or shutdown.
            endingSession = false;
            ReconnectAfterOff();
        }
        const long signOut = 0x80000000;
        if (message == endSession && wParam != IntPtr.Zero && endingSession && relight && (lParam.ToInt64() & signOut) != 0)
            SaveSignOut();
        if (message != queryEndSession || endingSession || exiting || !IsConsoleOwner) return IntPtr.Zero;
        endingSession = true;
        panel.FlushAdjustments();
        relight |= panel.IsOn;
        TurnOffAndRelease(3000);
        handled = true;
        return new IntPtr(1);
    }

    static bool IsStrip(string name) => name.StartsWith("OF10", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("MELK-OF10", StringComparison.OrdinalIgnoreCase);

    static async Task<ulong> FindStrip(CancellationToken token)
    {
        var addresses = new HashSet<ulong>();
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        watcher.Received += (sender, ev) => {
            var name = ev.Advertisement.LocalName;
            if (IsStrip(name))
                lock (addresses) addresses.Add(ev.BluetoothAddress);
        };
        watcher.Start();
        try {
            await Task.Delay(4500,token);
            if (watcher.Status == BluetoothLEAdvertisementWatcherStatus.Aborted)
                throw new Exception("Ative o Bluetooth do Windows e tente novamente.");
            lock (addresses) {
                if (addresses.Count > 1) throw new Exception("Há várias fitas OF10 próximas. Deixe só a desejada alimentada.");
                foreach (ulong address in addresses) return address;
            }
            // A connected controller may stop advertising while Windows still knows the connection.
            var connected = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(
                BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
            Windows.Devices.Enumeration.DeviceInformation match = null;
            foreach (var candidate in connected) {
                if (!IsStrip(candidate.Name)) continue;
                if (match != null) throw new Exception("Há várias fitas OF10 conectadas.");
                match = candidate;
            }
            token.ThrowIfCancellationRequested();
            if (match != null) {
                using var known = await BluetoothLEDevice.FromIdAsync(match.Id);
                if (known != null) return known.BluetoothAddress;
            }
            throw new Exception("OF10 não encontrada. Confira a alimentação e feche o Magic Lantern no iPhone.");
        } finally { watcher.Stop(); }
    }

    async Task Connect(CancellationToken token)
    {
        if (channel != null && device.ConnectionStatus == BluetoothConnectionStatus.Connected) return;
        ReleaseConnection();
        panel.ShowConnection(LightPanel.Link.Connecting);
        address ??= await FindStrip(token);
        token.ThrowIfCancellationRequested();
        device = await BluetoothLEDevice.FromBluetoothAddressAsync(address.Value).AsTask(token);
        token.ThrowIfCancellationRequested();
        if (device == null) throw new Exception("A fita ficou indisponível.");
        var services = await device.GetGattServicesForUuidAsync(BluetoothUuidHelper.FromShortId(0xfff0), BluetoothCacheMode.Uncached).AsTask(token);
        if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
            throw new Exception("Serviço Bluetooth da fita indisponível.");
        service = services.Services[0];
        token.ThrowIfCancellationRequested();
        var result = await service.GetCharacteristicsForUuidAsync(BluetoothUuidHelper.FromShortId(0xfff3), BluetoothCacheMode.Uncached).AsTask(token);
        token.ThrowIfCancellationRequested();
        if (result.Status != GattCommunicationStatus.Success || result.Characteristics.Count == 0)
            throw new Exception("Canal de controle da fita indisponível.");
        channel = result.Characteristics[0];
        await Write(new byte[]{126,7,131});
        token.ThrowIfCancellationRequested();
        await Write(new byte[]{126,4,4});
        token.ThrowIfCancellationRequested();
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

    Task Write(byte[] bytes) => Send(channel, bytes, sessionWork.Token);

    static async Task Send(GattCharacteristic channel, byte[] bytes, CancellationToken token)
    {
        var mode = channel.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse)
            ? GattWriteOption.WriteWithoutResponse : GattWriteOption.WriteWithResponse;
        if (await channel.WriteValueAsync(bytes.AsBuffer(), mode).AsTask(token) != GattCommunicationStatus.Success)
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
            icon.ShowBalloonTip(3000, "Painel Setup Gamer", "Não foi possível salvar a posição neste perfil.", ToolTipIcon.Warning);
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
        if (manuallyDisconnected) return;
        if (endingSession || exiting || suspending || !sessionActive || !IsConsoleOwner) return;
        if (pending.Last != null && pending.Last.Value.packet[2] == packet[2])
            pending.RemoveLast();
        pending.AddLast((packet,power));
        _ = ProcessPending();
    }

    async Task<bool> ProcessPending()
    {
        if (running || !IsConsoleOwner || !sessionActive || manuallyDisconnected || suspending || endingSession || exiting) return false;
        var token = sessionWork.Token;
        running = true;
        try {
            await Connect(token);

            if (relight) {
                needsOff = false;
                deferProfileUntilOn = true; // The style or color goes right after the power command.
                pending.AddFirst((PowerPacket(true), true));
            }
            // Already queued user actions must win over the initial profile.
            // A recovery/shutdown OFF must also remain the last instruction to the strip.
            if (restoreProfile && !endingSession && !needsOff && !deferProfileUntilOn) QueueProfile();
            restoreProfile = false;
            while (needsOff || pending.First != null) {
                token.ThrowIfCancellationRequested();
                if (!IsConsoleOwner) { TrackConsoleSession(); return false; }
                if (needsOff) {
                    needsOff = false;
                    await Write(PowerPacket(false));
                    panel.ShowPower(false);
                    continue;
                }
                var next = pending.First.Value;
                long settling = styleSettled - Environment.TickCount64;
                if (settling > 0 && !next.power.HasValue) {
                    // Short steps let a shutdown or recovery OFF go out without waiting for the style.
                    await Task.Delay((int)Math.Min(settling, 40), token);
                    continue;
                }
                pending.RemoveFirst();
                await Write(next.packet);
                if (next.packet[2] == 3) styleSettled = Environment.TickCount64 + StyleSettleMs;
                if (next.power.HasValue) panel.ShowPower(next.power);
                if (next.power == true) relight = false;
                if (next.power == true && deferProfileUntilOn && !endingSession && !needsOff) {
                    QueueProfile();
                    deferProfileUntilOn = false;
                }

            }
        } catch (Exception) when (token.IsCancellationRequested || !IsConsoleOwner) {
            ReleaseConnection();
            return false;
        } catch (Exception ex) {
            restoreProfile = true;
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
        sessionWork.Cancel();
        sessionWork.Dispose();
        startupRetry.Dispose();
        scheduleTimer.Dispose();
        if (receivesSessionChanges) WTSUnRegisterSessionNotification(sessionWindow.Handle);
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
            app.ResumeSignOut(Array.IndexOf(args, "--logon") >= 0);
            if (Array.IndexOf(args, "--painel") >= 0) app.ShowPanel();
            if (Array.IndexOf(args, "--logon") >= 0) app.StartAtLogon();
            Application.Run(app);
        }
    }
}
