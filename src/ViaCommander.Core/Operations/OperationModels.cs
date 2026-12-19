using ViaCommander.Core.Vfs;

namespace ViaCommander.Core.Operations;

public enum OperationKind { Copy, Move, Delete }

public enum VerifyMode
{
    None,
    /// <summary>Po kopírovaní sa porovná veľkosť cieľového súboru.</summary>
    Size,
    /// <summary>Cieľ sa znova prečíta a porovná sa kontrolný súčet SHA-256 (pomalšie, najistejšie).</summary>
    Hash
}

public enum ConflictChoice { Overwrite, OverwriteIfNewer, Skip, Rename, Cancel }

public sealed record ConflictDecision(ConflictChoice Choice, bool ApplyToAll);

public sealed record ConflictInfo(VfsEntry Source, VfsEntry Existing);

public enum ErrorChoice { Retry, Skip, SkipAll, Abort }

/// <summary>Otázky, ktoré operácia kladie používateľovi počas behu.</summary>
public interface IOperationUi
{
    Task<ConflictDecision> ResolveConflictAsync(ConflictInfo info, CancellationToken ct);
    Task<ErrorChoice> HandleErrorAsync(string item, Exception error, CancellationToken ct);
}

/// <summary>Bez dialógov: konflikty rieši podľa zadanej voľby, pri chybe preskočí.</summary>
public sealed class NonInteractiveUi : IOperationUi
{
    private readonly ConflictChoice _choice;
    public NonInteractiveUi(ConflictChoice choice = ConflictChoice.Skip) => _choice = choice;
    public Task<ConflictDecision> ResolveConflictAsync(ConflictInfo info, CancellationToken ct) =>
        Task.FromResult(new ConflictDecision(_choice, true));
    public Task<ErrorChoice> HandleErrorAsync(string item, Exception error, CancellationToken ct) =>
        Task.FromResult(ErrorChoice.Skip);
}

public sealed record OperationRequest(
    OperationKind Kind,
    IReadOnlyList<string> Sources,
    string? TargetDirectory = null,
    /// <summary>Nový názov (platí iba pri jednom zdroji).</summary>
    string? TargetName = null,
    bool Recycle = true,
    VerifyMode Verify = VerifyMode.Size);

public sealed class OperationProgress
{
    public string Phase { get; init; } = "";
    public string CurrentItem { get; init; } = "";
    public long TotalBytes { get; init; }
    public long DoneBytes { get; init; }
    public int TotalFiles { get; init; }
    public int DoneFiles { get; init; }
    public double BytesPerSecond { get; init; }

    public double Fraction =>
        TotalBytes > 0 ? Math.Min(1.0, (double)DoneBytes / TotalBytes)
        : TotalFiles > 0 ? Math.Min(1.0, (double)DoneFiles / TotalFiles) : 0;
}

public sealed record OperationFailure(string Item, string Message);

public sealed class OperationResult
{
    public int FilesProcessed { get; set; }
    public int FilesSkipped { get; set; }
    public long BytesProcessed { get; set; }
    public List<OperationFailure> Failures { get; } = new();
    public bool Canceled { get; set; }
    public TimeSpan Elapsed { get; set; }
    public bool Success => !Canceled && Failures.Count == 0;
}
