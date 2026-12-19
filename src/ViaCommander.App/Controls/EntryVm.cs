using System.ComponentModel;
using System.Windows.Media;
using ViaCommander.App.Services;
using ViaCommander.Core.Tools;
using ViaCommander.Core.Vfs;

namespace ViaCommander.App.Controls;

public sealed class EntryVm : INotifyPropertyChanged
{
    private bool _marked;
    private long? _computedSize;
    private ImageSource? _icon;
    private bool _iconLoaded;

    public EntryVm(VfsEntry entry) => Entry = entry;

    public VfsEntry Entry { get; }

    public bool IsParent => Entry.IsParentLink;
    public bool IsDirectory => Entry.IsDirectory || Entry.IsParentLink;
    public string FullPath => Entry.FullPath;

    public string DisplayName => Entry.IsParentLink ? ".." : Entry.BaseName;
    public string Ext => Entry.IsParentLink ? "" : Entry.Extension;

    public string SizeText =>
        Entry.IsParentLink ? "<DIR>"
        : Entry.IsDirectory ? (_computedSize is { } c ? SizeFormatter.Format(c) : "<DIR>")
        : SizeFormatter.Format(Entry.Size);

    public string DateText => Entry.Modified is { } m && !Entry.IsParentLink ? m.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : "";
    public string Attr => Entry.Attributes;

    /// <summary>Veľkosť na súčet označených (priečinok iba ak bola vypočítaná).</summary>
    public long KnownSize => Entry.IsDirectory ? (_computedSize ?? 0) : Math.Max(0, Entry.Size);

    public ImageSource? Icon
    {
        get
        {
            if (!_iconLoaded)
            {
                _iconLoaded = true;
                var local = VfsPath.IsRemote(Entry.FullPath) || VfsPath.IsArchivePath(Entry.FullPath) ? null : Entry.FullPath;
                _icon = ShellIcons.Get(Entry.Name, IsDirectory, local);
            }
            return _icon;
        }
    }

    public bool Marked
    {
        get => _marked;
        set { if (_marked != value) { _marked = value; Raise(nameof(Marked)); } }
    }

    public void SetComputedSize(long size)
    {
        _computedSize = size;
        Raise(nameof(SizeText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
