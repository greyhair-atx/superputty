# SuperPuTTY user workflows

These diagrams use the menu names and behavior in the current working copy. See the [internal application diagrams](internal-application-flow.md) for what happens behind each action.

## Open a connection or a local shell

```mermaid
flowchart TD
    start([Open SuperPuTTY]) --> choose{Where is the connection defined?}
    choose -->|Saved session| saved[Double-click a session in Sessions]
    choose -->|Quick connection| toolbar[Choose a protocol in the Connect toolbar]
    toolbar --> action{What are you opening?}
    action -->|Remote connection| remote[Enter host and connection details, then click Connect]
    action -->|Local shell in a tab| local[Select Win CMD or PowerShell, then click Connect]
    action -->|Elevated local shell| admin[Select Win CMD or PowerShell, then click Run as administrator]
    admin --> uac{Approve the Windows prompt?}
    uac -->|Yes| elevated([Elevated shell opens in a separate window])
    uac -->|Cancel| returnToApp([Return to SuperPuTTY])
    saved --> open([Session opens in the workspace])
    remote --> open
    local --> open
```

[Getting started](../manual/getting-started.md) · [Connection types](../manual/protocols.md)

## Save, edit, or find a session

```mermaid
flowchart TD
    task{What do you want to do?}
    task -->|Create a saved session| create[Right-click a folder in Sessions and choose New]
    task -->|Save a quick connection| quick[Select its tab and choose File → Save Current Session]
    task -->|Edit an entry| edit[Open the session editor from the session menu]
    create --> details[Set the session name, protocol, and connection details]
    quick --> details
    edit --> details
    details --> save[Click Save]
    save --> listed([Session appears in the Sessions tree])
    task -->|Find an entry| type[Type a name or host in the Sessions search box]
    type --> live{Filter while typing enabled?}
    live -->|Yes| pause[Pause briefly or press Enter]
    live -->|No| apply[Click Search or press Enter]
    pause --> results[Choose a result or press Escape to clear]
    apply --> results
```

In regex search mode, an invalid or timed-out expression displays an error and keeps your last valid results. To use edited settings in an open terminal tab, right-click the tab and choose **Reconnect with Saved Settings**. [Saved sessions](../manual/sessions.md)

## Connect to several sessions in a folder

```mermaid
flowchart TD
    folder([Right-click a folder in Sessions]) --> filtered{Search results displayed?}
    filtered -->|No| all[Choose Connect All]
    filtered -->|Yes| visible[Choose Connect All Visible Sessions]
    all --> capacity{Enough free tab slots?}
    visible --> capacity
    capacity -->|No| free[Close tabs or choose a smaller folder]
    capacity -->|Yes| confirm{Confirmation needed?}
    confirm -->|Approve or no prompt| start[SuperPuTTY starts sessions in batches]
    confirm -->|Cancel| quit([Return to Sessions])
    start --> stop{Stop pending launches?}
    stop -->|Yes| cancel[Choose Cancel Connect All in the folder menu]
    cancel --> open([Already opened tabs remain available])
    stop -->|No| summary([Review the results in the status bar])
```

SuperPuTTY supports up to 200 open session tabs per window and starts up to three connections in parallel during a batch. [Saved sessions](../manual/sessions.md)

## Transfer files with SCP

```mermaid
flowchart TD
    setup([Configure the PSCP path in Advanced Options]) --> entry{How will you open file transfer?}
    entry -->|SCP profile| scp[Open a saved session with protocol SCP]
    entry -->|Saved SSH profile| ssh[Right-click the session and choose File Transfer]
    scp --> signIn[Complete authentication if prompted]
    ssh --> signIn
    signIn --> choose[Choose a source file and destination folder in the two panes]
    choose --> direction{Transfer direction}
    direction -->|Upload| upload[Drag from Local to Remote]
    direction -->|Download| download[Drag from Remote to Local]
    upload --> monitor([Monitor the transfer status])
    download --> monitor
```

For servers that ask for several authentication responses, enable **Interactive SCP authentication (MFA)** in the saved session, then close and reopen the file-transfer tab. [SCP file transfers](../manual/scp-file-transfers.md)

## Save or switch a layout

```mermaid
flowchart TD
    action{What do you want to do?}
    action -->|Save the workspace arrangement| arrange[Dock, split, or float the windows]
    arrange --> save[Choose File → Save Layout As and name the layout]
    save --> saved([Named layout is available in Layouts])
    action -->|Switch layouts| choose[Open a named layout from the Layouts panel]
    choose --> approval{Close active session tabs if prompted?}
    approval -->|Cancel| old([Keep the current workspace])
    approval -->|Approve or no prompt| next([Load the selected layout])
```

Use **Auto Restore** to bring back window placement on the next launch. Choose a named layout when you want saved sessions included in that layout to reopen. [Layouts](../manual/layouts.md)

## Back up, restore, or merge a workspace

```mermaid
flowchart TD
    action{What do you want to do?}
    action -->|Back up| backup[Choose File → Back Up Workspace]
    backup --> save([Save the .spbackup archive])
    action -->|Recover data| open[Choose File → Restore Workspace and select an archive]
    open --> preview[Review file changes, sessions, and path warnings]
    preview --> choice{Which changes do you want?}
    choice -->|None| cancel([Cancel and keep your workspace])
    choice -->|Entire workspace| restore[Choose Restore and Close]
    choice -->|Saved sessions only| merge[Select Merge Sessions Only]
    merge --> resolve[For conflicts, choose Keep Current, Use Backup, or Keep Both]
    resolve --> finish[Choose Merge and Close]
    restore --> reopen([Reopen SuperPuTTY to use the updated workspace])
    finish --> reopen
```

Close other SuperPuTTY windows using the same settings folder before applying a restore. SuperPuTTY saves a recovery archive before applying changes. [Workspace backups and recovery](../manual/settings.md#backups)
