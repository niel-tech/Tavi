# 06 — Local configuration

Store per-user %LOCALAPPDATA%\\Tavi\\settings.json. SchemaVersion 2, UTF-8, stable GUIDs, deterministic order. Atomic temp file + flush + replace within same directory; retain last known good backup. Validate before replacing; corrupt primary prompts recovery from backup or safe empty config without destructive overwrite. Single-instance writer. No HWND/PID, secrets, tokens or passwords. Redact usernames and private paths from exportable diagnostic bundles.

Illustrative JSON (IDs shown as actual GUIDs):
~~~json
{
  "schemaVersion": 2,
  "dock": {
    "mode": "supplementary",
    "placement": "bottomCenter",
    "reserveSpace": false,
    "iconSizeDip": 32,
    "bottomGapDip": 10,
    "theme": "system",
    "iconStyle": "outline",
    "showGlobalBoundary": false
  },
  "globalPins": [],
  "workspaces": [
    {
      "id": "a563b2d5-7f6b-45b8-889a-11459bec9099",
      "name": "Testing",
      "nativeDesktopId": null,
      "appearanceOverride": { "iconSizeDip": 40, "iconStyle": "soft" },
      "icon": { "source": "tavi", "iconId": "desktop", "style": "outline" },
      "autoStartOnFirstActivation": false,
      "pins": [
        {
          "id": "05769cb3-e550-416b-9a2d-0881c86f8177",
          "kind": "group",
          "name": "Tools",
          "icon": { "source": "tavi", "iconId": "group", "style": "soft", "color": "blue" },
          "children": [
            {
              "id": "059a8e0b-0f89-4009-bccd-a66827153b04",
              "kind": "executable",
              "name": "Test app",
              "target": "\\\\server\\share\\Test.exe",
              "arguments": [],
              "workingDirectory": null,
              "launchMode": "otherUser",
              "usernameHint": "EXAMPLE\\tester",
              "autoStart": false
            }
          ]
        },
        {
          "id": "be867329-3959-40d9-8ae4-e1cd4ea549f2",
          "kind": "separator",
          "paddingDip": 6
        }
      ]
    }
  ]
}
~~~

Leaf optional icon reference (safe local/default file path `iconPath` or structured `icon` with kind `windowsGlyph`/`customSvg`, key and optional hex `pathColor`/`backgroundColor`), placement (monitor, logical bounds, show state) and autoStart. Reuse of an open window is decided per click, not stored per entry. Groups have children only; no implicit execution or startup flag. Validate enum values, unique IDs, depth <= 8, total entries <= 2000, file <= 4 MiB, bounded strings/args, kind/mode combinations, no cycles. Reject unknown schema versions with recovery instruction. Schema 1 is migrated on load: its per-entry `reusePolicy` member is dropped and the file is written as schema 2 on the next save. Any other unknown member is still rejected. A stored dock mode `primary`, the removed secondary mode, loads as `supplementary`; it is not turned into the taskbar-hidden mode. Pin order global then workspace. In the taskbar-hidden mode a button immediately left of Settings lists every open window of the current desktop. Optional workspace shortcuts are the ordered ids in `dock.workspaceShortcuts`. The empty id is Global. A missing workspace id is ignored. Move preserves IDs; copy recursively regenerates IDs. Bundled icon ids and Windows sign-in registration are specified in docs/08-customization.md; sign-in registration is not stored in settings.json.

Export machine-portable JSON strips desktop GUID bindings by default, no credentials; explicitly review username hints and local paths before export. Import preview validates all entries, shows conflicts and unsupported targets; choose merge (new IDs) or replace with backup, confirm. Imported executable/scripts/shortcuts disabled until reviewed; auto-start cleared, no automatic network probing or launching. Bind desktops explicitly after import. Add JSON schema and synthetic example during S02; use tests roundtripping Unicode/UNC, corruption, interrupted write, conflict, import and backup. Keep data local; no analytics/cloud.

Windows sign-in registration is machine-local, not a portable preference. Query actual owned Startup-folder shortcut; do not treat JSON as proof of registration or run-state. Exclude this registration from exports; import never registers it. Explicit user action required to enable, repair or disable. See docs/08-customization.md.
