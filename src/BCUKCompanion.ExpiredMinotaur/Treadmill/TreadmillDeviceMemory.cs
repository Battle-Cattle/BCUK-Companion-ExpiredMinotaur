using System.Diagnostics;
using System.Globalization;
using System.IO;
using BCUKCompanion.Core;

namespace BCUKCompanion.ExpiredMinotaur.Treadmill;

/// <summary>Remembers, best-effort, the Bluetooth address of the treadmill last connected to.</summary>
internal sealed class TreadmillDeviceMemory
{
    // Written in place of an address by Forget. Keeping it in this file makes forgetting one durable
    // change, whatever happens to the separate "reconnect at launch" marker.
    private const string ForgottenText = "forgotten";

    private readonly string? file;

    /// <summary>Loads the remembered address.</summary>
    /// <param name="file">Where it's kept between runs; null to keep it only while the app runs.</param>
    public TreadmillDeviceMemory(string? file = null)
    {
        this.file = file;
        Address = Read();
    }

    /// <summary>The remembered address, or null when there is none or it couldn't be read.</summary>
    public ulong? Address { get; private set; }

    /// <summary>Whether something is remembered in the file but couldn't be read, so no machine can be assumed.</summary>
    public bool IsUnreadable { get; private set; }

    /// <summary>Whether the treadmill was forgotten on purpose and none has been connected since.</summary>
    public bool IsForgotten { get; private set; }

    /// <summary>Whether the last <see cref="Remember"/> couldn't be saved, so it only lasts while the app runs.</summary>
    public bool SaveFailed { get; private set; }

    /// <summary>Remembers a machine.</summary>
    /// <param name="address">Its Bluetooth address.</param>
    public void Remember(ulong address)
    {
        Address = address;
        IsUnreadable = false;
        IsForgotten = false;
        SaveFailed = !TryWrite(path => AtomicFile.WriteAllText(path, address.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>Forgets the machine, so the next connect starts afresh.</summary>
    /// <returns>False if that couldn't be saved, in which case the machine is still remembered.</returns>
    public bool Forget()
    {
        if (!TryWrite(path => AtomicFile.WriteAllText(path, ForgottenText)))
        {
            return false;
        }

        Address = null;
        IsUnreadable = false;
        IsForgotten = true;
        return true;
    }

    /// <summary>Reads the file, noting in <see cref="IsUnreadable"/> one that holds no readable address.</summary>
    /// <returns>The address in it, or null.</returns>
    private ulong? Read()
    {
        if (file is null)
        {
            return null;
        }

        try
        {
            var text = File.ReadAllText(file);
            if (text == ForgottenText)
            {
                IsForgotten = true;
                return null;
            }

            if (ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var address))
            {
                return address;
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Nothing was ever saved.
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Couldn't read the remembered treadmill from '{file}': {ex.Message}");
        }

        IsUnreadable = true;
        return null;
    }

    /// <summary>Changes the file, if there is one.</summary>
    /// <param name="change">The change to make to the file at the given path.</param>
    /// <returns>False if it failed.</returns>
    private bool TryWrite(Action<string> change)
    {
        if (file is null)
        {
            return true;
        }

        try
        {
            change(file);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Couldn't update the remembered treadmill in '{file}': {ex.Message}");
            return false;
        }
    }
}
