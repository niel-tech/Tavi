# V1 progress

Legend: NOT RUN is not PASS. Optional features are tracked separately from mandatory acceptance.

| Step | State | Evidence |
|---|---|---|
| S01 Feasibility | Done for feasibility; native launch/identity NOT RUN | Entry 2026-11-27 (S01), `docs/compatibility.md` |
| S02 Foundation | Implemented, unit tests pass | Entry 2026-11-27 (S02–S08) |
| S03 Desktops | Implemented for build 22000 only; Task View and restart tests NOT RUN | Entry 2026-11-27 (S02–S08), `docs/03-desktops.md` |
| S04 Floating dock | Implemented; capsule checked on screen; auto-hide, DPI and multi-monitor NOT RUN | Entry 2026-11-27 (S02–S08) |
| S05 Groups/editor | Implemented; Save verified; drag, flyouts and keyboard NOT RUN | Entry 2026-11-27 (S02–S08) |
| S06 Launch/identity | Implemented, unit tests pass; L02–L04 NOT RUN | Entry 2026-11-27 (S02–S08) |
| S07 Startup/windows | Implemented, unit tests pass; W01/W02 NOT RUN | Entry 2026-11-27 (S02–S08) |
| S08 Release | Scripts, CI file, notices, user guide and ZIP done; CI run and clean VM NOT RUN; version stays `1.0.0-preview.1` | Entry 2026-11-27 (S02–S08) |

V1 is NOT complete: mandatory acceptance checks in `docs/07` are not passed (see the matrix in `docs/compatibility.md`). The bundled outline icons and docs/08-customization.md arrived with the remote planning revision; Windows sign-in startup from that spec is implemented since the entry 2026-12-02 — Windows sign-in startup; the real sign-out/sign-in check (C04) was reported passed by the user on 2026-12-02 (entry 2026-12-02 — manual checks reported passed).

## 2026-11-27 — S01 feasibility, first session

Commit: none (no commit was requested; working tree has uncommitted `.gitignore`, `global.json`, `spikes/`, docs changes).

Host: Windows 11 21H2 build 22000.2538 x64, 3440x1440 at 100 %, .NET SDK 10.0.403, VS 2022 17.14 / VS 2026 18.0, Windows SDK 10.0.22621 and 10.0.26100. Single monitor, only this build family.

Changed files: `.gitignore`, `global.json`, `spikes/VdDirect/*`, `spikes/WinUiSpike/*`, `docs/compatibility.md` (new), `docs/02-architecture.md`, `docs/03-desktops.md`, this file.

Commands and results:

- `dotnet build spikes/VdDirect -c Release` — exit 0, 0 warnings.
- `dotnet build spikes/WinUiSpike -c Release` — exit 0, 0 warnings, 0 errors (Windows App SDK 2.7.0, unpackaged, self-contained).
- `VdDirect probe | mutate | watch 14` — probe and mutate exit 0, all steps OK; watch showed two `CurrentChanged` events for injected Ctrl+Win+Right/Left.
- `WinUiSpike.exe <json> 8` — exit 0, measurements in `docs/compatibility.md`.
- A first spike using `Slions.VirtualDesktop` 6.9.2 failed (`0x800706F4`, then process crash `0xC0000005`) and was deleted; it is documented in `docs/compatibility.md`.

Manual acceptance: none run by a human. D01 partially evidenced by an injected hotkey switch (not counted as PASS). U01 partially evidenced by spike measurements (capsule, gap, centering, pass-through hit test); not counted as PASS.

Decisions: own build-gated virtual desktop adapter instead of a third-party package; notifications as invalidation signals; Windows App SDK 2.7.0 as individual packages; spikes stay under `spikes/`.

Blockers (see `docs/compatibility.md`): no second Windows 11 build family, no second monitor or non-100 % DPI, no human session for UAC, credential and UNC identity tests (L01–L04), computer-use automation unavailable on this host (`sidecar_unavailable`). `TestTarget` is not yet created.

Next step: finish S01 with `Tavi.TestTarget` and the non-interactive parts of the launch matrix, then S02 (solution, domain, persistence). The human-run launch/identity, auto-hide reveal and Task View tests stay NOT RUN until a person executes them.

## 2026-11-27 — S02–S08 implementation and release candidate

Commit: none (no commit requested). Nothing pushed.

Host: Windows 11 build 22000.2538 x64, 3440x1440 at 100 %, single monitor, .NET SDK 10.0.403.

Commands and results (all run from the repository root):

- `pwsh scripts\build.ps1` — exit 0, 0 warnings, 0 errors. Note: the build fails with MSB3026 (locked DLLs) while `Tavi.exe` runs; the script stops early with a message in that case.
- `pwsh scripts\test.ps1` — exit 0 in three consecutive runs. Core 158/158, Application 41/41, Windows 20/20 each run. Interactive category not run (NOT RUN).
- `pwsh scripts\publish.ps1` — exit 0. `artifacts\Tavi-1.0.0-preview.1-win-x64.zip` (67.69 MB), SHA256 `F883C18B58D58239DFF2D855A085168A884336652FE09DAED6CF8FF771939C4B`.
- Smoke test of the extracted ZIP from clean data — first start runs, second start exits 0 with one process, Ctrl+Alt+T opens Settings, tray "Tavi beenden" exits, no crash event, lock file removed.
- Settings, Entries page: tree renders names and icons, selection loads the editor, changing the name and clicking Save writes `settings.json`.

Defects found and fixed in this session:

- Published app did not start: `App.xbf`, `Tavi.pri` and page XBFs were missing from the publish output (`XamlParseException 0x802B000A`). Fixed with the `TaviPublishWinUiOutputs` target in `Tavi.App.csproj`.
- Entries tree showed the node type name and an empty editor was visible at start. Fixed with a `TreeViewNode` to `Pin` dictionary, an `ItemTemplate` binding `Content`, and a collapsed editor in XAML.
- Log writer wrote formatted messages although the comment said it did not. Fixed: only the message template and exception type/HRESULT are written. Not exercised at runtime (a clean start writes no log line); verified by build and code review only.
- Temporary first-chance exception trace removed from `Program.cs`.
- `$id` of `schemas/settings.schema.json` changed to a relative id.

Decisions:

- Versioning stays `1.0.0-preview.1`: mandatory checks in `docs/07` are not passed.
- Dependency notices in `THIRD-PARTY-NOTICES.txt`, copied into the ZIP by `publish.ps1`. No `LICENSE` until the owner selects one.
- User guide in German at `docs/08-user-guide.md`.

Not done or not verified:

- GitHub Actions run of `.github/workflows/ci.yml` (no push; NOT RUN). Actions use major tags, not SHAs (deviation).
- Clean Windows 11 VM without SDKs (NOT RUN).
- Manual matrix: D01, D02, U02, U03, G02, L02, L03, L04, W01, W02 (NOT RUN); U01, G01, L01, P01, R01 (PARTIAL). Details in `docs/compatibility.md`.
- Screenshots for the dock modes and mixed group not committed (contain desktop content).
- Restore and build from a clean checkout not run (only from this working tree).
- Test data in `%LOCALAPPDATA%\Tavi` was deleted after testing; no evidence existed that it held user data before.

Blockers: see `docs/compatibility.md` "Release blockers".

## 2026-11-27 — icon and interactive tracker test

`dotnet test tests\Tavi.Windows.Tests\Tavi.Windows.Tests.csproj -c Release -p:Platform=x64 --filter Category=Interactive` — exit 0, 1 passed, about 4 s. Notepad was started, matched, placed and closed by the test. `TAVI_RUN_MUTATING` was not set.

`Assets\Tavi.ico` replaced: a teal plate with a cream dock capsule and three pins, the centre one amber. 16 and 20 px are drawn per pixel for the tray; 24–256 px are the same mark drawn smooth. Tray, program and settings window all read this file. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — exit 0. The already published ZIP still contains the previous icon.

## 2026-11-27 — portable single file

`pwsh scripts\publish.ps1` — exit 0. No git tag, so the stamped version is `1.0.0.0` and `Directory.Build.props` stays `1.0.0-preview.1`. Output is `release\Tavi.exe`, one compressed self-contained file (70,844,749 bytes, SHA256 `C89260B6F8D4C5326B913428A6ADE8A9058D93A04B90BC4EBA47D28E8051B955`). The executable name stays `Tavi.exe`; a renamed file fails with `XamlParseException 0x802B000A` because WinUI loads `Tavi.pri` from that name. Starting `release\Tavi.exe` left the process running after 12 seconds with a WinUI window and no new critical log line; the process was then stopped. The MSI build was not run.

## 2026-11-27 — other user as administrator

Choosing “Als anderer Benutzer” now offers “Als Administrator starten”. That mode does not elevate Tavi. After the credential prompt, `CreateProcessWithLogonW` starts this same executable with `--tavi-elevated-launch` under that account, and the helper only calls `ShellExecuteEx` `runas`. The password is not on the command line. The elevated process is not a child of the dock. A real second-account consent prompt was not run.

`dotnet test tests\Tavi.Core.Tests\Tavi.Core.Tests.csproj -c Release --filter FullyQualifiedName~LaunchPlannerAndGeometryTests|FullyQualifiedName~ResourceCoverageTests` — exit 0, 33 passed. `dotnet test tests\Tavi.Windows.Tests\Tavi.Windows.Tests.csproj -c Release -p:Platform=x64 --filter FullyQualifiedName~LaunchTests` — exit 0, 13 passed. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — exit 0, 0 warnings. `release\Tavi.exe` was not republished.

## 2026-11-28 — other account cannot read Tavi

The administrator launch under the other account started Tavi's own file. That file grants only the signed-in user, so `admin_n.elmer` was denied before any consent prompt. The same route now starts Windows PowerShell from `System32` and lets that process request consent for the target. The command is an encoded script of single-quoted literals, with no execution-policy change and no password on the command line. Access denied on this route is reported as the other account's denial.

`dotnet test tests\Tavi.Core.Tests\Tavi.Core.Tests.csproj -c Release --filter FullyQualifiedName~ResourceCoverageTests` — exit 0, 3 passed. `dotnet test tests\Tavi.Windows.Tests\Tavi.Windows.Tests.csproj -c Release -p:Platform=x64 --filter FullyQualifiedName~LaunchTests` — exit 0, 13 passed. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — exit 0, 0 warnings. The running `release\Tavi.exe` was left alone and does not contain this change. A consent prompt under `admin_n.elmer` was not run.

## 2026-11-28 — dock shortcuts and shell icons

Workspace shortcuts are optional and ordered in `dock.workspaceShortcuts`. The selector stays leftmost, the shortcuts follow, then a separator, then programs and folders. One click switches the desktop. Program and folder slots ask the shell or the window for the icon; the loader thread initializes COM, which it previously did not, so the glyph remained. Workspace shortcuts and Settings stay glyphs.

`dotnet test tests\Tavi.Application.Tests\Tavi.Application.Tests.csproj -c Release --filter FullyQualifiedName~DockProjectorTests` — exit 0, 6 passed. `dotnet test tests\Tavi.Core.Tests\Tavi.Core.Tests.csproj -c Release --filter FullyQualifiedName~ResourceCoverageTests` — exit 0, 3 passed. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — exit 0, 0 warnings.

## 2026-11-28 — settings column, icon range, Global

The workspace list column is 460 DIP so both buttons stay visible. Dock icon size is 12–32 DIP, default 32. A stored size outside that range is clamped when the file is read, so an older 36 does not force recovery.

Global is always the first row in the workspace settings. It can be pinned in the same ordered shortcut list; the empty id means Global. One click switches to a desktop that has no workspace. The globe selector stays the leftmost dock item.

`dotnet test tests\Tavi.Application.Tests\Tavi.Application.Tests.csproj -c Release --filter FullyQualifiedName~DockProjectorTests` — exit 0, 7 passed (Global shortcut). `dotnet test tests\Tavi.Core.Tests\Tavi.Core.Tests.csproj -c Release --filter FullyQualifiedName~PathAndValidationTests|FullyQualifiedName~ResourceCoverageTests` — exit 0, 53 passed. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — exit 0, 0 warnings.

## 2026-11-28 — other account with administrator rights reported only "could not be started"

A UNC executable with `otherUserElevated` showed the generic Unknown message. Cause, verified locally: Windows PowerShell 5.1 `Start-Process` turns every Win32 failure into an `InvalidOperationException` without the code. The helper therefore always exited with 1, including cancel and access denied. The helper now calls `Process.Start` with the `runas` verb, which keeps the `Win32Exception` and exits with its code. A missing target ran through `powershell.exe -EncodedCommand` and exited 2. Other exceptions exit with their HRESULT, and a FACILITY_WIN32 HRESULT is mapped back to the Win32 code. An unknown failure now shows the Windows code in the message.

Logs now also write number, enum and boolean arguments; text stays `(redacted)`. Every launch logs route, mode, target kind, working-directory kind and argument count, then outcome, error and native code. The other-identity path additionally logs a cancelled prompt, a failed `CreateProcessWithLogonW` and the helper exit code. Dock notices are centered above the whole dock.

`dotnet test tests\Tavi.Windows.Tests\Tavi.Windows.Tests.csproj -c Release -p:Platform=x64 --filter FullyQualifiedName~LaunchTests` — exit 0, 13 passed. `dotnet test tests\Tavi.Core.Tests\Tavi.Core.Tests.csproj -c Release --filter FullyQualifiedName~ResourceCoverageTests` — exit 0, 3 passed. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — exit 0, 0 warnings. Not run: a real consent prompt as the other account.

## 2026-11-28 — other account with administrator rights: command line too long

The new log showed `CreateProcessWithLogonW` failing with 0x80070057 (87) before any prompt. Its command line is limited to 1024 characters; the Base64 `-EncodedCommand` was about 1600. The earlier `Start-Process` script also exceeded the limit, so this route never reached the consent prompt. The helper is now one single-line script passed as one `-Command` argument with single-quoted literals, about 500 characters for a UNC program. The length is checked before the credential prompt. FACILITY_WIN32 HRESULTs are reduced to the Win32 code. Through `powershell.exe -Command` with quoted arguments, an unreachable UNC target exited with 67.

`dotnet test tests\Tavi.Windows.Tests\Tavi.Windows.Tests.csproj -c Release -p:Platform=x64 --filter FullyQualifiedName~LaunchTests` — exit 0, 13 passed. `dotnet test tests\Tavi.Core.Tests\Tavi.Core.Tests.csproj -c Release --filter FullyQualifiedName~Win32` — exit 0, 12 passed. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — exit 0, 0 warnings. Not run: a real consent prompt as the other account.

## 2026-11-28 — Settings comes to the front

The Settings button only called `Window.Activate()`, which the foreground lock can refuse because the dock never activates. `App.ShowSettings` now restores the window, raises it briefly topmost and activates it. A Settings window on another desktop is closed and reopened on the current one instead of switching the desktop. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — exit 0, 0 warnings. Not checked interactively.

## 2026-11-28 — dot gap, custom pin icons, pin open windows, 3-second hold reorder

The active/running dot now sits at 1 DIP from the bottom edge (4×4) with the icon host shifted up by 4 DIP so the dot stays clear of the icon. `Pin` gained an optional `PinIcon` (`Default`, `WindowsGlyph`, `CustomSvg` with hex `PathColor` and `BackgroundColor`) plus `IconCatalog` and validation. `EntriesPage` offers 5 contextual suggestions with "Show more" for Windows glyphs and SVG icons, plus path and background color swatches/hex inputs. Right-clicking an open program tile in the unpinned running popup offers to pin it to the active workspace or globally. Reordering in the dock starts after holding an icon for 3 seconds and is clamped strictly within its `|` separator-bounded section (`DockSection`).

`dotnet test tests\Tavi.Core.Tests\Tavi.Core.Tests.csproj -c Release --filter "FullyQualifiedName~PathAndValidationTests|FullyQualifiedName~ResourceCoverageTests"` — exit 0, 54 passed. `dotnet test tests\Tavi.Application.Tests\Tavi.Application.Tests.csproj -c Release --filter FullyQualifiedName~DockProjectorTests` — exit 0, 8 passed. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — exit 0, 0 warnings. Not checked interactively.

## 2026-11-28 — click activates the open program; new instance from the context menu

Dock clicks on a pin now activate the open window of the same program on the current desktop, or switch to the desktop where it is open. `ReusePolicy` was a per-entry setting whose default `newInstance` every existing entry carried, so clicks started duplicates. The setting is removed: `LaunchPinAsync(pin, mode, newInstance, ct)` decides per launch, `DockWindow` passes `newInstance: true` only for the new context menu entry "Neue Instanz starten" (`menu.newInstance`). Workspace start and auto-start use the normal rule (`newInstance: false`); this also applies to entries that previously always started a second process. Elevated, other-user and network-only starts never reuse. The editor control "Vorhandenes Fenster" is removed.

Persistence: schema version 2. `ConfigSerializer` migrates schema 1 by dropping the `reusePolicy` member before the strict mapping; every other unknown member is still rejected. `schemas/settings.schema.json` and `settings.example.json` are updated (the example also used `iconSizeDip` 36, outside the 12–32 range, which had made `Synthetic_example_file_is_valid_and_round_trips` fail since the icon range change; now 32).

Icons: `ShellIconProvider` cached a timed-out load as `null` for the whole session, because the 3-second deadline sat inside the cached task. The cache now holds the load itself; only the caller waits at most 3 seconds. The two load paths (file and window icon) share one helper. The dock re-renders on a timer, so a load that finishes later is picked up. This is a code-level finding. That it explains the observed grey folder glyph versus the yellow folder in Settings is a hypothesis, not verified; the trigger on the user's machine is not known.

`dotnet build Tavi.sln -c Release` — 0 warnings, 0 errors. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — 0 warnings, 0 errors. `dotnet test Tavi.sln -c Release --no-build` — Core 167 passed, Application 46 passed, Windows 24 passed. New tests: `A_normal_start_activates_an_existing_window_instead_of_launching`, `A_new_instance_start_launches_even_when_a_window_is_open`, `Schema_1_files_lose_the_removed_reuse_policy_and_load_as_the_current_schema`, `Current_schema_still_refuses_reuse_policy_as_an_unknown_member`. Not checked interactively: click reuse on the real desktop, the context menu entry, and whether the dock icon now matches Settings.

## 2026-11-28 — third dock mode "Primär" (taskbar hidden, opt-in)

`DockMode` has three values: `Supplementary` (UI "Ergänzend"), `Primary` (UI "Sekundär", the former primary mode with the shared icon for unpinned windows) and `TaskbarHidden` (UI "Primär", JSON `taskbarHidden`). In the new mode the native taskbar is hidden with `ShowWindow` on `Shell_TrayWnd` and each `Shell_SecondaryTrayWnd`; the dock sits on the monitor bottom, hover reveals the bar (wrong assumption, corrected in the next entry), and a Windows-logo dock item (`TaskbarToggle`, first item) shows and hides it per click. `DockGeometry.TaskbarHiddenWanted` is the pure rule: hidden only in the mode, while the dock is visible and the user has not shown the bar. `DockHost` shows only a bar it hid itself and restores it on detach; it re-applies the state after `TaskbarCreated`. This is an explicit exception to the earlier "Tavi never changes the taskbar" rule in docs/04 and docs/02 and to AGENTS.md rule 5 ("never patch native taskbar internals"); the user chose it on 2026-11-28. The mode needs an auto-hidden taskbar and otherwise falls back to supplementary (corrected in the next entry: the mode sets auto-hide itself).

Assumptions not verified: that a bar shown by the toggle under auto-hide stays visible (it may slide away again on focus change, so the toggle state can disagree with what is visible); that Win key and Start work while the bar is hidden; the work-area and Explorer-restart behavior. None of these was tested interactively; the real taskbar was not hidden during this session.

`dotnet build Tavi.sln -c Release` — 0 warnings, 0 errors. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — 0 warnings, 0 errors. `dotnet test Tavi.sln -c Release --no-build` — Core 173 passed, Application 47 passed, Windows 24 passed. New tests: `TaskbarHidden_mode_sits_on_the_monitor_bottom_and_needs_an_auto_hidden_taskbar`, `Taskbar_is_hidden_only_in_taskbar_hidden_mode_while_the_dock_is_visible_and_not_revealed` (5 cases), `Taskbar_hidden_mode_puts_the_taskbar_toggle_first_and_shares_unpinned_windows_like_secondary`. Interactive test U04 in docs/07 is NOT RUN.

## 2026-11-28 — taskbar-hidden mode: hover correction, auto-hide switching, edge guard

The user tested the previous entry: with auto-hide on, hovering the bottom edge still shows the taskbar, and a click alone does not. The earlier assumption that `SW_HIDE` suppresses the reveal was wrong; Explorer reveals an auto-hidden bar itself. Mode "Primär" now also switches the taskbar's auto-hide setting (`ABM_SETSTATE`, always-on-top flag carried over): on while the bar is hidden, off while the toggle shows it. While hidden, `TaskbarEdgeGuard` keeps a nearly transparent window two physical pixels high on the bottom edge of the taskbar monitor, so the pointer does not reach the reveal. The dock sits above a shown bar and on the monitor edge while the bar is hidden; a hidden bar's rectangle no longer lifts the dock (`TaskbarInfo.Visible`). Auto-hide is restored on leaving the mode, on tray-hide and on detach; before the first change the user's value is written to `taskbar-state.json` in the Tavi data folder, and the next start restores it after a crash. A `Secondary` (Sekundär) dock keeps its previous behaviour and does not touch the taskbar.

Decisions: the guard is an input window, which docs/04 forbade before; this is an explicit exception the user chose. It covers the bottom rows of the monitor, including scrollbars of other windows; the second monitor's taskbar is not guarded. Auto-hide changes are visible in Settings; that is the explicit user choice.

`dotnet build Tavi.sln -c Release` — 0 warnings, 0 errors. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — 0 warnings, 0 errors. `dotnet test Tavi.sln -c Release --no-build` — Core 175 passed, Application 47 passed, Windows 24 passed. Changed tests: the fallback test became `TaskbarHidden_mode_never_falls_back_because_tavi_sets_auto_hide_itself`; new `TaskbarHidden_bar_hidden_by_tavi_sits_on_the_monitor_bottom_and_ignores_its_stale_rectangle` and `TaskbarHidden_bar_shown_by_the_toggle_keeps_the_dock_above_the_work_area`. NOT RUN interactively: whether the guard stops the reveal, whether the auto-hide change sticks, click behaviour, crash restore and the always-on-top flag (see U04).

## 2026-11-28 — antialiased dock corners, shell icon fallback and taskbar toggle separator

The dock now uses native Windows 11 DWM rounded corners (`DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND`) via `WindowShaping.EnableNativeRounding` for hardware-antialiased edges without a 1-bit GDI mask; `SetWindowRgn` remains only as a fallback when DWM rounding is unavailable (and for popups). A first attempt with a transparent `SystemBackdrop` was reverted after the user's screenshot showed the `OverlappedPresenter` window surface staying opaque white behind the inner border. `ShellIconProvider` expands environment variables, falls back from `IShellItemImageFactory` to `SHGetFileInfoW` (direct and `SHGFI_USEFILEATTRIBUTES`) for unauthenticated/offline paths, and lets callers await the cached load so slow icons replace the placeholder glyph as soon as they arrive (the 4-slot semaphore is still released after 3 s). `DockWindow.Render` includes `Pin.Target` in its signature. `DockProjector` inserts a `Separator` (`sep-taskbar`) between `TaskbarToggle` and `WorkspaceSelector` in `TaskbarHidden` mode.

`dotnet build Tavi.sln -c Release` — 0 warnings, 0 errors. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — 0 warnings, 0 errors. `dotnet test Tavi.sln -c Release --no-build` — Core 175 passed, Application 47 passed, Windows 24 passed. Interactive visual verification of the antialiased corners and icon fallback is NOT RUN.

## 2026-11-28 — reuse open windows for elevated and other-user pins

Following the user's explicit rule change for docs/05, `IWindowTracker.FindReusable` now takes the effective `LaunchMode` and filters through `RunningMatcher.MatchesContext`: `Normal` reuses only `SameUser && !IsElevated`, `Elevated` reuses `IsElevated`, `OtherUser` / `OtherUserElevated` reuse `!SameUser`, and `NetworkOnly` never reuses. `WorkspaceCoordinator.LaunchLeafAsync` activates a matching window on the current or another desktop before launching, and reports UIPI activation denials (`AccessDenied`) instead of silently opening a second instance. "Neue Instanz starten" (`newInstance: true`) still starts a new process. `dotnet build Tavi.sln -c Release` — 0 warnings, 0 errors; `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — 0 warnings, 0 errors; `dotnet test Tavi.sln -c Release --no-build` — Core 175, Application 59, Windows 24 passed. Interactive verification of UIPI activation on elevated/other-user windows is NOT RUN.

## 2026-11-28 — smaller taskbar icon, submenu stay-open fix, BindIcon DispatcherQueue marshalling

Three UI fixes: `TaskbarToggle` now renders at `0.72 * IconSizeDip` instead of `1.0`. `PopupEntry` gained `KeepsPopup` so submenu entries (`ShowOtherUserMenu`, `ShowTargetMenu`, `ShowRemoveConfirmation`, keyboard menu submenus) skip the preceding `Hide()` in `PopupWindow.OnItemClick`, preventing the queued `Deactivated` event from closing the submenu immediately. `UiHelpers.BindIcon` now explicitly marshals the icon swap back onto `DispatcherQueue.GetForCurrentThread() ?? host.DispatcherQueue` after `ConfigureAwait(false)` (a freshly constructed `Panel` in `DockWindow.MakeCell` is not in the visual tree yet, so `host.DispatcherQueue` could be null and cause background-thread `RPC_E_WRONG_THREAD` failures to be swallowed, leaving random folder pins on the fallback glyph). Added `Parallel_folder_icon_loads_always_return_non_empty_bitmaps` in `Tavi.Windows.Tests`.

## 2026-11-28 — hover title bar above dock and always-on-top active workspace badge

Added `DockPillWindow`, a small non-activating, click-through (`WS_EX_TRANSPARENT`) topmost window with native Windows 11 DWM rounded corners, owned and closed by `DockWindow`. Hovering a dock icon (except the Running slot, which opens its own hover popup) shows the item title centered 8 DIP above the dock (`DockGeometry.HoverBannerBounds`) instead of a standard tooltip. A second instance at the left edge of the work area, vertically centered on the dock (`DockGeometry.WorkspaceBadgeBounds`), keeps the active workspace name (or Global) always on top while the dock is visible. `dotnet build Tavi.sln -c Release` — 0 warnings, 0 errors; `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — 0 warnings, 0 errors; `dotnet test Tavi.sln -c Release --no-build` — Core 177, Application 59, Windows 24 passed. Interactive visual verification is NOT RUN.

## 2026-11-29 — auto-create desktop on new workspace, pin minimize/restore toggle and multi-instance DWM thumbnail chooser

`WorkspacesPage.OnAdd` now immediately calls `CreateDesktopForWorkspaceAsync` after `CreateWorkspaceAsync` when desktop creation is usable, so adding a workspace directly creates and binds a native virtual desktop with that name. `IWindowTracker` gained `ToggleWindowAsync` (minimizes when `!IsIconic` and `GetForegroundWindow() == hwnd`, otherwise restores and activates). Clicking a pinned executable in `DockWindow` now toggles its single running window on this desktop, opens a live DWM thumbnail chooser when multiple instances are open, or launches/switches desktop when none is open here. Hovering a multi-instance pin opens the same `PopupWindow.ShowWindowThumbnails` chooser above the icon (DWM thumbnails via `WindowShaping.RegisterThumbnail` / `UpdateThumbnail` / `UnregisterThumbnail`, cleared deterministically on hide/reset/close). `dotnet build Tavi.sln -c Release` — 0 warnings, 0 errors; `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — 0 warnings, 0 errors; `dotnet test Tavi.sln -c Release --no-build --filter "Category!=Interactive"` — Core 177, Application 59, Windows 24 passed. Interactive verification on the real desktop is NOT RUN.

## 2026-11-29 — larger icon-to-dot gap at unchanged dock height

`DockWindow.xaml` now uses vertical `Strip` padding `8,4,8,4` and `DockWindow.MakeCell` gives cells height `cell + 6` with icon host margin `(0, 0, 0, 10)`, increasing icon-to-dot clearance from 3 DIP to 9 DIP while keeping `DockGeometry.HeightDip` unchanged. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — 0 warnings, 0 errors. Visual check NOT RUN.

## 2026-11-29 — crisp high-DPI dock icons

Fixed pixelated sticky dock icons across three spots: `DockWindow` now triggers a re-render on `Root.Loaded` and includes `RasterizationScale` in its render signature so startup icons do not stay stuck at 1.0x scale; `UiHelpers.BindIcon` requests 2x supersampled icons (minimum 64 px) for crisp downscaling; and `ShellIconProvider.ExtractWindow` prefers the high-resolution shell icon of the executable over low-resolution `WM_GETICON` (keeping the window-icon-first rule for `ApplicationFrameHost.exe`). Visual check NOT RUN.

## 2026-11-29 — remove workspace selector button; default Global shortcut on dock

Removed `DockItemKind.WorkspaceSelector` and the separate selector badge from `DockProjector` and `DockWindow`. `DockProjector` now always includes the Global shortcut (`GlobalShortcutId`) by default (respecting its saved order if already present in `WorkspaceShortcuts`), followed by any additional workspaces enabled in Settings and the `sep-workspaces` separator. Right-clicking Global opens `ShowWorkspaceMenu`; `WorkspacesPage` shows Global as enabled by default and keeps reordering working. Visual check NOT RUN.

## 2026-11-30 — immediate press-and-drag dock reorder (no 3s hold)

Removed `_holdTimer` in `DockWindow.xaml.cs`. Reordering pinned items and workspace shortcuts within their separator-bounded section now starts immediately once the pointer moves at least 6 DIP while the left mouse button is held, hiding any open hover popup/banner; movements under 6 DIP remain normal clicks. Pointer handlers and capture now live on `Root` (hit-testable background) with explicit `_holdButton.ReleasePointerCapture` before `Root.CapturePointer`, because `Strip.CapturePointer` failed while the button still held capture. Visual check NOT RUN.

## 2026-11-30 — shortcut icons, exe icon picker and URL favicons

(1) `ShellIconProvider` now resolves `.lnk` icon locations via `IShellLinkW.GetIconLocation` (via `ShortcutResolver.TryReadIconInfoOnSta`) and `.url` `IconFile`/`IconIndex` (or `URL` favicon fallback) first, so pinned shortcuts display their configured icon. (2) Added `PinIconKind.FileIcon` and optional `PinIcon.Index` (validated in `ConfigValidator`), `IIconProvider.GetIconAtIndexAsync` and `ListFileIconsAsync` (via `PrivateExtractIconsW`), plus the file icon picker UI on `EntriesPage` (pre-filled with `.exe` target) and `WorkspacesPage`. (3) Added `IIconProvider.GetFaviconAsync` using `HttpClient` (`/favicon.ico` + `<link rel="...icon...">` fallback) and `Windows.Graphics.Imaging.BitmapDecoder`, wired into `UiHelpers.BindPinIcon` for `ItemKind.Url`. Visual check NOT RUN.

## 2026-11-30 — keep preview popup open on close, reliable exe icons, sticky save bar for entry name

(1) Clicking `×` on a window tile in `PopupWindow` now keeps the popup open, removes the closed entry and resizes/rebinds the remaining tiles (closing the popup only when no windows remain, or replacing it with a notice if `WM_CLOSE` is denied). (2) `ShellIconProvider` now rejects invisible bitmaps in `ReadPixels`, extracts local `.exe` icons via `PrivateExtractIconsW` as a fallback before generic type icons, and evicts transient `null` results for non-UNC paths instead of caching them for the whole session; added parallel `.exe` icon test (incl. `chrome.exe` when installed). (3) `EntriesPage` keeps Save/Revert in a sticky footer outside the `ScrollViewer` and commits `NameBox` edits on `Enter`. Visual check NOT RUN.

## 2026-11-30 — close button in window previews and custom workspace icons

(1) Window preview tiles in `PopupWindow` (both `FillThumbnailTiles` for pinned open windows — now shown on hover from 1+ open window — and `FillWindowTiles` for unpinned open windows) now show a top-right `×` close button. Clicking it calls `IWindowTracker.CloseWindowAsync` which sends graceful `WM_CLOSE` via `PostMessageW` (never `TerminateProcess`) and reports UIPI refusal (`closeDenied`) as a centered notice. (2) `Workspace.Icon` and `DockSettings.GlobalIcon` reuse `PinIcon` with `ConfigValidator` validation, `DockProjector` projection, `DockWindow` rendering and a symbol picker with "Reset to default" on `WorkspacesPage` (reusing `IconCatalog.Suggest` with a query/tag overload). Visual check NOT RUN.

## 2026-11-30 — fixes: EntriesPage remove button, stale group popup tiles, 3s hold-drag reorder

Three bugs fixed: (1) `EntriesPage.xaml` toolbar had 10 buttons with default padding exceeding the 380 DIP column, clipping `RemoveButton`; compact toolbar button padding (`8,6`, `MinWidth=0`) keeps all 10 visible. (2) `DockWindow.Render` did not update `Button.Tag` when the dock's visual signature was unchanged (group child edits/removals), so reopening a group popup showed deleted tiles whose second removal failed with "The entry does not exist."; `Render` now refreshes `Tag` references and `ShowGroupPopup` resolves the current group via `ConfigTree.Find`. (3) 3-second hold-drag reorder captured the pointer on `Button`, so `ButtonBase` released capture and fired `PointerCaptureLost` synchronously before `OnReorderPointerReleased` could commit; handlers and pointer capture moved to `Strip`, and `CommitSectionReorderAsync` now uses `ConfigTree.Reorder`. Visual check NOT RUN.

## 2026-11-30 — enlarged window preview on hover

Hovering a window tile (thumbnail chooser, open-windows list) for 250 ms shows `WindowPreviewWindow`: a click-through, non-activating overlay with a DWM thumbnail of that window, placed by `PreviewGeometry` (centered in the work area, max 70 %, not magnified beyond the window size) and stacked directly below the popup via `WindowShaping.PlaceBelow`. `PopupWindow` owns it and hides it on tile exit, `Hide` and `Reset`. Source windows are never activated or moved. Three geometry tests added; build and all tests pass. Visual check NOT RUN, so the behavior for minimized windows (DWM source size) and elevated or other-user windows (DwmRegisterThumbnail may refuse; then nothing is shown) is unverified; new manual check G03.

## 2026-11-30 — keep a chosen shortcut as the .lnk file

The WinRT file picker returns the target of a selected `.lnk`. `Dialogs.PickFileAsync` now uses `ShellOpenFileDialog`, which sets `FOS_NODEREFERENCELINKS`, so the stored entry stays a shortcut and a normal launch shell-opens that file. Dropped `.lnk` paths were already classified by `PinFactory`. Elevated and other-identity launches still resolve the link. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — exit 0, 0 warnings. `dotnet test tests\Tavi.Windows.Tests\Tavi.Windows.Tests.csproj -c Release -p:Platform=x64 --filter FullyQualifiedName~Open_dialog_keeps` — exit 0, 1 passed (option bit only; the dialog was not shown). Visual check of choosing a `.lnk` NOT RUN.

## 2026-11-30 — all popups centered above the dock

Menus, group popups, open-window lists, thumbnail choosers and notices were positioned above the opening icon; only notices and the dock menu used the dock bounds. `PopupWindow.Reset` now takes the dock bounds as position anchor for every popup (opening icon as fallback only while the dock is not visible) and keeps the icon as hover source. The fixed 48 px hover bridge became `PopupGeometry.HoverBridge(source, popup)` because icon and popup can now be offset horizontally. This supersedes the earlier "anchored above the clicked icon" rule in docs/04 and G01. Unit tests added for dock-centered placement and the bridge. Visual check NOT RUN.

## 2026-11-30 — group popup opens on hover

A group icon now opens its popup on hover, centered above the icon (existing `PopupGeometry`), without taking focus; it closes with the pointer using the same hover timer and bridge as the open-windows popup. A click on the icon or any activation inside the popup (search, footer, nested group, back) makes it sticky (focus, Esc, outside click). `PopupWindow.ShowGroup` gained `sticky`; `IsPassive` stops a hover from replacing a click-opened group or a menu; `OnCellClick` and the dock menu share `ShowGroupPopup`. Visual check NOT RUN.

## 2026-11-30 — elevated other-user window cannot be foregrounded

Live check (read-only): `ArchiveTwo.ConfigExplorer` (pin mode `otherUserElevated`) is open, minimized, on the Archivierung desktop, and matched correctly by `RunningMatcher`. Activation is refused by UIPI because the window is elevated and Tavi is not. Tavi cannot restore or raise it without elevating itself, which docs/05 excludes, so no workaround was implemented. Added `LaunchErrorCode.ForegroundDenied` with a specific message (taskbar or Alt+Tab), replacing the generic `AccessDenied` for failed activations of reused windows. Tests: Core 177, Application 62, Windows 25 passed. Visual check NOT RUN.

## 2026-11-29 — pinned folder window tracking (local/UNC + subfolders) and separator before Settings

Added `ExplorerLocationReader` (`src/Tavi.Windows/Tracking/ExplorerLocationReader.cs`) using the documented `IShellWindows` / `IWebBrowserApp` COM API (and `IShellBrowser` visibility check for active Windows 11 Explorer tabs) on `WindowTracker`'s STA thread, populating `TrackedWindow.FolderPath` without network I/O or Explorer injection. Extended `RunningMatcher` and `DockProjector` so pinned folders (local, drive root, mapped share, UNC) match Explorer windows at the base path or any subfolder on a `\` path boundary (preferring the most specific pin when nested), show the running dot, toggle foreground/background on click, stay out of the unpinned slot, and retain their folder icon instead of `explorer.exe`'s icon. Added a vertical separator (`sep-settings`) before the Settings icon whenever the preceding item is not already a separator. Visual check NOT RUN.

## 2026-11-30 — side dock on the left or right edge

`DockPlacement` gained `leftCenter` and `rightCenter`. The capsule stacks downward, centered on the monitor, with the configured gap to that edge. Popups, the hover title and the workspace badge open inward. Hovering the dock's left or right edge shows an arrow that saves that side; the bottom edge of a side dock shows a down arrow back to `bottomCenter`. `dotnet test tests\Tavi.Core.Tests\Tavi.Core.Tests.csproj -c Release --filter FullyQualifiedName~Geometry|FullyQualifiedName~PopupGeometry` — exit 0, 54 passed. `dotnet test tests\Tavi.Core.Tests\Tavi.Core.Tests.csproj -c Release --filter FullyQualifiedName~ResourceCoverage --no-build` — exit 0, 3 passed. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — exit 0, 0 warnings. Visual check NOT RUN.

## 2026-11-30 — side-dock arrows sit outside the capsule; vertical row keeps its ends

The edge arrows were buttons inside the capsule, so they covered icons. They are now separate windows just outside the edge. A vertical cell is `CellDip` plus the running-dot clearance; the window length counts that, so the taskbar toggle and Settings are no longer clipped off the ends. `dotnet test tests\Tavi.Core.Tests\Tavi.Core.Tests.csproj -c Release --filter FullyQualifiedName~A_right_dock|FullyQualifiedName~A_left_dock` — exit 0, 3 passed. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — exit 0, 0 warnings. Visual check NOT RUN.

## 2026-11-30 — clock above a hidden taskbar; open programs beside Settings

In Primary (`taskbarHidden`), with the dock at the bottom and the Windows taskbar hidden, the system time and date sit on one line, centered above the dock, in a half-transparent pill, and hide while a popup, notice or hover title is open. In Secondary and Primary, one button immediately left of Settings lists every open window of the current desktop. Hover or click opens that list centered above the dock; a right-click on an entry posts the window's own system-menu command. `dotnet test tests\Tavi.Application.Tests\Tavi.Application.Tests.csproj -c Release --filter FullyQualifiedName~DockProjectorTests` — exit 0, 13 passed. `dotnet test tests\Tavi.Core.Tests\Tavi.Core.Tests.csproj -c Release --filter FullyQualifiedName~Clock_sits|FullyQualifiedName~ResourceCoverage` — exit 0, 4 passed. `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — exit 0, 0 warnings. Visual check NOT RUN.

## 2026-11-30 — workspace badge follows the dock into the bottom corner

A bottom dock still shows the workspace name at the left edge of the work area, vertically centered on the dock. A left dock puts that badge in the bottom-left corner and a right dock in the bottom-right corner. If the capsule already fills the corner, the badge moves up clear of it. `dotnet test tests\Tavi.Core.Tests\Tavi.Core.Tests.csproj -c Release --filter FullyQualifiedName~Workspace_badge` — exit 0, 2 passed. Visual check NOT RUN.

## 2026-12-02 — two display modes; taskbar-hidden mode checks Windows build

The secondary mode (Primary, UI "Sekundär") is removed. DockMode has two values: Supplementary (UI "Ergänzend") and TaskbarHidden (UI "Primär"). Mode C no longer depends on a taskbar the user has set to auto-hide: Tavi sets auto-hide itself, as before, and selecting the mode docks the dock at the bottom (DockSettings.WithMode). A new DockCapabilities (Core, Results.cs) is probed by DockHost on attach: the taskbar mode needs Windows build 22000 or later and a Shell_TrayWnd. DockGeometry.ResolveMode applies the mode only where the capability is usable; otherwise the dock stays supplementary without touching the taskbar, the Settings radio button is disabled, and Diagnostics names the reason. Stored "mode": "primary" loads as supplementary (ConfigSerializer.MigrateRemovedModes). schemas/settings.schema.json, docs/01, 02, 04, 06, 07, 08 and the README are updated. The build check is a lower bound: only build 22000.2538 has been run on the host, and no build below 22000 was tested. Tests: dotnet build Tavi.sln -c Release — 0 warnings, 0 errors; pwsh scripts\test.ps1 — exit 0, Core 192, Application 63, Windows 26 passed (non-interactive). dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64 — exit 0, 0 warnings. New tests: Taskbar_hidden_mode_is_applied_only_where_its_capability_is_available, Selecting_taskbar_hidden_mode_docks_the_dock_at_the_bottom, Taskbar_hidden_capability_requires_windows_11_and_a_taskbar (theory), Stored_secondary_mode_loads_as_supplementary_and_never_as_taskbar_hidden, Taskbar_hidden_mode_is_applied_only_when_the_dock_reports_its_capability (Windows). Visual and interactive checks, including U04 (auto-hide set without a manual Windows setting, reveal, click, restore), are NOT RUN.

## 2026-12-02 — auto-hide is restored after a forced end

Orderly exits already restored the setting (Closed, Detach, RestoreAutoHide); a forced end ran no code and was only repaired at the next start. Now the same Tavi.exe runs as a watcher while Tavi has changed the setting: `TaskbarWatchdog` (switch `--tavi-taskbar-watchdog <pid> <start ticks> <marker path>`, handled in Program.Main before the single-instance mutex) waits for the Tavi process, then restores through `TaskbarRecovery.Restore`, the same code the next-start recovery uses. The taskbar access moved out of DockHost into `ShellTaskbarControl` (ABM_SETSTATE now uses the Shell_TrayWnd handle instead of the dock window, so the watcher without a window can call it); marker file handling moved into `TaskbarRecovery`. The marker is written before the watcher starts; the orderly restore deletes the marker before it stops the watcher. DockHost also handles WM_ENDSESSION (wParam true) through Detach. Limits: ending the whole process tree or a power loss ends the watcher too, the next start restores from the marker. Under `dotnet.exe` (developer run) no watcher starts. Tests: dotnet build Tavi.sln -c Release — 0 warnings, 0 errors; pwsh scripts\test.ps1 — exit 0, Core 192, Application 63, Windows 36 passed (10 new: TaskbarRecoveryTests with a fake taskbar, a real child process, recycled and missing process ids, argument validation). Interactive, run on the host (Windows 11 build 22000.2538, auto-hide was on): `The_shell_control_toggles_auto_hide_and_restores_the_original_value` PASS (ABM_SETSTATE with the Shell_TrayWnd handle flips the flag and restores the full state). Real watcher process: with the marker set to true and auto-hide switched off, the built Tavi.exe stayed alive while a dummy process lived and, after Stop-Process -Force on the dummy, set auto-hide back to on, deleted the marker and exited with 0 — PASS. Not run: killing a running Tavi in taskbar-hidden mode end to end (U04), WM_ENDSESSION delivery to the WinUI window on a real logoff, and the dock reaction on a real Windows-settings check mark.

## 2026-12-02 — leaving the taskbar-hidden mode always switches auto-hide off

Finding: the previous restore put back the auto-hide value that was set before the mode was selected. On this host auto-hide was on already (left from the former manual mode), so leaving the mode and exiting Tavi kept the check mark; no marker and no Tavi process were left over, so it was the design, not a missed restore. Decision on user request: `TaskbarRecovery.AutoHideAfterMode = false`; every restore path (leaving the mode, tray hide, exit, WM_ENDSESSION, watcher after a forced end, next-start recovery) switches auto-hide off and shows a bar Tavi hid. The marker no longer stores a value (`{"autoHideManagedByTavi":true}`); its content is ignored, so markers of the previous format also end in "off". Consequence documented in docs/04 and 08: a user who keeps auto-hide on permanently has to switch it on again after using the mode. DockHost keeps a bool `_autoHideManaged` instead of the remembered value. Tests: dotnet build Tavi.sln -c Release — 0 warnings, 0 errors; pwsh scripts\test.ps1 — exit 0, Core 192, Application 63, Windows 35 passed (TaskbarRecoveryTests updated: restore always off, unreadable and old-format markers also off, watcher tests expect off). Real watcher process on the built Tavi.exe with auto-hide on beforehand: after Stop-Process -Force on the watched dummy, auto-hide was off, marker deleted, exit 0 — PASS; the original value (on) was set back afterwards by the test script. NOT RUN: the interactive U04 path in the real dock (select Primär, switch to Ergänzend, exit via the tray menu) and the existing auto-hide state on this host was left untouched.

## 2026-12-02 — Windows sign-in startup (Settings > Startup)

Implements docs/08-customization.md section 3. Port `IStartupRegistrationService` (Tavi.Application) with states Absent, Registered, Repairable, Conflict, Error; adapter `StartupRegistrationService` (Tavi.Windows): one `Tavi.lnk` in the user's Startup folder, written through IShellLink/IPersistFile on a bounded STA thread to a temporary name and moved into place, recognized as Tavi's own by its description plus the exact argument `--autostart`; any other `Tavi.lnk` is a conflict and never changed or removed. Only a running `Tavi.exe` on a local drive is registered (a developer run under dotnet.exe is refused; the reason is shown in Diagnostics). The state is read from the file on every refresh and is not part of settings.json, export or import. The Windows Startup Apps state is not read (no documented API); the page links to ms-settings:startupapps. New Settings page `StartupPage` (switch, status, Repair, open Startup folder, open Windows startup apps), resource keys nav.startup, startup.* in English and German. `Program.Main` parses `--autostart`: a second autostart launch exits without signalling the running instance; the first one passes the flag to `App`, which waits in `ShellReadiness.WaitAsync` (taskbar window exists, polled every 500 ms, limit 90 s then start anyway, then 5 s settle) before `AppServices` are created; the single-instance mutex is held meanwhile. Tests: dotnet build Tavi.sln -c Release — 0 warnings, 0 errors; pwsh scripts\test.ps1 — exit 0, Core 192, Application 63, Windows 61 passed (26 new: StartupRegistrationTests with temporary folders, a hand-made foreign shortcut, moved and deleted executables, refused names and paths, argument recognition; ShellReadinessTests for wait, limit and cancellation). Interactive on the host (Windows 11 build 22000.2538): `The_real_startup_folder_gets_and_loses_the_shortcut` PASS (Tavi.lnk created in the real Startup folder with a stand-in Tavi.exe, status Registered, removed again; folder unchanged afterwards). Real `Tavi.exe --autostart` while another Tavi was running: exit 0 at once, no Settings window appeared in the running instance — PASS for the second-launch rule. NOT RUN: the first-launch delay with the real executable (a Tavi of the user was running; the mutex is per session), an actual sign-out/sign-in and restart/shutdown (C04), the Windows Startup Apps page interplay, and visual checks of the new page (light/dark, high contrast, 200 % scaling).
## 2026-12-02 — taskbar watcher no longer in Tavi's process tree

Finding: with only the main process killed (Stop-Process), the watcher from the previous entry restored correctly (release build 13:14: auto-hide back to its set value, bar visible, marker deleted). The reported failure therefore comes from ending the app group or process tree, which also ended the watcher, a child of Tavi and the same image. Change: `TaskbarWatchdog.Start` now starts a launcher (`--tavi-taskbar-watchdog-launch`, same executable) that starts the watcher and exits, so the watcher has no living parent; the watcher also polls the marker once per second and ends when it disappears (an orderly restore), so DockHost no longer keeps a process handle (`_watchdog`/`StopWatchdog` removed). Tests: dotnet build Tavi.sln -c Release — 0 warnings, 0 errors; pwsh scripts\test.ps1 — exit 0, Core 192, Application 63, Windows 62 passed (new: watcher ends without restoring when the marker disappears; launcher argument validation). On the host with a real Tavi in taskbar-hidden mode (settings.json temporarily switched, restored afterwards; auto-hide restored to its original on): build output and the freshly published release\Tavi.exe, `taskkill /PID <tavi> /T /F` — the watcher showed "parent alive: False", survived, and 5 s later auto-hide was off, the bar visible and the marker gone — PASS. Killing all `Tavi.exe` by name (`Get-Process Tavi | Stop-Process`) ended the watcher too and left auto-hide set and the marker behind — this is the documented remaining limit (next start restores). NOT RUN: Task Manager "End task" on the app group (computer-use was unavailable: sidecar rejected its launch token), so it is open whether the group kill follows the parent links or the image name.
## 2026-12-02 — workspace badge can be dragged and mirrored

The workspace badge (`DockPillWindow(movable: true)`) is no longer click-through: it shows the move cursor (`InputSystemCursorShape.SizeAll`), follows the pointer after 6 DIP of movement while the button is held (screen position from `GetCursorPos`, kept on the monitor under the pointer) and stays where it was dropped. The dropped position is stored nowhere; it holds until the computed origin changes, the dock hides, or the badge is clicked without dragging, which returns it to the computed origin. A double click raises `FlipRequested`; `DockWindow` toggles a session-only `_badgeMirrored` and `DockGeometry.WorkspaceBadgeBounds(..., mirrored)` returns the opposite side for every placement (right edge beside a bottom dock, opposite bottom corner beside a side dock). Without room on the mirrored side the badge stays on its original side instead of vanishing. The hover title stays click-through. Tests: `dotnet build Tavi.sln -c Release` — 0 warnings, 0 errors; `dotnet build src\Tavi.App\Tavi.App.csproj -c Release -p:Platform=x64` — 0 warnings, 0 errors; Core 194 and Application 63 passed (two new mirrored-badge geometry tests). NOT RUN: Windows adapter tests (a Tavi instance of the user was running) and every interactive check: drag, cursor, click returning the badge, double click flipping on a bottom, left and right dock, multi-monitor and 150 % / 200 % scaling, and whether `DoubleTapped` is delivered to the non-activating window next to the capture.
## 2026-12-02 — manual checks reported passed

The user ran the interactive checks of this session's work on the published build and reported them passed: U04 including the auto-hide reset (Exit, tray hide, leaving the mode, killing Tavi in Task Manager), C04 (Startup folder entry on and off, start at sign-in), and the workspace badge (drag, click back, double click to the other side). This is the user's report; the implementing agent did not observe these runs and the sub-items were not recorded one by one. Recorded in `docs/compatibility.md` (U04, C04, Badge). The entries above that list these checks as NOT RUN are history and are superseded here. Still NOT RUN and unchanged: D01, D02, U02, U03 (one build family, one monitor, 100 % scaling), G02, L02–L04, W01, W02, the CI run and the clean VM. V1 stays incomplete.