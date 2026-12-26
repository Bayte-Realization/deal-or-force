// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DealOrForce.Rooms;

static class Program
{
    static readonly IPAddress Local = IPAddress.Loopback;
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException(label);
        Console.WriteLine("PASS " + label);
    }

    static async Task Main(string[] args)
    {
        if (args.Length > 1) throw new ArgumentException("Supply a local relay executable or its .dll, or leave empty for the bundled relay.");
        string relayPath = args.Length == 0
            ? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "DealOrForce.RoomRelay.exe" : "DealOrForce.RoomRelay")
            : Path.GetFullPath(args[0]);
        if (!File.Exists(relayPath)) throw new FileNotFoundException("Missing local room server.", relayPath);
        Invitations();
        int port;
        using (var probe = new TcpListener(Local, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        bool managed = relayPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        var start = new ProcessStartInfo(managed ? "dotnet" : relayPath)
        {
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(relayPath)
        };
        if (managed) start.ArgumentList.Add(relayPath);
        start.Environment["DOF_RELAY_PORT"] = port.ToString();
        start.Environment["DOF_RELAY_MAX_ROOMS"] = "2";
        using var relay = Process.Start(start) ?? throw new Exception("Could not start the local test relay.");
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = Limit };
            await WaitFor(async () =>
            {
                if (relay.HasExited) throw new Exception("Local relay exited.");
                try { return await http.GetStringAsync($"http://127.0.0.1:{port}/health") == "ok"; }
                catch (HttpRequestException) { return false; }
            });
            Check(RoomInvite.TryEndpoint($"ws://127.0.0.1:{port}", out var uri), "explicit local test endpoint");
            await Loopback(uri);
            await Capacity(uri);
            await Cancellation(uri);
        }
        finally
        {
            if (!relay.HasExited) relay.Kill();
            await relay.WaitForExitAsync();
        }
    }

    private static void Invitations()
    {
        const string code = "23456789ABCDEFGH";
        Check(RoomInvite.Code("2345-6789-abcd-efgh") == code, "human-friendly invitation");
        Check(RoomInvite.Code("23456789ABC") == "" && RoomInvite.Code("23456789AB0DEFGH") == "", "no partial or ambiguous codes");
        Check(RoomInvite.TryEndpoint("rooms.example.org", out var uri) && uri.Scheme == "wss", "TLS default");
        var link = RoomInvite.CopyText(uri, code);
        Check(RoomInvite.TrySplit(link, out var host, out var restored) && host == uri && code == restored &&
            !host.AbsoluteUri.Contains(code), "copy, paste and separate endpoint from the code");
        foreach (var value in new[] { "ws://rooms.example.org", "https://example.org", "wss://user@example.org",
                 "wss://rooms.example.org/?code=123", "wss://rooms.example.org/#secret", "wss://rooms.example.org/other" })
            Check(!RoomInvite.TryEndpoint(value, out _), "reject unsuitable relay address");
    }

    static async Task<RoomLink> Open(Uri endpoint, int hostPort, string code = "", RoomState expected = RoomState.Ready)
    {
        var link = new RoomLink(endpoint, hostPort, code);
        try
        {
            await WaitFor(() => Task.FromResult(link.State != RoomState.Connecting));
            Check(link.State == expected, $"room state {expected}, observed {link.State}");
            return link;
        }
        catch { link.Dispose(); throw; }
    }

    static UdpClient Game() => new(new IPEndPoint(Local, 0));
    static int Port(UdpClient game) => ((IPEndPoint)game.Client.LocalEndPoint).Port;

    private static async Task Loopback(Uri endpoint)
    {
        using var host = Game();
        using var owner = await Open(endpoint, Port(host));
        using var a = Game();
        using var b = Game();
        using var first = await Open(endpoint, 0, owner.Code);
        using var second = await Open(endpoint, 0, owner.Code);
        var aEndpoint = await Ping(host, a, first.GuestPort, new byte[] { 1, 2, 0, 3 });
        var bEndpoint = await Ping(host, b, second.GuestPort, new byte[] { 4, 5, 6, 0 });
        Check(aEndpoint.Port != bEndpoint.Port, "distinct guests have distinct ENet endpoints");
        using var anotherGame = Game();
        using var anotherHost = await Open(endpoint, Port(anotherGame));
        using var otherGuest = await Open(endpoint, 0, anotherHost.Code);
        using var third = Game();
        var thirdEndpoint = await Ping(anotherGame, third, otherGuest.GuestPort, new byte[] { 8, 9 });
        Check(host.Available == 0 && a.Available == 0 && b.Available == 0, "room and guest isolation");
        first.Dispose();
        await first.Completion.WaitAsync(Limit);
        using var again = await Open(endpoint, 0, owner.Code);
        using var returned = Game();
        var max = new byte[RoomWire.MaxDatagram];
        for (int i = 0; i < max.Length; i++) max[i] = (byte)i;
        await Ping(host, returned, again.GuestPort, max);
        await Ping(host, b, second.GuestPort, new byte[] { 7 });
        owner.Dispose();
        await Task.WhenAll(owner.Completion, second.Completion, again.Completion).WaitAsync(Limit);
        Check(second.State == RoomState.Closed && again.State == RoomState.Closed, "host closing drops every guest");
        using var expired = await Open(endpoint, 0, owner.Code, RoomState.Missing);
        Check(anotherHost.State == RoomState.Ready && otherGuest.State == RoomState.Ready,
            "closing one campaign leaves another running");
        await Ping(anotherGame, third, otherGuest.GuestPort, new byte[] { 10 });
        anotherHost.Dispose();
        await Task.WhenAll(anotherHost.Completion, otherGuest.Completion).WaitAsync(Limit);
    }

    private static async Task<IPEndPoint> Ping(UdpClient host, UdpClient guest, int localPort, byte[] payload)
    {
        using var cancel = new CancellationTokenSource(Limit);
        await guest.SendAsync(payload, new IPEndPoint(Local, localPort), cancel.Token);
        var incoming = await host.ReceiveAsync(cancel.Token);
        Check(incoming.Buffer.SequenceEqual(payload), "unchanged guest datagram");
        Array.Reverse(payload);
        await host.SendAsync(payload, incoming.RemoteEndPoint, cancel.Token);
        var reply = await guest.ReceiveAsync(cancel.Token);
        Check(reply.Buffer.SequenceEqual(payload) && reply.RemoteEndPoint.Port == localPort, "reply to correct guest");
        return incoming.RemoteEndPoint;
    }

    private static async Task Capacity(Uri endpoint)
    {
        using var host = Game();
        using var owner = await Open(endpoint, Port(host));
        using var second = await Open(endpoint, Port(host));
        using var third = await Open(endpoint, Port(host), expected: RoomState.Busy);
        var links = new List<RoomLink>();
        try
        {
            for (int i = 0; i < RoomWire.MaxGuests; i++) links.Add(await Open(endpoint, 0, owner.Code));
            using var extra = await Open(endpoint, 0, owner.Code, RoomState.Full);
        }
        finally
        {
            foreach (var link in links) link.Dispose();
            owner.Dispose();
            second.Dispose();
            await Task.WhenAll(links.Append(owner).Append(second).Select(l => l.Completion)).WaitAsync(Limit);
        }
    }

    private static async Task Cancellation(Uri endpoint)
    {
        using var game = Game();
        using var link = new RoomLink(endpoint, Port(game));
        link.Dispose();
        link.Dispose();
        await link.Completion.WaitAsync(Limit);
        Check(link.State == RoomState.Closed, "cancelling while connecting does not leave a worker running");
    }

    static async Task WaitFor(Func<Task<bool>> condition)
    {
        var wait = Stopwatch.StartNew();
        while (!await condition())
        {
            if (wait.Elapsed >= Limit) throw new TimeoutException();
            await Task.Delay(20);
        }
    }
}
