# Deal or Force private rooms

One trusted relay can serve multiple hosts. Guests need the game and a private invitation. There is no public directory or built-in public hostname. Direct LAN games still work without this service.

## Local check

Unpack the complete x64 server bundle in a fresh directory. It contains its own .NET runtime. For Windows run `RoomRelayTests.exe` from a terminal. For Linux with glibc run `./RoomRelayTests`. The test creates a short-lived server on loopback, checks isolated rooms, routing, capacity and cancellation, and exits with status 0 on success. It requires no domain. Use the same binary for the operating system where you plan to run the relay.

Launch `Run-Rooms.cmd` on Windows or `./DealOrForce.RoomRelay` on Linux. Check for `ok` at `http://127.0.0.1:7271/health`. On this same computer, choose Multiplayer → Invitation and enter `ws://127.0.0.1:7271`. Press Ctrl+C to stop the server. Each device has its own loopback address.

## Internet play

1. Set DNS for a hostname you control. Place a WebSocket-capable reverse proxy with a valid TLS certificate on the same machine as the relay. Keep port 7271 private.
2. On Linux, put the extracted contents in a new, administrator-owned `/opt/dof-rooms` directory. Grant the service read and execute access. Check both executables. To run under systemd, review `deploy/dof-rooms.service`, copy it to `/etc/systemd/system/`, then run `systemctl daemon-reload` and `systemctl enable --now dof-rooms` as administrator. Check `systemctl status dof-rooms` and the loopback health URL.
3. Replace the sample name in `deploy/Caddyfile.example` and merge the block into your own Caddy configuration. Validate before reloading. Default public HTTPS setup usually needs TCP 80 and 443. Only the exact WebSocket path `/dof/rooms` should be forwarded. The sample leaves health checks local. Caddy is a separate operator dependency.
4. The host enters the bare domain in the room tab, creates a lobby and copies the invitation. A guest pastes the entire invitation, verifies the destination and joins. Try two independent networks with the same game and mods. Check seating, pause, resume and campaign progress. Save before restarting the relay.

The server reads `DOF_RELAY_PORT` (1024–65535, default 7271) and `DOF_RELAY_MAX_ROOMS` (1–512, default 32). Match the port at the proxy. The game optionally reads `DOF_ROOM_ENDPOINT`. Each room has one host and up to eight guest connections. The scenario can further limit seats. Rooms end on host disconnect. The host remains authoritative. Share the temporary invitation only with trusted players. Never put it in a query parameter or diagnostic log.

Public connections use WSS. TLS terminates at the proxy. The operator can inspect relayed traffic. Select a trusted server, avoid logging payloads and plan rate limits and capacity before opening public access. A browser request is not a room handshake. The game uses the `dof.enet.v1` subprotocol. Local checks do not test public TLS, a mobile network or cross-platform play.

## Rebuild from source

The bundle includes the relay, test project and shared transport sources under `Source/`. With .NET 10 SDK and the platform runtime packs, start in that directory. Use `win-x64` instead of `linux-x64` for Windows.

```sh
dotnet publish Tools/RoomRelay/RoomRelay.csproj -c Release -r linux-x64 --self-contained true -p:UseAppHost=true -o out/server
dotnet publish Tools/RoomRelayTests/RoomRelayTests.csproj -c Release -r linux-x64 --self-contained true -p:UseAppHost=true -o out/check
./out/check/RoomRelayTests ./out/server/DealOrForce.RoomRelay
```

[Proxy reference](https://caddyserver.com/docs/caddyfile/directives/reverse_proxy) · [HTTPS](https://caddyserver.com/docs/automatic-https) · [Service settings](https://www.freedesktop.org/software/systemd/man/latest/systemd.exec.html)
