# 03 Native virtual desktops

Use documented IVirtualDesktopManager for window desktop queries and permitted moves. It lacks complete enumeration/create/rename/switch/event APIs. Evaluate maintained compatible adapter (candidate https://github.com/Grabacr07/VirtualDesktop); inspect source/license and test actual Windows builds before pinning. Internal COM is version-sensitive: keep behind IVirtualDesktopService, capability checks and safe failure. No guessing GUID/vtable offsets.

S01 outcome (details in [compatibility.md](compatibility.md)): the candidate and its maintained fork Slions.VirtualDesktop 6.9.2 failed on build 22000.2538 (wrong vtable, uncatchable access violation), so Tavi owns a build-gated adapter. A layout is enabled only for a build on which enumeration, current desktop and order matched an independent reference (the `VirtualDesktops` registry key) and create/rename/switch/remove/notifications were exercised; every other build uses the global-only fallback. Notification callbacks are only invalidation signals: arguments are never dereferenced and state is re-read through the validated queries.

S01 spike must demonstrate enumerate/current, user-requested create/rename/switch/remove, external Task View notifications, persistent dock visibility on all native desktops and window association. Record exact OS build and versions. Test Explorer restart, sleep/resume, shell disconnection, logoff. Use STA when required; dispose subscriptions. If notification unavailable, bounded low-frequency polling only with validated adapter. If incompatible, global dock still functions, disable native controls and explain; do not simulate support. Completion requires real Windows verification.

Bind workspace ID to native desktop GUID locally. Reconcile on startup/list change; never infer by index/name. Missing GUID becomes orphaned binding with rebind/create. Export bindings removed by default. Desktop changes update visible pins/running list atomically, close old group flyout, cancel pending launches. Never move arbitrary windows or force focus.

Launch after target desktop becomes active. Track exact PID/start time, verified process lineage and eligible top-level HWND. Only move positively matched windows with appropriate permission; shared/elevated/cross-user apps may resist. Timeout and report unverified placement, never guess from window title alone. A normal start of a program that is open on another desktop switches there and activates it (docs/05); a new window here needs the explicit "new instance" start. Native desktops do not isolate data, tokens or network credentials.

## Behaviour as shipped (1.0.0-preview.1)

- `WindowsVirtualDesktopService.ValidatedBuilds` is `[22000]`. On any other build, `UnavailableVirtualDesktopService` gives the reason and the dock runs with global entries only; desktop bindings are shown as unavailable.
- On a validated build, the adapter's enumeration is cross-checked against the `VirtualDesktops` registry value. A mismatch makes the service unavailable instead of trusting the native result.
- Moving other applications' windows between desktops is `Unsupported` on every build; only Tavi's own windows are moved. Window desktop queries use `IVirtualDesktopManager`.
- Removing a desktop asks for confirmation and states that Windows moves its windows; Tavi closes no programs. Workspaces whose desktop disappears become orphaned and are never re-bound by index or name.
- Verified on build 22000.2538 only: enumerate, current, switch, create, rename, remove, window query. Not verified by a human: Task View with external changes (D01), Explorer restart, sleep and logoff. See `compatibility.md`.

Reference: https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-ivirtualdesktopmanager
