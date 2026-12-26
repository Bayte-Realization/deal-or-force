// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using DealOrForce.Rooms;

var builder = WebApplication.CreateSlimBuilder(args);
int ReadLimit(string key, int fallback, int low, int high) =>
    int.TryParse(Environment.GetEnvironmentVariable(key), out int value) && value >= low && value <= high
        ? value : fallback;
int port = ReadLimit("DOF_RELAY_PORT", 7271, 1024, 65535);
int maxRooms = ReadLimit("DOF_RELAY_MAX_ROOMS", 32, 1, 512);
// TLS terminates at the operator's reverse proxy. The game accepts plain ws:// only on literal loopback.
builder.WebHost.ConfigureKestrel(server =>
{
    server.AddServerHeader = false;
    server.Listen(IPAddress.Loopback, port);
    server.Limits.MaxConcurrentConnections = maxRooms * (RoomWire.MaxGuests + 1) + 32;
    server.Limits.MaxConcurrentUpgradedConnections = maxRooms * (RoomWire.MaxGuests + 1) + 16;
    server.Limits.MaxRequestBodySize = 0;
});
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options => options.SingleLine = true);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddTokenBucketLimiter("handshakes", limit =>
    {
        limit.TokenLimit = 80;
        limit.TokensPerPeriod = 15;
        limit.ReplenishmentPeriod = TimeSpan.FromSeconds(1);
        limit.QueueLimit = 0;
        limit.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
    });
});
var app = builder.Build();
app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(15), KeepAliveTimeout = TimeSpan.FromSeconds(20)
});
app.UseRateLimiter();
var session = new RelaySession(new RelayDirectory(maxRooms));
app.MapGet("/health", () => Results.Text("ok"));
app.MapGet(RoomWire.Path, session.Handle).RequireRateLimiting("handshakes");
await app.RunAsync();
