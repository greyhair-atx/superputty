# Getting Started

[Back to the manual](README.md)

## Open a connection

For a quick connection, choose a protocol on the connection toolbar, enter the host, login name, and optional password, then select **Connect**. A password entered there is kept in memory for the active operation and is not written to `Sessions.XML`.

For connections used more than once, create a [saved session](sessions.md). Saved sessions provide consistent PuTTY profiles, ports, file-transfer paths, and private-key selection.

See [Connection types](protocols.md) for the client required by each protocol and how its window is hosted.

## Open a local shell

Select **Win CMD** or **PowerShell** in the **Protocol** list on the Connect toolbar. Choose **Connect** to open the shell in a tab. To open an elevated shell in a separate window, choose **Run as administrator** and approve the Windows prompt.

## Main menus

### File

- **Import Sessions** imports XML, CSV, PuTTY, PuTTY Portable, PuTTY Connection Manager, or Windows RDP entries.
- **Export Sessions** writes the session database to XML.
- **Open Session** opens a saved session selector.
- **Switch Session** selects an already open tab.
- **Save Current Session** saves a quick connection or applies changes from the active tab to a saved session.
- **Edit Sessions in Notepad** opens the session XML for advanced inspection.
- **Reload Sessions** reloads the saved session database.
- **Save Layout** and **Save Layout As** store named docking layouts.
- **Back Up Workspace** saves preferences, sessions, layouts, and docking positions to a `.spbackup` archive.
- **Restore Workspace** previews a full restore or a session-only merge from an archive. See [workspace backups](settings.md#backups).

### View

Open the **Sessions**, **Session Detail**, **Layouts**, and **Log Viewer** panels from this menu. Use **Toolbars > Quick Connection** or **Toolbars > Send Commands** to show the corresponding toolbar. The menu also controls the status bar, menu bar, **Always On Top**, and **Full Screen**.

### Tools

- **PuTTY Configuration** opens PuTTY's configuration window.
- **Open Log File Location** opens the active log directory in File Explorer.
- **Toggle Command Mask** hides command-toolbar text while typing.
- **SupperPuTTY CE GUI Options** configures the theme, session tree, tabs, and docking.
- **SupperPuTTY CE Advanced Options** configures client paths, the settings folder, startup layout, shortcuts, protocols, and updates.

### Help

- **Documentation** opens a local CHM manual if installed. Otherwise, it offers to open this manual online.
- **Diagnostics** contains developer and cleanup commands.
- **Check for Updates** checks the selected update channel.
- **About SuperPuTTY CE** shows version and project credits.

## Sessions and command toolbars

Double-click a saved session in **Sessions** to connect, or right-click it and choose **Edit** to change its saved settings. See [Saved sessions](sessions.md) for search and folder actions.

The command toolbar sends text to the active terminal or to the sessions selected in its target list. Press Enter to send the text with a trailing Enter key, or Shift+Enter to send the text without the trailing Enter. Command history can be retained for the configured number of days. Use **Toggle Command Mask** before typing sensitive interactive input, and avoid keeping secrets in command history.

The Script Editor is intended for multi-line commands and [SPSL scripts](scripting.md).

## Tabs

Drag a tab to a docking guide to split the workspace or drag it away to float it in its own window. Save an arrangement you want to reuse as a [named layout](layouts.md#named-layouts).

## Useful defaults

- `F2`: Advanced Options
- `F3`: show or hide the menu bar
- `F11`: full screen
- `Ctrl+S`: save the current named layout
- `Ctrl+Shift+8`: toggle command masking

Assign, change, or clear the **Options** shortcut and other configurable bindings under **Tools > SupperPuTTY CE Advanced Options > Shortcuts**. On the **Advanced** tab, **Enable Keyboard Shortcuts** controls whether these bindings are active.

Assign **RestartSession** there to invoke PuTTY's **Restart Session** command for the current PuTTY tab. It starts unassigned. To apply edits to a saved profile, use [Reconnect with Saved Settings](sessions.md#apply-edits-to-an-open-tab).

Closing an active session tab through its close button, context menu, or **CloseTab** shortcut asks for confirmation. **Cancel** is selected by default and keeps the tab open. See [closing session tabs](settings.md#closing-session-tabs) for middle-click and bulk close behavior.

## Focus retries

When activating a session tab, SuperPuTTY retries focus up to **3 times**, waiting **40 ms** before each attempt. The maximum retry delay is **120 ms**. Existing overrides in the `<appSettings>` section of `SuperPutty.exe.config` still take precedence:

```xml
<add key="SuperPuTTY.RefocusAttempts" value="3" />
<add key="SuperPuTTY.RefocusIntervalMs" value="40" />
```

Restart SuperPuTTY after changing these values.

## Command line

Run `SuperPutty.exe --help` to display the supported switches. Common examples are:

```text
SuperPutty.exe -session "Production/Web Server"
SuperPutty.exe -layout "Operations"
SuperPutty.exe -ssh -P 22 -l admin server.example.com
SuperPutty.exe -scp -P 22 -l admin server.example.com
```

Although `-pw` remains available for compatibility, command-line passwords can be exposed to process-inspection and history tools. Prefer saved key configuration or the interactive password prompt.
