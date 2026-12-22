using BCUKCompanion.ExpiredMinotaur.Treadmill;
using BCUKCompanion.ExpiredMinotaur.Treadmill.Ble;
using Xunit;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Treadmill;

public sealed class TreadmillSelectionTests
{
    private static readonly FitnessMachine Mine = new(1, "Mine");
    private static readonly FitnessMachine Other = new(2, "Other");

    [Fact]
    public void Select_UsesTheRememberedMachine() =>
        Assert.Equal(Mine, TreadmillSelection.Select([Other, Mine], 1, canAsk: true).Machine);

    [Fact]
    public void Select_UsesALoneMachineWhenNoneIsRemembered() =>
        Assert.Equal(Other, TreadmillSelection.Select([Other], null, canAsk: false).Machine);

    [Theory]
    [InlineData(null, 2)]
    [InlineData(1UL, 1)]
    public void Select_AsksOrExplainsWhenItCantTell(ulong? remembered, int count)
    {
        FitnessMachine[] found = [Other, new(3, "Third")];

        Assert.True(TreadmillSelection.Select(found[..count], remembered, canAsk: true).Ask);
        var unattended = TreadmillSelection.Select(found[..count], remembered, canAsk: false);
        Assert.Null(unattended.Machine);
        Assert.NotNull(unattended.Problem);
    }

    [Fact]
    public void Memory_SurvivesARestartUntilForgotten()
    {
        var file = Path.Combine(Path.GetTempPath(), $"bcuk-treadmill-{Guid.NewGuid():N}");
        try
        {
            new TreadmillDeviceMemory(file).Remember(0xA1B2C3D4E5F6);
            var reloaded = new TreadmillDeviceMemory(file);
            Assert.Equal(0xA1B2C3D4E5F6UL, reloaded.Address);

            reloaded.Forget();
            var forgotten = new TreadmillDeviceMemory(file);
            Assert.Null(forgotten.Address);
            Assert.True(forgotten.IsForgotten);
            Assert.False(forgotten.IsUnreadable);

            forgotten.Remember(1);
            Assert.False(new TreadmillDeviceMemory(file).IsForgotten);

            File.WriteAllText(file, "connected");
            Assert.Null(new TreadmillDeviceMemory(file).Address);
            Assert.True(new TreadmillDeviceMemory(file).IsUnreadable);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Memory_KeepsWorkingWhenTheFileCantBeReadOrWritten()
    {
        var file = Path.GetTempFileName();
        var directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(file, "5");
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.True(new TreadmillDeviceMemory(file).IsUnreadable);
            }

            // A directory in the file's place can be neither replaced nor deleted.
            var memory = new TreadmillDeviceMemory(directory);
            memory.Remember(7);
            Assert.Equal(7UL, memory.Address);
            Assert.True(memory.SaveFailed);
            Assert.False(memory.Forget());
            Assert.Equal(7UL, memory.Address);
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Select_DoesNotAssumeAMachineWhenTheRememberedOneCantBeRead()
    {
        var unattended = TreadmillSelection.Select([Other], null, canAsk: false, unreadable: true);

        Assert.Null(unattended.Machine);
        Assert.StartsWith("Couldn't read", unattended.Problem);
        Assert.True(TreadmillSelection.Select([Other], null, canAsk: true, unreadable: true).Ask);
    }

    [Fact]
    public void Memory_TellsAMissingFileFromOneItCantOpen()
    {
        var directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Assert.False(new TreadmillDeviceMemory(Path.Combine(directory, "none")).IsUnreadable);
            Assert.False(new TreadmillDeviceMemory(Path.Combine(directory, "no-folder", "none")).IsUnreadable);

            // File.Exists is false for a directory, but something is there.
            Assert.True(new TreadmillDeviceMemory(directory).IsUnreadable);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
