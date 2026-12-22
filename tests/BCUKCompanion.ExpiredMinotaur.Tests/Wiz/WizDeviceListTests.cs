using BCUKCompanion.ExpiredMinotaur.Wiz;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Wiz;

public sealed class WizDeviceListTests
{
    private static WizDevice Device(string ipAddress, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), "Lamp", ipAddress, WizDeviceType.Light, true, true, true);

    [Fact]
    public void IsDuplicateIp_Adding_AnAddressAlreadyInUse_IsDuplicate()
    {
        var devices = new[] { Device("192.168.1.20"), Device("192.168.1.21") };

        Assert.True(WizDeviceList.IsDuplicateIp(devices, "192.168.1.21"));
    }

    [Fact]
    public void IsDuplicateIp_Adding_AnUnusedAddress_IsNotDuplicate()
    {
        var devices = new[] { Device("192.168.1.20") };

        Assert.False(WizDeviceList.IsDuplicateIp(devices, "192.168.1.22"));
    }

    [Fact]
    public void IsDuplicateIp_Adding_ToAnEmptyList_IsNotDuplicate()
    {
        Assert.False(WizDeviceList.IsDuplicateIp([], "192.168.1.20"));
    }

    [Fact]
    public void IsDuplicateIp_Editing_ADeviceKeepingItsOwnAddress_IsNotDuplicate()
    {
        var id = Guid.NewGuid();
        var devices = new[] { Device("192.168.1.20", id), Device("192.168.1.21") };

        Assert.False(WizDeviceList.IsDuplicateIp(devices, "192.168.1.20", exceptId: id));
    }

    [Fact]
    public void IsDuplicateIp_Editing_ToAnotherDevicesAddress_IsDuplicate()
    {
        var id = Guid.NewGuid();
        var devices = new[] { Device("192.168.1.20", id), Device("192.168.1.21") };

        Assert.True(WizDeviceList.IsDuplicateIp(devices, "192.168.1.21", exceptId: id));
    }

    [Theory]
    [InlineData("fe80::1", "FE80::1")]
    [InlineData("fe80::1", "fe80:0:0::1")]
    [InlineData("2001:db8::1", "2001:0db8:0000:0000:0000:0000:0000:0001")]
    public void IsDuplicateIp_TwoSpellingsOfTheSameIPv6Address_AreDuplicates(string existing, string candidate)
    {
        Assert.True(WizDeviceList.IsDuplicateIp([Device(existing)], candidate));
    }

    [Fact]
    public void IsDuplicateIp_UnparsableAddresses_AreComparedAsTextIgnoringCase()
    {
        // A hand-edited config can hold an invalid address; it still mustn't be added twice.
        Assert.True(WizDeviceList.IsDuplicateIp([Device("Lamp.Local")], "lamp.local"));
        Assert.False(WizDeviceList.IsDuplicateIp([Device("lamp.local")], "desk.local"));
    }

    [Theory]
    [InlineData(0, "Updated device.")]
    [InlineData(2, "Updated device and removed 2 action(s) no longer valid for it.")]
    public void UpdatedMessage_MentionsRemovedActionsOnlyWhenThereWereAny(int removed, string expected)
    {
        Assert.Equal(expected, WizDeviceList.UpdatedMessage(removed));
    }

    [Theory]
    [InlineData(0, "Removed device.")]
    [InlineData(3, "Removed device and 3 action(s) that referenced it.")]
    public void RemovedMessage_MentionsRemovedActionsOnlyWhenThereWereAny(int removed, string expected)
    {
        Assert.Equal(expected, WizDeviceList.RemovedMessage(removed));
    }

    [Theory]
    [InlineData("a8bb50112233", "A8:BB:50:11:22:33", true)]
    [InlineData("a8-bb-50-11-22-33", "a8bb50112233", true)]
    [InlineData("a8bb50112233", "a8bb50112234", false)]
    [InlineData(null, "a8bb50112233", false)]
    [InlineData("a8bb50112233", null, false)]
    [InlineData("", "", false)]
    [InlineData("--", ":", false)]
    public void SameMac_IgnoresCaseAndSeparators(string? a, string? b, bool expected)
    {
        Assert.Equal(expected, WizDeviceList.SameMac(a, b));
    }

    [Fact]
    public void WithDiscoveredMacs_FillsInOnlyDevicesSavedWithoutOne()
    {
        WizDevice Device(string ip, string? mac) => new(Guid.NewGuid(), ip, ip, WizDeviceType.Light, true, true, true, mac);
        var devices = new[] { Device("192.168.1.20", null), Device("192.168.1.21", "keep"), Device("192.168.1.22", null) };
        var replies = new[]
        {
            new WizDiscoveredDevice("192.168.1.20", "ESP25_SHRGB_01", "a8bb50000020"),
            new WizDiscoveredDevice("192.168.1.21", "ESP25_SHRGB_01", "a8bb50000021"),
            new WizDiscoveredDevice("192.168.1.22", "ESP25_SHRGB_01"),
            new WizDiscoveredDevice("192.168.1.99", "ESP25_SHRGB_01", "a8bb50000099"),
        };

        var candidate = Assert.Single(WizDeviceList.WithDiscoveredMacs(devices, replies));

        Assert.Equal(0, candidate.Index);
        Assert.Equal(devices[0] with { MacAddress = "a8bb50000020" }, candidate.Device);
        Assert.False(candidate.IsTypeMismatch);
    }

    [Fact]
    public void WithDiscoveredMacs_APlugAnsweringForALight_IsOfferedAsAMismatch()
    {
        var reply = new WizDiscoveredDevice("192.168.1.20", "ESP10_SOCKET_06", "a8bb50000099");

        var candidate = Assert.Single(WizDeviceList.WithDiscoveredMacs([Device("192.168.1.20")], [reply]));

        Assert.True(candidate.IsTypeMismatch);
        Assert.Equal("a8bb50000099", candidate.Device.MacAddress);
    }

    [Fact]
    public void WithDiscoveredMacs_ALightWithCustomisedCapabilities_StillGetsItsMac()
    {
        var dimmingOff = Device("192.168.1.20") with { SupportsDimming = false };
        var reply = new WizDiscoveredDevice("192.168.1.20", "ESP25_SHRGB_01", "a8bb50000099");

        var candidate = Assert.Single(WizDeviceList.WithDiscoveredMacs([dimmingOff], [reply]));

        Assert.Equal("a8bb50000099", candidate.Device.MacAddress);
        Assert.False(candidate.IsTypeMismatch);
    }

    [Fact]
    public void WithConfirmedMac_SetsOnlyTheMacOfTheCurrentEntry()
    {
        var saved = Device("192.168.1.20");
        var renamed = saved with { Name = "Renamed meanwhile" };
        var candidate = saved with { MacAddress = "a8bb50000099" };

        var (index, device) = WizDeviceList.WithConfirmedMac([Device("192.168.1.30"), renamed], candidate)!.Value;

        Assert.Equal(1, index);
        Assert.Equal(renamed with { MacAddress = "a8bb50000099" }, device);
    }

    [Fact]
    public void WithConfirmedMac_AnEntryMovedWhileConfirming_IsNotOverwritten()
    {
        var saved = Device("192.168.1.20");
        var moved = saved with { IpAddress = "192.168.1.45" };

        Assert.Null(WizDeviceList.WithConfirmedMac([moved], saved with { MacAddress = "a8bb50000099" }));
    }

    [Fact]
    public void WithConfirmedMac_AnEntryRemovedOrAlreadyBound_IsNull()
    {
        var saved = Device("192.168.1.20");
        var candidate = saved with { MacAddress = "a8bb50000099" };

        Assert.Null(WizDeviceList.WithConfirmedMac([Device("192.168.1.30")], candidate));
        Assert.Null(WizDeviceList.WithConfirmedMac([saved with { MacAddress = "other" }], candidate));
    }

    [Fact]
    public void ConfirmMacBindingMessage_NamesEachDeviceItsAddressAndMac()
    {
        var device = Device("192.168.1.20") with { MacAddress = "a8bb50000099" };

        var message = WizDeviceList.ConfirmMacBindingMessage([new WizMacCandidate(0, device, "ESP25_SHRGB_01")]);

        Assert.Contains("Lamp - 192.168.1.20 - MAC a8bb50000099", message);
        Assert.Contains("same physical device", message);
        Assert.DoesNotContain("ESP25_SHRGB_01", message);
    }

    [Theory]
    [InlineData(WizDeviceType.Light, "ESP10_SOCKET_06", "saved as a light, but module \"ESP10_SOCKET_06\" looks like a plug")]
    [InlineData(WizDeviceType.Plug, "ESP25_SHRGB_01", "saved as a plug, but module \"ESP25_SHRGB_01\" looks like a light")]
    public void ConfirmMacBindingMessage_NamesTheModuleOfAMismatchedReply(WizDeviceType savedAs, string module, string expected)
    {
        var device = Device("192.168.1.20") with { DeviceType = savedAs, MacAddress = "a8bb50000099" };

        var message = WizDeviceList.ConfirmMacBindingMessage([new WizMacCandidate(0, device, module)]);

        Assert.Contains(expected, message);
    }

    [Fact]
    public void ConfirmMacBindingMessage_CannotBeGivenExtraLinesByAModuleName()
    {
        var device = Device("192.168.1.20") with { MacAddress = "a8bb50000099" };
        var module = "SOCKET\r\n\u2028\u202E\"Press Yes" + new string('x', 100);

        var message = WizDeviceList.ConfirmMacBindingMessage([new WizMacCandidate(0, device, module)]);

        Assert.Contains("module \"SOCKETPress Yes" + new string('x', 25) + "\" looks like a plug", message);
    }

    [Fact]
    public void WithDiscoveredMacs_AMacAnotherDeviceHolds_IsNotOffered()
    {
        var holder = Device("192.168.1.30") with { MacAddress = "A8:BB:50:00:00:99" };
        var reply = new WizDiscoveredDevice("192.168.1.20", "ESP25_SHRGB_01", "a8bb50000099");

        Assert.Empty(WizDeviceList.WithDiscoveredMacs([Device("192.168.1.20"), holder], [reply]));
    }

    [Fact]
    public void WithConfirmedMac_AMacAnotherDeviceTookMeanwhile_IsNotStored()
    {
        var saved = Device("192.168.1.20");
        var holder = Device("192.168.1.30") with { MacAddress = "a8bb50000099" };

        Assert.Null(WizDeviceList.WithConfirmedMac([saved, holder], saved with { MacAddress = "a8bb50000099" }));
    }

    [Fact]
    public void StillOfferable_DropsAMacStoredSinceDiscovery()
    {
        var holder = Device("192.168.1.20") with { MacAddress = "a8bb50000099" };
        var other = Device("192.168.1.30");
        var candidate = new WizMacCandidate(1, other with { MacAddress = "A8:BB:50:00:00:99" }, "ESP10_SOCKET_06");

        Assert.Empty(WizDeviceList.StillOfferable([holder, other], [candidate]));
    }

    [Theory]
    [InlineData("ESP25_SHRGB_01")]
    [InlineData("ESP10_SOCKET_06")]
    public void PromptGroups_AsksAboutASharedMacTogetherWithNoPreselected(string secondModule)
    {
        var shared = new WizMacCandidate(0, Device("192.168.1.20") with { MacAddress = "a8bb50000099" }, "ESP25_SHRGB_01");
        var rival = new WizMacCandidate(1, Device("192.168.1.30") with { MacAddress = "A8BB50000099" }, secondModule);
        var alone = new WizMacCandidate(2, Device("192.168.1.31") with { MacAddress = "a8bb50000001" }, "ESP25_SHRGB_01");

        var groups = WizDeviceList.PromptGroups([rival, alone, shared]);

        Assert.Equal(2, groups.Count);
        Assert.Equal([alone], groups[0]);
        Assert.False(WizDeviceList.DefaultsToNo(groups[0]));
        Assert.Equal(2, groups[1].Count);
        Assert.False(groups[1][0].IsTypeMismatch);
        Assert.True(WizDeviceList.DefaultsToNo(groups[1]));
        Assert.Contains("Only the first one listed", WizDeviceList.ConfirmMacBindingMessage(groups[1]));
        Assert.DoesNotContain("Only the first one listed", WizDeviceList.ConfirmMacBindingMessage(groups[0]));
    }

    [Fact]
    public void PromptGroups_AsksAboutADifferentKindAfterTheSameKind()
    {
        var same = new WizMacCandidate(0, Device("192.168.1.20") with { MacAddress = "a8bb50000099" }, "ESP25_SHRGB_01");
        var other = new WizMacCandidate(1, Device("192.168.1.30") with { MacAddress = "a8bb50000001" }, "ESP10_SOCKET_06");

        var groups = WizDeviceList.PromptGroups([other, same]);

        Assert.Equal([[same], [other]], groups);
        Assert.True(WizDeviceList.DefaultsToNo(groups[1]));
        Assert.Empty(WizDeviceList.PromptGroups([]));
    }

    [Fact]
    public void WithUnusedMac_DropsOnlyAMacAnotherEntryHolds()
    {
        var holder = Device("192.168.1.20") with { MacAddress = "a8bb50000099" };
        var taken = Device("192.168.1.30") with { MacAddress = "A8:BB:50:00:00:99" };
        var free = Device("192.168.1.31") with { MacAddress = "a8bb50000001" };

        Assert.Equal(taken with { MacAddress = null }, WizDeviceList.WithUnusedMac([holder], taken));
        Assert.Equal(free, WizDeviceList.WithUnusedMac([holder], free));
    }

    [Theory]
    [InlineData(0, "Remove 'Desk'?")]
    [InlineData(2, "Remove 'Desk'? This also removes 2 mapped action(s) that use it.")]
    public void ConfirmRemoveMessage_SaysHowManyActionsGoWithTheDevice(int count, string expected)
    {
        Assert.Equal(expected, WizDeviceList.ConfirmRemoveMessage("Desk", count));
    }

    [Fact]
    public void ConfirmEditMessage_NamesTheDeviceAndHowManyActionsGo()
    {
        var message = WizDeviceList.ConfirmEditMessage("Desk", 3);

        Assert.Contains("'Desk'", message);
        Assert.Contains("removes 3 mapped action(s)", message);
    }

    [Fact]
    public void WithRelocation_MovesTheDevice_KeepingOtherUnsavedEdits()
    {
        var id = Guid.NewGuid();
        var renamed = Device("192.168.1.20", id) with { Name = "Desk (renamed, unsaved)" };
        var devices = new List<WizDevice> { Device("192.168.1.30"), renamed };

        var result = WizDeviceList.WithRelocation(devices, new WizDeviceRelocated(id, "192.168.1.20", "192.168.1.45"));

        Assert.Equal((1, renamed with { IpAddress = "192.168.1.45" }), result);
    }

    [Fact]
    public void WithRelocation_LeavesAnAddressTheUserAlreadyChanged()
    {
        var id = Guid.NewGuid();
        var devices = new List<WizDevice> { Device("192.168.1.77", id) };

        Assert.Null(WizDeviceList.WithRelocation(devices, new WizDeviceRelocated(id, "192.168.1.20", "192.168.1.45")));
    }

    [Fact]
    public void WithRelocation_WontMoveOntoAnotherDevicesAddress()
    {
        var id = Guid.NewGuid();
        var devices = new List<WizDevice> { Device("192.168.1.20", id), Device("192.168.1.45") };

        Assert.Null(WizDeviceList.WithRelocation(devices, new WizDeviceRelocated(id, "192.168.1.20", "192.168.1.45")));
    }

    [Fact]
    public void WithRelocation_IgnoresADeviceNotInTheList()
    {
        var devices = new List<WizDevice> { Device("192.168.1.20") };

        Assert.Null(WizDeviceList.WithRelocation(devices, new WizDeviceRelocated(Guid.NewGuid(), "192.168.1.20", "192.168.1.45")));
    }

    [Fact]
    public void RelocatedMessage_NamesTheDeviceAndItsNewAddress()
    {
        var message = WizDeviceList.RelocatedMessage(Device("192.168.1.45"));

        Assert.Contains("'Lamp'", message);
        Assert.Contains("192.168.1.45", message);
    }

    [Fact]
    public void EditTarget_KeepsAMoveMadeWhileTheDialogWasOpen()
    {
        var id = Guid.NewGuid();
        var opened = Device("192.168.1.20", id);
        var devices = new List<WizDevice> { Device("192.168.1.30"), opened with { IpAddress = "192.168.1.45" } };
        var edited = opened with { Name = "Desk lamp" };

        Assert.Equal((1, edited with { IpAddress = "192.168.1.45" }), WizDeviceList.EditTarget(devices, opened, edited));
    }

    [Fact]
    public void EditTarget_UsesAnAddressTheUserTypedOverAMove()
    {
        var id = Guid.NewGuid();
        var opened = Device("192.168.1.20", id);
        var devices = new List<WizDevice> { opened with { IpAddress = "192.168.1.45" } };
        var edited = opened with { IpAddress = "192.168.1.50" };

        Assert.Equal((0, edited), WizDeviceList.EditTarget(devices, opened, edited));
    }

    [Fact]
    public void EditTarget_ChangingTheAddress_DropsTheStoredMac()
    {
        var opened = Device("192.168.1.20") with { MacAddress = "a8bb50112233" };
        var devices = new List<WizDevice> { opened };
        var edited = opened with { IpAddress = "192.168.1.50" };

        var (_, stored) = WizDeviceList.EditTarget(devices, opened, edited)!.Value;

        Assert.Null(stored.MacAddress);
    }

    [Fact]
    public void EditTarget_KeepingTheAddress_KeepsTheStoredMac()
    {
        var opened = Device("192.168.1.20") with { MacAddress = "a8bb50112233" };
        var devices = new List<WizDevice> { opened };

        var (_, stored) = WizDeviceList.EditTarget(devices, opened, opened with { Name = "Renamed" })!.Value;

        Assert.Equal("a8bb50112233", stored.MacAddress);
    }

    [Fact]
    public void EditTarget_EnteringTheAddressItWasMovedTo_KeepsTheVerifiedMac()
    {
        var opened = Device("192.168.1.20") with { MacAddress = "a8bb50112233" };
        var devices = new List<WizDevice> { opened with { IpAddress = "192.168.1.45" } };
        var edited = opened with { IpAddress = "192.168.1.45" };

        var (_, stored) = WizDeviceList.EditTarget(devices, opened, edited)!.Value;

        Assert.Equal("a8bb50112233", stored.MacAddress);
        Assert.Equal("192.168.1.45", stored.IpAddress);
    }

    [Fact]
    public void EditTarget_RepairingAnInvalidAddress_UsesTheNewAddressAndDropsTheMac()
    {
        var opened = Device("192.168.1") with { MacAddress = "a8bb50112233" };
        var devices = new List<WizDevice> { opened };
        var edited = opened with { IpAddress = "192.168.0.1" };

        var (_, stored) = WizDeviceList.EditTarget(devices, opened, edited)!.Value;

        Assert.Equal("192.168.0.1", stored.IpAddress);
        Assert.Null(stored.MacAddress);
    }

    [Fact]
    public void IsDuplicateIp_ShorthandStoredAddress_DoesNotMatchTheAddressItParsesTo()
    {
        Assert.False(WizDeviceList.IsDuplicateIp([Device("192.168.1")], "192.168.0.1"));
    }

    [Fact]
    public void WithDiscoveredMacs_DeviceWithNoAddress_IsSkipped()
    {
        var noAddress = Device("192.168.1.20") with { IpAddress = null! };
        var reply = new WizDiscoveredDevice("192.168.1.20", "ESP25_SHRGB_01", "a8bb50112233");

        Assert.Empty(WizDeviceList.WithDiscoveredMacs([noAddress], [reply]));
    }

    [Fact]
    public void EditTarget_ADeviceNoLongerInTheList_IsNull()
    {
        var opened = Device("192.168.1.20");

        Assert.Null(WizDeviceList.EditTarget(new List<WizDevice> { Device("192.168.1.30") }, opened, opened));
    }

    [Fact]
    public void IndexOf_FindsByIdOrReturnsMinusOne()
    {
        var id = Guid.NewGuid();
        var devices = new List<WizDevice> { Device("192.168.1.30"), Device("192.168.1.20", id) };

        Assert.Equal(1, WizDeviceList.IndexOf(devices, id));
        Assert.Equal(-1, WizDeviceList.IndexOf(devices, Guid.NewGuid()));
    }

    [Fact]
    public void ADiscoveredDevicesName_IsOneShortLine()
    {
        var reported = "ESP25\r\n\0\u202E_" + new string('x', 200);

        var device = WizModuleInference.ToDevice(new WizDiscoveredDevice("192.168.1.20", reported), Guid.NewGuid());

        Assert.Equal("ESP25_" + new string('x', 58), device.Name);
    }

    [Fact]
    public void Prompts_CleanASavedDevicesName()
    {
        const string Name = "Desk\n\0lamp";

        Assert.Equal("Remove 'Desklamp'?", WizDeviceList.ConfirmRemoveMessage(Name, 0));
        Assert.Contains("to 'Desklamp' removes", WizDeviceList.ConfirmEditMessage(Name, 1));
    }

    [Fact]
    public void AMacAlsoReportedByADeviceBeingAdded_IsAskedAboutSeparatelyAndSaysSo()
    {
        var saved = new WizDevice(Guid.NewGuid(), "Desk", "192.168.1.20", WizDeviceType.Light, true, true, true);
        var picked = saved with { Id = Guid.NewGuid(), IpAddress = "192.168.1.30", MacAddress = "A8:BB:50:11:22:33" };
        WizDiscoveredDevice[] replies = [new("192.168.1.20", "ESP25_SHRGB_01", "a8bb50112233")];

        var candidates = WizDeviceList.WithDiscoveredMacs([saved], replies, [picked]);

        Assert.Equal("192.168.1.30", Assert.Single(candidates).PickedAddress);
        Assert.True(WizDeviceList.DefaultsToNo(candidates));
        Assert.Contains("adding at 192.168.1.30 reports this MAC too: Yes gives it to this entry", WizDeviceList.ConfirmMacBindingMessage(candidates));
    }

    [Theory]
    [InlineData(62, 62, "\U0001F4A1")]
    [InlineData(63, 63, "")]
    public void DisplayName_NeverCutsACharacterInHalf(int before, int kept, string emoji) =>
        Assert.Equal(new string('a', kept) + emoji, WizDeviceList.DisplayName(new string('a', before) + "\U0001F4A1"));

    [Fact]
    public void DisplayName_DropsFormattingCharactersMadeOfSurrogatePairs() =>
        Assert.Equal("Desk", WizDeviceList.DisplayName("Desk\U000E0001"));
}
