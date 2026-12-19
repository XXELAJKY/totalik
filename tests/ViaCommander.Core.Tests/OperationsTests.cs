using ViaCommander.Core.Operations;
using ViaCommander.Core.Vfs;

namespace ViaCommander.Core.Tests;

public class LocalOperationsTests
{
    private static TempDir BuildTree()
    {
        var t = new TempDir();
        t.File("src/a.txt", "Ahoj");
        t.File("src/dir/b.txt", "B obsah");
        t.Bytes("src/dir/sub/c.bin", 300_000, 7);
        t.Dir("src/empty");
        t.File("src/dir/špeciálny súbor ľščť.txt", "diakritika");
        return t;
    }

    [Fact]
    public async Task Copy_tree_is_identical_and_keeps_timestamps()
    {
        using var t = BuildTree();
        var old = new DateTime(2020, 5, 17, 10, 30, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(t.P("src/a.txt"), old);
        using var vfs = Env.Router();
        var res = await Env.Run(vfs, Env.Copy(new[] { t.P("src") }, t.Dir("dst"), VerifyMode.Hash));
        Assert.True(res.Success, string.Join(";", res.Failures.Select(f => f.Message)));
        Assert.Equal(4, res.FilesProcessed);
        Assert.Equal(Hashing.HashTree(t.P("src")), Hashing.HashTree(t.P("dst/src")));
        Assert.Equal(old, File.GetLastWriteTimeUtc(t.P("dst/src/a.txt")));
        Assert.True(Directory.Exists(t.P("dst/src/empty")));
    }

    [Fact]
    public async Task Copy_reports_progress_with_totals()
    {
        using var t = BuildTree();
        using var vfs = Env.Router();
        OperationProgress? last = null;
        var progress = new SyncProgress(p => last = p);
        await Env.Run(vfs, Env.Copy(new[] { t.P("src") }, t.Dir("dst")), progress: progress);
        Assert.NotNull(last);
        Assert.Equal(4, last!.TotalFiles);
        Assert.Equal(last.TotalBytes, last.DoneBytes);
        Assert.Equal(1.0, last.Fraction, 3);
    }

    private sealed class SyncProgress : IProgress<OperationProgress>
    {
        private readonly Action<OperationProgress> _a;
        public SyncProgress(Action<OperationProgress> a) => _a = a;
        public void Report(OperationProgress value) => _a(value);
    }

    [Fact]
    public async Task Conflict_skip_keeps_existing()
    {
        using var t = new TempDir();
        t.File("s/x.txt", "nove"); t.File("d/x.txt", "stare");
        using var vfs = Env.Router();
        var ui = new RecordingUi { Conflict = new(ConflictChoice.Skip, false) };
        var res = await Env.Run(vfs, Env.Copy(new[] { t.P("s/x.txt") }, t.P("d")), ui);
        Assert.Equal(1, ui.ConflictCount);
        Assert.Equal(1, res.FilesSkipped);
        Assert.Equal("stare", File.ReadAllText(t.P("d/x.txt")));
    }

    [Fact]
    public async Task Conflict_overwrite_replaces()
    {
        using var t = new TempDir();
        t.File("s/x.txt", "nove"); t.File("d/x.txt", "stare");
        using var vfs = Env.Router();
        var ui = new RecordingUi { Conflict = new(ConflictChoice.Overwrite, false) };
        await Env.Run(vfs, Env.Copy(new[] { t.P("s/x.txt") }, t.P("d")), ui);
        Assert.Equal("nove", File.ReadAllText(t.P("d/x.txt")));
    }

    [Fact]
    public async Task Conflict_rename_keeps_both()
    {
        using var t = new TempDir();
        t.File("s/x.txt", "nove"); t.File("d/x.txt", "stare"); t.File("d/x (2).txt", "druhe");
        using var vfs = Env.Router();
        var ui = new RecordingUi { Conflict = new(ConflictChoice.Rename, false) };
        await Env.Run(vfs, Env.Copy(new[] { t.P("s/x.txt") }, t.P("d")), ui);
        Assert.Equal("stare", File.ReadAllText(t.P("d/x.txt")));
        Assert.Equal("nove", File.ReadAllText(t.P("d/x (3).txt")));
    }

    [Fact]
    public async Task Conflict_overwrite_if_newer_and_apply_to_all()
    {
        using var t = new TempDir();
        t.File("s/new.txt", "NOVY"); t.File("d/new.txt", "stary");
        t.File("s/old.txt", "STARY"); t.File("d/old.txt", "novy");
        File.SetLastWriteTimeUtc(t.P("s/new.txt"), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(t.P("d/new.txt"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(t.P("s/old.txt"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(t.P("d/old.txt"), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        using var vfs = Env.Router();
        var ui = new RecordingUi { Conflict = new(ConflictChoice.OverwriteIfNewer, true) };
        await Env.Run(vfs, Env.Copy(new[] { t.P("s/new.txt"), t.P("s/old.txt") }, t.P("d")), ui);
        Assert.Equal(1, ui.ConflictCount); // „pre všetky“ sa pýta iba raz
        Assert.Equal("NOVY", File.ReadAllText(t.P("d/new.txt")));
        Assert.Equal("novy", File.ReadAllText(t.P("d/old.txt")));
    }

    [Fact]
    public async Task Move_on_same_volume_renames_and_removes_source()
    {
        using var t = BuildTree();
        using var vfs = Env.Router();
        var before = Hashing.HashTree(t.P("src"));
        var res = await Env.Run(vfs, Env.Move(new[] { t.P("src") }, t.Dir("dst")));
        Assert.True(res.Success);
        Assert.False(Directory.Exists(t.P("src")));
        Assert.Equal(before, Hashing.HashTree(t.P("dst/src")));
    }

    [Fact]
    public async Task Move_merges_into_existing_directory_and_cleans_source()
    {
        using var t = new TempDir();
        t.File("src/dir/new.txt", "1"); t.File("src/dir/both.txt", "zdroj");
        t.File("dst/dir/old.txt", "2"); t.File("dst/dir/both.txt", "cielovy");
        using var vfs = Env.Router();
        var ui = new RecordingUi { Conflict = new(ConflictChoice.Overwrite, true) };
        var res = await Env.Run(vfs, Env.Move(new[] { t.P("src/dir") }, t.P("dst")), ui);
        Assert.True(res.Success, string.Join(";", res.Failures.Select(f => f.Message)));
        Assert.Equal("zdroj", File.ReadAllText(t.P("dst/dir/both.txt")));
        Assert.True(File.Exists(t.P("dst/dir/old.txt")));
        Assert.True(File.Exists(t.P("dst/dir/new.txt")));
        Assert.False(Directory.Exists(t.P("src/dir")));
    }

    [Fact]
    public async Task Move_skipped_conflict_keeps_source()
    {
        using var t = new TempDir();
        t.File("s/x.txt", "zdroj"); t.File("d/x.txt", "ciel");
        using var vfs = Env.Router();
        await Env.Run(vfs, Env.Move(new[] { t.P("s/x.txt") }, t.P("d")), new RecordingUi { Conflict = new(ConflictChoice.Skip, true) });
        Assert.True(File.Exists(t.P("s/x.txt")));
        Assert.Equal("ciel", File.ReadAllText(t.P("d/x.txt")));
    }

    [Fact]
    public async Task Rename_via_move_with_target_name()
    {
        using var t = new TempDir();
        t.File("a/stary.txt", "x");
        using var vfs = Env.Router();
        var res = await Env.Run(vfs, Env.Move(new[] { t.P("a/stary.txt") }, t.P("a"), "novy.txt"));
        Assert.True(res.Success);
        Assert.False(File.Exists(t.P("a/stary.txt")));
        Assert.Equal("x", File.ReadAllText(t.P("a/novy.txt")));
    }

    [Fact]
    public async Task Copy_with_new_name()
    {
        using var t = new TempDir();
        t.File("a/f.txt", "x");
        using var vfs = Env.Router();
        await Env.Run(vfs, Env.Copy(new[] { t.P("a/f.txt") }, t.P("b"), name: "g.txt"));
        Assert.Equal("x", File.ReadAllText(t.P("b/g.txt")));
    }

    [Fact]
    public async Task Copy_directory_into_itself_is_rejected()
    {
        using var t = new TempDir();
        t.File("a/f.txt", "x"); t.Dir("a/b");
        using var vfs = Env.Router();
        var ui = new RecordingUi();
        var res = await Env.Run(vfs, Env.Copy(new[] { t.P("a") }, t.P("a/b")), ui);
        Assert.Single(res.Failures);
        Assert.Contains("sám do seba", res.Failures[0].Message);
        Assert.False(Directory.Exists(t.P("a/b/a")));
    }

    [Fact]
    public async Task Missing_source_is_reported_not_thrown()
    {
        using var t = new TempDir();
        using var vfs = Env.Router();
        var ui = new RecordingUi();
        var res = await Env.Run(vfs, Env.Copy(new[] { t.P("neexistuje.txt") }, t.Dir("d")), ui);
        Assert.Single(res.Failures);
        Assert.Single(ui.Errors);
    }

    [Fact]
    public async Task Error_abort_cancels_the_operation()
    {
        using var t = new TempDir();
        t.File("s/a.txt", "1"); t.File("s/b.txt", "2");
        using var vfs = Env.Router();
        var ui = new RecordingUi { Error = ErrorChoice.Abort };
        var res = await Env.Run(vfs, Env.Copy(new[] { t.P("s/nieje.txt"), t.P("s/a.txt"), t.P("s/b.txt") }, t.Dir("d")), ui);
        Assert.True(res.Canceled);
        Assert.False(File.Exists(t.P("d/a.txt")));
    }

    [Fact]
    public async Task Delete_to_recycle_bin_goes_through_bin()
    {
        using var t = new TempDir();
        t.File("x/a.txt", "1"); t.File("y.txt", "2");
        var bin = new FakeRecycleBin(t.P("bin"));
        using var vfs = Env.Router(bin: bin);
        var res = await Env.Run(vfs, Env.Delete(new[] { t.P("x"), t.P("y.txt") }, recycle: true));
        Assert.True(res.Success);
        Assert.Equal(2, bin.Moved.Count);
        Assert.False(Directory.Exists(t.P("x")));
        Assert.Equal(2, Directory.GetFileSystemEntries(t.P("bin")).Length);
    }

    [Fact]
    public async Task Delete_permanent_removes_readonly_files_and_trees()
    {
        using var t = new TempDir();
        var ro = t.File("x/sub/ro.txt", "1");
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        using var vfs = Env.Router();
        var res = await Env.Run(vfs, Env.Delete(new[] { t.P("x") }, recycle: false));
        Assert.True(res.Success, string.Join(";", res.Failures.Select(f => f.Message)));
        Assert.False(Directory.Exists(t.P("x")));
    }

    [Fact]
    public async Task Cancel_removes_partial_target_file()
    {
        using var t = new TempDir();
        t.Bytes("s/big.bin", 40_000_000, 3);
        using var vfs = Env.Router();
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p => { if (p.DoneBytes > 2_000_000) cts.Cancel(); });
        var res = await new OperationRunner(vfs) { ProgressIntervalMs = 0 }.RunAsync(Env.Copy(new[] { t.P("s/big.bin") }, t.Dir("d")), new RecordingUi(), progress, cts.Token);
        Assert.True(res.Canceled);
        Assert.False(File.Exists(t.P("d/big.bin")));
    }

    [Fact]
    public async Task Big_file_copy_with_hash_verification()
    {
        using var t = new TempDir();
        t.Bytes("s/big.bin", 12_345_678, 9);
        using var vfs = Env.Router();
        var res = await Env.Run(vfs, Env.Copy(new[] { t.P("s/big.bin") }, t.Dir("d"), VerifyMode.Hash));
        Assert.True(res.Success);
        Assert.Equal(12_345_678, new FileInfo(t.P("d/big.bin")).Length);
        Assert.Equal(Hashing.HashTree(t.P("s")), Hashing.HashTree(t.P("d")));
    }

    [Fact]
    public async Task Local_listing_and_stat()
    {
        using var t = BuildTree();
        using var vfs = Env.Router();
        var list = await vfs.ListAsync(t.P("src"));
        Assert.Contains(list, e => e.Name == "a.txt" && e.Size == 4 && !e.IsDirectory);
        Assert.Contains(list, e => e.Name == "dir" && e.IsDirectory && e.Size == -1);
        Assert.Null(await vfs.StatAsync(t.P("neexistuje")));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => vfs.ListAsync(t.P("neexistuje")));
    }

    [Fact]
    public async Task Queue_runs_jobs_in_order_and_reports_state()
    {
        using var t = new TempDir();
        t.File("s/a.txt", "1"); t.File("s/b.txt", "2");
        using var vfs = Env.Router();
        using var q = new OperationQueue(new OperationRunner(vfs), () => new RecordingUi());
        var states = new List<(int, JobState)>();
        q.JobChanged += (_, j) => { lock (states) states.Add((j.Id, j.State)); };
        var j1 = q.Enqueue(Env.Copy(new[] { t.P("s/a.txt") }, t.Dir("d")), "kopia 1");
        var j2 = q.Enqueue(Env.Copy(new[] { t.P("s/b.txt") }, t.P("d")), "kopia 2");
        await Task.WhenAll(j1.Completion, j2.Completion).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(JobState.Completed, j1.State);
        Assert.Equal(JobState.Completed, j2.State);
        Assert.True(File.Exists(t.P("d/a.txt")) && File.Exists(t.P("d/b.txt")));
        lock (states)
        {
            Assert.True(states.IndexOf((1, JobState.Completed)) < states.IndexOf((2, JobState.Running)));
        }
    }

    [Fact]
    public async Task Queue_cancel_marks_job_canceled()
    {
        using var t = new TempDir();
        t.Bytes("s/big.bin", 60_000_000, 5);
        using var vfs = Env.Router();
        using var q = new OperationQueue(new OperationRunner(vfs) { ProgressIntervalMs = 0 }, () => new RecordingUi());
        q.JobChanged += (_, j) => { if (j.Progress?.DoneBytes > 1_000_000) j.Cancel(); };
        var job = q.Enqueue(Env.Copy(new[] { t.P("s/big.bin") }, t.Dir("d")), "velka");
        await job.Completion.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(JobState.Canceled, job.State);
        Assert.False(File.Exists(t.P("d/big.bin")));
    }
}
