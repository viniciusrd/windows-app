using System;
using System.Runtime.InteropServices;

// Each operation opens and releases the physical handle for the display containing the widget.
internal static class DisplayBrightness
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PhysicalMonitor {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [DllImport("user32")] internal static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("dxva2")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] physical);
    [DllImport("dxva2")] static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] physical);
    [DllImport("dxva2")] static extern bool GetMonitorBrightness(IntPtr physical, out uint min, out uint current, out uint max);
    [DllImport("dxva2")] static extern bool SetMonitorBrightness(IntPtr physical, uint value);

    internal static int? Access(IntPtr monitor, int? percent)
    {
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out uint count) || count != 1) return null;
        var physical = new PhysicalMonitor[count];
        if (!GetPhysicalMonitorsFromHMONITOR(monitor, count, physical)) return null;
        try {
            var handle = physical[0].Handle;
            if (!GetMonitorBrightness(handle, out uint min, out uint current, out uint max) || max <= min) return null;
            if (percent.HasValue) {
                uint value = min + (uint)Math.Round((max - min) * percent.Value / 100.0);
                if (!SetMonitorBrightness(handle, value)) return null;
                current = value;
            }
            return (int)Math.Round((Math.Clamp(current,min,max) - min) * 100.0 / (max - min));
        } finally { DestroyPhysicalMonitors(count, physical); }
    }
}
