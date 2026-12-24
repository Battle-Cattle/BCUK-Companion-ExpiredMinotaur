using System.Net;
using System.Runtime.CompilerServices;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.ExpiredMinotaur.Wiz;
using BCUKCompanion.ExpiredMinotaur.Wiz.Actions;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Wiz;

public sealed class WizDeviceRelocatorTests : IDisposable
{
    private const string Mac = "a8bb50112233";

    private readonly ActionsConfigStore store = new($"BCUKCompanion.ExpiredMinotaur.Tests.{Guid.NewGuid():N}", Program.CreateRegistry());
    private readonly List<WizDiscoveredDevice> answering = [];

    public void Dispose()
    {
        string directory = Path.GetDirectoryName(store.ConfigFilePath)!;
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private int discoveries;

    private async IAsyncEnumerable<WizDiscoveredDevice> Discover(TimeSpan window, [EnumeratorCancellation] CancellationToken ct)
    {
        discoveries++;
        foreach (var device in answering)
        {
            if (!discoverSynchronously)
            {
                await Task.Yield();
            }

            yield return device;
        }
    }

    // Set by a test that checks a thread blocks: a search then runs on that thread until it has to wait.
    private bool discoverSynchronously;

    // Waits for the thread to reach something it has to wait for, then checks it stays there.
    private static void AssertBlocked(Thread thread)
    {
        Assert.True(SpinWait.SpinUntil(
            () => !thread.IsAlive || (thread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0,
            TimeSpan.FromSeconds(5)));
        Assert.False(thread.Join(TimeSpan.FromMilliseconds(500)));
    }

    private WizDeviceRelocator Relocator() => new(Discover, store);

    private WizDevice SavedDevice(string ip, string? mac = Mac)
    {
        var device = new WizDevice(Guid.NewGuid(), "Desk", ip, WizDeviceType.Light, true, true, true, mac);
        store.Save(new ActionsConfig { Devices = [device] });
        return device;
    }

    [Fact]
    public async Task ADeviceFoundByMacAtANewAddress_IsReturnedAndSaved()
    {
        var device = SavedDevice("192.168.1.20");
        answering.Add(new WizDiscoveredDevice("192.168.1.99", "OTHER", "ffffffffffff"));
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", "A8:BB:50:11:22:33"));

        var moved = await Relocator().RelocateAsync(device, CancellationToken.None);

        Assert.Equal(device with { IpAddress = "192.168.1.45" }, moved);
        Assert.Equal("192.168.1.45", Assert.Single(store.Load().Devices).IpAddress);
    }

    [Fact]
    public async Task ARecordEditedWhileSearching_IsNotOverwritten()
    {
        var device = SavedDevice("192.168.1.20");
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        var edited = device with { IpAddress = "192.168.1.60", MacAddress = null };
        // The user saves an edit to the record while the search is running.
        async IAsyncEnumerable<WizDiscoveredDevice> DiscoverAfterEdit(TimeSpan window, [EnumeratorCancellation] CancellationToken ct)
        {
            store.Save(new ActionsConfig { Devices = [edited] });
            await foreach (var found in Discover(window, ct))
            {
                yield return found;
            }
        }

        var relocator = new WizDeviceRelocator(DiscoverAfterEdit, store);
        var raised = new List<WizDeviceRelocated>();
        relocator.Relocated += (_, e) => raised.Add(e);

        var moved = await relocator.RelocateAsync(device, CancellationToken.None);

        Assert.Equal("192.168.1.45", moved?.IpAddress);
        Assert.Equal(edited, Assert.Single(store.Load().Devices));
        Assert.Empty(raised);
    }

    [Fact]
    public async Task AMoveOntoAnotherEntrysAddress_IsNotSaved()
    {
        var device = SavedDevice("192.168.1.20");
        var other = device with { Id = Guid.NewGuid(), Name = "Shelf", IpAddress = "192.168.1.45", MacAddress = null };
        store.Save(new ActionsConfig { Devices = [device, other] });
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        var relocator = Relocator();
        var reported = 0;
        relocator.Relocated += (_, _) => reported++;

        var moved = await relocator.RelocateAsync(device, CancellationToken.None);

        Assert.Equal("192.168.1.45", moved?.IpAddress);
        Assert.Equal([device, other], store.Load().Devices);
        Assert.Equal(0, reported);
    }

    [Fact]
    public void ASaveDuringAnUpdate_WaitsForItAndIsNotOverwritten()
    {
        var device = SavedDevice("192.168.1.20");
        var edited = device with { Name = "Edited" };
        var saving = new Thread(() => store.Save(new ActionsConfig { Devices = [edited] }));

        store.Update(config =>
        {
            saving.Start();

            // Wait until the save is seen blocked, so a thread that merely hasn't run yet can't pass.
            Assert.True(SpinWait.SpinUntil(
                () => !saving.IsAlive || saving.ThreadState.HasFlag(ThreadState.WaitSleepJoin), TimeSpan.FromSeconds(5)));
            Assert.True(saving.IsAlive);
            config.Devices[0] = device with { IpAddress = "192.168.1.45" };
            return true;
        });
        Assert.True(saving.Join(TimeSpan.FromSeconds(5)));

        Assert.Equal(edited, Assert.Single(store.Load().Devices));
    }

    [Fact]
    public void AnUpdateThatDeclines_WritesNothing_AndLaterLoadsDontRepeatIt()
    {
        var device = SavedDevice("192.168.1.20");
        var calls = 0;

        store.Update(config =>
        {
            calls++;
            config.Devices.Clear();
            return false;
        });

        Assert.Equal(device, Assert.Single(store.Load().Devices));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("127.0.0.2", 1)]
    [InlineData(null, 0)]
    public async Task AfterARefusedMove_ALaterEventSearchesBeforeTrustingTheOldAddress(string? foundAt, int sentToFound)
    {
        const string Success = """{"result":{"success":true}}""";
        using var old = new FakeWizDevice((_, _) => Success, IPAddress.Parse("127.0.0.1"));
        using var moved = new FakeWizDevice((_, _) => Success, IPAddress.Parse("127.0.0.2"), old.Port);
        var device = StaleDevice(old.IpAddress, moved.IpAddress);
        var relocator = Relocator();
        await relocator.RelocateAsync(device, CancellationToken.None);

        answering.Clear();
        if (foundAt is not null)
        {
            answering.Add(new WizDiscoveredDevice(foundAt, "ESP25_SHRGB_01", Mac));
        }

        var context = new WizActionContext(old.CreateClient(), store.Load().Devices, relocator);
        var ok = await new WizTurnOnAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(sentToFound == 1, ok);
        Assert.Empty(old.Requests);
        Assert.Equal(sentToFound == 1, !moved.Requests.IsEmpty); // The client may resend a command.
        Assert.All(moved.Requests, request => Assert.Contains("setPilot", request));
    }

    [Fact]
    public async Task AStaleDeviceFoundBackAtItsSavedAddress_IsSentToThere()
    {
        using var old = new FakeWizDevice((_, _) => """{"result":{"success":true}}""");
        var device = StaleDevice(old.IpAddress, "127.0.0.2");
        var relocator = Relocator();
        await relocator.RelocateAsync(device, CancellationToken.None);

        answering[0] = new WizDiscoveredDevice(old.IpAddress, "ESP25_SHRGB_01", Mac);
        var context = new WizActionContext(old.CreateClient(), store.Load().Devices, relocator);

        Assert.True(await new WizTurnOnAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));
        Assert.NotEmpty(old.Requests); // The client may resend a command.
        Assert.All(old.Requests, request => Assert.Contains("setPilot", request));
        Assert.False(relocator.IsStale(device));
    }

    [Fact]
    public async Task AnActionThatSearchedBeforeSending_DoesNotSearchAgainWhenTheSendFails()
    {
        using var silent = new FakeWizDevice((_, _) => null);
        var device = StaleDevice("127.0.0.9", silent.IpAddress);
        var relocator = Relocator();
        await relocator.RelocateAsync(device, CancellationToken.None);

        discoveries = 0;
        var context = new WizActionContext(silent.CreateClient(), store.Load().Devices, relocator);

        Assert.False(await new WizTurnOnAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));
        Assert.NotEmpty(silent.Requests);
        Assert.Equal(1, discoveries);
    }

    [Fact]
    public async Task AnEventThatListedTheOldAddress_DoesNotSendThereAfterAnotherSavedTheNewOne()
    {
        using var old = new FakeWizDevice((_, _) => """{"result":{"success":true}}""");
        var device = StaleDevice(old.IpAddress, "127.0.0.2");
        var relocator = Relocator();
        await relocator.RelocateAsync(device, CancellationToken.None);
        var context = new WizActionContext(old.CreateClient(), [device], relocator);

        store.Save(new ActionsConfig { Devices = [device] });
        await relocator.RelocateAsync(device, CancellationToken.None);
        answering.Clear();

        Assert.False(await new WizTurnOnAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));
        Assert.Empty(old.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOlderSearchFindingTheOldAddress_DoesNotClearTheMarkANewerSearchLeaves(bool newerSaves)
    {
        var device = StaleDevice("192.168.1.20", "192.168.1.45");
        var release = new TaskCompletionSource();
        var searches = 0;
        async IAsyncEnumerable<WizDiscoveredDevice> Gated(TimeSpan window, [EnumeratorCancellation] CancellationToken ct)
        {
            var older = ++searches == 2;
            if (older)
            {
                await release.Task;
            }

            yield return new WizDiscoveredDevice(older ? "192.168.1.20" : "192.168.1.45", "ESP25_SHRGB_01", Mac);
        }

        var relocator = new WizDeviceRelocator(Gated, store);
        await relocator.RelocateAsync(device, CancellationToken.None); // Marks it, so the older search has a mark to clear.
        var olderSearch = relocator.RelocateAsync(device, CancellationToken.None);
        if (newerSaves)
        {
            store.Save(new ActionsConfig { Devices = [device] }); // The other entry no longer has the new address.
        }

        await relocator.RelocateAsync(device, CancellationToken.None);
        release.SetResult();
        await olderSearch;

        Assert.True(relocator.IsStale(device));
    }

    [Fact]
    public void AnOlderSearchFinishingWhileANewerOneSaves_DoesNotClearTheMark()
    {
        var device = StaleDevice("192.168.1.20", "192.168.1.45");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var searches = 0;
        async IAsyncEnumerable<WizDiscoveredDevice> Gated(TimeSpan window, [EnumeratorCancellation] CancellationToken ct)
        {
            var older = ++searches == 2;
            if (older)
            {
                await release.Task.ConfigureAwait(false);
            }

            yield return new WizDiscoveredDevice(older ? "192.168.1.20" : "192.168.1.45", "ESP25_SHRGB_01", Mac);
        }

        var relocator = new WizDeviceRelocator(Gated, store);
        var first = new Thread(() => relocator.RelocateAsync(device, CancellationToken.None).GetAwaiter().GetResult());
        first.Start();
        Assert.True(first.Join(TimeSpan.FromSeconds(5)));
        var olderSearch = relocator.RelocateAsync(device, CancellationToken.None);
        store.Save(new ActionsConfig { Devices = [device] });
        var newer = new Thread(() => relocator.RelocateAsync(device, CancellationToken.None).GetAwaiter().GetResult());

        store.Update(_ =>
        {
            newer.Start();

            // Holding the store keeps the newer search part-way through its save while the older one finishes.
            Assert.True(SpinWait.SpinUntil(
                () => !newer.IsAlive || newer.ThreadState.HasFlag(ThreadState.WaitSleepJoin), TimeSpan.FromSeconds(5)));
            Assert.True(newer.IsAlive);
            release.SetResult();
            Assert.True(SpinWait.SpinUntil(() => olderSearch.IsCompleted, TimeSpan.FromSeconds(5)));
            Assert.True(relocator.IsStale(device));
            return false;
        });
        Assert.True(newer.Join(TimeSpan.FromSeconds(5)));

        Assert.True(relocator.IsStale(device));
    }

    [Fact]
    public async Task AMarkMadeJustAfterTheActionChecked_DoesNotCauseASecondSearch()
    {
        using var silent = new FakeWizDevice((_, _) => null);
        var device = StaleDevice(silent.IpAddress, "127.0.0.2");
        var relocator = Relocator();
        relocator.AfterStaleRead = () =>
        {
            relocator.AfterStaleRead = null;
            Task.Run(() => relocator.RelocateAsync(device, CancellationToken.None)).GetAwaiter().GetResult();
        };
        var context = new WizActionContext(silent.CreateClient(), store.Load().Devices, relocator);

        await new WizTurnOnAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(2, discoveries); // The other event's, and one for this action.
    }

    [Fact]
    public async Task AnActionWhoseSearchFindsNothing_DoesNotSendBecauseAnotherClearedTheMark()
    {
        using var other = new FakeWizDevice((_, _) => null);
        var device = StaleDevice(other.IpAddress, "127.0.0.2");
        WizDeviceRelocator? relocator = null;
        var searches = 0;
        async IAsyncEnumerable<WizDiscoveredDevice> Missing(TimeSpan window, [EnumeratorCancellation] CancellationToken ct)
        {
            var search = ++searches;
            if (search == 2)
            {
                // Another event's search finds the device back at the listed address, then this one misses it.
                await relocator!.RelocateAsync(device, ct);
                yield break;
            }

            yield return new WizDiscoveredDevice(search == 1 ? "127.0.0.2" : other.IpAddress, "ESP25_SHRGB_01", Mac);
        }

        relocator = new WizDeviceRelocator(Missing, store);
        await relocator.RelocateAsync(device, CancellationToken.None);
        store.Save(new ActionsConfig { Devices = [device] });
        var context = new WizActionContext(other.CreateClient(), store.Load().Devices, relocator);

        Assert.False(await new WizTurnOnAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));
        Assert.False(relocator.IsStale(device));
        Assert.Empty(other.Requests);
    }

    [Fact]
    public async Task ASearchStartedWhileTheNewAddressIsBeingSaved_DoesNotClearTheMark()
    {
        var device = SavedDevice("192.168.1.20");
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        var relocator = Relocator();
        var mover = new Thread(() => relocator.RelocateAsync(device, CancellationToken.None).GetAwaiter().GetResult());

        store.Update(_ =>
        {
            mover.Start();

            // Holding the store keeps that search part-way through its save.
            Assert.True(SpinWait.SpinUntil(() => relocator.IsStale(device), TimeSpan.FromSeconds(5)));
            Assert.True(mover.IsAlive);
            answering[0] = new WizDiscoveredDevice("192.168.1.20", "ESP25_SHRGB_01", Mac);
            var later = relocator.RelocateAsync(device, CancellationToken.None);
            Assert.True(SpinWait.SpinUntil(() => later.IsCompleted, TimeSpan.FromSeconds(5)));
            Assert.True(relocator.IsStale(device));
            return false;
        });
        Assert.True(mover.Join(TimeSpan.FromSeconds(5)));

        Assert.True(relocator.IsStale(device));
        await relocator.RelocateAsync(device, CancellationToken.None); // Started after the write: its answer counts.
        Assert.False(relocator.IsStale(device));
    }

    [Fact]
    public async Task AMoveWhoseSavedRecordCouldNotBeRead_IsNotReported()
    {
        var device = SavedDevice("192.168.1.20");
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        var relocator = Relocator();
        var raised = new List<WizDeviceRelocated>();
        relocator.Relocated += (_, e) => raised.Add(e);
        FileStream? held = null;
        relocator.BeforeWrite = () => held = new FileStream(store.ConfigFilePath, FileMode.Open, FileAccess.Read, FileShare.None);

        await relocator.RelocateAsync(device, CancellationToken.None);
        held!.Dispose();

        Assert.Empty(raised);
        Assert.True(relocator.IsStale(device));
    }

    [Fact]
    public async Task AReturnWhoseSavedRecordCantBeRead_IsReportedByALaterSearch()
    {
        var device = SavedDevice("192.168.1.20");
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        var relocator = Relocator();
        var raised = new List<WizDeviceRelocated>();
        relocator.Relocated += (_, e) => raised.Add(e);
        Directory.CreateDirectory(store.ConfigFilePath + ".tmp"); // Leaves the move unwritten.
        await relocator.RelocateAsync(device, CancellationToken.None);
        answering[0] = new WizDiscoveredDevice("192.168.1.20", "ESP25_SHRGB_01", Mac);

        using (new FileStream(store.ConfigFilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await relocator.RelocateAsync(device, CancellationToken.None);
        }

        Assert.Single(raised);
        await relocator.RelocateAsync(device, CancellationToken.None);

        Assert.Equal("192.168.1.45", raised[^1].UnwrittenIpAddress);
        Assert.Equal("192.168.1.20", raised[^1].NewIpAddress);
    }

    [Fact]
    public async Task ASearch_CannotClearAMarkWhileItIsBeingRead()
    {
        discoverSynchronously = true;
        var device = SavedDevice("192.168.1.20");
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        var relocator = Relocator();
        Directory.CreateDirectory(store.ConfigFilePath + ".tmp"); // Leaves the move unwritten.
        await relocator.RelocateAsync(device, CancellationToken.None);
        answering[0] = new WizDiscoveredDevice("192.168.1.20", "ESP25_SHRGB_01", Mac);

        Thread? search = null;
        relocator.BetweenMarkReads = () =>
        {
            relocator.BetweenMarkReads = null;
            search = new Thread(() => relocator.RelocateAsync(device, CancellationToken.None).GetAwaiter().GetResult());
            search.Start();
            AssertBlocked(search);
        };

        Assert.True(relocator.IsStale(device));
        Assert.True(search!.Join(TimeSpan.FromSeconds(5)));
        Assert.False(relocator.IsStale(device));
    }

    [Fact]
    public async Task AReturnFoundFromAnUnwrittenAddress_IsReported()
    {
        var device = SavedDevice("192.168.1.20");
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        var relocator = Relocator();
        var listed = new List<WizDevice> { device };
        relocator.Relocated += (_, e) =>
        {
            if (WizDeviceList.WithRelocation(listed, e) is var (index, moved))
            {
                listed[index] = moved;
            }
        };
        Directory.CreateDirectory(store.ConfigFilePath + ".tmp"); // Leaves the move unwritten.
        await relocator.RelocateAsync(device, CancellationToken.None);

        // The same event still has the unwritten address, and finds the device back at its saved one.
        answering[0] = new WizDiscoveredDevice("192.168.1.20", "ESP25_SHRGB_01", Mac);
        await relocator.RelocateAsync(device with { IpAddress = "192.168.1.45" }, CancellationToken.None);

        Assert.Equal("192.168.1.20", Assert.Single(listed).IpAddress);
    }

    [Fact]
    public async Task AMove_IsNotSavedWhileAnEarlierOneIsBeingReported()
    {
        discoverSynchronously = true;
        var device = SavedDevice("192.168.1.20");
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        var relocator = Relocator();
        var reported = new List<string>();
        Thread? second = null;
        relocator.Relocated += (_, e) =>
        {
            reported.Add(e.NewIpAddress);
            if (second is not null)
            {
                return;
            }

            answering[0] = new WizDiscoveredDevice("192.168.1.46", "ESP25_SHRGB_01", Mac);
            var moved = device with { IpAddress = "192.168.1.45" };
            second = new Thread(() => relocator.RelocateAsync(moved, CancellationToken.None).GetAwaiter().GetResult());
            second.Start();

            AssertBlocked(second);
            Assert.Equal("192.168.1.45", Assert.Single(store.Load().Devices).IpAddress);
        };

        await relocator.RelocateAsync(device, CancellationToken.None);
        Assert.True(second!.Join(TimeSpan.FromSeconds(5)));

        Assert.Equal(["192.168.1.45", "192.168.1.46"], reported);
        Assert.Equal("192.168.1.46", Assert.Single(store.Load().Devices).IpAddress);
    }

    [Fact]
    public async Task AReturnFoundWhileAMoveIsBeingReported_IsReportedAfterIt()
    {
        discoverSynchronously = true;
        const string otherMac = "a8bb50445566";
        var device = SavedDevice("192.168.1.20");
        var other = device with { Id = Guid.NewGuid(), IpAddress = "192.168.1.60", MacAddress = otherMac };
        store.Save(new ActionsConfig { Devices = [device, other] });
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        var relocator = Relocator();
        var blocker = store.ConfigFilePath + ".tmp";
        Directory.CreateDirectory(blocker); // Leaves a move unwritten.
        await relocator.RelocateAsync(device, CancellationToken.None);
        Directory.Delete(blocker);

        var reported = new List<Guid>();
        Thread? search = null;
        relocator.Relocated += (_, e) =>
        {
            reported.Add(e.DeviceId);
            if (e.DeviceId != other.Id)
            {
                return;
            }

            // The first device answers at its saved address while the other's move is being reported.
            answering[0] = new WizDiscoveredDevice("192.168.1.20", "ESP25_SHRGB_01", Mac);
            search = new Thread(() => relocator.RelocateAsync(device, CancellationToken.None).GetAwaiter().GetResult());
            search.Start();
            AssertBlocked(search);
        };
        answering[0] = new WizDiscoveredDevice("192.168.1.61", "ESP25_SHRGB_01", otherMac);
        await relocator.RelocateAsync(other, CancellationToken.None);
        Assert.True(search!.Join(TimeSpan.FromSeconds(5)));

        Assert.Equal([other.Id, device.Id], reported);
    }

    [Fact]
    public async Task AnAction_DoesNotSendToAnAddressAQueuedMoveHasLeft()
    {
        const string otherMac = "a8bb50445566";
        // It would answer, so a command sent to it would succeed.
        using var left = new FakeWizDevice((_, _) => """{"result":{"success":true}}""");
        var device = SavedDevice("192.168.1.20");
        var other = device with { Id = Guid.NewGuid(), IpAddress = left.IpAddress, MacAddress = otherMac };
        store.Save(new ActionsConfig { Devices = [device, other] });
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        answering.Add(new WizDiscoveredDevice("192.168.1.61", "ESP25_SHRGB_01", otherMac));
        var relocator = Relocator();
        var context = new WizActionContext(left.CreateClient(), store.Load().Devices, relocator);
        Thread? waiting = null;
        relocator.BeforeWrite = () =>
        {
            relocator.BeforeWrite = null;
            waiting = new Thread(() => relocator.RelocateAsync(other, CancellationToken.None).GetAwaiter().GetResult());
            waiting.Start();
            Assert.True(SpinWait.SpinUntil(() => relocator.IsStale(other), TimeSpan.FromSeconds(5)));
            Assert.True(waiting.IsAlive);

            // The action searches first; its search misses, so nothing goes to the address that was left.
            answering.Clear();
            var searches = discoveries;
            var turnOn = new WizTurnOnAction { DeviceId = other.Id };
            Assert.False(turnOn.ExecuteAsync(context, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(searches + 1, discoveries);
            Assert.Empty(left.Requests);
        };

        await relocator.RelocateAsync(device, CancellationToken.None);

        Assert.True(waiting!.Join(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ASecondSaveOfTheSameAddress_DoesNotStartUntilTheFirstHasFinished()
    {
        discoverSynchronously = true;
        var device = SavedDevice("192.168.1.20");
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        var relocator = Relocator();
        var writes = 0;
        Thread? second = null;
        relocator.BeforeWrite = () =>
        {
            if (Interlocked.Increment(ref writes) > 1)
            {
                return;
            }

            // Were both marked as pending at once, the first to finish would release the other's mark.
            second = new Thread(() => relocator.RelocateAsync(device, CancellationToken.None).GetAwaiter().GetResult());
            second.Start();
            AssertBlocked(second);
            Assert.Equal(1, Volatile.Read(ref writes));
        };

        await relocator.RelocateAsync(device, CancellationToken.None);
        Assert.True(second!.Join(TimeSpan.FromSeconds(5)));

        Assert.Equal(2, writes);
        Assert.True(relocator.IsStale(device));
    }

    [Fact]
    public async Task AReturnBeingReported_DoesNotUndoANewerUnwrittenMove()
    {
        discoverSynchronously = true;
        var device = SavedDevice("192.168.1.20");
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        var relocator = Relocator();
        var listed = new List<WizDevice> { device };
        relocator.Relocated += (_, e) =>
        {
            if (WizDeviceList.WithRelocation(listed, e) is var (index, moved))
            {
                listed[index] = moved;
            }
        };
        Directory.CreateDirectory(store.ConfigFilePath + ".tmp"); // Makes every write fail.
        await relocator.RelocateAsync(device, CancellationToken.None);

        Thread? newer = null;
        relocator.BeforeReturnTaken = () =>
        {
            answering[0] = new WizDiscoveredDevice("192.168.1.46", "ESP25_SHRGB_01", Mac);
            newer = new Thread(() => relocator.RelocateAsync(device, CancellationToken.None).GetAwaiter().GetResult());
            newer.Start();
            AssertBlocked(newer);
        };
        answering[0] = new WizDiscoveredDevice("192.168.1.20", "ESP25_SHRGB_01", Mac);
        await relocator.RelocateAsync(device, CancellationToken.None);
        Assert.True(newer!.Join(TimeSpan.FromSeconds(5)));

        Assert.Equal("192.168.1.46", Assert.Single(listed).IpAddress);
    }

    [Fact]
    public async Task AQueuedMove_KeepsItsAddressStaleAfterAnEarlierSaveOfItFinishes()
    {
        var device = SavedDevice("192.168.1.20");
        var found = "192.168.1.45";
        // Answers without yielding, so a thread running a search can only block on the relocator's lock.
        async IAsyncEnumerable<WizDiscoveredDevice> Immediately(TimeSpan window, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield return new WizDiscoveredDevice(found, "ESP25_SHRGB_01", Mac);
        }

        var relocator = new WizDeviceRelocator(Immediately, store);
        Thread? queued = null;
        relocator.BeforeWrite = () =>
        {
            relocator.BeforeWrite = null;
            found = "192.168.1.46";
            queued = new Thread(() => relocator.RelocateAsync(device, CancellationToken.None).GetAwaiter().GetResult());
            queued.Start();
            Assert.True(SpinWait.SpinUntil(() => queued.ThreadState.HasFlag(ThreadState.WaitSleepJoin), TimeSpan.FromSeconds(5)));
        };
        var searched = false;
        relocator.Relocated += (_, _) =>
        {
            if (searched)
            {
                return;
            }

            // The first save has finished; a search started now finds the device there and clears its mark.
            searched = true;
            found = "192.168.1.20";
            relocator.RelocateAsync(device, CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(relocator.IsStale(device));
        };

        await relocator.RelocateAsync(device, CancellationToken.None);

        Assert.True(queued!.Join(TimeSpan.FromSeconds(5)));
        Assert.True(relocator.IsStale(device));
    }

    [Fact]
    public async Task AnActionThatFindsAnAddressAnotherEventSawTheDeviceLeave_DoesNotSendThere()
    {
        using var left = new FakeWizDevice((_, _) => null);
        var device = StaleDevice("192.168.1.20", "192.168.1.30");
        var atFound = device with { IpAddress = left.IpAddress };
        WizDeviceRelocator? relocator = null;
        var searches = 0;
        async IAsyncEnumerable<WizDiscoveredDevice> Moving(TimeSpan window, [EnumeratorCancellation] CancellationToken ct)
        {
            var search = ++searches;
            if (search == 2)
            {
                // While this action listens, another event sees the device leave the address it's about to report.
                await relocator!.RelocateAsync(atFound, ct);
            }

            var ip = search switch { 1 => "192.168.1.30", 2 => left.IpAddress, _ => "192.168.1.31" };
            yield return new WizDiscoveredDevice(ip, "ESP25_SHRGB_01", Mac);
        }

        relocator = new WizDeviceRelocator(Moving, store);
        await relocator.RelocateAsync(device, CancellationToken.None);
        store.Save(new ActionsConfig { Devices = [device] });
        var context = new WizActionContext(left.CreateClient(), store.Load().Devices, relocator);

        Assert.False(await new WizTurnOnAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));
        Assert.Empty(left.Requests);
    }

    [Fact]
    public async Task ADeviceFoundWhereItOnceLeft_IsNoLongerStaleThere()
    {
        var device = SavedDevice("192.168.1.20");
        var atOld = device with { IpAddress = "192.168.1.45" };
        answering.Add(new WizDiscoveredDevice("192.168.1.20", "ESP25_SHRGB_01", Mac));
        var relocator = Relocator();
        await relocator.RelocateAsync(atOld, CancellationToken.None); // Marks .45 as left.
        Assert.True(relocator.IsStale(atOld));

        answering[0] = new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac);
        await relocator.RelocateAsync(device, CancellationToken.None);

        Assert.False(relocator.IsStale(atOld));
    }

    [Theory]
    [InlineData("192.168.1.46")]
    [InlineData("192.168.1.20")]
    public async Task AWindowHoldingAnAddressThatCouldntBeWritten_FollowsTheNextSearch(string then)
    {
        var device = SavedDevice("192.168.1.20");
        List<WizDevice> window = [device];
        var relocator = Relocator();
        relocator.Relocated += (_, e) =>
        {
            if (WizDeviceList.WithRelocation(window, e) is var (index, moved))
            {
                window[index] = moved;
            }
        };
        var blocker = store.ConfigFilePath + ".tmp";
        Directory.CreateDirectory(blocker); // Makes the save fail.
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        await relocator.RelocateAsync(device, CancellationToken.None);
        Assert.Equal("192.168.1.45", window[0].IpAddress);

        Directory.Delete(blocker);
        answering[0] = new WizDiscoveredDevice(then, "ESP25_SHRGB_01", Mac);
        await relocator.RelocateAsync(device, CancellationToken.None);

        Assert.Equal(then, window[0].IpAddress);
    }

    [Fact]
    public async Task ARetry_DoesNotSendToAnAddressAnotherEventSawTheDeviceLeave()
    {
        using var saved = new FakeWizDevice((_, _) => null);
        using var left = new FakeWizDevice((_, _) => null, IPAddress.Parse("127.0.0.2"), saved.Port);
        var device = SavedDevice(saved.IpAddress);
        var atFound = device with { IpAddress = left.IpAddress };
        WizDeviceRelocator? relocator = null;
        var searches = 0;
        async IAsyncEnumerable<WizDiscoveredDevice> Moving(TimeSpan window, [EnumeratorCancellation] CancellationToken ct)
        {
            var retry = ++searches == 1;
            if (retry)
            {
                await relocator!.RelocateAsync(atFound, ct);
            }

            yield return new WizDiscoveredDevice(retry ? left.IpAddress : "192.168.1.31", "ESP25_SHRGB_01", Mac);
        }

        relocator = new WizDeviceRelocator(Moving, store);
        var context = new WizActionContext(saved.CreateClient(), store.Load().Devices, relocator);

        Assert.False(await new WizTurnOnAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));
        Assert.Equal(2, searches);
        Assert.Empty(left.Requests);
    }

    [Fact]
    public async Task ASearchFromARefusedAddress_IsNotReportedAsAReturn()
    {
        var device = SavedDevice("192.168.1.20");
        var relocator = Relocator();
        var reported = new List<WizDeviceRelocated>();
        relocator.Relocated += (_, e) => reported.Add(e);
        var blocker = store.ConfigFilePath + ".tmp";
        Directory.CreateDirectory(blocker); // Makes the save fail.
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        await relocator.RelocateAsync(device, CancellationToken.None);
        Directory.Delete(blocker);

        answering[0] = new WizDiscoveredDevice("192.168.1.46", "ESP25_SHRGB_01", Mac);
        await relocator.RelocateAsync(device with { IpAddress = "192.168.1.46" }, CancellationToken.None);

        Assert.Single(reported);
    }

    [Fact]
    public async Task AStaleAddress_StaysMarkedAfterTheNewOneIsSaved()
    {
        var device = StaleDevice("192.168.1.20", "192.168.1.45");
        var relocator = Relocator();
        await relocator.RelocateAsync(device, CancellationToken.None);
        Assert.True(relocator.IsStale(device));
        Assert.False(relocator.IsStale(device with { IpAddress = "192.168.1.60" }));

        store.Save(new ActionsConfig { Devices = [device] });
        await relocator.RelocateAsync(device, CancellationToken.None);

        Assert.True(relocator.IsStale(device));
        Assert.Equal("192.168.1.45", Assert.Single(store.Load().Devices).IpAddress);
    }

    // Saves a device plus another entry already listing the address it is about to be found at.
    private WizDevice StaleDevice(string savedIp, string foundIp)
    {
        var device = SavedDevice(savedIp);
        store.Save(new ActionsConfig { Devices = [device, device with { Id = Guid.NewGuid(), IpAddress = foundIp, MacAddress = null }] });
        answering.Add(new WizDiscoveredDevice(foundIp, "ESP25_SHRGB_01", Mac));
        return device;
    }

    [Fact]
    public async Task AMove_IsReportedWithTheOldAndNewAddress()
    {
        var device = SavedDevice("192.168.1.20");
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        var relocator = Relocator();
        var reported = new List<WizDeviceRelocated>();
        relocator.Relocated += (_, e) => reported.Add(e);

        await relocator.RelocateAsync(device, CancellationToken.None);

        Assert.Equal([new WizDeviceRelocated(device.Id, "192.168.1.20", "192.168.1.45")], reported);
    }

    [Fact]
    public async Task NoMove_IsNotReported()
    {
        var device = SavedDevice("192.168.1.20");
        answering.Add(new WizDiscoveredDevice("192.168.1.20", "ESP25_SHRGB_01", Mac));
        var relocator = Relocator();
        var reported = 0;
        relocator.Relocated += (_, _) => reported++;

        await relocator.RelocateAsync(device, CancellationToken.None);

        Assert.Equal(0, reported);
    }

    [Fact]
    public async Task ADeviceWithoutAMac_IsNotLookedFor()
    {
        var device = SavedDevice("192.168.1.20", mac: null);
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));

        Assert.Null(await Relocator().RelocateAsync(device, CancellationToken.None));
    }

    [Fact]
    public async Task ADeviceThatDoesntAnswer_OrAnswersFromTheSameAddress_IsNotMoved()
    {
        var device = SavedDevice("192.168.1.20");
        Assert.Null(await Relocator().RelocateAsync(device, CancellationToken.None));

        answering.Add(new WizDiscoveredDevice("192.168.1.20", "ESP25_SHRGB_01", Mac));
        Assert.Null(await Relocator().RelocateAsync(device, CancellationToken.None));
        Assert.Equal("192.168.1.20", Assert.Single(store.Load().Devices).IpAddress);
    }

    [Fact]
    public async Task ADeviceRemovedFromTheConfig_IsStillReturnedButNotSaved()
    {
        var device = new WizDevice(Guid.NewGuid(), "Gone", "192.168.1.20", WizDeviceType.Light, true, true, true, Mac);
        store.Save(new ActionsConfig());
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));
        var relocator = Relocator();
        var reported = 0;
        relocator.Relocated += (_, _) => reported++;

        Assert.Equal("192.168.1.45", (await relocator.RelocateAsync(device, CancellationToken.None))?.IpAddress);
        Assert.Empty(store.Load().Devices);
        Assert.Equal(0, reported);
    }

    [Fact]
    public async Task AConfigThatCantBeSaved_StillReturnsTheMovedDevice()
    {
        var device = SavedDevice("192.168.1.20");
        Directory.CreateDirectory(store.ConfigFilePath + ".tmp"); // Makes the save fail.
        answering.Add(new WizDiscoveredDevice("192.168.1.45", "ESP25_SHRGB_01", Mac));

        var relocator = Relocator();

        Assert.Equal("192.168.1.45", (await relocator.RelocateAsync(device, CancellationToken.None))?.IpAddress);
        Assert.Equal("192.168.1.20", Assert.Single(store.Load().Devices).IpAddress);
        Assert.True(relocator.IsStale(device));
    }

    [Fact]
    public async Task AnActionToADeviceThatMoved_IsSentToItsNewAddress()
    {
        using var fake = new FakeWizDevice((_, _) => """{"result":{"success":true}}""");
        // Saved at an address nothing answers on; discovery finds it on the fake's.
        var device = SavedDevice("127.0.0.9");
        answering.Add(new WizDiscoveredDevice(fake.IpAddress, "ESP25_SHRGB_01", Mac));
        var context = new WizActionContext(fake.CreateClient(), [device], Relocator());

        Assert.True(await new WizTurnOnAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));

        Assert.NotEmpty(fake.Requests);
        Assert.Equal(fake.IpAddress, Assert.Single(store.Load().Devices).IpAddress);
    }

    [Fact]
    public async Task ALaterActionInTheSameDispatch_GoesStraightToTheNewAddress()
    {
        using var fake = new FakeWizDevice((_, _) => """{"result":{"success":true}}""");
        var device = SavedDevice("127.0.0.9");
        answering.Add(new WizDiscoveredDevice(fake.IpAddress, "ESP25_SHRGB_01", Mac));
        var context = new WizActionContext(fake.CreateClient(), [device], Relocator());

        Assert.True(await new WizTurnOnAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));
        Assert.True(await new WizTurnOffAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));

        Assert.Equal(1, discoveries);
        Assert.Equal(fake.IpAddress, context.ResolveDevice(device.Id)?.IpAddress);
    }

    [Fact]
    public async Task AnActionToADeviceThatCantBeFound_Fails()
    {
        var device = SavedDevice("127.0.0.9");
        using var fake = new FakeWizDevice((_, _) => null);
        var context = new WizActionContext(fake.CreateClient(), [device], Relocator());

        Assert.False(await new WizTurnOnAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));
    }

    [Fact]
    public async Task AContextWithoutARelocator_DoesNotLook()
    {
        var device = new WizDevice(Guid.NewGuid(), "Desk", "127.0.0.9", WizDeviceType.Light, true, true, true, Mac);
        using var fake = new FakeWizDevice((_, _) => null);

        Assert.Null(await new WizActionContext(fake.CreateClient(), [device]).RelocateAsync(device, CancellationToken.None));
    }

    // A device whose listed address is known to be out of date, and which no search finds any more.
    private async Task<(WizActionContext Context, WizClient Client, WizDevice Device)> LostDevice()
    {
        var device = SavedDevice("127.0.0.3");
        answering.Add(new WizDiscoveredDevice("127.0.0.2", "ESP25_SHRGB_01", Mac));
        var relocator = Relocator();
        await relocator.RelocateAsync(device, CancellationToken.None);
        store.Save(new ActionsConfig { Devices = [device] });
        answering.Clear();
        Assert.True(relocator.IsStale(device));
        var client = new WizClient();
        return (new WizActionContext(client, [device], relocator), client, device);
    }

    [Fact]
    public async Task ASaveThatCannotFindItsDevice_DropsTheOlderState()
    {
        var (context, client, device) = await LostDevice();
        var ticket = client.SavedStates.Begin(device, "");
        client.SavedStates.Save(device, "", ticket, new WizPilotStatus(true, null, null, null, null, null));

        Assert.False(await new WizSaveStateAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));

        Assert.Null(client.SavedStates.Find(device, ""));
    }

    [Fact]
    public async Task ARestoreWithNothingSaved_SaysSoEvenWhenItsDeviceIsLost()
    {
        var (context, _, device) = await LostDevice();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new WizRestoreStateAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));

        Assert.StartsWith("No saved state for Desk.", ex.Message);
    }

    [Fact]
    public async Task ARestoreRetriedAtANewAddress_SendsTheStateItStartedWith()
    {
        using var old = new FakeWizDevice((_, _) => null);
        using var moved = new FakeWizDevice((_, _) => """{"result":{"success":true}}""", IPAddress.Parse("127.0.0.2"), old.Port);
        var device = SavedDevice(old.IpAddress);
        answering.Add(new WizDiscoveredDevice(moved.IpAddress, "ESP25_SHRGB_01", Mac));
        var client = old.CreateClient();
        void Keep(bool on) => client.SavedStates.Save(
            device, "", client.SavedStates.Begin(device, ""), new WizPilotStatus(on, null, null, null, null, null));
        Keep(false);
        // Another event saves over the slot while the first send goes unanswered.
        old.Reply = (_, _) =>
        {
            Keep(true);
            return null;
        };
        var context = new WizActionContext(client, [device], Relocator());

        Assert.True(await new WizRestoreStateAction { DeviceId = device.Id }.ExecuteAsync(context, CancellationToken.None));

        Assert.Contains("\"state\":false", moved.Requests.Single());
    }

    [Fact]
    public async Task AFlashRetriedAtANewAddress_RestoresTheStateItFirstRead()
    {
        using var old = new FakeWizDevice((request, _) => request.Contains("getPilot")
            ? """{"result":{"state":true,"temp":2700}}"""
            : null);
        using var moved = new FakeWizDevice((_, _) => """{"result":{"success":true}}""", IPAddress.Parse("127.0.0.2"), old.Port);
        var device = SavedDevice(old.IpAddress);
        answering.Add(new WizDiscoveredDevice(moved.IpAddress, "ESP25_SHRGB_01", Mac));
        var context = new WizActionContext(old.CreateClient(), [device], Relocator());
        var flash = new WizFlashAction { DeviceId = device.Id, Rate = 3, DurationSeconds = 0.3 };

        Assert.True(await flash.ExecuteAsync(context, CancellationToken.None));

        await moved.DrainAsync();
        Assert.DoesNotContain(moved.Requests, r => r.Contains("getPilot"));
        Assert.Contains("\"temp\":2700", moved.Requests.Last());
    }

    [Fact]
    public async Task AFlashRetriedAfterAReadWithNoState_DoesNotReadTheFlashAsThePreviousState()
    {
        using var old = new FakeWizDevice((request, _) => request.Contains("getPilot")
            ? """{"result":{"dimming":10}}"""
            : null);
        using var moved = new FakeWizDevice(
            (request, _) => request.Contains("getPilot")
                ? """{"result":{"state":true,"r":255,"g":0,"b":0}}"""
                : """{"result":{"success":true}}""",
            IPAddress.Parse("127.0.0.2"),
            old.Port);
        var device = SavedDevice(old.IpAddress);
        answering.Add(new WizDiscoveredDevice(moved.IpAddress, "ESP25_SHRGB_01", Mac));
        var context = new WizActionContext(old.CreateClient(), [device], Relocator());
        var flash = new WizFlashAction { DeviceId = device.Id, Rate = 3, DurationSeconds = 0.3 };

        Assert.True(await flash.ExecuteAsync(context, CancellationToken.None));

        await moved.DrainAsync();
        Assert.DoesNotContain(moved.Requests, r => r.Contains("getPilot"));
        Assert.Contains("\"state\":false", moved.Requests.Last());
    }
}
