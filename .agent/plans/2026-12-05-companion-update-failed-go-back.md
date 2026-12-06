# Companion: tell the moderator when an update fails, and let them go back a version

GitHub issue #12. Plan only; nothing built. Written 2026-12-05 on `staging`.

## Goal

When an update does not install, or the new version will not start, the moderator sees it, in
plain words, with a way to try again and a way back to the version that worked:

- "Update 2026.9.3 failed, still on 2026.9.2" with **Try again**.
- "2026.9.3 did not start properly" with **Go back to 2026.9.2**.

Works for the normal channel and for preview testers, and never loops.

## What exists today

| Piece | Where | What it does |
|---|---|---|
| The one Velopack file | `src/Modbot.Companion.App/Updates.cs` (guarded: `tests/Modbot.Companion.Tests/Guards/CompanionSourceGuardTests.cs:262-271`) | Check, download, install-at-start. |
| Install hooks | `Updates.cs:101-118` | `VelopackApp.Build().SetAutoApplyOnStartup(false)`; only an uninstall callback is set. |
| Install at start | `Updates.cs:160-174`, called `Program.cs:5323-5324` | If `UpdatePendingRestart` is set, `ApplyUpdatesAndRestart(ready, args)`. Runs in every start, no record of an earlier try. |
| Check and download | `Updates.cs:215-257` | A failure is only a log line (`:246-250`). Only the sidebar's manual check shows "Could not check for updates" (`MainWindow.Version.cs:107-108`). |
| What the window knows | `CompanionAppState.cs:537-549` (`UpdateReady`, `UpdateFound`, `CanCheckForUpdates`), snapshot `:239-245`, `:583-585` | Nothing about a failed install or a previous version. `UpdateReady` is not refilled at start, only after a download. |
| Where it is shown | `MainWindow.Version.cs:132-152` (`RenderVersion`), foot `:155-177`; in-game pop-up `UpdatePrompt` (`Program.cs:727`, `:4245`) | "Update X is ready" plus Restart to update (two-press, `:198-225`). |
| Release build | `.github/workflows/companion-release.yml:96-141` (channel `win`/`linux`, or `win-preview`/`linux-preview` for `-preview.N`), `:218-230` (vpk pack), `:240-252` (vpk upload github `--merge`) | Every release is kept on GitHub; nothing deletes old ones. |
| Feed | `src/Modbot.Cloud/Features/Updates/UpdateEndpoints.cs:72-88`, `LatestReleases.cs:~262-325` | Cloud serves `releases.{channel}.json` of the **newest** release only (newest release for normal channels, newest pre-release for preview channels). Older versions are not listed. |
| Docs | `docs/content/docs/companion/install.mdx:387-426` (Updates), `:428-441` (files), `preview.mdx:60-92` (preview updates, "Going back to the normal client"), `settings.mdx:231,338` | Say nothing about failure or going back a version. |

Consequence found while reading: if the swap fails and Velopack restarts the old copy, the next
start sees the same pending package and tries again, at every start (`Program.cs:5324`). That is a
possible endless restart loop today; nothing records that it was tried (see Risks, and Velopack
note 2 below).

## What Velopack allows

Sources (docs.velopack.io; read through the Velopack docs index, 2026-12-05):

1. **Only `current` is replaced on update.** "During updates, only the `current` folder is
   replaced." https://docs.velopack.io/integrating/overview ("How updates work > On Windows").
   The previous version folder is not kept. `Update.exe` and `packages` stay. Whether the
   previous full `.nupkg` stays in `packages` is **not documented**; step 1 checks it on a real
   install.
2. **Failure reporting is thin.** `Update.exe apply` restarts the app "after updates are applied
   (or if they failed)" (`UpdateExe.Apply`, `restart` parameter,
   https://docs.velopack.io/reference/cs/Velopack/UpdateExe). No documented rollback and no
   crash-on-start detection; the overview page lists only `NotInstalledException`,
   `ChecksumFailedException`, `AcquireLockFailedException` for the download side. So the client
   must do its own detection.
3. **Hooks cannot report back.** `--veloapp-updated {version}` runs on the new version, 15 s limit,
   "no way to provide feedback ... you may not show any UI"; a hook that does not exit is killed
   (https://docs.velopack.io/integrating/hooks). `OnAfterUpdateFastCallback`, `OnRestarted`,
   `OnFirstRun` exist on `VelopackApp`
   (https://docs.velopack.io/reference/cs/Velopack/VelopackApp). A tiny file write there is fine.
4. **Going back is supported.** `UpdateOptions.AllowVersionDowngrade` ("such as after a faulty
   release is pulled"), `ExplicitChannel`, and a hand-built
   `new UpdateInfo(fullAsset, isDowngrade: true)` then `DownloadUpdatesAsync` and
   `ApplyUpdatesAndRestart` for an exact version. With `IsDowngrade` deltas are off, the full
   package is downloaded, and local packages newer than the target are deleted so the app cannot
   re-upgrade itself on next launch
   (https://docs.velopack.io/integrating/specific-version, `UpdateInfo.IsDowngrade` at
   https://docs.velopack.io/reference/cs/Velopack/UpdateInfo).
5. **Auto-apply on start never downgrades or switches channels**; call an explicit apply
   (https://docs.velopack.io/integrating/switching-channels). Modbot already applies explicitly
   (`Updates.cs:105`).
6. **Channel:** an install keeps asking for the channel it was packed with; `ExplicitChannel`
   should normally stay null (`UpdateOptions` page). So a preview stays on previews and going back
   stays on its own channel.
7. **Logs:** Velopack writes `velopack_{appid}.log` and rotates at 1 MB
   (https://docs.velopack.io/troubleshooting/debugging). Useful for a hand test and for a "send the
   log" line; not read by the client.

Not verified (Velopack source is not in `libs/`): what `Update.exe` does when the new version's
`--veloapp-updated` hook fails or times out. Step 1 settles it on a throwaway build.

## Design

### Noticing

A small record, `update-record.json` in the data folder (`%APPDATA%\Modbot`, so updates keep it),
written by plain code in `Modbot.Companion` (no Velopack there, so the source guard stays
satisfied and it can be unit tested). Fields: `from`, `to`, `tries`, `state`
(`installing`, `swapped`, `confirmed`), `skip`, `previous`, `at`.

| Moment | What happens |
|---|---|
| Just before `ApplyUpdatesAndRestart` (`Updates.cs:173`) | Write `from` = running version, `to` = target, `tries`+1, `installing`. |
| `--veloapp-updated` hook runs in the new version (`OnAfterUpdateFastCallback`, `Updates.cs:101`) | Set `swapped`. Hook stays one file write. |
| Any start, early in `Main` after the data folder is known (`Program.cs:5269`) | Read the record and decide (pure function, tested): |
| - running version == `to` | The swap worked. Keep `state` until the health mark (below). |
| - running version == `from`, state `installing`, `to` still pending | **Install failed.** Do not install again on this start. |
| - running version == `to`, `confirmed` never set, and this is the second start of it | **Did not start properly.** |
| Health mark: window open and still running 60 s later (reuse the first-check timer, `Updates.cs:48`; also fire it when update checks are off, `Program.cs:4468`) | `confirmed`; `previous` = `from`; clear `tries`. |

`Install failed` also covers a pending package that refuses to apply a second time: `tries` of 2
for the same `to` stops auto-install (breaks the loop above) until the moderator presses Try again
or a newer version than `to` is downloaded.

A crash before our code runs at all (missing runtime, broken exe) cannot be noticed by the new
version. That case is documented as a reinstall (Docs) and is hand-tested in step 1 so we know what
Velopack does by itself.

### Where it is shown

The sidebar foot (`MainWindow.Version.cs`), under the version line, same place as "Update X is
ready". Red line, one or two buttons. No explanation text (CLAUDE.md "UI text"). Also one in-game
pop-up per failed version through the existing `UpdatePrompt` path (`Program.cs:727`), because the
moderator is often in VRChat; same once-per-version rule as the "ready" pop-up.

Plain words (CLAUDE.md "Naming"):

| Case | Line | Buttons |
|---|---|---|
| Install failed | `Update 2026.9.3 failed, still on 2026.9.2` | **Try again** |
| Did not start properly | `2026.9.3 did not start properly` | **Go back to 2026.9.2** |
| Going back, while working | `Going back to 2026.9.2…` | none |
| Going back failed | `Could not go back to 2026.9.2` | **Try again** |
| Always, once `previous` is known and this is the version updated into | (no line) | small **Go back to 2026.9.2** under Check for updates, hidden after 14 days |

Both buttons ask twice, like Restart to update (`MainWindow.Version.cs:198-225`), because both
restart the client and stop reporting for a moment.

### Try again

Delete the pending package, download it again (covers a bad download), set `tries` back to 1 and
apply. Same two-press rule. Uses `CheckAsync` plus the apply path already in `Updates.cs`.

### Going back

Build `UpdateInfo(target, isDowngrade: true)` for `previous` (pattern from the specific-version
page, point 4), download its full package, apply, restart. Where the package comes from is open
question 1. After going back, record `skip` = the failed version, and `CheckAsync` (`Updates.cs:226-239`)
ignores an update whose version is `skip`, so the next 15-minute check does not install the bad
version again. A version newer than `skip` clears it.

### Preview channel

Same code, same channel: going back from `2026.9.2-preview.2` means `2026.9.2-preview.1` from the
`win-preview` channel; nothing crosses channels (`Updates.cs` never sets `ExplicitChannel`). The
sidebar shows the same lines with the full preview version. Preview to normal client stays the
existing uninstall-and-install path (`preview.mdx:72-92`); not part of this.

## Decided

- Detection is our own record file, not anything from Velopack (Velopack has none; points 2, 3).
- Show it in the sidebar foot plus one in-game pop-up; no dialog, no new page.
- Try again = delete and re-download the pending package, then apply; stops auto-install after 2
  tries of the same version.
- Going back downgrades with `IsDowngrade: true`; the failed version is skipped by later checks.
- Same channel only; never `ExplicitChannel`.
- Health mark is 60 s of running with the window open; checks being off does not turn it off.
- Words as in the table; names `update-record.json`, "Try again", "Go back" (no "rollback").
- Linux AppImage: same record and lines, since Velopack's apply is the same call; hand-tested on
  Linux only if a builder has one, else listed as untested.
- Tests are written, not run, by the builder; testing pass runs them (CLAUDE.md "Tests and CI come
  at the end").

## Steps

Each is one builder run. Builds before push: `dotnet build -c Release` plus the companion test
project compile; push to `staging`.

1. **Spike, no product code** (hand work; a throwaway fork or a local pack with `vpk pack` of two
   versions, a local folder feed as `ModbotUpdateFeed`). Answers: is the previous full `.nupkg` in
   `%LOCALAPPDATA%\Modbot\packages` after an update; what happens when the swap fails (file locked)
   and when the new exe crashes before `Main`; does `OnAfterUpdateFastCallback` run. Output: a short
   note appended to this plan. Acceptance: the three questions each have a written answer.
   Hand-only.
2. **The record and the decision** in `src/Modbot.Companion` (pure: record file, `Decide(record,
   runningVersion, pendingVersion)`, health mark rules, 14-day expiry, skip rule). Unit tests for
   every row of the Noticing table, a corrupt file, a file from a newer client (ignored, not
   crashed). Acceptance: tests compile; no Velopack reference outside `Updates.cs` (guard test
   unchanged).
3. **Write and read it in `Updates.cs` and `Program.cs`**: write before apply, hook for `swapped`,
   decide at start, stop auto-install after 2 tries, health mark, `skip` in `CheckAsync`. New
   fields on `CompanionAppState` and its snapshot (`:237-245`, `:537-585`). Acceptance: build;
   state shows in a debug snapshot test. Hand test: a pack whose swap fails shows the failed state
   and does not loop.
4. **The sidebar and the pop-up**: lines and buttons in `MainWindow.Version.cs`, two-press arming,
   failure pop-up through `UpdatePrompt`; add `TestEventKind` entries (`TestEvents.cs:25`,
   `:235`) so the board and the "Test" menu can show each line. Acceptance: window tests for each
   line and button visibility; layout at phone-width not needed (desktop app). Hand test: the look.
5. **Try again and Go back**: the apply paths in `Updates.cs` (re-download; hand-built
   `UpdateInfo` downgrade from the source chosen in question 1). Acceptance: unit test of the
   chooser (which asset, `IsDowngrade` true); hand test on a real two-version install: update,
   force a bad start, go back, confirm the old version runs and the bad one is not offered again
   for 15+ minutes. Hand-only for the real swap.
6. **Docs and release notes** (see Docs). Acceptance: docs build (`docs/` typecheck and build),
   links resolve.

If question 1 answers "Cloud lists older versions", add step 5b: Cloud's feed
(`LatestReleases.cs`, `UpdateEndpoints.cs`) also lists the previous release per channel, with a
Cloud test beside `tests/Modbot.Cloud.Tests/UpdateTests.cs:173` (which already reads the feed with
the real Velopack).

## Risks

- **Restart loop today** (and after a naive build): fixed by `tries` (step 3).
- **Crash before our code runs**: not detectable; only the manual reinstall path helps. Reduces
  value for runtime-missing failures; says so in the docs.
- **60 s health mark is a guess**: a bug that crashes at 90 s reads as healthy; it still gets the
  always-on Go back button for 14 days.
- **Download size**: the full package (a self-contained Avalonia app) is large; keeping a local
  copy (question 1, option B) doubles the footprint.
- **Update.exe behaviour on hook failure is unverified** (step 1).
- **Privacy**: going back asks GitHub or Cloud for a file, like any update; no new data, but the
  docs' Updates paragraph (`install.mdx:395-398`) must stay true for the new request.
- **`skip` can hide a fixed re-release of the same number**: releases never reuse a number
  (`companion-release.yml:108`), so the skip is by exact version and safe.
- The shared checkout: steps touch `Program.cs`, a very large file that other sessions edit; the
  builder works in a worktree and rebases.

## Docs to update

CLAUDE.md "Docs" rule: a page per feature.

- `docs/content/docs/companion/install.mdx` "Updates" (`:387-426`): what happens when an install
  fails or the new version will not start, the two lines and buttons, a log-line row in the
  fault table (`:212`), `update-record.json` in "Where the client keeps its files" (`:428-441`), and
  the by-hand fix (run the latest `Modbot-win-Setup.exe` over it, already at `:418-420`).
- `docs/content/docs/companion/preview.mdx` "Updates" (`:60-70`): the same, for a preview, and that
  going back stays on previews.
- `docs/content/docs/companion/index.mdx` (`:6-8`): one line in the install bullet.
- `docs/content/docs/companion/settings.mdx`: nothing, unless question 3 adds a setting.
- `not-built-yet.mdx`: nothing listed about this; confirmed no match for "Update".
- `src/Modbot.Companion.App/Updates.cs` header remarks (`:14-41`) and the README's feed row
  (`README.md:50`): the new file it writes and the one extra request.

## Assumptions checked:

Checked: Cloud serves only the newest release's feed (`UpdateEndpoints.cs:72-88`,
`LatestReleases.cs`); the swap replaces `current` only (Velopack overview); downgrade support and
`IsDowngrade` behaviour (Velopack specific-version page); old releases stay on GitHub (workflow has
no clean-up step); only `Updates.cs` may reference Velopack (source guard). Not checked: whether the
previous full package stays in `packages`; what `Update.exe` does when the new version's hook fails
or the new exe cannot start; Linux AppImage behaviour. All three are step 1.

## Open questions for the owner

**1. Where does "Go back" get the old version from?** The previous version is not kept on disk by
Velopack, and Cloud lists only the newest release, so the client needs a source.
- A. GitHub releases directly (client reads the release list, picks the previous full package).
  Needs GitHub reachable; sends the moderator's IP to GitHub, which downloads already do; no Cloud
  change.
- B. Keep a copy of the current full package in `%APPDATA%\Modbot\previous` before each update.
  Works offline and if a release is pulled; costs one package of disk (large).
- C. Cloud also lists the previous release per channel (small Cloud change, then like A).
- Recommendation: A. Smallest, and old releases stay on GitHub. Switch to B only if step 1 shows
  the package is already kept in `packages`, then it costs nothing.

**2. How long is Go back available?** After the 60 s health mark the version is "fine", but a bug
can show later.
- A. Always, while a previous version is known.
- B. 14 days after each update, then hidden.
- C. Only after "did not start properly" (no permanent button).
- Recommendation: B. Gives the way back the issue asks for without a button that sits there for
  good.

**3. Does the failure pop-up show in VRChat?** It is one more thing in the headset.
- A. Sidebar only.
- B. Sidebar plus the existing update pop-up once per failed version.
- Recommendation: B, because a moderator in VRChat is exactly who finds out too late; it reuses the
  "ready" pop-up so there is no new overlay panel (the every-panel rule in CLAUDE.md is met by the
  existing one).

**4. Linux AppImage in this change?**
- A. Same code, hand-tested on Windows only; Linux listed as untested.
- B. Wait until someone can test the AppImage swap.
- Recommendation: A.

## Owner's answers (2026-12-05)

1. Where Go back gets the old version: **A, straight from the GitHub release.**
2. How long Go back stays visible: 14 days (the recommended option, taken by the driver).
3. Failure pop-up: sidebar line plus the existing update pop-up (recommended, taken by the driver).
4. Linux AppImage: built in this change, tested on Windows only (recommended, taken by the driver).
