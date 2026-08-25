# Session notes

Fork of [CarlosX/DarkEmu](https://github.com/CarlosX/DarkEmu) (GPLv2), a ~2011-era Silkroad
Online server emulator. **Purpose here: a private, fully-controlled test server** used to
validate [MYBot](https://github.com/AlaaEldinTarek/MYBot)'s from-scratch protocol
implementation against a real, DB-backed server without touching any real account/production
server. Kept as a separate repo from MYBot deliberately — MYBot is MIT-licensed specifically
so it can be sold closed-source, and this project's GPLv2 code must never end up in that
repo. See MYBot's `NOTES.md` (2026-08-25 entry) for the full narrative of *why* this exists
and what it proved; this file documents the *how* — the actual fixes made to get this
codebase working, for whoever (human or a future Claude session) needs to pick this back up.

## Build

Two separate old-style .NET Framework solutions, MSBuild only (never `dotnet build` —
`dotnet restore`/`dotnet add` are fine for anything that needs them):

```
"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe" src\Loginserver.sln /p:Configuration=Debug /p:Platform="Any CPU"
"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe" src\GameServer.sln /p:Configuration=Debug /p:Platform="Any CPU"
```

Both projects originally targeted `.NETFramework v4.0` (no dev pack installed for that on a
modern machine) — retargeted to `v4.8` (already installed) in both `.csproj` files. No other
build changes needed.

Outputs: `src\LoginServer\bin\Debug\DarkEmu - JoinServer.exe`,
`src\Game\obj\Debug\DarkEmu - GameServer.exe` (note: `obj\`, not `bin\`, for the GameServer -
that's just how its `.csproj` is configured, not a mistake).

## Deploying/running

Not automated (no `build.ps1` equivalent here). Each server needs its own folder with the
exe plus its data files, since the exes expect `Settings\`/`data\` etc. relative to the
current directory:

- LoginServer: exe + `src/Loginserver Data Files/Settings/` (has `GameServers.ini` listing
  the game server(s) it'll accept IPC from, `Settings.ini` for its own listen IP/port)
- GameServer: exe + `src/Gameserver Datafiles/` (`Settings/Settings.ini` — **must** set
  `[Database] connectionstring` to a real SQL Server; `data/`, `dfiles/` — the actual game
  world data: items, skills, npcs, monsters, quests, zones, shops, etc.)

Needs a real Microsoft SQL Server instance (SQL Server Express works fine) with the schema
from `src/Database Files/*.sql` (23 files, run each against a fresh `silkroad` database - no
particular order needed, they're independent `CREATE TABLE`s).

## Real bugs found and fixed this session (2026-08-25)

All of these were found by actually testing against MYBot's real (protocol-correct)
networking code, not by inspection — DarkEmu had never been validated against anything
other than the real, tolerant game client before.

### 1. No real handshake at all

`Utility/Networking.cs` (LoginServer) and `_Todo/Framework/Framework.Networking.cs`
(GameServer, a **separate, unshared** copy of the same framework) each hardcoded sending a
bare 7-byte `Option=Disable` handshake message the instant a socket connects, then trusted
whatever came back forever in plaintext. Real game clients tolerate this; any
protocol-correct library (e.g. `Silkroad.Net`, which MYBot is built on) does not — it
expects a real Diffie-Hellman key exchange and throws on anything else.

**Fix:** implemented a real handshake, independently, in both servers (they don't share this
framework, so it's duplicated by necessity) — new files `Utility/Blowfish.cs`,
`Utility/HandshakeHelpers.cs`, `Utility/Handshake.cs` (LoginServer) and their
`System/*.cs` twins (GameServer). Standard textbook DH (modular exponentiation, a
derived-then-transformed Blowfish session key, mutual challenge/response) — the algorithm
and wire shape were learned by reading Silkroad.Net's own (MIT) implementation, not copied;
Blowfish itself is the standard 1993 public cipher with its standard published constants.
Deliberately only ever advertises the `KeyExchange` protocol option, never
`Encryption`/`Checksum` — a real client only actually encrypts a message if *both* the
wire's own encrypted-bit *and* the negotiated `Encryption` option are set, so completing a
real handshake this way lets every other packet keep going as plain text exactly as before,
with no need to implement real per-packet encryption anywhere. `Client.HsState` (new enum
`HandshakeState`) gates normal opcode dispatch in both `Function_Select.oPCode`
(LoginServer) and `OpcodesSwitch.oPCode` (GameServer) — packets received before the
handshake completes route to `Handshake.HandlePacket` instead.

### 2. Packet-size reader didn't mask the wire "encrypted" bit

`Utility/Decode.cs` / `_Todo/Framework/Framework.Decode.cs`: `dataSize = br.ReadUInt16()`
read the raw 16-bit size field directly. Top bit is the wire encrypted-flag; Silkroad.Net
sets it on any message it declares `encrypted: true` in its own code (e.g. its `PatchRequest`)
*regardless* of whether the `Encryption` option was actually negotiated (see above - the
bytes stay plaintext, only the flag bit is set). Unmasked, such a message's length reads as
garbage and the connection just hangs waiting for bytes that already arrived.

**Fix:** `dataSize = (ushort)(br.ReadUInt16() & 0x7FFF)` in both `Decode` constructors, both
servers.

### 3. `Patch()` (LoginServer) was already broken

`Functions/Function_Patch.cs`: the real version-check logic was commented out, replaced by a
burst of arbitrary hardcoded bytes wrapped in `MASSIVE` (`0x600D`) envelopes that don't
answer what any real client parser expects.

**Fix:** replaced with an honest, minimal `SERVER_GATEWAY_PATCH_RESPONSE` (`0xA100`, single
byte `0x01` = "up to date"). This server doesn't track a real patch/file-manifest system, so
every reported version is just let through; the client's own reported version (if sent) is
still parsed and stored on `Client.Version`.

### 4. `LOGIN` (`0x6102`) reader had a phantom byte

`Functions/Function_Connect.cs` (LoginServer `Connect()`): read `locale(1) + username +
password + ukn(1, "0xff") + shardId(2)` — that `ukn` byte doesn't exist in the real wire
format (confirmed against MYBot's `LoginRequest.Build`, itself already validated against a
real server): it's `locale + username + password + shardId`, nothing extra. Removed the
stray read. (Also added a case for `0x610A`/`LOGIN2`, the "Global"-client login variant,
routed to the same `Connect()` - same fields plus a trailing channel byte this code doesn't
need to read.)

### 5. Server list response was in the old (5-byte) capacity format

`Packets/Packet_Serverlist.cs`: wrote `usedSlots(2) + maxSlots(2) + status(1)` per shard
entry - the older client-generation format. Newer ("Global"-and-up) clients expect
`status(1) + 1 unused byte` instead; the byte-count mismatch corrupted every field parsed
after it for the rest of the message. Fixed to the 2-byte form.

### 6. AGENT AUTH (`0x6103`/`0x6118`) password comparison

`System/UpdateServer.cs` (`LoginUser`): always compared the received password against the
DB's stored plaintext value via a raw SQL `WHERE password='...'` clause. Real "Global"-type
clients (and MYBot, which correctly implements this) SHA-256-hash the password before
sending AGENT_AUTH; the real "Rigid" client build sends it plaintext. A hash can never equal
the stored plaintext, so hashed logins always failed.

**Fix:** `LoginUser` now queries by username first, then compares either plaintext or
`SHA-256(stored password)` depending on a new `hashed` parameter (default `false`, so the
IPC/gateway-login call site - which is always plaintext - didn't need changing).
`_Todo/Character/CharacterLogin.cs` (`Connect()`, GameServer) passes `hashed: true` only for
opcode `0x6103` (`CLIENT_CONNECTION`) - `0x6118` (`CLIENT_CONNECTION_GLOBAL`/`AUTH_RIGID`,
the format the real "Cyper" client's "Rigid" build uses) stays plaintext, matching what was
already independently confirmed working against that real client.

## Result

With all six fixed, MYBot's full gateway (handshake → patch → shard list → login) and agent
(handshake → auth → character list) flow round-trips correctly end-to-end against this
server. Not yet exercised: character creation, world entry, and anything past character
select - `Gamesystem/Character/CharacterCreate.cs` and most of gameplay (`_Todo/` folder)
were already very incomplete in the original 2011 project before this session and weren't
touched.

## Test data

A test SQL Server account exists for this: username `test`, password `test123`
(plaintext in the DB, as this whole schema expects). The `online` flag on that row needs
resetting to `0` between test runs if a previous run didn't clean up:

```sql
UPDATE users SET online = 0 WHERE id = 'test';
```
