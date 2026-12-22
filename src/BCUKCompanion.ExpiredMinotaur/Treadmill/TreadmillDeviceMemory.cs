using System.Diagnostics;
using System.Globalization;
using System.IO;
using BCUKCompanion.Core;

namespace BCUKCompanion.ExpiredMinotaur.Treadmill;

/// <summary>Remembers, best-effort, the Bluetooth address of the treadmill last connected to.</summary>
internal sealed class TreadmillDeviceMemory
{
    private readonly string? file;

    /// <summary>Loads the remembered address.</summary>
    /// <param name="file">Where it's kept between runs; null to keep it only while the app runs.</param>
    public TreadmillDeviceMemory(string? file = null)
    {
        this.file = file;
        Address = Read();
    }

    /// <summary>The remembered address, or null when there is none.</summary>
    public ulong? Address { get; private set; }

    /// <summary>Remembers a machine.</summary>
    /// <param name="address">Its Bluetooth address.</param>
    public void Remember(ulong address)
    {
        Address = address;
        Write(path => AtomicFile.WriteAllText(path, address.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>Forgets the machine, so the next connect starts afresh.</summary>
    public void Forget()
    {
        Address = null;
        Write(File.Delete);
    }

    /// <summary>Reads the file.</summary>
    /// <returns>The address in it, or null when there's no readable one.</returns>
    private ulong? Read()
    {
        try
        {
            return file is not null && File.Exists(file)
                && ulong.TryParse(File.ReadAllText(file), NumberStyles.None, CultureInfo.InvariantCulture, out var address)
                ? address
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Couldn't read the remembered treadmill from '{file}': {ex.Message}");
            return null;
        }
    }

    /// <summary>Changes the file, if there is one.</summary>
    /// <param name="change">The change to make to the file at the given path.</param>
    private void Write(Action<string> change)
    {
        if (file is null)
        {
            return;
        }

        try
        {
            change(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Couldn't update the remembered treadmill in '{file}': {ex.Message}");
        }
    }
}
