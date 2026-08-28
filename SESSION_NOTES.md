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
server. Not yet exercised at this point in the session: character creation, world entry,
and anything past character select - `Gamesystem/Character/CharacterCreate.cs` and most of
gameplay (`_Todo/` folder) were already very incomplete in the original 2011 project before
this session and weren't touched. (Both creation and, as it turned out, world entry itself
got validated later the same day - see the sections below.)

## Character creation, fixed and validated end-to-end (2026-08-25, later same day)

Same session, continued: tackled the "not yet exercised" item above. Real fields for the
CHARACTER_SELECTION_ACTION (`0x7007`/`0xB007`) Create request/response aren't in RSBot's
source at all (RSBot never implements character creation - it's a farming bot that assumes
characters already exist) - sourced from `raw.githubusercontent.com/wiki/
DummkopfOfHachtenduden/SilkroadDoc/AGENT_CHARACTER_SELECTION_ACTION.md`'s raw markdown
instead (same "prefer raw over rendered" lesson as the shard-list/character-list fixes).
Also added the matching client-side Create request to MYBot's own `MYBot.Network.Agent`
library (it only had List before) so this could actually be tested live, not just read-
reviewed - see MYBot's own `NOTES.md` (2026-08-25, later entry) for that side.

Real bugs found and fixed in `Gamesystem/Character/Creation.cs` (`CharacterCreate()`/
`CharacterCheck()`) and `_Todo/Packet/CharacterLoad.cs`:

1. **Error responses were shaped for an entirely different, older client generation.**
   `Packet.CharacterName(byte errocode)` wrote `action=4 (hardcoded, wrong for a Create
   failure), result=2, 0x10, errorCode-as-1-byte` - not the real `action, result=2,
   errorCode-as-ushort` shape this opcode family actually uses (confirmed by the same raw
   wiki page, and consistent with `ScreenSuccess()`'s already-correct `action, result=1`
   shape for the success case). Added `Packet.CharacterActionError(byte action, ushort
   errorCode)` and pointed both failure paths (duplicate name on Create, duplicate name on
   CheckName) at it with real documented error codes (`0x040D
   UIO_SMERR_NOT_ALLOWED_CHARNAME`, `0x0403 UIO_SMERR_INVALID_CHARGEN_INFO`).
2. **The character-list response (`Listening.cs`) was missing about a third of its
   per-character fields**, entirely masked in the earlier validation because the test
   account had zero characters (a byte count of `0` round-trips fine no matter what the
   per-character layout looks like). Reading RSBot's own real client-observed
   `CharacterListing.cs` handler (AGPL, facts only) - the same source MYBot's own
   character-list parser was independently built from - showed the real layout needs an
   unlabeled string between Name and Scale (nobody, including RSBot's own author, knows
   what it's for), a skill-point int, a region ushort, a last-logout-timestamp uint, and a
   guild-membership/rename-flag/academy-class group, none of which DarkEmu's 2011 layout
   ever wrote. Added all of them - the ones DarkEmu has real data for (skill points from
   the `sp` column, region packed from `xsect`/`ysect`) use it; the ones it has no data for
   at all (the unknown string, last-logout timestamp, guild/academy class) honestly write
   empty/zero rather than guess, same as MYBot's own documented policy for genuinely
   undocumented fields elsewhere in this same packet family.
3. **`European` (and the scratch position locals) were fields on `Systems`, not locals in
   `CharacterCreate()`** - `Systems` is a per-connection object, so a European character
   created first would leave `European = true` stuck for a later Chinese-character create
   attempt on the *same connection*, since a Chinese model never resets it back to `false`.
   Made them all locals.
4. **`rnd.Next(1, 3)` can only ever return 1 or 2** (`Next`'s upper bound is exclusive) - so
   every `random == 3` spawn-location branch, for both races, was permanently dead code.
   Fixed to `rnd.Next(1, 4)`.
5. **No bounds/existence check on the four client-supplied item ref IDs** before indexing
   `Data.ItemBase` (a fixed 40000-slot array of a sealed class, so an out-of-range or
   never-loaded id throws Index/NullReference) - silently caught by the outer `catch`,
   leaving the client hanging with no response at all instead of a real error. Added a
   check that sends `CharacterActionError(1, 0x0403)` and returns cleanly instead.
6. **The final stat `UPDATE` wrote `magdef` from `PhysicalDefense` instead of
   `MagicalDefense`** - copy-paste from the `phydef` line above it. Fixed.
7. **The character-count guard used `== 4`** instead of `>= 4` - harmless in practice since
   nothing else could produce 5+, but a real off-by-comparison bug.

**Validated live, end to end**, via MYBot's `ConsoleHarness agent ... --create <name>
<refObjId> <scale> <mailItemId> <pantsItemId> <bootsItemId> <weaponItemId>` (new flag,
added this session) against this server with SQL Server running: Create succeeded, the
follow-up List response decoded byte-for-byte correctly by MYBot's independent parser
(every field checked by hand against the raw bytes - region packing, item/mastery
side-effects from the weapon choice, all of it), and the DB row had the right stats,
position, items, and masteries (`magdef` and `phydef` now genuinely different values,
confirming fix #6). A second character created with `--list-only` (so it was never
joined) stayed correct in the DB indefinitely - see the next paragraph for why that
distinction mattered.

## World entry: actually works end-to-end (correction to the paragraph above, same day)

The first pass at this wrote up "joining a freshly created character corrupts its own
stats" as a real, separately-scoped world-entry bug (`CHARACTER_SELECTION_JOIN` succeeded,
then `GameServer`'s console logged `Player Data Load Error
System.NullReferenceException ... at Systems.PlayerDataLoad() in
_Todo\Character\CharacterLoading.cs:line 489`, followed by an auto-logoff that saved the
half-initialized character back over the good DB row). That diagnosis was wrong - it was a
bug in the test, not the server. `PlayerDataLoad()` line 489 does
`Data.ObjectBase[Character.Information.Model].Race` with no null check; `Data.ObjectBase`
is a fixed 40000-slot array of a sealed class (unloaded slots are `null`), and the test
character's model (`refObjId=1`, picked arbitrarily) was never a real, loaded character
model - real ones are specific per-class entries like `CHAR_CH_MAN_WARRIOR` (id `1919`),
the Chinese-side equivalent of the European `14715-14745` range `CharacterCreate()` already
special-cases. Retested with a real model id and a matching weapon (sword → Warrior) and
the *entire* pipeline completed successfully: create → list → join → `CHAR_DATA_END`
(`0x34A6`) → `GAME_READY`, with the character's DB row reading back correct in every field
afterward (not zeroed). **This is the first time this whole project (DarkEmu or MYBot) has
ever confirmed world entry working end-to-end against a real server** - MYBot's own
`NOTES.md` had flagged `CHAR_DATA_END`'s payload as genuinely undocumented and unreachable
without a real capture; this run produced exactly that capture.

The real, narrower bug: `CharacterCreate()` validated the four client-sent item ids (see
fix #5 above) but never validated the character model the same way, so a bad/unloaded
model id could still be persisted and would crash `PlayerDataLoad()` - and corrupt that
character - the first time anyone tried to join it, rather than failing cleanly at
creation time. Fixed the same way as the item check: reject with
`CharacterActionError(1, 0x0403)` if `NewCharacterModel` is out of range or unloaded in
`Data.ObjectBase`. Retested the original bad-model input after the fix: clean error
response (`action=1, result=2, errorCode=0x0403`), no character created, nothing to
corrupt later.

## Formed-party matching/listening: two real bugs found and fixed (2026-08-27)

Found while live-testing MYBot's own newly-built formed-party feature (`PARTY_MATCHING_*`,
`0x7069`-`0x706D`/`0x306E`) against this server - see MYBot's own `NOTES.md`/`FORMED_PARTY_PLAN.md`
(2026-08-27) for the full live-testing narrative from that side. Both fixes are narrow and
preserve the original code's intent rather than inventing new behavior.

1. **`JoinFormedRequest()` (`Gamesystem/PartyPackets/JoinPackets.cs`) crashed on any non-guilded
   requester**, blocking the entire join flow outright (the party leader never received the
   incoming-join notification at all). Checked `requesting.Network.Guild != null` before reading
   `.Name` - but `Network.Guild` is never actually null (confirmed from the sibling
   `Party_DataMember`/`Party_Data` builders in `PartyPackets/PartyDataPackets.cs`, which correctly
   check `.Guild.Name != null` instead). Fixed to match that same, already-correct pattern.
2. **`FormedResponse()`'s decline branch (`Gamesystem/Party/Join.cs`) always crashed too** - the
   whole method is guarded by `sys.Character.Network.Party == null` further up, but the decline
   branch then unconditionally reads `sys.Character.Network.Party.Members.Count` regardless,
   guaranteeing a `NullReferenceException` on every single decline. Fixed with a minimal added
   null check (`sys.Character.Network.Party == null || ...`). **Not fully fixed**: even past the
   crash, neither branch actually notifies the requester of anything - real, deeper gap, left
   alone since no available source describes what a real decline response should contain, and
   inventing one would go beyond "fix the crash".

## `LeaveParty()`: collection-modified-during-enumeration crash on a 2-member party (2026-08-28)

Found while live-testing MYBot's own newly-built party-member-display UI (`PartyMembersPage`) -
see MYBot's own `NOTES.md`/`PARTY_MEMBERS_PLAN.md` (2026-08-28) for the full live-testing
narrative from that side.

**Bug**: `LeaveParty()` (`Gamesystem/Party/Deletion.cs`), leader-leaves branch, does
`foreach (int partymembers in Character.Network.Party.Members)` and, inside the loop's
`Members.Count == 1` branch, calls `partymember.Character.Network.Party.Members.Remove(...)`.
Since every party member's own `Character.Network.Party` points to the *same shared* `party`
object, this mutates the exact `List<int>` the outer `foreach` is enumerating -
`System.InvalidOperationException: Collection was modified; enumeration operation may not
execute`, thrown from the `foreach` statement itself. Only reachable when a 2-member party's
leader explicitly leaves (`PARTY_LEAVE`, not a disconnect): the leader removes itself from
`Members` first, leaving `Count == 1` for the one remaining member, which is exactly the branch
that mutates the list mid-enumeration. A 3+-member leave never hits it - that case takes the
sibling "reassign leader" branch instead, which only reads `Members[0]`, never mutates.

**Fix**: iterate a snapshot copy instead of the live list -
`Character.Network.Party.Members.ToList()` in the `foreach`. Minimal, preserves the original
loop's intent exactly (every member still gets the same packets in the same order), just no
longer aliases the list being mutated inside the loop body. `System.Linq` was already imported in
this file.

**Not touched, worth flagging if this file gets revisited**: the sibling non-leader-leave branch
(further down the same method) has an outwardly similar-looking
`partym.Character.Network.Party.Members.Remove(Character.Information.UniqueID)` call inside its
own `foreach (int partymember in Character.Network.Party.Members)` - but the leaving member's own
id was already removed from that same shared list earlier in the method (before this loop even
starts), so this second removal is a no-op (`List<T>.Remove` on an absent item doesn't touch the
list's version counter) and doesn't crash. Left alone since it isn't observably broken, but it's
fragile in the same family as the bug above - a future change to the removal order here could
silently reintroduce the same crash.

## Test data

Three test SQL Server accounts exist for this: `test`/`test123`, `test2`/`test123`,
`test3`/`test123` (plaintext in the DB, as this whole schema expects) - `test2`/`test3` were
added 2026-08-27 for casual-party/formed-party live tests that need multiple simultaneous
sessions (this server only allows one active session per account). The `online` flag on these
rows needs resetting to `0` between test runs if a previous run didn't clean up:

```sql
UPDATE users SET online = 0 WHERE id IN ('test', 'test2', 'test3');
```

Each account is kept at zero characters between sessions (delete from `char_items`,
`mastery`, `character_rev`, then `character`, all keyed by the test account/character, if
a run leaves any behind) - `CharacterCreate()`'s 4-character cap and the "does this
round-trip with an empty list" baseline both depend on starting clean.
