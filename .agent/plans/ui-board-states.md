# UI board: states every companion page must be able to show

Written 2026-12-05 from a read of `src/Modbot.Companion.App`, `src/Modbot.Companion`, `src/Modbot.Overlay` and `tools/ui-board` on staging. Owner's rule (2026-12-05): everything is shown on the board, whatever setting it needs; each state is a "pull tab" that flips one page picture, one state at a time.

How to read: **Switch** = one pull tab on a page. **Positions** = its choices (first = the base picture). **How** = how the board makes it (file:line is where the real text or logic lives). **Mode** = X exclusive within the switch, C combinable with other switches.

## 0. Corrections to the base picture (do these first)

| What the board has now | What is true | Fix |
|---|---|---|
| Warning "Book Club has 12 events waiting to be sent." (Surfaces.Companion.cs:138) | No app code makes it. Only 9 `CompanionWarning` sites exist (CompanionAppState.cs:617-701) | Base has no strips. Strips come only from the Warning strips switch (section 2) |
| Server detail sentences ("The server did not answer...", "Paused. Nothing is captured...", "Reporting normally.") | Invented. Real ones: CompanionAppState.cs:743-766. Healthy with 0 pending hides the line (MainWindow.cs:1164). "Live" is stored but not drawn | Use the real sentences, see Servers |
| Event sentences "joined the instance", "left the instance" | Real endings: " joined your world", " was already in your world when you arrived", " is here too", " left your world", " changed avatar", " switched to the avatar “x”", "VRChat's log stopped while you were in this world" (SentJournal.cs:433-438). Kind filter keys off these | Rewrite the samples |
| Events have only Sent, Waiting, Withheld | Also Failed, Note (`ServerState=null, CloudState=null, Seen=false`), Seen with no pill (`Seen=true`, null states). Pills: sent OK, waiting Info, not sent faint, failed danger, note warn (MainWindow.cs:1328) | Add one of each |
| Voice is null, so Alerts shows "No output device on this PC" with Test disabled by accident | The healthy voice is never drawn | Base = Voice ready with devices; "No output" becomes a position |
| Startup is `StartupState(true,false,false)` | Hidden, On, Turned off in Windows are never drawn (MainWindow.cs:1458-1461) | Settings switch |
| `DebugPage=true` only in the debug tile | Debug box greyed needs `DebugMode=true` (MainWindow.cs:1465-1467) | Settings switch |
| Listening drawn as Waiting only | The page strips come from Warnings (CompanionAppState.cs:615-628) | Listening switch |
| `MainWindowOn` hard-codes `MainWindowActions.None` | Restart, crash details, update check need fake actions | Add an `actions` parameter (`MainWindowActions` is a record, so `with { }`) |
| Update ready shows only as a sidebar field | Real app also adds an Info strip (CompanionAppState.cs:694-701) | Update switch sets both |

## 1. Servers page (and sidebar identity)

| Switch | Positions | How | Mode |
|---|---|---|---|
| Server states | Healthy no pending; Healthy with pending; Retrying (pending 0); Retrying (pending n); Paused; Stopped; Needs update | `ServerRow.State` + `Pending`. Pill: Reporting OK, Retrying Info, Paused Warn, Stopped Danger, Needs update Danger (MainWindow.cs:1153-1202). Detail text real: CompanionAppState.cs:743-766 ("{n} observations queued to send."; Stopped: "Stopped. This server rejected the device token, so nothing more will be sent and nothing is being queued for it."). Detail colour: Stopped and Needs update danger, Paused warn, else dim. Pause/Resume button flips with `IsPaused` | X per card; draw the three cards with different states per position |
| Group pictures | None (Brand mark); Pictures | Fake `GroupPictures` with a fake `HttpMessageHandler` returning generated PNGs, https URL on `GroupIconUrl`; pump the dispatcher until `Arrived` (GroupPictures.cs). Also swaps the sidebar mark | C |
| Servers count | 0 (exists: companion-servers-empty); 1; 3 | `Servers` list. Sidebar: no server = mark + "companion"; one = group name + "companion"; more = "and N more" | X |
| Pairing line | None; Working (two texts); Paired; Failed (expired link; could not open browser) | `snapshot.LastPairing` (MainWindow.cs:1131-1147; texts Program.cs:5103-5152, PairingCoordinator.cs). Colours dim, OK, danger | X |

## 2. Warning strips (above every page; draw them on the Servers page picture)

Severity colours: Critical Danger, Warning Warn, Info Info (MainWindow.cs:1098). Strips stack, all combinable. Build `CompanionWarning(severity, text)` with the exact sentences from CompanionAppState.cs (copy, or extract the builders so they cannot drift). Stopped, Needs update and Dropped need a `ServerConnection`, too heavy, so copy the text.

| Switch | Positions | Text source | Mode |
|---|---|---|---|
| Info: listening | Off; Listening for name; Heard its name | :615-628 | X |
| Info: update | Off; ready (also sets sidebar Update ready) | :694-701 | C |
| Critical: log | Off; Reading failed ({fault}); Not understood | :632, :642 | X |
| Critical: server | Off; Cannot be decrypted; Settings unreadable; Rejected this device | :652-666 | X |
| Warning: server | Off; Upgraded past; Refused N events | :675, :685 | X |

Real `CompanionAppState` can also be driven (ReadingFault, UpdateReady, Listening, UnusablePairings) for the non-connection ones.

## 3. Sidebar

| Switch | Positions | How | Mode |
|---|---|---|---|
| Health line | VRChat not running (Idle, faint dot); Reading VRChat's log (Healthy); same text for Quiet; Log not understood (danger dot) | `LogStatus` (MainWindow.cs:599-612) | X |
| Update line | None; Check for updates button; Checking…; Up to date; Could not check for updates (danger); Downloading update X; Update X is ready + Restart to update; armed Restart now; Restarting…; Could not start another copy of Modbot. | MainWindow.Version.cs:92-122, :132-152, :198-225. `CanCheckForUpdates`, `UpdateFound`, `UpdateReady`; fake `CheckForUpdatesAsync`/`RestartAsync` (incomplete TaskCompletionSource gives Restarting…; `None` returns false and gives the failure line) | X |
| Feedback button | Hidden (Off); Feedback; Notice (Sent, Nothing heard); Starting; Listening with level meter; Writing; Tidying; Sending; Getting ready N% | `window.SetFeedback(FeedbackCard)` (internal), MainWindow.Feedback.cs, Feedback/FeedbackCard.cs | X |
| Crash details | None; Nothing to copy yet; Could not reach the clipboard; Copied | MainWindow.Crash.cs. `SayAboutCrashDetails` is private: needs an internal seam | X |
| Sidebar Restart | idle; armed (Restart now); Restarting…; failed | Same actions fake. General Restart (MainWindow.Notifications.cs:157-196) is the same three steps | X |
| Debug row | Hidden; shown | `DebugPage` | C |
| Servers badge, SteamVR badge | counts; off / on | see Overlay | C |

## 4. Audit Log page

| Switch | Positions | How | Mode |
|---|---|---|---|
| Rows | Samples (with Sent, Waiting, Not sent, Failed, Note, Seen, no pill); Empty ("Nothing yet."); Filter matches nothing ("Nothing matches.") | `Events`, MainWindow.Events.cs | X |
| Filter chips | None; Kind is joined; State any of sent, waiting; Group is …; Text contains …; two chips (count "M of N") | `snapshot.EventsFilters = new EventFilterSet([new EventFilterChip("kind", EventFilterOperator.Is, ["joined"])])`; read once at first draw (fresh `MainWindow` per tile) | X |
| Filter picker | Closed; property list (Kind, State, Group, Text, watermark "Filter by"); values step with counts and ticks and operator buttons; text property with Apply; nothing matches | `Press(window,"Filter")`, then press rows (or raise "f" key) | X |
| Opened row | None; row selected with detail panel (When, Server time, Kind, Summary, Group, Server, State, Seen only, Note, JSON box) | Raise `PointerPressed` on the row border, or a small seam. Also j key highlight | X |

## 5. Alerts page

| Switch | Positions | How | Mode |
|---|---|---|---|
| Voice | Ready; No output device; Not downloaded; Downloading MB of N; Getting the new voice (Replacing); Failed with problem; Failed no text ("Voice failed"); chosen device missing ("Not connected") | `VoiceStatus` (Voice/VoiceStatus.cs); line at MainWindow.cs:1561-1573. Samples: `OutputDevice`, `NamedVoice` lists | X |
| Sound | Switch on/off; Sound file blank/set; Problem line (danger) | `SoundProblem`; Test buttons disabled with no output or while downloading | C |
| Pop-ups | Pill states (Off, Attached, Not running…); Spots placed / not (`Placed`) | `StatePill(on, attached, state)`; failure sentence moves to this card with the SteamVR change | C |
| Update pop-up (Notifications tile) | Existing three cards; update (Update/Later); update armed (Restart now/Later); update failed (Problem tone, "Could not start another copy of Modbot."); Possible crash; heads-up | `new PopUp("update","Modbot","Update 2026.12.1 is ready",null,PopUpTone.Plain, Ask: new PopUpAsk("Update","Later"))` (Overlay/UpdatePrompt.cs, PopUps.cs) | X |

## 6. Overlay page (SteamVR lives under Headset; commit f1fa307cc, on worktree branches, not staging, removes the SteamVR page)

| Switch | Positions | How | Mode |
|---|---|---|---|
| Headset SteamVR status | Off; Attached (since, Screen, People, Problem); Refused; Could not start; No SteamVR (not installed / not set up); Not running (+ "Look for SteamVR now" when On and not attached) | `OverlayStatus` (Program.cs:4695-4712; today MainWindow.SteamVrStatus.cs, after f1fa307cc in Headset header: pill + switch + detail sentence + Problem line; the Alert line is dropped) | X |
| Held in | Hidden; left hand; right hand | `OverlayStatus.Holding` | X |
| Headset settings | Button place Corner/Wrist; Shortcut Off/Right/Left; Direction Back/Forward/Left/Right; Placement Head/Left wrist/Right wrist/Room (Offset line) | settings record | X each |
| Desktop: Shortcut | Off; Set keys; Press the keys (capturing); keys set + Clear | press the button (`Press`) | X |
| Desktop: Dictate shortcut | Set keys; Press the keys; set + Clear | | X |
| Desktop: problem line | None; Taken ("{keys} is already taken by another program."); Cannot be used; Only works on Windows; Dictate taken | `ShortcutState` | X |
| Desktop: Showing / Off | On idle; Showing (Open disabled); Off (buttons disabled) | `DesktopOverlayStatus` | X |
| Talk card (Settings, see 7) | | | |

## 7. Settings page

| Switch | Positions | How | Mode |
|---|---|---|---|
| Start with Windows | Hidden (not installed copy); Off; On; Turned off in Windows (greyed) | `StartupState` (MainWindow.cs:1458-1461) | X |
| Debug | Off; On; On and greyed (`DebugMode`) | MainWindow.cs:1465-1467 | X |
| Clips | Off; Waiting for VRChat; Recording (Last clip line); Waiting for VRChat's window; Nothing recorded yet; Not available on this machine (Unsupported, greys controls); Folder cannot be used (danger); Stopped (Failed); Problem line; folder blank / set | `ClipsStatus(Settings, State, Folder: ClipsFolderCheck(path, problem), SavedClips, UsedBytes, LastSaved, LastProblem, Supported)` (Clips/ClipRecordingRule.cs:149). Clip button enabled only when Recording | X state, C checkboxes |
| Listening | Off; Not available; Downloading MB; Not downloaded (warn); Waiting for VRChat; Waiting for the microphone; Listening (Last heard line); Listening for what to do; Problem line (Unsupported, Not connected mic, LastProblem) | `ListeningStatus`; strips in section 2 | X |
| Talk | Off; On idle; each of 5 slots "Press the keys"; slots set + Clear; hotkey refusal "A hotkey needs Ctrl or Alt, or a function key."; TalkProblem | `TalkSettings.WithKey`; refusal: press a hotkey slot, raise KeyDown Key.A | C |

## 8. VRChat log page

| Switch | Positions | How | Mode |
|---|---|---|---|
| Status sentence | Healthy (hidden); Idle ("VRChat is not running, so there is nothing to read."); Not understood; Quiet (sentence set but hidden) | MainWindow.cs:1368-1407 | X |
| Log folder | Usual (blank + watermark); Set | `LogFolderConfigured` | X |

## 9. Debug page and Credits

| Switch | Positions | How | Mode |
|---|---|---|---|
| Debug: pinned sample | Live; Idle; Roster; FlaggedJoin; Problem pinned | `PinnedSample` (MainWindow.cs:1771-1802) | X |
| Debug: panel | Today has a Panel card; removed by f1fa307cc | | |
| Credits | Empty (blank page); with names; with pictures; with banner (`GroupBannerUrl`); link tiles (https) | `CreditsList`, fake `GroupPictures` | C |

## 10. Windows and layers

| Switch | Positions | How | Mode |
|---|---|---|---|
| Ctrl K palette | Closed; empty box (all groups: Go to, On this page, Keys on this page, settings); typed query; Nothing matches; per page "On this page" lists | `Press(window,"Search")`; type into TextBox watermark "Search pages, actions and settings" (MainWindow.Keyboard.cs) | X |
| Shortcut sheet | Closed; General, Go to; on Audit Log also Lists and Filters | `?` key via `RaiseEvent` | X |
| Quit window | Hidden; shown (Cancel primary, Quit danger; text `CloseChoices.QuitQuestion`) | Constructor private, `AskAsync` blocks: make constructor internal and `Show()` | X |
| Tray notice | Hidden; "Modbot is minimised to the tray" | Program.cs:1846; private constructor, make internal | X |
| Feedback draft window | Kind not chosen (Send disabled); Bug/Idea/Change; Send enabled; problem line; sending | `new FeedbackDraftWindow(draft, cancel, send)`; sample `FeedbackDraft` | X |
| Native dialogs (stand-in cards, labelled "Windows dialog") | CrashGuard non-fatal ("Modbot ran into a problem"); fatal ("Modbot has stopped"); refused start ("Modbot"); tray menu (Open Modbot, Bugs and feedback, Quit — stops reporting) + tooltips; folder picker | CrashGuard.cs:131-148; RefusedStart.cs / Program.cs:5189; Program.cs:4242-4259; Controls.cs:642. Extract CrashGuard's text builder | X |

## 11. Overlay panel and desktop strip (headset and desktop, both colour sets)

| Switch | Positions | How | Mode |
|---|---|---|---|
| Banner | None; Alert (flagged join; crash with People buttons); Health fault | `Alert = FlaggedJoinAlert(...)`, `Health = "..."` | X |
| Freshness | Fresh; Stale ("as of 20m ago", warn); Never ("No roster loaded for this instance."); Nobody here; Nobody matches | `Freshness`, `Roster = new Cached<…>` | X |
| Sync | Synced; Not synced; Another group's instance; Not in a group instance | `NotSynced`, `OtherGroup`, `GroupLabel` | X |
| Page | Roster; Person (avatar problem, mark avatar, problem avatar, notes, last action, invitation); Wrist; Audit Log empty / filtered | `Page = OverlayPage.*` | X |
| Heads-up | None; list; Draft; Draft problem; Draft sending | `HeadsUps`, `Draft = new HeadsUpDraft(...)` | X |
| Clip / Talk row | Hidden; Clip, Clip saved, Clip not saved, each non-recording state caption; Talk: Talking in Discord/VRChat, mute/deafen, VRChat mute, problem | `Clips = new ClipButton(...)`, `Talk = new TalkRow(...)` | C |
| Idle | Idle card; idle with only clip/talk/dictate; instances while idle (exists) | `ShowIdleCard` | X |
| Button panel | Countdown ("Hide in 3"); empty shortcut; Dictate off; bubble without Dictate | `ButtonScreen.Countdown`, `EscapeBubbleWindow.SetDictate(null)` | X |

## 12. Production seams needed

1. `MainWindowOn(..., MainWindowActions? actions)` instead of `None`.
2. QuitWindow and TrayNoticeWindow: internal constructors.
3. `SayAboutCrashDetails` seam (or an internal method taking text and a clipboard).
4. CrashGuard message builder extracted as internal.
5. Warning sentence builders extracted from `CompanionAppState.Warnings()` and `Detail()` (both private).
6. A seam to open an Audit Log row, or raise `PointerPressed`.
7. Fake `GroupPictures` and `HttpClient` (the window's `Pictures` is internal settable).

## 13. New samples needed

Devices, voices and microphones lists; a fake picture handler; `FeedbackDraft`; `UserSummary`; `HeadsUpDraft`; `FlaggedJoinAlert`; journal rows with real sentences incl. Failed, Note, Seen; real server detail sentences.

## 14. Not verified

Exact file:line for overlay-panel pieces (DraftStrip, HeadsUpList, ClipsAndTalk, InstanceTabs); `OverlaySamples` names; `HeadsUpKind` names; `FeedbackState` and `FeedbackDraft` definitions; field names in `NotifyOverlaySettings` and `SharedOverlaySettings`; whether headless gives a clipboard; whether headless handles CenterScreen and Topmost; that f1fa307cc is not on staging (seen only on worktree branches); sub-state counts in section 6 and 11 are from reading, not run.
