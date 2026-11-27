<p align="center">
  <img src="src/ChestCounter.App/Assets/logo.png" width="120" alt="Chest Counter logo">
</p>

<h1 align="center">Chest Counter</h1>

<p align="center">
  Counts every Fortnite chest <b>you</b> open or break, even after the in-game quest stops counting at 1,000.<br>
  <b><a href="../../releases/latest/download/ChestCounter.exe">⬇ Download ChestCounter.exe</a></b> · Windows 10/11 · free · nothing to install
</p>

<p align="center">
  <img src="docs/screenshot.png" width="760" alt="Chest Counter window showing a total of 1,005 chests">
</p>

Chest Counter reads the replay files Fortnite saves after each match. It counts the chests you opened
**or broke**, sorted by type: regular, rare, treasure, sprite, relic and so on. It keeps a running total
that never resets.

- **Only your chests count.** Chests your teammates open don't count, even while you spectate them.
- **Automatic.** Leave it open while you play. Each match is counted a few seconds after it ends.
- **Safe.** It never touches the running game. See [Is this allowed?](#is-this-allowed)
- **Saves disk space.** It deletes old replay files for you, and your total is kept.

---

## Setup (about 2 minutes)

### 1. Turn on replays in Fortnite

Chest Counter can only count matches that Fortnite saved as replays.

1. In Fortnite, open **Settings** (the gear icon) and go to the **Game** tab.
2. Scroll down to **Replays**.
3. Turn on recording replays for **Battle Royale**.

Do this once. It stays on.

### 2. Download the app

1. Download **[ChestCounter.exe](../../releases/latest/download/ChestCounter.exe)**. You can also open the
   [Releases page](../../releases/latest) and click `ChestCounter.exe` under **Assets**.
2. Move it somewhere you'll find it again, such as your Desktop or Documents. Any folder works.

It's a single file with everything included. You don't need to install .NET or anything else.

### 3. Open it

Double-click `ChestCounter.exe`.

Windows may show a blue **"Windows protected your PC"** window. This appears because the app is new
and not code-signed (signing certificates cost hundreds of dollars a year). It doesn't mean a virus was found.
Click **More info**, then **Run anyway**. Windows only asks once.

> Not sure? All the source code is in this repository. The [Releases page](../../releases/latest) also has a
> `SHA256SUMS.txt` file for checking your download, and every release is built from this code by GitHub Actions.

### 4. Enter your starting count

The **Settings** tab opens the first time.

1. In **Starting count**, enter the chests you had already opened before using the app. For example, enter
   `1000` if the quest stopped counting at 1,000. Enter `0` to start from zero.
2. Check that **Fortnite replay folder** shows Fortnite's Demos folder:
   `C:\Users\<you>\AppData\Local\FortniteGame\Saved\Demos`. It's filled in for you.
3. Press **Save settings**.

### 5. Play

That's it. Open the app before or after you play. Matches are counted a few seconds after they end. Matches
you played while the app was closed are counted the next time you open it, as long as their replays still exist.

---

## Using it

| Tab | What it's for |
|---|---|
| **Matches** | Every counted match: how many chests were yours, by type, and how many you broke. |
| **Manual count** | Fix a match by hand with **+1 / −1**, with undo. **Ctrl+Alt+C** adds +1 even while Fortnite is in front. |
| **Chest types** | Choose which container types count. New chest types from a Fortnite update appear here, and you can tick them. |
| **Replay cleanup** | See how much space replays use, and delete old ones. Your total is kept. |
| **Settings** | Starting count, replay folder, cleanup rules, hotkey. |

**Export CSV** saves your whole history as a spreadsheet.

### How it knows a chest was yours

Each chest in a replay records which player's character opened it **or broke it**. The replay also records
who recorded it, and that stays the same while you spectate. A chest counts only when it was your character:

- Chests you open **or break** count. The Matches tab shows how many were broken.
- Chests a teammate or enemy opens or breaks don't count, **including while you spectate them**.
- A search you start and cancel doesn't count. If a teammate finishes it, it's theirs.
- Breaking a chest that was already opened doesn't count again.
- Ammo boxes and dumpsters aren't counted unless you tick them in **Chest types**.

### Replay cleanup

Replays take a lot of space, often 5–30 MB per match. The app deletes counted replays older than
**3 days**. You can change this in Settings: set a different number of days, a GB limit, or the Recycle Bin
instead of permanent delete. Your total is stored in the app's own database, so deleting replays never
lowers it.

- It only deletes replays in the Demos folder that the app has **already counted**.
- Replays it couldn't read are kept for 30 days, so they can be retried after an update.
- It never touches the replay of a match that is still being played.

---

## Updating

Download the new `ChestCounter.exe` from [Releases](../../releases/latest) and replace the old one.
Your count and history are kept. They're stored separately, in `%LOCALAPPDATA%\ChestCounter\chestcounter.db`.

**Moving to a new PC:** copy that `chestcounter.db` file to the same place on the new PC.

**Uninstalling:** delete `ChestCounter.exe`. To delete your history too, delete the
`%LOCALAPPDATA%\ChestCounter` folder. Paste that path into the File Explorer address bar to open it.

---

## FAQ

### Is this allowed?

Chest Counter only reads the `.replay` files that Fortnite itself saves to your PC **after** a match.
- It does **not** read or change the game's memory.
- It does not inject anything into the game, or touch Easy Anti-Cheat.
- It does not capture network traffic or use your Epic account.
- It gives no advantage in a match. It doesn't need Fortnite to be running at all.

Replay readers like this have been used by stat sites for years. *This isn't legal advice. If you want to be
certain, ask Epic Player Support about "an offline tool that reads my saved replay files".*

### A match wasn't counted

- **Were replays on?** Check `%LOCALAPPDATA%\FortniteGame\Saved\Demos` for a `.replay` file from that match.
- Some modes, such as Creative islands, may not save replays.
- If a match shows **Failed**, a Fortnite update may have changed the replay format. The replay is kept;
  press **Retry failed replays** after updating the app.
- If you still remember the chests, add them with **+1** on the Manual count tab.

### Does it work on console, mobile or Mac?

No. It needs the replay files that the Windows PC version of Fortnite saves. Fortnite only saves them on PC.

### Why is the download so big (~60 MB)?

The .NET runtime is built into the file, so you don't have to install anything.

---

## For developers

Built with C# / .NET 10 and WPF. Replays are read with
[FortniteReplayDecompressor](https://github.com/Shiqan/FortniteReplayDecompressor), and data is stored in SQLite.

```powershell
dotnet build ChestCounter.slnx
dotnet test tests/ChestCounter.Tests
dotnet run --project src/ChestCounter.App
./build-release.ps1          # builds release/ChestCounter.exe and the zip
```

- **Real-replay tests:** set `CHESTCOUNTER_SAMPLE_REPLAY` to a `.replay` file to also run them.
- **Build output:** goes to `%TEMP%\ChestCounterBuild`, to stay under Windows' path-length limit.
- **Testing options:** the app accepts `--db <file>` and `--demos <folder>`.

| Project | What's in it |
|---|---|
| `src/ChestCounter.ReplayReader` | Reads replays and decides who opened or broke each chest (`Attribution.cs`), plus chest-type names (`ChestTypes.cs`). |
| `src/ChestCounter.Core` | Database, importer (no double counting, waits for matches to finish), cleanup, CSV export. |
| `src/ChestCounter.App` | The WPF window, folder watcher and hotkey. |
| `tests/ChestCounter.Tests` | xUnit tests. |

**New chest type in a Fortnite update?** Add its class name to the rules in `ChestTypes.cs`, plus a line in
`ChestTypesTests.cs`. Users can already tick unknown types in the app, so nothing breaks in the meantime.

**Making a release:** push a version tag. GitHub Actions runs the tests, builds the exe and publishes the release.

```powershell
git tag v1.0.1
git push origin v1.0.1
```

## License

[MIT](LICENSE). See [third-party notices](THIRD-PARTY-NOTICES.md).

Fortnite is a trademark of Epic Games, Inc. Chest Counter is a fan-made tool. It is not affiliated with,
endorsed by or sponsored by Epic Games.
