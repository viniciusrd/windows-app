using System;
using System.Runtime.InteropServices;

internal static class DisplayHdr
{
    // Win32 DISPLAYCONFIG_PATH_INFO contains a 20-byte source and a 48-byte target.
    [StructLayout(LayoutKind.Sequential)] struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Explicit, Size=72)] struct DisplayPath {
        [FieldOffset(0)] public Luid SourceAdapter;
        [FieldOffset(8)] public uint SourceId;
        [FieldOffset(20)] public Luid TargetAdapter;
        [FieldOffset(28)] public uint TargetId;
    }
    [StructLayout(LayoutKind.Sequential, Size=64)] struct Mode { }
    [StructLayout(LayoutKind.Sequential)] struct Header { public int Type, Size; public Luid Adapter; public uint Id; }
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct SourceName {
        public Header Header;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Name;
    }
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct TargetName {
        public Header Header;
        public uint Flags, OutputTechnology;
        public ushort Manufacturer, Product;
        public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string Friendly;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Path;
    }
    [DllImport("user32",EntryPoint="DisplayConfigGetDeviceInfo")] static extern int GetTargetName(ref TargetName name);
    [StructLayout(LayoutKind.Sequential)] struct ColorInfo {
        public Header Header;
        public uint Flags, Encoding, Bits, Mode;
    }
    [StructLayout(LayoutKind.Sequential)] struct HdrState { public Header Header; public uint Enabled; }
    [DllImport("user32")] static extern int GetDisplayConfigBufferSizes(uint flags,out uint paths,out uint modes);
    [DllImport("user32")] static extern int QueryDisplayConfig(uint flags,ref uint paths,[Out] DisplayPath[] pathData,
        ref uint modes,[Out] Mode[] modeData,IntPtr topology);
    [DllImport("user32",EntryPoint="DisplayConfigGetDeviceInfo")] static extern int GetName(ref SourceName info);
    [DllImport("user32",EntryPoint="DisplayConfigGetDeviceInfo")] static extern int GetColor(ref ColorInfo info);
    [DllImport("user32",EntryPoint="DisplayConfigSetDeviceInfo")] static extern int SetHdr(ref HdrState state);

    static Header Request<T>(int type,Luid adapter,uint id) => new() {Type=type,Size=Marshal.SizeOf<T>(),Adapter=adapter,Id=id};

    internal static (bool? Enabled,string Message,string Monitor) Access(string deviceName,bool? desired = null)
    {
        const uint activePaths = 2;
        DisplayPath? target = null;
        for (int retry=0; retry<3; retry++) {
            if (GetDisplayConfigBufferSizes(activePaths,out uint paths,out uint modes)!=0) break;
            var data=new DisplayPath[paths];
            int result=QueryDisplayConfig(activePaths,ref paths,data,ref modes,new Mode[modes],IntPtr.Zero);
            if (result==122) continue; // Topology changed during enumeration.
            if (result!=0) break;
            for (int i=0;i<paths;i++) {
                var path=data[i];
                var source=new SourceName {Header=Request<SourceName>(1,path.SourceAdapter,path.SourceId)};
                if (GetName(ref source)!=0 || !string.Equals(deviceName,source.Name,StringComparison.OrdinalIgnoreCase)) continue;
                if (target.HasValue) return (null,"Indisponível em telas duplicadas",deviceName);
                target=path;
            }
            break;
        }
        if (target is not DisplayPath t) return (null,"Tela indisponível",deviceName);
        var name=new TargetName {Header=Request<TargetName>(2,t.TargetAdapter,t.TargetId)};
        string monitor=GetTargetName(ref name)==0 && !string.IsNullOrWhiteSpace(name.Friendly) ? name.Friendly.Trim() : deviceName;
        var info=new ColorInfo {Header=Request<ColorInfo>(15,t.TargetAdapter,t.TargetId)};
        if (GetColor(ref info)!=0 || (info.Flags & 16)==0 || (info.Flags & 8)!=0)
            return (null,"HDR indisponível nesta tela",monitor);
        bool enabled=(info.Flags & 32)!=0;
        if (desired.HasValue && desired!=enabled) {
            var state=new HdrState {Header=Request<HdrState>(16,t.TargetAdapter,t.TargetId),Enabled=desired.Value?1u:0u};
            if (SetHdr(ref state)!=0) return (enabled,"O Windows recusou a alteração",monitor);
            if (GetColor(ref info)!=0) return (null,"Verifique o HDR no Windows",monitor);
            enabled=(info.Flags & 32)!=0;
        }
        return (enabled,enabled?"Ativado":"Desativado",monitor);
    }
}
