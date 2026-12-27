using System;
using System.Collections.Generic;
using System.IO;
using CanvasDesktop.Hosting;
using Xunit;

namespace CanvasDesktop.Tests;

public class DesktopRecoveryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "CanvasRecoveryTests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { }
    }

    [Fact]
    public void Journal_RoundTripsWindowIdentitiesAndOwner()
    {
        var journal = new DesktopRecoveryJournal(_directory);
        var windows = new Dictionary<IntPtr, uint>
        {
            [(IntPtr)101] = 55,
            [(IntPtr)202] = 77,
            [IntPtr.Zero] = 99,
            [(IntPtr)303] = 0
        };

        journal.Write(ownerProcessId: 1234, ownerStartUtcTicks: 987654, windows);

        var read = journal.TryRead();
        Assert.NotNull(read);
        Assert.Equal(1234, read!.OwnerProcessId);
        Assert.Equal(987654, read.OwnerStartUtcTicks);
        Assert.Collection(read.Windows,
            entry => { Assert.Equal(101, entry.Handle); Assert.Equal(55u, entry.ProcessId); },
            entry => { Assert.Equal(202, entry.Handle); Assert.Equal(77u, entry.ProcessId); });

        journal.Delete();
        Assert.Null(journal.TryRead());
    }

    [Fact]
    public void Journal_IgnoresCorruptFileAndCanBeOverwritten()
    {
        var journal = new DesktopRecoveryJournal(_directory);
        Directory.CreateDirectory(_directory);
        File.WriteAllText(journal.FilePath, "{ not json");

        Assert.Null(journal.TryRead());

        journal.Write(42, 7, new Dictionary<IntPtr, uint> { [(IntPtr)9] = 11 });
        var read = journal.TryRead();
        Assert.NotNull(read);
        Assert.Single(read!.Windows);
        Assert.Equal(9, read.Windows[0].Handle);
    }
}
