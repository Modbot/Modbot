# Why you can't ban, in the headset and the companion (issue #44)

Approved 2026-12-05. A moderator in VR is not on the website, so the website's "Where you stand"
(ticks and crosses for automatic roles) also reaches the companion window and the headset, and a
pop-up says why when a role is taken.

## Wire

- `Modbot.Shared/Standing/`: `Standing` (rules + recent takes), `StandingRule`, `StandingCondition`
  (label, met, reason, fix words, fix key, count, max, days), `StandingTaken` (id, role, reason, when).
- `ClipSettingsReport` gets a sixth value, `TestClip`: the last test clip was recorded and played back.
  `IsReady` needs it. Socket message `testClip`, poll query `clipsTestClip`; a companion that leaves it
  out counts as not tested, as the fifth value did.

## Layers (each its own commit)

1. **API.** `GET /api/v{n}/companion/standing` in `Features/Companion/Standing/`, device token, same
   `ModeratorFactsGatherer` and `AutomaticRoleRule.Explain` the website reads. Each failed condition
   carries the press that fixes it (Clips: the first missing step, e.g. "Press Test clip"; others as
   plain words). `taken` lists the device owner's roles taken in the last 10 minutes
   (`AutomaticRoleGrant.TakenAt`, `TakeReason`). Clips ready reads the test clip too.
2. **Test clip.** `Modbot.Companion/Clips/ClipTest`: takes the recording out of the recorder, cuts a
   few seconds, plays them back (`IClipPlayback`, Windows one in the app); passes only when the cut
   opens and plays. Runs by itself once the recorder is keeping and no test has passed, and on the
   "Test clip" press. Feeds `ClipSettingsFeed`.
3. **Companion library.** `StandingClient` (GET) and `StandingWatcher` (reads each live pairing about
   once a minute, keeps the latest, shows `PopUp.RoleTaken` once per take). The pop-up rides the
   existing notification host, so it already has the bar, Lock, hand, grip, two-grip reset and saved spot.
4. **Headset tab.** `OverlayPage.Standing` and a "Standing" tab on the main panel (`OverlayView`,
   `OverlayScreen`), rows of tick or cross with the fix beside each cross; same page in the desktop window.
5. **Companion window.** A "Where you stand" section (`MainWindow.Standing.cs`), crosses with a button
   for the press that fixes them (Test clip, open Clips). Added to `tools/ui-board`.
6. **Docs.** `docs/content/docs/companion/` page and `moderation/automatic-roles.mdx`.

## Tests (written, not run)

Standing endpoint (same ticks and crosses as the website, fix words, taken list), ClipSettingsReport
with the test clip, ClipTest (pass, cut fails, playback fails), StandingClient and StandingWatcher
(one pop-up per take), overlay tab view, companion section.

## Not run / needs a headset, a real VRChat client or old Windows

Test clip against a real recorder and Windows media playback; the tab and pop-up in a headset.
