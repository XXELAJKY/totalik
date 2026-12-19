using System.Runtime.Versioning;

namespace ViaCommander.Core.Operations;

public interface IRecycleBin
{
    bool IsAvailable { get; }
    void MoveToRecycleBin(string path, bool isDirectory);
}

public static class RecycleBin
{
    public static IRecycleBin CreateDefault() =>
        OperatingSystem.IsWindows() ? new WindowsRecycleBin() : new NullRecycleBin();
}

internal sealed class NullRecycleBin : IRecycleBin
{
    public bool IsAvailable => false;
    public void MoveToRecycleBin(string path, bool isDirectory) =>
        throw new PlatformNotSupportedException("Kôš je dostupný iba vo Windows.");
}

[SupportedOSPlatform("windows")]
internal sealed class WindowsRecycleBin : IRecycleBin
{
    public bool IsAvailable => true;

    public void MoveToRecycleBin(string path, bool isDirectory)
    {
        // Rozhranie Windows shellu cez Microsoft.VisualBasic: spoľahlivé, bez vlastného P/Invoke.
        if (isDirectory)
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
                Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);
        else
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
                Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);
    }
}
