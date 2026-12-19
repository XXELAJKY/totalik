using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using ViaCommander.Core.Vfs;

namespace ViaCommander.Core.Operations;

/// <summary>
/// Vykonáva kopírovanie, presun a mazanie nad ľubovoľnými providermi
/// (lokálny disk ↔ archív ↔ FTP/FTPS/SFTP).
/// </summary>
public sealed class OperationRunner
{
    private const int BufferSize = 256 * 1024;
    private readonly VfsRouter _vfs;

    public OperationRunner(VfsRouter vfs) => _vfs = vfs;

    /// <summary>Najmenší odstup medzi hláseniami priebehu (ms). V testoch 0.</summary>
    public int ProgressIntervalMs { get; set; } = 100;

    private sealed class PlanItem
    {
        public required string Source { get; init; }
        public required string Target { get; init; }
        public bool IsDirectory { get; init; }
        public long Size { get; init; }
        public DateTime? Modified { get; init; }
        public required VfsEntry Entry { get; init; }
    }

    private sealed class Context
    {
        public required OperationRequest Request;
        public required IOperationUi Ui;
        public IProgress<OperationProgress>? Progress;
        public int IntervalMs = 100;
        public OperationResult Result = new();
        public long TotalBytes, DoneBytes;
        public int TotalFiles, DoneFiles;
        public string Phase = "";
        public string Current = "";
        public ConflictChoice? AllConflicts;
        public bool SkipAllErrors;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        private long _lastReport;
        private long _speedMarkMs;
        private long _speedMarkBytes;
        private double _speed;

        public void Report(bool force = false)
        {
            if (Progress is null) return;
            var now = Clock.ElapsedMilliseconds;
            if (!force && now - _lastReport < IntervalMs) return;
            _lastReport = now;
            if (now - _speedMarkMs >= 750)
            {
                var dt = (now - _speedMarkMs) / 1000.0;
                var inst = (DoneBytes - _speedMarkBytes) / Math.Max(dt, 0.001);
                _speed = _speed <= 0 ? inst : _speed * 0.6 + inst * 0.4;
                _speedMarkMs = now;
                _speedMarkBytes = DoneBytes;
            }
            Progress.Report(new OperationProgress
            {
                Phase = Phase,
                CurrentItem = Current,
                TotalBytes = TotalBytes,
                DoneBytes = DoneBytes,
                TotalFiles = TotalFiles,
                DoneFiles = DoneFiles,
                BytesPerSecond = _speed
            });
        }
    }

    public async Task<OperationResult> RunAsync(OperationRequest request, IOperationUi ui,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var ctx = new Context { Request = request, Ui = ui, Progress = progress, IntervalMs = ProgressIntervalMs };
        try
        {
            switch (request.Kind)
            {
                case OperationKind.Delete: await DeleteAsync(ctx, ct).ConfigureAwait(false); break;
                case OperationKind.Copy:
                case OperationKind.Move: await CopyOrMoveAsync(ctx, ct).ConfigureAwait(false); break;
            }
        }
        catch (OperationCanceledException)
        {
            ctx.Result.Canceled = true;
        }
        ctx.Result.Elapsed = ctx.Clock.Elapsed;
        ctx.Phase = "Hotovo";
        ctx.Report(true);
        return ctx.Result;
    }

    // ================= mazanie =================

    private async Task DeleteAsync(Context ctx, CancellationToken ct)
    {
        ctx.TotalFiles = ctx.Request.Sources.Count;
        ctx.Phase = "Mazanie";
        if (ctx.Request.Sources.Count == 0) return;
        using var batch = _vfs.For(ctx.Request.Sources[0]).BeginBatch(ctx.Request.Sources[0], true);
        foreach (var src in ctx.Request.Sources)
        {
            ct.ThrowIfCancellationRequested();
            ctx.Current = src;
            ctx.Report(true);
            await RunWithRetryAsync(ctx, src, async () =>
            {
                await _vfs.For(src).DeleteAsync(src, ctx.Request.Recycle, ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
            ctx.DoneFiles++;
            ctx.Result.FilesProcessed++;
        }
    }

    // ================= kopírovanie / presun =================

    private async Task CopyOrMoveAsync(Context ctx, CancellationToken ct)
    {
        var req = ctx.Request;
        var move = req.Kind == OperationKind.Move;
        if (req.TargetDirectory is null) throw new ArgumentException("Chýba cieľový priečinok.");
        if (req.Sources.Count == 0) return;
        var targetDir = req.TargetDirectory;
        var dstProvider = _vfs.For(targetDir);
        var firstSrc = req.Sources[0];
        var srcProvider = _vfs.For(firstSrc);

        if (srcProvider is ArchiveProvider && dstProvider is ArchiveProvider && _vfs.IsSameStorage(firstSrc, targetDir))
            throw new NotSupportedException("Kopírovanie v rámci jedného archívu nie je podporované.");
        if (move && srcProvider is ArchiveProvider && !srcProvider.CanWrite(firstSrc))
            throw new NotSupportedException("Z tohto archívu sa nedá presúvať (iba kopírovať).");

        using var srcBatch = srcProvider.BeginBatch(firstSrc, move && srcProvider is ArchiveProvider);
        using var dstBatch = dstProvider.BeginBatch(targetDir, true);

        // 1) rýchle premenovanie v rámci jedného úložiska
        var remaining = new List<string>();
        foreach (var src in req.Sources)
        {
            ct.ThrowIfCancellationRequested();
            var name = req.Sources.Count == 1 && !string.IsNullOrEmpty(req.TargetName) ? req.TargetName! : _vfs.GetName(src);
            var target = _vfs.Combine(targetDir, name);
            if (move && srcProvider is not ArchiveProvider && _vfs.IsSameStorage(src, targetDir))
            {
                if (string.Equals(src, target, StringComparison.Ordinal)) { ctx.Result.FilesSkipped++; continue; }
                var existing = await dstProvider.StatAsync(target, ct).ConfigureAwait(false);
                var srcEntry = await srcProvider.StatAsync(src, ct).ConfigureAwait(false);
                var sameEntry = existing is not null && !dstProvider.IsCaseSensitive &&
                                string.Equals(src, target, StringComparison.OrdinalIgnoreCase);
                if ((existing is null || sameEntry) && srcEntry is not null)
                {
                    ctx.Phase = "Presúvanie";
                    ctx.Current = src;
                    ctx.Report(true);
                    var done = await TryAsync(ctx, src, () => srcProvider.RenameAsync(src, target, ct), ct).ConfigureAwait(false);
                    if (done) { ctx.Result.FilesProcessed++; }
                    continue;
                }
            }
            remaining.Add(src);
        }
        if (remaining.Count == 0) return;

        // 2) plán: rekurzívne zistenie všetkých položiek
        ctx.Phase = "Príprava";
        ctx.Report(true);
        var plan = new List<PlanItem>();
        foreach (var src in remaining)
        {
            ct.ThrowIfCancellationRequested();
            var name = req.Sources.Count == 1 && !string.IsNullOrEmpty(req.TargetName) ? req.TargetName! : _vfs.GetName(src);
            var target = _vfs.Combine(targetDir, name);
            await RunWithRetryAsync(ctx, src, async () =>
            {
                var entry = await srcProvider.StatAsync(src, ct).ConfigureAwait(false)
                            ?? throw new FileNotFoundException("Zdroj neexistuje.", src);
                if (entry.IsDirectory && IsInside(target, src))
                    throw new InvalidOperationException("Priečinok sa nedá kopírovať ani presunúť sám do seba.");
                await PlanAsync(src, target, entry, plan, ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        ctx.TotalFiles = plan.Count(p => !p.IsDirectory);
        ctx.TotalBytes = plan.Where(p => !p.IsDirectory && p.Size > 0).Sum(p => p.Size);
        ctx.Phase = move ? "Presúvanie" : "Kopírovanie";
        ctx.Report(true);

        // 3) vykonanie
        var failedPrefixes = new List<string>();
        var sourceDirs = new List<PlanItem>();
        foreach (var item in plan)
        {
            ct.ThrowIfCancellationRequested();
            ctx.Current = item.Source;
            ctx.Report();
            if (item.IsDirectory)
            {
                sourceDirs.Add(item);
                await RunWithRetryAsync(ctx, item.Source, async () =>
                {
                    var ex = await dstProvider.StatAsync(item.Target, ct).ConfigureAwait(false);
                    if (ex is { IsDirectory: false })
                        throw new IOException("V cieli existuje súbor s rovnakým názvom ako priečinok.");
                    if (ex is null) await dstProvider.CreateDirectoryAsync(item.Target, ct).ConfigureAwait(false);
                }, ct).ConfigureAwait(false);
                continue;
            }

            var ok = await RunWithRetryAsync(ctx, item.Source, async () =>
            {
                var target = item.Target;
                var existing = await dstProvider.StatAsync(target, ct).ConfigureAwait(false);
                if (existing is not null)
                {
                    if (existing.IsDirectory)
                        throw new IOException("V cieli existuje priečinok s rovnakým názvom ako súbor.");
                    var choice = ctx.AllConflicts;
                    if (choice is null)
                    {
                        var decision = await ctx.Ui.ResolveConflictAsync(new ConflictInfo(item.Entry, existing), ct).ConfigureAwait(false);
                        choice = decision.Choice;
                        if (decision.ApplyToAll) ctx.AllConflicts = decision.Choice;
                    }
                    switch (choice)
                    {
                        case ConflictChoice.Cancel: throw new OperationCanceledException();
                        case ConflictChoice.Skip:
                            Skipped(ctx, item); return;
                        case ConflictChoice.OverwriteIfNewer:
                            if (!(item.Modified is { } sm && existing.Modified is { } em && sm > em.AddSeconds(2)))
                            { Skipped(ctx, item); return; }
                            break;
                        case ConflictChoice.Rename:
                            target = await UniqueNameAsync(dstProvider, target, ct).ConfigureAwait(false);
                            break;
                    }
                }
                await CopyFileAsync(ctx, item, target, srcProvider, dstProvider, ct).ConfigureAwait(false);
                if (move) await srcProvider.DeleteAsync(item.Source, false, ct).ConfigureAwait(false);
                ctx.DoneFiles++;
                ctx.Result.FilesProcessed++;
            }, ct).ConfigureAwait(false);

            if (!ok) failedPrefixes.Add(item.Source);
        }

        // 4) presun: odstránenie prázdnych zdrojových priečinkov (zdola nahor)
        if (move)
        {
            for (var i = sourceDirs.Count - 1; i >= 0; i--)
            {
                var d = sourceDirs[i];
                if (failedPrefixes.Any(f => IsInside(f, d.Source) || f == d.Source)) continue;
                try
                {
                    var left = await srcProvider.ListAsync(d.Source, ct).ConfigureAwait(false);
                    if (left.Count == 0) await srcProvider.DeleteAsync(d.Source, false, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch { /* neprázdny alebo nedostupný priečinok sa nechá */ }
            }
        }
    }

    private static void Skipped(Context ctx, PlanItem item)
    {
        ctx.Result.FilesSkipped++;
        ctx.DoneFiles++;
        if (item.Size > 0) ctx.DoneBytes += item.Size;
    }

    private bool IsInside(string path, string container)
    {
        // true, ak je `path` totožná s `container` alebo leží pod ním (iba ak ide o ten istý provider)
        try
        {
            if (!ReferenceEquals(_vfs.For(path), _vfs.For(container))) return false;
        }
        catch { return false; }
        var cmp = _vfs.For(path).IsCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var a = path.TrimEnd('\\', '/');
        var c = container.TrimEnd('\\', '/');
        if (a.Equals(c, cmp)) return true;
        return a.StartsWith(c + "\\", cmp) || a.StartsWith(c + "/", cmp);
    }

    private async Task PlanAsync(string source, string target, VfsEntry entry, List<PlanItem> plan, CancellationToken ct)
    {
        plan.Add(new PlanItem
        {
            Source = source,
            Target = target,
            IsDirectory = entry.IsDirectory,
            Size = entry.Size,
            Modified = entry.Modified,
            Entry = entry
        });
        if (!entry.IsDirectory) return;
        var children = await _vfs.For(source).ListAsync(source, ct).ConfigureAwait(false);
        foreach (var child in children.OrderBy(c => !c.IsDirectory).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var childSource = _vfs.Combine(source, child.Name);
            var childTarget = _vfs.Combine(target, child.Name);
            await PlanAsync(childSource, childTarget, child, plan, ct).ConfigureAwait(false);
        }
    }

    private static async Task<string> UniqueNameAsync(IVfsProvider provider, string target, CancellationToken ct)
    {
        var parent = provider.GetParent(target) ?? "";
        var name = provider.GetName(target);
        var dot = name.LastIndexOf('.');
        var stem = dot > 0 ? name[..dot] : name;
        var ext = dot > 0 ? name[dot..] : "";
        for (var i = 2; i < 10000; i++)
        {
            var candidate = provider.Combine(parent, $"{stem} ({i}){ext}");
            if (await provider.StatAsync(candidate, ct).ConfigureAwait(false) is null) return candidate;
        }
        throw new IOException("Nepodarilo sa nájsť voľný názov súboru.");
    }

    private async Task CopyFileAsync(Context ctx, PlanItem item, string target,
        IVfsProvider srcProvider, IVfsProvider dstProvider, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        var verify = ctx.Request.Verify;
        var remoteTarget = dstProvider is SftpProvider or FtpProvider;
        var canVerifyTarget = dstProvider is not ArchiveProvider;
        using var hash = verify == VerifyMode.Hash && canVerifyTarget ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        long written = 0;
        var targetOpened = false;
        try
        {
            await using (var src = await srcProvider.OpenReadAsync(item.Source, ct).ConfigureAwait(false))
            await using (var dst = await dstProvider.OpenWriteAsync(target, item.Size >= 0 ? item.Size : null,
                             item.Modified?.ToUniversalTime(), ct).ConfigureAwait(false))
            {
                targetOpened = true;
                int n;
                while ((n = await src.ReadAsync(buffer.AsMemory(0, BufferSize), ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    hash?.AppendData(buffer, 0, n);
                    written += n;
                    ctx.DoneBytes += n;
                    ctx.Report();
                }
                await dst.FlushAsync(ct).ConfigureAwait(false);
            }

            if (item.Modified is { } m) await dstProvider.SetModifiedAsync(target, m.ToUniversalTime(), ct).ConfigureAwait(false);

            if (canVerifyTarget && (verify != VerifyMode.None || remoteTarget))
            {
                var st = await dstProvider.StatAsync(target, ct).ConfigureAwait(false);
                // Vzdialené servery niekedy dokončia zápis o chvíľu neskôr: pár krátkych opakovaní.
                for (var retry = 0; remoteTarget && retry < 10 && (st is null || st.Size != written); retry++)
                {
                    await Task.Delay(200, ct).ConfigureAwait(false);
                    st = await dstProvider.StatAsync(target, ct).ConfigureAwait(false);
                }
                if (st is null || st.Size != written)
                    throw new IOException($"Kontrola zlyhala: cieľový súbor má {(st?.Size ?? -1)} B, očakávalo sa {written} B.");
                if (hash is not null)
                {
                    var expected = hash.GetHashAndReset();
                    using var again = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    await using var check = await dstProvider.OpenReadAsync(target, ct).ConfigureAwait(false);
                    int r;
                    while ((r = await check.ReadAsync(buffer.AsMemory(0, BufferSize), ct).ConfigureAwait(false)) > 0)
                        again.AppendData(buffer, 0, r);
                    if (!again.GetHashAndReset().AsSpan().SequenceEqual(expected))
                        throw new IOException("Kontrola zlyhala: kontrolný súčet cieľového súboru sa nezhoduje.");
                }
            }
        }
        catch
        {
            if (targetOpened)
            {
                try { await dstProvider.DeleteAsync(target, false, CancellationToken.None).ConfigureAwait(false); } catch { }
            }
            ctx.DoneBytes -= Math.Min(written, ctx.DoneBytes);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        ctx.Result.BytesProcessed += written;
    }

    // ================= spoločné pomocné =================

    /// <summary>Vykoná akciu; pri chybe sa opýta používateľa (znova / preskočiť / všetko preskočiť / zrušiť).</summary>
    private async Task<bool> RunWithRetryAsync(Context ctx, string item, Func<Task> action, CancellationToken ct)
    {
        while (true)
        {
            try
            {
                await action().ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                if (ctx.SkipAllErrors)
                {
                    ctx.Result.Failures.Add(new OperationFailure(item, ex.Message));
                    return false;
                }
                var choice = await ctx.Ui.HandleErrorAsync(item, ex, ct).ConfigureAwait(false);
                switch (choice)
                {
                    case ErrorChoice.Retry: continue;
                    case ErrorChoice.Abort:
                        ctx.Result.Failures.Add(new OperationFailure(item, ex.Message));
                        throw new OperationCanceledException();
                    case ErrorChoice.SkipAll:
                        ctx.SkipAllErrors = true;
                        goto default;
                    default:
                        ctx.Result.Failures.Add(new OperationFailure(item, ex.Message));
                        return false;
                }
            }
        }
    }

    private Task<bool> TryAsync(Context ctx, string item, Func<Task> action, CancellationToken ct) =>
        RunWithRetryAsync(ctx, item, action, ct);
}
