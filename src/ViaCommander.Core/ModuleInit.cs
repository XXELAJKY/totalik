using System.Runtime.CompilerServices;
using System.Text;

namespace ViaCommander.Core;

internal static class ModuleInit
{
    /// <summary>Kódovanie Windows-1250 a ďalšie staré kódové stránky sú dostupné hneď po načítaní knižnice.</summary>
    [ModuleInitializer]
    internal static void Init() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
}
