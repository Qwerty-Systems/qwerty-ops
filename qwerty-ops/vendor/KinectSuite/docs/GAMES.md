# Games: pacing, lives and sound

Everything about *how the games feel* - how many lives you get, how fast they get hard, and what
they sound like - lives in two small files now, instead of being scattered magic numbers inside
each game:

| Where | What it controls |
|---|---|
| `Core/GameBalance.cs` | lives, post-hit grace windows, difficulty ramps, round lengths |
| `Core/Audio/SoundManager.cs` + `Core/Audio/ToneSynth.cs` | every sound effect, synthesized on the fly |

## Why this exists

Three complaints drove it: rounds were short, lives evaporated, and there was no sound at all.

- **Flappy Bird and Danger Surf had no lives** - a single pipe or barrier ended the run outright,
  so a "round" was however long your first mistake was away.
- **Difficulty curves maxed out in under 30 seconds.** Danger Surf reached full speed after ~50 s
  and its fastest spawn rate after ~27 s; Space Blaster's spawn rate keyed off the *score*, so
  five kills put it at maximum; Fruit Ninja did the same.
- **"Sound" was `SystemSounds`** - the four Windows *system* sounds. On any machine using the "No
  Sounds" scheme (a very common default) every game was completely silent, and even when audible
  they were never game feedback: no slice, no pop, no life lost, no combo.

## Lives and grace windows

| Game | Lives | After losing one |
|---|---|---|
| Flappy Bird | 3 | 1.6 s invulnerable (the bird fades to show it), the pipes ahead are cleared, bird re-centred |
| Danger Surf | 3 | 1.8 s invulnerable, the road ahead is cleared |
| Space Blaster | 5 (was 3) | 1.2 s protected, the lower screen is swept clear |
| Fruit Ninja | 5 (was 3) | nothing extra needed - misses are the life loss, and bombs stay away until you have scored |
| Simon Says | 3 | a wrong press costs a life and **replays the same sequence** instead of ending the game |

## Difficulty ramps

All of them run through `GameBalance.Ramp(elapsed, from, to, seconds)`, a clamped linear ramp
driven by *time played* rather than score - so a good start no longer instantly makes the game
harder:

| Game | Ramps over | From -> to |
|---|---|---|
| Flappy Bird | 75 s | pipe speed 150 -> 235, gap 215 -> 172 px, spawn 2.0 -> 1.35 s |
| Danger Surf | 90 s | speed 0.30 -> 0.80, spawn every 2.2 -> 1.05 s |
| Space Blaster | 90 s | spawn 1.7 -> 0.75 s, asteroid difficulty 1.0 -> 1.9 |
| Fruit Ninja | 90 s | spawn 1.3 -> 0.62 s |
| Balloon Pop | 75 s | spawn 1.0 -> 0.5 s (free play - no lives, no timer) |
| Whack-a-Mole | 60 s round | mole stays up 1.6 -> 0.55 s, spawn attempts 620 -> 380 ms |

The rule the verification harness enforces: **no game may reach full difficulty in under 45
seconds**, and every losable game must grant at least three lives.

## Sound

`ToneSynth` renders short PCM effects into a WAV in memory; `SoundManager` maps each
`SoundEvent` to a note recipe and plays it through `SoundPlayer`. No asset files, no NuGet audio
library, and nothing depends on the user's Windows sound scheme - which is the whole point, since
that is exactly what made the old implementation silent.

- **17 effects**: hit, slice, score, miss, life lost, countdown, flap, jump, shoot, power-up,
  round end, duel win/lose, badge unlock, menu move/select/back.
- **Short by design**: rapid-feedback effects are 200 ms or less so they can't smear together;
  only the round-end/win/lose motifs run longer.
- **Throttled**: repeats of the same effect inside 30-70 ms are dropped, so a fast-moving hand
  can't turn a hit into a machine-gun rattle.
- **Volume**: Settings -> Volume slider (0-100%), persisted as `SoundVolume`; the level is baked
  into the samples, so changing it re-renders them.
- **Test button**: Settings has a "Test sound" button that plays a hit and a score - use it to
  confirm the PC's audio path reaches the speakers before reporting a game as silent.
- **Bring your own audio**: drop a WAV at
  `%AppData%\KinectSuite\Sounds\<EventName>.wav` (e.g. `Hit.wav`) and it replaces the synthesized
  tone. No code change needed.

Every game now calls at least five sound events (hit, score/miss, life lost, countdown, round
end); before this pass, most only played something at game over.

## Tuning it yourself

Change the numbers in `Core/GameBalance.cs` and rebuild - they are plain constants with comments
explaining what each one does. The verification harness (`audio` mode) checks the invariants
listed above, so it will tell you if a change makes a game unbeatable or trivially short.

## How this is verified

Two harness modes cover it, and both run without a sensor or a display:

- **`ks-harness.exe audio`** - validates every synthesized effect (container format, non-silent,
  distinct, length limits, volume scaling), the anti-spam throttle, the override folder, all the
  ramp invariants, and that each game actually has sound wired up.
- **`ks-harness.exe games`** - drives the *real* game objects through their own update paths and
  asserts the player-visible behaviour: 3 lives on start, one crash = one life with the run still
  going, the grace window genuinely absorbing the next crash, the road/screen clearing so a
  recovery is possible, difficulty ramping with elapsed time, and the round ending only when the
  lives are gone.

That second mode earned its keep immediately: it caught two bugs the constant checks could not
see - the ramp clocks were stored in UTC but compared against **local** time (so elapsed time was
negative and every ramp was silently pinned at its easiest setting forever), and Danger Surf was
charging a life during its own grace window. If you add a game, wire its ramp through
`GameBalance.ElapsedSeconds(...)` and `GameBalance.Ramp(...)` and extend the `games` mode.

Two things to keep in mind if you extend it:

- **Player data is protected.** Ending a round records a score, so the harness snapshots
  `scores.csv` and `achievements_state.csv` first and restores them afterwards - including from an
  unhandled-exception handler, because a game path that throws on a thread-pool thread kills the
  process without unwinding.
- **Be deterministic.** Push `_lastFrameTime` into the past before calling a game's frame method
  (so `dt` is a known 50 ms), install a `DispatcherSynchronizationContext` for the async paths, and
  wait for a condition rather than sleeping for a guessed duration. Every flaky failure this suite
  has had was a harness timing assumption, not a game bug.
