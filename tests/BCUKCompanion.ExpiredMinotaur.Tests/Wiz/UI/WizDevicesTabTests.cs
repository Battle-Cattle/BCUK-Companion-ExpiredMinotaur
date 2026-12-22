using System.Collections.ObjectModel;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.ExpiredMinotaur.Wiz;
using BCUKCompanion.ExpiredMinotaur.Wiz.Actions;
using BCUKCompanion.ExpiredMinotaur.Wiz.UI;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Wiz.UI;

public sealed class WizDevicesTabTests
{
    private static readonly WizDevice Desk = new(Guid.NewGuid(), "Desk", "192.168.1.20", WizDeviceType.Light, true, true, true);
    private static readonly WizDevice Fan = new(Guid.NewGuid(), "Fan", "192.168.1.22", WizDeviceType.Plug, false, false, false);

    /// <summary>A tab over Desk and Fan, with mapped actions on both, recording what it tells its host.</summary>
    private sealed class Rig
    {
        public Rig(WizClient? client = null)
        {
            Tab = new WizDevicesTab(
                Devices,
                client ?? new WizClient(),
                new WizDevicesTabHost(
                    Statuses.Add,
                    predicate =>
                    {
                        var removed = Actions.RemoveAll(a => predicate(a));
                        return removed;
                    },
                    () => Refreshes++,
                    predicate => Actions.Count(a => predicate(a))));
            Tab.ConfirmRemoval = question =>
            {
                Questions.Add(question);
                return AgreeToRemoval;
            };
        }

        /// <summary>The answer to every removal prompt.</summary>
        public bool AgreeToRemoval { get; set; } = true;

        /// <summary>The removal prompts shown, in order.</summary>
        public List<string> Questions { get; } = [];

        public ObservableCollection<WizDevice> Devices { get; } = [Desk, Fan];

        public List<IEventAction> Actions { get; } =
        [
            new WizSetColorAction { DeviceId = Desk.Id, R = 1 },
            new WizTurnOnAction { DeviceId = Desk.Id },
            new WizTurnOnAction { DeviceId = Fan.Id },
            new DelayAction(),
        ];

        public List<string> Statuses { get; } = [];

        public int Refreshes { get; private set; }

        public WizDevicesTab Tab { get; }

        public ListBox List => WpfTest.All<ListBox>(Tab).Single();

        /// <summary>Answers the next dialog by running <paramref name="drive"/> on it.</summary>
        public void OnDialog(Action<Window> drive) => Tab.ShowDialogWindow = window => WpfTest.ShowDialog(window, drive);

        public void Click(string button) => WpfTest.Click(Tab, button);
    }

    private static void Fill(Window dialog, string name, string ip, bool supportsColor = true)
    {
        var boxes = WpfTest.All<TextBox>(dialog).ToList();
        boxes[0].Text = name;
        boxes[1].Text = ip;
        WpfTest.All<CheckBox>(dialog).First().IsChecked = supportsColor;
        WpfTest.Click(dialog, "OK");
    }

    [SkippableFact]
    public void Add_AddsTheEnteredDevice()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var rig = new Rig();
            rig.OnDialog(dialog => Fill(dialog, "Hall", "192.168.1.30"));

            rig.Click("Add");

            Assert.Equal("Hall", rig.Devices[^1].Name);
            Assert.Equal(3, rig.List.Items.Count);
        });
    }

    [SkippableFact]
    public void Add_RejectsADuplicateAddress()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var rig = new Rig();
            rig.OnDialog(dialog => Fill(dialog, "Copy", Desk.IpAddress));

            rig.Click("Add");

            Assert.Equal(2, rig.Devices.Count);
            Assert.Equal([WizDeviceList.DuplicateIpMessage], rig.Statuses);
        });
    }

    [SkippableFact]
    public void Add_Cancelled_ChangesNothing()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var rig = new Rig();
            rig.OnDialog(_ => { });

            rig.Click("Add");

            Assert.Equal(2, rig.Devices.Count);
            Assert.Empty(rig.Statuses);
        });
    }

    [SkippableFact]
    public void EditAndRemove_AskForASelection()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var rig = new Rig();

            rig.Click("Edit");
            rig.Click("Remove");

            Assert.Equal(["Select a device to edit.", "Select a device to remove."], rig.Statuses);
        });
    }

    [SkippableFact]
    public void Edit_ReplacesTheDevice_AndDropsActionsItNoLongerSupports()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var rig = new Rig();
            rig.List.SelectedItem = Desk;
            rig.OnDialog(dialog => Fill(dialog, "Desk lamp", Desk.IpAddress, supportsColor: false));

            rig.Click("Edit");

            Assert.Equal("Desk lamp", rig.Devices[0].Name);
            Assert.Equal(Desk.Id, rig.Devices[0].Id);
            Assert.DoesNotContain(rig.Actions, a => a is WizSetColorAction);
            Assert.Equal(3, rig.Actions.Count);
            Assert.Equal(1, rig.Refreshes);
            Assert.Equal([WizDeviceList.UpdatedMessage(1)], rig.Statuses);
            Assert.Equal([WizDeviceList.ConfirmEditMessage("Desk lamp", 1)], rig.Questions);
        });
    }

    [SkippableFact]
    public void Edit_DecliningTheRemovalOfActions_ChangesNothing()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var rig = new Rig { AgreeToRemoval = false };
            rig.List.SelectedItem = Desk;
            rig.OnDialog(dialog => Fill(dialog, "Desk lamp", Desk.IpAddress, supportsColor: false));

            rig.Click("Edit");

            Assert.Equal(Desk, rig.Devices[0]);
            Assert.Equal(4, rig.Actions.Count);
            Assert.Empty(rig.Statuses);
            Assert.Single(rig.Questions);
        });
    }

    [SkippableFact]
    public void Edit_RemovingNoActions_DoesNotAsk()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var rig = new Rig();
            rig.List.SelectedItem = Desk;
            rig.OnDialog(dialog => Fill(dialog, "Desk lamp", Desk.IpAddress));

            rig.Click("Edit");

            Assert.Equal("Desk lamp", rig.Devices[0].Name);
            Assert.Empty(rig.Questions);
        });
    }

    [SkippableFact]
    public void Edit_RejectsAnotherDevicesAddress()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var rig = new Rig();
            rig.List.SelectedItem = Desk;
            rig.OnDialog(dialog => Fill(dialog, "Desk", Fan.IpAddress));

            rig.Click("Edit");

            Assert.Equal(Desk, rig.Devices[0]);
            Assert.Equal([WizDeviceList.DuplicateIpMessage], rig.Statuses);
        });
    }

    [SkippableFact]
    public void Edit_Cancelled_ChangesNothing()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var rig = new Rig();
            rig.List.SelectedItem = Desk;
            rig.OnDialog(_ => { });

            rig.Click("Edit");

            Assert.Equal(Desk, rig.Devices[0]);
            Assert.Empty(rig.Statuses);
        });
    }

    [SkippableFact]
    public void Remove_RemovesTheDeviceAndItsActions()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var rig = new Rig();
            rig.List.SelectedItem = Fan;

            rig.Click("Remove");

            Assert.Equal([Desk], rig.Devices);
            Assert.Equal(3, rig.Actions.Count);
            Assert.Equal(2, rig.Actions.Count(a => a is WizDeviceActionBase d && d.DeviceId == Desk.Id));
            Assert.DoesNotContain(rig.Actions, a => a is WizDeviceActionBase d && d.DeviceId == Fan.Id);
            Assert.Equal([WizDeviceList.RemovedMessage(1)], rig.Statuses);
            Assert.Equal([WizDeviceList.ConfirmRemoveMessage("Fan", 1)], rig.Questions);
        });
    }

    [SkippableFact]
    public void Remove_Declined_KeepsTheDeviceAndItsActions()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var rig = new Rig { AgreeToRemoval = false };
            rig.List.SelectedItem = Desk;

            rig.Click("Remove");

            Assert.Equal([Desk, Fan], rig.Devices);
            Assert.Equal(4, rig.Actions.Count);
            Assert.Empty(rig.Statuses);
            Assert.Equal([WizDeviceList.ConfirmRemoveMessage("Desk", 2)], rig.Questions);
        });
    }

    [SkippableFact]
    public void Remove_OfADeviceThatMovedWhileConfirming_StillRemovesIt()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var rig = new Rig();
            rig.List.SelectedItem = Desk;
            rig.Tab.ConfirmRemoval = _ =>
            {
                rig.Devices[0] = Desk with { IpAddress = "192.168.1.45" };
                return true;
            };

            rig.Click("Remove");

            Assert.Equal([Fan], rig.Devices);
        });
    }

    [SkippableFact]
    public void Discover_AddsThePickedDevices()
    {
        WindowsOnly.Skip();
        using var fake = new FakeWizDevice((_, _) => """{"result":{"moduleName":"ESP25_SHRGB_01"}}""");
        WpfTest.Run(() =>
        {
            var rig = new Rig(fake.CreateClient());
            rig.Tab.ShowDialogWindow = window => WpfTest.ShowDialog(window, async dialog =>
            {
                var list = WpfTest.All<ListBox>(dialog).Single();
                await WpfTest.WaitUntil(() => list.Items.Count > 0);
                list.SelectAll();
                WpfTest.Click(dialog, "Add Selected");
            });

            rig.Click("Discover...");

            Assert.Equal(3, rig.Devices.Count);
            Assert.Equal(IPAddress.Loopback.ToString(), rig.Devices[^1].IpAddress);
        });
    }

    [SkippableFact]
    public void Discover_FillsInTheMacOfAKnownDeviceThatAnswered()
    {
        WindowsOnly.Skip();
        using var fake = new FakeWizDevice((_, _) => """{"result":{"moduleName":"ESP25_SHRGB_01","mac":"a8bb50112233"}}""");
        WpfTest.Run(() =>
        {
            var rig = new Rig(fake.CreateClient());
            var known = new WizDevice(Guid.NewGuid(), "Lamp", IPAddress.Loopback.ToString(), WizDeviceType.Light, true, true, true);
            rig.Devices.Add(known);
            IReadOnlyList<WizMacCandidate>? asked = null;
            rig.Tab.ConfirmMacBindings = candidates =>
            {
                asked = candidates;
                return true;
            };
            rig.Tab.ShowDialogWindow = window => WpfTest.ShowDialog(window, async dialog =>
            {
                await WpfTest.WaitUntil(() => WpfTest.Texts(dialog).Any(t => t.StartsWith("No new devices found.")));
                WpfTest.Click(dialog, "Close");
            });

            rig.Click("Discover...");

            Assert.Equal(known with { MacAddress = "a8bb50112233" }, rig.Devices[^1]);
            Assert.Equal(known with { MacAddress = "a8bb50112233" }, Assert.Single(asked!).Device);
            Assert.Equal(3, rig.Devices.Count);
        });
    }

    [SkippableFact]
    public void Discover_MacOfAKnownDevice_IsNotStoredWhenTheUserDeclines()
    {
        WindowsOnly.Skip();
        using var fake = new FakeWizDevice((_, _) => """{"result":{"moduleName":"ESP25_SHRGB_01","mac":"a8bb50112233"}}""");
        WpfTest.Run(() =>
        {
            var rig = new Rig(fake.CreateClient());
            var known = new WizDevice(Guid.NewGuid(), "Lamp", IPAddress.Loopback.ToString(), WizDeviceType.Light, true, true, true);
            rig.Devices.Add(known);
            rig.Tab.ConfirmMacBindings = _ => false;
            rig.Tab.ShowDialogWindow = window => WpfTest.ShowDialog(window, async dialog =>
            {
                await WpfTest.WaitUntil(() => WpfTest.Texts(dialog).Any(t => t.StartsWith("No new devices found.")));
                WpfTest.Click(dialog, "Close");
            });

            rig.Click("Discover...");

            Assert.Equal(known, rig.Devices[^1]);
        });
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Discover_AsksAboutADifferentKindOfDevice(bool accept)
    {
        WindowsOnly.Skip();
        using var fake = new FakeWizDevice((_, _) => """{"result":{"moduleName":"ESP10_SOCKET_06","mac":"a8bb50112233"}}""");
        WpfTest.Run(() =>
        {
            var rig = new Rig(fake.CreateClient());
            var known = new WizDevice(Guid.NewGuid(), "Lamp", IPAddress.Loopback.ToString(), WizDeviceType.Light, true, true, true);
            rig.Devices.Add(known);
            var mismatches = new List<bool>();
            rig.Tab.ConfirmMacBindings = candidates =>
            {
                mismatches.AddRange(candidates.Select(c => c.IsTypeMismatch));
                return accept;
            };
            rig.Tab.ShowDialogWindow = window => WpfTest.ShowDialog(window, async dialog =>
            {
                await WpfTest.WaitUntil(() => WpfTest.Texts(dialog).Any(t => t.StartsWith("No new devices found.")));
                WpfTest.Click(dialog, "Close");
            });

            rig.Click("Discover...");

            Assert.Equal([true], mismatches);
            Assert.Equal(accept ? "a8bb50112233" : null, rig.Devices[^1].MacAddress);
        });
    }

    [SkippableFact]
    public void Discover_AddsAPickWithoutAMacAnotherDeviceHolds()
    {
        WindowsOnly.Skip();
        using var fake = new FakeWizDevice((_, _) => """{"result":{"moduleName":"ESP25_SHRGB_01","mac":"a8bb50112233"}}""");
        WpfTest.Run(() =>
        {
            var rig = new Rig(fake.CreateClient());
            rig.Devices[0] = Desk with { MacAddress = "a8bb50112233" };
            rig.Tab.ShowDialogWindow = window => WpfTest.ShowDialog(window, async dialog =>
            {
                var list = WpfTest.All<ListBox>(dialog).Single();
                await WpfTest.WaitUntil(() => list.Items.Count > 0);
                list.SelectAll();
                WpfTest.Click(dialog, "Add Selected");
            });

            rig.Click("Discover...");

            Assert.Equal(3, rig.Devices.Count);
            Assert.Null(rig.Devices[^1].MacAddress);
            Assert.Equal([WizDeviceList.MacInUseMessage], rig.Statuses);
        });
    }

    [SkippableFact]
    public void Discover_Closed_AddsNothing()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var rig = new Rig(new WizClient(1, IPAddress.Loopback));
            rig.OnDialog(dialog => WpfTest.Click(dialog, "Close"));

            rig.Click("Discover...");

            Assert.Equal(2, rig.Devices.Count);
        });
    }

    [SkippableFact]
    public void Edit_WhileTheDeviceMoves_KeepsItsNewAddress()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var rig = new Rig();
            rig.List.SelectedItem = Desk;
            rig.OnDialog(dialog =>
            {
                // The device is found at a new address while the dialog is open.
                rig.Devices[0] = Desk with { IpAddress = "192.168.1.45" };
                Fill(dialog, "Desk lamp", Desk.IpAddress);
            });

            rig.Click("Edit");

            Assert.Equal("Desk lamp", rig.Devices[0].Name);
            Assert.Equal("192.168.1.45", rig.Devices[0].IpAddress);
            Assert.Equal(2, rig.Devices.Count);
        });
    }

    [SkippableFact]
    public void Edit_OfADeviceRemovedMeanwhile_SaysSoAndChangesNothing()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var rig = new Rig();
            rig.List.SelectedItem = Desk;
            rig.OnDialog(dialog =>
            {
                rig.Devices.RemoveAt(0);
                Fill(dialog, "Desk lamp", Desk.IpAddress);
            });

            rig.Click("Edit");

            Assert.Equal([Fan], rig.Devices);
            Assert.Equal([WizDeviceList.EditedDeviceGoneMessage], rig.Statuses);
        });
    }

    [SkippableFact]
    public void Discover_SkipsAPickWhoseAddressADeviceTookMeanwhile()
    {
        WindowsOnly.Skip();
        using var fake = new FakeWizDevice((_, _) => """{"result":{"moduleName":"ESP25_SHRGB_01"}}""");
        WpfTest.Run(() =>
        {
            var rig = new Rig(fake.CreateClient());
            rig.Tab.ShowDialogWindow = window => WpfTest.ShowDialog(window, async dialog =>
            {
                var list = WpfTest.All<ListBox>(dialog).Single();
                await WpfTest.WaitUntil(() => list.Items.Count > 0);

                // Desk is found at the discovered address while the dialog is open.
                rig.Devices[0] = Desk with { IpAddress = IPAddress.Loopback.ToString() };
                list.SelectAll();
                WpfTest.Click(dialog, "Add Selected");
            });

            rig.Click("Discover...");

            Assert.Equal(2, rig.Devices.Count);
            Assert.Single(rig.Devices, d => d.IpAddress == IPAddress.Loopback.ToString());
            Assert.Equal([WizDeviceList.DuplicateIpMessage], rig.Statuses);
        });
    }
}
