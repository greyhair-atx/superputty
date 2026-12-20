# SuperPuTTY internal application flow

These diagrams describe the current working copy. See the [user workflow diagrams](user-workflows.md) for the same features from the application window.

## Startup and command routing

```mermaid
flowchart TD
    launch([Process starts]) --> helper{Internal PSCP helper request?}
    helper -->|Yes| host[Run the PSCP console helper]
    helper -->|No| instance{Existing instance must handle this launch?}
    instance -->|Yes| forward[Try to forward the request to a compatible instance]
    forward --> delivered{Request accepted?}
    delivered -->|Yes| exit([Secondary process exits])
    delivered -->|No| warning[Show a warning and exit]
    instance -->|No| init[Resolve settings folder and initialize workspace data]
    init --> form[Create the WinForms window and start listening if primary]
    form --> choice{Startup session specified?}
    choice -->|Yes| session[Open the requested session]
    choice -->|No| layout[Load the requested or configured layout, or use the default workspace]
    session --> ready([Workspace ready])
    layout --> ready
```

On ordinary startup, initialization loads layout metadata and the initial catalog. First-run setup can prompt for the PuTTY executable and settings folder. A primary instance queues accepted requests until the workspace can dispatch them. [Program](../../SuperPutty/Program.cs) · [Application initialization](../../SuperPutty/SuperPuTTY.cs) · [Single-instance routing](../../SuperPutty/Utils/SingleInstanceHelper.cs)

## Session admission and client hosting

```mermaid
flowchart TD
    request([Saved session, Connect toolbar, or forwarded request]) --> elevated{Toolbar elevation requested?}
    elevated -->|Yes| uac{Windows UAC approval?}
    uac -->|Yes| separate[Start CMD or Windows PowerShell in a separate window]
    uac -->|Cancel| canceled([Return to the workspace])
    elevated -->|No| admission{Workspace available and tab capacity remaining?}
    admission -->|No| reject[Report the launch error]
    admission -->|Yes| kind{Client type}
    kind -->|SCP| scp[Create a PSCP browser document]
    kind -->|Win CMD or PowerShell| console[Select the conhost-backed console panel]
    kind -->|RDP with ActiveX available| rdp[Select the RDP ActiveX panel]
    kind -->|PuTTY, VNC, or external RDP| native[Select the external window host]
    scp --> dock[Apply docking rules and saved position]
    console --> dock
    rdp --> dock
    native --> dock
    dock --> visible([Show session status in the workspace])
```

The terminal panel starts the chosen client and captures or attaches its window where applicable. A startup failure can leave the tab open with **Retry** and **Close**. The 200-tab cap includes terminal and SCP tabs. The standalone administrator launch skips tab admission and embedding. [Session admission](../../SuperPutty/SuperPuTTY.cs) · [Terminal host selection](../../SuperPutty/ctlPuttyPanel.cs) · [Local console host](../../SuperPutty/ConsoleApplicationPanel.cs) · [Elevated launch](../../SuperPutty/frmSuperPutty.cs)

## Session catalog loads and writes

```mermaid
flowchart TD
    operation{Catalog operation}
    operation -->|Load or reload| read[Read Sessions.XML and expand referenced collections]
    read --> validate[Validate IDs, folder paths, size, and session count]
    validate --> current{Load succeeded and catalog is still current?}
    current -->|Yes| replace[Replace the catalog and refresh the Sessions tree]
    current -->|No| retain[Retain the existing catalog and report the result]
    operation -->|Edit, delete, or import| stage[Stage changes and snapshot the resulting catalog]
    stage --> guard[Check the saved file revision and the 131,070-session limit]
    guard --> publish{Atomic save succeeded?}
    publish -->|Yes| refresh[Keep the changes and refresh the tree]
    publish -->|No| rollback[Roll back the catalog changes and report the save error]
```

Validation applies to the expanded catalog. Session storage also has a file-size limit. Imports allocate unique case-insensitive paths before saving the batch. Preferences, layout XML, and docking history are separate workspace data. [Catalog operations](../../SuperPutty/SuperPuTTY.cs) · [Session storage](../../SuperPutty/Data/SessionStorage.cs)

## Layout switching

```mermaid
flowchart TD
    choose([Select a new layout]) --> validate{Target layout loads and validates?}
    validate -->|No| keep[Keep the current workspace and report the problem]
    validate -->|Yes| approve{Close approved and pending session moves saved?}
    approve -->|No| keep
    approve -->|Yes| prepare{Every window passes its close checks?}
    prepare -->|No| keep
    prepare -->|Yes| close[Close the approved windows and defer new window opens]
    close --> apply{New layout applies successfully?}
    apply -->|Yes| commit[Set the new active layout]
    apply -->|No| fallback[Attempt to restore the default workspace]
    commit --> resume[Finish the transition and open deferred windows]
    fallback --> resume
```

Validation can recover a named layout from its previous-save backup. Auto Restore brings back the docking geometry and tool windows. A named layout can also reopen the saved sessions it references. [Layout switch](../../SuperPutty/frmSuperPutty.cs) · [Layout validation and recovery](../../SuperPutty/Data/LayoutStorage.cs) · [Transition and deferred opens](../../SuperPutty/SuperPuTTY.cs)

## SCP listing and transfer

```mermaid
flowchart TD
    request([Open, refresh, or transfer]) --> task{Browser operation}
    task -->|Browse local directory| filesystem[Read the Windows filesystem]
    task -->|Remote listing or transfer| auth{Interactive SCP enabled?}
    auth -->|Yes| console[Run PSCP with its own authentication console]
    auth -->|No| pscp[Run PSCP and request credentials if needed]
    console --> result[Collect listing, progress, or error]
    pscp --> result
    filesystem --> display[Update the browser view]
    result --> display
    result --> refresh{Transfer completed in a displayed directory?}
    refresh -->|Yes| queue[Coalesce refresh requests and update the directory]
    refresh -->|No| idle([Wait for the next action])
```

The browser uses PSCP for remote operations. Local listings use the filesystem, and the transfer presenter keeps progress and status for each operation. [Browser presenter](../../SuperPutty/Scp/BrowserPresenter.cs) · [PSCP client](../../SuperPutty/Scp/PscpClient.cs) · [Transfer presenter](../../SuperPutty/Scp/FileTransferPresenter.cs)

## Workspace restore and session merge

```mermaid
flowchart TD
    archive([Open a .spbackup file]) --> preview[Read the archive, compare the current files, and validate layouts]
    preview --> choice{Which operation is approved?}
    choice -->|Cancel| keep([Keep the current workspace])
    choice -->|Full restore| restore[Prepare the replacement workspace files]
    choice -->|Merge Sessions Only| merge[Resolve conflicts and build the merged Sessions.XML]
    restore --> ready{Workspace idle and file revisions still match?}
    merge --> ready
    ready -->|No| stop[Report the change and request a new preview]
    ready -->|Yes| recovery[Stage files and create a recovery archive]
    recovery --> apply{Apply the staged files successfully?}
    apply -->|Yes| endApp[Close SuperPuTTY so it can reopen with the new data]
    apply -->|No| rollback[Roll back applied changes and report the error]
```

The merge path writes the catalog and leaves the other archive contents out of the restore plan. A full restore requires valid layouts. A session-only merge can still be offered when a backup layout is invalid and both catalogs support a merge. [Restore workflow](../../SuperPutty/frmSuperPutty.Workspace.cs) · [Workspace archive](../../SuperPutty/Data/WorkspaceBackup.cs) · [Session merge](../../SuperPutty/Data/WorkspaceSessionMerge.cs)
