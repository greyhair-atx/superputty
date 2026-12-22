# Settings and Storage

[Back to the manual](README.md)

## File locations

SuperPuTTY uses two related locations:

- `SuperPutty.settings` stores application preferences. It is normally in `%USERPROFILE%`; the file beside `SuperPutty.exe` is used when no profile settings file exists.
- The configured settings folder contains `Sessions.XML`, `AutoRestoreLayout.XML`, `SessionDocking.xml`, named layouts under `layouts`, and theme resources.

New profiles reuse an existing writable Documents-based SuperPuTTY folder when available. Otherwise, the application uses `%LOCALAPPDATA%\SuperPuTTY`. If a configured folder becomes unwritable, SuperPuTTY can fall back to Local AppData and copy settings while preserving files already there. It validates the session catalog before saving the new folder. If copying or validation fails, check the original folder and restart SuperPuTTY. The configured path remains available for retry.

Use **Tools > SupperPuTTY CE Advanced Options > General** to see or change the active settings folder. The directory must be writable.

When multiple SuperPuTTY instances share these files, a save is rejected if another instance has changed the preferences or session catalog since it was loaded. Use **Reload Sessions** before retrying a session save; restart SuperPuTTY to reload application preferences. This keeps an older instance from silently replacing newer changes. File access retries transient sharing violations for a bounded time and reports a busy file if access remains unavailable.

Options validates and loads a changed settings folder before applying it. Canceling during that load leaves the current folder and sessions active. A failed preference save restores the previous settings and catalog. Session imports do not reset the current catalog's protection against changes made by another instance; failed session or folder deletions retain the original sessions.

Export sessions to a separate file. Export cannot replace the active `Sessions.XML`. Before **Reload Sessions** or a settings folder change, SuperPuTTY asks you to save or discard pending session moves. A folder change keeps the open workspace visible and asks for a destination the next time you use **Save Layout**.

Local session catalog XML files are limited to 64 MiB per file. The application preferences XML file and its backup are each limited to 16 MiB.

Single-instance requests use a local pipe restricted to the current Windows user and session. Startup and shutdown reject new requests until the UI can accept them. If an exit confirmation is canceled, previously accepted requests resume. When an older version is running, close it before using single-instance mode with this version.

If the single-instance connection cannot start, SuperPuTTY can still open an independent window when single-instance mode is disabled.

## Protocol dropdowns

Under **Tools > SupperPuTTY CE Advanced Options > Protocols**, check the protocols you want in the connection toolbar and new session dropdowns. Uncheck protocols to hide them, or use **Show all** to restore every option. Keep at least one checked. Changes apply when you save, without restarting. All protocols are shown by default.

Hidden protocols still work for saved sessions. When editing an existing session, its current protocol remains available so it is not changed accidentally.

## Closing session tabs

Closing a connected, connecting, or reconnecting tab asks for confirmation. If SuperPuTTY cannot determine the connection state, it warns that the session may still be connected. Choose **Cancel** to keep the tab open. Tabs that exit on their own and confirmed disconnected sessions close without a session-close warning.

Embedded RDP reports its connection state directly. External PuTTY and RDP clients can remain open after disconnection, so SuperPuTTY can still warn that the session may be connected. An approved bulk close proceeds without individual prompts. Application shutdown uses **Exit Confirmation**.

Under **Tools > SupperPuTTY CE GUI Options > Tabs and Docking**, enable **Middle-click closes tabs without confirmation** to close tabs immediately with the middle mouse button. It is off by default. The tab's **X** still follows the normal confirmation rules.

## SCP interactive authentication

Edit a saved SCP or SSH session and enable **Interactive SCP authentication (MFA)** to have PSCP display password and verification prompts in a console. Reopen the file transfer tab after saving. See [interactive password and MFA prompts](scp-file-transfers.md#interactive-password-and-mfa-prompts).

## Application theme

Under **Tools > SupperPuTTY CE GUI Options > Misc > Theme**, choose Light, Dark, Dark Modern, or System. Save and restart to apply the choice. Light is the default; Dark Modern uses a VS Code inspired palette and flat document tabs. System follows the Windows app preference at startup using the original Dark style. External terminal and remote desktop colors are configured in their own applications. Dark mode was contributed by [dustinreeves](https://github.com/dustinreeves).

## Keyboard shortcuts

Use **Tools > SupperPuTTY CE Advanced Options > Shortcuts** to bind a function key or a combination with **Ctrl** or **Alt**. Older bindings that use ordinary typing keys without these modifiers are ignored. Use **Clear** in the shortcut editor to remove a binding. The **Options** binding defaults to **F2** and opens Advanced Options. Use **Enable Keyboard Shortcuts** on the **Advanced** tab to control configurable bindings.

## Backups

### Create a backup

Choose **File > Back Up Workspace** and save the `.spbackup` file. It contains preferences, the loaded session catalog, the current window layout, named layouts, and remembered session docking positions. Keep the archive private. Back up external files such as private keys, custom theme icons, and SPSL scripts separately.

### Preview and restore a workspace

1. Close any other SuperPuTTY windows that use the same settings folder. In the remaining window, choose **File > Restore Workspace** and select the `.spbackup` file.
2. Review file changes, session additions, updates, and removals, and any client or private-key path warnings. **Cancel** closes the preview without applying it.
3. Choose **Restore and Close** to apply the backup and close SuperPuTTY. Reopen it to load the restored workspace.

Restore uses the current settings folder and leaves named layouts that are absent from the archive in place. Before writing, it saves a recovery archive under **Workspace Backups** in that folder. To recover the previous versions of changed files, open that archive through **File > Restore Workspace** and review the preview again.

### Merge sessions from a backup

In the restore preview, select **Merge Sessions Only** to add sessions to the current catalog while keeping its settings and layouts. For a backup session with different settings at the same path, review the changed fields and choose **Keep Current**, **Use Backup** to replace the current definition, or **Keep Both** to save the incoming entry at the displayed copy path. The preview also offers alternate paths for session and folder name conflicts.

Choose **Merge and Close** and reopen SuperPuTTY to see the merged sessions. With `<Auto Restore>` selected, SuperPuTTY saves the current window arrangement during shutdown. If a layout in the archive fails validation, you can still merge from a valid session catalog. Catalogs with external session collections require a full restore.

### Manual backups and preference recovery

Close SuperPuTTY before making a manual backup. Copy these files and folders where present.

- `SuperPutty.settings`
- `Sessions.XML`
- `AutoRestoreLayout.XML`
- `SessionDocking.xml`
- the `layouts` directory
- custom theme icons and SPSL scripts

The application also creates timestamped session backups when replacing the session database.

Application preferences are saved to a temporary file beside `SuperPuTTY.settings`, flushed to disk, and then published with an atomic replacement. After replacing an existing file, `SuperPuTTY.settings.bak` contains the previous save; each successful replacement refreshes this single backup. The first save creates the settings file without a backup. If writing or replacement fails, the application logs the error and does not fall back to overwriting the original file directly.

If the preference file is missing or contains invalid XML, SuperPuTTY validates `SuperPuTTY.settings.bak` and restores it automatically. Recovery preserves a damaged original beside the settings file as `SuperPuTTY.settings.corrupt.<unique identifier>`, leaves the backup intact, and displays a startup notice with the file locations. Later saves continue to keep the previous valid save in `.bak`. Preference XML must have a `Settings` root without a namespace; document type declarations are not supported.

If the existing file cannot be read, neither file is valid, or recovery cannot safely preserve and replace the original, startup reports the problem instead of saving default preferences over the files. Close SuperPuTTY, check file permissions, and keep copies of the existing files before repairing the XML or restoring a known-good backup. To restore a backup manually, copy `SuperPuTTY.settings.bak` over `SuperPuTTY.settings` while the application is closed. The preference backup does not include sessions or layouts; keep backing those up separately.

## Logging

Runtime logs are written under `%TEMP%` by default. Choose **Tools > Open Log File Location** to open the directory in File Explorer. Advanced log4net configuration is in `SuperPutty.exe.config`.

Logs may contain hostnames, usernames, paths, and command output. Password-like command-line values are redacted, but logs should still be reviewed before sharing.

See [Security and privacy](security.md) for credential, host-key, certificate, script, and log guidance.

## Updates

Use **Tools > SupperPuTTY CE Advanced Options > Advanced > Update channel**. Choose **Community fork** for releases from `greyhair-atx/superputty` or **Official upstream** for releases from Jim Radford's original project.

New profiles default to **Community fork**. Missing or unrecognized channel values also use the community repository. An explicitly saved **Official upstream** or **Community fork** choice is preserved; upgrading does not migrate existing preferences.
