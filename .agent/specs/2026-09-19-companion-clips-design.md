# Clips: keeping the last few minutes on a moderator's PC

**Status:** built, 2026-09-19. Changed the same day; see below. Narrowed again on 2026-10-01 (§16)
and on 2026-10-24 (the next section).
**Reverses:** M3 client and overlay design §3.1.1 ("Screen capture — forbidden, permanently") and
§10, and evidence storage design §19 ("No automatic capture of anything").

## What changed on 2026-10-24: the companion now has one narrow upload path

Nothing below is deleted. Earlier text that says a clip "never leaves the PC", that the client "has
no upload path", or that "no endpoint" lets a companion send one is **narrowed by this section**, and
each place carries a dated note pointing back here.

The companion can upload a clip **only as the answer to a clip request the server sent to that same
device**, for one ban, kick or warning that the device's own moderator made. The answer must come:

- to the device the request was sent to, and no other;
- for that request's id, **once**;
- within **15 minutes** of the request;
- no larger than the evidence cap, **100 MB** (`EvidenceOptions.MaxFileBytes`, not raised).

A stolen device sign-in still cannot upload at will. It can answer a request the server made, for an
action its moderator really took, once, inside the window. It has no endpoint that takes a file
unprompted, and it still cannot reach the evidence store, a case file or anything else.

| What changed | Where | Why |
|---|---|---|
| **A new box on the Clips card, off by default: *Send clips for my actions automatically*.** | the moderator's own choice | Nothing is ever sent unless the moderator who made the action has switched it on. |
| **The server asks the device for a clip; it does not receive one unasked.** | `clip_request` on `/ws` and in the `/poll` answer | The request is what the upload is the answer to. Without one, there is nothing to answer. |
| **Two endpoints, `POST /api/v1/companion/clip-requests/{id}/clip` and `/answer`.** | device token | `/clip` takes the file; `/answer` says "attached", "couldn't be cut" or "clips was off" without a file. |
| **Clips go up to 10 minutes long.** | companion cut | Long enough for the lead-up and the moment, short enough to stay under 100 MB. |
| **The companion cuts 30 seconds after the action plus as much before it as fits under 100 MB.** | companion cut | The action's aftermath is always wanted; the lead-up gets the rest of the room. |
| **While a moderator's companion is in one of the group's instances, the audit log is read at least every 60 seconds.** | `AdaptivePollRate.CapForCompanion` | A request can only be sent once the server has read the action, and the footage only exists for the buffer's length. The 8-second floor is unchanged and a slower setting still wins. |

The client's declared outbound senders change with the companion step that adds the upload; the
source guard tests are updated there, not here.


## What changed on 2026-09-19, later the same day

This spec was written for a recorder that duplicated a whole monitor and had one control, on the
settings page. Three things were asked for straight afterwards, and three sections of it are now
wrong where they stand. They have been rewritten in place rather than left next to a contradiction.

| What changed | Where | Why |
|---|---|---|
| **A clip is VRChat's window, not the monitor.** | §3.1, §3.3, §5 | The monitor was named in §3.3 as the design's weak point and as the next thing to do to it. It is done. A moderator's monitor has their private messages on it; a clip made to show what somebody did in VRChat has no business carrying those. |
| **Linux was looked at properly and left alone.** | new §3.6 | The old answer was "Windows only" with no reasoning behind it. The reasoning is now written down, because "we did not try" and "we tried and it cannot be done well" are different claims and only one of them is true. |
| **A clip can be saved from inside VR.** | new §11, §10 | §10 called the missing control *"the biggest gap"* and said the feature was awkward until it was closed. The overlay panel already had a tap path; it now has a control on it. |

Everything §2 says about what the client promises, and everything §6 says about nothing leaving the
machine, is unchanged. Recording a window rather than a monitor narrows what is captured; it does
not widen anything.

## What changed after the first real build, the same evening

The feature was built and compile-checked and had never met a screen. It met one, and the clip that
came out was **black**. A moderator also asked for the name to be something they could read.

| What changed | Where | Why |
|---|---|---|
| **Nothing is written until a real picture has been captured.** | new §12 | The black clip's cause. §3.1.1's rule — write the last picture of VRChat again while VRChat is not the window in front — has no last picture before the first one, and the buffer it was writing instead was empty. |
| **The graphics card is chosen, not taken.** | §3.1, §12.2 | A screen can only be handed over by the card it is plugged into, and the device was being made with no card named. On a two-card laptop those are routinely not the same card. |
| **The recorder says what it is doing, in the log file.** | §12.3 | A black clip looks exactly like a good one until somebody opens it, and the file says nothing about why. |
| **A clip is named after the world.** | new §13 | `The Black Cat_98874_2026-09-19 18-02-29.mp4`. The old name was the moment with the instance id stuck on the end, and the world name was being read out of VRChat's log and thrown away. |

## What changed after the second real build, later the same evening

The black clip was fixed and a real clip came out. **VRChat's picture filled a quarter of it**, in
the top-left corner, with the rest black. That is §14, and it moved one more decision.

| What changed | Where | Why |
|---|---|---|
| **The picture is scaled into the frame, rather than drawn at whatever size it comes out at with the rest painted black.** | §3.1, §5.1, new §14 | The arithmetic that picked a size could only halve, so the picture only ever filled the frame when the window happened to be an exact number of halvings bigger than it. One odd pixel was enough to force a halving too many and drop the picture to a quarter of the frame. Padding was also the wrong answer on its own terms: a window that changes size should change the scale, not the amount of black. |
## What changed when clips gained sound, the same day

A clip was a silent picture. It is not any more, and this is the largest of the day's changes to
what a clip *is*: §2, §5 and §9 all said, in so many words, that sound was the one thing this
feature would never take.

> *"Clipping needs to only get VRChat source audio and optional Discord audio if it's checked in
> settings by default off. but no other system audio like music or etc"*

| What changed | Where | Why |
|---|---|---|
| **A clip carries VRChat's own sound.** | new §14, §2, §5 | A silent picture of somebody being abusive shows nothing. What people said is most of what a clip is evidence *of*, and the feature was half-built without it. |
| **Discord's sound is a second switch, off.** | §15.5 | Discord is a second program and a second set of people, some of whom were never in the instance. |
| **Nothing else the machine is playing, ever.** | §15.1, §15.6 | The route that hands over the speakers — music, a browser, every notification sound — is banned everywhere, including in the file that records. It is a fact about which call is made, not a promise about filtering. |
| **The sound is lined up with the picture by counting samples, never a clock.** | §15.4 | A sample lost per picture is a clip whose voices are a second behind the mouths by the time anybody watches it, and the mistake is invisible until then. |
| **Three promises were narrowed and one was widened.** | §15.6 | "No sound, at all" is gone from the source, the documentation site, the privacy policy and the security page. In its place: two named programs, no microphone, and nothing still leaving the PC. |

## What changed on 2026-10-01: the server may learn a clip exists

§6 said no clip, no frame, *and no fact that a clip exists* leaves the PC. The first two still hold.
The third is narrowed by §16, behind a box that is off, so a clip saved in a group's instance can be
listed on the right case files and recognised when a moderator attaches it.

| What changed | Where | Why |
|---|---|---|
| **A third box on the Clips card, off: *Tell the group's Modbot when I save a clip*.** | §16.1 | The server never learned a moment was marked, so a case file could not say a clip existed and attaching meant hunting the folder. |
| **What is sent: who, where, when, and the file's SHA-256 and size.** | §16.1 | The fingerprint is what lets a browser upload be recognised as this clip without the device token ever touching evidence. |
| **The case file lists clips saved while its person was there, and checks the file on Attach.** | §16.2 | "Clip saved on Alex's PC at 21:14 (not uploaded)", and a matched file kept as captured. |
| **Copy crash details, on the Log page.** | §16.3 | VRChat's staff ask for the instance, the people, the avatars and the log when somebody reports a crasher. The companion holds all four. Copied, never sent; the clipboard ban narrowed to one write-only file. |

---

## 1. What was asked for, and what this is

A moderator asked for a rolling recording of the last two to five minutes, kept while VRChat is
running, saved as a clip when something happens, off unless switched on, and efficient — their frame
rate matters more than the clip's quality. The folder is configurable and defaults to the machine's
own Videos folder plus `Modbot Clips`.

That is what this builds. It is not an addition; it is a reversal, and §2 says so plainly because
leaving the old sentence standing next to code that contradicts it would be worse than never having
written it.

---

## 2. The promise this narrows, and why

Until today the client said, in its own source and on its own documentation site, that it **never
captured the screen, by any route, for any reason**. That was not a passing remark. It was one of
four claims the client's whole argument for being trustworthy rested on, beside "it never reads the
keyboard", "it never records sound" and "it reads one folder". The argument runs: this program is,
feature for feature, shaped like an infostealer — it runs unattended on a personal machine, watches a
file, and posts what it sees to a server — and what separates it is that its behaviour is **bounded
and checkable**. Screen capture was the capability that would have completed the resemblance.

M3 §3.1.1 said the forbidden thing was *"a program that takes images off someone's machine without
them choosing each one."* Read closely, that sentence is doing two jobs: forbidding capture, and
forbidding **taking images off the machine**. This change keeps the second job entirely and narrows
the first.

What survives, unchanged:

- **Nothing recorded ever leaves the PC.** No clip, no frame, and no fact that a clip exists is sent
  to a paired server, to Modbot Cloud, or anywhere else. The client has no upload path and did not
  gain one (§6). *(2026-10-01: "no fact that a clip exists" is narrowed by §16 — behind a box that is
  off, the group's own server may be told a clip was saved, with its fingerprint. The clip itself
  still never leaves.)* *(2026-10-24: narrowed again. A clip can leave, but only as the answer to a
  clip request the server sent to this same device for one of its moderator's own bans, kicks or
  warnings: once, within 15 minutes, up to 100 MB, and only with *Send clips for my actions
  automatically* switched on, which it is not by default. The client still has no way to send a clip
  unasked.)*
- **Attaching evidence to a case is still a deliberate human action** taken in Modbot's web
  interface, in a browser, by choosing a file.
- **VRChat's screenshot folder, and Pictures, Documents and the Desktop, stay out of bounds.** The
  client still never *reads* an image it did not make.
- ~~**Sound is still never recorded, at all.**~~ **This did not survive.** Clips gained sound later
  the same day, and §14 is the whole of that argument. What survives of it: **no microphone is
  opened for a clip**, **nothing else the machine is playing is ever recorded**, and everything
  above about nothing leaving the PC is unchanged.
- **The keyboard, the clipboard and the process list are all still untouched.**

What changes: **with a switch a person turned on themselves, while VRChat is running, the client
keeps the last few minutes of VRChat's own window, on that person's own disk.**

The narrowing is shaped so it stays answerable. "Show me where this program records" has a one-word
answer — `ScreenRecording.cs` — and `CompanionSourceGuardTests` fails the build if any second file
the client ships learns to. That is the same shape as the existing carve-outs for the installer
(`Updates.cs`), the link registration (`UrlSchemeRegistration.cs`) and the startup entry
(`StartupRegistration.cs`).

---

## 3. How it records, and what was rejected

### 3.1 Chosen: DXGI desktop duplication, cut down to VRChat's window, into Windows' own H.264 encoder

- **Capture.** `IDXGIOutput1::DuplicateOutput` on the monitor VRChat's window is on. Windows hands
  over a copy of a frame the desktop compositor has already drawn, on the GPU, only when something
  changed. Nothing is drawn, and no window list is enumerated.
- **Which monitor, and which graphics card.** Every card's outputs are walked, the one whose
  rectangle holds the middle of VRChat's window wins, and the Direct3D device is made **on the card
  that owns it**. That closes the "may record the wrong monitor" gap this spec used to list under
  §10, and it closes a second one found on the first real build — see §12.2.
- **Which part of it.** VRChat's window. `FindWindowW` by class and title gives one named window;
  `GetClientRect` and `ClientToScreen` give where its picture is; the copy off the duplicated
  desktop is that box and nothing else. The box is clamped to the monitor's own picture before it
  is used, because the numbers come from Windows about another program's window and a box running
  past the end of a texture is a crash on somebody's PC rather than a wrong pixel.
- **Shrinking, and filling the frame.** The window's box is copied into a texture with a mip chain
  and the graphics card generates the chain itself (`GenerateMips`). The **frame's** size is fixed
  once, from the window as it was when recording started, halved until it is no wider than 1280 and
  trimmed to even because H.264 will not take odd sizes: a 2560×1440 window records at 1280×720, a
  1920×1080 one at 960×540. Every frame after that, `ClipWindowRule.Fit` scales the window as it is
  **now** to fill that frame — by the same amount across and down, so nobody is stretched — reading
  the last mip level that is still no smaller than the size being drawn, so the card does every
  halving it can for free and the processor is left with a step of less than half. When the window
  has not changed size that step is nothing at all and the pixels are copied straight across.
  `ClipPicture` is the step when there is one: four pixels blended into each one it writes, which
  is the only part of a frame the processor touches beyond the copy it was already making. §14 is
  what this replaced and why.
- **Encoding and writing.** Media Foundation's sink writer, with
  `MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS` set, so the graphics card's own encoder (Quick Sync,
  NVENC, AMF) is used when the machine has one and Microsoft's software encoder when it does not.
  BGRA goes in; H.264 in an `.mp4` comes out; Media Foundation inserts the colour conversion itself.
  15 frames a second, 1.5 Mbit/s.
- **The rolling window.** Two files, staggered by half the chosen length. Each runs for the full
  length and is then replaced by a fresh one; whichever has been running longer therefore always
  holds between half and all of the chosen length, ending now. **Save a clip** closes that one, moves
  it into the clips folder, and starts it again.

Why two files rather than one buffer: a single file that rotates gives a clip of anywhere between
zero and the full length, and zero is the case a moderator gets when they press Save just after a
rotation — which is the one moment they are most likely to press it. Two staggered files remove that
case with no container surgery and no concatenation. The cost is that each frame is encoded twice,
which at 960×540 and 15 frames a second is small enough to be the right trade (§4).

Saving twice inside a minute gives a shorter second clip, because the first save is what started
that file. That is stated on the documentation page rather than hidden.

#### 3.1.1 What a crop can and cannot keep out, honestly

A crop takes a rectangle out of a picture the desktop already drew. Whatever the desktop drew
*inside* that rectangle is in the clip. So:

- **Outside VRChat's window: never in the clip.** A second monitor, a Discord window beside the
  game, the taskbar, a browser on the other half of the screen — none of it, at any time.
- **Drawn on top of VRChat while VRChat is in front: in the clip.** A chat program's in-game
  overlay, Steam's overlay, a Windows notification, a window somebody pinned always-on-top, and
  Modbot's own panel over the game. These are a small and mostly deliberate set.
- **While VRChat is not the window in front: nothing new is copied at all.** The last picture of
  VRChat is written again, at the same rate, until VRChat is back.

That third rule is what makes the crop worth having rather than merely cheaper. VRChat's own
default is borderless fullscreen, so its window covers the whole monitor, and a plain crop would
therefore record the whole monitor any time the moderator alt-tabbed — which is constantly, and is
exactly when their private messages are on the screen. Holding the last frame instead costs a few
frozen seconds in a clip and removes the entire category.

The cost of holding is stated rather than hidden: a moderator who is in Discord the whole time gets
a clip that is a still picture. That is a bad clip, and it is not somebody else's messages.

**And there is a fourth case the first three did not name**: a moderator who has been in Discord
*the whole time since recording started*. There is then no last picture to hold, and what was being
written instead was an empty buffer — a clip of the right length, entirely black. That is §12, and
it is the reason this rule now has a condition on it: the hold only ever repeats a picture that
exists.

**What a crop still cannot do that window capture could**: an overlay drawn over VRChat is in the
clip. §3.3 says why that was not worth the price this time.

### 3.2 Rejected: a bundled ffmpeg run as a process

`CompanionSourceGuardTests` bans `System.Diagnostics.Process` anywhere the client ships, and that ban
is one of the things separating this program from the thing it is shaped like. Widening it to run a
bundled encoder would have meant the client could start a program again — a far larger reversal than
the one being made, and reached for convenience rather than need. It would also have meant shipping
an LGPL/GPL binary in a Velopack installer and carrying its licensing.

**The Process ban is untouched by this change.**

### 3.3 Rejected, twice: Windows.Graphics.Capture

`Windows.Graphics.Capture` captures a window itself rather than the part of the screen it sits in,
so an overlay drawn over VRChat is *not* in the result. It is the only route that is correct under
that case, and it was looked at again on 2026-09-19 with the crop in hand. It is still not here,
for a different and better-understood reason than the first time.

**The target framework is the whole of it.** Reaching a WinRT API from C# needs a Windows-version
target framework — `net10.0-windows10.0.19041.0` or later. `Modbot.Companion.App` is a plain
`net10.0` project because the same project publishes the Linux client. The three ways out each
fail on something concrete:

- **Multi-target, or switch the framework on the runtime identifier.** The release workflow does
  build Windows and Linux as separate jobs, so a `RuntimeIdentifier`-conditional framework would
  produce the right thing in CI. It would also mean that a plain `dotnet build -c Release` — the
  check every agent runs before pushing, and the one a contributor runs on their own machine —
  builds the *Linux* flavour, with every line of capture code behind `#if WINDOWS` and therefore
  never compiled. Code that the ordinary build does not compile is code nobody finds out about
  until a release, and this is code that touches COM and a graphics device.
- **A separate Windows-only assembly.** A `net10.0` executable cannot reference a
  `net10.0-windows` one at all, so this is the previous option with an extra project. It also puts
  the recording outside `Modbot.Companion` and `Modbot.Companion.App`, which is precisely the two
  directories `CompanionSourceGuardTests` scans — the guard that makes "show me where this program
  records" have a one-word answer. Moving the capability outside the guard to get the capability is
  the wrong trade.
- **Raw COM: `RoGetActivationFactory`, `IGraphicsCaptureItemInterop`, `Direct3D11CaptureFramePool`,
  `IDirect3DDxgiInterfaceAccess`, hand-written vtables.** Several hundred lines where a wrong slot
  is memory corruption at run time rather than a compile error, and none of it can be run once
  before shipping, because there is no screen in CI.

Against that: the crop is about forty lines of ordinary Win32 on top of the duplication that was
already working, its rules are arithmetic that `ClipWindowRuleTests` checks without a screen, and
the one case it gets wrong — something drawn over VRChat — is a small, mostly deliberate set
(§3.1.1).

**It stays the better answer and it stays written down.** If the client ever needs a Windows-only
assembly for another reason, this moves into it.

### 3.4 Rejected: one encoder feeding a keyframe-aware buffer in memory

The tidiest design on paper: encode once, keep the encoded frames in memory in a ring bounded by
time and bytes, and on save hand them to a sink writer that re-muxes without re-encoding. One encode
instead of two, and nothing on disk at all until a clip is saved — the strongest privacy story of
any option here.

It needs the encoder driven as a Media Foundation transform by hand, keyframe positions tracked so
the ring can be trimmed to a decodable start, and a second pass-through writer for saving. That is
several hundred more lines of COM interop that cannot be run once before shipping. The two-file
design reaches the same product behaviour with a typed API and an obvious failure mode.

Worth revisiting alongside §3.3, since both are the same kind of work.

### 3.5 Rejected: a managed encoder

There is no usable pure-managed H.264 encoder for .NET. The alternatives are motion-JPEG in an AVI —
roughly ten times the size for worse pictures, and all of it on the CPU — or OpenH264, which is a
native library with its own binary-distribution licensing. Windows already has an encoder, usually on
the GPU.

### 3.6 Rejected: recording on Linux

Recording is Windows-only, and this section exists because "we did not try" and "we tried and it
cannot be done well" are different claims. The second one is the true one.

**Capturing is possible.** VRChat runs under Proton, so its window is X11 or XWayland, and there
are two real routes: `XComposite` plus `XGetImage` or the shared-memory extension for one window
on X11, and the `org.freedesktop.portal.ScreenCast` portal over D-Bus, feeding a PipeWire stream,
on Wayland. Both are work — two display servers, two code paths, a permission dialog on one of them
that has no equivalent anywhere else in this client — but neither is the blocker.

**Encoding is the blocker, and it has no way out.** Windows was easy because Windows *has* an
encoder: Media Foundation's sink writer is part of the operating system, is reached through a typed
managed API, and uses the graphics card's own encoder when there is one. Linux has no such thing
within reach:

- **Running ffmpeg as a process** is what everybody does, and this client may not.
  `CompanionSourceGuardTests` bans `System.Diagnostics.Process` across every file the client ships,
  with no exception — the one carve-out is that Velopack's library starts Modbot's own updater, and
  even there the client's own code never names `Process`. That ban is one of the handful of things
  separating this program from what it is shaped like (§3.2). It was not widened for Windows and it
  is not being widened for Linux.
- **Linking libavcodec, or libva, by hand** avoids the process ban and buys three new problems:
  shipping a GPL or LGPL native library in the Linux package and carrying its licensing, several
  hundred lines of hand-written interop against a C API with no compile-time safety, and a
  dependency on whatever those libraries happen to be on the machine.
- **A managed encoder** does not exist (§3.5), and that answer is not platform-specific.

**So: whole screen instead?** No. The encoder problem is the same whether one window or one screen
is being encoded, so "whole screen if you cannot do window-only" does not help — it was never the
capture half that was blocking.

**The decision.** Linux keeps saying *"Keeping the last few minutes only works on Windows."* A
half-working recorder that produced corrupt files, or one that silently did nothing, would be worse
than one honest sentence, and everything else on the Linux client works exactly as it does on
Windows. `RecordingIsWindowsOnlyAndSaysSoRatherThanFailingQuietly` keeps that sentence in place and
keeps `ffmpeg` and `libavcodec` out of the client.

**What it would take, if somebody wants it later**, in order of what has to be decided rather than
written:

1. A decision about the encoder that is not "start a process". Realistically: a small vendored
   native library with its own licence review and its own entry in `THIRD-PARTY-NOTICES.md`, plus
   interop that nothing in CI can run.
2. An X11 path, XComposite for a single window, which covers Proton on X11 and XWayland.
3. A Wayland path through the screencast portal, including what the client does about a permission
   dialog the first time — a thing no other part of this client has ever needed.
4. A machine with a headset, VRChat under Proton, and somebody willing to watch the frame rate.

Item 1 is the one that decides it, and nothing about it has changed since this spec was written.

---

## 4. What it costs while a VR game is running

This is the part the request was most specific about, so it is the part with the most conservative
numbers. **None of these have been measured on a machine running VRChat**; they are estimates from
the shape of the work, and measuring them is the first thing to do when somebody has a headset and a
build.

| Work | Estimate |
|---|---|
| Two H.264 encodes at 960×540, 15 fps, 1.5 Mbit/s, on a GPU encoder | ~1–2% of the encoder block; no effect on the 3D queue |
| The same two on Microsoft's software encoder (no GPU encoder present) | ~2–5% of one core |
| Copying the frame off the GPU and into memory, 15 times a second | ~31 MB/s of copying, ~1–2% of one core |
| Mip generation on the GPU | a fraction of a millisecond per frame |
| Writing to disk | ~380 KB/s across both files |
| Memory | one frame buffer, about 2 MB |
| Disk while recording | two files, at most about 112 MB together at five minutes |

Four things keep this low, and each is a deliberate choice rather than a default:

1. **15 frames a second, not 60.** Enough to see what somebody did; a quarter of the work.
2. **At most 1280 pixels wide.** The shrinking happens on the GPU before anything is read back, so
   the expensive part — copying pixels into main memory — is done at the small size.
3. **The graphics card's own encoder when there is one.** That is the difference between a percent
   and several.
4. **Its own thread, below normal priority.** Nothing here can hold up the loop that reads VRChat's
   log and reports presence, which is the job that cannot be filled in later.

The honest risk is the hardware encoder session limit. A machine already running OBS and Discord
screen-share may have no encoder session left, in which case Media Foundation falls back to software
and the cost moves to the CPU column above. It does not fail.

---

## 5. What is recorded, and what is not

**Recorded:** VRChat's own window, at most 1280 pixels wide, 15 frames a second, while VRChat is
running, while the switch is on, and while VRChat is the window in front. Anything drawn on top of
VRChat while that is true is inside its window and is therefore in the clip; §3.1.1 is the honest
account of that, and the documentation page says the same thing in a moderator's words.

**And VRChat's own sound** — which in an instance is the voices of the people around the moderator
— for as long as the picture is being recorded, whether or not VRChat is the window in front.
**Discord's sound too, if the moderator ticked that box.** §14.

**Not recorded, and each for a reason:**

- **Nothing outside VRChat's window.** Not another monitor, not a window beside the game, not the
  taskbar. And nothing at all while the moderator is working in another program: the last picture
  of VRChat is written again instead, so a clip cannot pick up whatever they alt-tabbed to. This is
  the thing that changed on 2026-09-19, and the reason it matters is that VRChat's own default is
  borderless fullscreen, which means "the window" and "the monitor" would otherwise be the same
  rectangle at exactly the wrong moment.
- **Nothing else the machine is playing.** Not music, not a browser, not another chat program, not
  Windows' own sounds — and there is no setting that could ask for any of them. §14 is the whole of
  it.

  This bullet has been rewritten twice in one day and both rewritings are worth keeping, because
  the sentence that was here at breakfast is the one a suspicious reader will find quoted
  somewhere. It first read *"the ban on every microphone, line-in and loopback API is untouched and
  still total"*; the listening design narrowed that by one file so a moderator in a headset can say
  "Modbot, clip that". It then read *"a clip records no sound"*, and **that stopped being true too**
  — a moderator asked for clips to carry VRChat's sound, and a silent picture of somebody being
  abusive shows nothing.

  What is left of the original, and is what this bullet is now about: **no microphone is opened for
  a clip**; **only two named programs can be recorded, VRChat always and Discord only when somebody
  ticked that box**; and **nothing anywhere in the client can send a recording of a voice** — the
  clip stays on the moderator's own disk, exactly as §6 says, and the one file allowed to open a
  microphone still cannot write a file or reach the network.
- **No keyboard**, no clipboard, no list of other programs and no list of their windows. Finding
  VRChat's window is one named ask for one named window — `FindWindowW` with VRChat's class and
  title — and never a walk over what else is open.
  `TheOnlyFileThatAsksWindowsAboutVRChatsWindowIsScreenRecordingCs` holds that to one file, the same
  shape as the recording itself.
- **Nothing read out of any folder.** VRChat's screenshot folder, Pictures, Documents and the Desktop
  are still banned everywhere in the client, including inside the file that records.
- **Nothing while VRChat is not running.** The client knows VRChat is running because lines are
  arriving in VRChat's own log (`LogHealth`) — never by looking for a running program, which would
  mean taking the one capability that is still banned outright in order to learn something already
  known. VRChat closing stops the recording and deletes the two rolling files.

A log the client has stopped understanding still counts as VRChat running. Lines are arriving, so the
moderator is in a world, and somebody whose client needs updating should not also quietly lose the
recording they switched on.

### 5.1 What a window that will not stay still does

Recording a window rather than a monitor brings four cases a monitor never had. None of them may
end as a corrupt file, because a clip nobody can open is worse than no clip.

| What happens | What the recorder does |
|---|---|
| **VRChat is not running yet.** The log has started moving but no window exists. | Nothing is recorded and no encoder is opened. The settings screen and the overlay both say *Waiting for VRChat's window*, and **Save a clip** cannot be pressed. It is its own state rather than a failure, because the recorder is the thing that asks Windows for the window, and taking it down for not having found one would rebuild it once a second for as long as VRChat took to draw. |
| **The window closes part way through.** | The last picture is written again. The recorder is not stopped by this; VRChat's log going quiet is what stops it, which then deletes the two rolling files. One rule about the recorder's life, in the place that already had it. |
| **It is minimised, or dragged onto another screen.** | The last picture again. A minimised window has no picture, and a window on another monitor is not in the duplication being read. |
| **Its size changes** — alt-tab, a resolution change, a window dragged bigger. | The frame keeps its size and the picture is **scaled** to keep filling it. The encoder is told a frame size once and a video file cannot change size part way through, so the alternative was closing both files and opening two new ones, which throws away the minutes a moderator is about to want. A resize costs a scale; it never costs the file, and it does not cost a black border either (§14). |
| **Its shape changes** — a wide window dragged tall. | Scaling is by the same amount across and down, because stretching somebody in a clip is worse than a strip of black. So something is left over, and it is the smallest it can be and is split evenly on both sides. Going back to the shape the clip started at removes it entirely. |

`ClipWindowRuleTests` checks all of this without a screen, which is the reason the decisions live in
`ClipWindowRule` rather than inside the capture loop.

**One thing that is not handled, and cannot be from here.** Windows reports a window's size in the
DPI context of the asking program. Modbot's window is per-monitor DPI aware, as Avalonia's Windows
backend sets up, so the numbers and the duplicated desktop are both in real pixels — but if that
ever stopped being true on some machine, the box would be the wrong size. It would be a wrong crop
and never a crash, because the box is clamped to the monitor before it is used (§3.1).

---

## 6. When anything leaves the machine: never

*(2026-10-01: narrowed by §16. The clip itself still never leaves. That a clip exists, with its
fingerprint, now can — to the group's own server, behind a box that is off. Read the rest of this
section as the reasoning that still decides what the device token can and cannot do.)*

*(2026-10-24: narrowed again, and this heading with it. The clip can now leave, but only as the
answer to a clip request the server sent to that same device, for one ban, kick or warning, within
15 minutes, once, up to the 100 MB evidence cap, and only if the moderator switched on *Send clips
for my actions automatically* (off by default). Point 1 below is no longer literally true: the
device token has two endpoints for this, `POST /api/v1/companion/clip-requests/{id}/clip` and
`/answer`, and nothing else. Point 2 still decides the shape: a stolen sign-in cannot upload at will,
only answer a request for an action its moderator made. The earlier text stays as the reasoning.)*

*(2026-12-08: narrowed once more, by owner decision. The companion may send one more thing of its
own: the **text** of a saved clip, the words written out on the PC after the clip was saved (Dictate's
speech model, on that PC's processor; nothing goes to an outside service to get them). It goes with
`POST /api/v1/companion/clip-texts`, to the paired server whose group owns the instance and no other,
only while **Tell the group's Modbot when I save a clip** is ticked, once per clip, as text only: the
clip's SHA-256, the world, the instance and the words, up to 60,000 characters. The server keeps it
only when the device's owner reported saving a clip with that hash in that world and instance
(`InstanceClipSaved`), so a stolen token cannot put words under a clip nobody reported, or under
somebody else's. It is stored under the hash (`evidence_clip_texts`) and shown on a case file that
holds that clip, to people who may see evidence; it is deleted when the clip's bytes are destroyed.
It does not make the device token able to upload a clip, a frame or any sound, or to touch evidence,
and point 2 still decides the shape. The declared outbound senders are now eighteen, the new one
being `ClipTexts.cs`.)*

**No clip, no frame, and no fact that a clip exists is sent anywhere.** Not to a paired server, not
to Modbot Cloud. The client's eight declared outbound senders are unchanged and no ninth was added;
`OnlyTheEightDeclaredPlacesMakeOutboundRequests` still passes.

This was a decision, not an oversight, and the request did ask for clips to be "sent up to server".
Three things decided it:

1. **The companion's credential cannot do it.** A paired device's token is ingest-scoped: it can
   submit presence facts and nothing else. Evidence uploads (`/api/evidence/uploads`) require a
   signed-in moderator holding `ModbotPermissions.UploadEvidence`. There is no endpoint a companion
   could call.
2. **Giving it one would be a real escalation.** A device token that can push video into a group's
   evidence store makes a stolen token far more dangerous than one that can only say who joined an
   instance. That is a change to the client's security model, not a feature of a recorder.
3. **A server may have no evidence store configured at all**, in which case there is nowhere for it
   to go.

So a clip is a file on the moderator's PC. Attaching it to a case is what it always was: a person, in
Modbot's web interface, in a browser, choosing a file. `video/mp4` is already an accepted evidence
type, so a saved clip attaches with no server change at all.

**Tying a clip to a ban or a kick is not built, and could not be from the client as it stands.** No
ban or kick reaches the companion. The live events a paired server pushes are presence only — joined,
left, already here, flagged join, watch stopped — and there is no ban control anywhere in the client
or its overlay. Building the tie would need a new live event kind pushed to companions *and* the
upload credential of point 2. What is built instead: the moderator presses **Save a clip**, the file
is named after the moment and the instance so the right one is findable afterwards, and the save is
written into the client's own journal so the Events page shows it happened. The seam for an automatic
save is one call.

---

## 7. The folder, and what stops it growing forever

**Default:** the machine's own Videos folder, asked of the operating system rather than spelled out,
plus `Modbot Clips`. Asking Windows means a profile on another drive, or a Windows in another
language, lands in the right place. A machine with no Videos folder — ordinary on a server-style
install and on Linux — falls back to Modbot's own folder under the user profile.

**Configurable** on the settings screen. Blank means the usual place, and the usual place is stored
by storing nothing, so a path is never pinned into `settings.json` where it would stop following the
machine.

**A folder that cannot be written to is a sentence on the settings screen, never a crash.** The check
creates the folder and writes and deletes one empty file, because the answer that matters is whether
a file lands — a permissions check that says yes on a full or read-only drive is the wrong answer
arriving too late. A read-only drive, a removed USB stick or a typo all come back the same way, and
everything else in the client carries on.

**What limits growth**, in three separate places:

1. **The rolling files are not clips.** Exactly two exist, each replaced as it fills, both deleted
   when recording stops, when VRChat closes, and when the client quits. They live under
   `%APPDATA%\Modbot\clips` and never in the moderator's own folder.
2. **Saved clips have a limit on the folder**, `keepGigabytes`, five by default. Before a clip is
   saved, the oldest clips are deleted until the folder plus the new clip fits. Only files Modbot
   wrote — `.mp4` files in that folder — are ever counted or deleted; somebody else's videos sitting
   in the same folder are not Modbot's to touch.
3. **The newest clip is never deleted to make room.** A limit smaller than one clip would otherwise
   delete the thing that was just saved, which is the one outcome somebody who pressed Save must not
   get.

`keepGigabytes` has no control on the settings screen — the screen has the switch, the minutes and
the folder, and a fourth number would be a knob most people never touch. It is in `settings.json` and
on the documentation page for somebody with a small disk.

---

## 8. Off by default

`clips.on` is `false`, a missing `clips` object means off, and with it off **no recorder object, no
Direct3D device, no encoder and no thread is built at all** — the same shape as the three overlay
switches, and for the same reason: off is a person saying they do not want this, so the honest answer
is to do none of the work.

A client updated into a version that can record therefore does not start recording. A recorder that
started on first run would be precisely the surprise the old promise existed to prevent, and
`TheRecorderIsOnlyEverBuiltInOnePlaceAndIsOffUntilItIsSwitchedOn` fails the build if the default ever
moves.

---

## 9. Every place the old promise appeared, and what it says now

| Where | Kind | What it said | What it says now |
|---|---|---|---|
| `src/Modbot.Companion.App/Program.cs` §"It never captures the screen" | class doc | "It never captures the screen. Not the desktop, not a window…" | Rewritten: what can be recorded, that it is off unless switched on, what is recorded and what is not, where it is written, and that nothing leaves the machine |
| `src/Modbot.Companion.App/Program.cs` "What it writes to your disk" | class doc | listed three things plus the voice | also names the two rolling files under `clips` and that they are deleted |
| `src/Modbot.Companion.App/Program.cs` "What leaves the machine" | class doc | "Never chat, screenshots, keystrokes…" | "never a recorded clip or any other picture of your screen" — still never |
| `src/Modbot.Companion.App/MainWindow.cs` class doc | class doc | "There is no screen capture… and will not get" | Rewritten: what the Clips card does, that no clip is uploaded, that attaching is still a file chosen in a browser |
| `src/Modbot.Companion.App/MainWindow.cs` "What it does not read" card | **UI text** | "It does not capture the screen, read your screenshots folder…" | Says it records VRChat's window and whatever is drawn over it, only with Clips on, only while VRChat runs, never the sound, and that nothing leaves the PC |
| `tests/…/Guards/CompanionSourceGuardTests.cs` `NothingTheClientShipsCanCaptureAScreen` | test | total ban | Replaced by `TheOnlyFileThatCanRecordIsScreenRecordingCs`: exactly one file, and the ban list grew to cover the routes that file uses |
| `tests/…/Guards/CompanionSourceGuardTests.cs` `ScreenshotFolders` | test | banned `MyVideos` with Pictures, Documents, Desktop | `MyVideos` moved to its own rule, `TheOnlyFileThatNamesYourVideosFolderIsClipsFolderCs`; the rest still banned everywhere |
| `tests/…/Guards/CompanionSourceGuardTests.cs` `NothingTheClientShipsCanRecordSound` | test | total ban | Unchanged by *this* spec. Narrowed later the same day by the listening design (2026-09-19) to `TheOnlyFileThatCanListenIsPhraseListeningCs`: one file may open a microphone, nothing may keep or send what it hears, and a clip still records no sound |
| `docs/content/docs/companion/install.mdx` | docs | "It does not read chat, your friends list, the screen…" | Names Clips, off by default, and links the new page |
| `docs/content/docs/companion/clips.mdx` | docs | — | New page: the whole of it, for a suspicious reader |
| `docs/content/docs/companion/settings.mdx` | docs | — | The `clips` rows added at the end of the settings-file table |
| `docs/content/docs/privacy.mdx` | docs | companion section | Says what is recorded, that it is off by default and that no clip leaves the PC |
| `docs/content/docs/security.mdx` | docs | companion section | Same, framed as what a stolen device token cannot reach |
| `PRIVACY_POLICY.md` | policy | had no screen claim at all | Gains one that is true |
| `.agent/specs/2026-09-10-m3-client-overlay-design.md` §3.1.1, §10 | spec | "forbidden, permanently" | Marked as narrowed by this spec, with the date and what survives |
| `.agent/specs/2026-09-13-evidence-storage-design.md` §19 | spec | "No automatic capture of anything" | Same, and the half that is still true — nothing uploaded — called out |
| `src/Modbot.Landing/` | marketing | made the "reads only the log" claim, never the capture one | Left alone: it never made the claim, and it is still true that the companion reads only the log |
| *(2026-10-24)* this spec §2, §6 | spec | "Nothing recorded ever leaves the PC"; "When anything leaves the machine: never" | Marked as narrowed, not deleted: a clip leaves only as the answer to a server clip request to that device, once, within 15 minutes, up to 100 MB, with *Send clips for my actions automatically* on |
| *(2026-10-24)* `.agent/specs/2026-09-13-evidence-storage-design.md` §19, §12.4 | spec | "nothing uploaded"; the evidence store has no companion path | Marked as narrowed with the same wording |
| *(2026-10-24)* `src/Modbot.Companion.App/` class docs and the Clips card, `CompanionSourceGuardTests.cs` "eight declared outbound senders", `docs/content/docs/companion/clips.mdx`, `privacy.mdx`, `security.mdx`, `PRIVACY_POLICY.md` | source, UI text, tests, docs | "no clip leaves the PC" | Not changed by the audit-pacing step. Each moves with the step that builds the part it describes (companion, web, docs) |

The landing site is the one row where the answer is "no change", and it is in the table so that
somebody checking can see it was looked at rather than missed.

### 9.1 And what the window change moved again, the same day

| Where | What it says now |
|---|---|
| `src/Modbot.Companion.App/ScreenRecording.cs` class doc | Records VRChat's window; names what can still end up in one — things drawn over VRChat — and says the last picture is held while the moderator is in another program |
| `src/Modbot.Companion.App/Program.cs` §"It can record VRChat's window" | The same, in the program's own front-door disclosure, including that no list of programs or of their windows is ever asked for |
| `src/Modbot.Companion.App/MainWindow.cs` class doc and the "What it does not read" card | The same again, in a moderator's words |
| `tests/…/Guards/CompanionSourceGuardTests.cs` | New: `TheOnlyFileThatAsksWindowsAboutVRChatsWindowIsScreenRecordingCs`, and `RecordingIsWindowsOnlyAndSaysSoRatherThanFailingQuietly`, which also keeps `ffmpeg` and `libavcodec` out of the client |
| `docs/content/docs/companion/clips.mdx` | Rewritten: what is recorded on each platform, what can still end up in a clip, and how to save one from inside VR |
| `docs/content/docs/companion/install.mdx`, `privacy.mdx`, `security.mdx`, `PRIVACY_POLICY.md` | "One of your monitors" becomes "VRChat's window", everywhere it appeared |
| `docs/content/docs/not-built-yet.mdx` | Three rows removed — saving from inside VR, choosing the monitor, and recording the window — because all three are built |

### 9.2 And what the first real build moved, the same evening

| Where | What it says now |
|---|---|
| `src/Modbot.Companion.App/ScreenRecording.cs` class doc | A new paragraph: it never hands over a file with nothing in it, why that was possible, and that what it is doing goes into the client's log file |
| `src/Modbot.Companion.App/ScreenRecording.cs` | `AnyPictureTaken`; no encoder and no frame before the first picture; the graphics card chosen rather than taken; the counts and the lines in §12.3 |
| `src/Modbot.Companion/Clips/ClipRecordingRule.cs` | `NothingRecordedYet`, and `ShouldRecord` true in it |
| `src/Modbot.Companion/Clips/ClipButton.cs`, `MainWindow.Clips.cs` | *Nothing recorded yet*, the same words on both screens |
| `src/Modbot.Companion/Clips/ClipLibrary.cs` | `NameFor` takes the world, the world id, the instance and the folder; `InstanceNumber` and `AsFileName` are their own testable rules |
| `src/Modbot.Companion/LogReading/` | `WorldNameEvent`, and the parser reading the line it used to skip |
| `src/Modbot.Companion/Instances/InstanceSessionTracker.cs` | `WorldName`, cleared with the instance |
| `tests/…/Guards/CompanionSourceGuardTests.cs` | New: `ARecorderWithNoPictureSaysSoRatherThanHandingOverABlackFile` |
| `docs/content/docs/companion/clips.mdx` | *What a clip is called* and *When a clip cannot be made*, and the new row in the overlay table |
| `docs/content/docs/companion/install.mdx` | The world's readable name added to the list of log lines the client recognises |

### 9.3 And what the second real build moved

| Where | What it says now |
|---|---|
| `src/Modbot.Companion/Clips/ClipWindowRule.cs` | `FitLevel` and `FittedSize` gone; `Fit` and the `ClipFit` record in their place, and a paragraph on why padding was the wrong answer as well as the wrong arithmetic |
| `src/Modbot.Companion/Clips/ClipPicture.cs` | New: the last step down to the frame, four pixels blended into one, with no screen anywhere in it |
| `src/Modbot.Companion.App/ScreenRecording.cs` | Class doc gains *The picture fills the frame*; the staging texture is the size the card hands over rather than the size of the frame; the fit goes into the log the first time it changes |
| `tests/…/Clips/ClipWindowRuleTests.cs` | The 1366×768 case by name, the family it belongs to, and that nothing is ever stretched or runs past the frame |
| `tests/…/Clips/ClipPictureTests.cs` | New: corners stay in corners, nothing outside the rectangle is touched, and the screenshot's window fills its frame |
| `docs/content/docs/companion/clips.mdx` | *What a clip looks like*, including what to do with a clip already saved from the broken build |

---

## 10. What is not built

- **Window capture proper** (§3.3): a clip is a crop of the screen where VRChat's window is, so
  something drawn over the game is in it. §3.1.1 is honest about that and so is the documentation
  page.
- **Recording on Linux** (§3.6). Decided rather than pending: the encoder has no route that does
  not break the ban on starting a process or ship a native library the client has no business
  carrying.
- **The in-memory buffer** (§3.4).
- **Any tie to a ban or kick** (§6).
- **A second control for the notification overlay.** Save a clip is on the main panel and on the
  window over VRChat; the pop-up overlay takes no input at all and was not given any.
- **Any measurement at all.** §4 is estimates, still. The feature has now been run once, which
  produced §12 and nothing else: no frame rate, no encoder load, no disk figure has been measured.
- **Any certainty about what a clip looks like on a second machine.** §12 names one cause of a
  black picture, §14 names the cause of a quarter-filled one, and both add the logging that would
  name the others. Whether the next clip that comes out wrong has either cause is not knowable from
  here.
- **Repairing clips already saved** (§14.6). The picture that went into the file is the picture in
  the file.

---

## 11. Saving a clip from inside VR

§10 used to say this was the biggest gap. The button lived on the settings page, and a moderator in
a headset cannot reach a settings page — which meant the feature worked for exactly the people who
were least likely to need it.

### 11.1 Where the control is, and why there

**On the overlay panel, under the tabs, above whichever screen is showing.** It is drawn on the
headset panel and on the window over VRChat, because both are the same controls built by
`OverlayView` and both hand taps to the same drive loop.

Under the tabs rather than on a page of its own, because a moderator reaches for this in the middle
of something happening and that is the worst possible moment to have to navigate. From the roster,
from the events list, from a person's card, it is one press. `SaveClipControlTests` checks that on
each screen, checks it is big enough for a hand in a headset, and checks it is near the top of the
panel rather than under a list that can grow past the edge.

**It is also drawn when the panel is otherwise blank.** Outside a group instance the panel shows
nothing at all, deliberately — a card reading "not in a group instance" would be in a moderator's
face for most of their VRChat time. Save a clip is the one exception, because the recorder runs
wherever VRChat does and a moment worth keeping can happen in a public instance as easily as a
group one. It is only ever there because somebody switched Clips on themselves.

> **Narrowed 2026-10-05.** With a server paired, a public, friends-only or private instance now shows
> the Instance list from the log and the line "Not synced with the group", and Save a clip sits
> under the tabs there like anywhere else (M3 design §5.5.2). The panel was still blank in a group
> instance no paired server manages, and still is with no server paired. **Narrowed again
> 2026-10-18:** a group instance no paired server manages now shows the same as a public one.

### 11.2 No second keyboard shortcut

The client asks Windows for exactly one keyboard combination, by name, and says so in its own
documentation as part of the argument that it does not read the keyboard. A second one would be a
small reversal of a real promise, bought for a control that already exists on a panel the moderator
is looking at. Not worth it, and not built.

> **Narrowed 2026-10-17.** "Exactly one" no longer holds: the owner approved desktop hotkeys for
> Talk in Discord or VRChat, so the client now asks Windows for the combinations the person
> records themselves: the overlay's one, and up to three Talk hotkeys, each only while Talk is on
> (Talk design §7). The argument that it does not read the keyboard stands: each is a claim on the
> keys recorded, no key list and no hook. Saving a clip still gets no key of its own.

### 11.3 It never looks like it worked when it did not

This is most of the work. Inside a headset there is no settings screen, no file explorer and no
notification; a control that appeared to work and quietly did nothing would leave a moderator
believing they had kept a moment, and finding out an hour later is the whole failure.

So `ClipButtonRule` turns the Clips card into one caption and one yes-or-no:

| When | What it says | Can it be pressed |
|---|---|---|
| Clips is off | nothing is drawn at all | — |
| Keeping the last few minutes | **Save a clip** | yes |
| VRChat is not running | Waiting for VRChat | no |
| VRChat is running, its window not found yet | Waiting for VRChat's window | no |
| Its window found, no picture of it captured yet | Nothing recorded yet | no |
| The folder cannot be written to | The folder cannot be used | no |
| This machine cannot record | Not available on this machine | no |
| The recorder failed | Recording stopped | no |
| A clip just landed | **Clip saved**, for eight seconds | yes |
| The save produced no file | **Clip not saved**, for eight seconds | yes |

Two things about that table are load-bearing. The first is that a state that cannot save carries
**no tap target at all** — the control is drawn, but nothing in it can be hit, so a press lands on
nothing rather than on a control that has to decide to ignore it. The drive loop refuses it a
second time anyway (`OverlayDriverClipTests`), because the panel redraws a few times a second and a
tap can arrive from a frame drawn just before VRChat closed.

The second is the confirmation, and that it can be a **no**. The recorder writes the file on its own
thread on its next frame, so the answer arrives a moment after the press; the companion watches for
a new file name, for a complaint the recorder had not made before, and — if neither arrives within
ten seconds — calls it a failure. Ten seconds is generous on purpose: saying "Clip not saved" about
one that did land is the worse of the two mistakes.

The words are the same words the Clips card on the settings screen uses, so one thing has one name
in both places.

### 11.4 The overlay still cannot be told what to do

The tap goes to `OverlayDriver`, which raises `SaveClipAsked` and does nothing else. It owns no
recorder, no folder and no limit, and there is no path from a server to that event. The companion
— the half that owns all three — does the saving, through the same `SaveClip` that the settings
button calls, so there is one rule about making room, one naming scheme and one line in the
client's own journal however it was asked for.

That keeps the overlay what it has always been: it shows things, it reports taps, and the one thing
a tap can now cause is a file being written on the moderator's own disk.

---

## 12. The black clip, and what was done about it

The recorder was written, compile-checked and never run. The first time it ran on a real machine it
produced a file of the right length whose picture was **black**, and this section is what that
turned out to be, what was changed, and what a second black clip would now tell us.

### 12.1 The cause: a held picture that never existed

§3.1.1 says that while VRChat is not the window in front, **the last picture of VRChat is written
again**. That rule is right and it stays. What it did not say is what happens when there is no last
picture.

The recorder allocated its frame buffer, opened both rolling files, and entered its loop. On every
turn where VRChat was not the window in front — or where nothing had changed on screen, which
`AcquireNextFrame` reports as a timeout and which is ordinary rather than a fault — it wrote the
buffer it already had. Before the first real capture, that buffer is zeroes. Zeroes are black.

So a moderator who switched Clips on from Modbot's own settings window, and pressed **Save a clip**
from that same window without ever bringing VRChat to the front in between, got exactly what was
reported: a clip, the right length, black from start to end. It is not an unlikely path. It is the
path somebody takes the first time they try the feature.

**Confidence: high, for this cause.** It is a straight reading of the code and it matches the
report — a file produced, correct length, no error anywhere. It is *not* a claim that no other
cause exists on any other machine; §12.2 fixes a second one that would also have produced a bad
picture, and §12.3 is there because the remaining candidates cannot be told apart from here.

**What was changed:**

- The recorder carries `AnyPictureTaken`, false until one real capture has landed.
- **No encoder is opened and no frame is written while it is false.** The two rolling files are
  created at the first picture rather than at the first turn of the loop, so neither of them can
  begin with frames of nothing.
- **A save asked for while it is false is refused**, in words — *Nothing has been recorded from
  VRChat's window yet* — rather than moving a file.
- `ClipRecordingState` gained **`NothingRecordedYet`**, which the settings card and the overlay
  control both show as *Nothing recorded yet*, and in which **Save a clip** cannot be pressed.
  `ClipsStatus.CanSave` is false in it. The recorder stays up in it, for the same reason it stays
  up while looking for the window.
- `AcquireNextFrame` is given 250 ms of patience **while there has been no picture**, and none
  afterwards. Asking with no patience fifteen times a second is how a recorder spends its first
  seconds finding nothing; once a picture exists, "nothing changed" is an ordinary answer and the
  last picture is written again.

A clip that is a still picture is still a clip (§3.1.1). A clip that is *no* picture is not, and it
is now the one thing this feature will not produce.

### 12.2 The second fault: the graphics card was taken rather than chosen

A screen can only be handed over by the card it is plugged into. The device was made with
`D3D11CreateDevice(adapter: null)` — Windows picks one — and the monitor was then looked for among
*that card's* outputs. On a machine with one card those are the same thing. On a laptop with two,
which is most gaming laptops and therefore a lot of moderators, they are routinely not: the ask
comes back with no outputs at all, or with an output the card will not duplicate
(`DXGI_ERROR_UNSUPPORTED`).

Now every card's outputs are walked first, the one holding the middle of VRChat's window wins, and
the device is made on the card that owns it. A window on no screen at all falls back to the first
screen there is. `DXGI_ERROR_UNSUPPORTED` from `DuplicateOutput` became one plain sentence —
*Windows would not hand Modbot a picture of the screen VRChat is on* — rather than a raw result
code, because it is also what exclusive fullscreen looks like.

**On exclusive fullscreen, honestly:** VRChat's default is borderless fullscreen, which duplication
handles. True exclusive fullscreen shows up as either repeated `DXGI_ERROR_ACCESS_LOST` — which the
loop already recovers from by duplicating again, several times an evening, ordinarily — or as
`DXGI_ERROR_UNSUPPORTED`, which now says so. Which of the two a given machine gives was not
determined, because it cannot be determined without that machine. The counts in §12.3 are what
would say.

### 12.3 What the recorder now says about itself

A black clip looks exactly like a good one until somebody opens it, and the file carries nothing
about why. So the recorder writes into the client's own log file, at
`%APPDATA%\Modbot\logs\client-<date>.log`:

| When | What it says |
|---|---|
| Starting | every screen it can see, with its card, its name, its size and where it sits |
| Starting | the card and screen chosen, and VRChat's window size and position |
| Starting | the size the clip is being recorded at |
| The first picture | how long it took, and the crop box and screen it came from |
| Once a minute | pictures copied, frames held, frames written, and whether VRChat's window is there, in front, minimised, and where |
| Following the window | the window's box, the screen's box, and that it is duplicating again |
| A save | how many frames the saved file holds |
| A save with no picture | that one was asked for before any picture had been captured |
| Stopping | the totals, including turns where nothing changed and times the screen was taken away |

**If a clip is still black, this is what to read.** Pictures copied at zero with VRChat never *in
front* is §12.1 again and means the moderator was in another program throughout. Pictures copied at
zero with VRChat *in front the whole time* is a capture fault — the screen chosen, or exclusive
fullscreen, and the chosen-screen lines say which. Pictures copied climbing with the window
repeatedly *off this screen* is a monitor arrangement the follow rule is losing. Pictures copied
climbing and frames written climbing, with a black file anyway, is the one case none of this covers
and would point at the encoder — the stride, or the colour conversion — which is the part §3.1 was
already least sure of.

### 12.4 What was looked at and left alone

- **The crop's coordinate space.** `BoxOnMonitor` already subtracts the monitor's own origin before
  clamping, so a second monitor to the left gives a box inside the duplicated picture rather than
  negative coordinates. Checked against how `Grab` uses it; correct as it stood.
- **The stride.** `MF_MT_DEFAULT_STRIDE` is positive, which is top-down, which is the order
  Direct3D hands rows over in. A wrong sign here gives an upside-down picture, not a black one, so
  it is not a candidate for what was reported and was not changed on suspicion.
- **The formats.** The duplicated texture, the window copy, the staging texture and the encoder's
  input are all BGRA. `MFVideoFormat_RGB32` ignores the alpha byte, so a desktop handing over zero
  alpha cannot black a frame.

---

## 13. What a clip is called

```
The Black Cat_98874_2026-09-19 18-02-29.mp4
```

**The world, the instance number, and the local date and time, joined with underscores.** The old
name was the moment with the instance id appended, which is sortable and unreadable: a moderator
remembers the world they were in and roughly when, and remembers neither an instance number nor
`wrld_4cf554b4-430c-4f8f-b53e-1f294eed230b`.

### 13.1 The world name was being read and thrown away

VRChat writes `Joining or Creating Room: The Black Cat` one line after the `Joining <location>`
line that carries the world's id. `BehaviourEventParser` had an explicit condition excluding that
prefix — it exists because the line also begins with `Joining `, and without the exclusion it would
be read as a location of `or Creating Room:`. So the name was in front of the parser and dropped.

It is now `WorldNameEvent`, the exclusion having become a positive match tested before the location
one. `InstanceSessionTracker` keeps it beside the instance, clears it when a new `Joining` line
arrives — the name comes *after*, so anything held at that moment is the last world's — and answers
null once the moderator has left. It reaches the naming through `PresenceObserver`,
`CompanionEngine` and the app, the same path `CurrentInstance` already took.

**It decides nothing.** The world id stays the identity. The name is never matched against, never
routed on, and never sent anywhere; it names a file on the moderator's own disk. The three
`Joining or Creating Room` lines in the real-log fixture took the recognised-event count from 88
to 91.

### 13.2 The instance number is taken, never checked

It is what sits in front of the first `~`, because that is where VRChat puts it. Nothing checks
that what was found looks like a number or like anything else: VRChat's ids follow no structure
(foundation 3.1.1) and a group can set an instance id to any text it likes — `front desk` is a
legal instance id. An id that begins with a tilde leaves nothing in front of it, and then the whole
id stands in rather than nothing.

### 13.3 The whole name is made safe, not the pieces

The template is assembled first and run through one pass afterwards. That was the explicit ask and
it is also the right shape: a world name is whatever a person typed, an instance id carries
brackets and tildes, and sanitising halves separately leaves the joins to chance.

- **The list of what cannot be in a file name is written out**, rather than asked of the operating
  system. `Path.GetInvalidFileNameChars()` on Linux is `\0` and `/`, so a name built there could be
  one Windows refuses — and the tests would pass on one machine and fail on another.
- **Everything else is kept.** The old rule allowed ASCII letters, digits, spaces, hyphens and
  underscores, which turns most of VRChat into underscores; `ΛƧƬΛ` is a perfectly legal Windows
  file name. Control characters go, and so do the invisible ones that reorder text, because a file
  whose name reads backwards in a folder is worth not allowing.
- **Each removed character becomes an underscore**, a run of them collapses to one, and the result
  never begins or ends with an underscore, a space or a dot.
- **A name that comes out empty falls back to `Clip`.** An empty name makes a file called `.mp4`,
  which Windows hides and nobody finds. The assembled name always carries the moment, so this is
  reachable only through `AsFileName` directly — which is where it is tested.
- **Lengths are capped**: 60 characters of world, 40 of instance number, 130 for the whole name
  before the extension. The moment is what a moderator sorts by, so it is the part that survives.
- **A name already taken gets `(2)`**, then `(3)`. Two saves in the same second in the same
  instance would otherwise be one file, and the one lost would be the first — the one Save was
  pressed for.

`ClipLibrary` still owns making room in the folder, and still deletes only `.mp4` files it wrote.

---

## 14. The quarter-filled frame, and why padding was the wrong answer anyway

The black clip was fixed (§12) and the next one had a picture in it. The picture filled **the
top-left quarter of the frame** and the rest was black. This section is the arithmetic that caused
it, the arithmetic that replaced it, and why the replacement is a different approach rather than a
corrected version of the same one.

### 14.1 The cause: one odd pixel, and two rules that did not agree

Two pieces of arithmetic decided the picture's size, and they rounded differently.

- `RecordedSize(w, h)` picked the **frame**: halve until no wider than 1280, then **round down to
  even**, because H.264 will not take odd sizes.
- `FitLevel(w, h, frameW, frameH)` picked how many times to halve the window **now**: the first
  level at which the halved window is no bigger than the frame — comparing the **un-rounded**
  halved window against the **rounded-down** frame.

So whenever halving the window gave an odd number, `RecordedSize` shaved one pixel off the frame
and `FitLevel` then found that the un-shaved window did not fit, and halved once more. One extra
halving is half the width and half the height: **a quarter of the frame, in the corner, with the
rest painted black**.

The numbers, for a 1366×768 window — an ordinary laptop screen:

| | |
|---|---|
| Window | 1366 × 768 |
| Frame (`RecordedSize`) | 1366 ≫ 1 = **683**, rounded down to even → **682**; 768 ≫ 1 = **384** |
| `FitLevel` at level 1 | 683 > 682, so it does not fit → **level 2** |
| Picture drawn (`FittedSize`) | 1366 ≫ 2 = 341 → even **340**; 768 ≫ 2 = **192** |
| Filled | 340 of 682 across and 192 of 384 down — **a quarter of the frame** |

**How common is it.** The trigger is "either dimension is odd after halving", and the window's
picture is whatever size a moderator's window happens to be. For a window between 1280 and 2560
wide the halved width is odd for half of all widths, and the same again for the height, so **about
three windows in four** hit it. Exactly the sizes that did not are the ones anybody would try
first: 1920×1080 and 2560×1440 are both clean, which is why the arithmetic looked right in the
tests and in every check made by hand.

| Window | Frame | Old picture | Filled |
|---|---|---|---|
| 1920 × 1080 | 960 × 540 | 960 × 540 | all of it |
| 2560 × 1440 | 1280 × 720 | 1280 × 720 | all of it |
| **1366 × 768** | 682 × 384 | 340 × 192 | **a quarter** |
| **1680 × 1050** | 840 × 524 | 420 × 262 | **a quarter** |
| **2880 × 1620** | 720 × 404 | 360 × 202 | **a quarter** |

**Confidence: high.** It is a straight reading of two functions, it reproduces without a screen,
and it matches the report exactly — right length, right name, right picture, wrong size, top-left,
black elsewhere. The four things §12.4 looked at and left alone are all still fine, and were
checked again: the crop's coordinate space, the stride's sign, the formats, and the box handed to
`CopySubresourceRegion` (which is in the mip level's own coordinates, and was correct).

### 14.2 Why the fix is not "make the two rules agree"

Making `FitLevel` compare like with like would have fixed the reported clip. It would not have
fixed the design, because **halving is all a mip chain can do**. A window that is 1.4 times the
frame is too big for one halving and too small for two, so any rule built only out of mip levels
draws that window at 0.7 of the frame and paints the remaining half of the area black. §5.1 said as
much and called it the price of keeping one file open across a resize.

It is not a price worth paying, and it was never the only way to pay it. A clip is supposed to be
VRChat's window; a frame that is mostly black is not that.

**So: the frame stays fixed and the picture is scaled into it.** That keeps the part of §5.1 that
was right — the encoder is told a size once and a video file cannot change size part way through,
so a resize must not close the file — and drops the part that was not.

### 14.3 What it does now

`ClipWindowRule.Fit(windowWidth, windowHeight, frameWidth, frameHeight)` answers, as plain
arithmetic with no screen in it:

1. **How big to draw.** Scale to fit, by the tighter of the two edges, so the shape is kept. One
   dimension lands exactly on the frame's; the other lands on it too whenever the shapes match,
   which is every frame of an ordinary clip.
2. **Where.** Whatever is left over is split evenly and taken to an even pixel, so the picture is
   centred rather than in a corner. With matching shapes there is nothing left over at all.
3. **Which of the card's smaller copies to read.** The **last** level that is still no smaller than
   the size being drawn. The graphics card does every halving it can for free, and the processor is
   handed a picture less than twice the size it writes.

`ClipPicture.DrawInto` is the last step, and only when there is one: each pixel written is the
blend of the four around where it came from, measured from pixel middles so a scaled picture does
not creep half a pixel towards an edge.

**In the ordinary case none of that costs anything.** A window that has not changed size gives a
scale that is an exact halving, the level lands exactly on the frame, and the rows are copied
straight across — the same work the recorder did before. §4's estimates are unchanged for it.

**When a window has been resized**, the readback is up to four times the frame's pixels rather than
exactly the frame's, and the blend runs over the frame. That is real and it is written down here
rather than hidden: at 960×540 it is a few percent of one core, it lasts only as long as the window
is an awkward size, and the alternative was a clip that is three-quarters black. The staging
texture is remade when the size the card hands over changes, which is the same shape as the window
copy being remade, and is rare for the same reason.

### 14.4 What is still left over, and when

Only a shape change. A window dragged from wide to tall cannot fill a wide frame without stretching
somebody, and stretching somebody in a clip that might end up on a moderation case is worse than a
strip of black. So the strip stays, it is as small as the shapes allow, and it is **centred**. Going
back to the shape the clip started at removes it. The documentation page says this in a moderator's
words rather than leaving them to notice.

### 14.5 What this does not tell us

Whether any *other* machine's clip comes out wrong for a different reason. §12.3's log lines are
still what would say, and one was added to them: the first time the fit changes, the recorder
writes the window's size, the size it is being drawn at, where in the frame, and which copy it was
read from. A clip that is still not right can be read about rather than guessed at.

### 14.6 Clips already saved

Not repairable. The picture that went into the file is the picture in the file, and nothing about
it says what it should have been. The documentation page says so plainly rather than leaving
somebody to try.
## 15. Sound in a clip

A clip was a silent picture. This is the section that changed that, and it is the largest change to
what a clip *is* since the feature was built, because it changes what a moderator is holding on
their disk rather than how well they are holding it.

> *"Clipping needs to only get VRChat source audio and optional Discord audio if it's checked in
> settings by default off. but no other system audio like music or etc"*

Three things in one sentence: VRChat's sound always, Discord's sound behind a switch that is off,
and nothing else on the machine. The third is the hard one, and it is what the rest of this section
is mostly about.

### 15.1 What was rejected first, and why it decides everything else

**Rejected: recording what the speakers are playing.** This is the obvious route, it is four lines,
and every recording program on Windows uses it: ask Windows for the default output device and read
back what the audio engine mixed. `NAudio.Wasapi` offers it as `WasapiLoopbackCapture`, or as
`WithLoopbackCapture()` on the same builder the phrase listener already uses.

It is the wrong thing, and it is wrong in precisely the way the request named. What the engine mixes
is **everything**: VRChat, Discord, a browser playing a video in another tab, a music player, every
notification sound Windows makes, and whatever else somebody has open. Recording that and calling it
"VRChat's sound" would carry a moderator's music library into a moderation case.

**And filtering afterwards is not a fix.** Once the sounds are mixed they cannot be separated; there
is nothing left to filter. The only honest version of "everything but the music" is "everything",
said less plainly.

So the whole design rests on the opposite of the easy route: **Windows is asked for one named
program's sound, and never for the speakers'**. `WasapiLoopbackCapture`, `WithLoopbackCapture` and
`GetDefaultLoopbackCaptureDevice` are banned **everywhere the client ships, including in the file
that records sound**, by `NothingTheClientShipsCanRecordWhatTheWholeMachineIsPlaying`. There is no
carve-out, because a carve-out is exactly what would make "never your music" a promise rather than a
fact.

### 15.2 Chosen: one program's own sound, from the library the client already has

Windows 10 version 2004 added **process loopback**: the audio engine will mix one process's playback
separately and hand that over, given a process id. It is activated through a different call from an
ordinary capture device — `ActivateAudioInterfaceAsync` against a virtual device, with a parameter
block naming the process — and it takes a choice of whether to include the process's children.

**`NAudio.Wasapi` 3.1.0 exposes it, and no interop had to be written.** The version already pinned
in `Directory.Packages.props` for the voice and the phrase listener carries
`WasapiRecorderBuilder.WithProcessLoopback(processId, ProcessLoopbackMode)` and
`AudioClient.ActivateProcessLoopbackAsync`, which build the parameter block and drive the
asynchronous activation themselves. This was checked in the installed package before a line was
written, because the alternative — hand-written COM against an activation callback — is the kind of
code nothing in CI can run, and shipping the whole machine's sound with a filter over it would have
been worse than shipping no sound at all.

What it costs: the activation is asynchronous, so the recorder is built through `BuildAsync` rather
than `Build`; and the virtual device has no mix format to ask for, so a format has to be named
rather than taken. 48,000 samples a second, sixteen bits, two channels, falling back to 44,100 if
Windows refuses — the two rates Windows' own encoder will write into an `.mp4`.

**The process tree is included, not excluded.** A modern program is several processes and the one
playing the sound is rarely the one with the window: Discord plays through a helper it started, and
asking only about the program a moderator can see would record silence.

### 15.3 Finding the two programs without a list

This is the part that had to be got right rather than made to work. There are three easy ways to
turn "Discord" into a process id, and **all three are a list of somebody else's programs**: walk
what is running, walk what has windows, or ask the sound system which programs are playing through
it. "No list of the programs you are running or of their windows" is a promise this client makes on
its own front page, in its own source, and in a guard that fails the build. Spending it on a
convenience would have been a bad trade.

**VRChat: from the window the recorder already had.** `ScreenRecording.cs` finds VRChat's window by
name — `FindWindowW` with VRChat's class and title — and has done since a clip became a window
rather than a monitor. `GetWindowThreadProcessId` on that one handle gives the process that drew it.
One more named ask about one named window, in the file that was already allowed to ask about it, so
`TheOnlyFileThatAsksWindowsAboutVRChatsWindowIsScreenRecordingCs` did not have to move — and
`GetWindowThreadProcessId` was already in its ban list, which is the sort of thing that only looks
like luck.

**Discord: from the connection point Discord publishes.** Discord has no window that can be found by
name — its title is whichever channel is open, and its window class is Chromium's, shared with every
Electron program and every browser on the machine. So it is found the way a game finds it: Discord
publishes a named connection point, `discord-ipc-0` and up, so that games can tell it what somebody
is playing. Windows will say which process published a named connection point —
`GetNamedPipeServerProcessId` — and that is the whole of the ask.

- It is **one named ask for one named thing**, the same shape as asking for VRChat's window by name.
- **Nothing is written to it and nothing is read from it.** Discord is never spoken to: no
  handshake, no Rich Presence, no account, nothing. The connection is opened, the question is asked
  of Windows, and it is closed. `TheOnlyFileThatAsksWhichProgramDiscordIsIsClipSoundCs` checks that
  the file contains no read or write at all.
- **Discord not running is the ordinary answer**, not a failure. It costs the clip Discord's sound.
- Four connection points are tried rather than one, because a second Discord — the public test build
  beside the ordinary one — takes the first; and rather than ten, because each one that is not there
  costs a short wait and this happens while a moderator is waiting for recording to start.
- Discord started **after** recording is looked for again every thirty seconds, so a moderator who
  opens Discord mid-session is not quietly given a silent half.

**Honestly, about that route.** It depends on something Discord does rather than something Discord
promises, and Discord could stop publishing it. What happens then is that Discord's sound stops
appearing in clips and nothing else changes: no error, no failed recording, no crash. That is an
acceptable failure for the optional half of an optional feature, and it was the price of not reading
a list of somebody's programs. The alternatives are written down here so whoever revisits this knows
they were considered and rejected rather than missed.

`NothingTheClientShipsAsksWhatElseIsRunningOnThePc` bans all three of them — the process snapshot
calls, `OpenProcess`, and the audio session enumeration — **everywhere, with no exception, including
in the file that records sound**.

### 15.4 Lining the sound up with the picture

This is the part that is easy to get subtly wrong and impossible to notice until somebody watches a
clip and finds the voices a second behind the mouths.

**The clip is written one picture at a time**, fifteen a second, and every picture carries the sound
that belongs beside it. How much sound that is has to come out exactly right every time.

- **The count is a difference between two running totals**, never a rounded share of a second:
  samples up to picture *n+1*, less samples up to picture *n*. At 48,000 samples and 15 pictures a
  second that is 3,200 every time; at rates that do not divide evenly it is one more on some
  pictures than on others, and the total after any number of them is still exact. A share rounded
  the same way every time is a clip whose sound slides.
- **Where each stretch belongs in the file is worked out from how much sound went in before it**,
  never from a clock. The picture is placed by how many frames there have been, the sound by how
  much of it there is, so the two describe the same moment for as long as the file runs. The picture
  is the one that drifts, very slightly: one frame at fifteen a second is 666,666⅔ of the
  hundred-nanosecond units a frame is measured in, and it can only be told a whole number of them,
  which loses three tenths of a millisecond over the longest clip anybody can ask for. Nothing
  audible — and it is the picture's arithmetic, not the sound's.
- **The counting lives in `ClipSoundRule`**, with no Windows in it at all, so `ClipSoundRuleTests`
  checks it on a machine with no sound hardware. The same reason `ClipWindowRule` exists.

**Sound arrives on Windows' schedule and pictures are written on the recorder's**, so a little has
to be waiting. `HeldSound` holds **half a second** for each program, in a buffer that never grows:

| What happens | What it does |
|---|---|
| A program is closed, muted, or was never being recorded | Nothing ever arrives and every picture gets **silence**. Never a shorter stretch — a stretch shorter than the picture it belongs to is exactly how sound slides. |
| A program has less than a picture needs | What there is, and silence for the rest. |
| The machine falls behind and more than half a second piles up | The **oldest** goes, because the oldest is the part no picture still to be written is level with. |
| The first picture lands | Everything held is thrown away, so the clip starts level. Sound has been gathering since VRChat's window was found, which can be seconds earlier. |

`HeldSound` sits in the engine rather than beside the capture, so `HeldSoundTests` checks every row
of that table with no sound hardware — including the first, which is where "the clip still records
if a program is not running" is actually decided.

**Two programs are mixed by adding them**, with the sum held at the ends rather than allowed to roll
over: a number that rolls over sounds like a gunshot in the middle of a clip.

### 15.5 In the file, and on the screen

**The sound track.** Media Foundation's sink writer already had one stream; it now has two, the
picture first and the sound second, both added before writing starts because a video file cannot
grow a track part way through. In goes plain sound as Windows handed it over; out comes AAC at 128
kilobits a second, which is what an `.mp4` carries and what every player and every browser opens.
About a megabyte a minute, beside the picture's eleven. Windows' own encoder again — nothing is
shipped for it and no other program is started, so §3.2 is untouched.

**A clip that could not get sound is a silent clip, never a failed one.** If no program's sound
could be opened, no sound track is added at all and what comes out is a silent video that plays
everywhere. If the encoder refuses the sound on some machine, the same, said once in the log. Nothing
about sound can stop a recording, and nothing about it can stop the client reading VRChat's log and
reporting presence.

**The settings.** One new field in the existing `clips` object, written by the writer that was
already there:

```json
"clips": {
  "on": true,
  "minutes": 3,
  "keepGigabytes": 5,
  "discordSound": false
}
```

| Field | Means | Default |
|---|---|---|
| — | **VRChat's sound has no field.** Clips being on *is* VRChat's sound being on. | — |
| `clips.discordSound` | Discord's sound goes into the clip as well | `false` |

`discordSound` is always written, `false` included, so somebody who opens the file to find out
whether Modbot is recording Discord reads the answer rather than having to know what a missing field
means. There is **no field for the machine's own sound** and there is not going to be one;
`ThereIsNoSettingForAnythingButVRChatsSoundAndDiscords` fails the build if one appears.

**Why VRChat's sound has no switch of its own.** Two switches would invite the state "on, but
silent", which is a clip that shows somebody being abusive and proves nothing. One switch also means
one sentence has to carry the disclosure, which is the next paragraph.

**The switch says what it does.** The Clips card's box reads **"Keep the last few minutes, with
VRChat's sound"**, and Discord's is a second box reading **"Discord's sound too"**. That first line
is the whole of where a moderator decides about this, so it has to be true on its face: a clip is
now a recording of a conversation as well as a picture of a screen, and finding that out afterwards
is the wrong way round. No paragraph is added to the screen to explain it — the label names the
control, and the documentation page carries the reasoning, as everywhere else.

### 15.6 The promises this narrows, and what is left of them

A clip carrying voices is a different thing to keep on somebody's disk from a silent picture, and
saying so is the price of the feature.

| Where | What it said | What it says now |
|---|---|---|
| `src/Modbot.Companion.App/ScreenRecording.cs` class doc | *"No sound. The ban on every recording API … stands untouched"* | VRChat's sound, Discord's behind a switch, nothing else the machine is playing, and no microphone |
| `src/Modbot.Companion.App/ClipSound.cs` | — | New: the one file that can record another program's sound, carrying the whole disclosure |
| `src/Modbot.Companion.App/Program.cs` §"It can record VRChat's window" | *"No sound at all"* | Renamed, and a new bullet — **and its sound, which means voices** — said plainly rather than left to be discovered |
| `src/Modbot.Companion.App/Program.cs` "What it writes to your disk", "What leaves the machine" | "two rolling recordings" | "VRChat's window and VRChat's sound"; and never a clip, "neither its picture nor its sound" |
| `src/Modbot.Companion.App/MainWindow.cs` class doc and the "What it does not read" card | *"never the sound"* | It records VRChat's sound, which is the voices of the people you are with; Discord's only if you ticked it; nothing else this PC plays; no microphone for a clip |
| `src/Modbot.Companion.App/MainWindow.Clips.cs` | "Keep the last few minutes" | "Keep the last few minutes, with VRChat's sound", and a second box for Discord's |
| `tests/…/Guards/CompanionSourceGuardTests.cs` `TheOnlyFileThatCanListenIsPhraseListeningCs` | one file may match the sound ban | **Two**: `PhraseListening.cs` and `ClipSound.cs`, each with its own test and its own rules, and the ban list grew with the routes the second uses |
| the same file, `TheOnlyFileThatCanRecordIsScreenRecordingCs` | asserted the recorder says "No sound" | Asserts it does **not**, and asserts the claim that replaced it |
| the same file | — | New: `TheOnlyFileThatCanRecordAProgramsSoundIsClipSoundCs`, `NothingTheClientShipsCanRecordWhatTheWholeMachineIsPlaying`, `NothingTheClientShipsAsksWhatElseIsRunningOnThePc`, `TheOnlyFileThatAsksWhichProgramDiscordIsIsClipSoundCs`, `ThereIsNoSettingForAnythingButVRChatsSoundAndDiscords` |
| `docs/content/docs/companion/clips.mdx` | *"No sound, at all… That has not changed and is not going to."* | A section of its own: what is recorded, what is not, why it cannot be the machine's sound, and that a clip holds what people said |
| `docs/content/docs/companion/install.mdx` | "it records no sound" | "it records VRChat's sound, which is people's voices" |
| `docs/content/docs/companion/settings.mdx` | the `clips` rows | `clips.discordSound` added, and the switch's new wording |
| `docs/content/docs/privacy.mdx` | *"it records no sound at all"* | What it does record, and that nothing else the PC plays ever can be |
| `docs/content/docs/security.mdx` | the companion section | The same, framed as what a stolen device token cannot reach: it still cannot switch this on, hear anything, or fetch a clip |
| `PRIVACY_POLICY.md` companion section | *"it records no sound at all"* | Says what is in a clip, other people's voices included, and that it never leaves that PC |
| `.agent/specs/2026-09-19-listening-for-a-phrase-design.md` §4.5 | said a clip still records no sound | Marked as overtaken, with what still stands |
| `src/Modbot.Landing/` | never made a sound claim | **Left alone**, checked rather than missed |

**What did not move**, and is most of why this stays narrow:

- **Nothing leaves the PC.** §6 is untouched. No clip, no frame, no sound and no fact that a clip
  exists is sent to a paired server, to Modbot Cloud or anywhere else, and the client still has no
  upload path to gain one from.
- **No microphone is opened for a clip.** This records what programs *play*. The one file that may
  open a microphone is still `PhraseListening.cs`, still off by default, and still cannot write a
  file or reach the network.
- **No list of what is running, and no list of windows.** §15.3.
- **Off by default.** §8 is untouched, and Discord's sound is off inside it.
- **No process is ever started.** §3.2 is untouched; the encoder is still Windows' own.

### 15.7 What is not built

- **Any measurement.** The estimate is that one or two more encodes at 128 kilobits, and a copy of a
  tenth of a second of sound fifteen times a second, are lost in the noise beside the picture. That
  is an estimate, like every number in §4.
- **Anything but two programs.** Not a chooser, not a list, not "and this one as well". A third
  would be a third named program in one file, and it would need a reason.
- **Sound on Linux.** Follows recording, which is Windows only (§3.6). Per-program capture is
  reachable through PipeWire, so this is not what blocks Linux either — the encoder still is.
- **Anything about what a clip sounds like.** Nobody has heard one. Whether VRChat is loud enough
  against Discord, whether half a second of holding is right on a machine under load, and whether
  the mix needs anything but addition are all unknown until somebody plays one back. That is the
  first thing to do with a headset and a build, beside the frame rate §4 has never measured.

---

## 16. Telling the server a clip exists, and crash details *(2026-10-01)*

Task-discovery TASK-046: *"A clip is saved locally with world, instance and time in its name; the
server never learns a moment was marked, the case page has no idea a clip exists, and attaching means
finding the file and uploading by hand."* And: VRChat's staff ask for output logs and avatar names to
act on crashers, and the companion has both in memory.

### 16.1 The boundary, drawn

```
 moderator's PC                                  group's Modbot server          browser (signed in
 ────────────────────────────────────────        ─────────────────────          as the moderator)
 Save a clip ──► clip.mp4 in Modbot Clips ─────────────────────────────────────► chosen in the
                 │  (never leaves the PC                                         file picker on
                 │   by any other route)                                         the case file
                 │                                                                     │
                 └► SHA-256 + size ──── only if "Tell the group's Modbot" ──►  fact    │
                     (worked out on        is ticked, only for that group's   clip-saved│
                      the PC, once)        instance, device token, ingest     │        │
                                           endpoint, never Modbot Cloud       ▼        ▼
                                                                    case file lists it ◄─ upload as the
                                                                    "Clip saved on      moderator, three
                                                                     Alex's PC (not     phases, clipId;
                                                                     uploaded)"         hash must match

 Copy crash details ──► clipboard ──► wherever the moderator pastes it (nothing sent by Modbot)
```

**What leaves the PC, when, as whom:**

| What | When | As whom | To |
|---|---|---|---|
| The clip's bytes | Only when the moderator chooses the file in a browser | The moderator, signed in, with **Upload evidence** | Their group's evidence store, through the normal upload |
| That a clip was saved: moderator id and name, world, instance, time of Save, SHA-256, size | Once the file is on the disk, if the box is ticked and the instance is a paired group's | The device token, on the ingest endpoint, in the next batch | That group's server only. Never Modbot Cloud, never another group |
| Crash details | Never, by Modbot | — | The clipboard, where the moderator pastes it |

**Off by default, and its own box.** Saving a clip is a deliberate act, but it is not a decision to
tell anybody, so the telling has its own consent: `clips.tellServer`, false in a fresh install and
in an updated one. It is the third box on the Clips card and the only thing on the card that sends
anything. Paused servers hear nothing, as with every event.

**The device token is still ingest-only.** It submits one more kind of fact. It cannot upload, read
or attach evidence (§6 point 1 and 2 still hold).

**A clip is credited to the device's owner, by the server.** The event's subject must be the VRChat
account linked to the Modbot account the device was paired to, or it is refused
(`not_the_device_owner`), and the companion writes the refused event on its Events page as failed,
with the reason, by reading the 200's `rejected` list; the fact gets that account's id and username
from the pairing, and the
case file says "saved on <that username>'s PC". Without this, any paired device could announce a
fingerprint as somebody else's clip, and whoever held the file could attach it credited to them
(review, 2026-10-01). What is left, stated plainly: a stolen token can announce clips credited to
its own owner, with any fingerprint — a file the thief holds included — and a thief who can also
sign in with **Upload evidence** could attach that file as the owner's clip. That is the same
standing a stolen token already has over presence, and revoking the device ends it; the attach fact
names the device and the attaching account.

**Why the hash and not a ticket the companion hands the browser.** The task suggested a signed,
single-use upload ticket passed from the companion to the browser. The only thing the companion can
sign with is the device token, so a "ticket" would be a server-side record the device creates — a
new device endpoint and a new table — whose only job is to vouch for a file. The fingerprint already
does that, better: it names the exact bytes (evidence spec §5.2), it is made once when the clip is
saved, and replaying it attaches nothing a moderator did not choose. So the clip-saved fact *is*
the ticket. It is not single-use, on purpose: one clip can show two people, and evidence can sit on
several case files (evidence spec, holds). Attaching the same clip twice to one case file changes
nothing, as with any file.

**Why the browser and not the companion.** A browser cannot be handed a file from another program
without the person choosing it, and the alternatives — a local web server in the companion, or an
upload credential on the device — are exactly the escalations §6 refused. The attach therefore
starts on the case file page, with the file picker. The companion does not open the case page:
it does not know which case file a clip belongs to, and no ban reaches it (§6).

### 16.2 On the server

- **Fact:** `vrchat.instance.clip-saved`, subject the moderator (checked against the device's
  owner), payload `clipHash`, `clipBytes`, `displayName`, and from the pairing `savedByUserId`,
  `savedByUsername` and `deviceId`. Deduplicated by fingerprint, not by the ±5 s window alone, so two
  clips seconds apart stay two. Presence class by prefix, so it ages out with presence. In the audit log (Moderation)
  as *"Alex saved a clip in The Black Cat #98874 on their PC. It was not uploaded."* — which is the
  instance popup's Activity tab, the instance's timeline. Counts as a sighting of the moderator.
- **Case file:** `clips` lists clip-saved facts from a week before the ban (or the case file's
  writing) to a day after, looked for only in the instances the person's own presence facts name
  (newest 200 kept), in instances where the companions' presence reports put the person —
  a presence fact inside the clip's minutes, or a last known fact before Save that is not a leave,
  within 24 hours (`ClipsNearAPerson`). A clip the case file already holds is left out. It is a list
  to choose from, not a verdict.
- **Attach:** the commit carries `clipId`; the clip's hash becomes the expected hash, so any other
  file is refused before anything is kept (409, *"That file is not the clip saved on Alex's PC"*).
  The case file is checked before the clip is looked up, so a caller who may not attach learns
  nothing about which clips exist. A match marks the blob `Captured` with `clip_*` columns — including
  the crediting account and the device — in the same transaction as the hold and the attach fact,
  which carries the same (evidence spec §12.4). A file the case file already holds is left as it is;
  the case file never offers a clip it holds.

### 16.3 Copy crash details

The Log page's **Crash details** card has one button. It builds one block of text from what the
companion already has: the world and instance as VRChat writes the address (with every qualifier
the companion kept, which never includes the `nonce`), everybody in the instance by the log with
their VRChat id and the avatar the log last saw them wearing — arrival burst included, kept apart
from the avatar-change rule so nothing reported changes — and VRChat's own `[Behaviour]` lines from
the ten minutes before the log's last line, at most 400, read from the end of the file only when the
button is pressed, with `~nonce(…)` replaced in every line. It uses the instance as the log last
described it, not the live one, because the moment a moderator wants it is the moment VRChat stopped
writing; it goes when VRChat opens a new log.

It is put on the clipboard, and that is the end of it. The client's ban on the clipboard
(`CompanionSourceGuardTests`) is narrowed by exactly one file, `MainWindow.Crash.cs`, which may
write text and nothing else; no file may read the clipboard.

### 16.4 What is not built

- **Starting the attach from the companion**, or the companion opening a case file (16.1).
- **Avatar ids** in crash details. VRChat's log has none for anybody but the moderator.
- **Clips on the ban dialog.** The list is on the case file page, where attaching happens.
- **Crash details from an earlier VRChat session.** It reads the log being read now.
