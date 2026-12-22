# Saved Sessions

[Back to the manual](README.md)

Saved sessions appear in the Sessions panel and are stored in `Sessions.XML`. Double-click a session to open it. Right-click a session or folder for editing and organization commands.

## Find sessions

Enter part of a session name or hostname in the search box above the tree, then press **Enter** or click the magnifying glass. Press **Esc** while the search box has focus, or click the **X** beside it, to clear the filter.

Under **Tools > SupperPuTTY CE GUI Options > Session Tree**, **Show Search** displays the search box and **Filter while typing** applies the filter after a short pause. The **Search** dropdown offers case-insensitive and case-sensitive text searches. **Regex** matches session names. If a regular expression is invalid or takes too long, the search box shows an error and the last valid results stay visible. Changing the search mode reapplies the current filter.

## Organize sessions

The Sessions tree starts at `/root`. Right-click it and choose **Rename Root** to save a display label of up to 260 characters in preferences. Existing session IDs and folder paths stay valid.

Right-click the root or a folder and choose **New Folder** to create a destination, then drag sessions into it. **Show Folders first** under **GUI Options > Session Tree** groups folders above sessions at each level.

Right-click a saved session and choose **Browser Open IP/Hostname** to open its host in your default browser over HTTPS on port 443.

## Connect to a folder

SuperPuTTY supports up to **200 open session tabs** per window, shared by terminal and SCP sessions, including docked and floating sessions. Close a session to free a slot. Use the tab list to select tabs hidden by overflow. Layouts containing more than 200 session tabs are rejected before replacing the current workspace.

Right-click a folder and choose **Connect All** to open its sessions and those in subfolders. With a search filter active, choose **Connect All Visible Sessions** to open matching sessions in that branch. If there are too few free tab slots, choose a smaller folder or close some tabs and retry.

SuperPuTTY prompts above 10 sessions by default and starts up to three connections at a time. `SuperPuTTY.MaxSessionsToOpen` in `SuperPutty.exe.config` controls the confirmation threshold. Choose **Cancel Connect All** from the folder menu to stop pending launches and keep the tabs already opened. If an RDP viewer is waiting for sign-in, finish signing in to free its startup slot. If an SCP listing needs credentials, use **Refresh** in the **Remote** pane to sign in.

## Creating and updating sessions

Right-click a folder or the root in **Sessions** and choose **New**. Enter the session details and click **Save**. To change an existing entry, right-click it and choose **Edit**.

To save a quick connection, select its tab and choose **File > Save Current Session**. With a saved session's tab selected, the same command opens its current saved definition for editing.

Important session fields include:

| Field | Purpose |
| --- | --- |
| Session Name | Display name and session-tree name |
| Host Name (or IP Address) | Server name or IP address |
| Connection Type | SSH, SCP, Telnet, Rlogin, Raw, Serial, RDP, VNC, CygTerm, MinTTY, Win CMD, or PowerShell |
| TCP Port | Destination port. SSH and SCP normally use 22. |
| PuTTY Session Profile | Saved PuTTY configuration loaded for the connection |
| Login Username | Remote account name |
| Extra Arguments | Additional client command-line options. Keep passwords out of this field. |
| SPSL Script | Optional script run with the session |
| Local Path | Starting directory for the local side of file transfer |
| Remote Path | Starting directory for the remote side of file transfer |
| Private Key | Explicit PuTTY `.ppk` key used for SCP browsing and transfers |
| Note | Free-form description displayed with the session |

## Apply edits to an open tab

After editing a saved session, right-click its terminal tab and choose **Reconnect with Saved Settings**. Confirm if prompted. SuperPuTTY restarts the connection in the same tab using the current saved profile. Opening the session from the tree also uses the current saved profile.

Open terminal and SCP tabs keep the connection settings they started with. To apply edits to an SCP tab, let any transfers you want to keep finish, then close and reopen the tab. Queued transfers use the settings captured when they were queued.

## PuTTY profiles

A PuTTY profile can contain terminal preferences, proxy settings, SSH algorithms, authentication settings, and a private key. Selecting the same profile in SuperPuTTY applies those settings to PuTTY and PSCP where supported.

For SCP, the explicit **Private Key** field is clearer when a single saved session must always use a specific key. See [SCP file transfers](scp-file-transfers.md).

See [Connection types](protocols.md) for the client and hosting behavior used by each protocol.

## Importing CSV

CSV input supports comments beginning with `#`, quoted values, folders, validation before import, and these columns:

```text
SessionName,Host,Protocol,Port,Username,Folder,PuttySession,ExtraArgs,Note,ImageKey,SPSLFileName,RemotePath,LocalPath,PrivateKeyFile
```

`SessionName` is required. Either `Host` or `PuttySession` must be supplied. See the [example sessions CSV](../../Sessions.example.csv).

## Password storage

The normal Password property is not serialized into `Sessions.XML`. Never put `-pw`, `/password`, or an embedded URI password in **Extra Arguments** or CSV files. Those values are plain text and may be visible to other processes or users.

## Shared session collections

Advanced users can place a collection placeholder in session XML with `CollectionLocation` pointing to another SuperPuTTY session XML file and an optional `CollectionID` folder prefix. Local collections may be nested. Remote collections must use HTTPS without embedded credentials; redirects are rejected, downloads are limited to 1 MiB, cycles are detected, and nesting is limited to 16 levels.

Relative script and nested-collection paths in a remote collection are resolved against that collection's URL. Back up `Sessions.XML` before editing collection entries by hand, and load only collections controlled by a trusted administrator.
