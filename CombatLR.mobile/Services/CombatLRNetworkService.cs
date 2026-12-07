using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CombatLR.mobile.Services;

public sealed class FtpAuthenticationException : Exception
{
    public FtpAuthenticationException(string message, string deviceId, string fileName)
        : base(message)
    {
        DeviceId = deviceId;
        FileName = fileName;
    }

    public string DeviceId { get; }
    public string FileName { get; }
}

public sealed class FtpTransferProgress
{
    public string FileName { get; init; } = "";
    public long BytesTransferred { get; init; }
    public long TotalBytes { get; init; }

    public int Percentage =>
        TotalBytes <= 0
            ? 0
            : Math.Min(100, (int)(BytesTransferred * 100L / TotalBytes));
}

public sealed class CombatLRNetworkService : IAsyncDisposable
{
    public const int DiscoveryPort = 4210;
    public const int ProtocolVersion = 1;
    public const int MaxTeamId = 3;
    public const int MaxPlayerId = 127;
    public const int FtpPort = 21;

    private const int DiscoveryIntervalMilliseconds = 2000;
    private const int DiscoveryMissLimit = 5;
    private const int CommandTimeoutMilliseconds = 500;
    private const int CommandMaxAttempts = 3;
    private const int CommandRetryDelayMilliseconds = 100;

    private readonly ConcurrentDictionary<string, CombatLRDevice> _devices = new();
    private readonly ConcurrentDictionary<string, byte> _activeFtpUploads = new();

    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private Task? _discoveryTask;
    private int _nextSequence;

    public IReadOnlyCollection<CombatLRDevice> Devices =>
        _devices.Values.ToArray();

    public event EventHandler? DevicesChanged;

    public event EventHandler<CombatLRDevice>? StartGameAcknowledged;

    public Task StartDiscoveryAsync()
    {
        if (_discoveryTask is not null)
            return Task.CompletedTask;

        _cts = new CancellationTokenSource();

        _udp = new UdpClient(0)
        {
            EnableBroadcast = true
        };

        _discoveryTask = DiscoveryLoopAsync(_cts.Token);

        return Task.CompletedTask;
    }

    public async Task StopDiscoveryAsync()
    {
        if (_cts is null)
            return;

        _cts.Cancel();

        _udp?.Dispose();
        _udp = null;

        if (_discoveryTask is not null)
        {
            try
            {
                await _discoveryTask;
            }
            catch (OperationCanceledException)
            {
            }
        }

        _discoveryTask = null;

        _cts.Dispose();
        _cts = null;
    }

    public void ClearDevices()
    {
        _devices.Clear();
        DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<bool> SetTeamIdAsync(
        CombatLRDevice device,
        int teamId)
    {
        if (teamId < 0 ||
            teamId > MaxTeamId)
        {
            return false;
        }

        int sequence =
            Interlocked.Increment(ref _nextSequence);

        var command = new SetTeamCommand
        {
            Type = "setTeam",
            Version = ProtocolVersion,
            Sequence = sequence,
            TeamId = teamId
        };

        CombatLRAck? ack =
            await SendTcpCommandAsync(
                device,
                command,
                sequence);

        if (ack is null ||
            !ack.Success)
        {
            return false;
        }

        device.TeamId = teamId;

        return true;
    }

    public async Task<bool> SetPlayerIdAsync(
        CombatLRDevice device,
        int playerId)
    {
        if (playerId < 0 ||
            playerId > MaxPlayerId)
        {
            return false;
        }

        int sequence =
            Interlocked.Increment(ref _nextSequence);

        var command = new SetPlayerCommand
        {
            Type = "setPlayer",
            Version = ProtocolVersion,
            Sequence = sequence,
            PlayerId = playerId
        };

        CombatLRAck? ack =
            await SendTcpCommandAsync(
                device,
                command,
                sequence);

        if (ack is null ||
            !ack.Success)
        {
            return false;
        }

        device.PlayerId = playerId;

        return true;
    }

    public async Task<bool> RefreshGameplanAsync(
        CombatLRDevice device)
    {
        int sequence = Interlocked.Increment(ref _nextSequence);

        var command = new RefreshGameplanCommand
        {
            Type = "refreshGameplan",
            Version = ProtocolVersion,
            Sequence = sequence
        };

        CombatLRAck? ack = await SendTcpCommandAsync(
            device,
            command,
            sequence);

        return ack is not null && ack.Success;
    }

    public async Task<bool> SetFriendlyFireAsync(
        CombatLRDevice device,
        bool friendlyFire)
    {
        int sequence =
            Interlocked.Increment(ref _nextSequence);

        var command = new SetFriendlyFireCommand
        {
            Type = "setFriendlyFire",
            Version = ProtocolVersion,
            Sequence = sequence,
            FriendlyFire = friendlyFire
        };

        CombatLRAck? ack =
            await SendTcpCommandAsync(
                device,
                command,
                sequence);

        if (ack is null ||
            !ack.Success)
        {
            return false;
        }

        device.FriendlyFire = friendlyFire;

        return true;
    }

    public Task<StartGameResult> StartGameAsync()
    {
        string gameStart =
            DateTime.UtcNow.ToString(
                "HH:mm:ss",
                CultureInfo.InvariantCulture);

        return StartGameAsync(
            gameStart,
            _devices.Values.ToArray());
    }

    public async Task<StartGameResult> StartGameAsync(
        string gameStart,
        IReadOnlyCollection<CombatLRDevice> devices)
    {
        if (_udp is null)
        {
            return new StartGameResult(
                gameStart,
                Array.Empty<CombatLRDevice>(),
                devices.ToArray());
        }

        if (devices.Count == 0)
        {
            return new StartGameResult(
                gameStart,
                Array.Empty<CombatLRDevice>(),
                Array.Empty<CombatLRDevice>());
        }

        var results = await Task.WhenAll(
            devices.Select(async device =>
                new
                {
                    Device = device,
                    Success = await SendStartGameAsync(
                        device,
                        gameStart)
                }));

        var successfulDevices = results
            .Where(result => result.Success)
            .Select(result => result.Device)
            .ToArray();

        var failedDevices = results
            .Where(result => !result.Success)
            .Select(result => result.Device)
            .ToArray();

        return new StartGameResult(
            gameStart,
            successfulDevices,
            failedDevices);
    }

    private async Task<bool> SendStartGameAsync(
        CombatLRDevice device,
        string gameStart)
    {
        int sequence =
            Interlocked.Increment(ref _nextSequence);

        var command = new StartGameCommand
        {
            Type = "startGame",
            Version = ProtocolVersion,
            Sequence = sequence,
            GameStart = gameStart
        };

        CombatLRAck? ack =
            await SendTcpCommandAsync(
                device,
                command,
                sequence);

        if (ack is null ||
            !ack.Success)
        {
            return false;
        }

        StartGameAcknowledged?.Invoke(
            this,
            device);

        return true;
    }

    private async Task<CombatLRAck?> SendTcpCommandAsync<TCommand>(
        CombatLRDevice device,
        TCommand command,
        int expectedSequence)
    {
        if (string.IsNullOrWhiteSpace(device.IpAddress))
            return null;

        // Retry the complete request/ACK exchange, not just connection setup.
        // The same command and sequence are reused for every attempt.
        for (int attempt = 1;
             attempt <= CommandMaxAttempts;
             attempt++)
        {
            async Task<bool> RetryAsync(string reason)
            {
                if (attempt >= CommandMaxAttempts)
                {
                    Console.WriteLine(
                        $"CombatLR TCP: {reason} for {device.DeviceId}; " +
                        "no attempts remaining.");
                    return false;
                }

                Console.WriteLine(
                    $"CombatLR TCP: {reason} for {device.DeviceId}; " +
                    $"retrying ({attempt + 1}/{CommandMaxAttempts})...");

                await Task.Delay(CommandRetryDelayMilliseconds);
                return true;
            }

            try
            {
                Console.WriteLine(
                    $"CombatLR TCP: attempt {attempt}/{CommandMaxAttempts} " +
                    $"connecting to {device.DeviceId} " +
                    $"at {device.IpAddress}:4211");

                using var client = new TcpClient();

                using var connectTimeout =
                    new CancellationTokenSource(
                        CommandTimeoutMilliseconds);

                await client.ConnectAsync(
                    IPAddress.Parse(device.IpAddress),
                    4211,
                    connectTimeout.Token);

                Console.WriteLine(
                    $"CombatLR TCP: connected to {device.DeviceId}");

                using var stream = client.GetStream();

                string json =
                    JsonSerializer.Serialize(command);

                byte[] data =
                    Encoding.UTF8.GetBytes(
                        json + "\n");

                using var ioTimeout =
                    new CancellationTokenSource(
                        CommandTimeoutMilliseconds);

                Console.WriteLine(
                    $"CombatLR TCP: sending to {device.DeviceId}: {json}");

                await stream.WriteAsync(
                    data,
                    ioTimeout.Token);

                await stream.FlushAsync(
                    ioTimeout.Token);

                Console.WriteLine(
                    $"CombatLR TCP: waiting for ACK from {device.DeviceId}");

                using var reader =
                    new StreamReader(
                        stream,
                        Encoding.UTF8,
                        leaveOpen: true);

                string? response =
                    await reader.ReadLineAsync(
                        ioTimeout.Token);

                if (string.IsNullOrWhiteSpace(response))
                {
                    if (await RetryAsync("empty ACK / connection closed"))
                        continue;

                    return null;
                }

                Console.WriteLine(
                    $"CombatLR TCP: received from {device.DeviceId}: {response}");

                var ack =
                    JsonSerializer.Deserialize<CombatLRAckEnvelope>(
                        response);

                if (ack is null)
                    return null;

                if (ack.Sequence != expectedSequence)
                {
                    Console.WriteLine(
                        $"CombatLR TCP: ACK sequence mismatch from " +
                        $"{device.DeviceId}: expected {expectedSequence}, " +
                        $"received {ack.Sequence}");
                    return null;
                }

                return new CombatLRAck
                {
                    Sequence = ack.Sequence,
                    Success = ack.Success,
                    Message = ack.Message
                };
            }
            catch (OperationCanceledException ex)
            {
                if (await RetryAsync($"timeout/cancel ({ex.Message})"))
                    continue;

                return null;
            }
            catch (SocketException ex)
            {
                if (await RetryAsync(
                        $"socket error {ex.SocketErrorCode} ({ex.Message})"))
                {
                    continue;
                }

                return null;
            }
            catch (IOException ex)
            {
                if (await RetryAsync($"I/O error ({ex.Message})"))
                    continue;

                return null;
            }
            catch (FormatException ex)
            {
                Console.WriteLine(
                    $"CombatLR TCP: BAD IP/FORMAT for " +
                    $"{device.DeviceId}: {ex.Message}");
                return null;
            }
            catch (JsonException ex)
            {
                Console.WriteLine(
                    $"CombatLR TCP: BAD ACK JSON from " +
                    $"{device.DeviceId}: {ex.Message}");
                return null;
            }
        }

        return null;
    }

    private async Task DiscoveryLoopAsync(
        CancellationToken cancellationToken)
    {
        var receiverTask =
            ReceiveLoopAsync(cancellationToken);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await SendDiscoveryAsync(cancellationToken);

                await Task.Delay(
                    DiscoveryIntervalMilliseconds,
                    cancellationToken);

                CheckOfflineDevices();
            }
        }
        catch (OperationCanceledException)
        {
        }

        try
        {
            await receiverTask;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task SendDiscoveryAsync(
        CancellationToken cancellationToken)
    {
        if (_udp is null)
            return;

        var request = new DiscoveryMessage
        {
            Type = "discover",
            Version = ProtocolVersion
        };

        string json =
            JsonSerializer.Serialize(request);

        byte[] data =
            Encoding.UTF8.GetBytes(json);

        var broadcastAddresses = GetBroadcastAddresses();

        foreach (var broadcastAddress in broadcastAddresses)
        {
            var endpoint = new IPEndPoint(
                broadcastAddress,
                DiscoveryPort);

            await _udp.SendAsync(
                data,
                data.Length,
                endpoint);
        }
    }

    private static IReadOnlyList<IPAddress> GetBroadcastAddresses()
    {
        var addresses = new List<IPAddress>();

        foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (networkInterface.OperationalStatus != OperationalStatus.Up)
                continue;

            if (networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            IPInterfaceProperties properties;

            try
            {
                properties = networkInterface.GetIPProperties();
            }
            catch
            {
                continue;
            }

            foreach (var unicast in properties.UnicastAddresses)
            {
                var address = unicast.Address;
                var mask = unicast.IPv4Mask;

                if (address.AddressFamily != AddressFamily.InterNetwork ||
                    mask is null)
                {
                    continue;
                }

                var addressBytes = address.GetAddressBytes();
                var maskBytes = mask.GetAddressBytes();
                var broadcastBytes = new byte[4];

                for (int i = 0; i < 4; i++)
                {
                    broadcastBytes[i] =
                        (byte)(addressBytes[i] | (byte)~maskBytes[i]);
                }

                var broadcast = new IPAddress(broadcastBytes);

                if (!addresses.Contains(broadcast))
                    addresses.Add(broadcast);
            }
        }

        if (addresses.Count == 0)
            addresses.Add(IPAddress.Broadcast);

        return addresses;
    }

    private async Task ReceiveLoopAsync(
        CancellationToken cancellationToken)
    {
        if (_udp is null)
            return;

        while (!cancellationToken.IsCancellationRequested)
        {
            UdpReceiveResult result;

            try
            {
                result = await _udp.ReceiveAsync(
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (cancellationToken.IsCancellationRequested)
                    break;

                continue;
            }

            ProcessMessage(
                result.Buffer,
                result.RemoteEndPoint.Address);
        }
    }

    private void ProcessMessage(
        byte[] data,
        IPAddress remoteAddress)
    {
        try
        {
            using JsonDocument document =
                JsonDocument.Parse(data);

            JsonElement root =
                document.RootElement;

            string type =
                root.TryGetProperty(
                    "type",
                    out var typeProperty)
                    ? typeProperty.GetString() ?? ""
                    : "";

            if (type == "device")
            {
                ProcessDevice(
                    root,
                    remoteAddress);

                return;
            }

        }
        catch (JsonException)
        {
        }
    }

    private void ProcessDevice(
        JsonElement root,
        IPAddress remoteAddress)
    {
        int version =
            root.TryGetProperty(
                "version",
                out var versionProperty)
                ? versionProperty.GetInt32()
                : 0;

        string deviceId =
            root.TryGetProperty(
                "deviceId",
                out var idProperty)
                ? idProperty.GetString() ?? ""
                : "";

        if (version != ProtocolVersion ||
            string.IsNullOrWhiteSpace(deviceId))
        {
            return;
        }

        int teamId =
            root.TryGetProperty(
                "teamId",
                out var teamProperty)
                ? teamProperty.GetInt32()
                : 0;

        if (teamId < 0 ||
            teamId > MaxTeamId)
        {
            return;
        }

        int playerId =
            root.TryGetProperty(
                "playerId",
                out var playerProperty)
                ? playerProperty.GetInt32()
                : 0;

        if (playerId < 0 ||
            playerId > MaxPlayerId)
        {
            return;
        }

        bool friendlyFire =
            root.TryGetProperty(
                "friendlyFire",
                out var friendlyFireProperty) &&
            friendlyFireProperty.ValueKind == JsonValueKind.True;

        bool ftpMode =
            root.TryGetProperty(
                "ftpMode",
                out var ftpModeProperty) &&
            ftpModeProperty.ValueKind == JsonValueKind.True;

        int planVersion =
            root.TryGetProperty(
                "planVersion",
                out var planVersionProperty)
                ? planVersionProperty.GetInt32()
                : 0;

        string planName =
            root.TryGetProperty(
                "planName",
                out var planNameProperty)
                ? planNameProperty.GetString() ?? ""
                : "";

        string state =
            root.TryGetProperty(
                "state",
                out var stateProperty)
                ? stateProperty.GetString() ?? ""
                : "";

        if (_devices.TryGetValue(
                deviceId,
                out var existing))
        {
            existing.Update(
                remoteAddress.ToString(),
                teamId,
                playerId,
                friendlyFire,
                ftpMode,
                state,
                version,
                planVersion,
                planName);

            existing.LastSeen = DateTimeOffset.UtcNow;
            existing.IsOnline = true;

            DevicesChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var device = new CombatLRDevice
        {
            DeviceId = deviceId,
            IpAddress = remoteAddress.ToString(),
            TeamId = teamId,
            PlayerId = playerId,
            FriendlyFire = friendlyFire,
            FtpMode = ftpMode,
            State = state,
            ProtocolVersion = version,
            PlanVersion = planVersion,
            PlanName = planName,
            LastSeen = DateTimeOffset.UtcNow,
            IsOnline = true
        };

        if (_devices.TryAdd(
                device.DeviceId,
                device))
        {
            DevicesChanged?.Invoke(
                this,
                EventArgs.Empty);
        }
    }

    private void CheckOfflineDevices()
    {
        DateTimeOffset cutoff =
            DateTimeOffset.UtcNow.AddMilliseconds(
                -(DiscoveryIntervalMilliseconds * DiscoveryMissLimit));

        foreach (var device in _devices.Values)
        {
            if (device.IsOnline &&
                !_activeFtpUploads.ContainsKey(device.DeviceId) &&
                device.LastSeen <= cutoff)
            {
                device.IsOnline = false;
            }
        }
    }

#pragma warning disable SYSLIB0014
    public async Task<bool> UploadProjectFileAsync(
        CombatLRDevice device,
        string localFilePath,
        string remoteFileName,
        string username,
        string password,
        CancellationToken cancellationToken = default,
        IProgress<FtpTransferProgress>? progress = null)
    {
        if (!File.Exists(localFilePath))
            return false;

        var fileInfo = new FileInfo(localFilePath);
        await using var source = new FileStream(
            localFilePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4 * 1024,
            useAsync: true);

        return await UploadProjectFileAsync(
            device,
            source,
            fileInfo.Length,
            remoteFileName,
            username,
            password,
            cancellationToken,
            progress);
    }

    /// <summary>
    /// Uploads a caller-provided stream over FTP. The caller retains ownership
    /// of the source stream; this supports Android SAF documents without
    /// converting them to filesystem paths.
    /// </summary>
    public async Task<bool> UploadProjectFileAsync(
        CombatLRDevice device,
        Stream sourceStream,
        long totalBytes,
        string remoteFileName,
        string username,
        string password,
        CancellationToken cancellationToken = default,
        IProgress<FtpTransferProgress>? progress = null)
    {
        if (!device.IsOnline ||
            !device.FtpMode ||
            string.IsNullOrWhiteSpace(device.IpAddress) ||
            sourceStream is null ||
            !sourceStream.CanRead ||
            totalBytes < 0 ||
            string.IsNullOrWhiteSpace(username))
        {
            return false;
        }

        FtpWebRequest? request = null;
        long bytesTransferred = 0;

        // FTP handling can temporarily stop the ESP32's UDP discovery updates.
        // Keep the device online while this upload is in progress.
        _activeFtpUploads.TryAdd(device.DeviceId, 0);

        try
        {
            request =
                (FtpWebRequest)WebRequest.Create(
                    new Uri($"ftp://{device.IpAddress}:{FtpPort}/{Uri.EscapeDataString(remoteFileName)}"));

            request.Method = WebRequestMethods.Ftp.UploadFile;
            request.Credentials = new NetworkCredential(username, password);
            request.UseBinary = true;
            request.KeepAlive = false;
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;
            request.ContentLength = totalBytes;

            // FtpWebRequest's timeout properties do not reliably bound its
            // asynchronous operations. Abort the underlying request whenever
            // the caller cancels or one network operation takes too long.
            using var networkCts =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var abortRegistration =
                networkCts.Token.Register(request.Abort);

            byte[] buffer = new byte[4 * 1024];

            // Progress<T> may marshal each report onto the UI thread. Avoid
            // flooding the UI with one notification for every 4 KB chunk.
            const long progressReportIntervalMilliseconds = 100;
            long lastProgressReport = Environment.TickCount64;
            long lastReportedBytes = 0;

            progress?.Report(new FtpTransferProgress
            {
                FileName = remoteFileName,
                BytesTransferred = 0,
                TotalBytes = totalBytes
            });

            await using (Stream requestStream = await GetRequestStreamWithTimeoutAsync(
                             request,
                             networkCts))
            {
                int bytesRead;
                while ((bytesRead = await sourceStream.ReadAsync(
                           buffer.AsMemory(0, buffer.Length),
                           cancellationToken)) > 0)
                {
                    // Apply the timeout to the network write, not to reading
                    // the local/SAF source stream.
                    networkCts.CancelAfter(TimeSpan.FromSeconds(15));
                    await requestStream.WriteAsync(
                        buffer.AsMemory(0, bytesRead),
                        networkCts.Token);
                    networkCts.CancelAfter(Timeout.InfiniteTimeSpan);

                    bytesTransferred += bytesRead;

                    long now = Environment.TickCount64;
                    if (now - lastProgressReport >= progressReportIntervalMilliseconds)
                    {
                        progress?.Report(new FtpTransferProgress
                        {
                            FileName = remoteFileName,
                            BytesTransferred = bytesTransferred,
                            TotalBytes = totalBytes
                        });

                        lastProgressReport = now;
                        lastReportedBytes = bytesTransferred;
                    }
                }
            }

            // Always publish the final byte count, even when the transfer
            // completes in less than one reporting interval.
            if (bytesTransferred != lastReportedBytes)
            {
                progress?.Report(new FtpTransferProgress
                {
                    FileName = remoteFileName,
                    BytesTransferred = bytesTransferred,
                    TotalBytes = totalBytes
                });
            }

            if (bytesTransferred != totalBytes)
            {
                Console.WriteLine(
                    $"CombatLR FTP: {remoteFileName} expected {totalBytes} bytes " +
                    $"but streamed {bytesTransferred} bytes.");
                return false;
            }

            try
            {
                networkCts.CancelAfter(TimeSpan.FromSeconds(15));
                using var response = (FtpWebResponse)await request
                    .GetResponseAsync()
                    .WaitAsync(networkCts.Token);
                networkCts.CancelAfter(Timeout.InfiniteTimeSpan);

                Console.WriteLine(
                    $"CombatLR FTP: {remoteFileName} -> {device.DeviceId}: " +
                    $"{response.StatusCode} {response.StatusDescription?.Trim()}");

                bool success =
                    (int)response.StatusCode >= 200 &&
                    (int)response.StatusCode < 300;

                if (success)
                {
                    // A successful FTP completion response confirms the device
                    // is alive; restart its discovery timeout before the next file.
                    device.LastSeen = DateTimeOffset.UtcNow;
                    device.IsOnline = true;
                }

                return success;
            }
            catch (WebException ex) when
                (bytesTransferred == totalBytes &&
                 ex.Response is null &&
                 ex.Status != WebExceptionStatus.RequestCanceled)
            {
                Console.WriteLine(
                    $"CombatLR FTP: {remoteFileName} -> {device.DeviceId}: " +
                    "transfer complete; no final FTP response received.");
                return true;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Console.WriteLine(
                $"CombatLR FTP: upload of {remoteFileName} to " +
                $"{device.DeviceId} timed out; the FTP request was aborted.");
            return false;
        }
        catch (WebException ex)
        {
            if (ex.Response is FtpWebResponse ftpResponse)
            {
                string statusDescription =
                    ftpResponse.StatusDescription?.Trim() ?? "";

                Console.WriteLine(
                    $"CombatLR FTP: upload of {remoteFileName} to " +
                    $"{device.DeviceId} failed: " +
                    $"{ftpResponse.StatusCode} {statusDescription}");

                if (ftpResponse.StatusCode == FtpStatusCode.NotLoggedIn)
                {
                    ftpResponse.Dispose();

                    throw new FtpAuthenticationException(
                        $"The FTP server rejected the login for device {device.DeviceId}. " +
                        "Check the FTP username and password.",
                        device.DeviceId,
                        remoteFileName);
                }

                ftpResponse.Dispose();
            }
            else
            {
                Console.WriteLine(
                    $"CombatLR FTP: upload of {remoteFileName} to " +
                    $"{device.DeviceId} failed: {ex.Message}");
            }

            return false;
        }
        catch (Exception ex)
        {
            Console.WriteLine(
                $"CombatLR FTP: upload of {remoteFileName} to " +
                $"{device.DeviceId} failed: {ex.Message}");
            return false;
        }
        finally
        {
            _activeFtpUploads.TryRemove(device.DeviceId, out _);
        }
    }
    private static async Task<Stream> GetRequestStreamWithTimeoutAsync(
        FtpWebRequest request,
        CancellationTokenSource networkCts)
    {
        networkCts.CancelAfter(TimeSpan.FromSeconds(15));

        try
        {
            return await request
                .GetRequestStreamAsync()
                .WaitAsync(networkCts.Token);
        }
        finally
        {
            networkCts.CancelAfter(Timeout.InfiniteTimeSpan);
        }
    }

#pragma warning restore SYSLIB0014

    public async ValueTask DisposeAsync()
    {
        await StopDiscoveryAsync();
    }
}

public sealed class DiscoveryMessage
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "";

    [JsonPropertyName("version")]
    public int Version { get; init; }
}

public sealed class SetTeamCommand
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "";

    [JsonPropertyName("version")]
    public int Version { get; init; }

    [JsonPropertyName("sequence")]
    public int Sequence { get; init; }

    [JsonPropertyName("teamId")]
    public int TeamId { get; init; }
}

public sealed class SetPlayerCommand
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "";

    [JsonPropertyName("version")]
    public int Version { get; init; }

    [JsonPropertyName("sequence")]
    public int Sequence { get; init; }

    [JsonPropertyName("playerId")]
    public int PlayerId { get; init; }
}

public sealed class SetFriendlyFireCommand
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "";

    [JsonPropertyName("version")]
    public int Version { get; init; }

    [JsonPropertyName("sequence")]
    public int Sequence { get; init; }

    [JsonPropertyName("friendlyFire")]
    public bool FriendlyFire { get; init; }
}

public sealed class RefreshGameplanCommand
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "";

    [JsonPropertyName("version")]
    public int Version { get; init; }

    [JsonPropertyName("sequence")]
    public int Sequence { get; init; }
}

internal sealed class CombatLRAckEnvelope
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "";

    [JsonPropertyName("version")]
    public int Version { get; init; }

    [JsonPropertyName("sequence")]
    public int Sequence { get; init; }

    [JsonPropertyName("success")]
    public bool Success { get; init; }

    [JsonPropertyName("message")]
    public string Message { get; init; } = "";
}

public sealed class StartGameCommand
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "";

    [JsonPropertyName("version")]
    public int Version { get; init; }

    [JsonPropertyName("sequence")]
    public int Sequence { get; init; }

    [JsonPropertyName("gameStart")]
    public string GameStart { get; init; } = "";
}

public sealed class StartGameResult
{
    public StartGameResult(
        string gameStart,
        IReadOnlyList<CombatLRDevice> successfulDevices,
        IReadOnlyList<CombatLRDevice> failedDevices)
    {
        GameStart = gameStart;
        SuccessfulDevices = successfulDevices;
        FailedDevices = failedDevices;
    }

    public string GameStart { get; }
    public IReadOnlyList<CombatLRDevice> SuccessfulDevices { get; }
    public IReadOnlyList<CombatLRDevice> FailedDevices { get; }

    public bool AllSucceeded =>
        FailedDevices.Count == 0 &&
        SuccessfulDevices.Count > 0;
}

public sealed class CombatLRAck
{
    public int Sequence { get; init; }
    public bool Success { get; init; }
    public string Message { get; init; } = "";
}

public sealed class CombatLRDevice : INotifyPropertyChanged
{
    private string _ipAddress = "";
    private int _teamId;
    private int _playerId;
    private bool _friendlyFire;
    private bool _ftpMode;
    private bool _isDuplicatePlayerId;
    private string _state = "";
    private int _protocolVersion;
    private int _planVersion;
    private string _planName = "";
    private string _currentPlanName = "";
    private int _currentPlanVersion = -1;
    private DateTimeOffset _lastSeen;
    private bool _isOnline = true;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Type { get; init; } = "";

    public int Version { get; init; }

    [JsonIgnore]
    public int ProtocolVersion
    {
        get => _protocolVersion;
        set => SetField(ref _protocolVersion, value);
    }

    public int PlanVersion
    {
        get => _planVersion;
        set
        {
            if (SetField(ref _planVersion, value))
                NotifyPlanStatusChanged();
        }
    }

    public string PlanName
    {
        get => _planName;
        set
        {
            if (SetField(ref _planName, value))
                NotifyPlanStatusChanged();
        }
    }

    [JsonIgnore]
    public bool IsUsingCurrentPlan =>
        IsOnline &&
        !string.IsNullOrWhiteSpace(_currentPlanName) &&
        string.Equals(PlanName, _currentPlanName, StringComparison.OrdinalIgnoreCase) &&
        PlanVersion == _currentPlanVersion;

    [JsonIgnore]
    public Color PlanHighlightStroke =>
        IsOnline && !IsUsingCurrentPlan
            ? Color.FromArgb("#D32F2F")
            : Color.FromArgb("#808080");

    [JsonIgnore]
    public double PlanHighlightStrokeThickness =>
        IsOnline && !IsUsingCurrentPlan ? 6 : 1;

    [JsonIgnore]
    public string PlanStatusText =>
        !IsOnline
            ? "NOT VERIFIED (OFFLINE)"
            : IsUsingCurrentPlan
                ? "CURRENT PLAN"
                : "PLAN MISMATCH";

    [JsonIgnore]
    public Color PlanStatusTextColor =>
        !IsOnline
            ? Color.FromArgb("#777777")
            : IsUsingCurrentPlan
                ? Color.FromArgb("#1B5E20")
                : Color.FromArgb("#D32F2F");

    public void SetCurrentGamePlan(string? planName, int planVersion)
    {
        _currentPlanName = planName ?? string.Empty;
        _currentPlanVersion = planVersion;
        NotifyPlanStatusChanged();
    }

    private void NotifyPlanStatusChanged()
    {
        OnPropertyChanged(nameof(IsUsingCurrentPlan));
        OnPropertyChanged(nameof(PlanHighlightStroke));
        OnPropertyChanged(nameof(PlanHighlightStrokeThickness));
        OnPropertyChanged(nameof(PlanStatusText));
        OnPropertyChanged(nameof(PlanStatusTextColor));
    }

    public string DeviceId { get; init; } = "";

    [JsonIgnore]
    public string IpAddress
    {
        get => _ipAddress;
        set => SetField(ref _ipAddress, value);
    }

    public int TeamId
    {
        get => _teamId;
        set
        {
            if (SetField(ref _teamId, value))
            {
                OnPropertyChanged(nameof(TeamName));
                OnPropertyChanged(nameof(TeamBackgroundColor));
                OnPropertyChanged(nameof(TeamTextColor));
            }
        }
    }

    [JsonIgnore]
    public string TeamName =>
        TeamId switch
        {
            0 => "Red",
            1 => "Blue",
            2 => "Yellow",
            3 => "Green",
            _ => ""
        };

    public int PlayerId
    {
        get => _playerId;
        set => SetField(ref _playerId, value);
    }

    public bool FriendlyFire
    {
        get => _friendlyFire;
        set
        {
            if (SetField(ref _friendlyFire, value))
                OnPropertyChanged(nameof(FriendlyFireIcon));
        }
    }

    [JsonIgnore]
    public string FriendlyFireIcon =>
        FriendlyFire
            ? "friendly_fire_on.png"
            : "friendly_fire_off.png";

    public bool FtpMode
    {
        get => _ftpMode;
        set
        {
            if (SetField(ref _ftpMode, value))
            {
                OnPropertyChanged(nameof(DisplayState));
                OnPropertyChanged(nameof(DisplayStateTextColor));
                OnPropertyChanged(nameof(PlayerControlsEnabled));
                OnPropertyChanged(nameof(FriendlyFireButtonEnabled));
                OnPropertyChanged(nameof(FriendlyFireButtonOpacity));
                OnPropertyChanged(nameof(TeamBackgroundColor));
                OnPropertyChanged(nameof(TeamTextColor));
            }
        }
    }

    [JsonIgnore]
    public bool IsDuplicatePlayerId
    {
        get => _isDuplicatePlayerId;
        set
        {
            if (SetField(ref _isDuplicatePlayerId, value))
            {
                OnPropertyChanged(nameof(PlayerIdBackgroundColor));
                OnPropertyChanged(nameof(PlayerIdTextColor));
            }
        }
    }

    [JsonIgnore]
    public Color PlayerIdBackgroundColor =>
        IsDuplicatePlayerId
            ? Color.FromArgb("#FFCDD2")
            : Colors.White;

    [JsonIgnore]
    public Color PlayerIdTextColor =>
        IsDuplicatePlayerId
            ? Color.FromArgb("#B00020")
            : Colors.Black;

    public string State
    {
        get => _state;
        set
        {
            if (SetField(ref _state, value))
                OnPropertyChanged(nameof(DisplayState));
        }
    }

    [JsonIgnore]
    public DateTimeOffset LastSeen
    {
        get => _lastSeen;
        set => SetField(ref _lastSeen, value);
    }

    [JsonIgnore]
    public bool IsOnline
    {
        get => _isOnline;
        set
        {
            if (SetField(ref _isOnline, value))
            {
                OnPropertyChanged(nameof(TeamBackgroundColor));
                OnPropertyChanged(nameof(TeamTextColor));
                OnPropertyChanged(nameof(FriendlyFireButtonEnabled));
                OnPropertyChanged(nameof(FriendlyFireButtonOpacity));
                OnPropertyChanged(nameof(PlayerControlsEnabled));
                OnPropertyChanged(nameof(DisplayState));
                OnPropertyChanged(nameof(DisplayStateTextColor));
                OnPropertyChanged(nameof(IsUsingCurrentPlan));
                OnPropertyChanged(nameof(PlanHighlightStroke));
                OnPropertyChanged(nameof(PlanHighlightStrokeThickness));
                OnPropertyChanged(nameof(PlanStatusText));
                OnPropertyChanged(nameof(PlanStatusTextColor));
            }
        }
    }

    [JsonIgnore]
    public bool FriendlyFireButtonEnabled =>
        PlayerControlsEnabled;

    [JsonIgnore]
    public bool PlayerControlsEnabled =>
        IsOnline && !FtpMode;

    [JsonIgnore]
    public double FriendlyFireButtonOpacity =>
        PlayerControlsEnabled ? 1.0 : 0.35;

    [JsonIgnore]
    public string DisplayState =>
        !IsOnline ? "OFFLINE" : FtpMode ? "FTP MODE!" : State;

    [JsonIgnore]
    public Color DisplayStateTextColor =>
        IsOnline && FtpMode
            ? Color.FromArgb("#D32F2F")
            : TeamTextColor;

    [JsonIgnore]
    public Color TeamBackgroundColor =>
        !IsOnline || FtpMode
            ? Color.FromArgb("#E0E0E0")
            : TeamId switch
        {
            0 => Color.FromArgb("#FFCDD2"), // Red
            1 => Color.FromArgb("#BBDEFB"), // Blue
            2 => Color.FromArgb("#FFF9C4"), // Yellow
            3 => Color.FromArgb("#C8E6C9"), // Green
            _ => Colors.LightGray
        };

    [JsonIgnore]
    public Color TeamTextColor =>
        !IsOnline || FtpMode
            ? Color.FromArgb("#777777")
            : TeamId switch
        {
            0 => Color.FromArgb("#8B0000"), // Red
            1 => Color.FromArgb("#003C8F"), // Blue
            2 => Color.FromArgb("#5D5200"), // Yellow
            3 => Color.FromArgb("#1B5E20"), // Green
            _ => Colors.Black
        };

    public void Update(
        string ipAddress,
        int teamId,
        int playerId,
        bool friendlyFire,
        bool ftpMode,
        string state,
        int protocolVersion,
        int planVersion = 0,
        string planName = "")
    {
        IpAddress = ipAddress;
        TeamId = teamId;
        PlayerId = playerId;
        FriendlyFire = friendlyFire;
        FtpMode = ftpMode;
        State = state;
        ProtocolVersion = protocolVersion;
        PlanVersion = planVersion;
        PlanName = planName;
        LastSeen = DateTimeOffset.UtcNow;
    }

    private bool SetField<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(
                field,
                value))
        {
            return false;
        }

        field = value;

        OnPropertyChanged(propertyName);

        return true;
    }

    private void OnPropertyChanged(
        string? propertyName)
    {
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(propertyName));
    }
}