using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using BCUKCompanion.ExpiredMinotaur.Wiz.Effects;

namespace BCUKCompanion.ExpiredMinotaur.Wiz;

/// <summary>A device that answered discovery.</summary>
/// <param name="IpAddress">The address it replied from.</param>
/// <param name="ModuleName">Its reported module name, which identifies the model (and so its capabilities).</param>
/// <param name="MacAddress">Its reported MAC address, which stays the same when its IP address changes; null when the reply had none.</param>
public sealed record WizDiscoveredDevice(string IpAddress, string ModuleName, string? MacAddress = null);

/// <summary>A device's state from <c>getPilot</c>; each field is null when the reply omits it.</summary>
/// <param name="State">
/// Whether it's on. Null when the reply omits the "state" field (seen on some plug firmware):
/// callers must treat that as unknown, not silently assume off.
/// </param>
/// <param name="Dimming">Brightness, 1–100%.</param>
/// <param name="R">Red component of the colour.</param>
/// <param name="G">Green component of the colour.</param>
/// <param name="B">Blue component of the colour.</param>
/// <param name="Temp">Colour temperature, in kelvin.</param>
/// <param name="SceneId">The built-in scene playing; 0 or null when none is.</param>
/// <param name="Speed">The scene's animation speed.</param>
/// <param name="C">Level of the cold white channel.</param>
/// <param name="W">Level of the warm white channel.</param>
public sealed record WizPilotStatus(
    bool? State, int? Dimming, byte? R, byte? G, byte? B, int? Temp,
    int? SceneId = null, int? Speed = null, byte? C = null, byte? W = null);

/// <summary>
/// Talks to WiZ lights and plugs over their LAN protocol: JSON commands in UDP datagrams to port
/// 38899, resent until the device replies, plus broadcast discovery.
/// </summary>
public sealed class WizClient
{
    /// <summary>The UDP port every WiZ device listens on.</summary>
    private const int WizPort = 38899;

    /// <summary>The device states saved for restoring; they last as long as this client.</summary>
    internal WizStateStore SavedStates { get; } = new();

    /// <summary>Plays effects through this client; created on first use.</summary>
    private WizEffectRunner? effects;

    /// <summary>Times this client's effects; tests replace it so frames don't depend on the clock.</summary>
    internal TimeProvider EffectClock { get; init; } = TimeProvider.System;

    /// <summary>
    /// Plays effects through this client. There's one per client, so a new effect on a device replaces the one
    /// already playing whichever action started it.
    /// </summary>
    internal WizEffectRunner Effects =>
        LazyInitializer.EnsureInitialized(ref effects, () => new WizEffectRunner(this, EffectClock));

    /// <summary>The port commands and discovery requests are sent to.</summary>
    private readonly int port;

    /// <summary>Looks up where discovery sends its request; called per scan, as adapters come and go.</summary>
    private readonly Func<IReadOnlyList<IPAddress>> discoveryTargets;

    /// <summary>How long after one discovery send the next goes out.</summary>
    private readonly TimeSpan discoveryResendInterval;

    /// <summary>Waits out the gap between discovery sends; tests replace it so resends don't depend on the clock.</summary>
    internal Func<TimeSpan, CancellationToken, Task> DiscoveryResendDelay { get; init; } = Task.Delay;

    /// <summary>How many times discovery sends its request within the window; UDP is lossy and one lost datagram would hide a device.</summary>
    private const int DiscoverySends = 3;

    /// <summary>How long a command keeps being resent before it fails, unless the caller passes its own timeout.</summary>
    public static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(2);
    /// <summary>How long discovery listens for replies, unless the caller passes its own window; the request is resent every second of it.</summary>
    public static readonly TimeSpan DefaultDiscoveryWindow = TimeSpan.FromSeconds(4);

    /// <summary>
    /// One request on the wire. Lowercase parameter names so System.Text.Json emits the exact
    /// "method"/"params" format the Wiz LAN protocol expects, with no naming-policy configuration needed.
    /// </summary>
    /// <param name="method">Name of the Wiz LAN protocol method to invoke, e.g. <c>setPilot</c>.</param>
    /// <param name="params">Method arguments, serialized as the request's <c>params</c> object.</param>
    private sealed record WizRequest(string method, object @params);

    /// <summary>Creates a client that talks to devices on the WiZ port and discovers them by LAN broadcast.</summary>
    public WizClient()
        : this(WizPort, WizDiscoveryTargets.ForThisMachine, TimeSpan.FromSeconds(1))
    {
    }

    /// <summary>Creates a client that sends to another port and discovery address, so tests can stand in for a device.</summary>
    /// <param name="port">The UDP port devices listen on.</param>
    /// <param name="discoveryAddress">Where <see cref="DiscoverAsync"/> sends its request.</param>
    internal WizClient(int port, IPAddress discoveryAddress)
        : this(port, () => [discoveryAddress], TimeSpan.FromSeconds(1))
    {
    }

    /// <summary>Creates a client with its own discovery targets and resend timing, so tests need no real adapters.</summary>
    /// <param name="port">The UDP port devices listen on.</param>
    /// <param name="discoveryTargets">Gives the addresses <see cref="DiscoverAsync"/> sends its request to.</param>
    /// <param name="discoveryResendInterval">How long after one discovery send the next goes out.</param>
    internal WizClient(int port, Func<IReadOnlyList<IPAddress>> discoveryTargets, TimeSpan discoveryResendInterval)
    {
        this.port = port;
        this.discoveryTargets = discoveryTargets;
        this.discoveryResendInterval = discoveryResendInterval;
    }

    /// <summary>How many networks a discovery scan sends its request to right now.</summary>
    public int DiscoveryNetworkCount => discoveryTargets().Count;

    /// <summary>Sends a <c>setPilot</c> command (turn on/off, brightness, colour, …) to one device.</summary>
    /// <param name="ipAddress">The device's IP address.</param>
    /// <param name="paramsPayload">The command's <c>params</c> object, e.g. <c>new { state = true }</c>.</param>
    /// <param name="timeout">How long to keep resending before giving up; defaults to <see cref="DefaultCommandTimeout"/>.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>Whether the device replied and reported success.</returns>
    public async Task<bool> SetPilotAsync(
        string ipAddress, object paramsPayload, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var response = await SendAndReceiveAsync(
            ipAddress, new WizRequest("setPilot", paramsPayload), timeout ?? DefaultCommandTimeout, cancellationToken)
            .ConfigureAwait(false);
        return response is not null && ParseSetPilotResponse(response);
    }

    /// <summary>
    /// Sends one <c>setPilot</c> datagram without waiting for a reply or resending, for effects whose frames
    /// follow each other faster than a reply is worth waiting for.
    /// </summary>
    /// <param name="ipAddress">The device's IP address.</param>
    /// <param name="paramsPayload">The command's <c>params</c> object.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>Whether the datagram was sent, which says nothing about whether the device got it.</returns>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public async Task<bool> SendPilotAsync(string ipAddress, object paramsPayload, CancellationToken cancellationToken = default)
    {
        using var udp = new UdpClient();
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new WizRequest("setPilot", paramsPayload)));
        try
        {
            await udp.SendAsync(bytes, new IPEndPoint(IPAddress.Parse(ipAddress), port), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or FormatException)
        {
            Debug.WriteLine($"Wiz command to '{ipAddress}' failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Whether a <c>setPilot</c> reply means success: no <c>error</c>, and <c>result.success</c> true
    /// (a reply with no <c>success</c> field counts as success). Unparsable replies count as failure.
    /// </summary>
    /// <param name="response">The reply's JSON text.</param>
    /// <returns>True if the device reported success; false for an error, <c>success: false</c> or an unparsable reply.</returns>
    internal static bool ParseSetPilotResponse(string response)
    {
        try
        {
            using var doc = JsonDocument.Parse(response);
            if (doc.RootElement.TryGetProperty("error", out _))
            {
                return false;
            }
            if (doc.RootElement.TryGetProperty("result", out var result) && result.TryGetProperty("success", out var success))
            {
                return success.GetBoolean();
            }
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    /// <summary>Asks one device for its current state with <c>getPilot</c>.</summary>
    /// <param name="ipAddress">The device's IP address.</param>
    /// <param name="timeout">How long to keep resending before giving up; defaults to <see cref="DefaultCommandTimeout"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The device's state, or null if it didn't reply or the reply couldn't be read.</returns>
    public async Task<WizPilotStatus?> GetPilotAsync(
        string ipAddress, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var response = await SendAndReceiveAsync(
            ipAddress, new WizRequest("getPilot", new { }), timeout ?? DefaultCommandTimeout, cancellationToken)
            .ConfigureAwait(false);
        return response is null ? null : ParsePilotStatus(response);
    }

    /// <summary>Reads a <c>getPilot</c> reply's <c>result</c>; fields the reply omits stay null.</summary>
    /// <param name="response">The reply's JSON text.</param>
    /// <returns>The state, or null if the reply has no <c>result</c> or can't be parsed.</returns>
    internal static WizPilotStatus? ParsePilotStatus(string response)
    {
        try
        {
            using var doc = JsonDocument.Parse(response);
            if (!doc.RootElement.TryGetProperty("result", out var result))
            {
                return null;
            }

            bool? state = result.TryGetProperty("state", out var stateEl) ? stateEl.GetBoolean() : null;
            int? dimming = result.TryGetProperty("dimming", out var dimmingEl) ? dimmingEl.GetInt32() : null;
            byte? r = result.TryGetProperty("r", out var rEl) ? rEl.GetByte() : null;
            byte? g = result.TryGetProperty("g", out var gEl) ? gEl.GetByte() : null;
            byte? b = result.TryGetProperty("b", out var bEl) ? bEl.GetByte() : null;
            int? temp = result.TryGetProperty("temp", out var tempEl) ? tempEl.GetInt32() : null;

            return new WizPilotStatus(
                state, dimming, r, g, b, temp,
                ReadOptional(result, "sceneId"), ReadOptional(result, "speed"),
                ReadLevel(result, "c"), ReadLevel(result, "w"));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads a number only restoring needs. An unexpected value is left out rather than failing the whole reply,
    /// which other actions read for the on/off state.
    /// </summary>
    /// <param name="result">The reply's <c>result</c>.</param>
    /// <param name="name">The property to read.</param>
    /// <returns>The number, or null when it's missing or not a whole number.</returns>
    private static int? ReadOptional(JsonElement result, string name) =>
        result.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var value)
            ? value
            : null;

    /// <summary>Reads a white channel's level with <see cref="ReadOptional"/>.</summary>
    /// <param name="result">The reply's <c>result</c>.</param>
    /// <param name="name">The property to read.</param>
    /// <returns>The level, or null when it's missing or not 0–255.</returns>
    private static byte? ReadLevel(JsonElement result, string name) =>
        ReadOptional(result, name) is int level and >= byte.MinValue and <= byte.MaxValue ? (byte)level : null;

    /// <summary>
    /// Broadcasts <c>getSystemConfig</c> to every target network, resending it during the window, and
    /// yields each device that answers within the window, once per address.
    /// </summary>
    /// <param name="listenWindow">How long to listen; defaults to <see cref="DefaultDiscoveryWindow"/>.</param>
    /// <param name="cancellationToken">Ends discovery early.</param>
    /// <returns>Each device that replied, as it replies; a device answering more than once is yielded only once.</returns>
    public async IAsyncEnumerable<WizDiscoveredDevice> DiscoverAsync(
        TimeSpan? listenWindow = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var udp = new UdpClient(0)
        {
            EnableBroadcast = true,
        };

        var requestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new WizRequest("getSystemConfig", new { })));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(listenWindow ?? DefaultDiscoveryWindow);
        var sender = SendDiscoveryRequestsAsync(udp, requestBytes, discoveryTargets(), cts.Token);

        try
        {
            var seenAddresses = new HashSet<string>();

            while (await ReceiveDiscoveryReplyAsync(udp, cts.Token).ConfigureAwait(false) is { } received)
            {
                var ipAddress = received.RemoteEndPoint.Address.ToString();

                // Only mark the address as seen once a reply parses, so a malformed reply
                // doesn't hide a valid one that the same device sends afterwards.
                if (!seenAddresses.Contains(ipAddress)
                    && ParseDiscoveryReply(ipAddress, received.Buffer) is { } device)
                {
                    seenAddresses.Add(ipAddress);
                    yield return device;
                }
            }
        }
        finally
        {
            cts.Cancel();
            await sender.ConfigureAwait(false);
        }
    }

    /// <summary>Waits for the next datagram on the discovery socket, riding out the ICMP resets a broadcast provokes.</summary>
    /// <param name="udp">The discovery socket.</param>
    /// <param name="cancellationToken">Ends at the listen window's end or the caller's cancellation.</param>
    /// <returns>The datagram, or null once the window has ended or been cancelled.</returns>
    private static async Task<UdpReceiveResult?> ReceiveDiscoveryReplyAsync(UdpClient udp, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                return await udp.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
            {
                // A broadcast send routinely provokes an ICMP "port unreachable" from some
                // other host on the LAN that isn't listening on the Wiz port; on Windows this
                // surfaces as a SocketException (WSAECONNRESET) on the shared socket's next
                // ReceiveAsync. That's not a reason to give up on discovery — it says nothing
                // about whether real Wiz devices are still about to reply — so skip it and keep
                // listening until the overall discovery window elapses. Any other socket
                // error means the socket itself is no longer usable, so let it end discovery
                // rather than spin retrying it.
            }
        }

        return null;
    }

    /// <summary>
    /// Sends the discovery request to every target, <see cref="DiscoverySends"/> times, spaced by the resend
    /// interval. A target that can't be sent to (no route on that adapter) is skipped, not fatal.
    /// </summary>
    /// <param name="udp">The socket replies come back to.</param>
    /// <param name="requestBytes">The serialized request.</param>
    /// <param name="targets">The addresses to send to.</param>
    /// <param name="cancellationToken">Stops sending when the listen window ends.</param>
    /// <returns>A task that completes when the last send is done or the token is canceled.</returns>
    private async Task SendDiscoveryRequestsAsync(
        UdpClient udp, byte[] requestBytes, IReadOnlyList<IPAddress> targets, CancellationToken cancellationToken)
    {
        try
        {
            for (var send = 0; send < DiscoverySends; send++)
            {
                if (send > 0)
                {
                    await DiscoveryResendDelay(discoveryResendInterval, cancellationToken).ConfigureAwait(false);
                }

                foreach (var target in targets)
                {
                    await TrySendAsync(udp, requestBytes, new IPEndPoint(target, port), cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The window ended or the caller cancelled; nothing more to send.
        }
    }

    /// <summary>Sends one datagram, ignoring a failure so one unreachable network doesn't stop the others.</summary>
    /// <param name="udp">The socket to send from.</param>
    /// <param name="bytes">The datagram.</param>
    /// <param name="endpoint">Where to send it.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>A task that completes once the send has been attempted.</returns>
    private static async Task TrySendAsync(UdpClient udp, byte[] bytes, IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        try
        {
            await udp.SendAsync(bytes, endpoint, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            Debug.WriteLine($"Wiz discovery send to {endpoint} failed: {ex.Message}");
        }
    }

    /// <summary>Reads a device's reply to <c>getSystemConfig</c>.</summary>
    /// <param name="ipAddress">The address the reply came from.</param>
    /// <param name="reply">The reply's bytes.</param>
    /// <returns>The device, with its MAC address when the reply has one; null when the reply isn't JSON or has no module name.</returns>
    internal static WizDiscoveredDevice? ParseDiscoveryReply(string ipAddress, byte[] reply)
    {
        try
        {
            using var doc = JsonDocument.Parse(reply);
            if (!doc.RootElement.TryGetProperty("result", out var result)
                || !result.TryGetProperty("moduleName", out var moduleNameEl)
                || moduleNameEl.GetString() is not { } moduleName)
            {
                return null;
            }

            var mac = result.TryGetProperty("mac", out var macEl) && macEl.ValueKind == JsonValueKind.String
                ? ReadMac(macEl.GetString())
                : null;
            return new WizDiscoveredDevice(ipAddress, moduleName, mac);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads the MAC address in a discovery reply. It is free text from whatever answered on the LAN and is
    /// shown in prompts, so anything but the 12 hex digits of a MAC counts as none.
    /// </summary>
    /// <param name="value">The reply's <c>mac</c> string, or null.</param>
    /// <returns>Its 12 hex digits without separators, or null when it isn't a MAC address.</returns>
    private static string? ReadMac(string? value) =>
        WizDeviceList.NormalizeMac(value) is { Length: 12 } mac && mac.All(char.IsAsciiHexDigit) ? mac : null;

    /// <summary>
    /// How many times a command is sent within its timeout. WiZ speaks plain UDP, so a single lost
    /// request or reply (ordinary on Wi-Fi) would otherwise fail the action outright; every command
    /// sent here is safe to repeat (setPilot sets absolute values, getPilot only reads).
    /// </summary>
    private const int SendAttempts = 3;

    /// <summary>
    /// Sends <paramref name="request"/> to the device and returns its reply, resending up to
    /// <see cref="SendAttempts"/> times, evenly spaced across <paramref name="timeout"/>, until one
    /// arrives. All attempts share one socket, so a late reply to an earlier attempt still counts.
    /// </summary>
    /// <param name="ipAddress">The device's IP address, as text.</param>
    /// <param name="request">The command to send, serialized as JSON.</param>
    /// <param name="timeout">The total time to wait for a reply, split evenly across the attempts.</param>
    /// <param name="cancellationToken">Cancels the exchange, which then returns null.</param>
    /// <returns>The reply's text, or null if none arrived in time (or the address is invalid).</returns>
    private async Task<string?> SendAndReceiveAsync(
        string ipAddress, WizRequest request, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var udp = new UdpClient();
        var requestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request));
        var attemptWindow = TimeSpan.FromTicks(timeout.Ticks / SendAttempts);

        try
        {
            var targetAddress = IPAddress.Parse(ipAddress);
            for (var attempt = 1; attempt <= SendAttempts; attempt++)
            {
                await udp.SendAsync(requestBytes, new IPEndPoint(targetAddress, port), cancellationToken)
                    .ConfigureAwait(false);

                var reply = await ReceiveFromAsync(udp, targetAddress, attemptWindow, cancellationToken).ConfigureAwait(false);
                if (reply is not null)
                {
                    return reply;
                }
            }

            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (SocketException)
        {
            return null;
        }
        catch (FormatException ex)
        {
            // Defense in depth: ActionsConfigStore.Load() already filters out devices with an
            // unparsable IpAddress, but this guards any other caller that hands in a raw string.
            Debug.WriteLine($"Wiz command to '{ipAddress}' failed: '{ipAddress}' is not a valid IP address ({ex.Message}).");
            return null;
        }
    }

    /// <summary>
    /// Waits up to <paramref name="window"/> for a datagram from <paramref name="targetAddress"/>.
    /// Loops rather than a single ReceiveAsync: a stray datagram from another host on the LAN (e.g.
    /// another Wiz device's own reply) can land on this ephemeral socket and must not be mistaken
    /// for the intended device's response.
    /// </summary>
    /// <param name="udp">The socket the request was sent from.</param>
    /// <param name="targetAddress">The device's address; datagrams from any other host are ignored.</param>
    /// <param name="window">How long to wait for the reply.</param>
    /// <param name="cancellationToken">The caller's token; cancelling it throws rather than returning null.</param>
    /// <returns>The reply's text, or null if the window passed without one.</returns>
    /// <exception cref="OperationCanceledException">The caller's token was canceled.</exception>
    private static async Task<string?> ReceiveFromAsync(
        UdpClient udp, IPAddress targetAddress, TimeSpan window, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(window);
        try
        {
            while (true)
            {
                var result = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                if (result.RemoteEndPoint.Address.Equals(targetAddress))
                {
                    return Encoding.UTF8.GetString(result.Buffer);
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
