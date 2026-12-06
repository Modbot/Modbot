# Test the VR overlay without a headset (issue #13)

Plan only. No code changed. Written 2026-12-05 against `staging`.

## Goal

Every headset-panel behaviour that is checked by hand today (grab, lock, click-through "the hand",
placement, two quick grips to send it home, the saved spot) is checked by a test that runs on
Linux CI with no SteamVR, **and** the companion can check itself on a real headset PC: a button
that draws a test panel, moves it with a made-up hand, and says passed or failed per behaviour.

Not a goal: proving SteamVR draws the panel where the eyes see it. Only a headset does that.

## What exists today

The issue's premise ("only the desktop overlay has automated tests") is out of date. Most of the
headset logic is already pure and tested; what is untested is the thin layer that talks to OpenVR.

| Layer | Where | Tested? |
|---|---|---|
| Pure rules: grab, lock, click-through, resize, two-grip home, wrist/hand/head anchors | `OverlayInteraction` (`src/Modbot.Overlay/Interaction/OverlayInteraction.cs:98`, `Update(tracking, now, elsewhere)` at :217 area; hands in, placement and actions out) | Yes: `tests/Modbot.Overlay.Tests/Interaction/` (21 files, e.g. `LockAndClickThroughTests.cs` covers locked panel not picked up, no stick move/size, no two-grip home, click-through rays and bar) |
| Grip squeeze vs button | `GripHold` (`OpenVr/GripHold.cs:28`) | Yes: `OpenVr/GripHoldTests.cs` |
| Host: polls controllers, calls `Place`, raises `PlacementChanged`, toggles Lock and Click-through from the bar | `OverlayHost.PollInput` (`OverlayHost.cs:478-634`; `Place` at :542, `PlacementChanged` at :543, Lock/Click-through at :599-603) | Yes, through hand-written runtimes |
| **The seam** | `IOverlayRuntime` (`OpenVr/OverlayRuntime.cs:32-63`: `Status`, `Start`, `Poll`, `Submit`, `Show`, `Hide`, `ReadTracking`, `Place`). `OverlayHost` only holds this (`OverlayHost.cs:57`, ctor :173/:196). `HeadlessOverlayRuntime` (`OverlayRuntime.cs:679-714`) is the "no headset" one | n/a |
| Made-up hand | `MadeUpHand` (`Interaction/MadeUpHand.cs:25`): grab, carry, release, tap, scroll through the real `OverlayHost.MadeUp` hook (`OverlayHost.cs:470`, used at :519-520). Driven by the test remote (`Companion.App/CompanionHost.TestRemote.cs:60-90`; commands `grab-panel`, `move-panel`, `release-panel`, `tap-panel`, `put-back`, `state` in `Companion/TestRemote/RemoteCommand.cs:12-47`) | Yes: `TestRemote/MadeUpHandTests.cs` |
| Saved spot | `PlacementChanged` into companion settings (`Companion.App/Program.cs` ~4825-4850) | Per-panel: `Companion.Tests/Overlay/ButtonSpotsTests.cs`, `ChatSpotTests.cs`, `ResizeShapeTests.cs`, `WhileTheHandIsGoneTests.cs` |
| Other runtimes | `FallbackOverlayRuntime` (OpenVR then OpenXR, `FallbackOverlayRuntime.cs:29`) | Yes: `OpenXr/FallbackOverlayRuntimeTests.cs` with scripted runtimes |
| **Real OpenVR calls** | `OpenVrOverlayRuntime` (`OverlayRuntime.cs:130-640`), `OpenVrSession` (`OpenVrSession.cs:25`), `OpenVrSystem` (`OpenVrSystem.cs:122`, poses and `GetControllerState`), `OpenVrInput`, `DashboardRuntime` | **No.** `OpenVr/OverlayRuntimeTests.cs` only covers "no SteamVR gives a state" and key names. Nothing calls `Place`, `Submit`, `ReadTracking` through the function table |

What the real OpenVR layer does that nothing checks today:

- Function-table slot numbers: `OverlaySlot` (`OpenVrInterop.cs:166-186`) are positions copied by hand from `openvr_capi.h` for `IVROverlay_028`; its own comment says "nothing at runtime will tell you they are wrong" (`OpenVrInterop.cs:158-165`). Same for the system slots (`OpenVrSystem.cs:140-145`).
- Placement into SteamVR: width, curve, `SetOverlayTransformAbsolute` (world anchor), `SetOverlayTransformTrackedDeviceRelative` (head or hand), the "hand not tracked, wait on the head" case, re-hang on re-attach (`OverlayRuntime.cs:450-510`).
- Picture handoff: texture on Windows, `SetOverlayRaw` with BGRA to RGBA elsewhere (`OverlayRuntime.cs:615-650`; the channel swap is tested, the call is not).
- Attach, quit event, re-attach with a new generation (`OpenVrSession.cs:~120-300`).
- Tracking read: poses and controller state into `OverlayTracking` (`OpenVrSystem.cs`, `OpenVrLayouts` at :22 is pure and tested via `SteamVrInputTests`).

Other facts that shape the plan:

- 16 test files each define their own private `AttachedRuntime`/`ScriptedRuntime` copy of `IOverlayRuntime` (`ButtonHostTests`, `ChatHostTests`, `ControlHintsHostTests`, `LitTests` x3, `NotificationGrabTests`, `OverlayHostAnchorTests`, `OverlayHostInputTests`, `OverlayHostKeyboardTests`, `PanelBarInputTests`, `PopUpClickThroughTests`, `OverlayHostHiddenTests`, `PanelsWaitForAHeadsetTests`, `MadeUpHandTests`, `FallbackOverlayRuntimeTests`). They work; they just repeat.
- `OpenVrCollection` (`OpenVr/OpenVrCollection.cs`) already serialises tests that touch OpenVR's process-wide init, because a stray double init crashes the whole test process.
- Valve's `openvr_api` is vendored for win-x64 and linux-x64 (`Modbot.Overlay.csproj:33-38`), so the real library loads on Linux CI; it just finds no SteamVR (`VR_IsRuntimeInstalled` false).
- CI runs `Modbot.Overlay.Tests` on Linux (`.github/workflows/ci.yml:166`) and on Windows in release (`companion-release.yml:167-170`, :330-333). Avalonia runs headless in both (`AvaloniaTestHost.cs`).
- Spec 2026-09-16 says runtime input reading "is checked live, on SteamVR with the null driver plus a simulated controller where possible" (§4.6, lines 249-255) and "no test starts a real runtime" (§3.5, lines 126-132). That is the gap this plan closes.
- `tools/vr-shot` takes a PNG of what SteamVR shows (Windows, SteamVR running); `tools/overlay-shot` and `tools/ui-board` draw panels from made-up data. None of them test behaviour. They are looks, not checks.

## Design

### 1. The seam: one new interface, under the runtime, not over it

`IOverlayRuntime` is already the seam for the host. The missing seam is one level down, where
`OpenVrSession` calls the native library. Add:

```
internal interface IOpenVrApi
{
    bool IsRuntimeInstalled();
    nint Init(out VrInitError error, int applicationType);
    void Shutdown();
    nint GetGenericInterface(string version, out VrInitError error);
}
```

- `NativeOpenVrApi` forwards to today's `OpenVrInterop` statics. Default.
- `OpenVrSession` gets an internal constructor taking an `IOpenVrApi`; `Shared` keeps using the native one. `OpenVrSystem.Open()` and `OpenVrInput` (which also call `GetGenericInterface`) get the api passed in.
- Nothing else in the runtime changes. Every call still goes through `session.Slot(index)` and the same function-pointer casts, so the real slot indices, argument order and matrices are what the stand-in sees.

That is all of OpenVR that needs an interface: four entry points. The roughly 20 overlay slots and 4 system slots stay as they are; the stand-in provides a table behind them.

### 2. The stand-in for SteamVR

`StandInSteamVr` in the tests project (`tests/Modbot.Overlay.Tests/OpenVr/StandIn/`), implementing `IOpenVrApi`:

- Allocates native memory for two function tables (`IVROverlay_028`, `IVRSystem_026`) filled with `[UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]` static methods (Stdcall is ignored on Linux x64, so the same code runs both places). These cannot capture, so the stand-in keeps its state in one static instance, set and cleared per test, which is safe because `OpenVrCollection` already forbids parallel runs.
- Overlay side records and answers: create (key to handle), destroy, flags, sort order, width, curve, transform (absolute and tracked-device-relative, kept as the 3x4 matrix the call received), show and hide, visible, raw texture (kept as bytes), poll event (a queue a test fills; `Quit`, keyboard done).
- System side answers from a script the test sets: head pose, left and right controller poses, controller roles, and `GetControllerState` squeeze and trigger and stick. Written through the existing `OpenVrLayouts` structs, so layouts are exercised too.
- `IVRInput` is answered "not available", so the legacy controller-state path is the one used (`OpenVrSystem.cs:~190` logs this choice today). The SteamVR Input path stays a live check; see Risks.
- Helpers for tests: `Attach()`, `SteamVrCloses()`, `Head(pose)`, `Hand(side, pose, squeeze, trigger, stick)`, `LastTransformOf(overlayKey)`, `LastPictureOf(key)`, `Calls` (ordered log).

Why native-memory tables and not a hand-written `IOverlayRuntime`: the point is to run the real `OpenVrOverlayRuntime`, `OpenVrSession` and `OpenVrSystem` code, which is where slot mistakes, matrix mistakes and the re-attach rules live. A scripted `IOverlayRuntime` cannot find those, and the repo already has 16 of them.

### 3. Behaviours tested first (in this order: biggest hand-check saving first)

All of these run the chain `StandInSteamVr` to real `OpenVrOverlayRuntime` to real `OverlayHost` to `OverlayInteraction`, with Avalonia headless and the in-memory surface (`MemoryOverlaySurface`, `RawOverlayTests.cs:20`).

1. Attach and show: panel created with the right key, sort order, shown; `SteamVrCloses()` detaches and a later `Attach()` re-creates it and re-applies placement.
2. Placement reaches SteamVR: head, left hand, right hand, world anchor each produce the matrix and device index `Apply` should (`OverlayRuntime.cs:463-495`); a hand that is not tracked leaves the panel waiting on the head at the waiting width, and it hangs on the hand once tracked.
3. Grab: squeeze above `GripHold.DefaultTake` on a made-up hand over the panel, move the hand, the transform the stand-in received follows; letting go keeps it; `PlacementChanged` fires with the new placement (the saved spot).
4. Lock: with Lock on, the same squeeze and move leaves the last transform unchanged and fires no `PlacementChanged`; taps and scrolling still land.
5. Click-through ("the hand"): with it on, a ray on the panel is passed through (no tap, no grab) except on the bar.
6. Two quick grips: send an unlocked panel home (`OverlayInteraction.Home`), and a locked one nowhere; the Lock and Click-through switches survive being sent home (`LockAndClickThroughTests.cs:204`).
7. Saved spot round trip: placement to settings JSON (`OverlayPlacement.ToJson`/`FromJson`, `OverlayPlacement.cs:194-221`) back into a new runtime, and the stand-in sees the same matrix.
8. Pop-ups and button panel: the same lock, hand and grab rules apply to notification, button and each chat panel (the standing rule: every VR panel can be locked, made click-through and grabbed). One parameterised test over `OverlayKind` that fails if a new kind is added without it.

Logic tests that already exist stay as they are. These new tests only add the OpenVR layer under them; the pure rules are not re-tested.

### 4. What Linux CI can run

All of section 3. Needs no SteamVR, no GPU, no display: `libopenvr_api.so` is vendored and loads, the stand-in replaces what it would have answered, and pictures go through `SetOverlayRaw` into memory. The existing Linux CI job (`ci.yml:166`) runs `Modbot.Overlay.Tests` already, so no workflow change is expected; the builder confirms by watching one staging run. Windows release CI runs the same tests again with the Direct3D path off in these tests.

Not runnable on CI (stay as checks on a headset PC): real texture on screen, real controller bindings (SteamVR Input), WiVRn or Monado, the look of the panel in a headset.

### 5. The self-test in the companion

**What it is.** `OverlaySelfTest` in `src/Modbot.Overlay/` (public, no UI): takes an `IOverlayRuntime` and a surface, builds a throwaway `OverlayHost` for one test panel, runs a fixed script with a `MadeUpHand` through the real `PollInput`, and returns a list of results. The same class runs in two places: against `StandInSteamVr` in CI (so the self-test itself is tested), and against the real `OpenVrOverlayRuntime` on a headset PC.

**What it draws.** A small panel with the same frame, bar, Lock and hand buttons the real panels have, a title "Test panel", and a few rows of made-up names (`TestPeople`, `Companion/Overlay`, already used by test events and never sent to a server). It sits straight ahead (`OverlayPlacement.StraightAhead`, `OverlayPlacement.cs:123`) so a moderator wearing the headset sees it appear and move. It uses its own overlay key so it never touches the real panels' saved spots, and it is destroyed when the test ends.

**What it does, in order, and reports (plain words, one line each, Passed or Failed with the reason):**

| Line shown | How it is decided |
|---|---|
| SteamVR found | session open returns Running |
| Panel drawn | `Submit` accepted and the overlay is visible (`IsOverlayVisible`, slot 45) |
| Panel placed | placement applied without a failed call |
| Controllers read | `ReadTracking` gives a tracked head (hands are not required) |
| Picked up and moved | made-up grab and carry changes the placement and `PlacementChanged` fires |
| Locked | with Lock on, the same move changes nothing |
| Click-through | with Click-through on, a tap on the panel is passed through |
| Two quick grips | an unlocked panel goes home |
| Spot remembered | placement saved and read back equal |
| Put back | the test panel is destroyed, real panels untouched |

A line that cannot run (for example no head pose) says "Skipped" with the reason; the whole run says "Passed", "Failed" or "Could not run".

**Where the button lives.** On the Overlay page's Headset card, next to **Bring to me** (`Companion.App/MainWindow.Overlays.cs:93`, same card as `MainWindow.cs:1709`). Label: **Test the panel**. The result shows in the same card, one line per row above, nothing else (no explanatory text, per CLAUDE.md UI rule). The button is disabled with the card's existing no-headset state when the status is not Running, as **Bring to me** is. The same run is also a test remote command, `self-test` (`RemoteCommand.cs`, `CompanionHost.TestRemote.cs`), returning the rows as JSON, so a test copy in debug mode can be scripted and a chip can run it on the owner's PC.

**Honest limit.** The self-test proves the companion handed SteamVR the right calls and read tracking back; it cannot prove SteamVR drew it. The person wearing the headset sees the panel appear and move (the drawn panel is the proof). `tools/vr-shot` can still take a picture for a hand check.

### 6. Plain words

New names: `StandInSteamVr` (not "fake driver"), "Test panel", "Test the panel", "Passed", "Failed", "Skipped", "Could not run". Not "harness", "shim", "mock", "fixture" in UI or docs. Code comments may say "stand-in".

## Decided

- Seam is `IOpenVrApi` under `OpenVrSession` (four methods); `IOverlayRuntime` and `OverlayHost` do not change.
- The stand-in is a native function table in managed code (unmanaged-callers-only methods), in the tests project, so the real runtime code runs. Not a native library, not a separate process.
- OpenVR first. OpenXR keeps its existing scripted-runtime tests (`FallbackOverlayRuntimeTests`); a stand-in for OpenXR's Vulkan frame loop is not attempted now.
- The self-test is one class, `OverlaySelfTest`, used by CI, the button and the test remote; tests of it run against the stand-in.
- The self-test uses a made-up hand, not the person's controllers, and never touches real panels or settings; it makes up its own people and sends nothing to a server (same rules as the test remote).
- Existing 16 duplicated `AttachedRuntime` fakes are left alone in this work.
- No workflow changes unless the first staging run shows the new tests need one; tests are written, not run, by the builder (CLAUDE.md "Tests and CI come at the end"); the testing pass runs them.

## Steps

Each step is one builder run. Build checks only (`dotnet build -c Release`, plus companion typecheck for step 6); tests are written but run in the testing pass. Push to `staging`.

1. **Seam.** Add `IOpenVrApi` and `NativeOpenVrApi`; give `OpenVrSession` and `OpenVrSystem.Open`/`OpenVrInput` the api through an internal constructor; `Shared` unchanged. No behaviour change.
   Accept: `dotnet build -c Release` clean; diff touches only `OpenVr/` plus the new file; `git diff` shows each `OpenVrInterop.X` call replaced one-for-one by `_api.X`; existing `OpenVr/*Tests.cs` unchanged and still compile.

2. **Stand-in, overlay side.** `StandInSteamVr` with the overlay table and event queue, plus `OpenVr/StandInSteamVrTests.cs` tests 1 and 2 of section 3 (attach, show, quit and re-attach, placement for each anchor, hand-not-tracked wait, raw picture handoff).
   Accept: tests written and compile; stand-in table size matches the highest `OverlaySlot` used; `[Collection(OpenVrCollection.Name)]` on every class using it; one test per anchor.

3. **Stand-in, tracking side.** Add the system table (poses, roles, controller state) and the "no SteamVR Input" answer; tests of `OpenVrOverlayRuntime.ReadTracking` and the grip rule through `GetControllerState` (squeeze, button only on a Vive wand).
   Accept: `ReadTracking` test returns the head and hand poses the script set, both hands, and `Missing` for an untracked hand; squeeze test mirrors `GripHoldTests` numbers through the table.

4. **Behaviour tests, end to end.** Section 3 items 3 to 7, through real host, runtime and stand-in: grab, lock, click-through, two quick grips, saved spot round trip.
   Accept: each behaviour has at least one test that fails if its rule is removed (the builder mutates the rule once to see the test fail, reverts, and says so in the report); no test duplicates a pure `OverlayInteraction` test.

5. **Every panel kind.** Section 3 item 8: one parameterised test over `Enum.GetValues<OverlayKind>()` for lock, hand and grab (skipping documented exceptions: notification takes no input today per `OverlayKind.cs:19-24`; the test says which and why, or fails the build if that rule has changed). Also the slot-order guard if the owner agrees to vendor the header (open question 3).
   Accept: adding a fifth `OverlayKind` without handling it fails this test.

6. **Self-test class.** `OverlaySelfTest` plus `OverlaySelfTestTests` against `StandInSteamVr` (all rows Passed) and against a stand-in with no head pose (row Skipped) and one where SteamVR closes mid-run ("Could not run", panel destroyed).
   Accept: results list is data (row name, outcome, reason); the test panel's overlay is destroyed in every ending (checked on the stand-in's call log); real panel handles are never touched.

7. **Button, result display, test remote command.** **Test the panel** on the Overlay page's Headset card; result rows under it; `self-test` command in `RemoteCommand`/`RemoteCommands.Known`/`CompanionHost.TestRemote.cs`; tests for parse and for the card (render test like `Views/OverlayPageTests.cs`).
   Accept: card shows the button disabled when not Running; the page test shows the row names; parse test for `self-test`; Known list updated and its test updated; builds clean.

8. **Docs and spec.** See next section. One short design note.
   Accept: every item below done; `docs` build passes.

9. **Hand check on the owner's headset (not a builder step).** Run **Test the panel** once, then once with SteamVR closed. Report what the panel did in the headset. This is the only step that proves it works the way the owner sees it.

## Risks

- **Refactor of live overlay code (step 1).** Keep behaviour identical: the change is a mechanical swap of static calls for four forwarding calls; `NativeOpenVrApi` is a one-line-per-method wrapper; no logic moves; no slot, cast or order changes. Builder checks by reading the diff (each hunk replaces a call with its forwarder and nothing else), and the existing OpenVR tests compile unchanged. No change to `OverlayHost`, `OverlayInteraction`, `MadeUpHand` or any view. Ship step 1 alone to staging first so any regression is one small diff, and the owner's next real headset session is the first live use (the standing rule: restart the local client freely, so the builder loads it).
- **Stand-in drifts from real SteamVR.** It answers what we assume SteamVR does. Mitigation: the stand-in only records and returns plain values (no cleverness), the slot-order guard ties the table to Valve's header, and the headset step 9 stays. A test passing is not proof SteamVR agrees; the report says so.
- **Static state in unmanaged-callers-only methods.** Tests that use it must be in `OpenVrCollection` (already non-parallel). A forgotten collection attribute would crash the whole run, as `OpenVrCollection`'s comment warns. Mitigation: the stand-in's `Attach()` throws if another stand-in is live, and a test class base type carries the attribute.
- **Stdcall on Linux.** Ignored on x64, which is the only Linux target; the stand-in is not run on ARM.
- **SteamVR Input path not covered.** `OpenVrInput` (manifest, action handles) stays a live check; the stand-in answers "not available" so the legacy path is tested. Said in the report.
- **Self-test on a real headset moves a panel in front of the person.** It is a made-up hand and a throwaway panel, destroyed at the end, never saved, and the button only shows while attached. If SteamVR quits mid-run it ends as "Could not run".
- **Drift in the count of results.** Row names are data and tested; adding a behaviour means adding a row.

## Docs to update

- `docs/content/docs/companion/overlay.mdx`: the **Test the panel** button, what each row says, when it is disabled (CLAUDE.md "every feature gets a page").
- `docs/content/docs/companion/settings.mdx` test remote command table (~line 836): `self-test`.
- `docs/content/docs/companion/index.mdx`: one line for the button in the Overlay paragraph if the section lists such features.
- `.agent/specs/2026-09-16-overlay-openxr-and-interaction-design.md` §3.5 and §4.6: replace "No test starts a real runtime" and "checked live on SteamVR with the null driver" with what the stand-in now covers and what stays live.
- New short spec `.agent/specs/2026-12-05-overlay-self-test-design.md`: the seam, the stand-in, the rows, the limits (reasoning belongs in specs, not in the UI).
- `.agent/plans/` this file stays as the plan.
- `docs/content/docs/not-built-yet.mdx`: only if it lists this; builder checks and removes it in the same change.

## Assumptions checked:

- Issue text read from the API: it asks for a stand-in and a companion self-test; it says "needs a plan: how much of OpenVR, what CI can run." Checked.
- "Only the desktop overlay has tests": **wrong as stated.** 21 interaction test files and `MadeUpHandTests` cover the headset panel's logic through `IOverlayRuntime`. Checked by listing `tests/Modbot.Overlay.Tests/`. What is untested is the OpenVR call layer (no test touches `Place`/`Submit`/`ReadTracking` through the function table; grep of `OpenVr/` tests for slot or table use found none).
- The seam already exists above the runtime (`IOverlayRuntime`, `OverlayHost.cs:57`); the one below it does not (`OpenVrSession` calls `OpenVrInterop` statics, `OpenVrSession.cs:~136-140`). Checked by reading.
- Linux CI runs `Modbot.Overlay.Tests` (`ci.yml:166`) and the Linux openvr library is vendored (`Modbot.Overlay.csproj:35-38`). Checked by reading; **not** checked: that a native function table built in managed code loads and answers through `delegate* unmanaged[Stdcall]` on Linux. Step 2 starts with that smallest case and the builder stops and says so if it fails.
- The `IVRInput` fallback to legacy controller state exists (`OpenVrSystem.cs` constructor, the "legacy SteamVR controller state" log line). Checked by reading, not by running.
- Not run: no tests, no builds, no headset, nothing started. Line numbers marked `~` were read from grep output and are approximate.

## Open questions for the owner

Answer with a letter each; recommendation first.

1. **Where does the Test the panel button live?** Background: the Overlay page's Headset card already holds **Bring to me**; the Debug page only shows in debug mode.
   - A. Overlay page, Headset card (recommended: a moderator whose panel is missing can use it without debug mode).
   - B. Debug page only.
   - C. Both.

2. **How far does the self-test go on a real headset?** Background: with a made-up hand it checks the calls and the rules and the person watches the panel move; it does not check the person's own controllers.
   - A. Made-up hand only (recommended, no one needs to do anything; runs the same in CI).
   - B. Also ask the person to squeeze a real controller once ("Grab the test panel") to check their real grip; adds a step they must do and a timeout.

3. **May the tests carry a copy of Valve's `openvr_capi.h`?** Background: it lets a test compare the function-table order to the header, which catches a wrong slot number (today only a headset would). The header is BSD 3-clause like the vendored dll, already in `THIRD-PARTY-NOTICES.md`; it adds one file under `tests/`.
   - A. Yes (recommended).
   - B. No; skip the slot-order check and rely on the stand-in using the same `OverlaySlot` numbers (weaker: a wrong number in both places passes).

4. **OpenXR (WiVRn, Monado) stand-in now?** Background: that path is Vulkan plus a frame thread; a stand-in is much larger than OpenVR's and few moderators use it.
   - A. OpenVR only now (recommended); OpenXR later if it breaks.
   - B. Plan OpenXR in the same issue.

5. **Tidy the 16 repeated test runtimes into one shared one?** Background: they work; replacing them is a pure test refactor of about 15 files with no new coverage.
   - A. Leave them (recommended); the new tests use the stand-in.
   - B. A later separate chip.

Still open: none else.

## Owner's answers (2026-12-05)

The answers are the go-ahead to build.

1. **Q1: C.** The **Test the panel** button is on both the Overlay page (Headset card) and the Debug page.
   This changes: Step 7 (add the button and result rows to the Debug page as well; both call the same `self-test` command).
2. **Q2: B.** The self-test also asks the person to squeeze a real controller once ("Grab the test panel"), with a time limit.
   This changes: design section 5 and Step 6 (`OverlaySelfTest` gets a real-grip row that waits for one squeeze and times out; the row is Skipped, not failed, when the time runs out); Step 7 (result rows show it; the button tells the person to squeeze); the stand-in tests in Step 6 script a squeeze for it and a time-out case; Step 9 hand check covers it.
3. **Q3: A.** Yes, the tests may carry a copy of Valve's `openvr_capi.h` (as recommended). Add it to `THIRD-PARTY-NOTICES.md` if not already covered.
4. **Q4: A.** SteamVR (OpenVR) only now. (As recommended.)
5. **Q5:** Tidying the 16 repeated test stand-ins into one is a separate issue, not part of this plan. The new tests use the stand-in; the old copies stay.
