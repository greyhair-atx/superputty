# Layouts

[Back to the manual](README.md)

Layouts store the positions and sizes of docked and floating panels, panes, and tabs. SuperPuTTY also remembers individual saved-session docking positions in `SessionDocking.xml` in the settings folder.

## Automatic layout

Select `<Auto Restore>` under **Tools > SupperPuTTY CE Advanced Options > General > Default Layout**. A normal close saves the workspace arrangement. The next launch restores panel placement and leaves previous session tabs closed.

## Named layouts

Arrange the workspace and choose **File > Save Layout As** to create a named layout. Include the saved session tabs you want to reopen when loading that layout.

Open **View > Layouts** and double-click a layout to load it. Right-click a layout for **Load**, **Rename**, **Delete**, or **Set as Default Layout**. The default layout opens on startup. Use **File > Save Layout** or **Ctrl+S** to update the active named layout.

Switching layouts asks for confirmation before closing active session tabs. **Cancel** keeps the workspace open. Deleting the active layout clears the save target and keeps the workspace visible. The next **Save Layout** asks for a filename. Changing the [settings folder](settings.md#file-locations) has the same effect on the open workspace and save target.

Renaming the startup layout updates **Default Layout** to the new name. Deleting it clears **Default Layout**, so the next launch uses the built-in workspace. If SuperPuTTY cannot save that preference change, it rolls back the rename or deletion.

## Recovery

The automatic layout is stored as `AutoRestoreLayout.XML` in the settings folder. Named layouts are stored under its `layouts` subdirectory.

Layout saves are validated, flushed, and published with an atomic replacement. The previous valid save is kept beside the layout as `<filename>.bak`. A failed write or replacement leaves the existing layout and backup intact. If an existing file is damaged when you save, the damaged file is preserved as `<filename>.corrupt.<unique identifier>` instead of replacing a valid backup with it.

When loading a missing or damaged layout, SuperPuTTY validates its backup and restores it automatically when possible. Recovery preserves a damaged original and displays the backup and preserved-file locations. A named layout with only its `.xml.bak` file remaining is still listed and can be recovered. Renaming or deleting a named layout also renames or deletes its backup; temporary and preserved corruption files are not listed as layouts.

SuperPuTTY validates the complete layout before closing the current workspace. If the selected layout and backup cannot be loaded, the selection is rejected and the current workspace remains open. At startup, the built-in tool windows provide a fallback. If restoring session contents fails after the old workspace has already closed, SuperPuTTY attempts to open the default workspace and reports the failure. Closed session tabs must be reconnected; this fallback does not restore their connections.

Layout files are limited to 16 MiB, with at most 1,024 entries in each layout collection. Invalid element counts, duplicate singleton tool windows, and unsupported XML are rejected before restoration. The retained DockPanel 1.0 format remains supported.

For manual recovery, close SuperPuTTY and keep copies of the original and backup before replacing the layout with a known-good file. These layout backups do not include session configuration or credentials.
