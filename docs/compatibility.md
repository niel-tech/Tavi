# Compatibility and verification evidence

Only builds and behaviours listed as PASS here have been verified. Everything else is NOT RUN, PARTIAL or BLOCKED and must not be presented as supported. The sections up to "Release 1.0.0-preview.1" are the S01 feasibility record; the throwaway spikes `spikes/VdDirect` and `spikes/WinUiSpike` are not part of the production solution.

## Release 1.0.0-preview.1 (S08): automated evidence

Host: Windows 11 build 22000.2538, x64, .NET SDK 10.0.403 (`global.json`), one monitor, 100 % scaling. Every command below was run from the repository root on this host.

| Command | Exit | Result |
|---|---|---|
| `pwsh scripts\build.ps1` | 0 | Restore and build of `Tavi.sln` for x64, 0 warnings, 0 errors. |
| `pwsh scripts\test.ps1` (three runs) | 0, 0, 0 | Core 158/158, Application 41/41, Windows 20/20 in each run; no flaky results. `Category=Interactive` excluded. |
| `pwsh scripts\publish.ps1` | 0 | `artifacts\Tavi-1.0.0-preview.1-win-x64.zip`, 67.69 MB, SHA256 `F883C18B58D58239DFF2D855A085168A884336652FE09DAED6CF8FF771939C4B`, checksum file next to it. |

That row is the earlier folder ZIP. `publish.ps1` now writes one compressed executable: on 2026-11-27, `pwsh scripts\publish.ps1` exited 0 and produced `release\Tavi.exe` (70,844,749 bytes, SHA256 `C89260B6F8D4C5326B913428A6ADE8A9058D93A04B90BC4EBA47D28E8051B955`) plus `release\Tavi.exe.sha256`. There is no git tag, so the stamped version is the fallback `1.0.0.0`. The script fails if anything besides `Tavi.exe` remains in the publish folder. A start of this file was still running after 12 seconds, showed a WinUI window, and wrote no new critical log line; the process was then stopped. Second start, hotkey and tray exit were not repeated on this file.

Smoke test of the extracted ZIP (fresh extraction, no user data, `%LOCALAPPDATA%\Tavi` deleted beforehand):

- first start: process runs after 8 s;
- second start: exits with code 0, still one process;
- Ctrl+Alt+T: settings window opens, Diagnose page shows the report button;
- tray menu (`WM_CONTEXTMENU` sent to the tray window, the same message Explorer sends): last entry "Tavi beenden" exits the process, tray window gone;
- no Application Error event for `Tavi.exe`; `settings.lock` removed after exit.

Defect found and fixed by this smoke test: the first publish did not contain `App.xbf`, `Tavi.pri` or the page XBFs, so the published app failed at startup with `XamlParseException 0x802B000A`. `Tavi.App.csproj` now adds exactly these outputs to the publish list (`TaviPublishWinUiOutputs`). The build output was never affected.

The interactive window-tracker test was run afterwards on this host: `dotnet test tests\Tavi.Windows.Tests\Tavi.Windows.Tests.csproj -c Release -p:Platform=x64 --filter Category=Interactive` exited 0 (1 passed, about 4 s). It started Notepad, matched the window by process id and start time, restored a placement, and closed Notepad. The separate desktop mutation (`TAVI_RUN_MUTATING`) was not run. Still not done: GitHub Actions run of `.github/workflows/ci.yml` (no push, not authorised; NOT RUN) and a clean Windows 11 VM without SDKs (NOT RUN, the smoke test ran on the development host).

## Acceptance matrix status (docs/07)

Version `1.0.0-preview.1` stays because mandatory checks are not passed. "Partial" means some automated or spot evidence exists, not that the check passed.

| ID | Status | Evidence or gap |
|---|---|---|
| D01 | NOT RUN | Desktop adapter exercised in the S01 spike with injected hotkeys. Human Task View test not run. |
| D02 | NOT RUN | Shell restart, resume and focus behaviour not tested. |
| U01 | PARTIAL | Capsule geometry measured in the S01 spike; dock visual checked on this host. Not a pass. |
| U02 | NOT RUN | Auto-hide taskbar, native reveal and fallback not tested on the device. |
| U03 | NOT RUN | Only 100 % DPI and one monitor available. |
| U04 | PASS (reported by the user, 2026-12-02) | The user ran the checks on this host and reported them passed, including that Exit, tray hide, leaving the mode and killing Tavi in Task Manager switch auto-hide off. Not observed by the implementing agent; the sub-items were not recorded one by one. Same limits as U03: one Windows 11 build family, one monitor, 100 % scaling. |
| C04 | PASS (reported by the user, 2026-12-02) | Enable/disable of the Startup folder entry and the sign-out/sign-in start were run by the user and reported passed. Not observed by the implementing agent; the sub-items were not recorded one by one. |
| Badge | PASS (reported by the user, 2026-12-02) | Dragging the workspace badge, the click returning it, and the double-click side change (docs/04) were run by the user on the published build and reported passed. Not part of docs/07; 100 % scaling and one monitor only. |
| G01 | PARTIAL | Group popup renders with its entries on this host (checked on screen). Launching a leaf, Esc, outside click, desktop switch closing and mixed UNC/EXE/.lnk/URL/nested content not run as acceptance. |
| G02 | NOT RUN | Explorer drag and drop, keyboard and Narrator not tested. Settings tree drag handler rewritten, not exercised by a drag. |
| L01 | PARTIAL | `LaunchPlanner` and launch unit tests pass; no real EXE, UNC or script launch run in this session. |
| L02 | NOT RUN | UAC needs a person at the console. |
| L03 | NOT RUN | Alternate account and `Tavi.TestTarget` identity check not run. |
| L04 | NOT RUN | Network-only credentials not run. |
| W01 | NOT RUN | Only unit tests. |
| W02 | NOT RUN | Only unit tests. |
| P01 | PARTIAL | Save writes `settings.json` and the backup (Entries page, name change verified); round trip and corruption covered by unit tests. Import preview and export not run in the UI. |
| R01 | PARTIAL | Single instance, tray exit and cleanup verified on the development host; CI and clean VM NOT RUN. |

## Dependency licences

Shipped in the ZIP: .NET runtime (MIT), Microsoft.Extensions.* (MIT), Windows App SDK 2.7.0 (Microsoft Software License Terms), Microsoft.Web.WebView2 (Microsoft WebView2 SDK licence). Build-time and test-only packages are listed in `THIRD-PARTY-NOTICES.txt`, which is also copied into the ZIP. The Microsoft licence texts are the ones in the NuGet packages; their redistribution terms still need a legal review before a public release. No `LICENSE` file exists because the owner has not selected a licence.

## Known deviations

- GitHub Actions use major version tags (`actions/checkout@v4`, `actions/setup-dotnet@v4`, `actions/upload-artifact@v4`), not pinned commit SHAs, because the SHAs could not be verified offline.
- No screenshots are committed. Screenshots taken during development show the user's desktop and need sanitising before they can be added; the required dock-mode and mixed-group captures are therefore missing.
- The Windows App SDK and WebView2 licence texts are referenced, not copied into the ZIP.
- Windows Server runners (`windows-latest`) are not Windows 11 clients; CI cannot replace the manual matrix.

## Release blockers

V1 is not complete. Open items are the NOT RUN and PARTIAL rows above, the CI run, a clean Windows 11 VM, a second Windows 11 build family, a human session for UAC, credentials and UNC tests, a second monitor with non-100 % scaling, and a licence decision.

## S01 feasibility record

## Test host (2026-11-27)

Windows 11 21H2, build 22000.2538 (x64; `Get-ComputerInfo` reports the product name "Windows 10 Pro", which is a known naming quirk of this build), one monitor 3440x1440 at 100 % scaling, taskbar at the bottom with auto-hide off, two native desktops, standard interactive session. .NET SDK 10.0.403 (runtime 10.0.14), Visual Studio 2022 17.14 and 2026 18.0, Windows SDK 10.0.22621 and 10.0.26100. No second Windows 11 build family, no second monitor and no non-100 % scaling were available, so U03 and the two-build rule of docs/07 are NOT RUN.

## Toolchain decision

.NET 10 (`net10.0-windows10.0.19041.0`), WinUI 3 from Windows App SDK 2.7.0 (stable channel, released 2026-11-17 per the official downloads page; Windows 10 1809 or later is the documented runtime floor). Unpackaged and self-contained with `WindowsPackageType=None`, `WindowsAppSDKSelfContained=true`, `SelfContained=true`, as documented in the Windows App SDK self-contained deployment guide. The spike builds with 0 warnings and 0 errors and runs on build 22000. Only the packages `Microsoft.WindowsAppSDK.WinUI/Foundation/InteractiveExperiences/Base/Runtime` 2.7.0 and `Microsoft.Windows.SDK.BuildTools` 10.0.28000.2957 are referenced, not the metapackage, to avoid pulling AI, ML, Widgets and Search into the portable ZIP. Licence: the Windows App SDK packages ship "Microsoft Software License Terms – Microsoft Windows App SDK" (`license.txt`, `NOTICE.txt` inside the packages); the BuildTools package points to the Windows SDK licence URL. Both must be reproduced in the release notices; the full text has not yet been legally reviewed. The self-contained publish and a smoke test are done on the development host (see the release section above); a clean-VM run is NOT RUN.

## Native virtual desktops

| Check | Result on 22000.2538 |
|---|---|
| Candidate Grabacr07/VirtualDesktop 5.0.5 (NuGet) | Rejected: last release 2022-02, targets .NET 5/6 and knows only builds 10240 and 22000. |
| Fork `Slions.VirtualDesktop` 6.9.2 (MIT, 2025-04) | FAIL, not usable: `GetDesktops` and `FromId` return `0x800706F4`, and `GetLeft` terminates the process with an uncatchable access violation `0xC0000005`. Cause: its "22000" interface contains `GetAllCurrentDesktops`, which does not exist in the real build-22000 vtable, so every later slot is shifted by one. It also compiles interfaces with Roslyn at run time. |
| MScholtes/VirtualDesktop `VirtualDesktop11.cs` | Not applicable to 22000: its GUIDs (`53F5CA0B…`, `3F07F4BE…`) are not registered on this build. It targets 22621 up to 23H2 before release 3085. |
| Own interface definition (`spikes/VdDirect`) | PASS. IIDs are the ones Windows registers in `HKCR\Interface` on this build: `IVirtualDesktopManagerInternal` `B2F925B9-5A0F-4D2E-9F4D-2B1507593C10`, `IVirtualDesktop` `536D3495-B208-4CC9-AE26-DE8111275BF8`, `IVirtualDesktopNotification` `CD403E52-DEED-4C13-B437-B98380F2B1E8`, `IVirtualDesktopNotificationService` `0CD45E71-D927-4F15-8B0A-8FEF525337BF`. Shell service CLSIDs: ImmersiveShell `C2F03A33-…`, manager `C5E0CDCA-…`, notification service `A501FDEC-…`. |
| Vtable validation | The layout without `GetAllCurrentDesktops` (slots 3–13: `GetCount`, `MoveViewToDesktop`, `CanViewMoveDesktops`, `GetCurrentDesktop`, `GetDesktops`, `GetAdjacentDesktop`, `SwitchDesktop`, `CreateDesktop`, `MoveDesktop`, `RemoveDesktop`, `FindDesktop`, with a leading `hWndOrMon` argument where shown in the spike) returned count, current ID and ordered list identical to the independent registry value `HKCU\…\Explorer\VirtualDesktops`. `GetAdjacentDesktop` returned `TYPE_E_OUTOFBOUNDS` on the left edge and the second desktop on the right. `FindDesktop` returned the requested desktop. `SetDesktopName` (slot 15) was verified by read-back. |
| Create, rename, switch, switch back, remove one temporary empty desktop | PASS. Registry and adapter agreed after each step, the user's desktop list was restored, Explorer was not restarted. |
| Notifications | PASS for create, rename, switch, destroy. A single create/rename/switch/switch/remove sequence produced `Created`, `Renamed`, `WallpaperChanged`, `CurrentChanged` ×2, `DestroyBegin`, `Destroyed`. |
| External switch | PASS, injected: Ctrl+Win+Right and Ctrl+Win+Left sent with `keybd_event` from a separate process produced two `CurrentChanged` events and the re-read state matched. Not a manual Task View test; the human D01 run remains NOT RUN. |
| STA | Required. The Slions adapter throws on MTA; the direct adapter was run on an STA thread and callbacks arrive through its message pump. |
| Documented `IVirtualDesktopManager` | `GetWindowDesktopId` and `IsWindowOnCurrentVirtualDesktop` PASS for the foreground window. `MoveWindowToDesktop` NOT RUN. |
| Explorer restart, sleep/resume, logoff, remote sessions, pinned windows | NOT RUN. |
| Builds 22621, 22631, 26100 and newer | NOT RUN, no host. The adapter must report them as unsupported until each layout is validated the same way. |

Decisions that follow from the findings: the production adapter is a Tavi-owned, build-gated implementation behind `IVirtualDesktopService`; a layout is enabled only for builds on which it passed the registry cross-check, all other builds yield the global-only fallback. The notification sink treats events only as invalidation signals (all arguments stay opaque pointers) and re-reads state through the validated queries, so a wrong argument layout cannot crash Explorer or Tavi and storms coalesce naturally. An uncatchable native fault in a third-party interop layer is unacceptable inside the dock process, which is why unvalidated builds are never attempted. A broker process would only be reconsidered if a future build cannot be validated in-process.

## Floating capsule window (WinUI 3)

| Check | Result on 22000.2538, 100 % DPI |
|---|---|
| Bounded rounded HWND | PASS: `SetWindowRgn` with `CreateRoundRectRgn` (radius 20 DIP) on the WinUI window; region box equals window size 280x64, `GetWindowRgn` type complex. |
| Centering and gap | PASS: window centered on the monitor (offset 0 px at a monitor origin of 0,0), bottom 10 px above the work-area bottom (taskbar excluded); width 8.1 % of the monitor. Non-zero monitor origins are covered by calculation from `rcMonitor`, but only unit tests in S04 will prove varied origins. |
| No taskbar button, no activation | PASS: `WS_EX_TOOLWINDOW` and `WS_EX_NOACTIVATE` set, `AppWindow.Show(false)`, foreground window unchanged, Tavi process not foreground. |
| Pass-through outside the capsule | PASS for hit testing at 40 px left, 40 px right and in the gap below: `WindowFromPoint` does not return the dock. No full-width window exists. Interactive click-through not run manually. |
| Taskbar state | `SHAppBarMessage(ABM_GETSTATE)` and `ABM_GETTASKBARPOS` PASS (auto-hide flag false, edge bottom, rect 0,1392–3440,1440). Auto-hide enabled, native reveal, Win/Start/Win+A/Win+N: NOT RUN. |
| Transparent or acrylic surface | Not evaluated; the spike uses a solid fill, which docs/04 names as the safe fallback. |
| DPI 125/150/200, monitor changes, fullscreen, high contrast, `WM_DPICHANGED` | NOT RUN. |
| AppBar work-area reservation | NOT RUN, remains optional and disabled by default. |
| Screenshot | Captured locally only; screenshots are not committed until sanitised (no desktop content may appear). |

## Launch and identity (L01–L04)

NOT RUN. `ShellExecuteEx` runas with UAC consent, `CredUIPromptForWindowsCredentialsW`, `CreateProcessWithLogonW` (full and network-only), alternate-only UNC ACL tests and the real `TestTarget` identity check need a human at the console, a second local account and a test share. They cannot be simulated headlessly. Whether a helper process is needed (docs/05) stays undecided until these run.

## Open S01 blockers

A second Windows 11 build family (22621 or newer), an interactive human session for UAC and credential prompts, a second account and a UNC test share, a second monitor and non-100 % scaling. Until then D01, D02, U02, U03, L02, L03, L04 and R01 are not passable, and the dock may not claim support beyond build 22000.2538 for native desktops.
