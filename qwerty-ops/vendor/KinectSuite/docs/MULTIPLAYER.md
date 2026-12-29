# Multiplayer & Achievements

This doc covers the gamification and duel system: XP/levels/badges, and Solo/1v1/Team
match modes. If you just want to know how to play a duel, skip to "Playing a duel"
below. If you're extending another game to support duels, skip to "Adding duel support
to another game".

## The hardware constraint that shapes everything here

The Kinect for Xbox 360 sensor (and the Kinect for Windows v1 sensor) tracks **at most
two skeletons fully** at once (it can hold weaker positional data on a few more, but
only two get full joint data). That one fact drives the whole design:

- **Solo** - exactly how every game in this suite has always worked. One person, one
  score, recorded to the local leaderboard.
- **1v1** - two people stand in front of the *same* sensor. This is the most "two
  players" you can ever get from one Kinect, and it's what most people mean by local
  co-op/versus play.
- **"2v2"** - four people cannot be tracked by one sensor, full stop. Rather than fake
  it or refuse the feature, 2v2 is implemented as a **Team match**: two separate
  KinectSuite installs (two PCs, two sensors, two pairs or two solo players each) each
  play their own 1v1 or Solo round, and the two results are combined into a Team A vs
  Team B outcome over the network. If you only have one PC, Team mode isn't available
  to you today - open an issue/PR if you want a same-PC "pass the sensor" variant added
  instead.

## Playing a duel

1. Open **Multiplayer Hub** from the sidebar (or the dashboard tile) - right now
   Whack-a-Mole is the only fully duel-ready game (see "Which games support duels"
   below).
2. Pick **Play Solo**, **Play 1v1 (local)**, or **Play Team (online)**. You can also
   open Whack-a-Mole directly from the sidebar/dashboard as always - it'll show the same
   three-way picker itself if you didn't come from the hub.
3. **1v1**: both players stand in front of the sensor. The board splits into a left
   column (P1 only), a right column (P2 only), and a shared middle column either player
   can hit. Whoever has the higher score when the 45-second timer runs out wins; ties are
   possible and shown as a tie.
4. **Team**: enter the other team's PC's local API URL in the Multiplayer Hub (e.g.
   `http://192.168.1.42:8787`) - see "Setting up a Team match" below for what needs to be
   running on their end. You play your own local round (Solo experience, representing
   "Team A"); when your round ends you'll see a "Check for Team B's result" button. Click
   it once the other side has finished their round too - it fetches their score and shows
   the combined outcome. If they haven't finished yet, it just tells you to try again
   shortly; it's a manual poll, not a live connection, so there's no session/lobby state
   to get out of sync.

## Setting up a Team match

Team mode reuses the suite's existing local API server (`Core/Networking/ApiServer.cs`,
configured from the **Integrations** page) rather than adding a new server or a NuGet
dependency:

1. On **both** PCs: go to Integrations → Broadcasting engine section → make sure the
   **local API server is started** (this is the same server used by the ROS/robotics
   integrations - see `docs/INTEGRATIONS.md`). Note the port shown (default `8787`).
2. On **your** PC: open Multiplayer Hub, enter the *other* PC's LAN IP and port as
   `http://<their-ip>:<port>` in the "Team match peer" box, and Save. Both PCs need each
   other's address entered the same way, since each side polls the other independently.
3. Both play a Whack-a-Mole round in Team mode. After finishing, each side's `ApiServer`
   exposes that PC's result at `GET /api/match/latest`. Clicking "Check for Team B's
   result" on your side does a plain HTTP GET to the other PC's `/api/match/latest` and
   combines the two scores.

If the peer is unreachable (wrong IP, firewall, their API server not started, they
haven't finished their round yet), you just get "try again shortly" - nothing crashes
and there's no persistent connection to reset. There's no authentication on this
endpoint (same as every other `/api/*` endpoint in the suite - see the security note in
`docs/INTEGRATIONS.md`), so only use it on networks you trust, like a home LAN.

## Which games support duels

| Game | Solo | 1v1 (local) | Team (online) |
|---|---|---|---|
| Whack-a-Mole | ✅ | ✅ | ✅ |
| Fruit Ninja, Flappy Bird, Danger Surf, Space Blaster, Simon Says | ✅ | - | - |
| Balloon Pop | ✅ (free play, no formal score/round) | - | - |
| Fitness Tracker | ✅ (reps recorded to Achievements) | - | - |

Every game feeds the Achievements leaderboard from its Solo score, even the ones
without duel support yet - see `Core/Achievements.cs`'s `RecordScore` call in each
game's `EndGame()` (or, for Fitness Tracker, wherever a completed session is saved).

## Adding duel support to another game

Whack-a-Mole (`Games/WhackAMole/WhackAMolePage.xaml(.cs)`) is the reference
implementation - copy its pattern rather than starting from scratch. The pieces you
need from `Core/Multiplayer/`:

1. **`DualPlayerTracker`** - call `.Update(e.Skeletons)` in your `SkeletonsReady`
   handler when in 1v1 mode, then `.GetSkeleton(PlayerSlot.P1)` /
   `.GetSkeleton(PlayerSlot.P2)` to get each player's skeleton with stable left/right
   assignment across frames. In Solo/Team mode, keep using
   `KinectManager.PrimarySkeleton(e.Skeletons)` as P1 exactly like before - there's
   nothing to change there.
2. **`MatchState`** - construct one with `new MatchState(gameName, mode)` when a round
   starts (from `PendingMatchRequest.Consume()`, or your own mode-picker UI). Call
   `.AddScore(slot, points)` wherever your game currently does `_score += points`.
   `.WinnerBannerText()` gives you the end-of-round banner text for free.
3. **`PendingMatchRequest`** - if you want Multiplayer Hub to be able to launch your
   game pre-configured, add three buttons to `MultiplayerHubPage.xaml` calling
   `PendingMatchRequest.Set(mode, peerUrl)` then `NavigateToKey("yourgame")`, and read it
   back with `PendingMatchRequest.Consume()` in your page's `OnActivated()` (falls back
   to showing your own mode picker when nothing was set - i.e. opened normally from the
   sidebar).
4. **Team mode wiring** - at the end of a Team-mode round, call
   `IntegrationsHub.Api.PublishMatchResult(_match.ToResult())`, then use a
   `TeamMatchClient` to `await FetchPeerResultAsync()` and `_match.SetPeerScore(...)`
   with the result. That's the entire networking surface - no new endpoints needed
   unless your game needs to publish something beyond a plain score.
5. **Achievements** - call `Achievements.RecordScore(gameName, score, isDuel: true, won:
   winnerSlot == PlayerSlot.P1)` (use `won: null` for Team mode until you actually know
   the outcome, same as Whack-a-Mole does, to avoid recording a win/loss on partial
   information).

You do not need to touch `Core/Multiplayer/` itself for a new game - it's intentionally
game-agnostic. The only genuinely game-specific work is deciding how your board/level
splits between two players for 1v1 (Whack-a-Mole uses a left/shared/right column split;
a game with a single shared play area might instead give each player their own
half-height lane, their own set of targets, or a shared area with player-tinted
projectiles - whatever makes sense for that game).

## Achievements system (XP, levels, badges)

`Core/Achievements.cs` is the single entry point every game/module calls into:

```csharp
var newlyUnlocked = Achievements.RecordScore("Whack-a-Mole", finalScore, isDuel: true, won: true);
```

- **XP**: every call awards `10 + min(200, score / 2)` XP, so even a rough round counts
  for something but a great one is worth meaningfully more. Level N requires
  `150 * N * (N+1) / 2` cumulative XP (triangular growth - each level costs a bit more
  than the last).
- **Leaderboards**: every call also appends a row to `%AppData%\KinectSuite\scores.csv`
  (`PlayedAt,GameName,Score,PlayerName`), which is what the Achievements page's per-game
  leaderboard reads from. It's a flat CSV like `Fitness/WorkoutHistory.cs`'s
  `workout_history.csv` - hand-inspectable, easy to reset by deleting the file.
- **Badges**: `Achievements.AllBadges` is a static list of `Badge` objects, each with an
  `IsUnlocked(AchievementStats stats)` predicate checked against cumulative totals
  (total rounds played, XP, level, duel win/loss counts, best score per game) every time
  `RecordScore` is called. Newly-met conditions are unlocked immediately and returned
  from the call so the caller can show a toast (see `ShowUnlockedBadges` in
  `WhackAMolePage.xaml.cs` for the pattern). Unlock state persists to
  `%AppData%\KinectSuite\achievements_state.csv`.
- **Adding a new badge**: add an entry to `Achievements.AllBadges` with a unique `Id`,
  a name/description, and a predicate over `AchievementStats`. No other wiring needed -
  every existing `RecordScore` call site will pick it up automatically.

### Daily Challenge and play streaks

Every time you look at the Achievements page you'll see **Today's Challenge** - a
target score in a specific game, e.g. "Score 80+ in Whack-a-Mole today". It's picked
deterministically from a small rotation (`Achievements.DailyChallengePool`) based on
today's date, so it's the same for the whole day and doesn't reset if you restart the
app. Clearing it for the first time that day awards a one-time **+150 XP** bonus
(`Achievements.DailyChallengeBonusXp`) - `RecordScore` checks this automatically, no
extra call needed from a game.

Alongside that, `Achievements.CurrentStreak` counts **consecutive calendar days you've
played anything** - it increments once per day (not once per round) the first time
`RecordScore` is called that day, resets to 1 if there's a gap of a day or more, and
feeds two badges ("Getting Consistent" at 3 days, "Weekly Habit" at 7). Both the streak
and challenge state persist alongside XP/badges in `achievements_state.csv`.

## Quality-of-life additions

A few small things that apply across every game, not just duel-ready ones:

- **Sound effects** (`Core/Audio/SoundManager.cs`) - hits, misses, round-end, duel
  win/lose, and badge unlocks all play one of Windows' built-in system sounds (no
  bundled audio assets, no NuGet package). Toggle with the "Sound effects" checkbox on
  the Settings page; every call site checks `SoundManager.Enabled` for you, so there's
  nothing else to wire up if you add more sound cues.
- **Mirror mode** (`Core.SkeletonMath.MapColorXToScreen`) - every hand-cursor game
  (Whack-a-Mole, Fruit Ninja, Balloon Pop, Space Blaster) maps color-space X through
  this one helper instead of hand-rolling the left/right flip, so the Settings page's
  "Mirror controls" checkbox changes it everywhere at once. Mirrored (the suite's
  long-standing default) means moving your right hand moves the on-screen cursor to
  your right, like looking in a mirror.
- **Auto-pause on tracking loss** (Whack-a-Mole only, for now) - if the player(s) a mode
  needs step out of the sensor's view for more than ~0.75s, the round clock freezes and
  an overlay asks them to step back in, instead of silently burning round time. This
  matters most for 1v1/Team rounds where losing time to a tracking blip would be unfair
  to a competitive result. See `UpdateTrackingLossPause` in `WhackAMolePage.xaml.cs` for
  the pattern if you want to add it to another timed game.

### Single-profile design

Kinect Suite tracks **one local player profile per install** (`AppConfig.Keys.
PlayerDisplayName`, editable on the Settings page) - it's a single-PC toolkit, not a
multi-user login system. In a 1v1 duel, only P1 (you, the profile on this PC) is
recorded to Achievements; P2 is a guest and their score only exists for the duration of
that round's banner/comparison. If you want per-guest tracking, that's a bigger change
(a profile picker, likely keyed by an entered name rather than anything Kinect can
biometrically identify) - out of scope here.

## Files added/changed for this system

```
Core/
  Achievements.cs                  - XP, levels, badges, leaderboard persistence,
                                      daily challenge + play streak tracking
  Audio/SoundManager.cs            - system-sound feedback, gated by a Settings toggle
  SkeletonMath.cs                  - added MapColorXToScreen (shared mirror-mode helper)
  Multiplayer/
    MultiplayerModels.cs           - PlayerSlot, MatchMode, MatchResult
    DualPlayerTracker.cs           - stable 2-skeleton -> P1/P2 assignment
    MatchState.cs                  - per-round score/winner state
    TeamMatchClient.cs             - polls a peer instance's /api/match/latest
    PendingMatchRequest.cs         - hub -> game page mode handoff
  Networking/ApiServer.cs          - added PublishMatchResult + /api/match/latest
  AppConfig.cs                     - added MultiplayerPeerUrl, PlayerDisplayName,
                                      SoundEffectsEnabled, MirrorModeEnabled keys

Modules/
  MultiplayerHubPage.xaml(.cs)     - lobby: pick game + mode, configure Team peer
  AchievementsPage.xaml(.cs)       - level/XP bar, streak, daily challenge, badges, leaderboards
  SettingsPage.xaml(.cs)           - added Player profile, Sound effects, Mirror controls

Games/WhackAMole/
  WhackAMolePage.xaml(.cs)         - Solo/1v1/Team mode picker, scoreboard, sound cues,
                                      auto-pause on tracking loss
  MoleEntity.cs                    - added Owner slot for split-screen column ownership

Games/{FruitNinja,FlappyBird,DangerSurf,SpaceBlaster,SimonSays}/*.xaml.cs,
Fitness/FitnessTrackerPage.xaml.cs
                                   - added Achievements.RecordScore(...) + round-end
                                     sound cue at round end; mirror-mode mapping in the
                                     hand-cursor games (Fruit Ninja, Space Blaster) and
                                     Balloon Pop

MainWindow.xaml(.cs), Modules/DashboardPage.xaml(.cs)
                                   - nav entries + dashboard tiles for the two new pages
```
