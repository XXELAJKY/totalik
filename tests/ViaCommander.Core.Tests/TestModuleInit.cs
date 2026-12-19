using System.Runtime.CompilerServices;
using System.Text;

namespace ViaCommander.Core.Tests;

internal static class TestModuleInit
{
    // Testy samy používajú Windows-1250 ešte predtým, než sa načíta jadro.
    [ModuleInitializer]
    internal static void Init() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
}
