using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ViaCommander.App.Services;

/// <summary>Ikony súborov zo Windows (podľa prípony, takže sa nič nečíta z disku ani zo siete).</summary>
public static class ShellIcons
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> PerFile = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".ico", ".lnk", ".cur", ".msc", ".scr" };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attrs, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    private const uint SHGFI_ICON = 0x100, SHGFI_SMALLICON = 0x1, SHGFI_USEFILEATTRIBUTES = 0x10;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10, FILE_ATTRIBUTE_NORMAL = 0x80;

    public static ImageSource? Get(string name, bool isDirectory, string? localFullPath)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var ext = isDirectory ? "<dir>" : Path.GetExtension(name);
        if (string.IsNullOrEmpty(ext)) ext = "<none>";
        var perFile = !isDirectory && PerFile.Contains(ext) && localFullPath is not null && File.Exists(localFullPath);
        var key = perFile ? localFullPath! : ext;
        return Cache.GetOrAdd(key, _ => Load(perFile ? localFullPath! : (isDirectory ? "folder" : "file" + (ext == "<none>" ? "" : ext)), isDirectory, perFile));
    }

    private static ImageSource? Load(string path, bool isDirectory, bool realFile)
    {
        try
        {
            var info = new SHFILEINFO();
            var flags = SHGFI_ICON | SHGFI_SMALLICON | (realFile ? 0 : SHGFI_USEFILEATTRIBUTES);
            var attrs = isDirectory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
            SHGetFileInfo(path, attrs, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
            if (info.hIcon == IntPtr.Zero) return null;
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally { DestroyIcon(info.hIcon); }
        }
        catch { return null; }
    }
}
