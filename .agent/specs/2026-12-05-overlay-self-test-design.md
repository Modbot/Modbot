# Overlay self-test and the SteamVR stand-in

Decided by the owner on 2026-12-05. Plan: `.agent/plans/2026-12-05-test-vr-overlay-without-headset.md`.

## The seam

`IOpenVrApi` sits under `OpenVrSession`, `OpenVrSystem` and `OpenVrInput`: four methods, one for each
way the code asks SteamVR for a function table. `NativeOpenVrApi` forwards to the real library and is
what `Shared` uses. `IOverlayRuntime` and `OverlayHost` do not change. A test hands the session a
different `IOpenVrApi`.

## The stand-in

`StandInSteamVr` (tests project) is a set of function tables built in managed code, so the real
`OpenVrOverlayRuntime`, `OpenVrSession` and `OpenVrSystem` run unchanged on top of it. It records every
call and returns plain values: no cleverness, so it cannot hide a mistake the real code makes. It
needs no SteamVR, GPU or display, so Linux CI runs it. Static state in the table methods means every
class using it is in `OpenVrCollection`, and `Attach()` throws if another stand-in is live.

A copy of Valve's SteamVR header (`openvr_capi.h`, with its notice in `THIRD-PARTY-NOTICES.md`) is kept in
the tests so a slot-order test ties the table to what Valve published.

Not covered: SteamVR Input (the stand-in answers "not available", so the older controller path is the
one tested), OpenXR (WiVRn, Monado), the picture on screen, how it looks in a headset.

## The self-test

`OverlaySelfTest` (`src/Modbot.Overlay/`, no UI) takes a runtime and a surface, builds a throwaway
panel straight ahead with its own overlay key, runs a fixed script with a made-up hand through the real
input code, and returns rows of name, Passed, Failed or Skipped, and a reason. The whole run is Passed,
Failed or Could not run. The test panel is destroyed on every ending. Real panels and saved settings
are never touched; it makes up its own people and sends nothing to a server.

Rows: SteamVR found, Panel drawn, Panel placed, Controllers read, Picked up and moved, Locked,
Click-through, Two quick grips, Spot remembered, Your grip, Put back. **Your grip** asks the person to
squeeze a real controller once and says which hand did.

The same class runs against the stand-in in CI, and against the real runtime from the **Test the
panel** button (Overlay page Headset card, and the Debug page) and the `self-test` test remote command.

## Limit

It proves the companion handed SteamVR the right calls and read tracking back. It cannot prove
SteamVR drew the panel; the person in the headset seeing it appear and move is that proof, and the hand
check on a headset stays.
