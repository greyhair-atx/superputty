# Troubleshooting

[Back to the manual](README.md)

## Start with the log

Choose **Tools > Open Log File Location** and open the newest SuperPuTTY log. Record the application version from **Help > About SuperPuTTY CE** and the PuTTY/PSCP versions involved.

## A PuTTY window does not embed

- Confirm that the configured PuTTY executable exists and is 64-bit.
- Start the same PuTTY profile directly to verify its own settings.
- Check the log for process-start, window-discovery, or timeout messages.
- Temporarily disable utilities that inject controls into application title bars.

For Win CMD or PowerShell, confirm that the standard Windows `conhost.exe`, `cmd.exe`, or Windows PowerShell executable has not been replaced or blocked. These tabs host native console windows; they do not depend on ConPTY or WebView2.

If a terminal tab shows a startup error and offers **Retry**, correct the client path or connection problem and choose **Retry**. If you edited the saved connection profile, use [Reconnect with Saved Settings](sessions.md#apply-edits-to-an-open-tab) or reopen the saved session to pick up the edits.

## SCP asks for a password instead of using a key

- Confirm the session's **Private Key** points to a readable `.ppk` file.
- Add `-v` to **Extra Arguments** and look for `Offering public key`.
- For an encrypted `.ppk`, load the key into Pageant first.
- Confirm the matching public key belongs to the selected remote username.
- Verify the PSCP executable configured in SuperPuTTY is the same one tested at a command prompt.

See [SCP file transfers](scp-file-transfers.md) for the complete authentication flow.

## Settings cannot be saved

- Open **Tools > SupperPuTTY CE Advanced Options** and confirm the settings folder is writable.
- Check OneDrive or Controlled Folder Access notifications.
- Review whether SuperPuTTY reported a fallback to `%LOCALAPPDATA%\SuperPuTTY`.
- Back up files before manually editing or replacing settings.
- If another window saved changes first, use **File > Reload Sessions** before retrying a session save. Restart SuperPuTTY before retrying a preference save. See [Settings and storage](settings.md#file-locations).

## Restore is unavailable in the backup preview

Review the file and layout details in the preview. If an archived layout fails validation, select **Merge Sessions Only** to recover the sessions when the preview offers that choice. See [workspace backup and restore](settings.md#backups).

## Layout problems

Back up and rename `AutoRestoreLayout.XML` to start with the built-in layout. This does not remove saved sessions. Named layouts are separate files under the `layouts` directory.

## Reporting a problem

Use the [community issue tracker](https://github.com/greyhair-atx/superputty/issues) for changes specific to this fork. Include reproducible steps, versions, and a reviewed/redacted log excerpt. Never post passwords, private keys, tokens, or sensitive host data.
