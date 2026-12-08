using System.Runtime.InteropServices;

namespace Cinemateca.Core;

/// <summary>
/// Lê propriedades do sistema de propriedades do Windows (as mesmas do Explorer → Propriedades → Detalhes),
/// pelo nome canônico (ex.: "System.Comment"). Funciona para qualquer formato que o Windows entenda.
/// </summary>
public static class ShellProperties
{
    public static Dictionary<string, string> Read(string path, params string[] names)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows()) return result;
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0 /*GPS_DEFAULT*/, ref iid, out var store) != 0 || store == null) return result;
            try
            {
                foreach (var name in names)
                {
                    if (PSGetPropertyKeyFromName(name, out var key) != 0) continue;
                    var pv = new PROPVARIANT();
                    try
                    {
                        if (store.GetValue(ref key, ref pv) != 0) continue;
                        var s = ToText(ref pv);
                        if (!string.IsNullOrWhiteSpace(s)) result[name] = s.Trim();
                    }
                    finally { PropVariantClear(ref pv); }
                }
            }
            finally { Marshal.ReleaseComObject(store); }
        }
        catch (Exception ex) { AppPaths.Log($"Propriedades do Windows em {path}: {ex.Message}"); }
        return result;
    }

    static string? ToText(ref PROPVARIANT pv)
    {
        var sb = new System.Text.StringBuilder(1024);
        return PropVariantToString(ref pv, sb, (uint)sb.Capacity) == 0 ? sb.ToString() : null;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Sequential)]
    struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p1, p2; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint c);
        [PreserveSig] int GetAt(uint i, out PROPERTYKEY k);
        [PreserveSig] int GetValue(ref PROPERTYKEY k, ref PROPVARIANT v);
        [PreserveSig] int SetValue(ref PROPERTYKEY k, ref PROPVARIANT v);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bc, int flags, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
    [DllImport("propsys.dll", CharSet = CharSet.Unicode)]
    static extern int PSGetPropertyKeyFromName(string name, out PROPERTYKEY key);
    [DllImport("propsys.dll", CharSet = CharSet.Unicode)]
    static extern int PropVariantToString(ref PROPVARIANT pv, System.Text.StringBuilder psz, uint cch);
    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PROPVARIANT pv);
}
